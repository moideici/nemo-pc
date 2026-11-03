using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace NemoPc;

internal enum LogoReaction { Correct, Wrong, Hop, Done }

/// <summary>
/// Le logo « nem● » de la charte, VIVANT : la bulle corail prend exactement la place d'un « o » (centrée sur la hauteur des
/// minuscules, mesurée sur la vraie police — avant, une simple pile texte + rond la laissait toujours trop basse) et réagit
/// comme celle des pages web (public/static/logofx.js de nemo-https) : bonne réponse = saut + vert, erreur = secousse +
/// rose, fin = rebond jaune, transition = petit bond ; série de 3 bonnes réponses ou plus = pastille corail « ×N ».
/// Sans animation si Windows les coupe (Paramètres → Accessibilité → Effets d'animation) : seule la couleur change.
/// </summary>
internal sealed class LogoMark : Grid
{
    private readonly SolidColorBrush _fill = new(Charte.Corail);
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly TranslateTransform _move = new();
    private readonly Border _streak;
    private readonly TextBlock _streakText;
    private readonly double _d;
    private int _generation;

    public LogoMark(double fontSize)
    {
        var typeface = new Typeface(Charte.Display, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var nem = Measure("nem", typeface, fontSize);
        // Encre du « o » de la police : de son haut à son bas (mêmes repères que le TextBlock, qui pose sa ligne en haut).
        var o = Measure("o", typeface, fontSize).BuildGeometry(new Point(0, 0)).Bounds;
        var stroke = Math.Max(1.5, fontSize / 14);
        _d = o.IsEmpty ? fontSize * 0.5 : o.Height + stroke;
        var centerY = o.IsEmpty ? nem.Height * 0.6 : (o.Top + o.Bottom) / 2;
        var left = nem.WidthIncludingTrailingWhitespace + fontSize * 0.05;

        var word = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        if (!Charte.IsDark)
            word.Children.Add(new Border
            {
                Background = Charte.B(Charte.Jaune), Height = fontSize * 0.2, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, fontSize * 0.2)
            });
        word.Children.Add(new TextBlock { Text = "nem", FontFamily = Charte.Display, FontSize = fontSize, Foreground = Charte.InkBrush });
        Children.Add(word);

        var bubble = new Ellipse
        {
            Width = _d, Height = _d, Fill = _fill, Stroke = Charte.LineBrush, StrokeThickness = stroke,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(left, centerY - _d / 2, 0, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup { Children = { _scale, _move } }
        };
        Children.Add(bubble);

        _streakText = new TextBlock { Foreground = Charte.FixedInkBrush, FontFamily = Charte.Mono, FontSize = Math.Max(10, fontSize * 0.42), VerticalAlignment = VerticalAlignment.Center };
        _streak = new Border
        {
            Background = Charte.B(Charte.Corail), BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(Math.Max(1.5, stroke * 0.8)),
            CornerRadius = new CornerRadius(Math.Max(8, fontSize * 0.36)), Padding = new Thickness(fontSize * 0.22, 0, fontSize * 0.22, fontSize * 0.04),
            Child = _streakText, Visibility = Visibility.Collapsed,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1)
        };
        // Dans un Canvas de taille nulle accroché au coin haut-droit de la bulle : la pastille déborde du logo sans être
        // rognée par la largeur fixe de la grille ni pousser le reste du bandeau.
        var anchor = new Canvas
        {
            Width = 0, Height = 0, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(left + _d * 0.62, Math.Max(0, centerY - _d * 0.95), 0, 0)
        };
        anchor.Children.Add(_streak);
        Children.Add(anchor);

        HorizontalAlignment = HorizontalAlignment.Left;
        Width = left + _d + fontSize * 0.08;
        Height = Math.Max(nem.Height, centerY + _d / 2 + stroke);
        ClipToBounds = false;
    }

    private static FormattedText Measure(string text, Typeface typeface, double size) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, Brushes.Black, 1.0);

    private static bool Animated => SystemParameters.ClientAreaAnimation;

    public void React(LogoReaction kind)
    {
        var generation = ++_generation;
        var color = kind switch
        {
            LogoReaction.Correct => Charte.Vert,
            LogoReaction.Wrong => Charte.Rose,
            LogoReaction.Done => Charte.Jaune,
            _ => Charte.Corail
        };
        _fill.BeginAnimation(SolidColorBrush.ColorProperty, null);
        _fill.Color = color;
        if (color != Charte.Corail)
        {
            // Retour au corail : seulement si aucune réaction plus récente n'a eu lieu entre-temps.
            var back = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(kind == LogoReaction.Done ? 1600 : 900) };
            back.Tick += (_, _) =>
            {
                back.Stop();
                if (generation != _generation) return;
                _fill.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Charte.Corail, TimeSpan.FromMilliseconds(260)));
            };
            back.Start();
        }
        if (!Animated) return;
        switch (kind)
        {
            case LogoReaction.Correct:
                Pulse(_scale, 1.38, 0.92, 420);
                break;
            case LogoReaction.Wrong:
                _move.BeginAnimation(TranslateTransform.XProperty, Keys(420, 0, -_d * 0.24, _d * 0.2, -_d * 0.11, _d * 0.05, 0));
                break;
            case LogoReaction.Done:
                Pulse(_scale, 1.45, 0.88, 700);
                _move.BeginAnimation(TranslateTransform.YProperty, Keys(700, 0, -_d * 0.5, 0, -_d * 0.18, 0));
                break;
            default:
                _move.BeginAnimation(TranslateTransform.YProperty, Keys(420, 0, -_d * 0.38, 0, -_d * 0.06, 0));
                _scale.BeginAnimation(ScaleTransform.ScaleYProperty, Keys(420, 1, 1.06, 0.84, 1.04, 1));
                _scale.BeginAnimation(ScaleTransform.ScaleXProperty, Keys(420, 1, 0.94, 1.14, 0.97, 1));
                break;
        }
    }

    /// <summary>Série de bonnes réponses : pastille « ×N » à partir de 3, cachée en dessous.</summary>
    public void SetStreak(int streak)
    {
        if (streak < 3)
        {
            _streak.Visibility = Visibility.Collapsed;
            return;
        }
        _streakText.Text = "×" + streak;
        _streak.Visibility = Visibility.Visible;
        if (Animated && _streak.RenderTransform is ScaleTransform s) Pulse(s, 1.3, 1, 360);
    }

    private static void Pulse(ScaleTransform target, double peak, double rebound, int ms)
    {
        var a = Keys(ms, 1, peak, rebound, 1);
        target.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        target.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    /// <summary>Valeurs réparties régulièrement sur la durée, avec un amorti doux.</summary>
    private static DoubleAnimationUsingKeyFrames Keys(int ms, params double[] values)
    {
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(ms) };
        for (var i = 0; i < values.Length; i++)
            a.KeyFrames.Add(new EasingDoubleKeyFrame(values[i], KeyTime.FromPercent((double)i / (values.Length - 1)), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        return a;
    }
}
