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
    private static readonly Brush Panel = new SolidColorBrush(Color.FromRgb(0x1B, 0x23, 0x2C));

    private readonly bool _locked;
    private readonly WebView2 _web = new();
    private readonly TextBlock _title = new();
    private readonly TextBlock _countdown = new();
    private readonly TextBlock _notice = new();
    private readonly Button _restart = new();
    private readonly Button _finish = new();
    private Forms.Screen? _screen;
    private string _allowedHost = "";
    private int _loadFailures;

    public LockWindow(bool locked, string title)
    {
        _locked = locked;
        Title = title;
        Background = new SolidColorBrush(Color.FromRgb(0x0F, 0x14, 0x19));
        FontFamily = new FontFamily("Segoe UI");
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

        var bar = new DockPanel { Background = Panel, LastChildFill = true };
        _title.Text = title;
        _title.Foreground = Brushes.White;
        _title.FontSize = 16;
        _title.FontWeight = FontWeights.SemiBold;
        _title.Margin = new Thickness(16, 10, 16, 10);
        _title.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(_title, Dock.Left);

        _countdown.Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xD4, 0xDF));
        _countdown.FontSize = 15;
        _countdown.Margin = new Thickness(16, 10, 16, 10);
        _countdown.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(_countdown, Dock.Right);

        _restart.Content = "Nouvelle série";
        _restart.Visibility = Visibility.Collapsed;
        _restart.Margin = new Thickness(8, 8, 8, 8);
        _restart.Padding = new Thickness(14, 4, 14, 4);
        _restart.Click += (_, _) => RestartRequested?.Invoke();
        DockPanel.SetDock(_restart, Dock.Right);

        _finish.Content = "Terminer la révision";
        _finish.Visibility = Visibility.Collapsed;
        _finish.Margin = new Thickness(8, 8, 8, 8);
        _finish.Padding = new Thickness(14, 4, 14, 4);
        _finish.Click += (_, _) => FinishRequested?.Invoke();
        DockPanel.SetDock(_finish, Dock.Right);

        _notice.Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xC9, 0x4C));
        _notice.FontSize = 14;
        _notice.Margin = new Thickness(8, 10, 8, 10);
        _notice.VerticalAlignment = VerticalAlignment.Center;
        _notice.TextTrimming = TextTrimming.CharacterEllipsis;

        bar.Children.Add(_title);
        bar.Children.Add(_countdown);
        bar.Children.Add(_finish);
        bar.Children.Add(_restart);
        bar.Children.Add(_notice);
        if (!locked) bar.Visibility = Visibility.Collapsed;

        Grid.SetRow(bar, 0);
        Grid.SetRow(_web, 1);
        root.Children.Add(bar);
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
