using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using NemoPc.Core.Ai;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>
/// La visionneuse web de Phiby : une fenêtre à côté du panneau où Phiby (droit « Internet ») cherche, ouvre et lit des pages, et (droit « Piloter des pages »)
/// y clique, écrit et fait défiler — sous les yeux de l'élève, qui peut aussi s'en servir lui-même. Garde-fous : chaque navigation (Phiby, élève, cadre,
/// nouvelle fenêtre) passe par <see cref="WebUrlPolicy"/> ; requêtes vers le réseau local bloquées ; téléchargements annulés ; autorisations (caméra, micro,
/// position…) refusées ; profil à part en navigation privée, sans remplissage automatique ni mots de passe ; journal des pages visible (bouton « Journal »).
/// Échap, « Arrêter Phiby » ou le Stop du panneau coupent ce que fait Phiby.
/// </summary>
internal sealed class PhibyBrowserWindow : Window, IPhibyBrowser
{
    private readonly WebView2 _web = new() { DefaultBackgroundColor = System.Drawing.Color.White };
    private readonly TextBox _address = new();
    private readonly Button _back, _forward, _reload, _journalButton, _stop;
    private readonly Border _banner;
    private readonly TextBlock _status = new();
    private readonly Border _journal;
    private readonly StackPanel _journalList = new();
    private readonly WebVisitLog _log;
    private readonly Func<WebContext> _context;
    private readonly Func<string?> _searchTemplate;
    private Task? _ready;
    private volatile string? _currentUrl;
    private bool _phibyNavigating;
    private bool _loading;
    private TaskCompletionSource<WebNavigation>? _pendingNavigation;
    /// <summary>La navigation qu'attend <see cref="_pendingNavigation"/> (la première qui démarre après l'ordre de Phiby ; les redirections gardent le même numéro).</summary>
    private ulong? _awaitedNavigation;
    /// <summary>Les navigations lancées par Phiby (directement ou par un clic) : le journal les lui attribue.</summary>
    private readonly HashSet<ulong> _phibyNavigations = [];
    private string _blockedReason = "";
    private bool _acting;

    /// <summary>L'élève veut arrêter ce que fait Phiby (Échap, bouton « Arrêter Phiby »).</summary>
    public event Action? StopRequested;

    public PhibyBrowserWindow(WebVisitLog log, Func<WebContext> context, Func<string?> searchTemplate)
    {
        _log = log;
        _context = context;
        _searchTemplate = searchTemplate;
        Title = "Phiby — visionneuse web";
        Width = 980;
        Height = 760;
        MinWidth = 420;
        MinHeight = 360;
        ShowInTaskbar = true;
        Charte.StyleWindow(this);
        Background = Charte.BgBrush;

        _back = ToolButton("←", "Page précédente", () => { if (_web.CoreWebView2?.CanGoBack == true) _web.CoreWebView2.GoBack(); });
        _forward = ToolButton("→", "Page suivante", () => { if (_web.CoreWebView2?.CanGoForward == true) _web.CoreWebView2.GoForward(); });
        _reload = ToolButton("⟳", "Recharger", () => _web.CoreWebView2?.Reload());
        _journalButton = ToolButton("Journal", "Les pages ouvertes (par toi ou par Phiby)", ToggleJournal);
        _stop = ToolButton("■ Arrêter Phiby", "Arrête ce que fait Phiby (Échap)", () => StopRequested?.Invoke());
        _stop.Visibility = Visibility.Collapsed;

        Charte.StyleField(_address);
        _address.FontSize = 14;
        _address.Margin = new Thickness(6, 0, 6, 0);
        _address.VerticalContentAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(_address, "Adresse ou recherche");
        _address.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Go(_address.Text); } };
        _address.GotKeyboardFocus += (_, _) => _address.SelectAll();

        var bar = new DockPanel { Margin = new Thickness(10, 8, 10, 8), LastChildFill = true };
        foreach (var b in new[] { _back, _forward, _reload }) { DockPanel.SetDock(b, Dock.Left); bar.Children.Add(b); }
        foreach (var b in new[] { _journalButton, _stop }) { DockPanel.SetDock(b, Dock.Right); bar.Children.Add(b); }
        bar.Children.Add(_address);

        var bannerText = new TextBlock
        {
            Text = "Phiby pilote cette page — Échap ou « Arrêter Phiby » pour reprendre la main.",
            FontFamily = Charte.Body, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Charte.B(Charte.OnAction), TextWrapping = TextWrapping.Wrap
        };
        _banner = new Border { Background = Charte.ActionBrush, Padding = new Thickness(12, 6, 12, 7), Child = bannerText, Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(_banner, AutomationLiveSetting.Assertive);

        _status.FontFamily = Charte.Body;
        _status.FontSize = 12;
        _status.Foreground = Charte.MutedBrush;
        _status.Margin = new Thickness(12, 4, 12, 6);
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        var journalHead = Charte.Caption("Journal des pages");
        journalHead.Margin = new Thickness(0, 0, 0, 6);
        var journalBox = new StackPanel();
        journalBox.Children.Add(journalHead);
        journalBox.Children.Add(Charte.Body14("Tout ce qui s'ouvre ici, par toi ou par Phiby, avec l'heure. Clique une ligne pour y revenir.", muted: true));
        journalBox.Children.Add(new ScrollViewer { Content = _journalList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 4000, Margin = new Thickness(0, 8, 0, 0) });
        _journal = new Border
        {
            Width = 300, Background = Charte.CardBrush, BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(Charte.Stroke, 0, 0, 0),
            Padding = new Thickness(14), Child = journalBox, Visibility = Visibility.Collapsed
        };

        var top = new StackPanel();
        top.Children.Add(bar);
        top.Children.Add(_banner);
        var line = new Border { Height = Charte.Stroke, Background = Charte.LineBrush };
        top.Children.Add(line);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        DockPanel.SetDock(_journal, Dock.Right);
        root.Children.Add(top);
        root.Children.Add(_status);
        root.Children.Add(_journal);
        root.Children.Add(_web);
        Content = root;

        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && _acting) { e.Handled = true; StopRequested?.Invoke(); } };
        // Fermer = cacher : l'historique de navigation reste pour la suite de la conversation.
        Closing += (_, e) => { if (!AllowClose) { e.Cancel = true; Hide(); } };
        _log.Changed += () => Dispatcher.BeginInvoke(RenderJournal);
        _back.IsEnabled = _forward.IsEnabled = false;
        Loaded += (_, _) => { if (ShowActivated) _address.Focus(); };
        SetStatus("Tape une adresse ou une recherche. Phiby ne voit que ce qui s'ouvre ici.");
    }

    public bool AllowClose { get; set; }

    /// <summary>Le panneau de Phiby et son écran, pour poser la visionneuse à côté la première fois (null = écran principal).</summary>
    public Func<(PhibyWindow.RectPx? Panel, Forms.Screen? Screen)>? Anchor { get; set; }

    public string? CurrentUrl => _currentUrl;

    private static Button ToolButton(string text, string help, Action click)
    {
        var button = Ui.Small(text);
        button.Margin = new Thickness(0, 0, 6, 0);
        button.ToolTip = help;
        AutomationProperties.SetName(button, help);
        button.Click += (_, _) => click();
        return button;
    }

    private void SetStatus(string text) => _status.Text = text;

    // ------------------------------------------------------------------ création et sécurité

    /// <summary>Crée le WebView2 (une fois), dans son propre profil en navigation privée, avec tous les garde-fous.</summary>
    private Task EnsureReadyAsync() => _ready ??= InitializeAsync();

    private async Task InitializeAsync()
    {
        Directory.CreateDirectory(AppPaths.PhibyBrowserData);
        var env = await CoreWebView2Environment.CreateAsync(null, AppPaths.PhibyBrowserData, new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = false });
        var options = env.CreateCoreWebView2ControllerOptions();
        options.ProfileName = "phiby-web";
        options.IsInPrivateModeEnabled = true;
        await _web.EnsureCoreWebView2Async(env, options);
        var core = _web.CoreWebView2;
        var s = core.Settings;
        s.AreDevToolsEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsZoomControlEnabled = true;
        s.IsStatusBarEnabled = true;
        // Le seul message accepté d'une page est « esc » (Échap pressé dans la page) : rien d'autre ne remonte vers l'app.
        s.IsWebMessageEnabled = true;
        core.WebMessageReceived += (_, e) =>
        {
            string? message;
            try { message = e.TryGetWebMessageAsString(); } catch (ArgumentException) { return; } // une page qui envoie autre chose qu'un texte : ignoré
            if (_acting && message == "esc") StopRequested?.Invoke();
        };
        await core.AddScriptToExecuteOnDocumentCreatedAsync("document.addEventListener('keydown',function(e){if(e.key==='Escape'&&window.chrome&&chrome.webview)chrome.webview.postMessage('esc');},true);");

        core.NavigationStarting += (_, e) => OnNavigationStarting(e.Uri, e.NavigationId, () => e.Cancel = true, mainFrame: true);
        core.FrameNavigationStarting += (_, e) => OnNavigationStarting(e.Uri, e.NavigationId, () => e.Cancel = true, mainFrame: false);
        core.NavigationCompleted += (_, e) => OnNavigationCompleted(e.NavigationId, e.IsSuccess, e.WebErrorStatus);
        core.SourceChanged += (_, _) => { _currentUrl = core.Source; ShowAddress(); };
        core.DocumentTitleChanged += (_, _) => { if (_currentUrl is { } url) _log.Add(url, core.DocumentTitle, false); };
        core.HistoryChanged += (_, _) => { _back.IsEnabled = core.CanGoBack; _forward.IsEnabled = core.CanGoForward; };
        core.NewWindowRequested += (_, e) =>
        {
            // Jamais de nouvelle fenêtre : le lien s'ouvre ici, s'il est permis.
            e.Handled = true;
            if (WebUrlPolicy.Check(e.Uri, _context()) is { Ok: true } verdict) core.Navigate(verdict.Uri!.AbsoluteUri);
            else SetStatus("Lien bloqué : " + WebUrlPolicy.Check(e.Uri, _context()).Reason);
        };
        core.DownloadStarting += (_, e) =>
        {
            e.Cancel = true;
            e.Handled = true;
            SetStatus("Téléchargement bloqué : la visionneuse de Phiby ne télécharge rien. Si tu as besoin de ce fichier, demande à un adulte.");
            Log.Info("Phiby web : téléchargement bloqué (" + HostOf(e.DownloadOperation?.Uri) + ").");
        };
        core.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; e.Handled = true; };
        // Les sous-ressources (images, scripts, requêtes) vers le PC ou le réseau local : bloquées. Seuls ces motifs passent par le gestionnaire (coût nul ailleurs).
        foreach (var pattern in LocalPatterns) core.AddWebResourceRequestedFilter(pattern, CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || WebUrlPolicy.IsLocalHost(uri.Host))
                e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
        };
    }

    private static readonly string[] LocalPatterns =
        ["file:*", "*://localhost*", "*://127.*", "*://10.*", "*://192.168.*", "*://169.254.*", "*://172.*", "*://100.*", "*://0.*", "*://[*", "*.local/*", "*.lan/*", "*.internal/*", "*.home.arpa/*"];

    private void OnNavigationStarting(string uri, ulong id, Action cancel, bool mainFrame)
    {
        if (mainFrame && _pendingNavigation is not null && _awaitedNavigation is null) _awaitedNavigation = id;
        if (mainFrame && _phibyNavigating) { _phibyNavigations.Add(id); _phibyNavigating = false; }
        // about:blank (page vide), et dans un cadre seulement les pages intégrées (about:, data:) : jamais une page principale en data: ou blob:.
        if (uri == "about:blank" || (!mainFrame && (uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)))) return;
        var verdict = WebUrlPolicy.Check(uri, _context());
        if (!verdict.Ok)
        {
            cancel();
            if (mainFrame) _blockedReason = verdict.Reason;
            SetStatus((mainFrame ? "Page bloquée : " : "Contenu bloqué : ") + verdict.Reason);
            Log.Info($"Phiby web : navigation bloquée ({HostOf(uri)}).");
            if (mainFrame && _awaitedNavigation == id) _pendingNavigation?.TrySetResult(new WebNavigation(false, uri, "", verdict.Reason));
            return;
        }
        if (!mainFrame) return;
        _loading = true;
        _blockedReason = "";
        SetStatus("Chargement de " + HostOf(uri) + "…");
    }

    private void OnNavigationCompleted(ulong id, bool ok, CoreWebView2WebErrorStatus error)
    {
        // Seule la navigation attendue termine l'attente de Phiby (pas une page précédente qui finit de se charger, ni une autre ouverte entre-temps).
        var pending = _awaitedNavigation == id ? _pendingNavigation : null;
        _loading = false;
        var core = _web.CoreWebView2;
        var url = core?.Source ?? "";
        _currentUrl = url;
        ShowAddress();
        var byPhiby = _phibyNavigations.Remove(id);
        if (ok)
        {
            _log.Add(url, core?.DocumentTitle ?? "", byPhiby);
            Log.Info($"Phiby web : page ouverte ({HostOf(url)}){(byPhiby ? " par Phiby" : "")}.");
            SetStatus(byPhiby ? "Ouvert par Phiby." : "");
            pending?.TrySetResult(new WebNavigation(true, url, core?.DocumentTitle ?? ""));
        }
        else if (_blockedReason.Length == 0)
        {
            var message = error switch
            {
                CoreWebView2WebErrorStatus.OperationCanceled => "Chargement interrompu.",
                CoreWebView2WebErrorStatus.HostNameNotResolved or CoreWebView2WebErrorStatus.CannotConnect or CoreWebView2WebErrorStatus.Disconnected => "Site injoignable (pas de connexion, ou site bloqué sur ce PC).",
                CoreWebView2WebErrorStatus.Timeout => "Le site met trop de temps à répondre.",
                CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect or CoreWebView2WebErrorStatus.CertificateExpired or CoreWebView2WebErrorStatus.CertificateIsInvalid
                    or CoreWebView2WebErrorStatus.ClientCertificateContainsErrors or CoreWebView2WebErrorStatus.CertificateRevoked => "Le certificat de ce site n'est pas valable : page non ouverte.",
                _ => "La page n'a pas pu s'ouvrir."
            };
            SetStatus(message);
            pending?.TrySetResult(new WebNavigation(false, url, "", message));
        }
        else pending?.TrySetResult(new WebNavigation(false, url, "", _blockedReason));
        _blockedReason = "";
    }

    private void ShowAddress()
    {
        if (_address.IsKeyboardFocusWithin) return;
        var url = _currentUrl ?? "";
        _address.Text = url == "about:blank" ? "" : url;
    }

    private static string HostOf(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "?";

    /// <summary>Ce que l'élève tape dans la barre : une adresse, ou une recherche avec le moteur réglé.</summary>
    private void Go(string text)
    {
        var target = WebUrlPolicy.FromAddressBar(text, WebSearch.Template(_searchTemplate()));
        var verdict = WebUrlPolicy.Check(target, _context());
        if (!verdict.Ok) { SetStatus("Page bloquée : " + verdict.Reason); return; }
        _web.CoreWebView2?.Navigate(verdict.Uri!.AbsoluteUri);
        _web.Focus();
    }

    // ------------------------------------------------------------------ placement, journal, état

    /// <summary>Montre la visionneuse à côté du panneau de Phiby (dans l'espace qu'il laisse libre), ou au centre de l'écran sans panneau.</summary>
    public async Task ShowBesideAsync(PhibyWindow.RectPx? panel, Forms.Screen? screen)
    {
        await EnsureShownAsync(panel, screen, activate: true);
    }

    private bool _placed;

    private async Task EnsureShownAsync(PhibyWindow.RectPx? panel = null, Forms.Screen? screen = null, bool activate = false)
    {
        if (!IsVisible)
        {
            if (!_placed)
            {
                if (panel is null && Anchor?.Invoke() is { } anchor) (panel, screen) = anchor;
                Place(panel, screen);
            }
            ShowActivated = activate;
            Show();
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (activate) Activate();
        await EnsureReadyAsync();
    }

    private void Place(PhibyWindow.RectPx? panel, Forms.Screen? screen)
    {
        _placed = true;
        var target = screen ?? Forms.Screen.PrimaryScreen;
        if (target is null) return;
        var work = target.WorkingArea;
        var scale = PhibyWindow.ScaleOf(target);
        WindowStartupLocation = WindowStartupLocation.Manual;
        // La place libre à côté du panneau (du côté le plus large), sinon 70 % de l'écran au centre.
        int left = work.Left + 8, right = work.Right - 8;
        if (panel is { } p)
        {
            var spaceLeft = p.Left - work.Left;
            var spaceRight = work.Right - p.Right;
            if (spaceLeft >= spaceRight) right = p.Left - 10; else left = p.Right + 10;
        }
        var width = right - left;
        if (width < 480 * scale) { width = (int)(work.Width * 0.7); left = work.Left + (work.Width - width) / 2; }
        Left = left / scale;
        Top = (work.Top + 8) / scale;
        Width = width / scale;
        Height = (work.Height - 16) / scale;
    }

    /// <summary>Aperçu de développement : le journal ouvert.</summary>
    public void ShowJournalForPreview() { _journal.Visibility = Visibility.Visible; RenderJournal(); }

    private void ToggleJournal()
    {
        _journal.Visibility = _journal.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        RenderJournal();
    }

    private void RenderJournal()
    {
        if (_journal.Visibility != Visibility.Visible) return;
        _journalList.Children.Clear();
        var visits = _log.All;
        if (visits.Count == 0) { _journalList.Children.Add(Charte.Body14("Aucune page pour l'instant.", muted: true)); return; }
        foreach (var visit in visits.Reverse())
        {
            var who = visit.ByPhiby ? "Phiby" : "Toi";
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = Charte.Body, FontSize = 13, Foreground = Charte.InkBrush };
            text.Inlines.Add(new System.Windows.Documents.Run($"{visit.At:HH:mm} · {who}") { Foreground = Charte.MutedBrush });
            text.Inlines.Add(new System.Windows.Documents.LineBreak());
            text.Inlines.Add(new System.Windows.Documents.Run(string.IsNullOrWhiteSpace(visit.Title) ? HostOf(visit.Url) : visit.Title) { FontWeight = FontWeights.SemiBold });
            text.Inlines.Add(new System.Windows.Documents.LineBreak());
            text.Inlines.Add(new System.Windows.Documents.Run(WebData.OneLine(visit.Url, 90)) { Foreground = Charte.MutedBrush, FontSize = 12 });
            var row = new Button
            {
                Content = text, HorizontalContentAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                Padding = new Thickness(4, 6, 4, 6), Cursor = Cursors.Hand, ToolTip = visit.Url, FocusVisualStyle = Charte.FocusRing(8)
            };
            row.Template = TransparentTemplate();
            var url = visit.Url;
            row.Click += (_, _) => Go(url);
            _journalList.Children.Add(row);
        }
    }

    private static ControlTemplate? _transparent;
    private static ControlTemplate TransparentTemplate() => _transparent ??= (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
        "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'><Border Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'><ContentPresenter/></Border></ControlTemplate>");

    /// <summary>Phiby agit (ou a fini) : le bandeau et le bouton « Arrêter Phiby » se montrent pendant qu'il travaille dans la page.</summary>
    public void SetActing(bool acting)
    {
        _acting = acting;
        _banner.Visibility = acting ? Visibility.Visible : Visibility.Collapsed;
        _stop.Visibility = acting ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Un verrou commence : la visionneuse se vide et se cache (la politique refuse de toute façon les pages hors liste pendant un verrou).</summary>
    public void CloseForLock()
    {
        SetActing(false);
        if (_web.CoreWebView2 is { } core && _currentUrl is not (null or "about:blank")) core.Navigate("about:blank");
        if (IsVisible) Hide();
    }

    // ------------------------------------------------------------------ IPhibyBrowser (appelé depuis la boucle de l'agent, hors du fil de l'interface)

    private Task<T> OnUi<T>(Func<Task<T>> work) => Dispatcher.InvokeAsync(work).Task.Unwrap();

    public Task<WebNavigation> NavigateAsync(Uri uri, CancellationToken ct) => OnUi(async () =>
    {
        await EnsureShownAsync();
        var verdict = WebUrlPolicy.Check(uri.AbsoluteUri, _context());
        if (!verdict.Ok) return new WebNavigation(false, uri.AbsoluteUri, "", verdict.Reason);
        _phibyNavigating = true;
        return await WaitNavigationAsync(() => _web.CoreWebView2.Navigate(verdict.Uri!.AbsoluteUri), ct, TimeSpan.FromSeconds(25));
    });

    public Task<WebNavigation> BackAsync(CancellationToken ct) => OnUi(async () =>
    {
        await EnsureShownAsync();
        if (!_web.CoreWebView2.CanGoBack) return new WebNavigation(false, _currentUrl ?? "", "", "Pas de page précédente.");
        _phibyNavigating = true;
        return await WaitNavigationAsync(() => _web.CoreWebView2.GoBack(), ct, TimeSpan.FromSeconds(20));
    });

    private async Task<WebNavigation> WaitNavigationAsync(Action start, CancellationToken ct, TimeSpan timeout)
    {
        var pending = new TaskCompletionSource<WebNavigation>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingNavigation = pending;
        _awaitedNavigation = null;
        using var registration = ct.Register(() => { pending.TrySetCanceled(ct); Dispatcher.BeginInvoke(() => _web.CoreWebView2?.Stop()); });
        start();
        var finished = await Task.WhenAny(pending.Task, Task.Delay(timeout, CancellationToken.None));
        if (_pendingNavigation == pending) { _pendingNavigation = null; _awaitedNavigation = null; }
        if (finished != pending.Task)
        {
            _web.CoreWebView2?.Stop();
            return new WebNavigation(false, _currentUrl ?? "", "", "La page met trop de temps à se charger.");
        }
        var result = await pending.Task; // relance l'annulation éventuelle
        if (result.Ok) await Task.Delay(400, ct); // le temps aux scripts de la page de remplir le contenu
        return result;
    }

    public Task<WebPage> ReadAsync(bool numberElements, CancellationToken ct) => OnUi(async () =>
    {
        await EnsureShownAsync();
        var json = await RunJsonAsync(PhibyBrowserScripts.Read(numberElements));
        var url = _currentUrl ?? "";
        if (json is not { ValueKind: JsonValueKind.Object } o) return new WebPage(url, "", "", []);
        var elements = new List<WebElement>();
        if (o.TryGetProperty("elements", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var e in list.EnumerateArray())
                if (e.TryGetProperty("id", out var id) && id.TryGetInt32(out var n))
                    elements.Add(new WebElement(n, Str(e, "tag"), Str(e, "type"), Str(e, "label"), Str(e, "name"), Str(e, "autocomplete"), Str(e, "href")));
        return new WebPage(Str(o, "url") is { Length: > 0 } u ? u : url, Str(o, "title"), Str(o, "text"), elements);
    });

    public Task<IReadOnlyList<WebSearchHit>> ReadSearchResultsAsync(CancellationToken ct) => OnUi<IReadOnlyList<WebSearchHit>>(async () =>
    {
        var json = await RunJsonAsync(PhibyBrowserScripts.SearchResults);
        if (json is not { ValueKind: JsonValueKind.Array } list) return [];
        return list.EnumerateArray().Where(h => h.ValueKind == JsonValueKind.Object).Select(h => new WebSearchHit(Str(h, "t"), Str(h, "u"), Str(h, "s"))).ToList();
    });

    public Task<WebActionResult> ClickAsync(int id, CancellationToken ct) => OnUi(async () =>
    {
        await EnsureShownAsync();
        _phibyNavigating = true; // avant le clic : la navigation qu'il provoque peut démarrer pendant le script
        var outcome = await RunStringAsync(PhibyBrowserScripts.Click(id));
        if (outcome != "ok") { _phibyNavigating = false; return new WebActionResult(false, ActionProblem(outcome)); }
        await SettleAsync(ct);
        return new WebActionResult(true, $"Clic fait sur [{id}].");
    });

    public Task<WebActionResult> TypeAsync(int id, string text, bool submit, CancellationToken ct) => OnUi(async () =>
    {
        await EnsureShownAsync();
        _phibyNavigating = submit;
        var outcome = await RunStringAsync(PhibyBrowserScripts.Type(id, text, submit));
        if (outcome != "ok") { _phibyNavigating = false; return new WebActionResult(false, ActionProblem(outcome)); }
        if (submit) await SettleAsync(ct);
        return new WebActionResult(true, submit ? $"Texte écrit dans [{id}] et validé." : $"Texte écrit dans [{id}].");
    });

    public Task<WebActionResult> ScrollAsync(bool down, CancellationToken ct) => OnUi(async () =>
    {
        await EnsureShownAsync();
        var where = await RunStringAsync(PhibyBrowserScripts.Scroll(down));
        await Task.Delay(350, ct);
        return new WebActionResult(true, $"Page défilée vers le {(down ? "bas" : "haut")}{(where is { Length: > 0 } w ? $" (position {w} %)" : "")}. Relis (web_lire) pour voir la suite.");
    });

    /// <summary>Après un clic : si une navigation démarre, on attend qu'elle finisse (15 s au plus) ; sinon on laisse un instant à la page pour réagir.</summary>
    private async Task SettleAsync(CancellationToken ct)
    {
        await Task.Delay(500, ct);
        var until = DateTime.UtcNow.AddSeconds(15);
        while (_loading && DateTime.UtcNow < until) await Task.Delay(150, ct);
        await Task.Delay(300, ct);
        _phibyNavigating = false; // un clic qui n'a rien ouvert ne compte pas pour la navigation suivante de l'élève
    }

    private static string ActionProblem(string? code) => code switch
    {
        "missing" => "Cet élément n'est plus dans la page (elle a changé) : relis-la (web_lire).",
        "refused" => "Champ refusé (mot de passe, fichier ou donnée sensible) : l'élève le remplit lui-même s'il le veut.",
        "notfield" => "Cet élément n'est pas un champ où écrire.",
        _ => "L'action n'a pas pu se faire dans la page."
    };

    private async Task<JsonElement?> RunJsonAsync(string script)
    {
        var text = await RunStringAsync(script);
        if (string.IsNullOrEmpty(text)) return null;
        try { return JsonDocument.Parse(text).RootElement.Clone(); }
        catch (JsonException) { return null; }
    }

    /// <summary>Exécute un script de lecture ou d'action et rend la chaîne qu'il renvoie (null si la page ne répond pas).</summary>
    private async Task<string?> RunStringAsync(string script)
    {
        if (_web.CoreWebView2 is null) return null;
        try
        {
            // Une boîte d'alerte de la page bloque le script : l'élève la voit et décide ; Phiby, lui, n'attend pas plus de 10 s.
            var run = _web.CoreWebView2.ExecuteScriptAsync(script);
            if (await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10))) != run) return null;
            var raw = await run;
            return string.IsNullOrEmpty(raw) || raw == "null" ? null : JsonSerializer.Deserialize<string>(raw);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Log.Warn("Phiby web : script refusé par la page : " + ex.Message);
            return null;
        }
    }

    private static string Str(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}

/// <summary>Les scripts injectés dans la page affichée : lecture du texte principal et des éléments, résultats de recherche, actions. Aucune donnée n'est envoyée ailleurs.</summary>
internal static class PhibyBrowserScripts
{
    public static string Read(bool numberElements) => """
        (function (number) {
          function visible(el) {
            var r = el.getBoundingClientRect();
            if (r.width < 2 || r.height < 2) return false;
            var s = getComputedStyle(el);
            return s.visibility !== 'hidden' && s.display !== 'none' && s.opacity !== '0';
          }
          // Le texte principal : menus, pieds de page, encadrés de navigation et boutons « modifier » masqués le temps de la lecture (synchrone : rien ne clignote).
          var hide = document.createElement('style');
          hide.textContent = 'nav,aside,footer,[role=navigation],[role=banner],[role=contentinfo],[role=search],.navbox,.mw-editsection,.noprint,.vector-header-container,.vector-page-toolbar,.vector-column-start,.vector-column-end,#siteSub,#jump-to-nav,.cookie,.cookies,#cookie-banner{display:none!important}';
          document.documentElement.appendChild(hide);
          var candidates = Array.prototype.slice.call(document.querySelectorAll('article, main, [role=main], #content, #main, #mw-content-text, .content, .post, .article, .entry-content'))
            .filter(visible).map(function (c) { return { el: c, n: (c.innerText || '').length }; }).sort(function (a, b) { return b.n - a.n; });
          var root = candidates.length ? candidates[0] : null;
          // le plus précis : un bloc DANS le meilleur qui en garde l'essentiel (60 %) le remplace (ex. le contenu de l'article plutôt que toute la colonne)
          for (var changed = true; changed && root;) {
            changed = false;
            for (var k = 0; k < candidates.length; k++) {
              var c = candidates[k];
              if (c.el !== root.el && root.el.contains(c.el) && c.n >= root.n * 0.6) { root = c; changed = true; break; }
            }
          }
          var rootEl = root && root.n >= 200 ? root.el : document.body;
          var text = rootEl ? (rootEl.innerText || '') : '';
          hide.remove();
          text = text.replace(/[ \t]+\n/g, '\n').replace(/\n{3,}/g, '\n\n').trim().slice(0, 400000);
          var elements = [];
          document.querySelectorAll('[data-phiby-id]').forEach(function (e) { e.removeAttribute('data-phiby-id'); });
          if (number) {
            var n = 0;
            var nodes = document.querySelectorAll('a[href], button, input:not([type=hidden]), textarea, select, summary, [role=button], [role=link], [role=tab], [contenteditable=""], [contenteditable=true]');
            for (var i = 0; i < nodes.length && elements.length < 300; i++) {
              var el = nodes[i];
              if (!visible(el) || el.disabled) continue;
              var tag = el.tagName.toLowerCase();
              var type = tag === 'input' ? (el.getAttribute('type') || 'text').toLowerCase() : (el.isContentEditable && tag !== 'textarea' ? 'editable' : '');
              var label = el.getAttribute('aria-label') || (el.labels && el.labels[0] && el.labels[0].innerText) || el.innerText || el.value || el.getAttribute('placeholder') || el.getAttribute('title') || el.getAttribute('alt') || '';
              if (!label) { var img = el.querySelector && el.querySelector('img[alt]'); if (img) label = img.getAttribute('alt'); }
              label = String(label).replace(/\s+/g, ' ').trim().slice(0, 120);
              if (!label && tag === 'a') continue;
              n++;
              el.setAttribute('data-phiby-id', String(n));
              elements.push({ id: n, tag: tag, type: type, label: label, name: el.getAttribute('name') || el.id || '', autocomplete: el.getAttribute('autocomplete') || '', href: tag === 'a' ? el.href : '' });
            }
          }
          return JSON.stringify({ url: location.href, title: document.title, text: text, elements: elements });
        })(
        """ + (numberElements ? "true" : "false") + ");";

    /// <summary>Les résultats : sélecteurs DuckDuckGo HTML (sans les annonces), puis SearXNG, puis une lecture générique des liens.</summary>
    public const string SearchResults = """
        (function () {
          var out = [];
          document.querySelectorAll('.result:not(.result--ad)').forEach(function (r) {
            var a = r.querySelector('a.result__a'); if (!a) return;
            var s = r.querySelector('.result__snippet');
            out.push({ t: a.innerText, u: a.getAttribute('href'), s: s ? s.innerText : '' });
          });
          if (!out.length) document.querySelectorAll('article.result').forEach(function (r) {
            var a = r.querySelector('h3 a, h4 a, a.url_header'); if (!a) return;
            var s = r.querySelector('.content, p');
            out.push({ t: a.innerText, u: a.href, s: s ? s.innerText : '' });
          });
          if (!out.length) document.querySelectorAll('a[href]').forEach(function (a) {
            var t = (a.innerText || '').trim(); if (t.length > 15) out.push({ t: t, u: a.href, s: '' });
          });
          return JSON.stringify(out.slice(0, 40));
        })();
        """;

    private const string Find = """
        var all = document.querySelectorAll('[data-phiby-id="' + id + '"]');
        if (all.length !== 1) return 'missing'; // absent, ou numéro recopié par la page sur un autre élément : on ne devine pas
        var el = all[0];
        el.scrollIntoView({ block: 'center', inline: 'nearest' });
        var old = el.style.outline; el.style.outline = '3px solid #FF8A6D'; el.style.outlineOffset = '2px';
        setTimeout(function () { el.style.outline = old; el.style.outlineOffset = ''; }, 1400);
        """;

    public static string Click(int id) => "(function (id) {" + Find + """
          if (el.tagName === 'INPUT' && (el.type || '').toLowerCase() === 'file') return 'refused';
          if (el.tagName === 'A') el.removeAttribute('target');
          el.focus(); el.click(); return 'ok';
        })(
        """ + id + ");";

    public static string Type(int id, string text, bool submit) => "(function (id, text, submit) {" + Find + """
          var tag = el.tagName, type = (el.getAttribute('type') || '').toLowerCase(), ac = (el.getAttribute('autocomplete') || '').toLowerCase();
          if (type === 'password' || type === 'file' || type === 'hidden' || /cc-|password|one-time-code/.test(ac)) return 'refused';
          el.focus();
          if (tag === 'INPUT' || tag === 'TEXTAREA') {
            var proto = tag === 'TEXTAREA' ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
            Object.getOwnPropertyDescriptor(proto, 'value').set.call(el, text);
            el.dispatchEvent(new Event('input', { bubbles: true }));
            el.dispatchEvent(new Event('change', { bubbles: true }));
          } else if (tag === 'SELECT') {
            var low = text.toLowerCase(), found = false;
            for (var i = 0; i < el.options.length; i++) { var o = el.options[i]; if (o.value.toLowerCase() === low || o.text.trim().toLowerCase() === low) { el.selectedIndex = i; found = true; break; } }
            if (!found) return 'missing';
            el.dispatchEvent(new Event('change', { bubbles: true }));
          } else if (el.isContentEditable) {
            document.execCommand('selectAll', false, null); document.execCommand('insertText', false, text);
          } else return 'notfield';
          if (submit) {
            var opts = { key: 'Enter', code: 'Enter', keyCode: 13, which: 13, bubbles: true };
            el.dispatchEvent(new KeyboardEvent('keydown', opts)); el.dispatchEvent(new KeyboardEvent('keyup', opts));
            if (el.form) { if (el.form.requestSubmit) el.form.requestSubmit(); else el.form.submit(); }
          }
          return 'ok';
        })(
        """ + id + ", " + JsonSerializer.Serialize(text) + ", " + (submit ? "true" : "false") + ");";

    public static string Scroll(bool down) => """
        (function (down) {
          window.scrollBy({ top: (down ? 1 : -1) * window.innerHeight * 0.85, behavior: 'instant' });
          var max = Math.max(1, document.documentElement.scrollHeight - window.innerHeight);
          return String(Math.round(100 * Math.min(1, window.scrollY / max)));
        })(
        """ + (down ? "true" : "false") + ");";
}
