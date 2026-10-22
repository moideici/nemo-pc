using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;

namespace NemoPc.Core.Ai;

/// <summary>
/// Claude par clé d'API (Console Anthropic, facturé au token) : <c>POST /v1/messages</c> en flux, HTTP direct (pas de SDK).
/// Sur les modèles Claude 5 la réflexion est toujours active : on n'envoie ni <c>thinking</c> ni <c>temperature</c> (rejetés), seulement
/// <c>output_config.effort</c> ; les blocs de réflexion reçus sont gardés (<see cref="ThinkingPart"/>) et renvoyés tels quels au tour suivant.
/// L'abonnement Claude Pro/Max ne peut PAS servir ici (interdit hors des outils d'Anthropic) : seule une clé d'API fonctionne.
/// </summary>
public sealed class AnthropicClient : ILlmClient, IModelLister
{
    public const string BaseUrl = "https://api.anthropic.com";
    public const string Version = "2023-06-01";

    private readonly HttpClient _http;
    private readonly Func<string?> _apiKey;
    private readonly string _baseUrl;

    public AnthropicClient(HttpClient http, Func<string?> apiKey, string baseUrl = BaseUrl)
    {
        _http = http;
        _apiKey = apiKey;
        _baseUrl = baseUrl.TrimEnd('/');
    }

    /// <summary>Les modèles Claude proposés maintenant (<c>GET /v1/models</c>, avec la clé), les plus récents d'abord.</summary>
    public async Task<IReadOnlyList<CatalogModel>> ListModelsAsync(CancellationToken ct = default)
    {
        var key = _apiKey();
        if (string.IsNullOrWhiteSpace(key)) throw new LlmException("Pas de clé d'API Claude : colle-la dans les réglages.", authProblem: true);
        var all = new List<CatalogModel>();
        string? after = null;
        for (var page = 0; page < 5; page++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _baseUrl + "/v1/models?limit=100" + (after is null ? "" : "&after_id=" + Uri.EscapeDataString(after)));
            request.Headers.Add("x-api-key", key);
            request.Headers.Add("anthropic-version", Version);
            using var response = await LlmHttp.SendStreamAsync(_http, request, "Claude", ct).ConfigureAwait(false);
            all.AddRange(ModelCatalogParser.Anthropic(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false), out after));
            if (after is null) break;
        }
        return all.DistinctBy(m => m.Id).ToList();
    }

    private sealed class OpenBlock
    {
        public string Type = "";
        public string Id = "", Name = "", Signature = "";
        public StringBuilder Text = new();
    }

    public async IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var key = _apiKey();
        if (string.IsNullOrWhiteSpace(key)) throw new LlmException("Pas de clé d'API Claude : colle-la dans les réglages.", authProblem: true);
        using var message = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/v1/messages")
        {
            Content = new StringContent(BuildBody(request).ToJsonString(LlmHttp.Json), Encoding.UTF8, "application/json")
        };
        message.Headers.Add("x-api-key", key);
        message.Headers.Add("anthropic-version", Version);

        using var response = await LlmHttp.SendStreamAsync(_http, message, "Claude", ct).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var blocks = new Dictionary<int, OpenBlock>();
        var truncated = false;
        await foreach (var evt in Sse.ReadAsync(stream, ct).ConfigureAwait(false))
        {
            JsonNode? node;
            try { node = JsonNode.Parse(evt.Data); }
            catch (System.Text.Json.JsonException) { continue; }
            var type = node?["type"]?.GetValue<string>() ?? evt.Event;
            var index = node?["index"]?.GetValue<int>() ?? -1;
            switch (type)
            {
                case "content_block_start":
                    var start = node!["content_block"]!;
                    blocks[index] = new OpenBlock
                    {
                        Type = start["type"]?.GetValue<string>() ?? "",
                        Id = start["id"]?.GetValue<string>() ?? "",
                        Name = start["name"]?.GetValue<string>() ?? "",
                        Signature = start["signature"]?.GetValue<string>() ?? ""
                    };
                    break;
                case "content_block_delta":
                    if (!blocks.TryGetValue(index, out var open)) break;
                    var delta = node!["delta"]!;
                    switch (delta["type"]?.GetValue<string>())
                    {
                        case "text_delta":
                            var text = delta["text"]?.GetValue<string>() ?? "";
                            if (text.Length > 0) yield return new TextDelta(text);
                            break;
                        case "input_json_delta":
                            var partial = delta["partial_json"]?.GetValue<string>() ?? "";
                            open.Text.Append(partial);
                            if (partial.Length > 0 && open.Type == "tool_use") yield return new ToolArgsDelta(open.Name, partial);
                            break;
                        case "thinking_delta": open.Text.Append(delta["thinking"]?.GetValue<string>()); break;
                        case "signature_delta": open.Signature = delta["signature"]?.GetValue<string>() ?? open.Signature; break;
                    }
                    break;
                case "content_block_stop":
                    if (!blocks.Remove(index, out var closed)) break;
                    if (closed.Type == "tool_use")
                        yield return new ToolCallEvent(new ToolCallPart(closed.Id, closed.Name, closed.Text.Length == 0 ? "{}" : closed.Text.ToString()));
                    else if (closed.Type == "thinking" && closed.Signature.Length > 0)
                        yield return new ThinkingEvent(new ThinkingPart(closed.Text.ToString(), closed.Signature));
                    break;
                case "message_delta":
                    var reason = node?["delta"]?["stop_reason"]?.GetValue<string>();
                    if (reason == "max_tokens") truncated = true;
                    if (reason == "refusal") throw new LlmException("Claude a refusé de répondre à cette demande.");
                    break;
                case "error":
                    throw new LlmException("Claude : " + (node?["error"]?["message"]?.GetValue<string>() ?? "erreur."));
            }
        }
        yield return new DoneEvent(truncated);
    }

    internal static JsonObject BuildBody(LlmRequest request)
    {
        var messages = new JsonArray();
        foreach (var message in request.Messages)
        {
            var content = new JsonArray();
            foreach (var part in message.Parts)
            {
                switch (part)
                {
                    case TextPart text: content.Add(new JsonObject { ["type"] = "text", ["text"] = text.Text }); break;
                    case ImagePart image:
                        content.Add(new JsonObject { ["type"] = image.MimeType == "application/pdf" ? "document" : "image", ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = image.MimeType, ["data"] = image.Base64 } });
                        break;
                    case ThinkingPart thinking:
                        content.Add(new JsonObject { ["type"] = "thinking", ["thinking"] = thinking.Text, ["signature"] = thinking.Signature });
                        break;
                    case ToolCallPart call:
                        content.Add(new JsonObject { ["type"] = "tool_use", ["id"] = call.Id, ["name"] = call.Name, ["input"] = JsonNode.Parse(call.ArgumentsJson) });
                        break;
                    case ToolResultPart result:
                        content.Add(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = result.CallId, ["content"] = result.Text, ["is_error"] = result.IsError });
                        break;
                }
            }
            if (content.Count > 0) messages.Add(new JsonObject { ["role"] = message.Role == LlmRole.User ? "user" : "assistant", ["content"] = content });
        }

        var body = new JsonObject
        {
            ["model"] = request.Model,
            ["max_tokens"] = request.MaxTokens,
            ["stream"] = true,
            ["messages"] = messages
        };
        if (!string.IsNullOrWhiteSpace(request.System)) body["system"] = request.System;
        if (request.Effort is "low" or "medium" or "high") body["output_config"] = new JsonObject { ["effort"] = request.Effort };
        if (request.Tools.Count > 0)
        {
            var tools = new JsonArray();
            foreach (var tool in request.Tools)
                tools.Add(new JsonObject { ["name"] = tool.Name, ["description"] = tool.Description, ["input_schema"] = JsonNode.Parse(tool.ParametersJson) });
            body["tools"] = tools;
            body["tool_choice"] = new JsonObject { ["type"] = "auto" }; // jamais forcé : refusé (400) par les modèles Claude 5
        }
        return body;
    }
}
