using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Forms = System.Windows.Forms;

namespace NemoPc.Locking;

/// <summary>
/// La fenêtre de révision. Verrouillée : plein écran sur son écran, toujours au premier plan, sans barre de titre ni
/// bouton de fermeture. Libre (« Réviser maintenant ») : une fenêtre ordinaire. Affiche les pages web de nemo dans
/// WebView2 — les exercices sont donc EXACTEMENT ceux du téléphone.
/// </summary>
internal sealed class LockWindow : Window
{
    private readonly bool _locked;
    private readonly WebView2 _web = new();
    private readonly TextBlock _title = new();
    private readonly TextBlock _countdown = new();
    private readonly TextBlock _notice = new();
    private readonly Border _noticeHost = new();
    private Button _restart = new();
    private Button _finish = new();
    private Forms.Screen? _screen;
    private string _allowedHost = "";
    private int _loadFailures;

    public LockWindow(bool locked, string title, bool previewBar = false)
    {
        _locked = locked;
        Title = title;
        Charte.StyleWindow(this);
        _web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(Charte.Bg.R, Charte.Bg.G, Charte.Bg.B);
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (locked)
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            ShowInTaskbar = false;
        }
        else
        {
            Width = 1100;
            Height = 820;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var bar = new DockPanel { LastChildFill = true, Margin = new Thickness(12, 8, 12, 8) };
        var logo = Charte.Logo(24);
        logo.VerticalAlignment = VerticalAlignment.Center;
        logo.Margin = new Thickness(4, 0, 14, 0);
        DockPanel.SetDock(logo, Dock.Left);

        _title.Text = title;
        _title.Foreground = Charte.InkBrush;
        _title.FontFamily = Charte.Display;
        _title.FontSize = 18;
        _title.Margin = new Thickness(0, 0, 14, 0);
        _title.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(_title, Dock.Left);

        // Chrono en DM Mono dans une pastille carte (texte encre/craie sur carte : paire définie ensemble).
        _countdown.Foreground = Charte.InkBrush;
        _countdown.FontFamily = Charte.Mono;
        _countdown.FontSize = 15;
        _countdown.VerticalAlignment = VerticalAlignment.Center;
        var countdownPill = new Border
        {
            Background = Charte.CardBrush, BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(Charte.Stroke),
            CornerRadius = new CornerRadius(Charte.Radius), Padding = new Thickness(12, 3, 12, 4), Margin = new Thickness(8, 0, 4, 0),
            Child = _countdown
        };
        DockPanel.SetDock(countdownPill, Dock.Right);

        var restart = Charte.MakeButton("Nouvelle série");
        restart.Padding = new Thickness(14, 4, 14, 5);
        restart.Margin = new Thickness(8, 0, 0, 0);
        restart.Visibility = Visibility.Collapsed;
        restart.Click += (_, _) => RestartRequested?.Invoke();
        _restart = restart;
        DockPanel.SetDock(_restart, Dock.Right);

        var finish = Charte.MakeButton("Terminer la révision", ButtonKind.Primary);
        finish.Padding = new Thickness(14, 4, 14, 5);
        finish.Margin = new Thickness(8, 0, 0, 0);
        finish.Visibility = Visibility.Collapsed;
        finish.Click += (_, _) => FinishRequested?.Invoke();
        _finish = finish;
        DockPanel.SetDock(_finish, Dock.Right);

        // Avis = surlignage jaune, texte encre fixe.
        _notice.Foreground = Charte.FixedInkBrush;
        _notice.FontFamily = Charte.Body;
        _notice.FontSize = 14;
        _notice.FontWeight = FontWeights.Bold;
        _notice.TextTrimming = TextTrimming.CharacterEllipsis;
        _noticeHost.Background = Charte.B(Charte.Jaune);
        _noticeHost.BorderBrush = Charte.InkBrush;
        _noticeHost.BorderThickness = new Thickness(Charte.Stroke);
        _noticeHost.CornerRadius = new CornerRadius(Charte.Radius);
        _noticeHost.Padding = new Thickness(12, 3, 12, 4);
        _noticeHost.HorizontalAlignment = HorizontalAlignment.Left;
        _noticeHost.VerticalAlignment = VerticalAlignment.Center;
        _noticeHost.Visibility = Visibility.Collapsed;
        _noticeHost.Child = _notice;

        bar.Children.Add(logo);
        bar.Children.Add(_title);
        bar.Children.Add(countdownPill);
        bar.Children.Add(_finish);
        bar.Children.Add(_restart);
        bar.Children.Add(_noticeHost);
        var barFrame = new Border
        {
            Background = Charte.CardBrush, BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(0, 0, 0, Charte.Stroke), Child = bar
        };
        if (!locked && !previewBar) barFrame.Visibility = Visibility.Collapsed;

        Grid.SetRow(barFrame, 0);
        Grid.SetRow(_web, 1);
        root.Children.Add(barFrame);
        root.Children.Add(_web);
        Content = root;

        Closing += (_, e) =>
        {
            if (_locked && !AllowClose) e.Cancel = true; // Alt+F4 n'ouvre aucune porte
        };
    }

    /// <summary>Vrai une fois la session finie : seul moment où la fenêtre a le droit de se fermer.</summary>
    public bool AllowClose { get; set; }

    /// <summary>
    /// Faux UNIQUEMENT pour la fenêtre de connexion à Claude (hors verrou, une fois) : un login claude.ai passe
    /// souvent par un domaine tiers (Google, Microsoft…) que le filtre d'hôte bloquerait sinon. Vrai partout
    /// ailleurs, y compris pendant le verrou : la navigation y reste toujours limitée à un seul hôte à la fois.
    /// </summary>
    public bool RestrictNavigation { get; set; } = true;

    /// <summary>La page a posté un résultat. Paramètre : false = arrêt avant la fin, sinon fini (voir WebShim).</summary>
    public event Action<bool?>? ResultPosted;
    public event Action? RestartRequested;
    public event Action? FinishRequested;
    /// <summary>La page reste inaccessible après plusieurs essais (serveur en panne, hors ligne).</summary>
    public event Action? LoadFailed;
    /// <summary>Une navigation vient de charger avec succès (après les éventuels essais internes).</summary>
    public event Action? PageLoaded;
    /// <summary>La page annonce la fin de la session EN LOCAL (résultat enregistré dans sa file d'envoi, peut-être pas
    /// encore reçu par le serveur). Paramètre : false = arrêt volontaire, sinon fini (voir WebShim, LockSession).</summary>
    public event Action<bool?>? LocalResult;
    /// <summary>Le service worker a (ou n'a PAS pu) pré-charger tout le parcours affiché pour l'usage hors ligne.</summary>
    public event Action<bool>? OfflineReadyChanged;
    /// <summary>Nombre de résultats que la page n'a pas encore pu envoyer au serveur.</summary>
    public event Action<int>? PendingResultsChanged;

    /// <summary>L'adresse actuellement affichée (null avant l'initialisation) — sert à retenir la conversation Claude.</summary>
    public string? CurrentUrl => _web.CoreWebView2?.Source;

    /// <summary>Recharge la page après une coupure : repart de zéro sur le compteur d'essais internes.</summary>
    public void Retry()
    {
        _loadFailures = 0;
        _web.Reload();
    }

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public async Task InitializeAsync(string allowedHost)
    {
        _allowedHost = allowedHost;
        Directory.CreateDirectory(AppPaths.WebViewData);
        var env = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewData);
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        if (_locked) core.Settings.AreBrowserAcceleratorKeysEnabled = false; // pas de Ctrl+N, F12, Ctrl+P...
        await core.AddScriptToExecuteOnDocumentCreatedAsync(WebShim.Script);

        core.WebMessageReceived += OnWebMessage;
        core.NewWindowRequested += (_, e) => e.Handled = true; // aucune nouvelle fenêtre : ce serait une porte de sortie
        core.NavigationStarting += (_, e) =>
        {
            // La fenêtre n'affiche QU'UN SEUL hôte à la fois (nemo, ou claude.ai pendant la construction) : un lien
            // externe (ou une redirection) en ferait sinon un navigateur ordinaire. RestrictNavigation=false
            // uniquement pour la connexion Claude hors verrou (le login passe souvent par un domaine tiers).
            if (RestrictNavigation && Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Scheme != "about" && !string.Equals(uri.Host, _allowedHost, StringComparison.OrdinalIgnoreCase))
            {
                Log.Warn($"Navigation bloquée vers {uri.Host}");
                e.Cancel = true;
            }
        };
        core.NavigationCompleted += OnNavigationCompleted;
        core.ProcessFailed += (_, e) =>
        {
            Log.Warn($"Processus WebView2 en échec : {e.ProcessFailedKind}");
            Dispatcher.BeginInvoke(() => _web.Reload());
        };
    }

    /// <summary>Change l'hôte autorisé (bascule entre la phase Claude et la phase exercice, par ex.) : à appeler
    /// AVANT <see cref="Navigate"/> vers ce nouvel hôte.</summary>
    public void SetAllowedHost(string host) => _allowedHost = host;

    public void PlaceOn(Forms.Screen screen)
    {
        _screen = screen;
        ApplyBounds();
    }

    /// <summary>Recouvre exactement l'écran (barre des tâches comprise), au pixel près.</summary>
    public void ApplyBounds()
    {
        var hwnd = Handle;
        if (hwnd == IntPtr.Zero || _screen is null) return;
        var b = _screen.Bounds;
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, b.X, b.Y, b.Width, b.Height, NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOACTIVATE);
    }

    public void Navigate(string url)
    {
        _loadFailures = 0;
        _web.CoreWebView2.Navigate(url);
    }

    public void SetCountdown(TimeSpan remaining, DateTimeOffset endsAt)
    {
        _countdown.Text = $"jusqu'à {endsAt.ToLocalTime():HH:mm}  ·  reste {(int)remaining.TotalMinutes:00}:{remaining.Seconds:00}";
    }

    /// <param name="restartLabel">Texte du bouton restart, ou null pour le cacher (« Nouvelle série » pendant la
    /// construction/un arrêt anticipé, « Réitérer » après une session finie).</param>
    /// <param name="offerFinish">Affiche « Terminer la révision » — uniquement après une vraie fin de session.</param>
    public void ShowNotice(string text, string? restartLabel, bool offerFinish)
    {
        _notice.Text = text;
        _noticeHost.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        _restart.Content = restartLabel ?? "Nouvelle série";
        _restart.Visibility = restartLabel is null ? Visibility.Collapsed : Visibility.Visible;
        _finish.Visibility = offerFinish ? Visibility.Visible : Visibility.Collapsed;
    }

    public Task<string> RunScriptAsync(string script) => _web.CoreWebView2.ExecuteScriptAsync(script);

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(e.TryGetWebMessageAsString());
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var type)) return;
            bool? completed = root.TryGetProperty("completed", out var c) && c.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False
                ? c.GetBoolean()
                : null;
            switch (type.GetString())
            {
                case "resultPosted":
                    Log.Info($"Résultat posté par la page (completed={(completed?.ToString() ?? "null")}).");
                    ResultPosted?.Invoke(completed);
                    break;
                case "localResult":
                    Log.Info($"Fin de session enregistrée localement par la page (completed={(completed?.ToString() ?? "null")}) — confirmation du serveur attendue.");
                    LocalResult?.Invoke(completed);
                    break;
                case "offlineReady":
                    var ready = root.TryGetProperty("ready", out var r) && r.ValueKind == System.Text.Json.JsonValueKind.True;
                    Log.Info(ready
                        ? "Parcours pré-chargé pour le hors ligne."
                        : "Pré-chargement du parcours INCOMPLET : une coupure réseau pourrait l'interrompre.");
                    OfflineReadyChanged?.Invoke(ready);
                    break;
                case "outbox":
                    if (root.TryGetProperty("pending", out var p) && p.TryGetInt32(out var pending)) PendingResultsChanged?.Invoke(pending);
                    break;
            }
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
        {
            Log.Warn("Message de la page illisible : " + ex.Message);
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.IsSuccess)
        {
            _loadFailures = 0;
            PageLoaded?.Invoke();
            return;
        }
        _loadFailures++;
        // L'adresse dans le journal : sans elle, impossible de savoir QUELLE étape a échoué (les coupures du 28/09
        // s'y lisaient « Chargement de la page échoué » sans autre indice).
        Log.Warn($"Chargement de la page échoué ({e.WebErrorStatus}) sur {_web.CoreWebView2?.Source}, essai {_loadFailures}/3.");
        if (_loadFailures >= 3)
        {
            LoadFailed?.Invoke();
            return;
        }
        var retry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        retry.Tick += (_, _) =>
        {
            retry.Stop();
            _web.Reload();
        };
        retry.Start();
    }

    /// <summary>Esc trois fois de suite : porte de sortie RÉSERVÉE au mode développement (--dev), jamais dans l'app livrée.</summary>
    public void EnableDevEscape(Action escape)
    {
        var presses = new List<DateTime>();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            var now = DateTime.UtcNow;
            presses.RemoveAll(t => now - t > TimeSpan.FromSeconds(2));
            presses.Add(now);
            if (presses.Count >= 3) escape();
        };
    }
}
