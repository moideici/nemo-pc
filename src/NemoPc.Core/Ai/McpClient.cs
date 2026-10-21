using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace NemoPc.Core.Ai;

/// <summary>
/// Un client MCP minimal (transport « HTTP streamable ») vers le serveur Nemo : <c>initialize</c>, <c>tools/list</c>, <c>tools/call</c>.
/// L'adresse est celle du connecteur du profil (<c>/mcp?key=…</c>, la même que celle de claude.ai / ChatGPT). Les réponses peuvent venir en JSON
/// simple ou en flux d'événements. Il donne au modèle les mêmes outils que le connecteur (cours, devoirs, notes, publication de sessions…),
/// sans passer par le site d'un assistant.
/// </summary>
public sealed class McpClient : IToolSource
{
    public const string ProtocolVersion = "2025-03-26";

    private readonly HttpClient _http;
    private readonly string _url;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _sessionId;
    private int _nextId;
    private List<LlmTool> _tools = [];
    private readonly HashSet<string> _names = [];
    private readonly Func<string, bool> _allow;

    /// <param name="allow">Filtre des outils exposés au modèle (par nom) : on n'en donne que ceux dont Phiby a besoin.</param>
    public McpClient(HttpClient http, string url, Func<string, bool>? allow = null)
    {
        _http = http;
        _url = url;
        _allow = allow ?? (_ => true);
    }

    public IReadOnlyList<LlmTool> Tools => _tools;
    public bool Owns(string toolName) => _names.Contains(toolName);

    public async Task ConnectAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _sessionId = null;
            await RequestAsync("initialize", new JsonObject
            {
                ["protocolVersion"] = ProtocolVersion,
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "nemo-pc", ["version"] = "1" }
            }, ct).ConfigureAwait(false);
            await NotifyAsync("notifications/initialized", ct).ConfigureAwait(false);
            var result = await RequestAsync("tools/list", new JsonObject(), ct).ConfigureAwait(false);
            var tools = new List<LlmTool>();
            foreach (var tool in result?["tools"] as JsonArray ?? [])
            {
                var name = tool?["name"]?.GetValue<string>();
                if (string.IsNullOrEmpty(name) || !_allow(name)) continue;
                tools.Add(new LlmTool(name, tool!["description"]?.GetValue<string>() ?? "",
                    (tool["inputSchema"] ?? new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() }).ToJsonString(LlmHttp.Json)));
            }
            _tools = tools;
            _names.Clear();
            foreach (var t in tools) _names.Add(t.Name);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            JsonNode? args;
            try { args = JsonNode.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson); }
            catch (System.Text.Json.JsonException) { return new ToolOutcome("Arguments illisibles (JSON invalide).", IsError: true); }
            var result = await RequestAsync("tools/call", new JsonObject { ["name"] = toolName, ["arguments"] = args ?? new JsonObject() }, ct).ConfigureAwait(false);
            var text = new StringBuilder();
            foreach (var block in result?["content"] as JsonArray ?? [])
                if (block?["type"]?.GetValue<string>() == "text") text.AppendLine(block["text"]?.GetValue<string>());
            return new ToolOutcome(text.Length > 0 ? text.ToString().TrimEnd() : "(réponse vide)", IsError: result?["isError"]?.GetValue<bool>() == true);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<JsonNode?> RequestAsync(string method, JsonObject parameters, CancellationToken ct)
    {
        var id = ++_nextId;
        var payload = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters };
        using var request = Build(payload);
        using var response = await SendAsync(request, ct).ConfigureAwait(false);
        if (method == "initialize" && response.Headers.TryGetValues("Mcp-Session-Id", out var ids)) _sessionId = ids.FirstOrDefault();
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var json = (response.Content.Headers.ContentType?.MediaType ?? "") == "text/event-stream" ? LastSseJson(body, id) : body;
        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch (System.Text.Json.JsonException) { throw new LlmException("Le serveur Nemo a répondu quelque chose d'illisible."); }
        if (node?["error"]?["message"]?.GetValue<string>() is { } error) throw new LlmException("Serveur Nemo : " + error);
        return node?["result"];
    }

    private async Task NotifyAsync(string method, CancellationToken ct)
    {
        using var request = Build(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method });
        using var response = await SendAsync(request, ct).ConfigureAwait(false);
    }

    private HttpRequestMessage Build(JsonObject payload)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, _url) { Content = new StringContent(payload.ToJsonString(LlmHttp.Json), Encoding.UTF8, "application/json") };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (_sessionId is not null) request.Headers.Add("Mcp-Session-Id", _sessionId);
        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new LlmException("Serveur Nemo injoignable : " + ex.Message);
        }
        if (response.IsSuccessStatusCode) return response;
        var status = (int)response.StatusCode;
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        response.Dispose();
        throw new LlmException("Serveur Nemo : " + LlmHttp.ErrorText(body, status), status, authProblem: status is 401 or 403);
    }

    /// <summary>La réponse JSON-RPC portant cet <paramref name="id"/> dans un flux d'événements (les autres, notifications, sont ignorées).</summary>
    internal static string LastSseJson(string body, int id)
    {
        string? found = null;
        foreach (var line in body.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');
            if (!trimmed.StartsWith("data:", StringComparison.Ordinal)) continue;
            var data = trimmed[5..].TrimStart();
            try
            {
                var node = JsonNode.Parse(data);
                if (node?["id"]?.GetValue<int>() == id) found = data;
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException)
            {
            }
        }
        return found ?? "{}";
    }
}
