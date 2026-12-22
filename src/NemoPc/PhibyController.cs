using System.Text;
using NemoPc.Core.Api;
using System.Windows;
using System.Windows.Threading;
using NemoPc.Core.Ai;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>
/// Phiby, le compagnon de révision : le raccourci global ouvre (ou cache) le panneau, et chaque question lance l'agent (<see cref="PhibyChat"/>) avec le
/// fournisseur, le compte, le modèle, l'effort et les autorisations choisis dans le panneau (valeurs par défaut = réglages). Phiby ne fait RIEN pendant un
/// verrou de révision : l'élève est censé réviser, pas demander à un assistant.
/// </summary>
internal sealed class PhibyController : IDisposable
{
    private const string ForcePrompt = "Je force : donne-moi directement la réponse à ma dernière question, complète, puis la méthode en deux lignes.";

    private readonly TrayController _tray;
    private readonly Func<bool> _isLocked;
    private readonly Func<Task<string?>> _studentName;
    private readonly Action<string> _openSection;
    private readonly string? _serverUrl;
    private readonly Func<bool> _sessionOpen;
    private readonly Func<bool> _homeworkOpen;
    private readonly GlobalHotkey _focusHotkey = new();
    private string _focusHotkeyText = "";
    private string _focusSignature = "";
    private bool _focusDismissed;
    private readonly DispatcherTimer _watchTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private DateTime? _edgeSince;
    private bool _edgeArmed = true;
    private bool _pickingFolder;
    private readonly Action<string>? _openNemoLink;
    private readonly GlobalHotkey _hotkey = new();
    private readonly PhibyEnvironment _env = new();
    private readonly PhibyTools _tools;
    /// <summary>La visionneuse web (créée au premier besoin) et ses outils ; le journal des pages vit autant que l'app.</summary>
    private readonly PhibyWebTools _webTools;
    private readonly WebVisitLog _visits = new();
    private PhibyBrowserWindow? _browser;
    private McpClient? _mcp;
    private GatedToolSource? _courses;
    private PhibyChat _chat;
    private PhibyWindow? _window;
    private Task? _windowReady;
    private CancellationTokenSource? _running;
    private string? _name;
    private bool _registered;
    private bool _unavailableNotified;
    private PhibyPermissions _permissions = PhibyPermissions.None;
    private string _extraFolder = "";
    private IReadOnlyList<TestQuestion> _testQuestions = [];
    private CancellationTokenSource? _testRun;
    private int _testFocus = -1;
    private readonly HashSet<int> _testGraded = [];
    /// <summary>Verdict de chaque question corrigée (index d'origine -> juste ou non) : le taux de réussite et les notions ratées servent à adapter le lot suivant.</summary>
    private readonly Dictionary<int, bool> _testOutcome = [];
    private int _genId;
    private bool _generating, _genPaused, _needMore;
    private readonly TestHistory _history = new(AppPaths.TestHistory);
    private readonly PausedTestStore _pausedTest = new(AppPaths.PhibyPausedTest);
    /// <summary>Le bilan du dernier test terminé : ce que les boutons « Exporter » écrivent (gardé après la fermeture du test).</summary>
    private TestReport? _lastReport;
    private CalculatorWindow? _calc;
    private readonly WindowsInputControl _hands = new();
    private ControlOverlay? _overlay;
    private int _stepSeq, _controlStep;
    private readonly Dictionary<string, Queue<int>> _openSteps = new();
    private bool _actedThisTurn;

    public PhibyController(TrayController tray, Func<bool> isLocked, Func<Task<string?>> studentName, Action<string> openSection,
        string? serverUrl = null, Action<string>? openNemoLink = null, Func<bool>? sessionOpen = null, Func<bool>? homeworkOpen = null)
    {
        _sessionOpen = sessionOpen ?? (() => false);
        _homeworkOpen = homeworkOpen ?? (() => false);
        _serverUrl = serverUrl;
        _openNemoLink = openNemoLink;
        _tray = tray;
        _isLocked = isLocked;
        _studentName = studentName;
        _openSection = openSection;
        _tools = new PhibyTools(() => _permissions, () => AiRuntime.Prefs.Phiby.CoursesFolder, _env, extraFolder: () => _extraFolder,
            control: _hands, isOwnWindow: (x, y) => Application.Current.Dispatcher.Invoke(() => _window?.Contains(x, y) ?? false),
            approver: new ChatApprover(() => _window), backupFolder: () => AppPaths.PhibyBackups,
            onSuggestions: visible => Application.Current.Dispatcher.BeginInvoke(() => _window?.PushSuggestions(visible)),
            onTestOffer: offer => Application.Current.Dispatcher.BeginInvoke(() => _window?.PushTestConfig(offer)));
        _webTools = new PhibyWebTools(() => _permissions, () => Application.Current.Dispatcher.Invoke(EnsureBrowser), WebContextNow,
            () => AiRuntime.Prefs.Phiby.SearchUrl, activity => Application.Current.Dispatcher.BeginInvoke(() => _window?.SetActivity(activity)),
            confirmOpen: ConfirmWebOpenAsync);
        _chat = NewChat();
        _hands.ActionStarting += (action, index, total) => Application.Current.Dispatcher.BeginInvoke(() => OnHands(action, index, total));
        _hands.Finished += () => Application.Current.Dispatcher.BeginInvoke(() => { _overlay?.Done(); _overlay = null; });
        _hotkey.Pressed += () => Application.Current.Dispatcher.BeginInvoke(Toggle);
        _focusHotkey.Pressed += () => Application.Current.Dispatcher.BeginInvoke(ToggleFocus);
        PhibyWindowSettings.Changed += () => Application.Current.Dispatcher.BeginInvoke(OnWindowPrefsChanged);
        PhibyWindowSettings.CommandRequested += OnWindowCommand;
        FocusMode.ExitedByUser += () => _focusDismissed = true;
        ApplyFocusHotkey();
        AiRuntime.Changed += OnPrefsChanged;
        AiRuntime.AccountSwitched += OnAccountSwitched;
        AiRuntime.ModelsChanged += OnModelsChanged;
    }

    private void OnModelsChanged(string provider) => Application.Current.Dispatcher.BeginInvoke(() => _window?.PushProviders());

    /// <summary>Le raccourci en clair pour le menu (« Ctrl+Alt+P »).</summary>
    public string HotkeyText => Hotkey.TryParse(AiRuntime.Prefs.Phiby.Shortcut, out var hotkey) ? hotkey.Display() : AiRuntime.Prefs.Phiby.Shortcut;

    public bool HotkeyActive => _registered;

    public void Start()
    {
        ApplyHotkey(notify: true);
        _watchTimer.Tick += (_, _) => Watch();
        _watchTimer.Start();
        // Pas de préchauffage : la page (WebView2, six processus) n'est créée qu'à la première ouverture.
    }

    /// <summary>
    /// Surveille deux choses, 6 fois par seconde (très léger) : le curseur collé au bord de l'écran (option « s'ouvrir au survol », après 0,4 s) et
    /// l'ouverture d'une séance (réglage « quand une séance est ouverte » : se réduire, se cacher, mode focus).
    /// </summary>
    private static readonly TimeSpan WatchFast = TimeSpan.FromMilliseconds(150), WatchCalm = TimeSpan.FromMilliseconds(500);

    /// <summary>150 ms seulement quand le curseur au bord de l'écran doit ouvrir le panneau (option « survol », panneau caché) ; sinon 500 ms : le reste (séance ouverte, verrou) n'a pas besoin de plus.</summary>
    private void SetWatchPace(bool fast)
    {
        var wanted = fast ? WatchFast : WatchCalm;
        if (_watchTimer.Interval != wanted) _watchTimer.Interval = wanted;
    }

    private void Watch()
    {
        var prefs = PhibyWindowSettings.Current;
        SetWatchPace(false);
        WatchFocus(prefs);
        // Un verrou commence : la visionneuse se vide et se cache (et la politique d'adresses refuse tout hors de la liste éducative).
        if (_isLocked()) _browser?.CloseForLock();
        if (!AiRuntime.Prefs.Phiby.Enabled || _isLocked()) return;
        _window?.SetContextFlags(_sessionOpen(), _homeworkOpen());
        var busyMode = PhibyLayout.WhenBusy(prefs, _sessionOpen());
        if (_window is not null)
        {
            _window.SetBusyMode(shrink: busyMode == "shrink", focus: busyMode == "focus");
            if (busyMode == "hide" && _window.IsVisible) _ = _window.SlideOutAsync();
        }
        if (!prefs.EdgeHover || busyMode == "hide" || (_window?.IsVisible ?? false)) { _edgeSince = null; return; }
        SetWatchPace(true);
        var cursor = Forms.Cursor.Position;
        var b = Forms.Screen.FromPoint(cursor).Bounds;
        if (!PhibyLayout.AtHotEdge(prefs, new PixelRect(b.X, b.Y, b.Width, b.Height), cursor.X, cursor.Y)) { _edgeSince = null; _edgeArmed = true; return; }
        if (!_edgeArmed) return;
        _edgeSince ??= DateTime.UtcNow;
        if (DateTime.UtcNow - _edgeSince < TimeSpan.FromMilliseconds(400)) return;
        _edgeSince = null;
        _edgeArmed = false; // ne se rouvre pas tant que le curseur n'a pas quitté le bord
        Open();
    }

    // ------------------------------------------------------------------ mode focus (voile sur le reste de l'écran) et commandes des réglages

    /// <summary>Déclenchement automatique (séance ouverte, test en cours), arrêt à la fermeture de Phiby, jamais pendant un verrou.</summary>
    private void WatchFocus(PhibyWindowPrefs prefs)
    {
        if (FocusMode.Previewing) return;
        var wanted = PhibyFocus.AutoWanted(prefs, _sessionOpen(), _window?.IsWide ?? false);
        if (!wanted) _focusDismissed = false; // la condition est finie : le prochain test / la prochaine séance relancera le focus
        switch (PhibyFocus.Decide(prefs, wanted, FocusMode.Active, FocusMode.StartedAuto, _focusDismissed, _isLocked()))
        {
            case PhibyFocus.AutoAction.Start: FocusMode.Start(prefs, _window?.Screen ?? ChooseScreen(), auto: true); _window?.PushAppearance(); break;
            case PhibyFocus.AutoAction.Stop: FocusMode.Stop(); _window?.PushAppearance(); break;
        }
        // Lancé à la main : il vit autant que le panneau. Fermer Phiby (Échap, croix, raccourci) quitte le focus.
        if (FocusMode.Active && !FocusMode.StartedAuto && _window is not { IsVisible: true }) { FocusMode.Stop(); _window?.PushAppearance(); }
    }

    /// <summary>Raccourci du focus, ou bouton du menu de la page : entre dans le focus (en ouvrant Phiby s'il est caché) ou en sort.</summary>
    public void ToggleFocus()
    {
        if (FocusMode.Active) { FocusMode.Stop(byUser: true); _window?.PushAppearance(); return; }
        _ = StartFocusAsync();
    }

    private async Task StartFocusAsync()
    {
        var prefs = PhibyWindowSettings.Current;
        if (!prefs.FocusEnabled || _isLocked() || !AiRuntime.Prefs.Phiby.Enabled) return;
        if (!(_window?.IsVisible ?? false)) await OpenAsync();
        if (_window is not { IsVisible: true } window) return; // Phiby n'a pas pu s'ouvrir (séance et réglage « rester caché »)
        FocusMode.Start(prefs, window.Screen, auto: false);
        window.PushAppearance();
    }

    /// <summary>Les réglages de la fenêtre ont changé : le raccourci du focus et le voile (style, intensité, écrans) suivent à chaud.</summary>
    private void OnWindowPrefsChanged()
    {
        ApplyFocusHotkey();
        var p = PhibyWindowSettings.Current;
        var signature = $"{p.FocusStyle}|{p.FocusIntensity}|{p.FocusMonitors}|{p.FocusClickExit}|{p.FocusEnabled}";
        if (signature == _focusSignature) return;
        _focusSignature = signature;
        if (!FocusMode.Active || FocusMode.Previewing) return;
        if (!p.FocusEnabled) FocusMode.Stop(); else FocusMode.Refresh(p, _window?.Screen);
        _window?.PushAppearance();
    }

    private void ApplyFocusHotkey()
    {
        var p = PhibyWindowSettings.Current;
        var text = p.FocusEnabled ? p.FocusShortcut : "";
        if (text == _focusHotkeyText) return;
        _focusHotkeyText = text;
        _focusHotkey.Unregister();
        if (!Hotkey.TryParse(text, out var hotkey)) return;
        if (Hotkey.TryParse(AiRuntime.Prefs.Phiby.Shortcut, out var phiby) && phiby == hotkey) { Log.Warn("Focus : le raccourci est le même que celui de Phiby, il n'est pas enregistré."); return; }
        if (_focusHotkey.Register(hotkey)) Log.Info($"Focus : raccourci {hotkey.Display()} actif.");
        else Log.Warn($"Focus : raccourci {hotkey.Display()} refusé par Windows (déjà utilisé par une autre application).");
    }

    /// <summary>Commandes venues des réglages : taille prédéfinie, réinitialisation, essai du voile.</summary>
    private void OnWindowCommand(string command)
    {
        if (command.StartsWith("preset:", StringComparison.Ordinal))
        {
            var preset = command["preset:".Length..];
            if (_window?.Screen is not null) { _window.ApplyPreset(preset); return; }
            // Phiby n'a pas encore été ouvert : la taille est calculée sur l'écran qu'il choisirait.
            var screen = ChooseScreen();
            var w = screen.WorkingArea;
            var work = new PixelRect(w.X, w.Y, w.Width, w.Height);
            var scale = PhibyWindow.ScaleOf(screen);
            var key = PhibyLayout.MemoryKey(PhibyWindowSettings.Current, screen.DeviceName, "normal");
            var current = PhibyLayout.Compute(PhibyWindowSettings.Current, work, scale, PhibyWindowSettings.Current.MemoryFor(key));
            PhibyWindowSettings.Update(p => PhibyLayout.ApplyPreset(p, key, preset, work, scale, current));
        }
        else if (command == "reset") PhibyWindowSettings.Update(p => p.ResetLayout());
        else if (command == "focus-test") FocusMode.Preview(PhibyWindowSettings.Current, _window?.Screen ?? ChooseScreen());
    }

    private void OnPrefsChanged() => Application.Current.Dispatcher.BeginInvoke(() =>
    {
        ApplyHotkey(notify: false);
        _window?.PushProviders(); // une connexion ou un compte ajouté dans les réglages se voit tout de suite dans le panneau
    });

    private void OnAccountSwitched(AiAccount account, string why) => Application.Current.Dispatcher.BeginInvoke(() =>
        _window?.ShowNotice($"Le compte « {account.Label} » a atteint sa limite : Phiby continue avec ton autre compte.", error: false));

    /// <summary>(Re)branche le raccourci selon les réglages. Pris par une autre application : on le dit une fois, avec le moyen d'en changer.</summary>
    private void ApplyHotkey(bool notify)
    {
        var prefs = AiRuntime.Prefs.Phiby;
        _hotkey.Unregister();
        _registered = false;
        if (!prefs.Enabled || !Hotkey.TryParse(prefs.Shortcut, out var hotkey)) return;
        _registered = _hotkey.Register(hotkey);
        if (_registered) { Log.Info($"Phiby : raccourci {hotkey.Display()} actif."); _unavailableNotified = false; return; }
        Log.Warn($"Phiby : raccourci {hotkey.Display()} refusé par Windows (déjà utilisé par une autre application).");
        if (notify && !_unavailableNotified)
        {
            _unavailableNotified = true;
            _tray.NotifyActionable("Phiby : raccourci indisponible", $"{hotkey.Display()} est déjà pris par une autre application. Clique pour en choisir un autre.", () => _openSection("Phiby"));
        }
    }

    private PhibyChat NewChat()
    {
        // Le MCP est créé à la demande (il faut le jeton) ; GatedToolSource le coupe à chaud quand « Cours Nemo » est décoché.
        // Revue sécurité tour 3 (M6) : tout ce que lisent les outils locaux et les cours (document, écran, presse-papiers) compte comme non fiable
        // pour la visionneuse web (une adresse nouvelle demandera alors l'accord de l'élève, voir WebOpenPolicy).
        _webTools.ResetConversation();
        return new([new ObservedToolSource(_tools, _ => _webTools.NoteUntrustedContent()), _webTools,
            new ObservedToolSource(new LateToolSource(() => _courses), _ => _webTools.NoteUntrustedContent())]);
    }

    /// <summary>« Phiby veut ouvrir … » : accord de l'élève avant une adresse nouvelle après une lecture non fiable (voir WebOpenPolicy).</summary>
    private Task<bool> ConfirmWebOpenAsync(Uri uri, CancellationToken ct) =>
        Application.Current.Dispatcher.InvokeAsync(() => ConfirmDialog.Ask(_window, "Ouvrir cette page ?",
            $"Phiby veut ouvrir {uri.Host}{(uri.Query.Length > 1 ? " avec des paramètres" : "")} :\n{(uri.AbsoluteUri.Length > 300 ? uri.AbsoluteUri[..300] + "…" : uri.AbsoluteUri)}\n\n" +
            "Cette adresse ne vient pas d'une page que tu as vue. Une page ou un document piégé peut demander à Phiby d'y envoyer tes informations : " +
            "ouvre-la seulement si tu sais pourquoi.", "Ouvrir", "Ne pas ouvrir")).Task;

    /// <summary>Le contexte des navigations : verrou en cours, et la liste éducative du verrou (aucune aujourd'hui : rien ne s'ouvre pendant un verrou).</summary>
    private WebContext WebContextNow() => new(_isLocked(), []);

    /// <summary>La visionneuse web, créée au premier besoin (fil de l'interface), posée à côté du panneau.</summary>
    private PhibyBrowserWindow EnsureBrowser()
    {
        if (_browser is not null) return _browser;
        var browser = new PhibyBrowserWindow(_visits, WebContextNow, () => AiRuntime.Prefs.Phiby.SearchUrl);
        browser.StopRequested += () => _running?.Cancel();
        browser.Anchor = () => _window is { IsVisible: true } w ? (w.ActualRect(), w.Screen) : (null, null);
        _browser = browser;
        return browser;
    }

    /// <summary>L'élève ouvre lui-même la visionneuse (menu « + ») : seulement avec le droit « Internet », jamais pendant un verrou.</summary>
    private void OpenBrowser()
    {
        if (_isLocked()) return;
        if (!_permissions.Web) { _window?.ShowNotice("Coche d'abord « Internet » dans le menu « + ».", error: false); return; }
        _ = EnsureBrowser().ShowBesideAsync(_window?.ActualRect(), _window?.Screen);
    }

    /// <summary>Raccourci pressé : cache le panneau s'il est devant, sinon l'ouvre sur l'écran de la fenêtre active.</summary>
    public void Toggle()
    {
        // Le panneau reste affiché quand on clique ailleurs : le raccourci le RANGE alors (il ne se « rouvre » pas pour reprendre le focus).
        if (_window is { IsVisible: true }) { _ = _window.SlideOutAsync(); return; }
        Open();
    }

    /// <summary>Crée la fenêtre et charge la page (une seule fois) : appelée par le préchauffage comme par la première ouverture.</summary>
    private Task EnsureWindowAsync()
    {
        if (_windowReady is not null) return _windowReady;
        var window = new PhibyWindow();
        _window = window;
        window.NemoServerUrl = _serverUrl;
        window.IsBusyForAutoHide = () => _running is not null || _pickingFolder || _calc is { IsVisible: true } || _browser is { IsVisible: true };
        window.BrowserRequested += OpenBrowser;
        if (_openNemoLink is not null) window.NemoLinkRequested += _openNemoLink;
        window.SendRequested += (text, choice) => _ = AskAsync(text, choice);
        window.ForceRequested += choice => _ = AskAsync(ForcePrompt, choice);
        window.StopRequested += () => _running?.Cancel();
        window.NewConversationRequested += NewConversation;
        window.PickFolderRequested += PickExtraFolder;
        window.TestStartRequested += (spec, choice) => _ = StartTestAsync(spec, choice);
        window.TestAnswered += answer => _ = GradeAsync(answer);
        window.TestHintRequested += (index, number) => _ = HintAsync(index, number);
        window.TestFocusChanged += index => _testFocus = index;
        window.TestEnded += EndTest;
        window.TestFinished += OnTestFinished;
        window.TestSaveRequested += request => _pausedTest.Save(new PausedTest(DateTimeOffset.Now, request.Title, request.Subject, _testQuestions, request.ProgressJson, request.Answered));
        window.TestResumeRequested += ResumeTest;
        window.TestNeedMore += () => _needMore = true;
        window.TestDiscardRequested += () => { _pausedTest.Clear(); _window?.PushTestPaused(null); };
        window.TestHistoryRequested += () => _window?.PushTestHistory(_history.BySubject(), _history.All);
        window.TestExportRequested += name => _ = ExportAsync(name);
        window.CalculatorRequested += OpenCalculator;
        window.FocusToggleRequested += ToggleFocus;
        window.ClearFolderRequested += () => { _extraFolder = ""; _window?.PushExtraFolder(null); };
        window.ChoiceChanged += choice => _permissions = choice.Permissions;
        window.ActionRequested += id => _openSection(id == "settings" ? "Réglages:ia" : "Phiby");
        _windowReady = InitializeWindowAsync(window);
        return _windowReady;
    }

    private async Task InitializeWindowAsync(PhibyWindow window)
    {
        try
        {
            window.PlaceOffscreen();
            window.Show();            // WebView2 ne démarre pas dans une fenêtre jamais affichée
            await window.InitializeAsync();
            await window.Ready;
            window.PushInit(AiRuntime.Prefs.Phiby, HotkeyText);
            window.PushTestPaused(_pausedTest.Load());
            _permissions = AiRuntime.Prefs.Phiby.Permissions;
            window.Hide();
            Log.Info("Phiby : panneau prêt.");
        }
        catch (Exception ex)
        {
            Log.Error("Phiby : panneau impossible à préparer", ex);
            _windowReady = null;
            _window = null;
            try { window.AllowClose = true; window.Close(); } catch (InvalidOperationException) { }
            throw;
        }
    }

    public void Open() => _ = OpenAsync();

    /// <summary>Ouvre Phiby et lui pose tout de suite la question tapée ailleurs (l'accueil).</summary>
    public void Ask(string question) => _ = OpenAsync(question);

    private async Task OpenAsync(string? question = null)
    {
        if (_isLocked())
        {
            _tray.Notify("Phiby", "Pas pendant une séance verrouillée : finis ta révision d'abord.");
            return;
        }
        if (!AiRuntime.Prefs.Phiby.Enabled) return;
        if (PhibyLayout.WhenBusy(PhibyWindowSettings.Current, _sessionOpen()) == "hide")
        {
            _tray.Notify("Phiby", "Phiby reste caché pendant une séance (réglage « Fenêtre de Phiby »).");
            return;
        }

        // La fenêtre que l'élève utilisait AVANT d'ouvrir Phiby : c'est elle (et son écran) que Phiby regardera.
        var foreground = NativeMethods.GetForegroundWindow();
        var own = _window is null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(_window).Handle;
        if (foreground != own) _env.Target = foreground;

        try
        {
            await EnsureWindowAsync();
        }
        catch (Exception ex)
        {
            _tray.Notify("Phiby", UserMessage.Sentence("Impossible d'ouvrir le panneau", ex));
            return;
        }
        var window = _window!;
        var screen = ChooseScreen();
        AiRuntime.RefreshStaleModelsInBackground(); // la liste des modèles peut avoir changé depuis hier : relue pendant que l'élève tape
        window.PushProviders();
        window.PushOpenDocument(_env.OpenDocument()); // le fichier ouvert dans la fenêtre d'avant : proposé dans le menu « + »
        window.PushTestPaused(_pausedTest.Load());     // un test laissé en route : proposé en haut du panneau (bouton Reprendre)
        var wasVisible = window.IsVisible;
        window.Show();
        if (wasVisible) await window.PlaceOnAsync(screen);
        else await window.SlideInAsync(screen);          // il glisse depuis le bord droit
        window.Activate();
        NativeMethods.ForceForeground(new System.Windows.Interop.WindowInteropHelper(window).Handle);
        window.FocusInput();
        if (!string.IsNullOrWhiteSpace(question)) window.PushPrefill(question.Trim(), send: true);
        _ = WarmUpAsync();
    }

    /// <summary>L'écran où s'ouvre le panneau, selon le réglage : celui de la fenêtre utilisée (défaut), de la souris, l'écran principal ou un écran précis (introuvable = comme le défaut).</summary>
    private Forms.Screen ChooseScreen()
    {
        Forms.Screen Active() => _env.Target != IntPtr.Zero ? Forms.Screen.FromHandle(_env.Target) : Forms.Screen.FromPoint(Forms.Cursor.Position);
        var wanted = PhibyWindowSettings.Current.Monitor;
        return wanted switch
        {
            "active" => Active(),
            "cursor" => Forms.Screen.FromPoint(Forms.Cursor.Position),
            "primary" => Forms.Screen.PrimaryScreen ?? Active(),
            _ => Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == wanted) ?? Active()
        };
    }

    private void NewConversation()
    {
        _running?.Cancel();
        _chat = NewChat();
        _extraFolder = "";
        _window?.Clear();
        _window?.PushExtraFolder(null);
    }

    /// <summary>Le dossier ajouté à CETTE conversation, en plus du dossier de cours des réglages : Phiby ne voit que lui (lecture seule), jusqu'à la nouvelle conversation.</summary>
    private void PickExtraFolder()
    {
        using var dialog = new Forms.FolderBrowserDialog
        {
            Description = "Un dossier de plus pour cette conversation. Phiby le lit sans rien modifier, et ne verra que lui.",
            UseDescriptionForTitle = true,
            SelectedPath = _extraFolder
        };
        // La boîte s'ouvre devant le panneau (toujours au premier plan) : sans propriétaire, elle passerait dessous.
        _pickingFolder = true; // la boîte prend le focus : le masquage automatique attend
        var owner = _window is null ? null : new System.Windows.Forms.NativeWindow();
        if (owner is not null) owner.AssignHandle(new System.Windows.Interop.WindowInteropHelper(_window!).Handle);
        try
        {
            if (dialog.ShowDialog(owner) != Forms.DialogResult.OK) return;
        }
        finally { owner?.ReleaseHandle(); _pickingFolder = false; }
        _extraFolder = dialog.SelectedPath;
        _window?.PushExtraFolder(_extraFolder);
    }

    /// <summary>
    /// « Prompt d'initialisation » : pendant que l'élève tape sa question, on prépare tout ce qui peut l'être — prénom, connexion aux outils Nemo
    /// (cours, notes, devoirs) — pour que la première réponse parte sans attente. Sans effet visible, jamais bloquant.
    /// </summary>
    private async Task WarmUpAsync()
    {
        try
        {
            _name ??= await _studentName();
        }
        catch (Exception ex)
        {
            Log.Warn("Phiby : prénom non lu : " + ex.Message);
        }
        await EnsureCoursesAsync(CancellationToken.None);
    }

    private async Task EnsureCoursesAsync(CancellationToken ct)
    {
        if (_mcp is not null && _mcp.Tools.Count > 0) return;
        try
        {
            var mcp = AiRuntime.CreateNemoMcp(PhibyPrompt.IsReadOnlyNemoTool);
            await mcp.ConnectAsync(ct);
            _mcp = mcp;
            _courses = new GatedToolSource(mcp, () => _permissions.Courses);
            Log.Info($"Phiby : {mcp.Tools.Count} outil(s) Nemo en lecture.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("Phiby : outils Nemo indisponibles : " + ex.Message);
        }
    }

    private async Task AskAsync(string text, PhibyChoice choice)
    {
        if (_window is null || _running is not null) return;
        var window = _window;
        window.HideNotice();
        var info = AiProviders.Find(choice.Provider);
        if (info is null || AiRuntime.NotReadyReason(choice.Provider) is { } reason)
        {
            window.ShowNotice($"{info?.Label ?? "Ce fournisseur"} : {AiRuntime.NotReadyReason(choice.Provider) ?? "indisponible"}. Connecte-le dans les réglages.", error: true, "Ouvrir les réglages", "settings");
            window.SetBusy(false);
            return;
        }
        var client = AiRuntime.CreateClient(choice.Provider, choice.AccountId)!;
        var prefs = AiRuntime.Prefs.Phiby;
        var effort = info.HasEffort(choice.Effort) ? choice.Effort : info.DefaultEffort;
        var model = string.IsNullOrWhiteSpace(choice.Model) ? info.DefaultModel : choice.Model;

        _permissions = choice.Permissions;
        _actedThisTurn = false;
        window.SetBusy(true);
        window.SetActivity("Phiby réfléchit…");
        window.BeginAssistant();
        using var cts = new CancellationTokenSource();
        _running = cts;
        try
        {
            await EnsureCoursesAsync(cts.Token);
            var system = PhibyPrompt.Build(prefs.Style, choice.Permissions, !string.IsNullOrWhiteSpace(prefs.CoursesFolder), _name, DateTimeOffset.Now, choice.Subject) + TestContext();
            // Chercher, ouvrir, lire puis cliquer : une recherche web demande plus d'allers-retours qu'une question sur un cours.
            await _chat.AskAsync(client, new ModelEffort(model, effort), system, text, OnAgentEvent, cts.Token, maxSteps: choice.Permissions.Web ? 16 : AgentLoop.MaxSteps, subject: choice.Subject);
        }
        catch (OperationCanceledException)
        {
            window.SetActivity("Arrêté.");
        }
        catch (LlmException ex)
        {
            Log.Warn("Phiby : " + ex.Message);
            window.ShowNotice(ex.Message, error: true, ex.AuthProblem ? "Ouvrir les réglages" : null, ex.AuthProblem ? "settings" : null);
        }
        catch (Exception ex)
        {
            Log.Error("Phiby : échec", ex);
            window.ShowNotice(UserMessage.Sentence("Phiby a rencontré un problème", ex), error: true);
        }
        finally
        {
            _running = null;
            _browser?.SetActing(false);
            window.EndAssistant();
            window.SetWorking(null);
            window.SetBusy(false);
            // Après une modification de fichier ou un contrôle du PC, le focus revient au champ de saisie du panneau (Phiby a pu laisser une autre fenêtre devant).
            if (_actedThisTurn)
            {
                _actedThisTurn = false;
                window.Activate();
                NativeMethods.ForceForeground(new System.Windows.Interop.WindowInteropHelper(window).Handle);
                window.FocusInput();
            }
        }
    }

    /// <summary>L'action en cours de Phiby sur le PC : la bande en direct (touches, texte, clic) et la ligne de l'historique.</summary>
    private void OnHands(ControlAction action, int index, int total)
    {
        if (_overlay is null || !_overlay.IsLoaded)
        {
            if (_env.LastCapture is not { } geometry) return;
            _overlay = new ControlOverlay(geometry);
            _overlay.Open();
        }
        _overlay.Show(action, index, total);
        var what = action.Type switch { "key" => ToolStepDescriber.KeyLabel(action.Keys ?? ""), "type" => "texte", "wait" => "pause", var other => other.Replace('_', ' ') };
        if (_controlStep != 0) _window?.PushStepDetail(_controlStep, $"{index}/{total} · {what}");
    }

    // ------------------------------------------------------------------ « /teste-moi » : un test dans le panneau

    /// <summary>Pendant un test, le prof sait quelle question l'élève a sous les yeux : il l'aide (méthode, indice) sans JAMAIS donner la réponse.</summary>
    private string TestContext() => _testQuestions.Count > 0 && _testFocus >= 0 && _testFocus < _testQuestions.Count
        ? _testGraded.Contains(_testFocus)
            ? $"\n\nTEST EN COURS : l'élève vient de répondre à la question {_testFocus + 1} sur {_testQuestions.Count} : « {_testQuestions[_testFocus].Prompt} ». " +
              "Elle est corrigée : tu peux la lui expliquer en entier et reprendre le cours correspondant, mais ne donne JAMAIS la réponse aux questions suivantes."
            : $"\n\nTEST EN COURS : l'élève passe un test et regarde la question {_testFocus + 1} sur {_testQuestions.Count} : « {_testQuestions[_testFocus].Prompt} ». " +
              "Aide-le à comprendre (méthode, notion, indice) mais ne donne JAMAIS la réponse à cette question ni aux suivantes."
        : "";

    /// <summary>Une notification quand le panneau n'est pas la fenêtre active (l'élève travaille ailleurs pendant que Phiby prépare ou corrige) ; le clic ramène le panneau devant.</summary>
    private void NotifyAway(string title, string text)
    {
        if (_window is { IsVisible: true, IsActive: true }) return;
        _tray.NotifyActionable(title, text, BringToFront);
    }

    private void BringToFront()
    {
        if (_window is not { IsVisible: true } window) { Open(); return; }
        window.Activate();
        NativeMethods.ForceForeground(new System.Windows.Interop.WindowInteropHelper(window).Handle);
        window.FocusInput();
    }

    private (string Model, string Effort)? Resolve(PhibyChoice choice, out ProviderInfo? info, out string? problem)
    {
        info = AiProviders.Find(choice.Provider);
        problem = null;
        if (info is null || AiRuntime.NotReadyReason(choice.Provider) is { } reason)
        {
            problem = $"{info?.Label ?? "Ce fournisseur"} : {AiRuntime.NotReadyReason(choice.Provider) ?? "indisponible"}. Connecte-le dans les réglages.";
            return null;
        }
        return (string.IsNullOrWhiteSpace(choice.Model) ? info.DefaultModel : choice.Model, info.HasEffort(choice.Effort) ? choice.Effort : info.DefaultEffort);
    }

    /// <summary>Une question posée au prof, une réponse complète (jamais montrée dans la conversation) : fabriquer un test, corriger une rédaction, trouver un indice.</summary>
    private async Task<string> AskOnceAsync(PhibyChoice choice, string system, string question, bool withTools, CancellationToken ct)
    {
        var resolved = Resolve(choice, out _, out var problem) ?? throw new LlmException(problem ?? "Fournisseur indisponible.");
        var client = AiRuntime.CreateClient(choice.Provider, choice.AccountId)!;
        var chat = withTools ? NewChat() : new PhibyChat([]);
        var reply = new StringBuilder();
        await chat.AskAsync(client, new ModelEffort(resolved.Model, resolved.Effort), system, question, evt => { if (evt is AgentText text) reply.Append(text.Text); }, ct);
        return reply.ToString();
    }

    private async Task StartTestAsync(TestSpec spec, PhibyChoice choice)
    {
        if (_window is null) return;
        var window = _window;
        _testRun?.Cancel();
        var cts = new CancellationTokenSource();
        _testRun = cts;
        _permissions = choice.Permissions;
        window.PushTest("generating");
        var myRun = 0;
        try
        {
            await EnsureCoursesAsync(cts.Token);
            var prefs = AiRuntime.Prefs.Phiby;
            var hasContext = choice.Permissions.Screen || choice.Permissions.OpenFile || choice.Permissions.Folder;
            var system = PhibyPrompt.Build(TeachingStyle.Direct, choice.Permissions, !string.IsNullOrWhiteSpace(prefs.CoursesFolder), _name, DateTimeOffset.Now, choice.Subject) +
                "\n\nTU PRÉPARES UN TEST : tu réponds uniquement par le JSON demandé, jamais par une conversation.";
            // Génération PAR LOTS de TestSpec.BatchSize : le premier lot ouvre le test (l'élève commence tout de suite), les suivants arrivent pendant qu'il répond.
            // Chaque lot reçoit les énoncés déjà posés pour ne pas se répéter.
            spec = spec.Normalized();
            var batches = TestSpec.Batches(spec.Questions);
            var asked = new List<string>();
            _testQuestions = [];
            _testGraded.Clear();
            _testOutcome.Clear();
            _lastReport = null;
            _pausedTest.Clear();
            window.PushTestPaused(null);
            var all = new List<TestQuestion>();   // tout le test fabriqué jusqu'ici (la liste de l'application peut être vidée par une pause, celle-ci non)
            myRun = ++_genId;
            _generating = true;
            _genPaused = false;
            _needMore = false;
            for (var b = 0; b < batches.Count; b++)
            {
                // Difficulté adaptative : à partir du 2e lot, on attend que l'élève ait entamé la seconde moitié du lot précédent (ou qu'il attende la suite, ou
                // que le test soit mis en pause), puis le prompt reçoit son taux de réussite et ses notions ratées. Voir TestSpec.AdaptiveGate.
                if (b > 0)
                {
                    var gate = TestSpec.AdaptiveGate(batches, b);
                    while (!_genPaused && !_needMore && _testOutcome.Count < gate) await Task.Delay(400, cts.Token);
                    _needMore = false;
                }
                var performance = b > 0 ? TestPerformance.From(_testOutcome, all) : null;
                string reply;
                try
                {
                    reply = await AskOnceAsync(choice, system, PhibyTestPrompt.Build(spec, choice.Subject, hasContext, batches.Count > 1 ? batches[b] : 0, asked, performance), withTools: true, cts.Token);
                }
                catch (Exception ex) when (b > 0 && ex is LlmException or HttpRequestException or InvalidOperationException)
                {
                    Log.Warn("Phiby : suite du test impossible : " + ex.Message);
                    window.PushTestMore([], done: true, error: ex.Message);
                    return;
                }
                var (title, parsed) = PhibyTestPrompt.Parse(reply);
                if (cts.IsCancellationRequested) return;
                var questions = parsed.Where(q => !asked.Contains(q.Prompt, StringComparer.OrdinalIgnoreCase)).Take(batches[b]).ToList();
                if (questions.Count == 0)
                {
                    Log.Warn("Phiby : test illisible : " + (reply.Length > 200 ? reply[..200] : reply));
                    if (b == 0) window.PushTest("failed", "Phiby n'a pas réussi à fabriquer le test. Réessaie, ou donne-lui plus de contexte avec le « + » (écran, fichier ouvert, dossier).");
                    else window.PushTestMore([], done: true, error: "Phiby n'a pas pu fabriquer la suite du test.");
                    return;
                }
                asked.AddRange(questions.Select(q => q.Prompt));
                all.AddRange(questions);
                if (_genPaused)
                {
                    // Test mis en pause pendant la fabrication : la suite rejoint la sauvegarde, pour que la reprise ait tout le test.
                    if (_pausedTest.Load() is { } saved) _pausedTest.Save(saved with { Questions = [..saved.Questions, ..questions] });
                    continue;
                }
                _testQuestions = [..all];
                if (b == 0)
                {
                    _testFocus = 0;
                    window.SetWide(true);
                    window.PushTestQuestions(string.IsNullOrWhiteSpace(title) ? "Test" : title, questions, spec.Questions);
                    NotifyAway("Phiby : ton test est prêt", $"{spec.Questions} question{(spec.Questions > 1 ? "s" : "")} t'attendent. Clique pour commencer.");
                }
                else window.PushTestMore(questions, done: b == batches.Count - 1);
            }
            if (batches.Count == 1) window.PushTestMore([], done: true); // un seul lot : la page sait qu'il n'y a pas de suite à attendre
        }
        catch (OperationCanceledException) { /* l'élève a annulé */ }
        catch (Exception ex) when (ex is LlmException or HttpRequestException or InvalidOperationException)
        {
            Log.Warn("Phiby : test impossible : " + ex.Message);
            window.PushTest("failed", ex.Message);
        }
        finally
        {
            // Fabrication finie (ou arrêtée) : si le test était en pause pendant ce temps, plus rien à attendre.
            if (myRun == _genId) { _generating = false; if (_genPaused) { _genPaused = false; _testRun = null; } }
        }
    }

    private async Task GradeAsync(TestAnswerRequest answer)
    {
        if (_window is null || answer.Index < 0 || answer.Index >= _testQuestions.Count) return;
        var window = _window;
        var q = _testQuestions[answer.Index];
        _testGraded.Add(answer.Index);
        switch (q.Kind)
        {
            case "qcm":
                _testOutcome[answer.Index] = answer.Choice == q.CorrectIndex;
                window.PushTestResult(answer.Index, answer.Choice == q.CorrectIndex, q.Choices[q.CorrectIndex], q.Explanation);
                break;
            case "numeric":
            {
                var verdict = NumericAnswer.Check(q, answer.Value, answer.Unit);
                _testOutcome[answer.Index] = verdict.Ok;
                var note = verdict.Given is null ? "Je n'ai pas lu de nombre dans ta réponse."
                    : verdict.ValueOk && !verdict.UnitOk ? "Bonne valeur, mais pas la bonne unité."
                    : !verdict.ValueOk && verdict.UnitOk ? "L'unité est bonne, mais pas la valeur." : "";
                window.PushTestResult(answer.Index, verdict.Ok, NumericAnswer.Display(q), string.Join(' ', new[] { note, q.Explanation }.Where(t => t.Length > 0)));
                break;
            }
            default:
            {
                var cts = _testRun ?? new CancellationTokenSource();
                try
                {
                    var reply = await AskOnceAsync(_choiceForTest(), "Tu es le professeur qui corrige un test.", PhibyTestPrompt.GradeOpen(q, answer.Text ?? ""), withTools: false, cts.Token);
                    var grade = PhibyTestPrompt.ParseGrade(reply);
                    if (grade is { } graded) _testOutcome[answer.Index] = graded.Ok; // correction illisible : ni juste ni raté, on ne conclut pas
                    window.PushTestResult(answer.Index, grade?.Ok ?? false, q.Reference, grade is { } g && g.Comment.Length > 0 ? g.Comment : grade is null ? "Je n'ai pas pu corriger : compare avec la réponse attendue." : q.Explanation);
                    NotifyAway("Phiby a corrigé ta réponse", grade is null ? "La correction est prête." : grade.Value.Ok ? "Bonne réponse ! Clique pour voir le commentaire." : "Pas tout à fait : clique pour voir la correction.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warn("Phiby : correction impossible : " + ex.Message);
                    window.PushTestResult(answer.Index, false, q.Reference, "Je n'ai pas pu corriger (" + ex.Message + "). Compare avec la réponse attendue.");
                }
                break;
            }
        }
    }

    private PhibyChoice _lastTestChoice = new(AiProviders.OpenAi, null, "", "auto", null, PhibyPermissions.None);
    private PhibyChoice _choiceForTest() => _window?.Choice ?? _lastTestChoice;

    private async Task HintAsync(int index, int number)
    {
        if (_window is null || index < 0 || index >= _testQuestions.Count) return;
        var window = _window;
        try
        {
            window.SetActivity("Phiby cherche un indice…");
            var text = await AskOnceAsync(_choiceForTest(), "Tu es un professeur bienveillant qui donne un indice, jamais la réponse.", PhibyTestPrompt.Hint(_testQuestions[index], number), withTools: false, (_testRun ?? new CancellationTokenSource()).Token);
            window.BeginAssistant();
            window.AppendAssistant(text.Trim());
            window.EndAssistant();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn("Phiby : indice impossible : " + ex.Message);
            window.ShowNotice(ex is LlmException ? "Pas d'indice cette fois : " + ex.Message : UserMessage.Sentence("Pas d'indice cette fois", ex), error: false);
        }
        finally { window.SetActivity(""); }
    }

    private void EndTest(bool paused)
    {
        // En pause pendant que la suite se fabrique : la fabrication continue (sans attendre l'élève) et complète la sauvegarde ; sinon tout s'arrête.
        if (paused && _generating) _genPaused = true;
        else
        {
            _genPaused = false;
            _generating = false;
            _testRun?.Cancel();
            _testRun = null;
        }
        _testQuestions = [];
        _testGraded.Clear();
        _testOutcome.Clear();
        _testFocus = -1;
        if (!paused) _pausedTest.Clear(); // fermer sans pause : plus rien à reprendre ; en pause, la sauvegarde (écrite juste avant par la page) reste
        _window?.PushTestPaused(_pausedTest.Load());
        _window?.SetWide(false);
    }

    /// <summary>Reprend le test mis de côté : les questions (avec leurs réponses, que la page n'a jamais) reviennent côté application, la page retrouve son avancement.</summary>
    private void ResumeTest()
    {
        if (_window is null) return;
        if (_pausedTest.Load() is not { } paused) { _window.PushTestPaused(null); return; }
        // La suite est encore en fabrication (test mis en pause pendant ce temps) : on la laisse finir, elle rejoint le test reprise.
        if (_generating) _genPaused = false;
        else
        {
            _testRun?.Cancel();
            _testRun = new CancellationTokenSource();
        }
        _testQuestions = paused.Questions;
        _testGraded.Clear();
        _testOutcome.Clear();
        _testFocus = 0;
        _lastReport = null;
        _window.SetWide(true);
        _window.PushTestResume(paused);
    }

    /// <summary>Le test est fini : le bilan va dans l'historique (tests.json) et reste disponible pour l'export ; la sauvegarde de reprise disparaît.</summary>
    private void OnTestFinished(TestFinishRequest request)
    {
        var items = request.Items.Where(i => i.Index >= 0 && i.Index < _testQuestions.Count).OrderBy(i => i.Index)
            .Select((i, n) =>
            {
                var q = _testQuestions[i.Index];
                var correct = i.Correct.Length > 0 ? i.Correct : q.Kind switch { "qcm" => q.Choices[q.CorrectIndex], "numeric" => NumericAnswer.Display(q), _ => q.Reference };
                return new TestReportItem(n + 1, q.Kind, q.Prompt, q.Data, i.Given, correct, i.Answered, i.Ok, i.Comment, q.Explanation);
            }).ToList();
        if (items.Count == 0) return;
        var report = new TestReport(DateTimeOffset.Now, request.Title, request.Subject, items.Count, items.Count(i => i.Ok), request.Points, request.Hints, request.BestStreak, request.Seconds, items);
        _lastReport = report;
        _history.Add(report);
        _pausedTest.Clear();
        _window?.PushTestPaused(null);
        if (request.TimeUp) NotifyAway("Phiby : temps écoulé", $"Ton test est terminé : {report.Correct} / {report.Total}. Clique pour voir le bilan.");
    }

    private static readonly Dictionary<TestExportFormat, string> ExportLabels = new()
    {
        [TestExportFormat.Json] = "JSON", [TestExportFormat.Csv] = "CSV (Excel)", [TestExportFormat.Markdown] = "Markdown", [TestExportFormat.Pdf] = "PDF", [TestExportFormat.Errors] = "Fiche d'erreurs (Markdown)"
    };

    /// <summary>« Exporter » : choix du fichier puis écriture du bilan dans le format demandé (le PDF passe par l'impression de WebView2).</summary>
    private async Task ExportAsync(string name)
    {
        if (_window is null) return;
        var window = _window;
        if (_lastReport is not { } report || TestExport.ParseFormat(name) is not { } format)
        {
            window.ShowNotice("Rien à exporter : termine d'abord un test.", error: false);
            return;
        }
        var extension = TestExport.Extension(format);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Exporter le résultat du test",
            FileName = TestExport.FileName(report, format),
            DefaultExt = "." + extension,
            Filter = $"{ExportLabels[format]} (*.{extension})|*.{extension}",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(window) != true) return;
        try
        {
            if (format == TestExportFormat.Pdf) await window.PrintPdfAsync(TestExport.ToHtml(report), dialog.FileName);
            else await File.WriteAllTextAsync(dialog.FileName, TestExport.Render(report, format), new UTF8Encoding(encoderShouldEmitUTF8Identifier: format == TestExportFormat.Csv));
            window.ShowNotice("Exporté : " + dialog.FileName, error: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Log.Warn("Phiby : export impossible : " + ex.Message);
            window.ShowNotice(UserMessage.Sentence("Export impossible", ex), error: true);
        }
    }

    // ------------------------------------------------------------------ la calculatrice (Ctrl+K / Alt+K dans le panneau)

    private void OpenCalculator()
    {
        if (_window is not { IsVisible: true } window || window.Screen is not { } screen) return;
        _calc ??= new CalculatorWindow();
        _ = _calc.ShowLeftOfAsync(window.ActualRect(), screen);
    }

    private void OnAgentEvent(AgentEvent evt)
    {
        void Do()
        {
            if (_window is null) return;
            switch (evt)
            {
                case AgentText text: _window.AppendAssistant(text.Text); _window.SetActivity(""); break;
                case AgentToolStarted started:
                {
                    // L'historique d'actions : une ligne par outil, « en cours » puis « fait » — et la bulle travaille.
                    var step = ToolStepDescriber.Describe(started.Name, started.ArgumentsJson);
                    var id = ++_stepSeq;
                    if (!_openSteps.TryGetValue(started.Name, out var queue)) _openSteps[started.Name] = queue = new Queue<int>();
                    queue.Enqueue(id);
                    if (started.Name == "controle_pc") _controlStep = id;
                    if (started.Name.StartsWith("web_", StringComparison.Ordinal)) _browser?.SetActing(true);
                    if (step.Kind is "edit" or "control") _actedThisTurn = true;
                    _window.PushStep(id, step.Label, step.Detail, step.Kind);
                    _window.SetWorking(step.Kind is "edit" or "control" ? step.Kind : "think");
                    _window.SetActivity(Describe(started.Name));
                    break;
                }
                case AgentToolFinished finished:
                {
                    if (_openSteps.TryGetValue(finished.Name, out var open) && open.Count > 0)
                    {
                        var id = open.Dequeue();
                        _window.PushStepDone(id, finished.Ok, finished.Ok ? "" : finished.Summary);
                        if (id == _controlStep) _controlStep = 0;
                    }
                    _window.SetWorking(null);
                    if (!finished.Ok) _window.SetActivity("Refusé : " + finished.Summary);
                    break;
                }
                case AgentFinished { StepLimit: true }: _window.ShowNotice("Phiby s'est arrêté après trop d'étapes. Reformule ou précise ta question.", error: false); break;
                case AgentFinished { Truncated: true }: _window.ShowNotice("La réponse a été coupée (trop longue). Demande-lui de continuer.", error: false); break;
            }
        }
        if (Application.Current.Dispatcher.CheckAccess()) Do(); else Application.Current.Dispatcher.BeginInvoke(Do);
    }

    private static string Describe(string tool) => tool switch
    {
        "capture_ecran" => "Phiby regarde ton écran…",
        "fenetre_active" => "Phiby regarde la fenêtre active…",
        "presse_papiers" => "Phiby lit ce que tu as copié…",
        "lister_dossier" => "Phiby ouvre ton dossier de cours…",
        "chercher_dans_dossier" => "Phiby cherche dans ton dossier de cours…",
        "lire_fichier" => "Phiby lit un fichier de cours…",
        "web_chercher" => "Phiby cherche sur le web…",
        "web_ouvrir" or "web_retour" => "Phiby ouvre une page web…",
        "web_lire" => "Phiby lit la page…",
        "web_cliquer" or "web_saisir" or "web_defiler" => "Phiby pilote la page… (Échap pour l'arrêter)",
        _ when tool.StartsWith("read_", StringComparison.Ordinal) => "Phiby lit ton cours Nemo…",
        _ when tool.StartsWith("search_", StringComparison.Ordinal) => "Phiby cherche dans tes manuels…",
        _ => "Phiby consulte tes données Nemo…"
    };

    public void Dispose()
    {
        AiRuntime.Changed -= OnPrefsChanged;
        AiRuntime.AccountSwitched -= OnAccountSwitched;
        AiRuntime.ModelsChanged -= OnModelsChanged;
        _running?.Cancel();
        _hotkey.Dispose();
        _focusHotkey.Dispose();
        FocusMode.Stop();
        _calc?.Close();
        if (_browser is not null) { _browser.AllowClose = true; _browser.Close(); }
        if (_window is not null)
        {
            _window.AllowClose = true;
            _window.Close();
        }
    }

    /// <summary>Demande l'accord de l'élève dans la conversation (le panneau affiche la modification et deux boutons).</summary>
    private sealed class ChatApprover(Func<PhibyWindow?> window) : IPhibyApprover
    {
        public Task<bool> ApproveAsync(FileEditRequest request, CancellationToken ct) =>
            window() is { } w ? w.RequestApprovalAsync(request, ct) : Task.FromResult(false);
    }

    /// <summary>Une source d'outils dont l'instance réelle n'existe pas encore à la création de la conversation (le MCP se connecte au premier usage).</summary>
    private sealed class LateToolSource(Func<IToolSource?> resolve) : IToolSource
    {
        public IReadOnlyList<LlmTool> Tools => resolve()?.Tools ?? [];
        public bool Owns(string toolName) => resolve()?.Owns(toolName) ?? false;
        public Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct) =>
            resolve() is { } source ? source.CallAsync(toolName, argumentsJson, ct) : Task.FromResult(new ToolOutcome("Outils Nemo indisponibles.", IsError: true));
    }
}
