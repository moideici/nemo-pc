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
    private readonly GlobalHotkey _hotkey = new();
    private readonly PhibyEnvironment _env = new();
    private readonly PhibyTools _tools;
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

    public PhibyController(TrayController tray, Func<bool> isLocked, Func<Task<string?>> studentName, Action<string> openSection)
    {
        _tray = tray;
        _isLocked = isLocked;
        _studentName = studentName;
        _openSection = openSection;
        _tools = new PhibyTools(() => _permissions, () => AiRuntime.Prefs.Phiby.CoursesFolder, _env, extraFolder: () => _extraFolder);
        _chat = NewChat();
        _hotkey.Pressed += () => Application.Current.Dispatcher.BeginInvoke(Toggle);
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
        // Préchauffage : la page se charge hors de l'écran pendant que Nemo démarre, pour que le raccourci ouvre le panneau instantanément.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += (_, _) => { timer.Stop(); if (AiRuntime.Prefs.Phiby.Enabled) _ = EnsureWindowAsync(); };
        timer.Start();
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

    private PhibyChat NewChat() =>
        // Le MCP est créé à la demande (il faut le jeton) ; GatedToolSource le coupe à chaud quand « Cours Nemo » est décoché.
        new([_tools, new LateToolSource(() => _courses)]);

    /// <summary>Raccourci pressé : cache le panneau s'il est devant, sinon l'ouvre sur l'écran de la fenêtre active.</summary>
    public void Toggle()
    {
        if (_window is { IsVisible: true, IsActive: true }) { _window.Hide(); return; }
        Open();
    }

    /// <summary>Crée la fenêtre et charge la page (une seule fois) : appelée par le préchauffage comme par la première ouverture.</summary>
    private Task EnsureWindowAsync()
    {
        if (_windowReady is not null) return _windowReady;
        var window = new PhibyWindow();
        _window = window;
        window.SendRequested += (text, choice) => _ = AskAsync(text, choice);
        window.ForceRequested += choice => _ = AskAsync(ForcePrompt, choice);
        window.StopRequested += () => _running?.Cancel();
        window.NewConversationRequested += NewConversation;
        window.PickFolderRequested += PickExtraFolder;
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

    private async Task OpenAsync()
    {
        if (_isLocked())
        {
            _tray.Notify("Phiby", "Pas pendant une session verrouillée : finis ta révision d'abord.");
            return;
        }
        if (!AiRuntime.Prefs.Phiby.Enabled) return;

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
            _tray.Notify("Phiby", "Impossible d'ouvrir le panneau : " + ex.Message);
            return;
        }
        var window = _window!;
        var screen = _env.Target != IntPtr.Zero ? Forms.Screen.FromHandle(_env.Target) : Forms.Screen.FromPoint(Forms.Cursor.Position);
        AiRuntime.RefreshStaleModelsInBackground(); // la liste des modèles peut avoir changé depuis hier : relue pendant que l'élève tape
        window.PushProviders();
        window.PushOpenDocument(_env.OpenDocument()); // le fichier ouvert dans la fenêtre d'avant : proposé dans le menu « + »
        window.Show();
        await window.PlaceOnAsync(screen);
        window.Activate();
        NativeMethods.ForceForeground(new System.Windows.Interop.WindowInteropHelper(window).Handle);
        window.FocusInput();
        _ = WarmUpAsync();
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
        var owner = _window is null ? null : new System.Windows.Forms.NativeWindow();
        if (owner is not null) owner.AssignHandle(new System.Windows.Interop.WindowInteropHelper(_window!).Handle);
        try
        {
            if (dialog.ShowDialog(owner) != Forms.DialogResult.OK) return;
        }
        finally { owner?.ReleaseHandle(); }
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
        window.SetBusy(true);
        window.SetActivity("Phiby réfléchit…");
        window.BeginAssistant();
        using var cts = new CancellationTokenSource();
        _running = cts;
        try
        {
            await EnsureCoursesAsync(cts.Token);
            var system = PhibyPrompt.Build(prefs.Style, choice.Permissions, !string.IsNullOrWhiteSpace(prefs.CoursesFolder), _name, DateTimeOffset.Now, choice.Subject);
            await _chat.AskAsync(client, new ModelEffort(model, effort), system, text, OnAgentEvent, cts.Token);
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
            window.ShowNotice("Phiby a rencontré un problème : " + ex.Message, error: true);
        }
        finally
        {
            _running = null;
            window.EndAssistant();
            window.SetBusy(false);
        }
    }

    private void OnAgentEvent(AgentEvent evt)
    {
        void Do()
        {
            if (_window is null) return;
            switch (evt)
            {
                case AgentText text: _window.AppendAssistant(text.Text); _window.SetActivity(""); break;
                case AgentToolStarted started: _window.SetActivity(Describe(started.Name)); break;
                case AgentToolFinished { Ok: false } failed: _window.SetActivity("Refusé : " + failed.Summary); break;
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
        if (_window is not null)
        {
            _window.AllowClose = true;
            _window.Close();
        }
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
