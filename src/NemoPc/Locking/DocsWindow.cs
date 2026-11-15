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
/// 2e écran : prend la place de la couverture et affiche la MÊME page d'exercice avec #pane=docs (tâche complexe : l'énoncé
/// et les documents, en grand) ou #pane=aside (exercice ordinaire : suivi de la séance et outils). Le rôle peut changer sans
/// fermer la fenêtre (<see cref="SetRoleAsync"/>) : pas de clignotement d'une étape à l'autre. La page n'y envoie rien au
/// serveur (garde de nemo-https, templates/dualGuard.js). Même règle que la fenêtre
/// principale : un seul hôte, aucune nouvelle fenêtre, pas de raccourcis du navigateur. Les deux fenêtres ne se parlent
/// que par l'app (relais borné, voir <see cref="DualScreen.SanitizeSync"/>).
/// </summary>
internal sealed class DocsWindow : Window
{
    private readonly Forms.Screen _screen;
    private readonly WebView2 _web = new();
    private string _allowedHost = "";
    private bool _closed;
    private string? _roleScript;
    private TaskCompletionSource<bool> _load = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public DocsWindow(Forms.Screen screen, SideRole role)
    {
        _screen = screen;
        Role = role;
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
    /// <summary>Ce que montre la fenêtre : documents ou outils.</summary>
    public SideRole Role { get; private set; }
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
        if (!IsVisible) return; // masquée (pause) : un recalage ne doit jamais la réafficher
        ScreenFit.Apply(Handle, _screen.DeviceName);
    }
    // Fenêtre passée sur un écran à autre échelle (125 % / 150 %…) : Windows la redimensionne APRÈS notre SetWindowPos
    // (WM_DPICHANGED) ; sans ce rappel elle dépassait de l'écran — bas de page invisible et défilement hors d'atteinte.
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(ApplyBounds);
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
        _roleScript = await core.AddScriptToExecuteOnDocumentCreatedAsync(RoleScript(Role));
        core.WebMessageReceived += OnWebMessage;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.NavigationStarting += (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Scheme != "about" &&
                !string.Equals(uri.Host, _allowedHost, StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        core.NavigationCompleted += (_, e) => { Ready = e.IsSuccess; _load.TrySetResult(e.IsSuccess); };
        core.ProcessFailed += (_, _) => Dispatcher.BeginInvoke(() => { if (!_closed) _web.Reload(); });
    }

    private static string RoleScript(SideRole role) => $"window.__nemoDualInit={{role:'{DualScreen.RoleName(role)}',available:true}};";

    /// <summary>Un chargement est en cours (ouverture, changement de rôle ou d'exercice) : le plan attend qu'il finisse.</summary>
    public bool Busy => _busy > 0;
    private int _busy;

    public void Navigate(string url)
    {
        if (_closed || _web.CoreWebView2 is null) return;
        // Un chargement remplacé par un autre se termine tout de suite (faux) : personne n'attend 20 s un chargement abandonné.
        var previous = _load;
        _load = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        previous.TrySetResult(false);
        var core = _web.CoreWebView2;
        // Même page à part le fragment (#pane=docs -> #pane=aside, changement de rôle) : le navigateur ne ferait qu'un saut
        // d'ancre, sans recharger (le nouveau rôle ne s'appliquerait pas) ni signaler la fin du chargement. On recharge.
        if (Uri.TryCreate(core.Source, UriKind.Absolute, out var shown) && Uri.TryCreate(url, UriKind.Absolute, out var wanted)
            && string.Equals(shown.GetLeftPart(UriPartial.Query), wanted.GetLeftPart(UriPartial.Query), StringComparison.Ordinal))
        {
            _ = core.ExecuteScriptAsync($"location.hash={System.Text.Json.JsonSerializer.Serialize(wanted.Fragment)};location.reload();");
            return;
        }
        core.Navigate(url);
    }

    /// <summary>Charge l'adresse et attend la fin du chargement (vrai si la page est là), au plus <paramref name="timeout"/>.</summary>
    public async Task<bool> NavigateAndWaitAsync(string url, TimeSpan timeout)
    {
        if (_closed || _web.CoreWebView2 is null) return false;
        _busy++;
        try
        {
            Navigate(url);
            var load = _load.Task;
            return await Task.WhenAny(load, Task.Delay(timeout)) == load && await load;
        }
        finally { _busy--; }
    }

    /// <summary>Change ce que montre la fenêtre (documents ↔ outils) ; la page suivante naît avec le nouveau rôle.</summary>
    public async Task SetRoleAsync(SideRole role)
    {
        if (_closed || role == Role) return;
        Role = role;
        if (_web.CoreWebView2 is not { } core) return;
        if (_roleScript is not null) core.RemoveScriptToExecuteOnDocumentCreated(_roleScript);
        _roleScript = await core.AddScriptToExecuteOnDocumentCreatedAsync(RoleScript(role));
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
