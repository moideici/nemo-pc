using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using NemoPc.Core.Ai;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>Le choix fait dans le panneau pour la prochaine question (fournisseur, compte, modèle, effort, prof, autorisations).</summary>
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
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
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
                case "hide": Hide(); break;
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

    private static PhibyChoice ReadChoice(JsonElement c)
    {
        string Str(string name) => c.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        var permissions = c.TryGetProperty("permissions", out var p) && p.ValueKind == JsonValueKind.Object
            ? new PhibyPermissions(Flag(p, "screen"), Flag(p, "folder"), Flag(p, "clipboard"), Flag(p, "courses"))
            : PhibyPermissions.None;
        var effort = Str("effort");
        return new PhibyChoice(Str("provider"), Str("account") is { Length: > 0 } account ? account : null, Str("model"), effort.Length == 0 ? "auto" : effort,
            Str("subject") is { Length: > 0 } subject ? subject : null, permissions);
    }

    private static bool Flag(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>Un lien d'une réponse : ouvert dans le navigateur par défaut, http(s) seulement (jamais un fichier, un script ou un autre protocole).</summary>
    private static void OpenLink(string? url)
    {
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
        var choice = AiRuntime.Prefs.ChoiceFor(info.Id);
        return new
        {
            id = info.Id,
            label = info.Label,
            @short = info.Id switch { AiProviders.OpenAi => "OpenAI", AiProviders.Gemini => "Gemini", _ => "Claude API" },
            ready = AiRuntime.IsReady(info.Id),
            accounts,
            models = info.Models.Select(m => new { id = m.Id, label = m.Label }),
            efforts = info.Efforts,
            defaults = new { model = choice.Model, effort = choice.Effort }
        };
    }

    private static IEnumerable<object> Providers() => AiProviders.Natives.Select(ProviderView);

    /// <summary>Envoie à la page tout ce dont elle a besoin au départ : thème, fournisseurs, valeurs par défaut des réglages, profs.</summary>
    public void PushInit(PhibyPrefs defaults, string hotkey)
    {
        var info = AiProviders.Find(defaults.Provider) ?? AiProviders.OpenAiInfo;
        Send(new
        {
            type = "init",
            theme = Charte.IsDark ? "dark" : "light",
            calm = !Motion.Enabled,
            hotkey,
            subjects = PhibyPrompt.Subjects,
            providers = Providers(),
            choice = new
            {
                provider = info.Id,
                account = AiRuntime.Prefs.Ordered(info.Id).FirstOrDefault()?.Id ?? "",
                model = defaults.Model,
                effort = defaults.Effort,
                subject = "",
                permissions = new { screen = defaults.Permissions.Screen, folder = defaults.Permissions.Folder, clipboard = defaults.Permissions.Clipboard, courses = defaults.Permissions.Courses }
            }
        });
    }

    /// <summary>Met à jour l'état « connecté / pas connecté » des fournisseurs et comptes (après une connexion dans les réglages).</summary>
    public void PushProviders() => Send(new { type = "providers", providers = Providers() });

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

    public void PlaceOn(Forms.Screen screen)
    {
        var work = screen.WorkingArea;
        new WindowInteropHelper(this).EnsureHandle();
        var dpi = VisualTreeHelper.GetDpi(this);
        var width = Math.Max(380 * dpi.DpiScaleX, work.Width / 6.0);   // 1/6 de l'écran, sans descendre sous une largeur lisible
        Left = (work.Right - width) / dpi.DpiScaleX;
        Top = work.Top / dpi.DpiScaleY;
        Width = width / dpi.DpiScaleX;
        Height = work.Height / dpi.DpiScaleY;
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
