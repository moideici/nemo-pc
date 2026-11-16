using System.Diagnostics;
using System.Windows;
using NemoPc.Core.Api;
using NemoPc.Core.Storage;

namespace NemoPc;

/// <summary>
/// Le bouton « Installer » / « Mettre à jour » (revue du tour 2, C1 : plus d'outil de développeur) :
/// <list type="number">
/// <item>demande la dernière version au serveur Nemo avec le jeton du PC (GET /api/app/pc/latest) ;</item>
/// <item>télécharge le zip publié par la CI, vérifie sa taille et son SHA-256, refuse une version plus ancienne, l'extrait ;</item>
/// <item>lance le scripts\install.ps1 DU PAQUET VÉRIFIÉ avec -Source (sans gh) dans un PowerShell caché, puis l'app se ferme pour libérer ses fichiers.</item>
/// </list>
/// Le script revérifie chaque fichier contre manifest.json, garde l'ancienne version et la remet en place si la nouvelle ne démarre pas ; une fenêtre UAC
/// n'apparaît que si le surveillant du blocage de sites change. Si le serveur ne propose rien (404/503) et que gh est installé (poste de développeur),
/// l'ancien chemin (dernier build CI par gh) reste disponible. L'élève confirme toujours.
/// </summary>
internal static class SelfUpdater
{
    private static string? FindGh() => SelfUpdate.FindOnPath("gh.exe", Environment.GetEnvironmentVariable("PATH"),
        [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GitHub CLI"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "GitHub CLI")], File.Exists);

    private static string ResultPath => Path.Combine(AppPaths.DataDir, "update-result.json");

    private static int _running;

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

    private static void Show(string text, MessageBoxImage icon = MessageBoxImage.Information) =>
        MessageBox.Show(text, "Nemo PC — mise à jour", MessageBoxButton.OK, icon);

    /// <summary>Vrai si la mise à jour a été lancée (l'appelant ferme alors l'application) ; faux si elle n'a pas pu l'être (message déjà montré) ou si l'élève a renoncé.</summary>
    public static async Task<bool> StartAsync(AppConfig config, Action<string, string> notify, Func<bool> isLocked)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) { notify("Nemo", "La mise à jour est déjà en cours."); return false; }
        try
        {
            return await RunAsync(config, notify, isLocked);
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }

    private static async Task<bool> RunAsync(AppConfig config, Action<string, string> notify, Func<bool> isLocked)
    {
        var installed = UpdateState.ReadInstalled();
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        ReleaseInfo release;
        try
        {
            release = await ServerUpdate.GetLatestAsync(http, config.ServerUrl, config.Token, installed);
        }
        catch (UpdateFailedException ex)
        {
            Log.Warn(ex.Message);
            if (ex.ServerUnavailable && FindGh() is not null) return StartWithGh();
            Show(ex.StudentMessage);
            return false;
        }
        if (!ServerUpdate.IsNewer(installed, release))
        {
            Log.Info($"Mise à jour : déjà à jour ({installed} ≥ {release.Version}).");
            Show($"Nemo PC est déjà à jour (version {installed}).");
            return false;
        }
        var answer = MessageBox.Show($"Une mise à jour est prête : Nemo PC {release.Version}.\n\nNemo va la télécharger, vérifier qu'elle est intacte, l'installer puis se relancer (tes réglages restent). Si la nouvelle version ne démarre pas, l'ancienne est remise en place. Une fenêtre Windows (UAC) apparaît seulement si le surveillant du blocage de sites doit être installé ou mis à jour.\n\nInstaller maintenant ?",
            "Nemo PC — mise à jour", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return false;

        var work = Path.Combine(Path.GetTempPath(), "nemo-pc-update", release.Version);
        try
        {
            Directory.CreateDirectory(work);
            var zip = Path.Combine(work, "nemo-pc-win-x64.zip");
            notify("Nemo : mise à jour", $"Téléchargement de la version {release.Version}…");
            await ServerUpdate.DownloadVerifiedAsync(http, config.ServerUrl, config.Token, release, zip);
            Log.Info($"Mise à jour {release.Version} téléchargée, taille et SHA-256 vérifiés.");
            var package = ServerUpdate.ExtractPackage(zip, Path.Combine(work, "pkg"));
            var script = Path.Combine(package, "scripts", "install.ps1");
            var installDir = AppContext.BaseDirectory;
            // Une séance verrouillée a pu commencer pendant le téléchargement : le script arrêterait l'app, donc le verrou. On attend la fin.
            if (isLocked())
            {
                Show("Une séance verrouillée a commencé : la mise à jour se fera après. Reclique sur « Installer » à la fin de ta révision.");
                return false;
            }
            // Sans fenêtre : le script tourne caché, revérifie chaque fichier, garde l'ancienne version et la remet en place si la nouvelle ne démarre pas ;
            // le résultat est annoncé au démarrage suivant (voir AnnounceResult).
            Process.Start(new ProcessStartInfo("powershell.exe", ServerUpdate.SourceArguments(script, package, installDir)) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = work });
            Log.Info("Mise à jour lancée depuis le serveur : " + installDir);
            return true;
        }
        catch (UpdateFailedException ex)
        {
            Log.Warn(ex.Message);
            Show(ex.StudentMessage, MessageBoxImage.Warning);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Error("Mise à jour impossible", ex);
            Show("La mise à jour n'a pas pu démarrer : " + ex.Message, MessageBoxImage.Warning);
            return false;
        }
    }

    /// <summary>Poste de développeur seulement (le serveur ne propose pas de version, gh est là) : l'ancien chemin, dernier build CI réussi par gh.</summary>
    private static bool StartWithGh()
    {
        var script = Path.Combine(AppContext.BaseDirectory, "scripts", "install.ps1");
        if (!File.Exists(script))
        {
            Log.Warn("Mise à jour par gh impossible : scripts\\install.ps1 introuvable à côté de l'application.");
            Show(SelfUpdate.UnavailableHelp);
            return false;
        }
        var answer = MessageBox.Show("Le serveur ne propose pas de mise à jour. GitHub CLI est installé sur ce PC : installer le dernier build CI réussi (outil de développeur) ?",
            "Nemo PC — mise à jour", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return false;
        try
        {
            var copy = Path.Combine(Path.GetTempPath(), "nemo-pc-update");
            Directory.CreateDirectory(copy);
            var runnable = Path.Combine(copy, "install.ps1");
            File.Copy(script, runnable, overwrite: true);
            Process.Start(new ProcessStartInfo("powershell.exe", SelfUpdate.SilentArguments(runnable, AppContext.BaseDirectory)) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = copy });
            Log.Info("Mise à jour lancée par gh : " + AppContext.BaseDirectory);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Error("Mise à jour impossible", ex);
            Show("La mise à jour n'a pas pu démarrer : " + ex.Message, MessageBoxImage.Warning);
            return false;
        }
    }
}
