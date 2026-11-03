using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>Le flou de Windows (acrylique) derrière une fenêtre : le bureau reste visible mais flouté, teinté de la couleur voulue.</summary>
internal static class WindowBlur
{
    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy { public int AccentState; public int AccentFlags; public uint GradientColor; public int AnimationId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionAttributeData { public int Attribute; public IntPtr Data; public int SizeOfData; }

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref CompositionAttributeData data);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    private const int WcaAccentPolicy = 19;
    private const int AccentEnableAcrylicBlurBehind = 4;
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExNoActivate = 0x08000000;

    /// <summary>Active le flou derrière la fenêtre, avec une teinte (alpha 0-255). Sans effet, sans erreur, sur un Windows qui ne sait pas le faire.</summary>
    public static void Enable(IntPtr hwnd, Color tint, byte alpha)
    {
        var accent = new AccentPolicy { AccentState = AccentEnableAcrylicBlurBehind, GradientColor = ((uint)alpha << 24) | ((uint)tint.B << 16) | ((uint)tint.G << 8) | tint.R };
        var size = Marshal.SizeOf(accent);
        var pointer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, pointer, false);
            var data = new CompositionAttributeData { Attribute = WcaAccentPolicy, Data = pointer, SizeOfData = size };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { /* pas de flou : la teinte seule reste */ }
        finally { Marshal.FreeHGlobal(pointer); }
    }

    /// <summary>La fenêtre laisse passer les clics et ne prend jamais le focus : une animation ne gêne ni la frappe ni la souris.</summary>
    public static void ClickThrough(IntPtr hwnd)
    {
        var style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(style | WsExTransparent | WsExToolWindow | WsExNoActivate));
    }
}

/// <summary>
/// L'animation d'accueil, d'après celle du projet « widget » : l'écran se floute, un mot apparaît net depuis le flou, reste un instant, puis chaque lettre part de son côté
/// en se dissolvant. Sert au démarrage de l'app (« Bienvenue »), au départ d'une session (« C'est parti ! ») et au début et à la fin d'une concentration. Environ 3 secondes ;
/// la fenêtre laisse passer les clics et ne prend jamais le focus. Sans mouvement (réglage Windows ou mode confort), elle n'existe pas.
/// </summary>
internal class WelcomeWindow : Window
{
    private static readonly Random Rng = new();
    private readonly string _headline;
    private readonly string? _detail;
    private readonly bool _bubble;
    private readonly Grid _root = new();
    private readonly Rectangle _veil = new() { Opacity = 0 };
    private bool _closing;

    protected WelcomeWindow(string headline, string? detail, bool bubble)
    {
        _headline = headline;
        _detail = detail;
        _bubble = bubble;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Focusable = false;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;
        _veil.Fill = new SolidColorBrush(Color.FromArgb(0x38, Charte.Bg.R, Charte.Bg.G, Charte.Bg.B));
        _root.Children.Add(_veil);
        Content = _root;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (HwndSource.FromHwnd(handle) is { } source) source.CompositionTarget.BackgroundColor = Colors.Transparent;
            WindowBlur.Enable(handle, Charte.Bg, 0x66);
            WindowBlur.ClickThrough(handle);
        };
        Loaded += (_, _) => Play();
    }

    private static void Schedule(int ms, Action action)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        timer.Start();
    }

    private void Play()
    {
        // 1. le flou et la teinte arrivent
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = Motion.OutEase });
        _veil.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420)));

        var column = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _root.Children.Add(column);

        // 2. la bulle de Nemo tombe en place
        if (_bubble)
        {
            var size = 84.0;
            var bubble = Fx.Bubble(size);
            bubble.HorizontalAlignment = HorizontalAlignment.Center;
            bubble.Margin = new Thickness(0, 0, 0, 18);
            bubble.RenderTransformOrigin = new Point(0.5, 0.5);
            var scale = new ScaleTransform(0.2, 0.2);
            bubble.RenderTransform = scale;
            bubble.Opacity = 0;
            column.Children.Add(bubble);
            var pop = new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(760)) { BeginTime = TimeSpan.FromMilliseconds(180), EasingFunction = Motion.ElasticEase };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            bubble.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)) { BeginTime = TimeSpan.FromMilliseconds(180) });
            // Le même élan que la bulle part en dissolution avec les lettres.
            Schedule(2150, () =>
            {
                bubble.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(420)));
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0.4, TimeSpan.FromMilliseconds(520)) { EasingFunction = Motion.OutEase });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.4, TimeSpan.FromMilliseconds(520)) { EasingFunction = Motion.OutEase });
            });
        }

        // 3. le mot : chaque lettre sort du flou, l'une après l'autre
        var fontSize = _headline.Length > 14 ? 64.0 : 88.0;
        var letters = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        column.Children.Add(letters);
        var pieces = new List<(TextBlock Text, TranslateTransform Move, RotateTransform Turn, ScaleTransform Size)>();
        for (var i = 0; i < _headline.Length; i++)
        {
            var move = new TranslateTransform();
            var turn = new RotateTransform();
            var size = new ScaleTransform(1, 1);
            var text = new TextBlock
            {
                Text = _headline[i].ToString(), FontFamily = Charte.Display, FontSize = fontSize, Foreground = Charte.InkBrush, Opacity = 0,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new TransformGroup { Children = { size, turn, move } }, Effect = new BlurEffect { Radius = 22 }
            };
            letters.Children.Add(text);
            pieces.Add((text, move, turn, size));
            var begin = TimeSpan.FromMilliseconds(520 + i * 42);
            var length = TimeSpan.FromMilliseconds(520);
            text.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, length) { BeginTime = begin });
            ((BlurEffect)text.Effect).BeginAnimation(BlurEffect.RadiusProperty, new DoubleAnimation(22, 0, length) { BeginTime = begin, EasingFunction = Motion.OutEase });
        }

        // 4. la précision (matière, durée) sous le mot
        Border? chip = null;
        if (!string.IsNullOrWhiteSpace(_detail))
        {
            chip = new Border
            {
                Background = Charte.B(Charte.Jaune), BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(2.5), Padding = new Thickness(18, 5, 18, 7), HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 22, 0, 0), Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(0.7, 0.7),
                Child = new TextBlock { Text = _detail, FontFamily = Charte.Body, FontWeight = FontWeights.ExtraBold, FontSize = 22, Foreground = Charte.FixedInkBrush }
            }.Round();
            column.Children.Add(chip);
            chip.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)) { BeginTime = TimeSpan.FromMilliseconds(1050) });
            var chipPop = new DoubleAnimation(0.7, 1, TimeSpan.FromMilliseconds(560)) { BeginTime = TimeSpan.FromMilliseconds(1050), EasingFunction = Motion.ElasticEase };
            ((ScaleTransform)chip.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, chipPop);
            ((ScaleTransform)chip.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, chipPop);
        }

        // 5. le mot reste un instant, puis chaque lettre part de son côté en se dissolvant
        Schedule(2150, () =>
        {
            foreach (var (text, move, turn, size) in pieces)
            {
                var angle = Rng.NextDouble() * Math.PI * 2;
                var distance = 90 + Rng.NextDouble() * 170;
                var length = TimeSpan.FromMilliseconds(560);
                move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, Math.Cos(angle) * distance, length) { EasingFunction = Motion.OutEase });
                move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, Math.Sin(angle) * distance, length) { EasingFunction = Motion.OutEase });
                turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, (Rng.NextDouble() - 0.5) * 80, length) { EasingFunction = Motion.OutEase });
                size.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0.4, length));
                size.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.4, length));
                text.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, length));
            }
            chip?.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(420)));
        });

        // 6. le flou s'efface, la fenêtre se ferme
        Schedule(2450, Dismiss);
    }

    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(480));
        fade.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, fade);
    }
}
