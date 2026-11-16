using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Forms = System.Windows.Forms;

namespace NemoPc.Locking;

/// <summary>
/// Recouvre les écrans SECONDAIRES pendant un verrou : sinon il suffirait de travailler sur l'autre écran.
/// Pas un écran mort : le grand logo y vit au rythme de la session (mêmes réactions que le bandeau, voir
/// <see cref="LogoMark"/>), la matière en cours s'y affiche — annoncée en grand quand elle change — avec les bonnes réponses et le combo.
/// Jamais d'erreur ici (rapport de style, C1) : ni compteur « à revoir », ni éclair rouge, ni logo qui secoue. Une erreur ne se lit que dans la
/// carte de la question, sur l'écran principal.
/// </summary>
internal sealed class CoverWindow : Window
{
    private readonly Forms.Screen _screen;
    private readonly LogoMark _logo;
    private readonly TextBlock _caption;
    private readonly TextBlock _subject;
    private readonly Border _specPill;
    private readonly TextBlock _spec;
    private readonly TextBlock _score;
    private readonly Border _scoreHost;
    private readonly StackPanel _stagePanel;
    private readonly CharField? _field;
    private int _correct;

    public CoverWindow(Forms.Screen screen)
    {
        _screen = screen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Charte.GridBrush();
        Title = "Nemo — séance de révision en cours";
        AutomationProperties.SetName(this, "Séance de révision en cours, continue sur l'autre écran");
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _logo = Charte.Logo(96);
        _logo.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(_logo);
        var title = Charte.Title("Séance de révision en cours", 32);
        title.Margin = new Thickness(0, 28, 0, 0);
        title.TextAlignment = TextAlignment.Center;
        title.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(title);

        // Matière en cours (et ce qu'on va voir) : vide jusqu'à la première page d'exercice.
        _caption = Charte.Caption("En ce moment");
        _caption.HorizontalAlignment = HorizontalAlignment.Center;
        _subject = Charte.Title("", 56);
        _subject.HorizontalAlignment = HorizontalAlignment.Center;
        _subject.TextAlignment = TextAlignment.Center;
        _subject.Margin = new Thickness(0, 6, 0, 0);
        _spec = new TextBlock { Foreground = Charte.FixedInkBrush, FontFamily = Charte.Body, FontSize = 18, FontWeight = FontWeights.Bold };
        _specPill = new Border
        {
            Background = Charte.B(Charte.Ciel), BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(Charte.Stroke),
            CornerRadius = new CornerRadius(18), Padding = new Thickness(16, 5, 16, 6), Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center, Child = _spec, Visibility = Visibility.Collapsed
        };
        _stagePanel = new StackPanel
        {
            Margin = new Thickness(0, 34, 0, 0), Visibility = Visibility.Collapsed,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1)
        };
        _stagePanel.Children.Add(_caption);
        _stagePanel.Children.Add(_subject);
        _stagePanel.Children.Add(_specPill);
        stack.Children.Add(_stagePanel);

        _score = new TextBlock { Foreground = Charte.InkBrush, FontFamily = Charte.Mono, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
        // Fond uni sous la ligne : les glyphes du fond ne se glissent plus entre les mots.
        _scoreHost = new Border
        {
            Background = Charte.CardBrush, CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 6, 16, 8), Margin = new Thickness(0, 22, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center, Child = _score, Visibility = Visibility.Collapsed
        };
        stack.Children.Add(_scoreHost);

        var hint = Charte.Caption("Continue sur l'autre écran");
        hint.Margin = new Thickness(0, 22, 0, 0);
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(hint);
        var field = new CharField();
        _field = field;
        var layer = new Grid();
        layer.Children.Add(field);
        layer.Children.Add(stack);
        Content = layer;
        Closing += (_, e) =>
        {
            if (!AllowClose) e.Cancel = true;
        };
    }

    public bool AllowClose { get; set; }

    /// <summary>Identifie l'écran recouvert (voir LockController.RefreshCovers, qui compare cette valeur à
    /// Forms.Screen.AllScreens pour ajouter/retirer des CoverWindow quand un écran est branché/débranché).</summary>
    public string DeviceName => _screen.DeviceName;

    public void ApplyBounds()
    {
        // Écran retrouvé par son nom à chaque fois : un Forms.Screen gardé est un instantané (bornes périmées après un changement).
        if (!IsVisible) return; // masquée (pause) : un recalage ne doit jamais la réafficher
        ScreenFit.Apply(new WindowInteropHelper(this).Handle, _screen.DeviceName);
    }
    // Fenêtre passée sur un écran à autre échelle (125 % / 150 %…) : Windows la redimensionne APRÈS notre SetWindowPos
    // (WM_DPICHANGED) ; sans ce rappel elle dépassait de l'écran — bas de page invisible et défilement hors d'atteinte.
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(ApplyBounds);
    }

    public void OnAnswer(bool correct, int streak)
    {
        if (correct)
        {
            _correct++;
            _logo.React(LogoReaction.Correct);
            _field?.Pulse();
        }
        // Le logo reste intact (« nem ×4 » se lisait mal) : le combo n'est que dans la ligne des résultats.
        ShowScore(streak);
    }

    public void OnTransition() => _logo.React(LogoReaction.Hop);

    public void OnSessionEnd() => _logo.React(LogoReaction.Done);

    /// <summary>Nouvelle page : la matière s'affiche ; quand la page l'ANNONCE (début de parcours, changement de
    /// matière), elle arrive en grand avec un rebond, comme l'annonce plein écran de la page web.</summary>
    public void OnStage(string subject, string spec, bool announce)
    {
        if (string.IsNullOrWhiteSpace(subject)) return;
        _subject.Text = subject;
        _spec.Text = spec;
        _specPill.Visibility = string.IsNullOrWhiteSpace(spec) ? Visibility.Collapsed : Visibility.Visible;
        _caption.Text = (announce ? "Matière suivante" : "En ce moment").ToUpperInvariant();
        _stagePanel.Visibility = Visibility.Visible;
        _logo.React(LogoReaction.Hop);
        if (!announce || !Motion.Enabled || _stagePanel.RenderTransform is not ScaleTransform s) return;
        var grow = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(650) };
        grow.KeyFrames.Add(new EasingDoubleKeyFrame(0.4, KeyTime.FromPercent(0)));
        grow.KeyFrames.Add(new EasingDoubleKeyFrame(1.12, KeyTime.FromPercent(0.55), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
        grow.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromPercent(1), new QuadraticEase()));
        s.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        _stagePanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)));
    }

    /// <summary>Écran branché en cours de session : reprend l'état déjà connu (voir LockController). <paramref name="wrong"/> est reçu mais
    /// jamais affiché : le 2e écran ne compte pas les erreurs.</summary>
    public void ApplyState(string subject, string spec, int correct, int wrong, int streak)
    {
        _correct = correct;
        if (!string.IsNullOrWhiteSpace(subject))
        {
            _subject.Text = subject;
            _spec.Text = spec;
            _specPill.Visibility = string.IsNullOrWhiteSpace(spec) ? Visibility.Collapsed : Visibility.Visible;
            _stagePanel.Visibility = Visibility.Visible;
        }
        ShowScore(streak);
    }

    private void ShowScore(int streak)
    {
        _score.Text = $"✓ {_correct} juste{(_correct > 1 ? "s" : "")}" + (streak >= 3 ? $"   ·   combo ×{streak}" : "");
        _score.Visibility = _scoreHost.Visibility = _correct > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
