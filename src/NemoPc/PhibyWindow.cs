using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using NemoPc.Core.Ai;
using NemoPc.Core.Assistants;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>Le choix fait dans le panneau pour la prochaine question (fournisseur, compte, modèle, effort, prof, autorisations).</summary>
/// <summary>La réponse donnée à une question d'un test : un choix (QCM), une valeur et une unité (numérique) ou un texte (rédaction).</summary>
internal sealed record TestAnswerRequest(int Index, int Choice, string? Value, string? Unit, string? Text);

/// <summary>Une ligne du bilan envoyé par la page à la fin d'un test : l'index d'ORIGINE de la question, ce qui a été répondu, le verdict.</summary>
internal sealed record TestFinishItem(int Index, bool Answered, bool Ok, string Given, string Correct, string Comment);

/// <summary>Le bilan d'un test terminé (page -> application) : de quoi remplir l'historique et les exports. <c>TimeUp</c> = le minuteur est arrivé à zéro.</summary>
internal sealed record TestFinishRequest(string Title, string Subject, int Seconds, double Points, int Hints, int BestStreak, bool TimeUp, IReadOnlyList<TestFinishItem> Items);

/// <summary>Le test en cours que la page demande de mettre de côté (pause) : son avancement est opaque pour l'application.</summary>
internal sealed record TestSaveRequest(string Title, string Subject, string ProgressJson, int Answered);

internal sealed record PhibyChoice(string Provider, string? AccountId, string Model, string Effort, string? Subject, PhibyPermissions Permissions);

/// <summary>
/// Phiby : un panneau fin (1/6 de la largeur de l'écran, toute la hauteur utile) collé au bord droit, toujours au premier plan, qui s'ouvre au raccourci
/// clavier. L'AFFICHAGE est une page web locale (Assets/Phiby : même rendu Markdown et maths KaTeX que les questions et réponses du site, hors ligne) dans
/// un WebView2 ; cette fenêtre n'est que la coque : placement, messages JSON avec la page, ouverture des liens. La conversation est dans
/// <see cref="PhibyController"/>. Windows exclut ce panneau des captures d'écran : il n'apparaît jamais sur l'image que Phiby envoie au modèle.
/// </summary>
internal sealed class PhibyWindow : Window
{
    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

    private const uint ExcludeFromCapture = 0x11;
    private const string PageHost = "phiby.nemo.local";

    private readonly WebView2 _web = new() { DefaultBackgroundColor = System.Drawing.Color.Transparent };
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private PhibyChoice _choice = new(AiProviders.OpenAi, null, "", "auto", null, PhibyPermissions.None);

    public event Action<string, PhibyChoice>? SendRequested;
    public event Action<PhibyChoice>? ForceRequested;
    public event Action? StopRequested;
    public event Action? NewConversationRequested;
    /// <summary>Un bouton d'un avis a été cliqué (identifiant, ex. « settings »).</summary>
    public event Action<string>? ActionRequested;
    public event Action<PhibyChoice>? ChoiceChanged;
    /// <summary>L'élève veut ajouter un dossier à cette conversation (bouton « + » → « Un autre dossier »).</summary>
    public event Action? PickFolderRequested;
    /// <summary>L'élève ouvre la visionneuse web (menu « + », droit « Internet »).</summary>
    public event Action? BrowserRequested;
    /// <summary>L'élève retire le dossier ajouté.</summary>
    public event Action? ClearFolderRequested;
    /// <summary>« /teste-moi » : le réglage du test et le choix en cours (fournisseur, modèle, prof, autorisations).</summary>
    public event Action<TestSpec, PhibyChoice>? TestStartRequested;
    public event Action<TestAnswerRequest>? TestAnswered;
    /// <summary>Un indice demandé pour la question (index, numéro de l'indice).</summary>
    public event Action<int, int>? TestHintRequested;
    /// <summary>La question affichée a changé (le prof sait où en est l'élève quand il discute).</summary>
    public event Action<int>? TestFocusChanged;
    /// <summary>Le test se termine (<c>paused</c> = mis en pause : on garde la sauvegarde pour le reprendre).</summary>
    public event Action<bool>? TestEnded;
    public event Action<TestFinishRequest>? TestFinished;
    public event Action<TestSaveRequest>? TestSaveRequested;
    public event Action? TestResumeRequested;
    /// <summary>L'élève a répondu à tout ce qui est chargé et attend la suite du test.</summary>
    public event Action? TestNeedMore;
    public event Action? TestDiscardRequested;
    public event Action? TestHistoryRequested;
    public event Action<string>? TestExportRequested;
    /// <summary>Adresse du serveur Nemo configuré : seuls ses liens d'exercice s'ouvrent dans l'app.</summary>
    public string? NemoServerUrl { get; set; }
    /// <summary>Un lien d'exercice Nemo (déjà vérifié) a été cliqué dans le panneau.</summary>
    public event Action<string>? NemoLinkRequested;
    /// <summary>Ctrl+K ou Alt+K dans le panneau : ouvre la calculatrice.</summary>
    public event Action? CalculatorRequested;

    public PhibyWindow()
    {
        Title = "Phiby";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = true;
        Charte.StyleWindow(this);
        Background = Charte.BgBrush;
        Content = _web;
        SourceInitialized += (_, _) => SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, ExcludeFromCapture);
        // Fermer = cacher : la conversation et les choix restent là pour la prochaine ouverture.
        Closing += (_, e) => { if (!AllowClose) { e.Cancel = true; Hide(); } };
        Topmost = Prefs.AlwaysOnTop;
        WatchFocus();
        WatchMouse();
        // Un réglage changé dans la fenêtre principale s'applique tout de suite, sans redémarrage.
        PhibyWindowSettings.Changed += () => Dispatcher.BeginInvoke(ApplyPrefs);
        LocalPrefs.Changed += () => Dispatcher.BeginInvoke(ApplyPrefs);
    }

    public bool AllowClose { get; set; }
    public PhibyChoice Choice => _choice;
    public Task Ready => _ready.Task;

    /// <summary>Crée le WebView2 et charge la page (la fenêtre doit déjà être affichée : WebView2 ne démarre pas dans une fenêtre jamais montrée).</summary>
    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(AppPaths.PhibyWebViewData);
        var env = await CoreWebView2Environment.CreateAsync(null, AppPaths.PhibyWebViewData);
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = true; // Ctrl + molette ; Ctrl + / − / 0 par WebZoom
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        // Pages locales de Phiby : elles n'appliquent pas le confort du site, le zoom de départ suit « Taille du texte » du profil.
        WebZoom.Attach(_web, () => NemoPc.Core.Locking.WebZoomPolicy.ForComfort(PrefsState.Current.Comfort.Text));
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.SetVirtualHostNameToFolderMapping(PageHost, Path.Combine(AppContext.BaseDirectory, "Assets", "Phiby"), CoreWebView2HostResourceAccessKind.Allow);
        core.WebMessageReceived += OnMessage;
        // La page ne navigue jamais ailleurs, et un lien ne s'ouvre jamais dans le panneau (voir OpenLink).
        core.NewWindowRequested += (_, e) => { e.Handled = true; OpenLink(e.Uri); };
        core.NavigationStarting += (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && !string.Equals(uri.Host, PageHost, StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true;
                OpenLink(e.Uri);
            }
        };
        core.Navigate($"https://{PageHost}/index.html");
    }

    // ------------------------------------------------------------------ messages de la page

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            switch (root.GetProperty("type").GetString())
            {
                case "ready": _ready.TrySetResult(); break;
                case "choice":
                    _choice = ReadChoice(root.GetProperty("choice"));
                    ChoiceChanged?.Invoke(_choice);
                    break;
                case "send":
                    _choice = ReadChoice(root.GetProperty("choice"));
                    SendRequested?.Invoke(root.GetProperty("text").GetString() ?? "", _choice);
                    break;
                case "force":
                    _choice = ReadChoice(root.GetProperty("choice"));
                    ForceRequested?.Invoke(_choice);
                    break;
                case "stop": StopRequested?.Invoke(); break;
                case "new": NewConversationRequested?.Invoke(); break;
                case "testStart":
                {
                    var spec = root.GetProperty("spec");
                    int Int(string name, int fallback) => spec.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : fallback;
                    string Text(string name, string fallback) => spec.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;
                    var form = Text("form", "mixed") switch { "qcm" => TestForm.Qcm, "free" => TestForm.Free, _ => TestForm.Mixed };
                    var test = new TestSpec(Int("minutes", 10), Int("questions", 8), form, Text("level", "controle"), !spec.TryGetProperty("hints", out var h) || h.ValueKind != JsonValueKind.False, Text("topic", "")).Normalized();
                    _choice = ReadChoice(root.GetProperty("choice"));
                    TestStartRequested?.Invoke(test, _choice);
                    break;
                }
                case "testAnswer":
                {
                    string? Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    TestAnswered?.Invoke(new TestAnswerRequest(root.GetProperty("index").GetInt32(), root.TryGetProperty("choice", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : -1, Text("value"), Text("unit"), Text("text")));
                    break;
                }
                case "testHint": TestHintRequested?.Invoke(root.GetProperty("index").GetInt32(), root.GetProperty("number").GetInt32()); break;
                case "testFocus": TestFocusChanged?.Invoke(root.GetProperty("index").GetInt32()); break;
                case "testEnd": TestEnded?.Invoke(root.TryGetProperty("paused", out var paused) && paused.ValueKind == JsonValueKind.True); break;
                case "testFinish": TestFinished?.Invoke(ReadFinish(root)); break;
                case "testSave":
                    TestSaveRequested?.Invoke(new TestSaveRequest(Str(root, "title"), Str(root, "subject"), root.GetProperty("progress").GetRawText(), root.TryGetProperty("answered", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 0));
                    break;
                case "testResume": TestResumeRequested?.Invoke(); break;
                case "testNeedMore": TestNeedMore?.Invoke(); break;
                case "testDiscard": TestDiscardRequested?.Invoke(); break;
                case "testHistory": TestHistoryRequested?.Invoke(); break;
                case "testExport": TestExportRequested?.Invoke(Str(root, "format")); break;
                case "calc": CalculatorRequested?.Invoke(); break;
                case "approval":
                    if (_approvals.TryRemove(root.GetProperty("id").GetString() ?? "", out var pending)) pending.TrySetResult(root.GetProperty("ok").GetBoolean());
                    break;
                case "pickFolder": PickFolderRequested?.Invoke(); break;
                case "browser": BrowserRequested?.Invoke(); break;
                case "clearFolder": ClearFolderRequested?.Invoke(); break;
                case "hide": Hide(); break;
                case "dragStart": BeginDrag(Str(root, "kind")); break;
                case "dragEnd": EndDrag(); break;
                case "resetWidth": ResetWidth(); break;
                case "layout": OnLayoutAction(Str(root, "action")); break;
                case "zoom": OnZoom(Str(root, "direction")); break;
                case "action": ActionRequested?.Invoke(root.GetProperty("id").GetString() ?? ""); break;
                case "copy":
                    try { Clipboard.SetText(root.GetProperty("text").GetString() ?? ""); } catch (COMException) { /* presse-papiers tenu par une autre application */ }
                    break;
                case "link": OpenLink(root.GetProperty("url").GetString()); break;
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Log.Warn("Phiby : message de la page illisible : " + ex.Message);
        }
    }

    private static string Str(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static TestFinishRequest ReadFinish(JsonElement root)
    {
        int Int(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
        double Num(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        var items = root.TryGetProperty("items", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object).Select(i => new TestFinishItem(Int(i, "index"), i.TryGetProperty("answered", out var a) && a.ValueKind == JsonValueKind.True,
                i.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True, Str(i, "given"), Str(i, "correct"), Str(i, "comment"))).ToList()
            : [];
        return new TestFinishRequest(Str(root, "title"), Str(root, "subject"), Int(root, "seconds"), Num(root, "points"), Int(root, "hints"), Int(root, "best"),
            root.TryGetProperty("timeUp", out var t) && t.ValueKind == JsonValueKind.True, items);
    }

    private static PhibyChoice ReadChoice(JsonElement c)
    {
        string Str(string name) => c.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        var permissions = c.TryGetProperty("permissions", out var p) && p.ValueKind == JsonValueKind.Object
            ? new PhibyPermissions(Flag(p, "screen"), Flag(p, "folder"), Flag(p, "clipboard"), Flag(p, "courses"), Flag(p, "openFile"), Flag(p, "control"), Flag(p, "edit"), Flag(p, "web"), Flag(p, "webControl"))
            : PhibyPermissions.None;
        var effort = Str("effort");
        return new PhibyChoice(Str("provider"), Str("account") is { Length: > 0 } account ? account : null, Str("model"), effort.Length == 0 ? "auto" : effort,
            Str("subject") is { Length: > 0 } subject ? subject : null, permissions);
    }

    private static bool Flag(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>Un lien d'une réponse : ouvert dans le navigateur par défaut, http(s) seulement (jamais un fichier, un script ou un autre protocole).</summary>
    private void OpenLink(string? url)
    {
        // Un lien vers un exercice du serveur Nemo configuré s'ouvre dans le lecteur de l'app, pas dans le navigateur.
        if (NemoLinkRequested is not null && ExerciseLink.IsTrusted(url, NemoServerUrl)) { NemoLinkRequested(url!); return; }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("Phiby : lien non ouvert : " + ex.Message); }
    }

    // ------------------------------------------------------------------ vers la page

    private void Send(object message)
    {
        if (_web.CoreWebView2 is null) return;
        _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }

    private static object ProviderView(ProviderInfo info)
    {
        var accounts = AiRuntime.Prefs.Ordered(info.Id).Select(a => new { id = a.Id, label = a.Label, ready = AiRuntime.AccountReady(a) }).ToList();
        var choice = AiRuntime.ChoiceFor(info.Id);
        var catalog = AiRuntime.Catalog.Get(info.Id);
        return new
        {
            id = info.Id,
            label = info.Label,
            @short = info.Id switch { AiProviders.OpenAi => "OpenAI", AiProviders.Gemini => "Gemini", AiProviders.Nvidia => "NVIDIA", _ => "Claude API" },
            ready = AiRuntime.IsReady(info.Id),
            accounts,
            // La liste que le fournisseur propose vraiment (avec les efforts de chaque modèle), sinon la liste de secours.
            models = catalog.Count > 0
                ? catalog.Select(m => (object)new { id = m.Id, label = m.Label, efforts = m.Efforts })
                : info.Models.Select(m => (object)new { id = m.Id, label = m.Label, efforts = (IReadOnlyList<string>?)null }),
            fresh = catalog.Count > 0,
            efforts = info.Efforts,
            defaults = new { model = choice.Model, effort = choice.Effort }
        };
    }

    private static IEnumerable<object> Providers() => AiProviders.Natives.Select(ProviderView);

    /// <summary>Envoie à la page tout ce dont elle a besoin au départ : thème, fournisseurs, valeurs par défaut des réglages, profs.</summary>
    public void PushInit(PhibyPrefs defaults, string hotkey)
    {
        PushAppearance();
        var info = AiProviders.Find(defaults.Provider) ?? AiProviders.OpenAiInfo;
        Send(new
        {
            type = "init",
            theme = Charte.IsDark ? "dark" : "light",
            // L'accent choisi dans Réglages → Apparence : le panneau suit l'interface unique (revue du tour 2, M6).
            accent = $"#{Charte.Action.R:X2}{Charte.Action.G:X2}{Charte.Action.B:X2}",
            onAccent = $"#{Charte.OnAction.R:X2}{Charte.OnAction.G:X2}{Charte.OnAction.B:X2}",
            calm = !Motion.Enabled || Prefs.Animation == "none",
            hotkey,
            subjects = PhibyPrompt.Subjects,
            providers = Providers(),
            choice = new
            {
                provider = info.Id,
                account = AiRuntime.Prefs.Ordered(info.Id).FirstOrDefault()?.Id ?? "",
                model = ResolvedPhibyModel(info, defaults),
                effort = defaults.Effort,
                subject = "",
                permissions = new { screen = defaults.Permissions.Screen, folder = defaults.Permissions.Folder, clipboard = defaults.Permissions.Clipboard, courses = defaults.Permissions.Courses, openFile = defaults.Permissions.OpenFile, control = false, edit = false, web = defaults.Permissions.Web, webControl = defaults.Permissions.Web && defaults.Permissions.WebControl }
            }
        });
    }

    /// <summary>Le modèle par défaut de Phiby, sauf s'il n'existe plus chez le fournisseur (alors le premier modèle proposé).</summary>
    private static string ResolvedPhibyModel(ProviderInfo info, PhibyPrefs defaults) =>
        ModelChoiceResolver.Resolve(new ModelEffort(defaults.Model, defaults.Effort), AiRuntime.Catalog.Get(info.Id), false).Model;

    /// <summary>Met à jour l'état « connecté / pas connecté » des fournisseurs et comptes (après une connexion dans les réglages).</summary>
    public void PushProviders() => Send(new { type = "providers", providers = Providers() });

    /// <summary>Le fichier détecté dans la fenêtre que l'élève utilisait (null = aucun) : le menu « + » le propose.</summary>
    public void PushOpenDocument(OpenDocument? document) => Send(new { type = "openDoc", name = document?.Name, app = document?.App });

    /// <summary>Le dossier ajouté à cette conversation (null = aucun).</summary>
    public void PushExtraFolder(string? folder) => Send(new { type = "extraFolder", name = string.IsNullOrWhiteSpace(folder) ? null : Path.GetFileName(folder.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : folder });

    /// <summary>L'état du test côté page : « generating » (le prof fabrique les questions) ou « failed » (avec la raison).</summary>
    public void PushTest(string state, string? message = null) => Send(new { type = "test", state, message });

    /// <summary>Les questions du test, SANS les réponses : la correction se fait ici, côté application.</summary>
    public void PushTestQuestions(string title, IReadOnlyList<TestQuestion> questions, int total) => Send(new { type = "testQuestions", title, total, questions = questions.Select(PageView) });

    private static object PageView(TestQuestion q) => new { kind = q.Kind, prompt = q.Prompt, data = q.Data, choices = q.Choices, unit = q.UnitChoices.Count > 0 ? "" : q.Unit, unitChoices = q.UnitChoices, circuit = q.Circuit is null ? (object?)null : JsonDocument.Parse(q.Circuit).RootElement };

    /// <summary>Un lot de questions de plus pour le test en cours (génération par lots) ; <paramref name="done"/> = c'est fini (plus de lot à venir), <paramref name="error"/> = la suite n'a pas pu être fabriquée.</summary>
    public void PushTestMore(IReadOnlyList<TestQuestion> questions, bool done, string? error = null) => Send(new { type = "testMore", questions = questions.Select(PageView), done, error });

    /// <summary>Un test en pause existe (null = aucun) : la page propose de le reprendre.</summary>
    public void PushTestPaused(PausedTest? paused) => Send(new { type = "testPaused", paused = paused is null ? null : new { title = paused.Title, subject = paused.Subject, total = paused.Questions.Count, answered = paused.Answered, savedAt = paused.SavedAt } });

    /// <summary>Reprise du test en pause : les questions (sans réponses) et l'avancement sauvegardé par la page.</summary>
    public void PushTestResume(PausedTest paused) => Send(new { type = "testResume", title = paused.Title, subject = paused.Subject, questions = paused.Questions.Select(PageView), progress = JsonDocument.Parse(paused.ProgressJson).RootElement });

    public void PushTestHistory(IReadOnlyList<SubjectScore> subjects, IReadOnlyList<TestRecord> records) => Send(new
    {
        type = "testHistory",
        subjects,
        records = records.Take(30).Select(r => new { date = r.Date, subject = r.Subject, title = r.Title, questions = r.Questions, correct = r.Correct, percent = r.Percent, seconds = r.Seconds, errors = r.Errors.Count })
    });

    /// <summary>Imprime du HTML en PDF avec WebView2 (sans bibliothèque PDF) : une page temporaire, cachée, dans le même profil.</summary>
    public async Task PrintPdfAsync(string html, string path)
    {
        if (_web.CoreWebView2 is null) throw new InvalidOperationException("La page n'est pas prête.");
        var printer = new WebView2();
        var host = new Window { Width = 800, Height = 600, ShowInTaskbar = false, WindowStyle = WindowStyle.None, ShowActivated = false, Left = -32000, Top = -32000, Content = printer };
        host.Show();
        try
        {
            await printer.EnsureCoreWebView2Async(_web.CoreWebView2.Environment);
            var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            printer.CoreWebView2.NavigationCompleted += (_, _) => loaded.TrySetResult();
            printer.NavigateToString(html);
            await loaded.Task;
            var settings = printer.CoreWebView2.Environment.CreatePrintSettings();
            settings.ShouldPrintBackgrounds = true;
            if (!await printer.CoreWebView2.PrintToPdfAsync(path, settings)) throw new IOException("L'impression en PDF a échoué.");
        }
        finally
        {
            printer.Dispose();
            host.Close();
        }
    }

    public void PushTestResult(int index, bool ok, string correct, string comment) => Send(new { type = "testResult", index, ok, correct, comment });

    private Forms.Screen? _screen;
    private bool _wide;
    private bool _shrink;
    private bool _focusMode;
    private string _side = "right";

    private bool _sessionOpen, _homeworkOpen;
    private bool _ghosted;

    private static PhibyWindowPrefs Prefs => PhibyWindowSettings.Current;
    // Pendant le mode focus, le panneau est forcément au-dessus du voile, même s’il est réglé pour passer derrière les autres fenêtres.
    private static IntPtr ZOrder => Prefs.AlwaysOnTop || FocusMode.Active ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST;

    /// <summary>L’activité en cours (normal / séance / test / devoirs) : la fenêtre retient une taille et une place pour chacune.</summary>
    public string Context => PhibyLayout.Context(_wide, _sessionOpen, _homeworkOpen);

    /// <summary>La clé de mémoire de cet écran pour l’activité en cours.</summary>
    private string MemoryKeyFor(Forms.Screen screen) => PhibyLayout.MemoryKey(Prefs, screen.DeviceName, Context);

    /// <summary>Séance ouverte / devoirs affichés : si l’activité change, le panneau reprend la taille et la place retenues pour elle.</summary>
    public void SetContextFlags(bool sessionOpen, bool homeworkOpen)
    {
        if (_sessionOpen == sessionOpen && _homeworkOpen == homeworkOpen) return;
        var before = Context;
        _sessionOpen = sessionOpen;
        _homeworkOpen = homeworkOpen;
        if (before != Context && Prefs.MemoryByContext && IsVisible && _screen is not null && !_dragging) _ = PlaceOnAsync(_screen);
    }

    /// <summary>L’échelle du contenu de la page : taille du texte réglée, multipliée par la loupe si elle est active.</summary>
    private static double PageScale => Prefs.FontScale / 100.0 * Prefs.EffectiveZoom / 100.0;

    /// <summary>Élargit le panneau pour un test (énoncé et réponse côte à côte), ou le remet à sa largeur normale.</summary>
    public void SetWide(bool wide)
    {
        if (_wide == wide || _screen is null) return;
        _wide = wide;
        if (IsVisible) _ = PlaceOnAsync(_screen);
    }

    /// <summary>Réglage « quand une séance est ouverte » : panneau plus étroit (<paramref name="shrink"/>) ou mode focus (compact et discret).</summary>
    public void SetBusyMode(bool shrink, bool focus)
    {
        if (_shrink == shrink && _focusMode == focus) return;
        _shrink = shrink;
        _focusMode = focus;
        ApplyPrefs();
    }

    /// <summary>La zone utile de <paramref name="screen"/> et le rectangle voulu du panneau, en pixels.</summary>
    private (PixelRect Work, PixelRect Target, double Scale) Layout(Forms.Screen screen)
    {
        var w = screen.WorkingArea;
        var scale = ScaleOf(screen);
        var work = new PixelRect(w.X, w.Y, w.Width, w.Height);
        return (work, PhibyLayout.Compute(Prefs, work, scale, Prefs.MemoryFor(MemoryKeyFor(screen)), _wide, _shrink), scale);
    }

    /// <summary>
    /// Le panneau apparaît en glissant depuis son bord (droit ou gauche) : la fenêtre grandit depuis le bord, et la page garde sa largeur FINALE (elle se découvre au lieu de se
    /// serrer : voir « slide » dans phiby.js). Sans mouvement (réglage Windows ou animation « aucune »), il se place directement.
    /// </summary>
    public async Task SlideInAsync(Forms.Screen screen)
    {
        var duration = PhibyLayout.SlideMilliseconds(Prefs, Motion.Enabled);
        if (duration == 0) { await PlaceOnAsync(screen); return; }
        _screen = screen;
        var (work, target, scale) = Layout(screen);
        _side = PhibyLayout.SlideSide(Prefs, work, target);
        var handle = new WindowInteropHelper(this).EnsureHandle();
        const uint flags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW;
        const int start = 24;
        Send(new { type = "slide", width = target.Width / scale / PageScale, side = _side });
        int XFor(int w) => _side == "left" ? target.X : target.Right - w;
        NativeMethods.SetWindowPos(handle, ZOrder, XFor(start), target.Y, start, target.Height, flags);   // arrive sur le bon écran, collé au bord
        ApplyOpacity();
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var vivid = Prefs.Animation == "vivid";
        while (clock.Elapsed.TotalMilliseconds < duration)
        {
            var t = clock.Elapsed.TotalMilliseconds / duration;
            // « douce » : ralentit en arrivant ; « vive » : dépasse un peu sa place avant de se caler.
            var eased = vivid ? 1 + 2.70158 * Math.Pow(t - 1, 3) + 1.70158 * Math.Pow(t - 1, 2) : 1 - Math.Pow(1 - t, 3);
            var w = Math.Max(start, (int)(start + (target.Width - start) * eased));
            NativeMethods.SetWindowPos(handle, ZOrder, XFor(w), target.Y, w, target.Height, flags);
            await Task.Delay(8);
        }
        NativeMethods.SetWindowPos(handle, ZOrder, target.X, target.Y, target.Width, target.Height, flags);
        Send(new { type = "slideDone" });
    }

    /// <summary>Le panneau repart vers son bord en rétrécissant (l'inverse de <see cref="SlideInAsync"/>), puis se cache. Sans mouvement : il se cache directement.</summary>
    public async Task SlideOutAsync()
    {
        if (!IsVisible) return;
        var duration = PhibyLayout.SlideMilliseconds(Prefs, Motion.Enabled, leaving: true);
        if (duration == 0 || _screen is null) { Hide(); return; }
        var handle = new WindowInteropHelper(this).Handle;
        var current = ActualRect();
        var width = Math.Max(current.Right - current.Left, 60);
        const uint flags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW;
        const int end = 24;
        var right = _side != "left";
        var edge = right ? current.Right : current.Left;
        Send(new { type = "slide", width = width / ScaleOf(_screen) / PageScale, side = _side });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed.TotalMilliseconds < duration)
        {
            var t = clock.Elapsed.TotalMilliseconds / duration;
            var eased = t * t;
            var w = (int)(width - (width - end) * eased);
            NativeMethods.SetWindowPos(handle, ZOrder, right ? edge - w : edge, current.Top, w, current.Bottom - current.Top, flags);
            await Task.Delay(8);
        }
        Hide();
        Send(new { type = "slideDone" });
    }

    public async Task PlaceOnAsync(Forms.Screen screen)
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        _screen = screen;
        var (work, target, _) = Layout(screen);
        _side = PhibyLayout.SlideSide(Prefs, work, target);
        const uint flags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW;
        NativeMethods.SetWindowPos(handle, ZOrder, target.X, target.Y, 260, 260, flags);   // arrive sur le bon écran
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);                 // l'échelle de l'écran est prise en compte
        var (_, final, _) = Layout(screen);                                                                                       // recalculé avec l'échelle à jour
        NativeMethods.SetWindowPos(handle, ZOrder, final.X, final.Y, final.Width, final.Height, flags);
        ApplyOpacity();
    }

    // ------------------------------------------------------------------ réglages appliqués à chaud

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int index, int value);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint colorKey, byte alpha, uint flags);

    private const int GwlExStyle = -20, WsExLayered = 0x80000;

    /// <summary>L'opacité de toute la fenêtre (page comprise) : style « en couches » de Windows, retiré à 100 % pour ne rien coûter au rendu normal.</summary>
    private void ApplyOpacity()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var percent = PhibyLayout.EffectiveOpacity(Prefs, _focusMode, _ghosted);
        var style = GetWindowLong(handle, GwlExStyle);
        if (percent >= 100)
        {
            if ((style & WsExLayered) != 0) SetWindowLong(handle, GwlExStyle, style & ~WsExLayered);
            return;
        }
        if ((style & WsExLayered) == 0) SetWindowLong(handle, GwlExStyle, style | WsExLayered);
        SetLayeredWindowAttributes(handle, 0, (byte)(255 * percent / 100), 0x2 /* LWA_ALPHA */);
    }

    /// <summary>Taille de police (et loupe), mode compact, côté, animation, verrou, premier plan, focus : la page les applique en direct.</summary>
    public void PushAppearance()
    {
        var p = Prefs;
        Send(new
        {
            type = "appearance", fontScale = p.FontScale * p.EffectiveZoom / 100.0, compact = p.Compact || _focusMode, side = p.Side, floating = p.Floating,
            calm = !Motion.Enabled || p.Animation == "none", focus = _focusMode, locked = p.Locked, pinned = p.AlwaysOnTop, loupe = p.Loupe, zoom = p.EffectiveZoom,
            focusOn = FocusMode.Active, focusAllowed = p.FocusEnabled
        });
    }

    /// <summary>Réglages changés (ou séance ouverte) : tout se met à jour sans redémarrage, et le panneau visible se replace.</summary>
    public void ApplyPrefs()
    {
        Topmost = Prefs.AlwaysOnTop || FocusMode.Active;
        PushAppearance();
        ApplyOpacity();
        if (IsVisible && _screen is not null && !_dragging) _ = PlaceOnAsync(_screen);
    }

    /// <summary>Un choix du menu de disposition de la page (bouton du haut) : taille prédéfinie, verrou, premier plan, focus, réinitialisation.</summary>
    private void OnLayoutAction(string action)
    {
        if (action.StartsWith("preset:", StringComparison.Ordinal))
        {
            if (!Prefs.Locked) ApplyPreset(action["preset:".Length..]);
            return;
        }
        switch (action)
        {
            case "lock": PhibyWindowSettings.Update(p => p with { Locked = !p.Locked }); break;
            case "pin": PhibyWindowSettings.Update(p => p with { AlwaysOnTop = !p.AlwaysOnTop }); break;
            case "reset": PhibyWindowSettings.Update(p => p.ResetLayout()); break;
            case "focus": FocusToggleRequested?.Invoke(); break;
        }
    }

    /// <summary>Demande de basculer le mode focus (bouton du menu de la page) : le contrôleur décide.</summary>
    public event Action? FocusToggleRequested;

    /// <summary>Applique une taille prédéfinie (étroit / moyen / large / plein écran) sur l’écran actuel, pour l’activité en cours.</summary>
    public void ApplyPreset(string preset)
    {
        if (_screen is null || !PhibyLayout.Presets.Contains(preset)) return;
        var (work, _, scale) = Layout(_screen);
        var r = IsVisible ? ActualRect() : default;
        var current = IsVisible ? new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : Layout(_screen).Target;
        var key = MemoryKeyFor(_screen);
        PhibyWindowSettings.Update(p => PhibyLayout.ApplyPreset(p, key, preset, work, scale, current));
    }

    /// <summary>Loupe : un pas de zoom (Ctrl + molette, Ctrl + / −, menu). Sans effet tant que la loupe est coupée dans les réglages.</summary>
    private void OnZoom(string direction)
    {
        if (!Prefs.Loupe) return;
        PhibyWindowSettings.Update(p => p with { Zoom = direction switch { "in" => PhibyLayout.ZoomStep(p.Zoom, +1), "out" => PhibyLayout.ZoomStep(p.Zoom, -1), _ => 100 } });
    }

    // ------------------------------------------------------------------ poignées (largeur à la souris, déplacement libre) et masquage automatique

    private System.Windows.Threading.DispatcherTimer? _dragTimer;
    private bool _dragging;
    private string _dragKind = "";
    /// <summary>Redimensionnement collé au bord par le seul bord intérieur (comportement historique : seule la largeur change, le panneau reste ancré).</summary>
    private bool _dragAnchoredWidth;
    private System.Drawing.Point _dragOffset;
    private PixelRect _dragStart;

    private PixelRect RectNow()
    {
        var r = ActualRect();
        return new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    /// <summary>Le pointeur est tenu par la page (capture) : on lit sa position à l'écran tant que le bouton est enfoncé. Rien si la disposition est verrouillée.</summary>
    private void BeginDrag(string kind)
    {
        if (_screen is null || Prefs.Locked) return;
        var isMove = kind == "move";
        var edge = kind.StartsWith("resize:", StringComparison.Ordinal) ? kind["resize:".Length..] : "";
        if (!isMove && edge.Length == 0) return;
        // Seul le bord intérieur d'un panneau collé (et plein hauteur) garde l'ancrage : tout autre geste le détache et retient sa taille et sa place.
        var inner = _side == "left" ? "e" : "w";
        _dragAnchoredWidth = !Prefs.Floating && edge == inner;
        if (!_dragAnchoredWidth && !Prefs.Floating) Detach();
        _dragging = true;
        _dragKind = isMove ? "move" : edge;
        _dragStart = RectNow();
        var cursor = Forms.Cursor.Position;
        _dragOffset = new System.Drawing.Point(cursor.X - _dragStart.X, cursor.Y - _dragStart.Y);
        _dragTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        _dragTimer.Tick -= DragTick;
        _dragTimer.Tick += DragTick;
        _dragTimer.Start();
    }

    /// <summary>Le panneau passe en « détaché » (non ancré) à la taille et à la place où il est, pour l'activité en cours.</summary>
    private void Detach()
    {
        if (_screen is null) return;
        var r = RectNow();
        var key = MemoryKeyFor(_screen);
        PhibyWindowSettings.Update(p => (p with { Floating = true }).WithMemory(key, new MonitorMemory(r.Width, r.X, r.Y, r.Height)), notify: false);
        PushAppearance();
    }

    private void DragTick(object? sender, EventArgs e)
    {
        if (!_dragging || _screen is null) return;
        var handle = new WindowInteropHelper(this).Handle;
        var cursor = Forms.Cursor.Position;
        var current = RectNow();
        const uint flags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW;
        if (_dragKind == "move")
        {
            // Le panneau peut passer d'un écran à l'autre : c'est la zone utile de l'écran sous le curseur qui borne et aimante.
            var screen = Forms.Screen.FromPoint(cursor);
            var w = screen.WorkingArea;
            var rect = PhibyLayout.Move(_dragStart, cursor.X, cursor.Y, _dragOffset.X, _dragOffset.Y, new PixelRect(w.X, w.Y, w.Width, w.Height), PhibyLayout.SnapPixels(Prefs, ScaleOf(screen)));
            _screen = screen;
            NativeMethods.SetWindowPos(handle, ZOrder, rect.X, rect.Y, rect.Width, rect.Height, flags);
        }
        else if (_dragAnchoredWidth)
        {
            var (work, _, scale) = Layout(_screen);
            var width = PhibyLayout.WidthForDrag(Prefs, work, scale, current, cursor.X, _side == "left");
            var x = _side == "left" ? current.X : current.Right - width;
            NativeMethods.SetWindowPos(handle, ZOrder, x, current.Y, width, current.Height, flags);
        }
        else
        {
            var w = _screen.WorkingArea;
            var scale = ScaleOf(_screen);
            var rect = PhibyLayout.Resize(_dragKind, _dragStart, cursor.X, cursor.Y, new PixelRect(w.X, w.Y, w.Width, w.Height), scale, PhibyLayout.SnapPixels(Prefs, scale));
            NativeMethods.SetWindowPos(handle, ZOrder, rect.X, rect.Y, rect.Width, rect.Height, flags);
        }
    }

    /// <summary>Fin du geste : la taille (ou la place) est retenue pour cet écran et cette activité, sans replacer la fenêtre.</summary>
    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        _dragTimer?.Stop();
        if (_screen is null) return;
        var r = RectNow();
        var key = MemoryKeyFor(_screen);
        if (_dragAnchoredWidth) PhibyWindowSettings.Update(p => p.Remember(key, width: r.Width), notify: false);
        else PhibyWindowSettings.Update(p => p.WithMemory(key, new MonitorMemory(r.Width, r.X, r.Y, r.Height)), notify: false);
    }

    /// <summary>Double-clic sur un bord latéral : retour à la taille par défaut pour cet écran et cette activité (la place libre est oubliée aussi).</summary>
    private void ResetWidth()
    {
        if (_screen is null || Prefs.Locked) return;
        var key = MemoryKeyFor(_screen);
        PhibyWindowSettings.Update(p => p with { Memory = p.Memory.Where(kv => kv.Key != key).ToDictionary(kv => kv.Key, kv => kv.Value) }, notify: false);
        _ = PlaceOnAsync(_screen);
    }

    private DateTime? _lostFocusAt;
    private System.Windows.Threading.DispatcherTimer? _hideTimer;

    /// <summary>Quelque chose en cours que le masquage automatique ne doit pas interrompre (réponse, boîte de dialogue, calculatrice) ; branché par le contrôleur.</summary>
    public Func<bool>? IsBusyForAutoHide { get; set; }

    /// <summary>Surveille la perte de focus : après le délai choisi sans retour, le panneau se range (voir <see cref="PhibyLayout.ShouldAutoHide"/>).</summary>
    private void WatchFocus()
    {
        Deactivated += (_, _) => _lostFocusAt = DateTime.UtcNow;
        Activated += (_, _) => _lostFocusAt = null;
        _hideTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _hideTimer.Tick += (_, _) =>
        {
            if (!IsVisible || _lostFocusAt is null || _dragging) return;
            if (PhibyLayout.ShouldAutoHide(Prefs, IsActive, IsBusyForAutoHide?.Invoke() ?? false, DateTime.UtcNow - _lostFocusAt.Value))
            {
                _lostFocusAt = null;
                _ = SlideOutAsync();
            }
        };
        _hideTimer.Start();
    }

    private DateTime _mouseAwaySince = DateTime.UtcNow;
    private System.Windows.Threading.DispatcherTimer? _ghostTimer;

    /// <summary>Option « s'effacer » : quand la souris quitte le panneau (et qu'il n'est pas la fenêtre active) depuis le délai choisi, il devient très transparent, puis redevient normal au retour de la souris.</summary>
    private void WatchMouse()
    {
        _ghostTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _ghostTimer.Tick += (_, _) =>
        {
            if (!IsVisible) { SetGhost(false); return; }
            var cursor = Forms.Cursor.Position;
            var r = ActualRect();
            var over = cursor.X >= r.Left && cursor.X <= r.Right && cursor.Y >= r.Top && cursor.Y <= r.Bottom;
            if (over || _dragging) _mouseAwaySince = DateTime.UtcNow;
            SetGhost(PhibyLayout.ShouldGhost(Prefs, over || _dragging, IsActive, DateTime.UtcNow - _mouseAwaySince));
        };
        _ghostTimer.Start();
    }

    private void SetGhost(bool ghosted)
    {
        if (_ghosted == ghosted) return;
        _ghosted = ghosted;
        ApplyOpacity();
    }

    /// <summary>Met du texte dans la saisie (et l'envoie si <paramref name="send"/>) : la question tapée sur l'accueil.</summary>
    public void PushPrefill(string text, bool send) => Send(new { type = "prefill", text, send });

    /// <summary>Une ligne de l'historique d'actions (« Lit le fichier… », « Édite… », « Contrôle le PC… ») : en cours, puis terminée.</summary>
    public void PushStep(int id, string label, string detail, string kind) => Send(new { type = "step", id, label, detail, kind });
    public void PushStepDetail(int id, string detail) => Send(new { type = "stepDetail", id, detail });
    public void PushStepDone(int id, bool ok, string note) => Send(new { type = "stepDone", id, ok, note });

    /// <summary>La bulle travaille (anneau qui tourne) : « edit », « control » ou « think » ; null = au repos.</summary>
    public void SetWorking(string? kind) => Send(new { type = "working", kind });

    /// <summary>Affiche ou masque les boutons de suite sous les réponses (décidé par Phiby avec l'outil « suggestions »).</summary>
    public void PushSuggestions(bool visible) => Send(new { type = "suggestions", visible });

    /// <summary>Ouvre l'écran de réglage du test, rempli avec ce que Phiby propose (outil « proposer_test »).</summary>
    public void PushTestConfig(TestOffer offer) => Send(new { type = "testConfig", topic = offer.Topic, questions = offer.Questions, minutes = offer.Minutes, form = offer.Form, level = offer.Level });

    public void BeginAssistant() => Send(new { type = "assistantStart" });
    public void AppendAssistant(string delta) => Send(new { type = "delta", text = delta });
    public void EndAssistant() => Send(new { type = "assistantEnd" });
    public void SetActivity(string text) => Send(new { type = "activity", text });
    public void SetBusy(bool busy) => Send(new { type = "busy", value = busy });
    public void Clear() => Send(new { type = "clear" });
    public void HideNotice() => Send(new { type = "hideNotice" });
    public void FocusInput()
    {
        _web.Focus();
        Send(new { type = "focus" });
    }

    public void ShowNotice(string text, bool error, string? actionLabel = null, string? actionId = null) =>
        Send(new { type = "notice", text, kind = error ? "error" : "info", action = actionLabel is null || actionId is null ? null : new { label = actionLabel, id = actionId } });

    /// <summary>Capture de la page en PNG (aperçu de développement : un WebView2 ne se laisse pas photographier par WPF).</summary>
    public async Task CaptureAsync(string path)
    {
        await using var file = File.Create(path);
        await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
    }

    /// <summary>Exécute du JavaScript dans la page (aperçu de développement).</summary>
    public Task<string> RunScriptAsync(string script) => _web.CoreWebView2.ExecuteScriptAsync(script);

    // ------------------------------------------------------------------ placement

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(System.Drawing.Point pt, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    /// <summary>L'échelle d'affichage de CET écran (1 = 100 %, 1,5 = 150 %…), lue sur l'écran lui-même et non sur la fenêtre, qui est peut-être encore sur un autre.</summary>
    internal static double ScaleOf(Forms.Screen screen)
    {
        try
        {
            var center = new System.Drawing.Point(screen.Bounds.Left + screen.Bounds.Width / 2, screen.Bounds.Top + screen.Bounds.Height / 2);
            var monitor = MonitorFromPoint(center, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out var dpi, out _) == 0 && dpi >= 96) return dpi / 96.0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Windows trop ancien : échelle de la fenêtre, faute de mieux
        }
        return 1.0;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RectPx rect);

    [StructLayout(LayoutKind.Sequential)]
    public struct RectPx { public int Left, Top, Right, Bottom; }

    /// <summary>Où la fenêtre est vraiment, en pixels (aperçu de développement : vérifier le placement sur chaque écran).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource<bool>> _approvals = new();

    /// <summary>Montre à l'élève, DANS la conversation, ce que Phiby veut écrire, et attend son « Autoriser » ou son « Refuser ». Annulé ou fermé : refusé.</summary>
    public async Task<bool> RequestApprovalAsync(FileEditRequest request, CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString("N");
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _approvals[id] = pending;
        Send(new { type = "approve", id, path = request.Path, kind = request.Kind, preview = request.Preview });
        using var registration = ct.Register(() => pending.TrySetResult(false));
        try { return await pending.Task.ConfigureAwait(false); }
        finally { _approvals.TryRemove(id, out _); Send(new { type = "approveDone", id }); }
    }

    /// <summary>Le point (en pixels d'écran) tombe-t-il sur ce panneau ? Phiby ne clique jamais sur lui-même.</summary>
    public bool Contains(int x, int y)
    {
        var r = ActualRect();
        return IsVisible && x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom;
    }

    public Forms.Screen? Screen => _screen;

    /// <summary>Un test est en cours (le panneau est élargi).</summary>
    public bool IsWide => _wide;

    public RectPx ActualRect()
    {
        GetWindowRect(new WindowInteropHelper(this).Handle, out var rect);
        return rect;
    }

    /// <summary>Place la fenêtre hors de l'écran (préchauffage : WebView2 a besoin d'une fenêtre affichée, mais l'élève ne doit rien voir).</summary>
    public void PlaceOffscreen()
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;
        Top = -32000;
        Width = 420;
        Height = 700;
        ShowActivated = false;
    }
}
