using System.Diagnostics;
using NemoPc.Core.Focus;

namespace NemoPc.Focus;

/// <summary>
/// Dit quelles limites de temps (voir <see cref="FocusLimit"/>) sont EN COURS D'USAGE à cet instant — la seule
/// partie du suivi qui touche à Windows, le décompte lui-même étant <see cref="LimitTracker"/> (pur).
///   • app : le processus a une fenêtre visible et non réduite dans la barre des tâches ;
///   • site : le titre de la fenêtre AU PREMIER PLAN contient le nom du site (« Vidéo - YouTube »). Heuristique
///     volontairement indépendante du navigateur (Zen, Edge, Chrome… sans extension), au prix de ne compter que
///     le site actuellement affiché — un onglet YouTube resté en arrière-plan n'est pas compté.
/// </summary>
internal static class LimitProbe
{
    public static HashSet<string> ActiveIds(IReadOnlyList<FocusLimit> limits)
    {
        var active = new HashSet<string>();

        var apps = limits.Where(l => l.IsApp).Select(l => (l.Id, Name: LimitTargets.ProcessName(l.Value))).Where(a => a.Name.Length > 0).ToList();
        if (apps.Count > 0)
        {
            var running = OpenWindowProcessNames();
            foreach (var app in apps)
                if (running.Contains(app.Name)) active.Add(app.Id);
        }

        var sites = limits.Where(l => l.IsSite).Select(l => (l.Id, Keyword: LimitTargets.TitleKeyword(l.Value))).Where(s => s.Keyword.Length > 0).ToList();
        if (sites.Count > 0)
        {
            var title = NativeMethods.WindowTitle(NativeMethods.GetForegroundWindow());
            foreach (var site in sites)
                if (LimitTargets.TitleMatches(title, site.Keyword)) active.Add(site.Id);
        }

        return active;
    }

    private static HashSet<string> OpenWindowProcessNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    var handle = process.MainWindowHandle;
                    if (handle == IntPtr.Zero || !NativeMethods.IsWindowVisible(handle) || NativeMethods.IsIconic(handle)) continue;
                    names.Add(process.ProcessName);
                }
                catch (Exception)
                {
                    // processus protégé ou terminé entre l'énumération et la lecture : ignoré, comme ProcessWatchdog
                }
            }
        }
        return names;
    }
}
