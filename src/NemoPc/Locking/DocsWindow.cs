using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using NemoPc.Core.Locking;
using Forms = System.Windows.Forms;

namespace NemoPc.Locking;

/// <summary>
/// Écran « énoncé et documents » d'une tâche complexe : prend la place de la couverture sur le second écran, affiche la MÊME
/// page d'exercice avec #pane=docs (la page ne montre alors que les documents, en grand). Même règle que la fenêtre
/// principale : un seul hôte, aucune nouvelle fenêtre, pas de raccourcis du navigateur. Les deux fenêtres ne se parlent
/// que par l'app (relais borné, voir <see cref="DualScreen.SanitizeSync"/>).
/// </summary>
internal sealed class DocsWindow : Window
{
    private readonly Forms.Screen _screen;
    private readonly WebView2 _web = new();
    private string _allowedHost = "";
    private bool _closed;

    public DocsWindow(Forms.Screen screen)
    {
        _screen = screen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Charte.GridBrush();
        Content = _web;
        Closing += (_, e) => { if (!AllowClose) e.Cancel = true; };
        Closed += (_, _) => _closed = true;
    }

    public bool AllowClose { get; set; }
    public string DeviceName => _screen.DeviceName;
    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>La fenêtre a un document chargé (sinon la couverture reste le plus sûr).</summary>
    public bool Ready { get; private set; }

    /// <summary>Changement envoyé par la page des documents (JSON déjà borné par l'app).</summary>
    public event Action<string>? SyncReceived;
    /// <summary>« Tout regrouper sur un écran » cliqué dans la page des documents.</summary>
    public event Action? MergeRequested;

    public string? CurrentUrl => _web.CoreWebView2?.Source;

    public void ApplyBounds()
    {
        var hwnd = Handle;
        if (hwnd == IntPtr.Zero) return;
        var b = _screen.Bounds;
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, b.X, b.Y, b.Width, b.Height, NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOACTIVATE);
    }

    public async Task InitializeAsync(string allowedHost)
    {
        _allowedHost = allowedHost;
        Directory.CreateDirectory(AppPaths.WebViewData);
        // Même dossier de données que la fenêtre principale : mêmes cookies et mêmes données hors ligne.
        var env = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewData);
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        await core.AddScriptToExecuteOnDocumentCreatedAsync(WebShim.Script);
        await core.AddScriptToExecuteOnDocumentCreatedAsync("window.__nemoDualInit={role:'docs',available:true};");
        core.WebMessageReceived += OnWebMessage;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.NavigationStarting += (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Scheme != "about" &&
                !string.Equals(uri.Host, _allowedHost, StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        core.NavigationCompleted += (_, e) => Ready = e.IsSuccess;
        core.ProcessFailed += (_, _) => Dispatcher.BeginInvoke(() => { if (!_closed) _web.Reload(); });
    }

    public void Navigate(string url)
    {
        if (_closed || _web.CoreWebView2 is null) return;
        _web.CoreWebView2.Navigate(url);
    }

    /// <summary>Relaie à la page des documents un changement venu de la page de travail (déjà nettoyé).</summary>
    public void SendSync(string cleanJson)
    {
        if (_closed || _web.CoreWebView2 is null) return;
        _ = _web.CoreWebView2.ExecuteScriptAsync($"window.nemoDual&&window.nemoDual.receive&&window.nemoDual.receive({cleanJson})");
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.TryGetWebMessageAsString());
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var type)) return;
            switch (type.GetString())
            {
                case "dualSync":
                    if (root.TryGetProperty("data", out var data) && DualScreen.SanitizeSync(data.GetRawText()) is { } clean) SyncReceived?.Invoke(clean);
                    break;
                case "dualMerge":
                    MergeRequested?.Invoke();
                    break;
            }
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            Log.Warn("Message de la page des documents illisible : " + ex.Message);
        }
    }
}
