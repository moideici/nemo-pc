using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NemoPc.Core.Security;

/// <summary>
/// Le canal entre l'app (droits de l'élève) et le surveillant du blocage de sites (compte SYSTEM, dossier protégé) : un tube
/// nommé local, une demande JSON d'une ligne, une réponse JSON d'une ligne. Rien d'autre n'entre dans le processus élevé :
/// pas de fichier d'un dossier de l'utilisateur, pas de variable d'environnement, pas d'argument choisi par l'élève.
/// </summary>
public static class HostsHelperProtocol
{
    public const string PipeName = "NemoPcHostsHelper";
    public const int Version = 1;
    /// <summary>Une demande plus grosse est refusée sans être lue jusqu'au bout.</summary>
    public const int MaxRequestBytes = 64 * 1024;

    public sealed record Request(
        [property: JsonPropertyName("v")] int V,
        [property: JsonPropertyName("op")] string Op,
        [property: JsonPropertyName("domains")] IReadOnlyList<string>? Domains);

    public sealed record Response(
        [property: JsonPropertyName("ok")] bool Ok,
        [property: JsonPropertyName("applied")] int Applied,
        [property: JsonPropertyName("rejected")] int Rejected,
        [property: JsonPropertyName("message")] string? Message);

    public static string ApplyRequest(IEnumerable<string> domains) =>
        JsonSerializer.Serialize(new Request(Version, "apply", domains.ToList()));

    public static string PingRequest() => JsonSerializer.Serialize(new Request(Version, "ping", null));

    /// <summary>Lit une demande ; null si elle est mal formée, d'une autre version, ou d'une opération inconnue.</summary>
    public static Request? ParseRequest(byte[] payload, int length)
    {
        if (length <= 0 || length > MaxRequestBytes) return null;
        try
        {
            var text = Encoding.UTF8.GetString(payload, 0, length).Trim();
            var request = JsonSerializer.Deserialize<Request>(text, new JsonSerializerOptions { MaxDepth = 4 });
            if (request is null || request.V != Version) return null;
            if (request.Op == "ping") return request with { Domains = null };
            if (request.Op != "apply" || request.Domains is null) return null;
            return request;
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or ArgumentException)
        {
            return null;
        }
    }

    public static string Serialize(Response response) => JsonSerializer.Serialize(response);

    public static Response? ParseResponse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxRequestBytes) return null;
        try { return JsonSerializer.Deserialize<Response>(text.Trim()); }
        catch (JsonException) { return null; }
    }
}
