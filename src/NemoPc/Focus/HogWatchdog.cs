using System.Diagnostics;
using System.Windows.Threading;
using NemoPc.Core.Focus;

namespace NemoPc.Focus;

/// <summary>
/// Pendant un verrou, ferme ce qui tourne « à vie » derrière la page de révision : jeux, programmes qui chauffent le PC sans fin
/// (règle dans <see cref="HogPolicy"/>). Une passe toutes les 30 s, la première 20 s après le début du verrou (le temps de
/// voir si le programme se termine seul). Fermeture douce (CloseMainWindow), forcée seulement à la passe suivante si le
/// processus est encore là (lui seul, jamais son arbre). Jamais touchés : <see cref="CriticalProcesses"/> (système, sécurité,
/// accessibilité, dossier Windows, autre session) et un nom de processus par ligne dans <c>hog-exceptions.txt</c>.
/// </summary>
internal sealed class HogWatchdog : IDisposable
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer _first = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly HogPolicy _policy;
    private readonly Dictionary<int, (TimeSpan Cpu, DateTime At)> _last = new();
    private readonly int _self = Environment.ProcessId;
    private bool _busy;

    public HogWatchdog()
    {
        _policy = new HogPolicy(ReadExceptions(), currentSession: Process.GetCurrentProcess().SessionId,
            windowsDir: Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        _timer.Tick += (_, _) => Pass();
        _first.Tick += (_, _) => { _first.Stop(); Pass(); _timer.Start(); };
    }

    public void Start() => _first.Start();

    public void Stop()
    {
        _first.Stop();
        _timer.Stop();
    }

    public void Dispose() => Stop();

    private static string[] ReadExceptions()
    {
        try { return File.Exists(AppPaths.HogExceptions) ? File.ReadAllLines(AppPaths.HogExceptions).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToArray() : []; }
        catch (IOException) { return []; }
    }

    private void Pass()
    {
        if (_busy) return;
        _busy = true;
        // Hors du fil d'interface : énumérer les processus et lire leurs chemins peut prendre un moment.
        _ = Task.Run(() =>
        {
            try { Scan(); }
            catch (Exception ex) { Log.Warn("Surveillance des processus lourds : " + ex.Message); }
            finally { _busy = false; }
        });
    }

    private void Scan()
    {
        var now = DateTime.UtcNow;
        var cores = Math.Max(1, Environment.ProcessorCount);
        var samples = new List<ProcSample>();
        var live = new Dictionary<int, Process>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == _self || p.Id <= 4) { p.Dispose(); continue; }
                var cpu = p.TotalProcessorTime;
                double percent = 0;
                if (_last.TryGetValue(p.Id, out var prev) && (now - prev.At).TotalSeconds > 1)
                    percent = Math.Clamp((cpu - prev.Cpu).TotalSeconds / ((now - prev.At).TotalSeconds * cores) * 100, 0, 100);
                _last[p.Id] = (cpu, now);
                string? path = null;
                try { path = p.MainModule?.FileName; } catch { /* processus protégé : pas de chemin, le nom reste */ }
                samples.Add(new ProcSample(p.Id, p.ProcessName, path, p.MainWindowHandle != IntPtr.Zero, percent, p.SessionId));
                live[p.Id] = p;
            }
            catch { p.Dispose(); }
        }
        foreach (var gone in _last.Keys.Where(k => !live.ContainsKey(k)).ToList()) _last.Remove(gone);
        try
        {
            foreach (var v in _policy.Evaluate(samples))
            {
                if (!live.TryGetValue(v.Pid, out var proc)) continue;
                try
                {
                    if (v.Escalate)
                    {
                        // Ce processus seul, jamais son arbre : un descendant peut être un outil ou un processus protégé.
                        proc.Kill(entireProcessTree: false);
                        Log.Info($"Session : {v.Name} fermé de force ({v.Detail}).");
                    }
                    else
                    {
                        var closed = proc.CloseMainWindow();
                        Log.Info($"Session : fermeture demandée à {v.Name} ({v.Detail}){(closed ? "" : " — pas de fenêtre à fermer, arrêt forcé à la prochaine passe")}.");
                    }
                }
                catch (Exception ex) { Log.Warn($"Session : impossible de fermer {v.Name} : {ex.Message}"); }
            }
        }
        finally { foreach (var p in live.Values) p.Dispose(); }
    }
}
