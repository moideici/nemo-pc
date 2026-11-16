namespace NemoPc.Core.Locking;

/// <summary>
/// Séance du verrou jouée CONNECTÉE (nemo-https, revue de sécurité tour 3, C2) : le serveur ne confirme la fin d'une séance de
/// créneau que si ses résultats ont été postés par l'élève connecté (cookie de session). La première page d'exercice que le verrou
/// ouvre porte donc le jeton (<c>?key=</c>) : le serveur ouvre la session (cookie HttpOnly) et redirige aussitôt vers la même
/// adresse SANS le jeton. Seulement vers le serveur Nemo configuré, seulement pour une page d'exercice, jamais deux fois.
/// </summary>
public static class ExerciseSignIn
{
    /// <summary>L'adresse à ouvrir : <paramref name="url"/> avec <c>key</c> si c'est une page d'exercice du serveur Nemo, sinon telle quelle.</summary>
    public static string WithKey(string url, string? serverUrl, string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(serverUrl)) return url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var target) || !Uri.TryCreate(serverUrl, UriKind.Absolute, out var server)) return url;
        if (target.Scheme != server.Scheme || !string.Equals(target.Host, server.Host, StringComparison.OrdinalIgnoreCase) || target.Port != server.Port) return url;
        var path = target.AbsolutePath;
        if (!path.StartsWith("/exercise/", StringComparison.Ordinal) && !path.StartsWith("/fiche/", StringComparison.Ordinal)) return url;
        var query = target.Query.TrimStart('?');
        if (query.Split('&').Any(p => p.StartsWith("key=", StringComparison.Ordinal))) return url;
        var key = "key=" + Uri.EscapeDataString(token.Trim());
        var builder = new UriBuilder(target) { Query = query.Length == 0 ? key : query + "&" + key };
        return builder.Uri.AbsoluteUri;
    }
}
