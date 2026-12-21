using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NemoPc.Core.Ai;

// Le vocabulaire commun à tous les fournisseurs natifs : un message est une liste de morceaux (texte, image, appel d'outil, résultat d'outil).
// Chaque client (OpenAI, Gemini, Claude) traduit ces types vers son propre format et renvoie des <see cref="LlmEvent"/>.

public enum LlmRole { User, Assistant }

public abstract record LlmPart;
public sealed record TextPart(string Text) : LlmPart;
public sealed record ImagePart(string MimeType, string Base64) : LlmPart;

/// <summary>Un appel d'outil demandé par le modèle. <see cref="Signature"/> : jeton opaque que certains fournisseurs veulent revoir tel quel au tour suivant.</summary>
public sealed record ToolCallPart(string Id, string Name, string ArgumentsJson, string? Signature = null) : LlmPart;

public sealed record ToolResultPart(string CallId, string Name, string Text, bool IsError = false) : LlmPart;

/// <summary>Réflexion du modèle à renvoyer telle quelle au tour suivant (Claude : bloc « thinking » et sa signature).</summary>
public sealed record ThinkingPart(string Text, string Signature) : LlmPart;

public sealed record LlmMessage(LlmRole Role, IReadOnlyList<LlmPart> Parts)
{
    public static LlmMessage User(string text) => new(LlmRole.User, [new TextPart(text)]);
    public static LlmMessage User(IReadOnlyList<LlmPart> parts) => new(LlmRole.User, parts);
    public static LlmMessage Assistant(IReadOnlyList<LlmPart> parts) => new(LlmRole.Assistant, parts);
}

/// <summary>Un outil que le modèle peut appeler. <see cref="ParametersJson"/> est un schéma JSON (objet).</summary>
public sealed record LlmTool(string Name, string Description, string ParametersJson);

public sealed record LlmRequest(
    string Model,
    string Effort,
    string System,
    IReadOnlyList<LlmMessage> Messages,
    IReadOnlyList<LlmTool> Tools,
    int MaxTokens = 8192);

public abstract record LlmEvent;
public sealed record TextDelta(string Text) : LlmEvent;
public sealed record ToolCallEvent(ToolCallPart Call) : LlmEvent;
/// <summary>Un morceau des ARGUMENTS d'un appel d'outil, au fil de leur écriture par le modèle (le contenu d'une session publiée s'écrit là) : sert à montrer la génération en direct.</summary>
public sealed record ToolArgsDelta(string Name, string Delta) : LlmEvent;
public sealed record ThinkingEvent(ThinkingPart Thinking) : LlmEvent;
/// <summary>Fin du tour. <see cref="Truncated"/> : le modèle s'est arrêté faute de place (max tokens).</summary>
public sealed record DoneEvent(bool Truncated = false) : LlmEvent;

public sealed class LlmException : Exception
{
    public LlmException(string message, int status = 0, bool authProblem = false, TimeSpan? retryAfter = null) : base(message)
    {
        Status = status;
        AuthProblem = authProblem;
        RetryAfter = retryAfter;
    }

    public int Status { get; }
    /// <summary>La clé ou la connexion est refusée : il faut se reconnecter, pas réessayer.</summary>
    public bool AuthProblem { get; }
    /// <summary>Quota atteint : dans combien de temps il se renouvelle (quand le fournisseur le dit), pour ne pas réessayer ce compte d'ici là.</summary>
    public TimeSpan? RetryAfter { get; }
}

public interface ILlmClient
{
    IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, CancellationToken ct = default);
}

/// <summary>Lecteur de flux « server-sent events » : un événement = des lignes « event: » / « data: » séparées par une ligne vide.</summary>
public static class Sse
{
    public readonly record struct Message(string? Event, string Data);

    public static async IAsyncEnumerable<Message> ReadAsync(Stream stream, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string? name = null;
        var data = new StringBuilder();
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (line.Length == 0)
            {
                if (data.Length > 0) yield return new Message(name, data.ToString());
                name = null;
                data.Clear();
                continue;
            }
            if (line[0] == ':') continue; // commentaire / ping
            var colon = line.IndexOf(':');
            var field = colon < 0 ? line : line[..colon];
            var value = colon < 0 ? "" : line[(colon + 1)..].TrimStart(' ');
            if (field == "event") name = value;
            else if (field == "data")
            {
                if (data.Length > 0) data.Append('\n');
                data.Append(value);
            }
        }
        if (data.Length > 0) yield return new Message(name, data.ToString());
    }
}

internal static class LlmHttp
{
    public static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly Regex ApiKey = new(@"\b(sk|nvapi)-[A-Za-z0-9_-]{8,}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Envoie la requête en flux ; une réponse d'erreur devient une <see cref="LlmException"/> lisible (401/403 = problème de connexion).</summary>
    public static async Task<HttpResponseMessage> SendStreamAsync(HttpClient http, HttpRequestMessage request, string who, CancellationToken ct)
    {
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new LlmException($"{who} injoignable : {ex.Message}");
        }
        if (response.IsSuccessStatusCode) return response;
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var status = (int)response.StatusCode;
        var detail = ErrorText(body, status);
        var requestId = response.Headers.TryGetValues("x-request-id", out var requestIds) ? requestIds.FirstOrDefault() : null;
        if (requestId is null && response.Headers.TryGetValues("x-openai-request-id", out requestIds)) requestId = requestIds.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(requestId)) detail += $" (référence {requestId})";
        response.Dispose();
        // Gemini répond 400 (et non 401) pour une clé invalide : on reconnaît aussi son code d'erreur.
        var badKey = status is 401 or 403 || body.Contains("API_KEY_INVALID", StringComparison.Ordinal);
        var usage = UsageLimit.Parse(body);
        if (usage is not null) throw new LlmException($"{who} : {usage.Message}", status, authProblem: false, usage.ResetsIn);
        throw new LlmException($"{who} : {detail}", status, authProblem: badKey);
    }

    /// <summary>Le message d'erreur d'un corps JSON ({"error":{"message":…}} ou {"detail":…}), sinon le code HTTP.</summary>
    public static string ErrorText(string body, int status)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("error", out var error))
                {
                    if (error.ValueKind == JsonValueKind.String) return Redact(error.GetString()!);
                    if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
                    {
                        var message = m.GetString()!;
                        var code = error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                        return Redact(string.IsNullOrWhiteSpace(code) ? message : $"{message} (code {code})");
                    }
                }
                if (root.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String) return Redact(detail.GetString()!);
            }
        }
        catch (JsonException)
        {
        }
        return Redact($"erreur HTTP {status}");
    }

    internal static string Redact(string text) => ApiKey.Replace(text, m => m.Groups[1].Value + "-[masqué]");
}
