using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NemoPc.Core.Ai;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>
/// Le mode FOCUS de Phiby : un voile qui assombrit (ou floute) le reste de l'écran. Choix techniques, tous vérifiables seulement sur un vrai écran :
/// <list type="bullet">
/// <item>Une fenêtre WPF plein écran PAR écran voilé (sans bordure, hors barre des tâches, jamais activée), semi-transparente : c'est le plus fiable, il marche partout.</item>
/// <item>Le flou : <c>SetWindowCompositionAttribute</c> avec ACCENT_ENABLE_BLURBEHIND (flou du bureau derrière la fenêtre). L'acrylique (ACCENT_ENABLE_ACRYLICBLURBEHIND) n'est PAS retenu :
/// sous Windows 11 il est réputé repasser en couleur pleine dès que la fenêtre n'est pas active, ce qui est justement le cas d'un voile qui ne prend jamais le focus. Si l'appel échoue,
/// repli sur le simple voile sombre (<see cref="PhibyFocus.Look"/>).</item>
/// <item>Le voile laisse passer la souris (WS_EX_TRANSPARENT) sauf si l'option « un clic sur le voile quitte le focus » est cochée ; il n'est jamais activé (WS_EX_NOACTIVATE),
/// donc Alt+Tab, la barre des tâches et le clavier ne sont jamais gênés. Il est exclu des captures d'écran (Phiby ne voit pas un écran assombri).</item>
/// <item>Ordre d'empilement : les voiles sont « toujours au-dessus », puis Phiby, la calculatrice, les fenêtres de Nemo (séance, exercice, réglages) et le bouton « Quitter le
/// focus » sont remontés au-dessus d'eux ; un minuteur le revérifie pour les fenêtres qui s'ouvrent pendant le focus. Les fenêtres de verrou ne sont jamais voilées : le focus
/// ne démarre pas pendant un verrou et s'arrête s'il commence.</item>
/// <item>Sorties : Échap (sondé sans voler la touche), le bouton « Quitter le focus », le raccourci, un clic sur le voile (option), la fermeture de Phiby.</item>
/// </list>
/// </summary>
internal static class FocusMode
{
    private static readonly List<VeilWindow> Veils = [];
    private static readonly Dictionary<Window, bool> Raised = [];
    private static FocusExitPill? _pill;
    private static DispatcherTimer? _timer;
    private static DateTime _startedAt;
    private static bool _escapeWasDown;

    public static bool Active { get; private set; }
    /// <summary>Lancé tout seul (séance, test) : la fermeture de Phiby ne l'arrête pas.</summary>
    public static bool StartedAuto { get; private set; }
    /// <summary>Le flou de Windows a-t-il été accepté (faux = voile sombre de repli) ?</summary>
    public static bool BlurApplied { get; private set; }

    public static event Action<bool>? Changed;
    /// <summary>L'élève a quitté lui-même le focus (Échap, bouton, clic sur le voile).</summary>
    public static event Action? ExitedByUser;

    /// <summary>Essai depuis les réglages en cours : le contrôleur ne le gère pas (il s'arrête tout seul).</summary>
    public static bool Previewing { get; private set; }

    public static void Start(PhibyWindowPrefs prefs, Forms.Screen? phibyScreen, bool auto)
    {
        if (!prefs.FocusEnabled) return;
        if (Active) { Refresh(prefs, phibyScreen); return; }
        Active = true;
        StartedAuto = auto;
        _startedAt = DateTime.UtcNow;
        _escapeWasDown = true; // la touche éventuellement encore tenue ne compte pas
        Build(prefs, phibyScreen, fade: true);
        _pill = new FocusExitPill(phibyScreen ?? Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0]);
        _pill.ExitClicked += () => Stop(byUser: true);
        _pill.Show();
        KeepOnTop();
        _timer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _timer.Tick -= Tick;
        _timer.Tick += Tick;
        _timer.Start();
        Log.Info("Focus : voile affiché (" + prefs.FocusStyle + (BlurApplied ? ", flou Windows" : "") + ").");
        Changed?.Invoke(true);
    }

    /// <summary>Réglages ou écran changés pendant le focus : les voiles sont refaits sur place, sans fondu.</summary>
    public static void Refresh(PhibyWindowPrefs prefs, Forms.Screen? phibyScreen)
    {
        if (!Active) return;
        foreach (var veil in Veils) veil.CloseNow();
        Veils.Clear();
        Build(prefs, phibyScreen, fade: false);
        KeepOnTop();
    }

    public static void Stop(bool byUser = false)
    {
        if (!Active) return;
        Active = false;
        StartedAuto = false;
        Previewing = false;
        _timer?.Stop();
        foreach (var veil in Veils) veil.FadeOutAndClose();
        Veils.Clear();
        _pill?.Close();
        _pill = null;
        // Les fenêtres remontées au-dessus du voile retrouvent leur état d'avant.
        foreach (var (window, wasTopmost) in Raised)
            try { if (window.IsLoaded) window.Topmost = wasTopmost; } catch (InvalidOperationException) { /* fenêtre en train de se fermer */ }
        Raised.Clear();
        Log.Info("Focus : voile retiré" + (byUser ? " par l'élève." : "."));
        Changed?.Invoke(false);
        if (byUser) ExitedByUser?.Invoke();
    }

    private static void Build(PhibyWindowPrefs prefs, Forms.Screen? phibyScreen, bool fade)
    {
        var screens = Forms.Screen.AllScreens;
        var phibyIndex = phibyScreen is null ? -1 : Array.FindIndex(screens, s => s.DeviceName == phibyScreen.DeviceName);
        BlurApplied = false;
        foreach (var index in PhibyFocus.MonitorsToCover(prefs.FocusMonitors, screens.Length, phibyIndex))
        {
            var veil = new VeilWindow(screens[index], prefs, fade);
            veil.ExitClicked += () => Stop(byUser: true);
            Veils.Add(veil);
            veil.Show();
            BlurApplied |= veil.BlurApplied;
        }
    }

    // ------------------------------------------------------------------ ordre d'empilement et sortie par Échap

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    private const uint GwHwndPrev = 3, SwpNoMove = 2, SwpNoSize = 1, SwpNoActivate = 0x10;

    private static IEnumerable<Window> Keepers()
    {
        var app = Application.Current;
        if (app is null) yield break;
        foreach (var w in app.Windows.OfType<Window>())
            if (w is not VeilWindow && w.IsVisible && w.Left > -20000) yield return w; // la fenêtre de préchauffage de Phiby est hors écran : pas concernée
    }

    /// <summary>Remonte au-dessus des voiles tout ce qui doit rester visible (Phiby, séance, exercice, calculatrice, bouton de sortie).</summary>
    private static void KeepOnTop()
    {
        var veilHandles = Veils.Select(v => v.Handle).Where(h => h != IntPtr.Zero).ToHashSet();
        if (veilHandles.Count == 0) return;
        foreach (var window in Keepers().Distinct())
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) continue;
            if (!Raised.ContainsKey(window)) Raised[window] = window.Topmost;
            if (!window.Topmost) window.Topmost = true;
            if (IsBelowAny(handle, veilHandles))
                SetWindowPos(handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        }
    }

    /// <summary>Une des fenêtres de <paramref name="targets"/> est-elle AU-DESSUS de <paramref name="handle"/> dans l'ordre d'empilement ?</summary>
    private static bool IsBelowAny(IntPtr handle, HashSet<IntPtr> targets)
    {
        var above = GetWindow(handle, GwHwndPrev);
        for (var guard = 0; above != IntPtr.Zero && guard < 4000; guard++)
        {
            if (targets.Contains(above)) return true;
            above = GetWindow(above, GwHwndPrev);
        }
        return false;
    }

    private static int _ticks;

    private static void Tick(object? sender, EventArgs e)
    {
        // Échap : sondé (la touche reste à l'application active). Une courte garde évite de réagir à la frappe qui a lancé le focus.
        var down = (GetAsyncKeyState(0x1B) & 0x8000) != 0;
        if (down && !_escapeWasDown && DateTime.UtcNow - _startedAt > TimeSpan.FromMilliseconds(400)) { _escapeWasDown = true; Stop(byUser: true); return; }
        _escapeWasDown = down;
        if (++_ticks % 4 == 0) KeepOnTop(); // ~ toutes les 0,5 s : une fenêtre ouverte pendant le focus passe aussi au-dessus
    }

    // ------------------------------------------------------------------ essai depuis les réglages

    /// <summary>Montre le voile quelques secondes avec les réglages actuels (essai depuis les réglages).</summary>
    public static async void Preview(PhibyWindowPrefs prefs, Forms.Screen? phibyScreen)
    {
        if (Active) return;
        Previewing = true;
        Start(prefs with { FocusEnabled = true }, phibyScreen, auto: true);
        await Task.Delay(TimeSpan.FromSeconds(4));
        if (Active && Previewing) Stop();
        Previewing = false;
    }

    // ------------------------------------------------------------------ les fenêtres

    /// <summary>Le voile d'UN écran.</summary>
    private sealed class VeilWindow : Window
    {
        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int index);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int index, int value);

        [DllImport("user32.dll")]
        private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

        [DllImport("user32.dll")]
        private static extern int SetWindowCompositionAttribute(IntPtr hWnd, ref WindowCompositionAttributeData data);

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy { public int AccentState, AccentFlags, GradientColor, AnimationId; }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowCompositionAttributeData { public int Attribute; public IntPtr Data; public int SizeOfData; }

        private const int GwlExStyle = -20, WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExNoActivate = 0x08000000;
        private const int WcaAccentPolicy = 19, AccentEnableBlurBehind = 3;

        private readonly Forms.Screen _screen;
        private readonly PhibyWindowPrefs _prefs;
        private readonly bool _fade;
        private bool _closing;

        public IntPtr Handle { get; private set; }
        public bool BlurApplied { get; private set; }
        public event Action? ExitClicked;

        public VeilWindow(Forms.Screen screen, PhibyWindowPrefs prefs, bool fade)
        {
            _screen = screen;
            _prefs = prefs;
            _fade = fade && Motion.Enabled;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Focusable = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = screen.Bounds.Left;
            Top = screen.Bounds.Top;
            Width = 100;
            Height = 100;
            Background = Brushes.Transparent;
            SourceInitialized += OnSourceInitialized;
            MouseLeftButtonDown += (_, _) => { if (_prefs.FocusClickExit) ExitClicked?.Invoke(); };
            if (_prefs.FocusClickExit) Cursor = Cursors.Hand;
            if (_fade) Opacity = 0;
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            Handle = new WindowInteropHelper(this).Handle;
            var style = GetWindowLong(Handle, GwlExStyle) | WsExToolWindow | WsExNoActivate;
            if (!_prefs.FocusClickExit) style |= WsExTransparent; // la souris passe à travers : le bureau reste utilisable
            SetWindowLong(Handle, GwlExStyle, style);
            SetWindowDisplayAffinity(Handle, 0x11); // Windows exclut le voile des captures : Phiby ne voit pas un écran assombri
            BlurApplied = TryBlur(PhibyFocus.Look(_prefs, blurWorks: true));
            var look = PhibyFocus.Look(_prefs, BlurApplied);
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(look.WpfAlpha, 0, 0, 0));
            // Taille exacte en pixels d'écran (la taille WPF dépend de l'échelle, qui peut différer d'un écran à l'autre).
            var b = _screen.Bounds;
            NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, b.Left, b.Top, b.Width, b.Height, NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }

        /// <summary>Demande à Windows de flouter ce qui est derrière la fenêtre (avec une légère teinte sombre). Faux si l'appel n'existe pas ou échoue.</summary>
        private bool TryBlur(VeilLook look)
        {
            if (_prefs.FocusStyle != "blur" || !look.Blur) return false;
            var accent = new AccentPolicy { AccentState = AccentEnableBlurBehind, AccentFlags = 2, GradientColor = (look.BlurTintAlpha << 24) | 0x14100E };
            var size = Marshal.SizeOf<AccentPolicy>();
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new WindowCompositionAttributeData { Attribute = WcaAccentPolicy, Data = ptr, SizeOfData = size };
                return SetWindowCompositionAttribute(Handle, ref data) != 0;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
            {
                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            if (_fade) BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        }

        public void FadeOutAndClose()
        {
            if (_closing) return;
            _closing = true;
            if (!Motion.Enabled || !IsVisible) { Close(); return; }
            var fadeOut = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(180));
            fadeOut.Completed += (_, _) => Close();
            BeginAnimation(OpacityProperty, fadeOut);
        }

        public void CloseNow()
        {
            _closing = true;
            Close();
        }
    }

    /// <summary>Le bouton « Quitter le focus » : petit, au-dessus de tout, jamais couvert, il laisse toujours une sortie à la souris même quand le voile laisse passer les clics.</summary>
    private sealed class FocusExitPill : Window
    {
        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int index);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int index, int value);

        [DllImport("user32.dll")]
        private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

        public event Action? ExitClicked;

        public FocusExitPill(Forms.Screen screen)
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            SizeToContent = SizeToContent.WidthAndHeight;
            WindowStartupLocation = WindowStartupLocation.Manual;
            var button = new System.Windows.Controls.Button
            {
                Content = "Quitter le focus  ·  Échap", Padding = new Thickness(18, 8, 18, 9), Cursor = Cursors.Hand, FontFamily = Charte.Body, FontSize = 14, FontWeight = FontWeights.Bold,
                Foreground = Charte.FixedInkBrush, Background = Charte.B(Charte.Rose), BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(2.5), Focusable = false
            };
            button.Click += (_, _) => ExitClicked?.Invoke();
            Content = button;
            ToolTip = "Quitter le mode focus";
            SourceInitialized += (_, _) =>
            {
                var handle = new WindowInteropHelper(this).Handle;
                SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x80 | 0x08000000); // pas dans Alt+Tab, jamais activée
                SetWindowDisplayAffinity(handle, 0x11);
            };
            // Position en pixels d’écran (comme Phiby), centrée en haut de la zone utile de l’écran.
            ContentRendered += (_, _) =>
            {
                var handle = new WindowInteropHelper(this).Handle;
                var toDevice = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                var w = screen.WorkingArea;
                var x = w.Left + (w.Width - (int)(ActualWidth * toDevice)) / 2;
                var y = w.Top + (int)(12 * PhibyWindow.ScaleOf(screen));
                NativeMethods.SetWindowPos(handle, NativeMethods.HWND_TOPMOST, x, y, 0, 0, NativeMethods.SWP_NOACTIVATE | 0x1 /* NOSIZE */);
            };
        }
    }
}
