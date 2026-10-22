using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>Effets communs aux animations d'ouverture : confettis aux couleurs de la charte et ondes qui s'étendent depuis un point.</summary>
internal static class Fx
{
    private static readonly Color[] Palette = [Charte.Corail, Charte.Jaune, Charte.Vert, Charte.Rose, Charte.Ciel];
    private static readonly Random Rng = new();

    /// <summary>Une explosion de confettis (ronds, carrés et barrettes) qui retombent en tournant et s'effacent.</summary>
    public static void Confetti(Canvas canvas, Point origin, int count, double power = 1, int durationMs = 1500)
    {
        for (var i = 0; i < count; i++)
        {
            var color = Palette[Rng.Next(Palette.Length)];
            var size = 6 + Rng.NextDouble() * 9;
            Shape piece = (i % 3) switch
            {
                0 => new Ellipse { Width = size, Height = size },
                1 => new Rectangle { Width = size, Height = size, RadiusX = 2, RadiusY = 2 },
                _ => new Rectangle { Width = size * 2, Height = size * 0.55, RadiusX = 2, RadiusY = 2 }
            };
            piece.Fill = new SolidColorBrush(color);
            piece.Stroke = Charte.InkBrush;
            piece.StrokeThickness = 1.5;
            var move = new TranslateTransform();
            var spin = new RotateTransform(Rng.NextDouble() * 360);
            piece.RenderTransform = new TransformGroup { Children = { spin, move } };
            piece.RenderTransformOrigin = new Point(0.5, 0.5);
            piece.IsHitTestVisible = false;
            Canvas.SetLeft(piece, origin.X - piece.Width / 2);
            Canvas.SetTop(piece, origin.Y - piece.Height / 2);
            canvas.Children.Add(piece);

            var angle = Rng.NextDouble() * Math.PI * 2;
            var distance = (130 + Rng.NextDouble() * 260) * power;
            var dx = Math.Cos(angle) * distance;
            var dy = Math.Sin(angle) * distance * 0.8 - 60 * power; // un peu vers le haut d'abord…
            var fall = 120 + Rng.NextDouble() * 120;                  // …puis ça retombe
            var duration = TimeSpan.FromMilliseconds(durationMs * (0.75 + Rng.NextDouble() * 0.5));
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, dx, duration) { EasingFunction = ease });
            var yAnimation = new DoubleAnimationUsingKeyFrames { Duration = duration };
            yAnimation.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0)));
            yAnimation.KeyFrames.Add(new EasingDoubleKeyFrame(dy, KeyTime.FromPercent(0.45), ease));
            yAnimation.KeyFrames.Add(new EasingDoubleKeyFrame(dy + fall, KeyTime.FromPercent(1), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
            move.BeginAnimation(TranslateTransform.YProperty, yAnimation);
            spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(spin.Angle, spin.Angle + (Rng.NextDouble() - 0.5) * 900, duration));
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(durationMs * 0.4)) { BeginTime = duration - TimeSpan.FromMilliseconds(durationMs * 0.4) };
            var captured = piece;
            fade.Completed += (_, _) => canvas.Children.Remove(captured);
            piece.BeginAnimation(UIElement.OpacityProperty, fade);
        }
    }

    /// <summary>Un cercle qui grandit depuis <paramref name="origin"/> en s'effaçant (onde de choc).</summary>
    public static void Ripple(Canvas canvas, Point origin, Color color, double toSize, int durationMs = 900, int delayMs = 0)
    {
        // L'anneau a sa taille FINALE et grandit par une échelle : son trait, lui, s'amincit au départ au lieu de grossir (un trait qui grossit remplirait tout).
        var ring = new Ellipse
        {
            Width = toSize, Height = toSize, Stroke = new SolidColorBrush(color), StrokeThickness = 6, IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5), Opacity = 0
        };
        var scale = new ScaleTransform(0.03, 0.03);
        ring.RenderTransform = scale;
        Canvas.SetLeft(ring, origin.X - toSize / 2);
        Canvas.SetTop(ring, origin.Y - toSize / 2);
        canvas.Children.Add(ring);
        var begin = TimeSpan.FromMilliseconds(delayMs);
        var duration = TimeSpan.FromMilliseconds(durationMs);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var grow = new DoubleAnimation(0.03, 1, duration) { BeginTime = begin, EasingFunction = ease };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        var fade = new DoubleAnimationUsingKeyFrames { BeginTime = begin, Duration = duration };
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.9, KeyTime.FromPercent(0.05)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
        fade.Completed += (_, _) => canvas.Children.Remove(ring);
        ring.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>La bulle de la marque (ronde corail cerclée d'encre) pour les animations.</summary>
    public static Ellipse Bubble(double size, Color? fill = null) => new()
    {
        Width = size, Height = size, Fill = new SolidColorBrush(fill ?? Charte.Corail), Stroke = Charte.InkBrush, StrokeThickness = Math.Max(2, size / 14),
        RenderTransformOrigin = new Point(0.5, 0.5)
    };
}

/// <summary>
/// L'animation de démarrage de l'app : la carte de la marque s'ouvre, « nem● » rebondit en place, des ondes aux couleurs de la charte partent de la bulle,
/// des confettis éclatent, puis la phrase d'accroche monte. Environ 2,4 secondes, et un clic ou Échap la passe. Sans mouvement (réglage Windows ou mode
/// confort), elle n'existe pas : l'app s'ouvre directement.
/// </summary>
internal sealed class SplashWindow : Window
{
    private readonly Canvas _stage = new() { ClipToBounds = false };
    private readonly DispatcherTimer _end = new() { Interval = TimeSpan.FromMilliseconds(2350) };
    private bool _closing;

    public SplashWindow(string? tagline = null)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Width = 980;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = _stage;

        var card = new Border
        {
            Width = 560, Height = 330, CornerRadius = new CornerRadius(30), Background = Charte.GridBrush(), BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(3),
            RenderTransformOrigin = new Point(0.5, 0.5), Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, Opacity = 0.28, BlurRadius = 36, ShadowDepth = 12, Direction = 270 }
        };
        Canvas.SetLeft(card, (Width - card.Width) / 2);
        Canvas.SetTop(card, (Height - card.Height) / 2);
        var cardScale = new ScaleTransform(0.7, 0.7);
        card.RenderTransform = cardScale;
        _stage.Children.Add(card);

        var logo = Charte.Logo(104);
        logo.HorizontalAlignment = HorizontalAlignment.Left;
        var holder = new Grid { Width = logo.Width, Height = logo.Height, RenderTransformOrigin = new Point(0.5, 0.5) };
        holder.Children.Add(logo);
        var logoScale = new ScaleTransform(0.2, 0.2);
        var logoMove = new TranslateTransform(0, 30);
        holder.RenderTransform = new TransformGroup { Children = { logoScale, logoMove } };
        holder.Opacity = 0;
        Canvas.SetLeft(holder, (Width - holder.Width) / 2);
        Canvas.SetTop(holder, Height / 2 - holder.Height / 2 - 36);
        _stage.Children.Add(holder);

        var line = new TextBlock
        {
            Text = tagline ?? "Révise. Retiens. Réussis.", FontFamily = Charte.Body, FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Charte.InkBrush,
            Opacity = 0, RenderTransform = new TranslateTransform(0, 16), TextAlignment = TextAlignment.Center, Width = 520
        };
        Canvas.SetLeft(line, (Width - line.Width) / 2);
        Canvas.SetTop(line, Height / 2 + 62);
        _stage.Children.Add(line);

        var sweep = new Border { Height = 8, Width = 0, CornerRadius = new CornerRadius(4), Background = Charte.B(Charte.Jaune), BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(2), Opacity = 0 };
        Canvas.SetLeft(sweep, (Width - 220) / 2);
        Canvas.SetTop(sweep, Height / 2 + 112);
        _stage.Children.Add(sweep);

        Loaded += (_, _) => Play(card, cardScale, holder, logoScale, logoMove, logo, line, sweep);
        MouseLeftButtonDown += (_, _) => Dismiss();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Dismiss(); };
        _end.Tick += (_, _) => { _end.Stop(); Dismiss(); };
    }

    private void Play(Border card, ScaleTransform cardScale, Grid holder, ScaleTransform logoScale, TranslateTransform logoMove, LogoMark logo, TextBlock line, Border sweep)
    {
        var center = new Point(Width / 2, Height / 2 - 20);
        var spring = Motion.SpringEase;
        var open = TimeSpan.FromMilliseconds(520);
        cardScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.7, 1, open) { EasingFunction = spring });
        cardScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.7, 1, open) { EasingFunction = spring });
        card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)));

        var pop = new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(900)) { BeginTime = TimeSpan.FromMilliseconds(260), EasingFunction = Motion.ElasticEase };
        logoScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        logoScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        logoMove.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(30, 0, TimeSpan.FromMilliseconds(520)) { BeginTime = TimeSpan.FromMilliseconds(260), EasingFunction = Motion.OutEase });
        holder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(260) });

        // La bulle fait son rebond quand le logo est en place ; les ondes et les confettis partent d'elle.
        Schedule(760, () =>
        {
            logo.React(LogoReaction.Done);
            Fx.Ripple(_stage, center, Charte.Corail, 560, 1000);
            Fx.Ripple(_stage, center, Charte.Jaune, 700, 1100, 120);
            Fx.Ripple(_stage, center, Charte.Ciel, 840, 1200, 240);
            Fx.Confetti(_stage, center, 54, 1.1, 1700);
        });
        var rise = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420)) { BeginTime = TimeSpan.FromMilliseconds(1050) };
        line.BeginAnimation(OpacityProperty, rise);
        ((TranslateTransform)line.RenderTransform).BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(520)) { BeginTime = TimeSpan.FromMilliseconds(1050), EasingFunction = Motion.OutEase });
        sweep.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { BeginTime = TimeSpan.FromMilliseconds(1300) });
        sweep.BeginAnimation(WidthProperty, new DoubleAnimation(0, 220, TimeSpan.FromMilliseconds(700)) { BeginTime = TimeSpan.FromMilliseconds(1300), EasingFunction = Motion.OutEase });
        _end.Start();
    }

    private static void Schedule(int ms, Action action)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        timer.Start();
    }

    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(320));
        fade.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Montre le démarrage puis rend la main à <paramref name="then"/> au bon moment (l'accueil s'ouvre pendant que le démarrage s'efface). Sans mouvement : <paramref name="then"/> tout de suite.</summary>
    public static void Run(Action then)
    {
        if (!Motion.Enabled)
        {
            then();
            return;
        }
        try
        {
            new SplashWindow().Show();
        }
        catch (Exception ex)
        {
            Log.Warn("Animation de démarrage impossible : " + ex.Message);
            then();
            return;
        }
        Schedule(1750, then);
    }
}

/// <summary>
/// Le départ d'une session : un voile qui s'assombrit, une onde de couleur, la bulle qui tombe en s'écrasant, « C'est parti ! », la durée et la matière,
/// des confettis — puis tout s'efface (environ 2,6 s). Pour une session VERROUILLÉE elle couvre l'écran principal (le verrou est déjà dessous) ; pour une
/// session libre c'est une carte plus discrète au milieu de l'écran. Ne prend jamais le focus, ne bloque rien, et un clic la ferme.
/// </summary>
internal sealed class SessionIntroWindow : Window
{
    private readonly Canvas _stage = new();
    private readonly bool _full;

    private SessionIntroWindow(bool full, string headline, string detail)
    {
        _full = full;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Content = _stage;
        var screen = Forms.Screen.PrimaryScreen!.Bounds;
        if (full)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = screen.Left; Top = screen.Top; Width = screen.Width; Height = screen.Height;
            WindowState = WindowState.Normal;
        }
        else
        {
            Width = 760; Height = 460;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        Loaded += (_, _) => Play(headline, detail);
        MouseLeftButtonDown += (_, _) => Close();
    }

    /// <summary>Pour l'aperçu (--preview intro|introfull) : la même animation, sans rien programmer d'autre.</summary>
    public static Window ForPreview(bool full) => new SessionIntroWindow(full, "C'est parti !", "Maths · 25 min");

    public static void Play(bool locked, string headline, string detail)
    {
        if (!Motion.Enabled) return;
        try
        {
            new SessionIntroWindow(locked, headline, detail).Show();
        }
        catch (Exception ex)
        {
            Log.Warn("Animation de départ de session impossible : " + ex.Message);
        }
    }

    private void Play(string headline, string detail)
    {
        // Les dimensions réelles en unités WPF (écran à haute résolution : Width est déjà en unités logiques après Loaded).
        var w = ActualWidth;
        var h = ActualHeight;
        var center = new Point(w / 2, h / 2 - 30);

        if (_full)
        {
            var veil = new Rectangle { Width = w, Height = h, Fill = new SolidColorBrush(Color.FromArgb(0xE6, 0x0E, 0x14, 0x1F)), Opacity = 0 };
            _stage.Children.Add(veil);
            veil.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)));
        }
        else
        {
            var card = new Border { Width = 620, Height = 330, CornerRadius = new CornerRadius(28), Background = Charte.GridBrush(), BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(3), Opacity = 0 };
            Canvas.SetLeft(card, (w - 620) / 2);
            Canvas.SetTop(card, (h - 330) / 2);
            _stage.Children.Add(card);
            card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
        }
        var ink = _full ? new SolidColorBrush(Color.FromRgb(0xF3, 0xF2, 0xEC)) : Charte.InkBrush;

        // La bulle tombe d'en haut, s'écrase, rebondit.
        var size = _full ? 120.0 : 90.0;
        var bubble = Fx.Bubble(size);
        var move = new TranslateTransform(0, -h * 0.55);
        var scale = new ScaleTransform(1, 1);
        bubble.RenderTransform = new TransformGroup { Children = { scale, move } };
        Canvas.SetLeft(bubble, center.X - size / 2);
        Canvas.SetTop(bubble, center.Y - size / 2 - (_full ? 70 : 60));
        _stage.Children.Add(bubble);
        var fall = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(220), Duration = TimeSpan.FromMilliseconds(900) };
        fall.KeyFrames.Add(new EasingDoubleKeyFrame(-h * 0.55, KeyTime.FromPercent(0)));
        fall.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.5), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
        fall.KeyFrames.Add(new EasingDoubleKeyFrame(-size * 0.55, KeyTime.FromPercent(0.72), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        fall.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.9), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
        fall.KeyFrames.Add(new EasingDoubleKeyFrame(-size * 0.12, KeyTime.FromPercent(0.96), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        fall.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
        move.BeginAnimation(TranslateTransform.YProperty, fall);
        var squash = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(220), Duration = TimeSpan.FromMilliseconds(900) };
        squash.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0)));
        squash.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.48)));
        squash.KeyFrames.Add(new EasingDoubleKeyFrame(1.28, KeyTime.FromPercent(0.52)));
        squash.KeyFrames.Add(new EasingDoubleKeyFrame(0.9, KeyTime.FromPercent(0.62)));
        squash.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0.75)));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, squash);
        var stretch = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(220), Duration = TimeSpan.FromMilliseconds(900) };
        stretch.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0)));
        stretch.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(0.48)));
        stretch.KeyFrames.Add(new EasingDoubleKeyFrame(0.7, KeyTime.FromPercent(0.52)));
        stretch.KeyFrames.Add(new EasingDoubleKeyFrame(1.1, KeyTime.FromPercent(0.62)));
        stretch.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0.75)));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, stretch);
        bubble.RenderTransformOrigin = new Point(0.5, 1);

        // Impact : onde, confettis.
        var impact = new Point(center.X, center.Y - (_full ? 70 : 60) + size / 2);
        Schedule(220 + 450, () =>
        {
            Fx.Ripple(_stage, impact, Charte.Corail, _full ? 900 : 560, 950);
            Fx.Ripple(_stage, impact, Charte.Jaune, _full ? 1100 : 700, 1100, 140);
            Fx.Confetti(_stage, impact, _full ? 70 : 46, _full ? 1.5 : 1.1, 1800);
        });

        var title = new TextBlock
        {
            Text = headline, FontFamily = Charte.Display, FontSize = _full ? 58 : 40, Foreground = ink, Opacity = 0, TextAlignment = TextAlignment.Center, Width = w - 80,
            RenderTransform = new TranslateTransform(0, 24)
        };
        Canvas.SetLeft(title, 40);
        Canvas.SetTop(title, center.Y + (_full ? 30 : 20));
        _stage.Children.Add(title);
        title.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(360)) { BeginTime = TimeSpan.FromMilliseconds(760) });
        ((TranslateTransform)title.RenderTransform).BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(520)) { BeginTime = TimeSpan.FromMilliseconds(760), EasingFunction = Motion.SpringEase });

        if (!string.IsNullOrWhiteSpace(detail))
        {
            var chip = new Border
            {
                Background = Charte.B(Charte.Jaune), BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(2.5), CornerRadius = new CornerRadius(999),
                Padding = new Thickness(18, 6, 18, 8), Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(0.6, 0.6),
                Child = new TextBlock { Text = detail, FontFamily = Charte.Body, FontWeight = FontWeights.ExtraBold, FontSize = _full ? 22 : 18, Foreground = Charte.FixedInkBrush }
            };
            chip.Measure(new Size(w, h));
            Canvas.SetLeft(chip, center.X - chip.DesiredSize.Width / 2);
            Canvas.SetTop(chip, center.Y + (_full ? 120 : 90));
            _stage.Children.Add(chip);
            chip.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(1050) });
            var pop = new DoubleAnimation(0.6, 1, TimeSpan.FromMilliseconds(620)) { BeginTime = TimeSpan.FromMilliseconds(1050), EasingFunction = Motion.ElasticEase };
            ((ScaleTransform)chip.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            ((ScaleTransform)chip.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }

        Schedule(2350, () =>
        {
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(380));
            fade.Completed += (_, _) => Close();
            BeginAnimation(OpacityProperty, fade);
        });
    }

    private static void Schedule(int ms, Action action)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        timer.Start();
    }
}

/// <summary>
/// Le petit signe discret du début et de la fin d'un mode concentration (école, maison) : une pastille qui glisse dans le coin de l'écran, la bulle qui
/// rebondit, deux lignes de texte, puis elle repart (environ 3,6 s). Jamais de focus volé ; sans mouvement, elle apparaît et disparaît en fondu.
/// </summary>
internal sealed class FocusToast : Window
{
    private FocusToast(string title, string detail, Color accent, bool ending)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Focusable = false;
        Width = 410;
        Height = 120;
        var area = Forms.Screen.PrimaryScreen!.WorkingArea;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = area.Right - Width - 20;
        Top = area.Bottom - Height - 20;

        var bubble = Fx.Bubble(46, ending ? Charte.Jaune : Charte.Corail);
        var text = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontFamily = Charte.Display, FontSize = 19, Foreground = Charte.FixedInkBrush });
        text.Children.Add(new TextBlock { Text = detail, FontFamily = Charte.Body, FontSize = 13.5, Foreground = Charte.FixedInkBrush, TextWrapping = TextWrapping.Wrap, MaxWidth = 280, Margin = new Thickness(0, 2, 0, 0) });
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(bubble);
        row.Children.Add(text);
        var card = new Border
        {
            Margin = new Thickness(10), Padding = new Thickness(18, 12, 20, 12), Background = Charte.B(accent), BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(22),
            Child = row, Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, Opacity = 0.3, BlurRadius = 18, ShadowDepth = 5, Direction = 270 }
        };
        var slide = new TranslateTransform(Motion.Enabled ? 460 : 0, 0);
        card.RenderTransform = slide;
        // Les confettis volent par-dessus la carte, dans la même fenêtre (la marge de 10 px autour de la carte les garde près d'elle).
        var confetti = new Canvas { IsHitTestVisible = false };
        var host = new Grid();
        host.Children.Add(card);
        host.Children.Add(confetti);
        Content = host;

        Loaded += (_, _) =>
        {
            if (!Motion.Enabled) return;
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(460, 0, TimeSpan.FromMilliseconds(620)) { EasingFunction = Motion.SpringEase });
            var move = new TranslateTransform();
            bubble.RenderTransform = move;
            var hop = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(520), Duration = TimeSpan.FromMilliseconds(700) };
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0)));
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(-18, KeyTime.FromPercent(0.4), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(0.75), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(-5, KeyTime.FromPercent(0.88), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
            hop.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(1), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
            move.BeginAnimation(TranslateTransform.YProperty, hop);
            // Quelques confettis seulement : c'est un signe discret, pas une fête.
            Schedule(760, () => Fx.Confetti(confetti, new Point(10 + 18 + 23, 10 + 12 + 30), ending ? 18 : 12, 0.5, 1100));
        };
        MouseLeftButtonDown += (_, _) => Leave();
        var stay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3600) };
        stay.Tick += (_, _) => { stay.Stop(); Leave(); };
        stay.Start();
    }

    private bool _leaving;

    private void Leave()
    {
        if (_leaving) return;
        _leaving = true;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(Motion.Enabled ? 360 : 200));
        fade.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, fade);
    }

    public static Window ForPreview(bool school, bool ending) => new FocusToast(
        ending ? "Fin du mode " + (school ? "école" : "maison") : "Mode " + (school ? "école" : "maison") + " : c'est parti",
        ending ? "Bien joué : la journée de cours est derrière toi." : "Les applis qui distraient se tiennent à carreau jusqu'à la fin du créneau.",
        school ? Charte.Ciel : Charte.Vert, ending);

    /// <summary>Début (<paramref name="ending"/> faux) ou fin d'un mode concentration. <paramref name="school"/> : mode école (ciel) ; sinon maison (vert).</summary>
    public static void Show(bool school, bool ending)
    {
        var name = school ? "école" : "maison";
        var title = ending ? $"Fin du mode {name}" : $"Mode {name} : c'est parti";
        var detail = ending
            ? (school ? "Bien joué : la journée de cours est derrière toi." : "Fin du créneau concentré. Les protections se relâchent.")
            : (school ? "Les applis qui distraient se tiennent à carreau jusqu'à la fin du créneau." : "Les sites qui distraient sont bloqués jusqu'à la fin du créneau.");
        try
        {
            new FocusToast(title, detail, school ? Charte.Ciel : Charte.Vert, ending).Show();
        }
        catch (Exception ex)
        {
            Log.Warn("Animation du mode concentration impossible : " + ex.Message);
        }
    }

    private static void Schedule(int ms, Action action)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        timer.Start();
    }
}
