namespace NemoPc.Core.Ai;

/// <summary>
/// L'accès de Phiby au disque tient dans UN dossier : jamais au-dessus, jamais ailleurs. Un chemin demandé par le modèle (donc imprévisible) est
/// résolu par rapport à ce dossier ; tout ce qui en sort — « .. », chemin absolu d'un autre disque, lien symbolique ou jonction qui renvoie plus loin — est refusé.
/// </summary>
public static class SafePath
{
    /// <summary>Le chemin complet voulu sous <paramref name="root"/>, ou null s'il en sort (ou si le dossier racine n'existe pas).</summary>
    public static string? Resolve(string root, string? requested)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return null;
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var wanted = string.IsNullOrWhiteSpace(requested) ? "." : requested.Trim().Trim('"');
        string full;
        try
        {
            full = Path.GetFullPath(Path.IsPathRooted(wanted) ? wanted : Path.Combine(rootFull, wanted));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
        full = Path.TrimEndingDirectorySeparator(full);
        if (!IsUnder(rootFull, full)) return null;
        return HasReparsePoint(rootFull, full) ? null : full;
    }

    public static bool IsUnder(string rootFull, string full) =>
        string.Equals(full, rootFull, StringComparison.OrdinalIgnoreCase) ||
        full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Un composant du chemin (entre la racine et la cible) est un lien symbolique ou une jonction : on ne le suit pas.</summary>
    private static bool HasReparsePoint(string rootFull, string full)
    {
        var current = full;
        while (current.Length > rootFull.Length)
        {
            try
            {
                if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return true;
            }
            current = Path.GetDirectoryName(current) ?? rootFull;
        }
        return false;
    }

    /// <summary>Le chemin à montrer au modèle : relatif au dossier, avec des « / ».</summary>
    public static string Relative(string root, string full) =>
        Path.GetRelativePath(Path.GetFullPath(root), full).Replace('\\', '/');
}
