using System.Diagnostics;

namespace NemoPc.Focus;

/// <summary>
/// Mode inclusion (« école ») : ne laisse tourner que les apps de la liste blanche, ferme tout le
/// reste. Ne considère QUE les processus avec une vraie fenêtre visible
/// (<see cref="Process.MainWindowHandle"/> non nul) — règle de sécurité centrale : ça exclut de
/// facto la quasi-totalité des processus système/services (svchost, drivers, pilotes…), qui n'ont
/// jamais de fenêtre, sans avoir à maintenir une liste d'exclusion exhaustive et fragile.
/// </summary>
internal sealed class ProcessWatchdog
{
    /// <summary>Toujours épargnés, même hors liste blanche — courte, puisque la règle « fenêtre visible
    /// seulement » fait déjà l'essentiel du travail. `explorer` est aussi l'Explorateur de fichiers,
    /// explicitement demandé dans la liste blanche type : aucune tension entre les deux raisons de l'épargner.</summary>
    private static readonly HashSet<string> SystemExempt = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "NemoPc", "msedgewebview2"
    };

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> _lastLogged = new();
    private readonly int _session = Process.GetCurrentProcess().SessionId;
    private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>Jamais fermé : la courte liste ci-dessus, et tout ce que protège <see cref="Core.Focus.CriticalProcesses"/>
    /// (système, sécurité, accessibilité, dossier Windows, autre session).</summary>
    private bool IsProtected(Process process)
    {
        var name = process.ProcessName;
        if (SystemExempt.Contains(name)) return true;
        string? path = null;
        try { path = process.MainModule?.FileName; } catch (Exception) { /* processus protégé : le nom et la session suffisent */ }
        return Core.Focus.CriticalProcesses.IsProtected(name, path, process.SessionId, _session, WindowsDir);
    }

    /// <param name="allowedProcessNames">Valeurs des règles inclusion (voir FocusRule.Value), avec ou
    /// sans ".exe" — comparées à <see cref="Process.ProcessName"/> (qui n'a jamais l'extension).</param>
    public void Enforce(IReadOnlyList<string> allowedProcessNames)
    {
        var allowed = new HashSet<string>(allowedProcessNames.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        var windows = NativeMethods.TopWindows(); // une seule énumération, au lieu d'une par processus (MainWindowHandle)
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (!windows.Contains(process.Id)) continue; // pas de fenetre : jamais touche
                    var name = process.ProcessName;
                    if (allowed.Contains(name) || IsProtected(process)) continue;
                    process.Kill();
                    Log.Info($"Mode inclusion : fermeture de {name} (hors liste blanche).");
                }
                catch (Exception ex)
                {
                    // Processus protege, deja termine entre l'enumeration et l'action, ou droits insuffisants :
                    // ignore et continue la boucle — jamais interrompre l'application des autres processus pour un seul echec.
                    LogOnce(SafeName(process), ex);
                }
            }
        }
    }

    /// <summary>Ferme TOUS les processus portant l'un de ces noms (limite de temps écoulée sur une app, voir
    /// FocusLimit) — avec ou sans fenêtre, contrairement à <see cref="Enforce"/> : l'app est interdite, pas
    /// seulement « hors liste blanche ». Épargne toujours <see cref="SystemExempt"/> (une limite saisie par erreur
    /// sur « explorer » ne doit jamais couper le bureau).</summary>
    public void CloseByName(IReadOnlyList<string> processNames)
    {
        foreach (var name in processNames)
        {
            if (SystemExempt.Contains(name)) continue;
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        if (IsProtected(process)) continue;
                        process.Kill();
                        Log.Info($"Limite de temps : fermeture de {name} (temps du jour écoulé).");
                    }
                    catch (Exception ex)
                    {
                        LogOnce(name, ex);
                    }
                }
            }
        }
    }

    private void LogOnce(string name, Exception ex)
    {
        var now = DateTimeOffset.Now;
        if (_lastLogged.TryGetValue(name, out var last) && now - last < TimeSpan.FromMinutes(1)) return;
        _lastLogged[name] = now;
        Log.Warn($"Mode inclusion : impossible d'agir sur {name} : {ex.Message}");
    }

    private static string SafeName(Process process)
    {
        try { return process.ProcessName; } catch (Exception) { return $"pid {process.Id}"; }
    }

    private static string Normalize(string processNameOrExe) =>
        processNameOrExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processNameOrExe[..^4] : processNameOrExe;
}
