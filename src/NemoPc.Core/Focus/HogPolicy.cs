namespace NemoPc.Core.Focus;

/// <summary>Un processus vu à un instant : la mesure vient de l'app (Process), la décision d'ici (testable sans Windows).</summary>
/// <param name="SessionId">Session Windows du processus (-1 = inconnue) : hors de la session de l'élève, jamais touché.</param>
public readonly record struct ProcSample(int Pid, string Name, string? Path, bool HasWindow, double CpuPercent, int SessionId = -1);

public enum HogReason { Game, SustainedHeavy }

/// <param name="Escalate">Vrai : la fermeture douce n'a pas suffi, on peut forcer.</param>
public readonly record struct HogVerdict(int Pid, string Name, HogReason Reason, string Detail, bool Escalate);

/// <summary>
/// Pendant un verrou, personne ne peut utiliser ce qui tourne derrière la page de révision : un jeu laissé ouvert, un onglet qui
/// calcule en boucle ne servent à rien et chauffent le PC jusqu'à la fin (ou « à vie » si rien ne les arrête). Cette règle choisit
/// quoi fermer, sans jamais toucher au système, à Nemo, ni aux outils de travail :
/// - un JEU (dossier d'une boutique de jeux, ou nom connu) : fermé dès que le verrou est établi ;
/// - tout autre processus AVEC fenêtre qui reste lourd (CPU soutenu) plusieurs mesures de suite : fermeture douce d'abord
///   (le programme peut proposer d'enregistrer), puis forcée seulement s'il tourne encore et reste lourd.
/// Les noms listés dans le fichier d'exceptions de l'élève ne sont jamais touchés, ni rien de ce que protège
/// <see cref="CriticalProcesses"/> (système, sécurité, accessibilité, dossier Windows, autre session).
/// </summary>
public sealed class HogPolicy
{
    /// <summary>Jamais touchés : système, sécurité, Nemo et son affichage, outils de travail et assistants.</summary>
    public static readonly IReadOnlySet<string> Protected = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "winlogon", "csrss", "lsass", "services", "svchost", "system", "idle", "registry", "smss", "wininit",
        "fontdrvhost", "sihost", "taskhostw", "ctfmon", "searchhost", "searchindexer", "startmenuexperiencehost", "shellexperiencehost",
        "textinputhost", "applicationframehost", "runtimebroker", "audiodg", "securityhealthservice", "securityhealthsystray",
        "msmpeng", "nissrv", "mpdefendercoreservice", "taskmgr", "nemopc", "msedgewebview2", "conhost", "cmd", "powershell", "pwsh",
        "windowsterminal", "devenv", "code", "cursor", "idea64", "rider64", "pycharm64", "webstorm64", "claude", "codex", "node", "dotnet",
        "git", "ollama", "obs64"
    };

    /// <summary>Sous-chaînes de chemin typiques des jeux (boutiques et lanceurs).</summary>
    public static readonly string[] GamePathFragments =
    [
        @"\steamapps\common\", @"\epic games\", @"\gog galaxy\games\", @"\gog games\", @"\riot games\", @"\ubisoft game launcher\games\",
        @"\battle.net\", @"\xboxgames\", @"\ea games\", @"\origin games\", @"\rockstar games\", @"\minecraft"
    ];

    /// <summary>Noms de jeux ou de lanceurs courants quand le chemin ne dit rien (installation hors dossier standard).</summary>
    public static readonly IReadOnlySet<string> GameNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "valorant", "valorant-win64-shipping", "leagueclient", "league of legends", "fortniteclient-win64-shipping", "csgo", "cs2", "dota2",
        "javaw-minecraft", "minecraft", "robloxplayerbeta", "gta5", "rocketleague", "overwatch", "apexlegends", "r5apex", "eldenring",
        "steam", "steamwebhelper", "epicgameslauncher", "riotclientservices", "battle.net"
    };

    public const double DefaultHeavyCpu = 50;
    public const int DefaultHeavySamples = 6; // 6 mesures de 30 s = 3 minutes soutenues

    private readonly HashSet<string> _exceptions;
    private readonly double _heavyCpu;
    private readonly int _heavySamples;
    private readonly Dictionary<int, int> _heavyRuns = new();
    private readonly HashSet<int> _softClosed = new();
    private readonly int _currentSession;
    private readonly string? _windowsDir;

    /// <param name="currentSession">Session Windows de l'app (-1 = ne pas contrôler la session).</param>
    /// <param name="windowsDir">Dossier Windows (null = ne pas contrôler le chemin).</param>
    public HogPolicy(IEnumerable<string>? exceptions = null, double heavyCpu = DefaultHeavyCpu, int heavySamples = DefaultHeavySamples,
        int currentSession = -1, string? windowsDir = null)
    {
        _currentSession = currentSession;
        _windowsDir = windowsDir;
        _exceptions = new HashSet<string>((exceptions ?? []).Select(Normalize).Where(n => n.Length > 0), StringComparer.OrdinalIgnoreCase);
        _heavyCpu = heavyCpu;
        _heavySamples = Math.Max(1, heavySamples);
    }

    public static string Normalize(string name)
    {
        var n = (name ?? "").Trim();
        return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;
    }

    public static bool IsGame(ProcSample s)
    {
        if (GameNames.Contains(s.Name)) return true;
        if (string.IsNullOrEmpty(s.Path)) return false;
        var p = s.Path.Replace('/', '\\');
        return GamePathFragments.Any(f => p.Contains(f, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Une passe (appelée toutes les ~30 s). Les verdicts ne portent que sur des processus à fermer MAINTENANT.</summary>
    public IReadOnlyList<HogVerdict> Evaluate(IReadOnlyList<ProcSample> samples)
    {
        var verdicts = new List<HogVerdict>();
        var alive = new HashSet<int>();
        foreach (var s in samples)
        {
            alive.Add(s.Pid);
            if (Protected.Contains(s.Name) || _exceptions.Contains(s.Name)
                || CriticalProcesses.IsProtected(s.Name, s.Path, s.SessionId, _currentSession, _windowsDir)) continue;
            if (IsGame(s))
            {
                // Un jeu n'a aucune raison de survivre au verrou : fermeture douce, puis forcée à la passe suivante s'il est encore là.
                var again = !_softClosed.Add(s.Pid);
                verdicts.Add(new HogVerdict(s.Pid, s.Name, HogReason.Game, "jeu en arrière-plan pendant la session", Escalate: again));
                continue;
            }
            if (!s.HasWindow) { _heavyRuns.Remove(s.Pid); continue; }
            if (s.CpuPercent < _heavyCpu) { _heavyRuns.Remove(s.Pid); _softClosed.Remove(s.Pid); continue; }
            var runs = _heavyRuns.GetValueOrDefault(s.Pid) + 1;
            _heavyRuns[s.Pid] = runs;
            if (runs < _heavySamples) continue;
            var escalate = !_softClosed.Add(s.Pid);
            verdicts.Add(new HogVerdict(s.Pid, s.Name, HogReason.SustainedHeavy, $"{s.CpuPercent:0} % du processeur depuis {runs / 2:0.#} min", escalate));
        }
        foreach (var pid in _heavyRuns.Keys.Where(k => !alive.Contains(k)).ToList()) _heavyRuns.Remove(pid);
        _softClosed.RemoveWhere(pid => !alive.Contains(pid));
        return verdicts;
    }
}
