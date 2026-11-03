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
            piece.Stroke = Charte.LineBrush;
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
        Width = size, Height = size, Fill = new SolidColorBrush(fill ?? Charte.Corail), Stroke = Charte.LineBrush, StrokeThickness = Math.Max(2, size / 14),
        RenderTransformOrigin = new Point(0.5, 0.5)
    };
}

/// <summary>
/// L'animation de démarrage de l'app : l'écran se floute, « Bienvenue » sort du flou lettre par lettre autour de la bulle de Nemo, puis chaque lettre part de son
/// côté (voir <see cref="WelcomeWindow"/>). Environ 3 secondes, sans jamais gêner les clics. Sans mouvement (réglage Windows ou mode confort), elle n'existe pas :
/// l'app s'ouvre directement.
/// </summary>
internal sealed class SplashWindow : WelcomeWindow
{
    public SplashWindow(string? tagline = null) : base("Bienvenue", tagline ?? "Révise. Retiens. Réussis.", bubble: true) { }

    private static void Schedule(int ms, Action action)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        timer.Start();
    }

    /// <summary>Montre le démarrage puis rend la main à <paramref name="then"/> au bon moment (l'accueil s'ouvre pendant que le mot se disperse). Sans mouvement : <paramref name="then"/> tout de suite.</summary>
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
        Schedule(2300, then);
    }
}

/// <summary>
/// Le départ d'une session : le même flou, « C'est parti ! » qui sort du flou, la matière et la durée dessous, puis les lettres se dispersent (voir <see cref="WelcomeWindow"/>).
/// Ne prend jamais le focus et ne bloque aucun clic.
/// </summary>
internal sealed class SessionIntroWindow : WelcomeWindow
{
    private SessionIntroWindow(string headline, string detail) : base(headline, detail, bubble: true) { }

    /// <summary>Pour l'aperçu (--preview intro|introfull) : la même animation, sans rien programmer d'autre.</summary>
    public static Window ForPreview(bool full) => new SessionIntroWindow("C'est parti !", "Maths · 25 min");

    public static void Play(bool locked, string headline, string detail)
    {
        if (!Motion.Enabled) return;
        try
        {
            new SessionIntroWindow(headline, detail).Show();
        }
        catch (Exception ex)
        {
            Log.Warn("Animation de départ de session impossible : " + ex.Message);
        }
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
            Margin = new Thickness(10), Padding = new Thickness(18, 12, 20, 12), Background = Charte.B(accent), BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(3), CornerRadius = new CornerRadius(22),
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
