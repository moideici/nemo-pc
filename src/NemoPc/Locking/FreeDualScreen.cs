using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace NemoPc.Locking;

/// <summary>
/// Double écran HORS verrou (« Réviser maintenant », révision du jour) : mêmes rôles que pendant un verrou (voir DualCoordinator) —
/// la question dans la fenêtre de révision, le suivi et les outils (ou les documents d'une tâche complexe) en plein écran sur le plus
/// grand des autres écrans. Différences voulues : aucune couverture (l'autre écran reste à l'élève quand il regroupe), une 2e fenêtre
/// ordinaire (pas au-dessus de tout, dans la barre des tâches ; la fermer = tout regrouper), et c'est l'élève qui choisit : bouton
/// « 2 écrans » / « 1 écran » du bandeau, ou boutons « Sur 2 écrans » / « Tout sur cet écran » de la page. Son choix est retenu
/// pour les prochaines fenêtres (<see cref="FreeDualPrefs"/>). Décidé le 15/11/2026 : hors verrou, le 2e écran n'est pris que si l'élève
/// l'a demandé une fois (il peut y avoir autre chose dessus, rien ne l'oblige à réviser).
/// </summary>
internal static class FreeDualScreen
{
    public static DualCoordinator Attach(LockWindow window, string? serverUrl)
    {
        var closed = false;
        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        DualCoordinator dual = null!;
        dual = new DualCoordinator(window, serverUrl, new DualHost
        {
            Ended = () => closed,
            Suspended = () => window.WindowState == WindowState.Minimized || !window.IsVisible,
            MainScreen = () => window.Handle == IntPtr.Zero ? (Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0]).DeviceName : Forms.Screen.FromHandle(window.Handle).DeviceName,
            Locked = false,
            MergedChanged = merged => FreeDualPrefs.Save(split: !merged)
        }, merged: !FreeDualPrefs.Split);
        void Later() { debounce.Stop(); debounce.Start(); }
        debounce.Tick += (_, _) => { debounce.Stop(); dual.Apply(); };
        window.PageLoaded += dual.Apply;
        window.SessionEndReceived += dual.OnSessionEnd;
        window.DualToggleRequested += dual.Toggle;
        // La fenêtre de révision change d'écran : la 2e fenêtre passe sur un autre (jamais sur le même écran que la question).
        window.LocationChanged += (_, _) => Later();
        window.StateChanged += (_, _) =>
        {
            if (window.WindowState == WindowState.Minimized) { dual.Hide(); return; }
            dual.Show();
            Later();
        };
        // Écran branché ou débranché : même règle que pendant un verrou, sans couverture.
        EventHandler onDisplay = (_, _) => window.Dispatcher.BeginInvoke(() =>
        {
            if (closed) return;
            dual.ApplyBounds();
            Later();
        });
        SystemEvents.DisplaySettingsChanged += onDisplay;
        window.Closed += (_, _) =>
        {
            closed = true;
            debounce.Stop();
            SystemEvents.DisplaySettingsChanged -= onDisplay;
            dual.Close();
        };
        return dual;
    }
}

/// <summary>Choix « deux écrans » hors verrou, retenu sur ce PC (fichier du dossier de données ; absent = un seul écran).</summary>
internal static class FreeDualPrefs
{
    private static string File => Path.Combine(AppPaths.DataDir, "dual-screen.txt");

    public static bool Split
    {
        get
        {
            try { return System.IO.File.Exists(File) && System.IO.File.ReadAllText(File).Trim() == "split"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    public static void Save(bool split)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            System.IO.File.WriteAllText(File, split ? "split" : "single");
            Log.Info($"Double écran hors verrou : {(split ? "deux écrans" : "un seul écran")} retenu.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Choix du double écran non enregistré : " + ex.Message); }
    }
}
