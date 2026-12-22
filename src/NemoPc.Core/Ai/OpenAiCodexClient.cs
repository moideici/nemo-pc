using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NemoPc.Core.Ai;

/// <summary>
/// Appelle les modèles avec l'abonnement ChatGPT (jeton du device code, voir <see cref="OpenAiDeviceAuth"/>) sur l'API « Responses » du backend Codex :
/// <c>https://chatgpt.com/backend-api/codex/responses</c>, en flux, sans stockage côté serveur (<c>store:false</c>).
/// Le jeton est renouvelé tout seul avant son expiration. À défaut d'accès à un compte pour l'essayer ici, le format suit celui du CLI Codex ;
/// les erreurs sont remontées telles quelles pour qu'un changement côté OpenAI se voie tout de suite dans le journal.
/// </summary>
public sealed class OpenAiCodexClient : ILlmClient, IModelLister
{
    public const string BaseUrl = "https://chatgpt.com/backend-api/codex";
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> RefreshGates = new(StringComparer.Ordinal);

    private readonly HttpClient _http;
    private readonly OpenAiDeviceAuth _auth;
    private readonly SecretVault _vault;
    private readonly Func<DateTimeOffset> _clock;
    private readonly string _baseUrl;
    private readonly string _secretName;

    /// <param name="secretName">Où sont les jetons de CE compte dans le coffre (voir <see cref="AiAccount.SecretName"/>) ; par défaut l'ancien emplacement unique.</param>
    public OpenAiCodexClient(HttpClient http, OpenAiDeviceAuth auth, SecretVault vault, Func<DateTimeOffset>? clock = null, string baseUrl = BaseUrl, string? secretName = null)
    {
        _secretName = secretName ?? SecretVault.OpenAiTokens;
        _http = http;
        _auth = auth;
        _vault = vault;
        _clock = clock ?? (() => DateTimeOffset.Now);
        _baseUrl = baseUrl.TrimEnd('/');
    }

    public bool IsSignedIn => OpenAiTokens.Parse(_vault.Get(_secretName)) is not null;

    /// <summary>Les jetons valides (renouvelés si besoin et enregistrés), ou une erreur de connexion lisible.</summary>
    private async Task<OpenAiTokens> TokensAsync(CancellationToken ct, string? rejectedAccessToken = null)
    {
        var tokens = OpenAiTokens.Parse(_vault.Get(_secretName))
            ?? throw new LlmException("Pas connecté à OpenAI : connecte ton compte ChatGPT dans les réglages.", authProblem: true);
        if (rejectedAccessToken is null && !tokens.NeedsRefresh(_clock())) return tokens;

        // Un compte peut être appelé en même temps par la génération, le test du compte et le rafraîchissement du catalogue.
        // Les refresh tokens OAuth tournent : sérialiser leur renouvellement évite que deux requêtes consomment le même jeton
        // (dans ce processus par le sémaphore, entre processus Nemo par le verrou de fichier du coffre).
        var gate = RefreshGates.GetOrAdd(_secretName, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var _ = await _vault.LockAsync(_secretName, ct).ConfigureAwait(false);
            tokens = OpenAiTokens.Parse(_vault.Get(_secretName))
                ?? throw new LlmException("Pas connecté à OpenAI : connecte ton compte ChatGPT dans les réglages.", authProblem: true);
            // Une autre requête a déjà remplacé le jeton qui vient d'être refusé : réutiliser sa paire fraîche.
            if (rejectedAccessToken is not null && !string.Equals(tokens.AccessToken, rejectedAccessToken, StringComparison.Ordinal)) return tokens;
            // Une autre requête a peut-être renouvelé le jeton pendant qu'on attendait le verrou.
            if (rejectedAccessToken is null && !tokens.NeedsRefresh(_clock())) return tokens;
            var before = tokens;
            try
            {
                tokens = await _auth.RefreshAsync(tokens, _clock(), ct).ConfigureAwait(false);
            }
            catch (AiAuthException ex) when (ex.Kind == AuthFailure.Transient)
            {
                // Panne passagère : on ne déconnecte pas. Le jeton encore valable sert tel quel ; sinon l'appel échoue sans effacer la connexion.
                if (rejectedAccessToken is null && _clock() < before.ExpiresAt) return before;
                throw new LlmException(ex.Message);
            }
            catch (AiAuthException ex)
            {
                // Un autre processus a pu renouveler entre-temps : sa paire fraîche vaut mieux qu'une déconnexion.
                if (OpenAiTokens.Parse(_vault.Get(_secretName)) is { } other && !string.Equals(other.RefreshToken, before.RefreshToken, StringComparison.Ordinal)) return other;
                throw new LlmException(ex.Message, authProblem: true);
            }
            _vault.Set(_secretName, tokens.Serialize());
            return tokens;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Le forfait de CE compte et sa consommation (voir <see cref="OpenAiUsage"/>) : « Forfait Plus · 5 h : 100 % utilisé, revient dans 1 h 12 ». Renouvelle le jeton
    /// d'abord s'il le faut ; une erreur de connexion est remontée en <see cref="LlmException"/> lisible.
    /// </summary>
    public async Task<string> UsageSummaryAsync(CancellationToken ct = default)
    {
        var tokens = await TokensAsync(ct).ConfigureAwait(false);
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, OpenAiUsage.Url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
            if (tokens.AccountId is { Length: > 0 } account) request.Headers.Add("chatgpt-account-id", account);
            request.Headers.Add("originator", "nemo-pc");
            request.Headers.Add("version", CatalogClientVersion);
            request.Headers.UserAgent.ParseAdd($"nemo-pc/{CatalogClientVersion}");
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return OpenAiUsage.Summarize(body, _clock());
            var status = (int)response.StatusCode;
            var error = LlmHttp.ErrorText(body, status);
            if (attempt == 0 && IsExpiredToken(new LlmException(error, status, authProblem: true)))
            {
                tokens = await TokensAsync(ct, rejectedAccessToken: tokens.AccessToken).ConfigureAwait(false);
                continue;
            }
            throw new LlmException($"OpenAI : lecture du forfait impossible ({error}).", status, authProblem: status is 401 or 403);
        }
    }

    /// <summary>La version du client annoncée au catalogue (le serveur masque les modèles qui exigent un client plus récent) : volontairement élevée.</summary>
    public const string CatalogClientVersion = "0.200.0";

    /// <summary>
    /// Les modèles que l'abonnement ChatGPT donne vraiment accès MAINTENANT (<c>GET /backend-api/codex/models</c>, comme le CLI Codex) : ceux d'un compte Plus
    /// ne sont pas ceux d'un compte Pro, et certains disparaissent — la liste de Nemo ne peut donc pas être écrite en dur.
    /// </summary>
    public async Task<IReadOnlyList<CatalogModel>> ListModelsAsync(CancellationToken ct = default)
    {
        var tokens = await TokensAsync(ct).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/models?client_version={CatalogClientVersion}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        if (tokens.AccountId is { Length: > 0 } account) request.Headers.Add("chatgpt-account-id", account);
        request.Headers.Add("originator", "nemo-pc");
        request.Headers.Add("version", CatalogClientVersion);
        request.Headers.UserAgent.ParseAdd($"nemo-pc/{CatalogClientVersion}");
        using var response = await LlmHttp.SendStreamAsync(_http, request, "OpenAI", ct).ConfigureAwait(false);
        return ModelCatalogParser.OpenAi(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    /// <summary>Le serveur dit « jeton expiré » alors que la date lue dans le jeton paraît valide (constaté le 18/11/2026) : il faut le renouveler de force.</summary>
    internal static bool IsExpiredToken(LlmException ex) =>
        !IsApiKeyRejection(ex.Message) &&
        (ex.Status == 401 || ex.Message.Contains("expired", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("refresh", StringComparison.OrdinalIgnoreCase));

    private static bool IsApiKeyRejection(string message) =>
        message.Contains("invalid_api_key", StringComparison.OrdinalIgnoreCase)
        || message.Contains("api_key_invalid", StringComparison.OrdinalIgnoreCase)
        || message.Contains("incorrect api key", StringComparison.OrdinalIgnoreCase);

    public async IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var body = BuildBody(request).ToJsonString(LlmHttp.Json);
        HttpRequestMessage MakeMessage(OpenAiTokens t)
        {
            var m = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/responses") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            m.Headers.Authorization = new AuthenticationHeaderValue("Bearer", t.AccessToken);
            if (t.AccountId is { Length: > 0 } account) m.Headers.Add("chatgpt-account-id", account);
            m.Headers.Add("originator", "nemo-pc");
            m.Headers.Add("version", CatalogClientVersion);
            m.Headers.UserAgent.ParseAdd($"nemo-pc/{CatalogClientVersion}");
            m.Headers.Add("OpenAI-Beta", "responses=experimental");
            m.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            return m;
        }

        var tokens = await TokensAsync(ct).ConfigureAwait(false);
        HttpResponseMessage response;
        try
        {
            using var first = MakeMessage(tokens);
            response = await LlmHttp.SendStreamAsync(_http, first, "OpenAI", ct).ConfigureAwait(false);
        }
        catch (LlmException ex) when (IsExpiredToken(ex))
        {
            // Un seul renouvellement forcé, puis un nouvel essai : sans lui, le compte restait « token expired » à chaque appel.
            tokens = await TokensAsync(ct, rejectedAccessToken: tokens.AccessToken).ConfigureAwait(false);
            using var second = MakeMessage(tokens);
            response = await LlmHttp.SendStreamAsync(_http, second, "OpenAI", ct).ConfigureAwait(false);
        }
        using var _ = response;
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var names = new Dictionary<string, string>();
        await foreach (var evt in Sse.ReadAsync(stream, ct).ConfigureAwait(false))
        {
            if (evt.Data == "[DONE]") break;
            JsonNode? node;
            try { node = JsonNode.Parse(evt.Data); }
            catch (JsonException) { continue; }
            var type = node?["type"]?.GetValue<string>() ?? evt.Event;
            switch (type)
            {
                case "response.output_text.delta":
                    if (node?["delta"]?.GetValue<string>() is { Length: > 0 } delta) yield return new TextDelta(delta);
                    break;
                case "response.output_item.added":
                    if (node?["item"] is { } added && added["type"]?.GetValue<string>() == "function_call" && added["id"]?.GetValue<string>() is { Length: > 0 } addedId)
                        names[addedId] = added["name"]?.GetValue<string>() ?? "";
                    break;
                case "response.function_call_arguments.delta":
                    if (node?["delta"]?.GetValue<string>() is { Length: > 0 } argsDelta)
                        yield return new ToolArgsDelta(node["item_id"]?.GetValue<string>() is { } itemId && names.TryGetValue(itemId, out var toolName) ? toolName : "", argsDelta);
                    break;
                case "response.output_item.done":
                    if (node?["item"] is { } item && item["type"]?.GetValue<string>() == "function_call")
                    {
                        var callId = item["call_id"]?.GetValue<string>() ?? item["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N");
                        yield return new ToolCallEvent(new ToolCallPart(callId, item["name"]?.GetValue<string>() ?? "", item["arguments"]?.GetValue<string>() ?? "{}"));
                    }
                    break;
                case "response.completed":
                    yield return new DoneEvent(Truncated: node?["response"]?["incomplete_details"]?["reason"]?.GetValue<string>() == "max_output_tokens");
                    yield break;
                case "response.incomplete":
                    yield return new DoneEvent(Truncated: true);
                    yield break;
                case "response.failed":
                    throw new LlmException("OpenAI : " + (node?["response"]?["error"]?["message"]?.GetValue<string>() ?? "la réponse a échoué."));
                case "error":
                    throw new LlmException("OpenAI : " + (node?["message"]?.GetValue<string>() ?? node?["error"]?["message"]?.GetValue<string>() ?? "erreur."));
            }
        }
        yield return new DoneEvent();
    }

    internal static JsonObject BuildBody(LlmRequest request)
    {
        var input = new JsonArray();
        foreach (var message in request.Messages)
        {
            if (message.Role == LlmRole.User)
            {
                var content = new JsonArray();
                foreach (var part in message.Parts)
                {
                    switch (part)
                    {
                        case TextPart text: content.Add(new JsonObject { ["type"] = "input_text", ["text"] = text.Text }); break;
                        case ImagePart image:
                            content.Add(image.MimeType == "application/pdf"
                                ? new JsonObject { ["type"] = "input_file", ["filename"] = "cours.pdf", ["file_data"] = $"data:application/pdf;base64,{image.Base64}" }
                                : new JsonObject { ["type"] = "input_image", ["image_url"] = $"data:{image.MimeType};base64,{image.Base64}" });
                            break;
                        case ToolResultPart result:
                            // Les résultats d'outils sont des éléments à part, jamais dans un message utilisateur.
                            if (content.Count > 0) { input.Add(new JsonObject { ["type"] = "message", ["role"] = "user", ["content"] = content }); content = new JsonArray(); }
                            input.Add(new JsonObject { ["type"] = "function_call_output", ["call_id"] = result.CallId, ["output"] = result.IsError ? "Erreur : " + result.Text : result.Text });
                            break;
                    }
                }
                if (content.Count > 0) input.Add(new JsonObject { ["type"] = "message", ["role"] = "user", ["content"] = content });
            }
            else
            {
                var text = new StringBuilder();
                foreach (var part in message.Parts)
                {
                    if (part is TextPart t) text.Append(t.Text);
                    else if (part is ToolCallPart call)
                    {
                        if (text.Length > 0) { input.Add(AssistantText(text.ToString())); text.Clear(); }
                        input.Add(new JsonObject { ["type"] = "function_call", ["call_id"] = call.Id, ["name"] = call.Name, ["arguments"] = call.ArgumentsJson });
                    }
                }
                if (text.Length > 0) input.Add(AssistantText(text.ToString()));
            }
        }

        var body = new JsonObject
        {
            ["model"] = request.Model,
            ["instructions"] = request.System,
            ["input"] = input,
            ["stream"] = true,
            ["store"] = false
        };
        if (request.Effort is "low" or "medium" or "high") body["reasoning"] = new JsonObject { ["effort"] = request.Effort };
        if (request.Tools.Count > 0)
        {
            var tools = new JsonArray();
            foreach (var tool in request.Tools)
                tools.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = JsonNode.Parse(tool.ParametersJson),
                    ["strict"] = false
                });
            body["tools"] = tools;
            body["tool_choice"] = "auto";
        }
        return body;
    }

    private static JsonObject AssistantText(string text) => new()
    {
        ["type"] = "message",
        ["role"] = "assistant",
        ["content"] = new JsonArray(new JsonObject { ["type"] = "output_text", ["text"] = text })
    };
}
