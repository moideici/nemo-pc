namespace NemoPc.Core.Focus;

/// <summary>
/// Qui a le droit de demander à l'app d'ouvrir sa fenêtre (point <c>/open</c> du petit serveur local, bouton « Ouvrir l'app » du site) :
/// SEULEMENT une page du site Nemo configuré. Le serveur n'écoute que 127.0.0.1, mais n'importe quel site visité dans le navigateur peut
/// lui envoyer une requête ; sans cette règle, une page quelconque pourrait faire surgir la fenêtre en boucle. Pure, testable.
/// </summary>
public static class LocalOpenPolicy
{
    /// <summary>L'origine (« https://hôte[:port] ») d'une adresse, ou null si ce n'est pas une adresse http(s) absolue.</summary>
    public static string? OriginOf(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return null;
        return uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }

    /// <summary>Vrai si l'en-tête <c>Origin</c> de la requête est exactement celui du serveur Nemo configuré. Absent ou autre : refusé.</summary>
    public static bool IsAllowed(string? requestOrigin, string? serverUrl)
    {
        var expected = OriginOf(serverUrl);
        var actual = OriginOf(requestOrigin);
        return expected is not null && actual is not null && expected == actual;
    }
}
