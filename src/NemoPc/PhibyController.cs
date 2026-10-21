using System.Windows;
using System.Windows.Threading;
using NemoPc.Core.Ai;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>
/// Phiby, le compagnon de révision : le raccourci global ouvre (ou cache) le panneau, et chaque question lance l'agent (<see cref="PhibyChat"/>) avec le
/// fournisseur, le modèle, l'effort et les autorisations choisis dans le panneau (valeurs par défaut = réglages). Phiby ne fait RIEN pendant un
/// verrou de révision : l'élève est censé réviser, pas demander à un assistant.
/// </summary>
internal sealed class PhibyController : IDisposable
{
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
    private CancellationTokenSource? _running;
    private string? _name;
    private bool _registered;
    private bool _unavailableNotified;
    private PhibyPermissions _permissions = PhibyPermissions.None;

    public PhibyController(TrayController tray, Func<bool> isLocked, Func<Task<string?>> studentName, Action<string> openSection)
    {
        _tray = tray;
        _isLocked = isLocked;
        _studentName = studentName;
        _openSection = openSection;
        _tools = new PhibyTools(() => _permissions, () => AiRuntime.Prefs.Phiby.CoursesFolder, _env);
        _chat = NewChat();
        _hotkey.Pressed += () => Application.Current.Dispatcher.BeginInvoke(Toggle);
        AiRuntime.Changed += OnPrefsChanged;
    }

    /// <summary>Le raccourci en clair pour le menu (« Ctrl+Alt+Space »), avec la mention s'il n'a pas pu être pris.</summary>
    public string HotkeyText => Hotkey.TryParse(AiRuntime.Prefs.Phiby.Shortcut, out var hotkey) ? hotkey.Display() : AiRuntime.Prefs.Phiby.Shortcut;

    public bool HotkeyActive => _registered;

    public void Start() => ApplyHotkey(notify: true);

    private void OnPrefsChanged() => Application.Current.Dispatcher.BeginInvoke(() => ApplyHotkey(notify: false));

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
        return new PhibyChat([_tools, new LateToolSource(() => _courses)]);
    }

    /// <summary>Raccourci pressé : cache le panneau s'il est devant, sinon l'ouvre sur l'écran de la fenêtre active.</summary>
    public void Toggle()
    {
        if (_window is { IsVisible: true, IsActive: true }) { _window.Hide(); return; }
        Open();
    }

    public void Open()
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

        if (_window is null)
        {
            _window = new PhibyWindow();
            _window.SendRequested += text => _ = AskAsync(text);
            _window.ForceRequested += () => _ = AskAsync("Je force : donne-moi directement la réponse à ma dernière question, complète, puis la méthode en deux lignes.");
            _window.StopRequested += () => _running?.Cancel();
            _window.NewConversationRequested += NewConversation;
            _window.ChoiceChanged += () => _permissions = _window.Choice.Permissions;
            _window.Load(AiRuntime.Prefs.Phiby);
            _permissions = _window.Choice.Permissions;
        }
        else
        {
            RefreshProviderLabels();
        }

        var screen = _env.Target != IntPtr.Zero ? Forms.Screen.FromHandle(_env.Target) : Forms.Screen.FromPoint(Forms.Cursor.Position);
        _window.Show();
        _window.PlaceOn(screen);
        _window.Activate();
        NativeMethods.ForceForeground(new System.Windows.Interop.WindowInteropHelper(_window).Handle);
        _window.FocusInput();
        _ = WarmUpAsync();
    }

    private void RefreshProviderLabels()
    {
        if (_window is null) return;
        var choice = _window.Choice;
        _window.Load(AiRuntime.Prefs.Phiby with { Provider = choice.Provider, Model = choice.Model, Effort = choice.Effort, Permissions = choice.Permissions });
    }

    private void NewConversation()
    {
        _running?.Cancel();
        _chat = NewChat();
        _window?.Clear();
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

    private async Task AskAsync(string text)
    {
        if (_window is null || _running is not null) return;
        _window.HideNotice();
        var choice = _window.Choice;
        var info = AiProviders.Find(choice.Provider);
        if (info is null || AiRuntime.NotReadyReason(choice.Provider) is { } reason)
        {
            _window.ShowNotice($"{info?.Label ?? "Ce fournisseur"} : {AiRuntime.NotReadyReason(choice.Provider) ?? "indisponible"}. Connecte-le dans les réglages.", error: true, "Ouvrir les réglages", () => _openSection("Réglages"));
            return;
        }
        var client = AiRuntime.CreateClient(choice.Provider)!;
        var prefs = AiRuntime.Prefs.Phiby;
        var effort = info.HasEffort(choice.Effort) ? choice.Effort : info.DefaultEffort;
        var model = string.IsNullOrWhiteSpace(choice.Model) ? info.DefaultModel : choice.Model;

        _permissions = choice.Permissions;
        _window.AddUser(text);
        _window.SetBusy(true);
        _window.SetActivity("Phiby réfléchit…");
        _window.BeginAssistant();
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
            _window.SetActivity("Arrêté.");
        }
        catch (LlmException ex)
        {
            Log.Warn("Phiby : " + ex.Message);
            _window.ShowNotice(ex.Message, error: true, ex.AuthProblem ? "Ouvrir les réglages" : null, ex.AuthProblem ? () => _openSection("Réglages") : null);
        }
        catch (Exception ex)
        {
            Log.Error("Phiby : échec", ex);
            _window.ShowNotice("Phiby a rencontré un problème : " + ex.Message, error: true);
        }
        finally
        {
            _running = null;
            _window.EndAssistant();
            _window.SetBusy(false);
            if (_window.IsVisible) _window.SetActivity("");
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
