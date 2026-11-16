using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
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

    /// <param name="locked">Pendant un verrou : au premier plan absolu, hors barre des tâches, impossible à fermer. Hors verrou (« Réviser
    /// maintenant ») : fenêtre ordinaire plein écran sur son écran ; la fermer revient à « Tout sur un seul écran ».</param>
    public DocsWindow(Forms.Screen screen, SideRole role, bool locked = true)
    {
        _screen = screen;
        _locked = locked;
        Role = role;
        Title = "Nemo — 2e écran";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = locked;
        ShowInTaskbar = !locked;
        // Jamais de vol du clavier à l'ouverture : essai réel du 15/11 (0.1.142), la 2e fenêtre prenait le premier plan en s'ouvrant
        // (et en se rouvrant après « Séparer ») ; les touches de l'élève (réponses, A–D, Alt+K) partaient dans la copie au lieu
        // de la question. Elle ne prend le clavier que sur un clic, ou par FocusPage (Alt+K sur la question).
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Charte.GridBrush();
        Content = _web;
        Closing += (_, e) =>
        {
            if (AllowClose) return;
            e.Cancel = true;
            if (!_locked) MergeRequested?.Invoke(); // hors verrou, Alt+F4 sur le 2e écran = tout regrouper
        };
        Closed += (_, _) => _closed = true;
        // Activée sans clic ni demande juste après un chargement (la page a donné le focus à un champ) : le clavier revient à la question.
        Activated += (_, _) =>
        {
            if (!SideFocusGuard.ShouldReturnFocus(DateTime.UtcNow, _loadedAt, _focusRequestedAt, NativeMethods.MouseButtonDown())) return;
            FocusTaken?.Invoke();
        };
        IsVisibleChanged += (_, _) => { if (IsVisible) _loadedAt = DateTime.UtcNow; };
    }

    private readonly bool _locked;
    private DateTime? _loadedAt;
    private DateTime? _focusRequestedAt;

    /// <summary>La fenêtre a pris le premier plan toute seule en se chargeant (voir <see cref="SideFocusGuard"/>) : rendre le clavier à la question.</summary>
    public event Action? FocusTaken;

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

    /// <summary>Une navigation de la page vient de finir (vrai si réussie), qu'on l'attende ou non (chargement plus lent que 20 s, rechargement après un plantage).</summary>
    public event Action<bool>? PageLoaded;

    /// <summary>État pour <see cref="SideWindowPlanner"/>.</summary>
    public SideState State(bool opening) =>
        new(opening ? SidePhase.Opening : Busy ? SidePhase.Loading : SidePhase.Ready, DeviceName, Role, CurrentUrl, Ready);

    public void ApplyBounds()
    {
        if (!IsVisible) return; // masquée (pause) : un recalage ne doit jamais la réafficher
        ScreenFit.Apply(Handle, _screen.DeviceName, topmost: _locked);
        LogPlacement();
    }

    /// <summary>
    /// Donne le clavier à cette fenêtre (Alt+K ou « Brouillon » sur l'écran principal : la calculatrice ou le brouillon du 2e écran).
    /// La page, elle, ne peut pas prendre le focus d'une autre fenêtre : c'est l'app qui le fait. Le verrou laisse le focus ici
    /// (LockController : la 2e fenêtre fait partie des fenêtres permises), la réponse reprend la main au clic suivant.
    /// </summary>
    public void FocusPage()
    {
        if (_closed || !IsVisible) return;
        _focusRequestedAt = DateTime.UtcNow;
        Activate();
        NativeMethods.ForceForeground(Handle);
        _web.Focus();
    }

    // Journal de placement : écrit seulement quand il change (le recalage passe toutes les 500 ms). Sert à diagnostiquer un écran mal
    // couvert au prochain essai : bornes de l'écran, rectangle réel de la fenêtre, échelle.
    private string? _placement;
    private void LogPlacement()
    {
        var text = ScreenFit.Describe(Handle, _screen.DeviceName, VisualTreeHelper.GetDpi(this).PixelsPerInchX);
        if (text == _placement) return;
        _placement = text;
        Log.Info($"2e fenêtre ({DualScreen.RoleName(Role)}) : {text}.");
    }

    // Fenêtre passée sur un écran à autre échelle (125 % / 150 %…) : Windows la redimensionne APRÈS notre SetWindowPos
    // (WM_DPICHANGED) ; sans ce rappel elle dépassait de l'écran — bas de page invisible et défilement hors d'atteinte.
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Log.Info($"2e fenêtre : échelle {oldDpi.PixelsPerInchX:0} -> {newDpi.PixelsPerInchX:0} DPI, recalage.");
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
        core.Settings.IsZoomControlEnabled = true; // Ctrl + molette ; Ctrl + / − / 0 par WebZoom (touches du navigateur coupées)
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        WebZoom.Attach(_web, () => 1.0);
        // Pas de boîte « Quitter le site ? » : la copie du lecteur de séance croit protéger un verrou (lockEnds dans l'adresse) et
        // bloquait le rechargement demandé par l'app (changement de rôle) — la fenêtre restait sur l'ancienne page, « lente à charger ».
        // Les autres boîtes (alert, confirm) n'ont rien à faire dans cette copie : refusées.
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.ScriptDialogOpening += (_, e) => { if (e.Kind == CoreWebView2ScriptDialogKind.Beforeunload) e.Accept(); };
        await core.AddScriptToExecuteOnDocumentCreatedAsync(WebShim.Script);
        _roleScript = await core.AddScriptToExecuteOnDocumentCreatedAsync(RoleScript(Role));
        core.WebMessageReceived += OnWebMessage;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.NavigationStarting += (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Scheme != "about" &&
                !string.Equals(uri.Host, _allowedHost, StringComparison.OrdinalIgnoreCase)) { e.Cancel = true; return; }
            // Cette fenêtre ne montre QUE la page que l'app lui a donnée : un lien cliqué dans la copie (étape suivante, « Quitter »),
            // ou un script de la page qui change d'adresse, la ferait diverger de la fenêtre principale. Les redirections du serveur passent.
            if (!e.IsRedirected && _expected is not null && !string.Equals(WorkspaceTracker.Key(e.Uri), WorkspaceTracker.Key(_expected), StringComparison.Ordinal))
            {
                Log.Info($"2e fenêtre : navigation de la page vers {e.Uri} refusée (elle reste sur {_expected}).");
                e.Cancel = true;
                return;
            }
            if (!_load.Task.IsCompleted) _loadNavigation = e.NavigationId; // le chargement qu'on attend
        };
        core.NavigationCompleted += (_, e) =>
        {
            // Navigation refusée ci-dessus, ou remplacée par la suivante : la page affichée ne change pas, et surtout ce n'est pas la fin
            // du chargement attendu (avant, l'annulation de l'ancien chargement terminait aussitôt le nouveau en échec).
            if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled && e.NavigationId != _loadNavigation) return;
            Ready = e.IsSuccess;
            if (e.NavigationId == _loadNavigation) _load.TrySetResult(e.IsSuccess);
            if (!e.IsSuccess) Log.Warn($"2e fenêtre : chargement échoué ({e.WebErrorStatus}) sur {core.Source}.");
            _loadedAt = DateTime.UtcNow;
            PageLoaded?.Invoke(e.IsSuccess);
        };
        core.ProcessFailed += (_, _) => Dispatcher.BeginInvoke(() => { if (!_closed) _web.Reload(); });
    }

    private static string RoleScript(SideRole role) => $"window.__nemoDualInit={{role:'{DualScreen.RoleName(role)}',available:true,contract:{DualScreen.Contract}}};";

    /// <summary>Un chargement est en cours (ouverture, changement de rôle ou d'exercice) : le plan attend qu'il finisse.</summary>
    public bool Busy => _busy > 0;
    private int _busy;

    private string? _expected;
    private ulong _loadNavigation;

    public void Navigate(string url)
    {
        if (_closed || _web.CoreWebView2 is null) return;
        _expected = url;
        _loadedAt = DateTime.UtcNow; // la nouvelle page peut prendre le focus pendant son chargement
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

    /// <summary>
    /// Changement de rôle et/ou de page d'un seul tenant : la fenêtre est « occupée » DÈS le changement de rôle (avant, le plan pouvait
    /// relancer un 2e chargement pendant l'attente du script de rôle, qui faisait échouer le 1er).
    /// </summary>
    public async Task<bool> SwitchAsync(SideRole role, string url, TimeSpan timeout)
    {
        _busy++;
        try
        {
            await SetRoleAsync(role);
            return await NavigateAndWaitAsync(url, timeout);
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
