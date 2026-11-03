using System.Diagnostics;
using System.Windows;
using NemoPc.Core.Api;

namespace NemoPc;

/// <summary>
/// Le bouton « Mettre à jour » : télécharge le dernier build réussi du workflow CI (c'est ce que fait scripts/install.ps1, avec gh), l'installe puis relance l'app.
/// Le script est copié dans le dossier temporaire avant d'être lancé dans un PowerShell à part (il remplace les fichiers de l'app, scripts\install.ps1 compris),
/// puis l'app se ferme pour libérer ses fichiers. L'élève confirme toujours : le script arrête aussi le surveillant du blocage, qui tourne en administrateur.
/// </summary>
internal static class SelfUpdater
{
    private static string? FindGh() => SelfUpdate.FindOnPath("gh.exe", Environment.GetEnvironmentVariable("PATH"),
        [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GitHub CLI"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "GitHub CLI")], File.Exists);

    /// <summary>Vrai si la mise à jour a été lancée (l'appelant ferme alors l'application) ; faux si elle n'a pas pu l'être (message déjà montré) ou si l'élève a renoncé.</summary>
    public static bool Start()
    {
        if (FindGh() is null)
        {
            MessageBox.Show(SelfUpdate.GhHelp, "Nemo PC — mise à jour", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        var script = Path.Combine(AppContext.BaseDirectory, "scripts", "install.ps1");
        if (!File.Exists(script))
        {
            MessageBox.Show("Le script d'installation est introuvable à côté de l'application. Lance scripts\\install.ps1 depuis le dépôt nemo-pc.", "Nemo PC — mise à jour", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        var answer = MessageBox.Show("Nemo PC va télécharger la dernière version, l'installer, puis se relancer (tes réglages restent).\n\nUne fenêtre PowerShell montre l'avancement. Le blocage de sites est interrompu quelques secondes. Continuer ?",
            "Nemo PC — mise à jour", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return false;
        try
        {
            var copy = Path.Combine(Path.GetTempPath(), "nemo-pc-update");
            Directory.CreateDirectory(copy);
            var runnable = Path.Combine(copy, "install.ps1");
            File.Copy(script, runnable, overwrite: true);
            var installDir = AppContext.BaseDirectory;
            Process.Start(new ProcessStartInfo("powershell.exe", SelfUpdate.PowerShellArguments(runnable, installDir)) { UseShellExecute = true, WorkingDirectory = copy });
            Log.Info("Mise à jour lancée : " + installDir);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Error("Mise à jour impossible", ex);
            MessageBox.Show("La mise à jour n'a pas pu démarrer : " + ex.Message, "Nemo PC — mise à jour", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }
}
