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
    /// Un argument de <c>powershell.exe -File</c> : guillemets DOUBLES. Les apostrophes de <see cref="Quote"/> ne valent qu'à l'intérieur de -Command ;
    /// avec -File elles font partie du chemin et le script ne démarre pas (la mise à jour fermait l'app sans rien installer).
    /// Un chemin Windows ne contient jamais de guillemet.
    /// </summary>
    public static string FileArgument(string value) => "\"" + value + "\"";

    /// <summary>
    /// Les arguments de powershell.exe : lance le script dans le dossier d'installation et, en cas d'échec, GARDE la fenêtre ouverte avec le message (sans cela
    /// « gh pas connecté » se lirait en un éclair avant la fermeture de la fenêtre).
    /// </summary>
    public static string PowerShellArguments(string scriptPath, string installDir) =>
        "-NoProfile -ExecutionPolicy Bypass -Command \"" +
        $"try {{ & {Quote(scriptPath)} -InstallDir {Quote(installDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))} }} catch {{ Write-Host $_.Exception.Message -ForegroundColor Red; Read-Host 'Appuie sur Entrée pour fermer' }}\"";

    /// <summary>
    /// Les arguments de powershell.exe pour une mise à jour SANS fenêtre : le script tourne caché avec -Silent (pas de question, le résultat est écrit dans update-result.json
    /// et annoncé par l'app au démarrage suivant ; un échec de copie ou de démarrage remet l'ancienne version en place).
    /// </summary>
    public static string SilentArguments(string scriptPath, string installDir) =>
        $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File {FileArgument(scriptPath)} -InstallDir {FileArgument(installDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))} -Silent";

    /// <summary>
    /// Ce que voit l'élève quand la mise à jour automatique n'est pas possible sur ce PC (revue du tour 2, C1) : une phrase simple, sans
    /// consigne de développeur. La marche à suivre (gh, winget, scripts\install.ps1) est dans le README, pour l'adulte qui gère Nemo.
    /// </summary>
    public const string UnavailableHelp = "Nemo ne peut pas se mettre à jour tout seul sur ce PC. Demande à ton parent (ou à la personne qui gère Nemo) de l'installer : tout est expliqué pour lui.";

    /// <summary>La marche à suivre technique (journal seulement, jamais montrée à l'élève).</summary>
    public const string GhHelp = "La mise à jour automatique télécharge le dernier build avec gh (GitHub CLI), qui n'est pas installé (ou pas connecté). Dans PowerShell : « winget install GitHub.cli », puis « gh auth login » (le dépôt nemo-pc est privé), puis clique de nouveau sur « Mettre à jour ».";
}

/// <summary>Le résultat de la dernière mise à jour (<c>update-result.json</c>, écrit par scripts/install.ps1 -Silent) : l'app l'annonce au démarrage suivant, puis l'efface.</summary>
public sealed record UpdateResult(bool Ok, string Message, string Version)
{
    public static UpdateResult? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json.TrimStart('﻿'));
            var r = doc.RootElement;
            if (r.ValueKind != System.Text.Json.JsonValueKind.Object || !r.TryGetProperty("ok", out var ok) || ok.ValueKind is not (System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)) return null;
            string Str(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() ?? "" : "";
            return new UpdateResult(ok.GetBoolean(), Str("message"), Str("version"));
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Le texte de la notification : la version installée, ou la raison du retour en arrière.</summary>
    public string Title => Ok ? "Nemo PC est à jour" : "Mise à jour annulée";

    public string Text => Ok
        ? (Version.Length > 0 ? $"Version {Version.Split(' ')[0]} installée." : "La dernière version est installée.")
        : (Message.Length > 0 ? Message : "L'ancienne version a été remise en place.");
}
