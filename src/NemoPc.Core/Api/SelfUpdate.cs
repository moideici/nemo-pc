namespace NemoPc.Core.Api;

/// <summary>
/// Les petits calculs de la mise à jour automatique (bouton « Mettre à jour ») : trouver gh (GitHub CLI) et fabriquer la ligne de commande qui lance
/// scripts/install.ps1 dans un PowerShell à part. Pur : testable sans processus.
/// </summary>
public static class SelfUpdate
{
    /// <summary>Où est <paramref name="exe"/> : les dossiers du PATH puis les emplacements habituels (gh est souvent installé après le démarrage de la session).</summary>
    public static string? FindOnPath(string exe, string? pathVariable, IEnumerable<string> extraFolders, Func<string, bool> exists)
    {
        var folders = (pathVariable ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Concat(extraFolders);
        foreach (var folder in folders)
        {
            try
            {
                var candidate = Path.Combine(folder.Trim('"'), exe);
                if (exists(candidate)) return candidate;
            }
            catch (ArgumentException)
            {
                // entrée de PATH illisible : on passe à la suivante
            }
        }
        return null;
    }

    /// <summary>Entre apostrophes pour PowerShell (une apostrophe dans le chemin est doublée).</summary>
    public static string Quote(string value) => "'" + value.Replace("'", "''") + "'";

    /// <summary>
    /// Les arguments de powershell.exe : lance le script dans le dossier d'installation et, en cas d'échec, GARDE la fenêtre ouverte avec le message (sans cela
    /// « gh pas connecté » se lirait en un éclair avant la fermeture de la fenêtre).
    /// </summary>
    public static string PowerShellArguments(string scriptPath, string installDir) =>
        "-NoProfile -ExecutionPolicy Bypass -Command \"" +
        $"try {{ & {Quote(scriptPath)} -InstallDir {Quote(installDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))} }} catch {{ Write-Host $_.Exception.Message -ForegroundColor Red; Read-Host 'Appuie sur Entrée pour fermer' }}\"";

    public const string GhHelp = "La mise à jour automatique télécharge le dernier build avec gh (GitHub CLI), qui n'est pas installé (ou pas connecté). Dans PowerShell : « winget install GitHub.cli », puis « gh auth login » (le dépôt nemo-pc est privé), puis clique de nouveau sur « Mettre à jour ».";
}
