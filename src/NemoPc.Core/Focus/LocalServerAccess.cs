namespace NemoPc.Core.Focus;

/// <summary>
/// Qui peut lire le petit serveur local de l'app (<c>http://127.0.0.1:58734</c>) : avant le 15/11/2026, il répondait
/// <c>Access-Control-Allow-Origin: *</c>, donc n'importe quel site visité lisait la liste des sites bloqués et savait que Nemo
/// tournait. Maintenant :
/// - <c>/blocklist</c> et <c>/ping</c> : sans en-tête Origin (programme local, extension en arrière-plan), depuis une extension
///   de navigateur (<c>moz-extension://</c>, <c>chrome-extension://</c>) ou depuis le site Nemo configuré ; toute autre page
///   reçoit 403 ;
/// - <c>/open</c> : seulement le site Nemo configuré (<see cref="LocalOpenPolicy"/>) ;
/// - l'en-tête CORS renvoie l'origine autorisée elle-même, jamais <c>*</c> ;
/// - l'en-tête Host doit être l'adresse locale (protection contre le « DNS rebinding », en plus de http.sys).
/// Pure, testable.
/// </summary>
public static class LocalServerAccess
{
    public static bool IsExtensionOrigin(string? origin) =>
        origin is not null && (origin.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase)
                               || origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase));

    /// <summary>Host attendu : 127.0.0.1 ou localhost, sur le port du serveur.</summary>
    public static bool IsLocalHost(string? host, int port) =>
        host is not null && (host.Equals($"127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase) || host.Equals($"localhost:{port}", StringComparison.OrdinalIgnoreCase));

    /// <summary>Vrai si cette origine peut lire <paramref name="path"/> (méthode GET, ou pré-requête OPTIONS).</summary>
    public static bool MayRead(string? path, string? origin, string? serverUrl) => path switch
    {
        "/blocklist" or "/ping" => string.IsNullOrEmpty(origin) || IsExtensionOrigin(origin) || LocalOpenPolicy.IsAllowed(origin, serverUrl),
        "/open" => LocalOpenPolicy.IsAllowed(origin, serverUrl),
        _ => false,
    };

    /// <summary>La valeur de <c>Access-Control-Allow-Origin</c> à renvoyer, ou null pour ne pas en mettre.</summary>
    public static string? CorsOrigin(string? origin, string? serverUrl) =>
        IsExtensionOrigin(origin) || LocalOpenPolicy.IsAllowed(origin, serverUrl) ? origin : null;
}
