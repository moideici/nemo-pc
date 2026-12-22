using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using NemoPc.Core.Ai;
using NemoPc.Core.Api;
using NemoPc.Core.Assistants;
using NemoPc.Core.Homework;
using NemoPc.Core.Homework.Bridge;
using NemoPc.Core.Layout;
using Forms = System.Windows.Forms;

namespace NemoPc.Jacob;

/// <summary>
/// Jacob, le mode Devoirs de Phiby : le raccourci global (Ctrl+Alt+J par défaut), le bouton « Devoirs » de l'accueil et le menu de la barre des tâches ouvrent (ou cachent) sa fenêtre ;
/// ce contrôleur la pose selon les écrans (<see cref="PanelLayout"/>), la suit quand les écrans bougent (événement Windows regroupé 400 ms, comme le double écran de séance), relie la page
/// au moteur (<see cref="JacobEngine"/>), prévient l'élève quand une relecture est prête (notification Windows, sans son voulu, jamais pendant un verrou) et se retire pendant un verrou de
/// révision ou une séance ouverte (comme Phiby : l'élève est censé réviser). La logique est dans NemoPc.Core (testée) ; ici, seulement Windows.
/// </summary>
internal sealed class JacobController : IJacobHost, IDisposable
{
    private readonly TrayController _tray;
    private readonly Func<bool> _isLocked;
    private readonly Func<bool> _sessionOpen;
    private readonly Func<Task<string?>> _studentName;
    private readonly Func<Task<NextExam?>> _nextExam;
    private readonly Action<string> _openSection;
    private readonly GlobalHotkey _hotkey = new();
    private readonly PhibyEnvironment _env = new();
    private readonly IPhibyApprover _editApprover = new JacobEditApprover();
    private readonly HomeworkStore _store = new(AppPaths.JacobHomework);
    private readonly ResilientToolSource _nemo;
    private readonly JacobEngine _engine;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _displayDebounce = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DispatcherTimer _pushTimer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    private readonly HashSet<string> _chatDirty = [];
    private JacobWindow? _window;
    private Task? _windowReady;
    private PanelPlan? _plan;
    private bool _stateDirty;
    private bool _resumeAfterBlock;
    private bool _unavailableNotified;
    private IReadOnlyList<ExamHint> _exams = [];
    private DateTime _examsAt;
    private IReadOnlyList<BuildAttempt>? _attempts;
    private DateTime _attemptsAt;
    private int? _dragWidthDip;
    private bool _disposed;
    // Le pont vers les sites de Claude et de ChatGPT (plan §7) : ouvert seulement quand un site est choisi, que Jacob a servi depuis moins de deux heures et qu'aucun verrou n'est en cours.
    private static readonly TimeSpan BridgeIdle = TimeSpan.FromHours(2);
    private readonly SiteExchange _exchange = new();
    private readonly JacobSiteWindow _siteWindow;
    private readonly PcBridgeExecutor _executor;
    private PcBridgeClient? _bridge;
    private DateTime? _bridgeUsedAt;
    private string? _bridgeHalt;
    private DateTime _lastReadNotice;

    public JacobController(TrayController tray, Func<bool> isLocked, Func<bool> sessionOpen, Func<Task<string?>> studentName, Func<Task<NextExam?>> nextExam, Action<string> openSection)
    {
        _tray = tray;
        _isLocked = isLocked;
        _sessionOpen = sessionOpen;
        _studentName = studentName;
        _nextExam = nextExam;
        _openSection = openSection;
        // Les outils du serveur Nemo : la lecture des devoirs, les cours en lecture seule pour l'IA, et le seul outil d'écriture de Jacob (« je suis bloqué »), appelé par le code, jamais par le modèle.
        _nemo = new ResilientToolSource(async ct =>
        {
            var mcp = AiRuntime.CreateNemoMcp(name => PhibyPrompt.IsReadOnlyNemoTool(name) || name == "devoirs_pistes_revision");
            await mcp.ConnectAsync(ct).ConfigureAwait(false);
            return mcp;
        });
        var assistant = new NativeJacobAssistant(Attempts, () => JacobSettings.Current.Rights, _env, () => AiRuntime.Prefs.Phiby.CoursesFolder, () => _nemo,
            approver: _editApprover, backupFolder: () => AppPaths.PhibyBackups);
        _siteWindow = new JacobSiteWindow(() => JacobSettings.Current.Assistant == JacobSites.ChatGpt ? AssistantSite.ChatGpt : AssistantSite.Claude);
        _siteWindow.NeedsStudent += OnSiteNeedsStudent;
        var sites = JacobSites.All.ToDictionary(s => s.Id, s => (IJacobAssistant)new SiteJacobAssistant(s.Id, BridgeStatus, _siteWindow, _exchange, () => JacobSettings.Current.Rights,
            () => !string.IsNullOrWhiteSpace(AiRuntime.Prefs.Phiby.CoursesFolder), question => _engine!.ItemOfPlanQuestion(question)));
        _engine = new JacobEngine(new HomeworkService(new McpHomeworkSource(_nemo), _store), _store, () => sites.TryGetValue(JacobSettings.Current.Assistant, out var site) ? site : assistant, () => JacobSettings.Current,
            change => JacobSettings.Update(change, notify: false), this, () => DateTimeOffset.Now, AddNotionAsync, () => _exams, () => _name,
            LayoutInfo, () => new JacobLook(Charte.IsDark, "#2563EB", !Motion.Enabled), () => HotkeyText);
        _executor = new PcBridgeExecutor(() => JacobSettings.Current.Rights, _isLocked,
            permissions => new PhibyTools(permissions, () => AiRuntime.Prefs.Phiby.CoursesFolder, _env,
                approver: _editApprover, backupFolder: () => AppPaths.PhibyBackups),
            _exchange, rights => new { jacob = _engine.BridgeState(rights), demandes = _exchange.Describe() }, BridgeImage.Shrink, OnBridgeRead);
        _engine.Changed += () => Application.Current?.Dispatcher.BeginInvoke(MarkDirty);
        _engine.ChatChanged += id => Application.Current?.Dispatcher.BeginInvoke(() => { _chatDirty.Add(id); _pushTimer.Start(); });
        _pushTimer.Tick += (_, _) => FlushPush();
        _displayDebounce.Tick += (_, _) => { _displayDebounce.Stop(); Replan(); };
        _hotkey.Pressed += () => Application.Current.Dispatcher.BeginInvoke(Toggle);
        JacobSettings.Changed += () => Application.Current.Dispatcher.BeginInvoke(OnSettingsChanged);
        AiRuntime.Changed += () => Application.Current.Dispatcher.BeginInvoke(MarkDirty);
        Charte.ThemeChanged += () => Application.Current.Dispatcher.BeginInvoke(MarkDirty);
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
    }

    private string? _name;

    /// <summary>Le raccourci en clair pour le menu (« Ctrl+Alt+J »), vide s'il n'y en a pas.</summary>
    public string HotkeyText => Hotkey.TryParse(JacobSettings.Current.Shortcut, out var hotkey) ? hotkey.Display() : "";

    public bool HotkeyActive { get; private set; }

    public void Start()
    {
        ApplyHotkey(notify: true);
        _watch.Tick += (_, _) => Watch();
        _watch.Start();
    }

    // ------------------------------------------------------------------ l'IA : la chaîne de fournisseurs

    /// <summary>
    /// Les fournisseurs à essayer. « Automatique » : celui de Phiby d'abord, puis les autres déjà connectés (même chaîne que les séances en arrière-plan, <see cref="NativePolicy"/>).
    /// Un fournisseur CHOISI dans les réglages de Jacob est le seul utilisé : le devoir de l'élève ne part jamais vers un autre modèle que celui qu'il a désigné.
    /// </summary>
    private IReadOnlyList<BuildAttempt> Attempts()
    {
        if (_attempts is not null && DateTime.UtcNow - _attemptsAt < TimeSpan.FromSeconds(4)) return _attempts;
        var jacob = JacobSettings.Current;
        var prefs = AiRuntime.Prefs;
        var first = jacob.Assistant == "auto" ? prefs.Phiby.Provider : jacob.Assistant;
        var chain = jacob.Assistant == "auto"
            ? NativePolicy.Chain(prefs with { SiteOnly = false, SessionProvider = first }, AiRuntime.IsReady)
            : AiRuntime.IsReady(first) ? [first] : [];
        var attempts = new List<BuildAttempt>();
        foreach (var id in chain)
        {
            if (AiProviders.Find(id) is not { } info || AiRuntime.CreateClient(id) is not { } client) continue;
            attempts.Add(new BuildAttempt(id, info.Label.Split(' ')[0], client, AiRuntime.ChoiceFor(id)));
        }
        _attemptsAt = DateTime.UtcNow;
        return _attempts = attempts;
    }

    /// <summary>« Je suis bloqué » : l'outil du serveur ajoute la notion au carnet d'erreurs. Renvoie null si c'est fait, sinon la phrase à montrer à l'élève.</summary>
    private async Task<string?> AddNotionAsync(string subject, string notion, string? note, CancellationToken ct)
    {
        try
        {
            // Les bornes du schéma du serveur (matière 60, notion 80, note 200) ; « note » absente plutôt que nulle (le schéma refuserait null).
            static string Cut(string text, int max) => text.Length <= max ? text : text[..max];
            var fields = new Dictionary<string, string> { ["subject"] = Cut(subject, 60), ["notion"] = Cut(notion, 60) };
            if (!string.IsNullOrWhiteSpace(note)) fields["note"] = Cut(note, 200);
            var args = JsonSerializer.Serialize(fields);
            var outcome = await _nemo.CallAsync("devoirs_pistes_revision", args, ct);
            if (!outcome.IsError) return null;
            Log.Warn("Jacob : notion à revoir refusée par le serveur : " + (outcome.Text.Length > 160 ? outcome.Text[..160] : outcome.Text));
            return outcome.Text.Contains("Unknown tool", StringComparison.OrdinalIgnoreCase) || outcome.Text.Contains("not found", StringComparison.OrdinalIgnoreCase)
                ? "ton serveur Nemo n'a pas encore cette fonction (mise à jour du serveur en attente)."
                : "le serveur Nemo a refusé.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return UserMessage.From(ex);
        }
    }

    // ------------------------------------------------------------------ le pont vers les sites

    private (bool Ready, string? Problem) BridgeStatus() =>
        _bridge is { State: BridgeState.Connected } ? (true, null) : (false, _bridgeHalt ?? _bridge?.Problem);

    /// <summary>Appelé deux fois par seconde et à chaque changement de réglage : ouvre ou ferme le pont selon ce que l'élève a choisi.</summary>
    private void UpdateBridge()
    {
        if (_disposed) return;
        if (_window is { IsVisible: true } || _exchange.Any) _bridgeUsedAt = DateTime.UtcNow;
        var prefs = JacobSettings.Current;
        var wanted = prefs.Enabled && JacobSites.IsSite(prefs.Assistant) && !_isLocked() && _bridgeHalt is null && _bridgeUsedAt is { } used && DateTime.UtcNow - used < BridgeIdle;
        if (!wanted)
        {
            if (_bridge is null) return;
            CloseBridge();
            MarkDirty();
            return;
        }
        if (_bridge is not null || AiRuntime.Config is not { } config) return;
        var uri = PcBridgeProtocol.BridgeUri(config.ServerUrl);
        var token = config.Token;
        var client = new PcBridgeClient(ct => PcBridgeClient.ConnectAsync(uri, token, ct),
            (call, ct) =>
            {
                _bridgeUsedAt = DateTime.UtcNow;
                return _executor.ExecuteAsync(call, ct);
            },
            () => PcBridgeProtocol.Hello(JacobSettings.Current.Rights, _isLocked()));
        client.Changed += () => Application.Current?.Dispatcher.BeginInvoke(() => OnBridgeChanged(client));
        _bridge = client;
        client.Start();
    }

    private void OnBridgeChanged(PcBridgeClient client)
    {
        if (!ReferenceEquals(client, _bridge)) return;
        if (client.State is BridgeState.Refused or BridgeState.Replaced)
        {
            _bridgeHalt = client.Problem; // on n'insiste pas : l'élève rechoisit le site pour réessayer
            Log.Warn("Jacob : pont fermé : " + client.Problem);
            CloseBridge();
        }
        else if (client.State == BridgeState.Connected) Log.Info("Jacob : pont vers le site ouvert.");
        MarkDirty();
    }

    private void CloseBridge()
    {
        var client = _bridge;
        _bridge = null;
        client?.Stop();
    }

    /// <summary>Chaque lecture du site est montrée à l'élève : dans la conversation et le journal du devoir, et par une notification si Jacob est caché.</summary>
    private void OnBridgeRead(string who, string what) => Application.Current?.Dispatcher.BeginInvoke(() =>
    {
        _engine.BridgeActivity(who, what);
        if (_window is { IsVisible: true } || DateTime.UtcNow - _lastReadNotice < TimeSpan.FromMinutes(1)) return;
        _lastReadNotice = DateTime.UtcNow;
        _tray.Notify("Jacob", who + " " + what + ".");
    });

    /// <summary>La page du site s'est montrée : l'élève doit savoir pourquoi, même si Jacob est rangé.</summary>
    private void OnSiteNeedsStudent(SiteNeed why, string site)
    {
        var text = why switch
        {
            SiteNeed.Permission => site + " demande ton autorisation : réponds dans sa fenêtre, que je viens d'ouvrir.",
            SiteNeed.SignIn => "Connecte-toi à " + site + " dans la fenêtre que je viens d'ouvrir, puis renvoie ta demande si rien ne part.",
            _ => "Je n'arrive pas à lire la réponse de " + site + " : j'ai ouvert sa fenêtre."
        };
        _engine.SiteNeedsStudent(text);
        if (_window is not { IsVisible: true }) _tray.Notify("Jacob", text);
    }

    private void UseAssistant(string id)
    {
        _bridgeHalt = null;
        _bridgeUsedAt = DateTime.UtcNow;
        if (JacobSettings.Current.Assistant == id)
        {
            UpdateBridge();
            MarkDirty();
            return;
        }
        if (!JacobSites.IsSite(id)) _siteWindow.Close();
        JacobSettings.Update(p => p with { Assistant = id }); // OnSettingsChanged ouvre ou ferme le pont
    }

    // ------------------------------------------------------------------ IJacobHost

    public bool IsLocked => _isLocked();

    public bool WindowFocused => Application.Current.Dispatcher.Invoke(() => _window?.ShownAndActive ?? false);

    public void NotifyReview(ReviewNotice.Message message, string taskId) =>
        Application.Current.Dispatcher.BeginInvoke(() => _tray.NotifyActionable(message.Title, message.Text, () => Application.Current.Dispatcher.BeginInvoke(() => OpenReview(taskId))));

    public void FocusReview(string taskId) => Application.Current.Dispatcher.BeginInvoke(() => PushJson(JacobStateBuilder.Serialize(new { v = JacobBridge.Version, type = "focusReview", id = taskId })));

    // ------------------------------------------------------------------ ouvrir, cacher

    /// <summary>Le raccourci : cache Jacob s'il est affiché, sinon l'ouvre.</summary>
    public void Toggle()
    {
        if (_window is { IsVisible: true }) { Hide(); return; }
        Open();
    }

    public void Open() => _ = OpenAsync(activate: true);

    /// <summary>La notification (ou la cloche) est cliquée : Jacob s'ouvre sur la relecture de ce devoir.</summary>
    private async void OpenReview(string taskId)
    {
        await OpenAsync(activate: true);
        await _engine.HandleAsync(new JacobCommand.OpenReview(taskId));
    }

    public void Hide()
    {
        _resumeAfterBlock = false;
        _window?.HideAndRelease();
    }

    private async Task OpenAsync(bool activate)
    {
        if (_isLocked())
        {
            _tray.Notify("Jacob", "Pas pendant une séance verrouillée : finis ta révision d'abord.");
            return;
        }
        if (!JacobSettings.Current.Enabled) return;
        if (_sessionOpen())
        {
            _tray.Notify("Jacob", "Pas pendant une séance ouverte : Jacob reprend sa place quand elle est finie.");
            _resumeAfterBlock = true;
            return;
        }
        // La fenêtre que l'élève utilisait AVANT d'ouvrir Jacob : c'est elle (et son écran) que Jacob regardera, s'il en a le droit.
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground != IntPtr.Zero && !IsOwnWindow(foreground)) _env.Target = foreground;
        try
        {
            await EnsureWindowAsync();
        }
        catch (Exception ex)
        {
            _tray.Notify("Jacob", UserMessage.Sentence("Impossible d'ouvrir Jacob", ex));
            return;
        }
        _bridgeUsedAt = DateTime.UtcNow;
        UpdateBridge();
        _name ??= await SafeNameAsync();
        PlaceNow(activate);
        Pace();
        MarkDirty();
        _ = _engine.RefreshAsync(force: false);
        _ = RefreshExamsAsync();
    }

    private async Task<string?> SafeNameAsync()
    {
        try { return await _studentName(); }
        catch (Exception ex) { Log.Warn("Jacob : prénom non lu : " + ex.Message); return null; }
    }

    private async Task RefreshExamsAsync()
    {
        if (DateTime.UtcNow - _examsAt < TimeSpan.FromMinutes(10)) return;
        _examsAt = DateTime.UtcNow;
        try
        {
            if (await _nextExam() is { } exam && DateOnly.TryParse(exam.Date, out var date)) _exams = [new ExamHint(exam.Subject, date, exam.Label)];
            else _exams = [];
            MarkDirty();
        }
        catch (Exception ex)
        {
            Log.Warn("Jacob : prochain contrôle non lu : " + ex.Message);
        }
    }

    private Task EnsureWindowAsync()
    {
        if (_windowReady is not null) return _windowReady;
        var window = new JacobWindow();
        _window = window;
        window.CommandReceived += OnCommand;
        window.PlacementInvalidated += () => RequestReplan();
        window.Resizing += OnResizing;
        return _windowReady = InitializeAsync(window);
    }

    private async Task InitializeAsync(JacobWindow window)
    {
        try
        {
            window.Show(); // WebView2 ne démarre pas dans une fenêtre jamais affichée (hors écran, sans prendre le focus)
            await window.InitializeAsync();
            await window.Ready;
            window.HideAndRelease();
            Log.Info("Jacob : page prête.");
        }
        catch (Exception ex)
        {
            Log.Error("Jacob : fenêtre impossible à préparer", ex);
            _windowReady = null;
            _window = null;
            try { window.AllowClose = true; window.Close(); } catch (InvalidOperationException) { }
            throw;
        }
    }

    // ------------------------------------------------------------------ placement

    private (IReadOnlyList<PanelScreen> Screens, string Key) Snapshot()
    {
        var screens = JacobScreens.Current(_window?.Reserved);
        return (screens, PanelLayout.ConfigKey(screens));
    }

    /// <summary>La disposition à appliquer : celle retenue pour CETTE configuration d'écrans, sinon celle des réglages, sinon l'automatique ; la largeur tirée à la souris suit la même clé.</summary>
    private PanelPlan? ComputePlan()
    {
        var (screens, key) = Snapshot();
        var recalled = PanelLayout.Recall(JacobSettings.Current.Memory, key);
        return PanelLayout.Plan(screens, recalled?.Mode ?? JacobSettings.Current.DefaultMode, _dragWidthDip ?? recalled?.WidthDip);
    }

    private JacobLayoutInfo LayoutInfo()
    {
        var (screens, _) = Snapshot();
        var secondary = PanelLayout.Secondary(screens);
        var mode = _plan?.Mode ?? PanelLayout.Automatic(screens);
        var target = secondary ?? PanelLayout.Main(screens);
        var note = _plan?.Note ?? (_window is { IsVisible: true, Reserving: false } && _plan?.Reserve == true ? "Windows n'a pas réservé le bord : les autres fenêtres peuvent passer dessous." : null);
        return new JacobLayoutInfo(PanelModes.Id(mode), secondary is not null, target is { } t && PanelLayout.CanWorkshop(t), note);
    }

    private void PlaceNow(bool activate)
    {
        if (_window is null || ComputePlan() is not { } plan) return;
        _plan = plan;
        _window.Place(plan, activate);
    }

    private void RequestReplan()
    {
        _displayDebounce.Stop();
        _displayDebounce.Start();
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Application.Current?.Dispatcher.BeginInvoke(RequestReplan);

    /// <summary>Les écrans ont bougé (branchés, débranchés, résolution, échelle) ou Windows a déplacé la barre : Jacob change de rôle sans se fermer, sans voler le focus.</summary>
    private void Replan()
    {
        if (_window is not { IsVisible: true } window || ComputePlan() is not { } plan) { MarkDirty(); return; }
        var changed = _plan is null || _plan.Mode != plan.Mode || _plan.ScreenId != plan.ScreenId || _plan.Reserve != plan.Reserve || PanelLayout.Differs(_plan.Rect, plan.Rect) || !window.IsAt(window.Reserved ?? plan.Rect);
        _plan = plan;
        if (changed) window.Place(plan, activate: false);
        MarkDirty();
    }

    /// <summary>La poignée de largeur : position du curseur (pixels physiques), ou null quand le geste finit (la largeur est alors retenue pour cette configuration d'écrans).</summary>
    private void OnResizing(int? cursorX)
    {
        if (_plan is not { Mode: not PanelMode.Workshop } plan || _window is null) return;
        var screens = JacobScreens.Current(_window.Reserved);
        var key = PanelLayout.ConfigKey(screens);
        if (cursorX is null)
        {
            if (_dragWidthDip is { } width) JacobSettings.Update(p => p with { Memory = PanelLayout.Remember(p.Memory, key, plan.Mode, width) }, notify: false);
            return;
        }
        var scale = screens.FirstOrDefault(s => s.Id == plan.ScreenId).Scale;
        var dip = (int)Math.Round((plan.Rect.Right - cursorX.Value) / Math.Max(1.0, scale <= 0 ? 1.0 : scale));
        if (_dragWidthDip == dip) return;
        _dragWidthDip = dip;
        if (PanelLayout.Plan(screens, plan.Mode, dip) is { } next && PanelLayout.Differs(next.Rect, plan.Rect))
        {
            _plan = next;
            _window.Place(next, activate: false);
        }
    }

    // ------------------------------------------------------------------ commandes de la page

    private void OnCommand(JacobCommand command)
    {
        switch (command)
        {
            case JacobCommand.Hide: Hide(); break;
            case JacobCommand.OpenSettings: _openSection("Jacob"); break;
            case JacobCommand.SetLayout layout: SetLayout(layout.Mode); break;
            case JacobCommand.UseAssistant choice: UseAssistant(choice.Id); break;
            case JacobCommand.ShowSite: _siteWindow.RevealForStudent(); break;
            default: _ = _engine.HandleAsync(command); break;
        }
    }

    private void SetLayout(string mode)
    {
        var (_, key) = Snapshot();
        var parsed = PanelModes.Parse(mode);
        _dragWidthDip = null;
        JacobSettings.Update(p => p with { Memory = parsed is { } m ? PanelLayout.Remember(p.Memory, key, m, null) : p.Memory.Where(kv => kv.Key != key).ToDictionary(kv => kv.Key, kv => kv.Value) }, notify: false);
        PlaceNow(activate: false);
        MarkDirty();
    }

    // ------------------------------------------------------------------ la page : état et conversation

    private void MarkDirty()
    {
        _stateDirty = true;
        _pushTimer.Start();
    }

    private void FlushPush()
    {
        _pushTimer.Stop();
        if (_window is not { PageReady: true } window) return;
        if (_stateDirty)
        {
            _stateDirty = false;
            _chatDirty.Clear(); // l'état complet porte déjà la conversation du devoir choisi
            window.PushJson(JacobStateBuilder.Serialize(_engine.BuildState()));
            return;
        }
        foreach (var id in _chatDirty.ToList())
            window.PushJson(JacobStateBuilder.Serialize(new { v = JacobBridge.Version, type = "chat", id, busy = _engine.ChatBusy, messages = _engine.ChatOf(id).Select(m => new { me = m.Me, tag = m.Tag, text = m.Text }).ToList() }));
        _chatDirty.Clear();
    }

    private void PushJson(string json) => _window?.PushJson(json);

    // ------------------------------------------------------------------ verrou, séance, fenêtre d'avant

    private static bool IsOwnWindow(IntPtr hwnd)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    /// <summary>Deux fois par seconde (très léger) : Jacob se retire pendant un verrou ou une séance ouverte et revient ensuite ; la fenêtre que l'élève utilisait est retenue (celle que Jacob regardera).</summary>
    private static readonly TimeSpan WatchFast = TimeSpan.FromMilliseconds(500), WatchCalm = TimeSpan.FromSeconds(2);

    /// <summary>Rien d'ouvert (ni fenêtre, ni pont, ni reprise en attente) : la fenêtre utilisée est relue à chaque ouverture (voir OpenAsync), donc 2 s suffisent.</summary>
    private void Pace()
    {
        var wanted = _window is { IsVisible: true } || _bridge is not null || _resumeAfterBlock ? WatchFast : WatchCalm;
        if (_watch.Interval != wanted) _watch.Interval = wanted;
    }

    private void Watch()
    {
        try { WatchCore(); }
        finally { Pace(); }
    }

    private void WatchCore()
    {
        if (_disposed) return;
        UpdateBridge(); // se ferme au début d'un verrou, après deux heures sans usage, et se rouvre ensuite
        var blocked = _isLocked() || _sessionOpen();
        if (blocked)
        {
            if (_isLocked())
            {
                _engine.CancelAll(); // pas d'IA pendant un verrou
                _siteWindow.Close();
            }
            if (_window is { IsVisible: true } window)
            {
                _resumeAfterBlock = true;
                window.HideAndRelease();
            }
            return;
        }
        if (_resumeAfterBlock)
        {
            _resumeAfterBlock = false;
            _ = OpenAsync(activate: false); // il reprend sa place sans voler le focus
        }
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground != IntPtr.Zero && !IsOwnWindow(foreground)) _env.Target = foreground;
    }

    // ------------------------------------------------------------------ réglages et raccourci

    private void OnSettingsChanged()
    {
        ApplyHotkey(notify: false);
        _attempts = null;
        UpdateBridge();
        _ = _bridge?.SendHelloAsync();
        if (!JacobSites.IsSite(JacobSettings.Current.Assistant)) _siteWindow.Close();
        if (!JacobSettings.Current.Enabled) Hide();
        else if (_window is { IsVisible: true }) Replan();
        MarkDirty();
    }

    private void ApplyHotkey(bool notify)
    {
        var prefs = JacobSettings.Current;
        _hotkey.Unregister();
        HotkeyActive = false;
        if (!prefs.Enabled || !Hotkey.TryParse(prefs.Shortcut, out var hotkey)) return;
        if (Hotkey.TryParse(AiRuntime.Prefs.Phiby.Shortcut, out var phiby) && phiby == hotkey)
        {
            Log.Warn("Jacob : le raccourci est le même que celui de Phiby, il n'est pas enregistré.");
            if (notify) _tray.Notify("Jacob : raccourci indisponible", $"{hotkey.Display()} est déjà celui de Phiby. Choisis-en un autre dans Réglages → Jacob.");
            return;
        }
        HotkeyActive = _hotkey.Register(hotkey);
        if (HotkeyActive) { Log.Info($"Jacob : raccourci {hotkey.Display()} actif."); _unavailableNotified = false; return; }
        Log.Warn($"Jacob : raccourci {hotkey.Display()} refusé par Windows (déjà utilisé par une autre application).");
        if (notify && !_unavailableNotified)
        {
            _unavailableNotified = true;
            _tray.NotifyActionable("Jacob : raccourci indisponible", $"{hotkey.Display()} est déjà pris par une autre application. Clique pour en choisir un autre.", () => _openSection("Jacob"));
        }
    }

    /// <summary>Confirmation séparée à chaque écriture proposée par l'IA, même si le droit d'édition est activé.</summary>
    private sealed class JacobEditApprover : IPhibyApprover
    {
        public Task<bool> ApproveAsync(FileEditRequest request, CancellationToken ct)
        {
            var preview = request.Preview.Length <= 2200 ? request.Preview : request.Preview[..2200] + "\n[… aperçu tronqué]";
            var message = $"Jacob propose de {request.Kind} :\n{request.Path}\n\nAperçu :\n{preview}\n\nUne sauvegarde sera gardée. Autoriser cette modification ?";
            return Application.Current.Dispatcher.InvokeAsync(
                () => MessageBox.Show(message, "Autoriser la modification", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes,
                System.Windows.Threading.DispatcherPriority.Normal, ct).Task;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        _watch.Stop();
        _hotkey.Dispose();
        _engine.CancelAll();
        CloseBridge();
        _siteWindow.Close();
        if (_window is { } window)
        {
            window.AllowClose = true;
            try { window.Close(); } catch (InvalidOperationException) { }
        }
    }
}
