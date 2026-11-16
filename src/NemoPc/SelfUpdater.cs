using System.Diagnostics;
using System.Windows;
using NemoPc.Core.Api;

namespace NemoPc;

/// <summary>
/// Le bouton « Mettre à jour » : télécharge le dernier build réussi du workflow CI (c'est ce que fait scripts/install.ps1, avec gh), l'installe puis relance l'app.
/// Le script est copié dans le dossier temporaire avant d'être lancé dans un PowerShell à part (il remplace les fichiers de l'app, scripts\install.ps1 compris),
/// puis l'app se ferme pour libérer ses fichiers. L'élève confirme toujours. Le surveillant du blocage (Program Files, compte SYSTEM) n'est touché que s'il change (une fenêtre UAC).
/// </summary>
internal static class SelfUpdater
{
    private static string? FindGh() => SelfUpdate.FindOnPath("gh.exe", Environment.GetEnvironmentVariable("PATH"),
        [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GitHub CLI"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "GitHub CLI")], File.Exists);

    private static string ResultPath => Path.Combine(AppPaths.DataDir, "update-result.json");

    /// <summary>Au démarrage : annonce le résultat de la dernière mise à jour (réussie, ou annulée avec retour à l'ancienne version), puis efface le fichier. Jamais bloquant.</summary>
    public static void AnnounceResult(Action<string, string> notify)
    {
        try
        {
            if (!File.Exists(ResultPath)) return;
            var result = UpdateResult.Parse(File.ReadAllText(ResultPath));
            File.Delete(ResultPath);
            if (result is not null) notify(result.Title, result.Text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Résultat de mise à jour illisible : " + ex.Message);
        }
    }

    /// <summary>Vrai si la mise à jour a été lancée (l'appelant ferme alors l'application) ; faux si elle n'a pas pu l'être (message déjà montré) ou si l'élève a renoncé.</summary>
    public static bool Start()
    {
        if (FindGh() is null)
        {
            Log.Warn("Mise à jour impossible : " + SelfUpdate.GhHelp);
            MessageBox.Show(SelfUpdate.UnavailableHelp, "Nemo — mise à jour", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        var script = Path.Combine(AppContext.BaseDirectory, "scripts", "install.ps1");
        if (!File.Exists(script))
        {
            Log.Warn("Mise à jour impossible : scripts\\install.ps1 introuvable à côté de l'application (le lancer depuis le dépôt nemo-pc).");
            MessageBox.Show(SelfUpdate.UnavailableHelp, "Nemo — mise à jour", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        var answer = MessageBox.Show("Nemo PC va télécharger la dernière version, l'installer, puis se relancer (tes réglages restent).\n\nLa mise à jour se fait sans fenêtre ; si la nouvelle version ne démarre pas, l'ancienne est remise en place. Une fenêtre Windows (UAC) apparaît seulement si le surveillant du blocage de sites doit être installé ou mis à jour. Continuer ?",
            "Nemo PC — mise à jour", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return false;
        try
        {
            var copy = Path.Combine(Path.GetTempPath(), "nemo-pc-update");
            Directory.CreateDirectory(copy);
            var runnable = Path.Combine(copy, "install.ps1");
            File.Copy(script, runnable, overwrite: true);
            var installDir = AppContext.BaseDirectory;
            // Sans fenêtre : le script tourne caché, garde l'ancienne version et la remet en place si la nouvelle ne démarre pas ; le résultat est annoncé au démarrage suivant (voir AnnounceResult).
            Process.Start(new ProcessStartInfo("powershell.exe", SelfUpdate.SilentArguments(runnable, installDir)) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = copy });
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
