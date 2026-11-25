using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using NemoPc.Core.Ai;
using NemoPc.Core.Homework;
using NemoPc.Core.Layout;
using Forms = System.Windows.Forms;

namespace NemoPc.Jacob;

/// <summary>Les écrans branchés, vus de la logique pure (<see cref="PanelScreen"/>) : bornes et zone utile en pixels physiques, échelle de CHAQUE écran (DPI mélangés).</summary>
internal static class JacobScreens
{
    /// <param name="ours">Le bord que Jacob a déjà réservé (ou null) : la zone utile rendue par Windows est élargie de sa place, pour que le plan suivant ne décale pas Jacob de sa propre largeur.</param>
    public static IReadOnlyList<PanelScreen> Current(PixelRect? ours = null) =>
        Forms.Screen.AllScreens.Select(s =>
        {
            var work = new PixelRect(s.WorkingArea.X, s.WorkingArea.Y, s.WorkingArea.Width, s.WorkingArea.Height);
            return new PanelScreen(s.DeviceName, new PixelRect(s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height), PanelLayout.WithoutOwnBar(work, ours), s.Primary, PhibyWindow.ScaleOf(s));
        }).ToList();
}

/// <summary>
/// La fenêtre de Jacob, le mode Devoirs : sans bordure, hors barre des tâches, posée au bord droit (quart de l'écran, moitié du 2e écran ou atelier) avec réservation du bord
/// (<see cref="AppBar"/>). L'AFFICHAGE est une page web locale (Assets/Jacob, hôte jacob.nemo.local) dans un WebView2, comme Phiby ; cette fenêtre n'est que la coque : placement,
/// messages JSON versionnés avec la page (<see cref="JacobBridge"/>), ouverture des liens. Elle ne prend JAMAIS le focus toute seule (<c>ShowActivated = false</c>, <c>SWP_NOACTIVATE</c>) :
/// seuls les gestes de l'élève (raccourci, bouton, notification cliquée) l'activent. Windows l'exclut des captures d'écran (affinité d'affichage) : elle n'apparaît jamais sur
/// l'image envoyée au modèle.
/// </summary>
internal sealed class JacobWindow : Window
{
    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

    private const uint ExcludeFromCapture = 0x11;
    private const string PageHost = "jacob.nemo.local";

    private readonly WebView2 _web = new() { DefaultBackgroundColor = System.Drawing.Color.Transparent };
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly AppBar _bar = new();
    private PixelRect _target;
    private DispatcherTimer? _resizeTimer;

    public Task Ready => _ready.Task;
    public bool AllowClose { get; set; }
    /// <summary>La page a envoyé une commande valide (déjà lue et bornée par <see cref="JacobBridge.Parse"/>).</summary>
    public event Action<JacobCommand>? CommandReceived;
    /// <summary>La barre d'application dit que la place a changé (Windows) : le contrôleur replace Jacob.</summary>
    public event Action? PlacementInvalidated;
    /// <summary>La poignée est tirée : position horizontale du curseur à l'écran (pixels physiques), ou null à la fin du geste.</summary>
    public event Action<int?>? Resizing;

    /// <summary>Le bord réservé en ce moment (pixels physiques), ou null si rien n'est réservé.</summary>
    public PixelRect? Reserved { get; private set; }
    public bool Reserving => _bar.Registered;
    public bool ShownAndActive => IsVisible && IsActive;
    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public JacobWindow()
    {
        Title = "Jacob";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;
        Top = -32000;
        Width = 10;
        Height = 10;
        Charte.StyleWindow(this);
        Background = Charte.BgBrush;
        Content = _web;
        SourceInitialized += (_, _) => SetWindowDisplayAffinity(Handle, ExcludeFromCapture);
        // Fermer = cacher : l'état reste là pour la prochaine ouverture, et le bord réservé est rendu.
        Closing += (_, e) =>
        {
            if (AllowClose) { _bar.Release(); return; }
            e.Cancel = true;
            HideAndRelease();
        };
        _bar.PositionChanged += () => Dispatcher.BeginInvoke(() => PlacementInvalidated?.Invoke());
    }

    /// <summary>Crée le WebView2 et charge la page (la fenêtre doit déjà être affichée : WebView2 ne démarre pas dans une fenêtre jamais montrée).</summary>
    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(AppPaths.JacobWebViewData);
        var env = await CoreWebView2Environment.CreateAsync(null, AppPaths.JacobWebViewData);
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = BuildFlags.DevToolsAllowed;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = true;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        WebZoom.Attach(_web, () => NemoPc.Core.Locking.WebZoomPolicy.ForComfort(PrefsState.Current.Comfort.Text));
        core.SetVirtualHostNameToFolderMapping(PageHost, Path.Combine(AppContext.BaseDirectory, "Assets", "Jacob"), CoreWebView2HostResourceAccessKind.Allow);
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
        // Seule NOTRE page parle : un message venu d'une autre origine (frame, redirection) est ignoré.
        if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var source) || !string.Equals(source.Host, PageHost, StringComparison.OrdinalIgnoreCase)) return;
        string raw;
        try { raw = e.WebMessageAsJson; }
        catch (ArgumentException) { return; }
        var command = JacobBridge.Parse(raw);
        if (command is null)
        {
            // Jamais le contenu du message dans le journal (il peut contenir du texte de l'élève) : seulement sa taille.
            Log.Warn($"Jacob : message de la page refusé ({raw.Length} caractères).");
            return;
        }
        switch (command)
        {
            case JacobCommand.Ready: _ready.TrySetResult(); CommandReceived?.Invoke(command); break;
            case JacobCommand.ResizeStart: BeginResize(); break;
            case JacobCommand.ResizeEnd: EndResize(); break;
            case JacobCommand.Link link: OpenLink(link.Url); break;
            default: CommandReceived?.Invoke(command); break;
        }
    }

    /// <summary>Un lien : ouvert dans le navigateur par défaut, http(s) seulement (jamais un fichier, un script ou un autre protocole).</summary>
    private static void OpenLink(string? url)
    {
        if (!JacobBridge.IsSafeLink(url)) return;
        try { Process.Start(new ProcessStartInfo(new Uri(url!).AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("Jacob : lien non ouvert : " + ex.Message); }
    }

    /// <summary>Envoie à la page un message déjà sérialisé (<see cref="JacobStateBuilder.Serialize"/>).</summary>
    public void PushJson(string json)
    {
        if (_web.CoreWebView2 is null) return;
        _web.CoreWebView2.PostWebMessageAsJson(json);
    }

    // ------------------------------------------------------------------ placement et réservation du bord

    /// <summary>
    /// Pose Jacob selon le plan : réserve le bord (quart, moitié) ou le rend (atelier), puis place la fenêtre au pixel près SANS l'activer. L'appelant a déjà ramené le plan aux écrans actuels.
    /// </summary>
    public void Place(PanelPlan plan, bool activate)
    {
        var handle = new WindowInteropHelper(this).EnsureHandle();
        var rect = plan.Rect;
        if (plan.Reserve)
        {
            if (!_bar.Registered) _bar.Register(handle); // faux : Jacob reste une fenêtre ordinaire collée au bord, sans réserver
            rect = _bar.Registered ? _bar.Reserve(plan.Rect) : plan.Rect;
            Reserved = _bar.Registered ? rect : null;
        }
        else
        {
            _bar.Release();
            Reserved = null;
        }
        _target = rect;
        var flags = NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOACTIVATE;
        if (!IsVisible) Show();
        NativeMethods.SetWindowPos(handle, NativeMethods.HWND_NOTOPMOST, rect.X, rect.Y, rect.Width, rect.Height, flags);
        _bar.WindowMoved();
        if (activate)
        {
            Activate();
            NativeMethods.ForceForeground(handle);
        }
    }

    /// <summary>Un changement de DPI (la fenêtre vient d'un écran à 100 % sur un écran à 125 %) : WPF redimensionne APRÈS notre placement, on remet le rectangle voulu.</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsVisible || _target.Width <= 0) return;
            NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_NOTOPMOST, _target.X, _target.Y, _target.Width, _target.Height, NativeMethods.SWP_NOACTIVATE);
        });
    }

    /// <summary>Cache Jacob et rend le bord réservé : les fenêtres maximisées reprennent toute la largeur.</summary>
    public void HideAndRelease()
    {
        EndResize();
        _bar.Release();
        Reserved = null;
        Hide();
    }

    /// <summary>La fenêtre est-elle vraiment où le plan la veut (à un pixel près) ? Évite de replacer à chaque événement Windows.</summary>
    public bool IsAt(PixelRect rect) =>
        IsVisible && NativeMethods.GetWindowRect(Handle, out var r) && !PanelLayout.Differs(new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), rect);

    // ------------------------------------------------------------------ poignée de largeur

    private void BeginResize()
    {
        EndResize();
        _resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _resizeTimer.Tick += (_, _) =>
        {
            // Le pointeur est tenu par la page (capture) : on lit sa position à l'écran tant que le bouton est enfoncé.
            if (!NativeMethods.MouseButtonDown()) { EndResize(); return; }
            Resizing?.Invoke(Forms.Cursor.Position.X);
        };
        _resizeTimer.Start();
    }

    private void EndResize()
    {
        if (_resizeTimer is null) return;
        _resizeTimer.Stop();
        _resizeTimer = null;
        Resizing?.Invoke(null);
    }

    /// <summary>Aperçu de développement (<c>--preview jacob</c>) : exécute un script dans la page, et écrit la page en PNG.</summary>
    public Task<string> RunScriptAsync(string script) => _web.CoreWebView2.ExecuteScriptAsync(script);

    public async Task CaptureAsync(string path)
    {
        await using var file = File.Create(path);
        await _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
    }

    /// <summary>La page est-elle chargée et a-t-elle dit « ready » ?</summary>
    public bool PageReady => _ready.Task.IsCompleted;

    protected override void OnClosed(EventArgs e)
    {
        _bar.Dispose();
        base.OnClosed(e);
    }
}
