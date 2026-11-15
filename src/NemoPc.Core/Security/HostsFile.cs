namespace NemoPc.Core.Security;

/// <summary>
/// Réécriture pure du fichier <c>hosts</c> : retire TOUS les blocs Nemo (entre <see cref="StartMarker"/> et
/// <see cref="EndMarker"/>, même dupliqués ou laissés à moitié par une ancienne version), garde le reste tel quel, puis ajoute
/// un seul bloc avec les domaines voulus. Chaque domaine est revalidé ici (<see cref="HostsDomains.Normalize"/>) : même un
/// appelant fautif ne peut pas écrire autre chose que « 127.0.0.1 nom-valide ».
/// </summary>
public static class HostsFile
{
    public const string StartMarker = "# NEMO-FOCUS-START";
    public const string EndMarker = "# NEMO-FOCUS-END";

    public static List<string> Rewrite(IEnumerable<string> existingLines, IEnumerable<string> domains)
    {
        var lines = WithoutNemoBlocks(existingLines);
        var valid = HostsDomains.Sanitize(domains).Accepted;
        if (valid.Count == 0) return lines;
        lines.Add(StartMarker);
        foreach (var domain in valid) lines.Add("127.0.0.1 " + domain);
        lines.Add(EndMarker);
        return lines;
    }

    /// <summary>Le fichier sans aucune ligne Nemo. Un bloc fermé est retiré EN ENTIER (y compris une ligne qu'une ancienne
    /// version sans validation y aurait écrite). Un marqueur de début sans fin ne retire que les lignes au format Nemo qui le
    /// suivent (« 127.0.0.1 domaine ») : jamais une ligne de l'utilisateur. Un marqueur de fin isolé est retiré.</summary>
    public static List<string> WithoutNemoBlocks(IEnumerable<string> existingLines)
    {
        var lines = existingLines.ToList();
        var result = new List<string>();
        for (var i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed == EndMarker) continue;
            if (trimmed != StartMarker)
            {
                result.Add(lines[i]);
                continue;
            }
            var end = lines.FindIndex(i + 1, l => l.Trim() == EndMarker);
            var nextStart = lines.FindIndex(i + 1, l => l.Trim() == StartMarker);
            if (end > i && (nextStart < 0 || end < nextStart))
            {
                i = end; // bloc complet : tout ce qu'il contient part
                continue;
            }
            while (i + 1 < lines.Count && IsNemoEntry(lines[i + 1].Trim())) i++;
        }
        return result;
    }

    public static bool HasNemoBlock(IEnumerable<string> lines) => lines.Any(l => l.Trim() == StartMarker);

    private static bool IsNemoEntry(string trimmed) =>
        trimmed.StartsWith("127.0.0.1 ", StringComparison.Ordinal) && HostsDomains.Normalize(trimmed[10..]) is not null;
}
