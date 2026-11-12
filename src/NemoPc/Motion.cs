using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Controls;
using NemoPc.Core.Startup;

namespace NemoPc;

/// <summary>
/// Les mouvements de l'app, au même endroit : apparition en cascade des cartes, rebond, impulsion. Tout est coupé d'un coup quand Windows désactive les
/// animations (Paramètres → Accessibilité → Effets d'animation) ou quand le mode confort du profil demande « mouvement réduit » : le contenu apparaît
/// alors tel quel, sans transition. Aucune animation ne retarde jamais une action : les boutons répondent tout de suite.
/// </summary>
internal static class Motion
{
    /// <summary>Faux = aucun mouvement (réglage Windows ou mode confort du profil).</summary>
    public static bool Enabled => SystemParameters.ClientAreaAnimation && PrefsState.Current.Comfort.Motion != "reduced" && !LocalPrefs.Current.ReduceMotion
        && (AppThemes.Current.Id != "sobre" || LocalPrefs.Current.AnimLevel != "none");
    private static bool SobreEnabled => Enabled && AppThemes.Current.Id == "sobre" && LocalPrefs.Current.AnimLevel != "none";

    private static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };
    private static readonly IEasingFunction Spring = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.55 };
    private static readonly IEasingFunction Elastic = new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 2, Springiness = 5 };

    public static IEasingFunction OutEase => Out;
    public static IEasingFunction SpringEase => Spring;
    public static IEasingFunction ElasticEase => Elastic;

    /// <summary>Entrée en cascade réservée à l'accueil du thème Sobre.</summary>
    public static void HomeCascade(IEnumerable<UIElement> elements)
    {
        if (!SobreEnabled) return;
        var plan = SobreAnimations.Plan(LocalPrefs.Current.AnimLevel);
        var i = 0;
        foreach (var element in elements) RevealHome(element, i++ * plan.StepMs, plan.Distance, plan.EntryMs);
    }

    /// <summary>Horloge locale à un élément d'accueil ; arrêt et valeur finale dès que le mouvement est coupé.</summary>
    public static void HomeProgress(FrameworkElement element, Action<double> update, bool counter = false, int delayMs = 0, int? durationMs = null)
    {
        element.Loaded += (_, _) =>
        {
            update(1);
            if (!SobreEnabled) return;
            var progress = new ProgressClock();
            var plan = SobreAnimations.Plan(LocalPrefs.Current.AnimLevel);
            var stopped = false;
            progress.Changed += (_, _) =>
            {
                if (stopped) return;
                update(SobreEnabled ? progress.Value : 1);
                if (!SobreEnabled)
                {
                    stopped = true;
                    progress.BeginAnimation(ProgressClock.ValueProperty, null);
                }
            };
            RoutedEventHandler? unloaded = null;
            unloaded = (_, _) =>
            {
                stopped = true;
                progress.BeginAnimation(ProgressClock.ValueProperty, null);
                update(1);
                element.Unloaded -= unloaded;
            };
            element.Unloaded += unloaded;
            progress.SetValue(ProgressClock.ValueProperty, 0.0);
            progress.BeginAnimation(ProgressClock.ValueProperty, new DoubleAnimation(0, 1,
                TimeSpan.FromMilliseconds(durationMs ?? (counter ? plan.CounterMs : plan.GrowMs)))
                { EasingFunction = Out, BeginTime = TimeSpan.FromMilliseconds(delayMs) });
        };
    }

    private sealed class ProgressClock : Animatable
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(ProgressClock), new PropertyMetadata(1.0));
        public double Value => (double)GetValue(ValueProperty);
        protected override Freezable CreateInstanceCore() => new ProgressClock();
    }

    public static void HomeGrow(FrameworkElement element, bool vertical = false)
    {
        if (AppThemes.Current.Id != "sobre") return;
        var scale = new ScaleTransform(1, 1);
        element.RenderTransformOrigin = new Point(0, 1);
        element.RenderTransform = Combine(element.RenderTransform, scale);
        HomeProgress(element, value => { if (vertical) scale.ScaleY = value; else scale.ScaleX = value; });
    }

    public static void HomeCounter(TextBlock element, int target) => HomeProgress(element,
        value => element.Text = Math.Round(target * value).ToString(System.Globalization.CultureInfo.InvariantCulture), counter: true);

    private static void RevealHome(UIElement element, int delayMs, double fromY, int durationMs)
    {
        if (element is not FrameworkElement framework) return;
        var move = new TranslateTransform();
        element.RenderTransform = Combine(element.RenderTransform, move);
        HomeProgress(framework, value => { element.Opacity = value; move.Y = fromY * (1 - value); },
            delayMs: delayMs, durationMs: durationMs);
    }

    /// <summary>Respiration infinie uniquement pour le point d'état de session, en niveau « marquée ».</summary>
    public static void HomeBreathe(FrameworkElement element)
    {
        if (!SobreEnabled || LocalPrefs.Current.AnimLevel != "marked") return;
        var animation = new DoubleAnimation(0.55, 1, TimeSpan.FromMilliseconds(1200))
        { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = Out };
        animation.CurrentTimeInvalidated += (_, _) =>
        {
            if (!SobreEnabled || LocalPrefs.Current.AnimLevel != "marked") element.BeginAnimation(UIElement.OpacityProperty, null);
        };
        element.BeginAnimation(UIElement.OpacityProperty, animation);
        element.Unloaded += (_, _) => element.BeginAnimation(UIElement.OpacityProperty, null);
    }

    /// <summary>Fait apparaître l'élément (fondu + léger glissement vers le haut) après <paramref name="delayMs"/>.</summary>
    public static void Reveal(UIElement element, int delayMs = 0, double fromY = 14, int durationMs = 380)
    {
        if (!Enabled) return;
        var move = new TranslateTransform(0, fromY);
        element.RenderTransform = Combine(element.RenderTransform, move);
        element.Opacity = 0;
        var begin = TimeSpan.FromMilliseconds(delayMs);
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(durationMs)) { BeginTime = begin, EasingFunction = Out };
        var slide = new DoubleAnimation(fromY, 0, TimeSpan.FromMilliseconds(durationMs + 120)) { BeginTime = begin, EasingFunction = Out };
        // Le fondu rend la main à la valeur normale à la fin : un élément qui change d'opacité plus tard (grisé, survolé) n'est pas figé par l'animation.
        fade.Completed += (_, _) => { element.BeginAnimation(UIElement.OpacityProperty, null); element.Opacity = 1; };
        element.BeginAnimation(UIElement.OpacityProperty, fade);
        move.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    /// <summary>Révèle une liste d'éléments l'un après l'autre (cascade).</summary>
    public static void Cascade(IEnumerable<UIElement> elements, int stepMs = 60, int startMs = 0)
    {
        var i = 0;
        foreach (var element in elements) Reveal(element, startMs + stepMs * i++);
    }

    /// <summary>Un petit rebond (élément qui « pop » : choix sélectionné, bouton validé).</summary>
    public static void Pop(FrameworkElement element, double peak = 1.12, int durationMs = 320)
    {
        if (!Enabled) return;
        if (AppThemes.Current.Id == "sobre") return;
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = new ScaleTransform(1, 1);
        element.RenderTransform = Combine(element.RenderTransform, scale);
        var animation = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(durationMs) };
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(0)));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(peak, KeyTime.FromPercent(0.4), Out));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1), Spring));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }

    /// <summary>Soulèvement au survol (la carte monte d'un cran), retour au calme en sortant.</summary>
    public static void HoverLift(FrameworkElement element, double lift = 3)
    {
        var move = new TranslateTransform();
        element.RenderTransform = Combine(element.RenderTransform, move);
        element.MouseEnter += (_, _) =>
        {
            if (Enabled) move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-lift, TimeSpan.FromMilliseconds(140)) { EasingFunction = Out });
            else move.Y = 0;
        };
        element.MouseLeave += (_, _) =>
        {
            if (Enabled) move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)) { EasingFunction = Out });
            else move.Y = 0;
        };
    }

    /// <summary>Respiration lente et infinie (le bouton principal qui invite à cliquer). Retourne l'animation pour pouvoir l'arrêter.</summary>
    public static void Breathe(FrameworkElement element, double amount = 0.025, int periodMs = 2400)
    {
        if (!Enabled || AppThemes.Current.Id == "sobre") return;
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = new ScaleTransform(1, 1);
        element.RenderTransform = Combine(element.RenderTransform, scale);
        var animation = new DoubleAnimation(1, 1 + amount, TimeSpan.FromMilliseconds(periodMs / 2)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }

    /// <summary>Ajoute <paramref name="extra"/> à la transformation déjà posée sur l'élément (sans l'écraser).</summary>
    private static Transform Combine(Transform? existing, Transform extra)
    {
        if (existing is null || existing == Transform.Identity || existing.Value.IsIdentity && existing is not TransformGroup) return extra;
        if (existing is TransformGroup group && !group.IsFrozen)
        {
            group.Children.Add(extra);
            return group;
        }
        return new TransformGroup { Children = { existing, extra } };
    }
}
