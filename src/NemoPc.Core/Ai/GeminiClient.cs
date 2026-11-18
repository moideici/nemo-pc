using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;

namespace NemoPc.Core.Ai;

/// <summary>
/// Gemini par clé d'API Google AI Studio (palier gratuit disponible) : <c>streamGenerateContent?alt=sse</c>, clé dans l'en-tête <c>x-goog-api-key</c>
/// (jamais dans l'adresse, qui finirait dans un journal). L'effort règle le budget de réflexion (<c>thinkingBudget</c>) des modèles 2.5.
/// </summary>
public sealed class GeminiClient : ILlmClient, IModelLister
{
    public const string BaseUrl = "https://generativelanguage.googleapis.com/v1beta";

    private readonly HttpClient _http;
    private readonly Func<string?> _apiKey;
    private readonly string _baseUrl;

    public GeminiClient(HttpClient http, Func<string?> apiKey, string baseUrl = BaseUrl)
    {
        _http = http;
        _apiKey = apiKey;
        _baseUrl = baseUrl.TrimEnd('/');
    }

    /// <summary>Les modèles Gemini proposés maintenant (<c>GET /v1beta/models</c>, avec la clé) : ceux qui savent converser, les plus récents d'abord.</summary>
    public async Task<IReadOnlyList<CatalogModel>> ListModelsAsync(CancellationToken ct = default)
    {
        var key = _apiKey();
        if (string.IsNullOrWhiteSpace(key)) throw new LlmException("Pas de clé d'API Gemini : colle-la dans les réglages.", authProblem: true);
        var all = new List<CatalogModel>();
        string? token = null;
        for (var page = 0; page < 6; page++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/models?pageSize=100" + (token is null ? "" : "&pageToken=" + Uri.EscapeDataString(token)));
            request.Headers.Add("x-goog-api-key", key);
            using var response = await LlmHttp.SendStreamAsync(_http, request, "Gemini", ct).ConfigureAwait(false);
            all.AddRange(ModelCatalogParser.Gemini(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false), out token));
            if (token is null) break;
        }
        return ModelCatalogParser.SortGemini(all.DistinctBy(m => m.Id));
    }

    public async IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var key = _apiKey();
        if (string.IsNullOrWhiteSpace(key)) throw new LlmException("Pas de clé d'API Gemini : colle-la dans les réglages.", authProblem: true);
        using var message = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/models/{Uri.EscapeDataString(request.Model)}:streamGenerateContent?alt=sse")
        {
            Content = new StringContent(BuildBody(request).ToJsonString(LlmHttp.Json), Encoding.UTF8, "application/json")
        };
        message.Headers.Add("x-goog-api-key", key);

        using var response = await LlmHttp.SendStreamAsync(_http, message, "Gemini", ct).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var calls = 0;
        var truncated = false;
        await foreach (var evt in Sse.ReadAsync(stream, ct).ConfigureAwait(false))
        {
            JsonNode? node;
            try { node = JsonNode.Parse(evt.Data); }
            catch (System.Text.Json.JsonException) { continue; }
            if (node?["error"]?["message"]?.GetValue<string>() is { } error) throw new LlmException("Gemini : " + error);
            if (node?["promptFeedback"]?["blockReason"]?.GetValue<string>() is { } blocked) throw new LlmException("Gemini a refusé la demande (" + blocked + ").");
            var candidate = node?["candidates"]?[0];
            if (candidate?["content"]?["parts"] is JsonArray parts)
            {
                foreach (var part in parts)
                {
                    if (part?["thought"]?.GetValue<bool>() == true) continue; // résumé de réflexion : pas pour l'élève
                    if (part?["text"]?.GetValue<string>() is { Length: > 0 } text) yield return new TextDelta(text);
                    else if (part?["functionCall"] is { } call)
                    {
                        var name = call["name"]?.GetValue<string>() ?? "";
                        // Gemini ne donne pas d'identifiant d'appel : on en fabrique un, unique dans la conversation.
                        yield return new ToolCallEvent(new ToolCallPart($"call_{++calls}_{name}_{Guid.NewGuid():N}"[..40], name, call["args"]?.ToJsonString(LlmHttp.Json) ?? "{}",
                            part["thoughtSignature"]?.GetValue<string>()));
                    }
                }
            }
            if (candidate?["finishReason"]?.GetValue<string>() is { } reason && reason == "MAX_TOKENS") truncated = true;
        }
        yield return new DoneEvent(truncated);
    }

    internal static JsonObject BuildBody(LlmRequest request)
    {
        // Gemini associe un résultat d'outil à l'outil par son NOM : on retient le nom de chaque appel.
        var contents = new JsonArray();
        foreach (var message in request.Messages)
        {
            var parts = new JsonArray();
            foreach (var part in message.Parts)
            {
                switch (part)
                {
                    case TextPart text: parts.Add(new JsonObject { ["text"] = text.Text }); break;
                    case ImagePart image: parts.Add(new JsonObject { ["inlineData"] = new JsonObject { ["mimeType"] = image.MimeType, ["data"] = image.Base64 } }); break;
                    case ToolCallPart call:
                        var node = new JsonObject { ["functionCall"] = new JsonObject { ["name"] = call.Name, ["args"] = JsonNode.Parse(call.ArgumentsJson) } };
                        if (call.Signature is { Length: > 0 } signature) node["thoughtSignature"] = signature;
                        parts.Add(node);
                        break;
                    case ToolResultPart result:
                        parts.Add(new JsonObject
                        {
                            ["functionResponse"] = new JsonObject
                            {
                                ["name"] = result.Name,
                                ["response"] = new JsonObject { [result.IsError ? "error" : "result"] = result.Text }
                            }
                        });
                        break;
                }
            }
            if (parts.Count > 0) contents.Add(new JsonObject { ["role"] = message.Role == LlmRole.User ? "user" : "model", ["parts"] = parts });
        }

        var body = new JsonObject
        {
            ["contents"] = contents,
            ["generationConfig"] = new JsonObject { ["maxOutputTokens"] = request.MaxTokens }
        };
        if (!string.IsNullOrWhiteSpace(request.System))
            body["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = request.System }) };
        // thinkingBudget : -1 = dynamique (le modèle décide), 0 = aucune réflexion (impossible sur 2.5 Pro). « auto » ne change rien.
        if (request.Effort switch { "low" => 512, "medium" => 2048, "high" => 8192, _ => (int?)null } is { } budget)
            ((JsonObject)body["generationConfig"]!)["thinkingConfig"] = new JsonObject { ["thinkingBudget"] = budget };
        if (request.Tools.Count > 0)
        {
            var declarations = new JsonArray();
            foreach (var tool in request.Tools)
            {
                var declaration = new JsonObject { ["name"] = tool.Name, ["description"] = tool.Description };
                // Gemini refuse « $schema », « additionalProperties »… (voir GeminiSchema) et un objet SANS propriétés : sans paramètre, on n'envoie pas `parameters`.
                var schema = GeminiSchema.Sanitize(JsonNode.Parse(tool.ParametersJson));
                if (schema is JsonObject { } s && s["properties"] is JsonObject { Count: > 0 }) declaration["parameters"] = schema;
                declarations.Add(declaration);
            }
            body["tools"] = new JsonArray(new JsonObject { ["functionDeclarations"] = declarations });
        }
        return body;
    }
}
