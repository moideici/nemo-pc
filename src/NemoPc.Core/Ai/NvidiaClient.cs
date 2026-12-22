using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;

namespace NemoPc.Core.Ai;

/// <summary>
/// NVIDIA (API compatible OpenAI, <c>https://integrate.api.nvidia.com/v1</c>) par clé d'API : <c>POST /chat/completions</c> en flux, clé dans l'en-tête
/// <c>Authorization</c> (jamais dans l'adresse). Éteint tant qu'aucune clé n'est donnée. Le modèle se règle à la main (l'effort n'existe pas ici).
/// </summary>
public sealed class NvidiaClient : ILlmClient, IModelLister
{
    public const string BaseUrl = "https://integrate.api.nvidia.com/v1";

    private readonly HttpClient _http;
    private readonly Func<string?> _apiKey;
    private readonly string _baseUrl;

    public NvidiaClient(HttpClient http, Func<string?> apiKey, string baseUrl = BaseUrl)
    {
        _http = http;
        _apiKey = apiKey;
        _baseUrl = baseUrl.TrimEnd('/');
    }

    private string Key() =>
        _apiKey() is { } key && !string.IsNullOrWhiteSpace(key) ? key.Trim() : throw new LlmException("Pas de clé d'API NVIDIA : colle-la dans les réglages.", authProblem: true);

    /// <summary>Le délai de lecture de la liste : au-delà, la liste de secours sert.</summary>
    public static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Les modèles de conversation proposés maintenant (<c>GET /models</c>, public : la clé est jointe si elle existe, sinon la liste se lit sans). Les modèles Nemotron
    /// recommandés d'abord. Lève une <see cref="LlmException"/> (réseau, clé refusée, refus) ou une <see cref="ModelListException"/> (réponse illisible).
    /// </summary>
    public async Task<IReadOnlyList<CatalogModel>> ListModelsAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _baseUrl + "/models");
        if (_apiKey() is { } key && !string.IsNullOrWhiteSpace(key)) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key.Trim());
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ListTimeout);
        string json;
        try
        {
            using var response = await LlmHttp.SendStreamAsync(_http, request, "NVIDIA", limit.Token).ConfigureAwait(false);
            json = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LlmException("NVIDIA injoignable : délai dépassé.");
        }
        catch (HttpRequestException ex)
        {
            throw new LlmException("NVIDIA injoignable : " + ex.Message);
        }
        if (!ModelCatalogParser.TryNvidia(json, out var models)) throw new ModelListException("La réponse de NVIDIA n'a pas la forme d'une liste de modèles.");
        return models;
    }

    private sealed class OpenCall
    {
        public string Id = "", Name = "";
        public StringBuilder Args = new();
    }

    public async IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/chat/completions")
        {
            Content = new StringContent(BuildBody(request).ToJsonString(LlmHttp.Json), Encoding.UTF8, "application/json")
        };
        message.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Key());

        using var response = await LlmHttp.SendStreamAsync(_http, message, "NVIDIA", ct).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var calls = new SortedDictionary<int, OpenCall>();
        var truncated = false;
        await foreach (var evt in Sse.ReadAsync(stream, ct).ConfigureAwait(false))
        {
            if (evt.Data.Trim() == "[DONE]") break;
            JsonNode? node;
            try { node = JsonNode.Parse(evt.Data); }
            catch (System.Text.Json.JsonException) { continue; }
            if (node?["error"] is { } error) throw new LlmException("NVIDIA : " + LlmHttp.Redact(error is JsonObject o ? o["message"]?.GetValue<string>() ?? "erreur" : error.ToString()));
            var choice = node?["choices"]?[0];
            if (choice?["delta"] is { } delta)
            {
                if (delta["content"] is JsonValue content && content.TryGetValue<string>(out var text) && text.Length > 0) yield return new TextDelta(text);
                if (delta["tool_calls"] is JsonArray parts)
                {
                    foreach (var part in parts)
                    {
                        var index = part?["index"]?.GetValue<int>() ?? 0;
                        if (!calls.TryGetValue(index, out var open)) calls[index] = open = new OpenCall();
                        if (part?["id"]?.GetValue<string>() is { Length: > 0 } id) open.Id = id;
                        if (part?["function"]?["name"]?.GetValue<string>() is { Length: > 0 } name) open.Name = name;
                        if (part?["function"]?["arguments"]?.GetValue<string>() is { Length: > 0 } chunk)
                        {
                            open.Args.Append(chunk);
                            yield return new ToolArgsDelta(open.Name, chunk);
                        }
                    }
                }
            }
            if (choice?["finish_reason"]?.GetValue<string>() is "length") truncated = true;
        }
        var number = 0;
        foreach (var open in calls.Values)
        {
            if (open.Name.Length == 0) continue;
            yield return new ToolCallEvent(new ToolCallPart(open.Id.Length > 0 ? open.Id : $"call_{++number}_{open.Name}", open.Name, open.Args.Length > 0 ? open.Args.ToString() : "{}"));
        }
        yield return new DoneEvent(truncated);
    }

    internal static JsonObject BuildBody(LlmRequest request)
    {
        var messages = new JsonArray();
        if (!string.IsNullOrWhiteSpace(request.System)) messages.Add(new JsonObject { ["role"] = "system", ["content"] = request.System });
        foreach (var message in request.Messages)
        {
            var text = new StringBuilder();
            var content = new JsonArray();
            var toolCalls = new JsonArray();
            var results = new List<ToolResultPart>();
            foreach (var part in message.Parts)
            {
                switch (part)
                {
                    case TextPart t: text.Append(t.Text); content.Add(new JsonObject { ["type"] = "text", ["text"] = t.Text }); break;
                    case ImagePart image: content.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = $"data:{image.MimeType};base64,{image.Base64}" } }); break;
                    case ToolCallPart call:
                        toolCalls.Add(new JsonObject { ["id"] = call.Id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = call.Name, ["arguments"] = call.ArgumentsJson } });
                        break;
                    case ToolResultPart result: results.Add(result); break;
                }
            }
            foreach (var result in results) messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = result.CallId, ["content"] = result.Text });
            if (message.Role == LlmRole.Assistant)
            {
                if (text.Length == 0 && toolCalls.Count == 0) continue;
                var assistant = new JsonObject { ["role"] = "assistant", ["content"] = text.Length > 0 ? text.ToString() : null };
                if (toolCalls.Count > 0) assistant["tool_calls"] = toolCalls;
                messages.Add(assistant);
            }
            else if (content.Count > 0)
            {
                var onlyText = content.All(c => c?["type"]?.GetValue<string>() == "text");
                messages.Add(new JsonObject { ["role"] = "user", ["content"] = onlyText ? text.ToString() : content });
            }
        }

        var body = new JsonObject { ["model"] = request.Model, ["messages"] = messages, ["max_tokens"] = request.MaxTokens, ["stream"] = true };
        if (request.Tools.Count > 0)
        {
            var tools = new JsonArray();
            foreach (var tool in request.Tools)
                tools.Add(new JsonObject { ["type"] = "function", ["function"] = new JsonObject { ["name"] = tool.Name, ["description"] = tool.Description, ["parameters"] = JsonNode.Parse(tool.ParametersJson) } });
            body["tools"] = tools;
        }
        return body;
    }
}
