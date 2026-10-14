namespace NemoPc.Core.Focus;

/// <summary>
/// Ce que « youtube.com » ou « Ryujinx.exe » (la valeur saisie sur /planning, voir <see cref="FocusLimit"/>) veut
/// dire concrètement pour nemo-pc : les domaines à écrire dans le fichier hosts, le nom de processus à fermer, le
/// mot à chercher dans le titre de la fenêtre au premier plan pour compter le temps passé sur un site. Pur, sans
/// accès système — testable.
/// </summary>
public static class LimitTargets
{
    // « bbc.co.uk » : le nom de marque est « bbc », pas « co » — suffixes à deux niveaux courants.
    private static readonly HashSet<string> SecondLevelSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "co", "com", "org", "net", "gov", "edu", "ac"
    };

    /// <summary>Nom de processus tel que <c>Process.ProcessName</c> le donne : sans chemin, sans « .exe ».</summary>
    public static string ProcessName(string value)
    {
        var name = (value ?? "").Trim().Trim('"');
        var slash = name.LastIndexOfAny(new[] { '\\', '/' });
        if (slash >= 0) name = name[(slash + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return name;
    }

    /// <summary>Nom d'hôte en minuscules : tolère une adresse complète collée telle quelle
    /// (« https://www.youtube.com/watch?v=… »), jamais le schéma, le chemin, le port ni l'identifiant.</summary>
    public static string Host(string value)
    {
        var host = (value ?? "").Trim().ToLowerInvariant();
        var scheme = host.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) host = host[(scheme + 3)..];
        var end = host.IndexOfAny(new[] { '/', '?', '#' });
        if (end >= 0) host = host[..end];
        var at = host.LastIndexOf('@');
        if (at >= 0) host = host[(at + 1)..];
        var colon = host.IndexOf(':');
        if (colon >= 0) host = host[..colon];
        return host.Trim('.', ' ');
    }

    /// <summary>Les domaines à bloquer dans hosts pour ce site : l'hôte lui-même ET sa variante avec/sans « www. »
    /// (hosts ne connaît pas de joker : « youtube.com » seul laisserait « www.youtube.com » ouvert).</summary>
    public static IReadOnlyList<string> Domains(string value)
    {
        var host = Host(value);
        if (host.Length == 0) return Array.Empty<string>();
        return host.StartsWith("www.", StringComparison.Ordinal) ? new[] { host, host[4..] } : new[] { host, "www." + host };
    }

    /// <summary>Le mot de marque d'un domaine (« youtube » pour « www.youtube.com »), cherché dans le titre de la
    /// fenêtre au premier plan ; vide si le domaine est inexploitable.</summary>
    public static string TitleKeyword(string value)
    {
        var labels = Host(value).Split('.', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (labels.Count > 1 && labels[0] == "www") labels.RemoveAt(0);
        if (labels.Count == 0) return "";
        if (labels.Count == 1) return labels[0];
        var i = labels.Count - 2;
        if (labels.Count >= 3 && SecondLevelSuffixes.Contains(labels[i])) i--;
        return labels[i];
    }

    /// <summary>Vrai si <paramref name="keyword"/> apparaît dans <paramref name="title"/> comme MOT entier (sans
    /// tenir compte de la casse) : « x » ne correspond pas à « Excel », « youtube » à « Video - YouTube ».</summary>
    public static bool TitleMatches(string title, string keyword)
    {
        if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(keyword)) return false;
        var from = 0;
        while (from <= title.Length - keyword.Length)
        {
            var at = title.IndexOf(keyword, from, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return false;
            var before = at == 0 || !char.IsLetterOrDigit(title[at - 1]);
            var afterAt = at + keyword.Length;
            var after = afterAt >= title.Length || !char.IsLetterOrDigit(title[afterAt]);
            if (before && after) return true;
            from = at + 1;
        }
        return false;
    }
}
