using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NemoPc.Core.Ai;
using NemoPc.Core.Api;
using NemoPc.Core.Assistants;
using NemoPc.Core.Startup;

namespace NemoPc;

/// <summary>Ce que l'élève a choisi sur l'accueil (durée, matière) : gardé quand l'accueil se redessine après un rafraîchissement des chiffres.</summary>
internal sealed class HomeState
{
    public int Minutes { get; set; } = 25;
    public string Subject { get; set; } = "";
    /// <summary>« Ce qu'on a vu aujourd'hui » : pré-rempli par le cahier de texte, corrigeable ; <see cref="SeenEdited"/> = l'élève y a touché (on ne le réécrit plus).</summary>
    public string Seen { get; set; } = "";
    public bool SeenEdited { get; set; }
}

internal sealed record HomeActions(
    Action<int, string?, string?> StartSession, Action ReviewToday, Action DeepDive, Action OpenAssistant, Action LastExercise, Action<string> OpenSite,
    Action OpenPhiby, Action<string> OpenSettings, Action<string> AskPhiby, Action? UpdateNow = null,
    Action<string>? OpenGenerated = null, Action? RetryGeneration = null, Action? OpenJacob = null, Func<string?>? DataLine = null);

/// <summary>
/// L'accueil « Mon espace » : un bandeau de bienvenue (avec l'état de l'IA et le raccourci de Phiby), la session en grand, les chiffres de la semaine en une
/// bande, l'activité sur 14 jours, une carte par matière et, sur le côté, aujourd'hui (prochaine séance, contrôle, notions à revoir, Phiby). Mêmes chiffres que
/// le site et le téléphone (GET /api/me/overview). Sans chiffres (serveur ancien ou injoignable), la session reste là : rien d'autre n'est bloqué. Construit
/// sans fenêtre : <see cref="UiPreview"/> peut le montrer seul. Les blocs apparaissent en cascade.
/// </summary>
internal sealed class HomeDashboard
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    private readonly Overview? _data;
    private readonly IReadOnlyList<TaughtItem> _taught;
    private readonly TextBox _seen = new();
    private readonly HomeActions _actions;
    private readonly HomeState _state;
    private readonly Func<string> _nextSessionText;
    private readonly Func<bool> _isLocked;
    private readonly Func<string> _phibyHotkey;
    private readonly List<Button> _launch = [];
    private readonly TextBox _subject = new();
    private readonly Button _start;
    private TextBlock? _countdown;
    /// <summary>Où en est la génération de la séance (en cours, prête, échouée) : visible sans ouvrir aucune fenêtre d'IA. Se met à jour à chaque <see cref="Tick"/>.</summary>
    private readonly Border _genBox = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 14, 0, 0), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 9, 12, 10) };
    private readonly TextBlock _genText = new() { FontFamily = Charte.Body, FontSize = 14, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
    private readonly StackPanel _genButtons = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
    private string _genSignature = "";
    private readonly TextBlock _dataText = new() { FontFamily = Charte.Body, FontSize = 13, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 6) };

    public HomeDashboard(Overview? data, HomeActions actions, HomeState state, Func<string> nextSessionText, Func<bool> isLocked, IReadOnlyList<TaughtItem>? taught = null, Func<string>? phibyHotkey = null)
    {
        _data = data;
        _taught = taught ?? [];
        _actions = actions;
        _state = state;
        _nextSessionText = nextSessionText;
        _isLocked = isLocked;
        _phibyHotkey = phibyHotkey ?? (() => "");
        _start = Charte.MakeButton("", ButtonKind.Reward);
    }

    /// <summary>Les boutons qui ouvrent une séance : désactivés pendant qu'un verrou est actif (comme ceux des autres pages).</summary>
    public IReadOnlyList<Button> LaunchButtons => _launch;

    public UIElement Build()
    {
        var hero = Hero();
        var week = WeekCard();
        var subjects = SubjectsCard();
        var phiby = PhibyCard();

        // Le haut, comme le canvas : la session en grand (2 x 2), la semaine, les matières, Phiby. Sur une fenêtre étroite, tout s'empile.
        var top = new Grid { Margin = new Thickness(0, 0, -16, 0) };
        top.Children.Add(hero);
        top.Children.Add(week);
        top.Children.Add(subjects);
        top.Children.Add(phiby);
        void LayoutTop(bool narrow)
        {
            top.ColumnDefinitions.Clear();
            top.RowDefinitions.Clear();
            for (var i = 0; i < (narrow ? 1 : 4); i++) top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < (narrow ? 4 : 2); i++) top.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = narrow ? 0 : 200 });
            void Put(UIElement e, int col, int row, int colSpan, int rowSpan, int narrowRow)
            {
                Grid.SetColumn(e, narrow ? 0 : col);
                Grid.SetRow(e, narrow ? narrowRow : row);
                Grid.SetColumnSpan(e, narrow ? 1 : colSpan);
                Grid.SetRowSpan(e, narrow ? 1 : rowSpan);
                ((FrameworkElement)e).Margin = new Thickness(0, 0, 16, 16);
            }
            Put(hero, 0, 0, 2, 2, 0);
            Put(week, 2, 0, 2, 1, 1);
            Put(subjects, 2, 1, 1, 1, 2);
            Put(phiby, 3, 1, 1, 1, 3);
        }
        LayoutTop(false);

        // En dessous : les chiffres de la semaine, puis « aujourd'hui » (contrôle, bilan, notions à revoir, raccourcis).
        var left = new StackPanel();
        var leftBlocks = new List<UIElement>();
        // Pendant une fête : son décor (le sapin qui se décore…), avec sa légende. Rien ne s'affiche hors fête ou si le décor est illisible.
        if (AppThemes.ActiveFestive is { } festive && DecorView.Card(festive, AppThemes.Today().Year) is { } decor) leftBlocks.Add(decor);
        if (_data is not null) leftBlocks.Add(Kpis(_data));
        else leftBlocks.Add(Note("Chiffres indisponibles", "Le serveur ne répond pas (ou n'a pas encore la dernière version). Ta séance reste disponible ci-dessus ; les chiffres reviendront tout seuls.", Charte.Ciel));
        foreach (var block in leftBlocks) left.Children.Add(block);
        var side = new StackPanel();
        var sideBlocks = Today().ToList();
        foreach (var card in sideBlocks) side.Children.Add(card);
        var lower = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        lower.Children.Add(left);
        lower.Children.Add(side);
        void LayoutLower(bool narrow)
        {
            lower.ColumnDefinitions.Clear();
            lower.RowDefinitions.Clear();
            lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
            if (!narrow) lower.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            lower.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (narrow) lower.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(left, 0); Grid.SetRow(left, 0);
            Grid.SetColumn(side, narrow ? 0 : 1); Grid.SetRow(side, narrow ? 1 : 0);
            left.Margin = new Thickness(0, 0, narrow ? 0 : 16, 0);
        }
        LayoutLower(false);
        top.SizeChanged += (_, e) => { LayoutTop(e.NewSize.Width < 900); LayoutLower(e.NewSize.Width < 900); };

        var root = new StackPanel();
        root.Children.Add(top);
        root.Children.Add(lower);
        if (AppThemes.Current.Id == "sobre")
            Motion.HomeCascade(new List<UIElement> { hero, week, subjects, phiby }.Concat(leftBlocks).Concat(sideBlocks));
        else
        {
            Motion.Cascade(new List<UIElement> { hero, week, subjects, phiby }, 70);
            Motion.Cascade(leftBlocks.Concat(sideBlocks), 60, 320);
            Motion.Breathe(_start, 0.018, 2600);
        }
        Tick();
        return root;
    }

    /// <summary>À appeler souvent (toutes les secondes ou deux) : le compte à rebours de la prochaine séance.</summary>
    public void Tick()
    {
        RefreshGeneration();
        if (_countdown is null || _data?.NextSession is not { InProgress: false } next) return;
        var left = (int)Math.Round((next.StartsAt - DateTimeOffset.Now).TotalMinutes);
        _countdown.Text = left <= 0 ? "" : left >= 90 ? $"dans {left / 60} h {left % 60:00}" : $"dans {left} min";
    }

    // ---- la session (grande carte rose) ----------------------------------------------------------------------------------

    private static readonly Color Cream = Color.FromRgb(0xFC, 0xFA, 0xF4);

    private UIElement Hero()
    {
        var by = AiRuntime.SessionProviderIfNative()?.Label.Split(' ')[0] ?? AssistantSite.Current.Label;
        var next = _data?.NextSession;
        var body = new StackPanel();

        // Légende en DM Mono : « PROCHAINE SESSION · 18 h 30 », avec le compte à rebours à droite.
        var head = new DockPanel();
        _countdown = new TextBlock { FontFamily = Charte.Mono, FontSize = 13, Foreground = Charte.FixedInkBrush, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(_countdown, Dock.Right);
        head.Children.Add(_countdown);
        if (Charte.ThemeId == "sobre")
        {
            var sessionDot = new System.Windows.Shapes.Ellipse
            {
                Width = 8, Height = 8, Fill = Charte.FixedInkBrush,
                Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center
            };
            head.Children.Add(sessionDot);
            Motion.HomeBreathe(sessionDot);
        }
        var caption = next is null
            ? "Ma séance"
            : next.InProgress ? $"Séance en cours · {next.Start}" : $"Prochaine séance · {next.Start.Replace(":", " h ")}";
        head.Children.Add(Ink(new TextBlock { Text = caption.ToUpperInvariant(), FontFamily = Charte.Mono, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis }));
        body.Children.Add(head);

        var title = Ink(Charte.Title(next is { Label.Length: > 0 } ? next.Label : "Ma séance", 34));
        title.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(title);
        var sub = next is null
            ? $"Faite par {by} : tes devoirs, tes erreurs passées, ton plan de révision."
            : $"{next.Minutes} min · {(next.InProgress ? "jusqu'à " + next.End : next.StartsAt.ToLocalTime().ToString("dddd d MMM", Fr))}";
        var subline = Ink(Charte.Body14(sub));
        subline.FontSize = 15;
        subline.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(subline);
        body.Children.Add(GenerationBox());

        // Trois barres : le temps écoulé de la session en cours (rien d'inventé quand il n'y en a pas).
        if (next is { InProgress: true })
        {
            var f = Math.Clamp((DateTimeOffset.Now - next.StartsAt).TotalSeconds / Math.Max(1, (next.EndsAt - next.StartsAt).TotalSeconds), 0, 1);
            var bars = new UniformGrid { Rows = 1, Margin = new Thickness(0, 14, 0, 0) };
            for (var i = 0; i < 3; i++)
                bars.Children.Add(new Border
                {
                    Height = 10, Margin = new Thickness(i == 0 ? 0 : 3, 0, i == 2 ? 0 : 3, 0), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(2),
                    BorderBrush = Charte.FixedInkBrush, Background = f > i / 3.0 ? Charte.FixedInkBrush : Charte.B(Cream)
                });
            body.Children.Add(bars);
        }

        // Les réglages de la session : durée, matière, ce qu'on a vu.
        body.Children.Add(Ink(Charte.Caption("Durée")).WithMargin(0, 18, 0, 0));
        var durations = new[] { 15, 25, 30 };
        var segmented = Ui.Segmented(durations.Select(m => $"{m} min").ToList(), Math.Max(0, Array.IndexOf(durations, _state.Minutes)), i => { _state.Minutes = durations[i]; RefreshStart(); }, Charte.Ciel);
        ((FrameworkElement)segmented).Margin = new Thickness(0, 6, 0, 12);
        body.Children.Add(segmented);

        Charte.StyleField(_subject);
        _subject.Text = _state.Subject;
        _subject.MaxLength = 80;
        _subject.TextChanged += (_, _) => _state.Subject = _subject.Text;
        body.Children.Add(Ink(Charte.Caption("Matière ou thème (facultatif)")));
        _subject.Margin = new Thickness(0, 4, 0, 10);
        body.Children.Add(_subject);

        // « Ce qu'on a vu aujourd'hui » : pré-rempli avec le cahier de texte de tes profs (GET /api/me/taught), corrigeable ; l'assistant en tire les bons passages du cours.
        Charte.StyleField(_seen);
        _seen.MaxLength = 400;
        _seen.TextWrapping = TextWrapping.Wrap; // le cahier de texte pré-rempli était coupé sur une seule ligne
        _seen.MaxHeight = 120;
        if (string.IsNullOrEmpty(_state.Seen) && !_state.SeenEdited && _taught.Count > 0) _state.Seen = TaughtItem.Prefill(_taught);
        _seen.Text = _state.Seen;
        _seen.TextChanged += (_, _) => { _state.Seen = _seen.Text; if (_seen.IsKeyboardFocusWithin) _state.SeenEdited = true; };
        body.Children.Add(Ink(Charte.Caption("Ce qu'on a vu aujourd'hui (facultatif)")));
        _seen.Margin = new Thickness(0, 4, 0, 0);
        body.Children.Add(_seen);
        body.Children.Add(Ui.Hint(_taught.Count > 0 && !_state.SeenEdited
            ? "Pré-rempli avec le cahier de texte de tes profs : corrige si besoin."
            : "Ex. « Maths : le discriminant ; SVT : les enzymes ».", 5));
        Ink((TextBlock)body.Children[^1]).FontSize = 12;

        _start.FontSize = 18;
        _start.Padding = new Thickness(30, 12, 30, 13);
        _start.Click += (_, _) => { if (!_isLocked()) _actions.StartSession(_state.Minutes, string.IsNullOrWhiteSpace(_subject.Text) ? null : _subject.Text.Trim(), string.IsNullOrWhiteSpace(_seen.Text) ? null : _seen.Text.Trim()); };
        _launch.Add(_start);
        // UNE action principale, en grand ; les autres façons de réviser en dessous, plus petites (avant : quatre gros boutons de même poids).
        _start.Margin = new Thickness(0, 18, 0, 0);
        _start.HorizontalAlignment = HorizontalAlignment.Left;
        System.Windows.Automation.AutomationProperties.SetHelpText(_start, "Nemo prépare la séance avec ton assistant, sans verrou.");
        body.Children.Add(_start);
        body.Children.Add(Ink(Charte.Caption("Ou bien")).WithMargin(0, 16, 0, 0));
        var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var due = _data?.Due ?? 0;
        row.Children.Add(Secondary(due > 0 ? $"Revoir aujourd'hui ({due})" : "Revoir aujourd'hui", _actions.ReviewToday));
        row.Children.Add(Secondary("Approfondir", _actions.DeepDive));
        row.Children.Add(Secondary("Discuter avec l'assistant", _actions.OpenAssistant));
        if (_actions.OpenJacob is { } openJacobRow) row.Children.Add(Secondary("Mes devoirs · Jacob", openJacobRow)); // même entrée que le bouton de la carte Phiby, mais au premier plan
        body.Children.Add(row);
        RefreshStart();
        return Charte.Card3(body, padding: 26, fill: Charte.Rose);
    }

    private Button Secondary(string text, Action onClick)
    {
        var button = Ui.Small(text);
        button.Margin = new Thickness(0, 0, 8, 8);
        button.Click += (_, _) => { if (!_isLocked()) onClick(); };
        _launch.Add(button);
        return button;
    }

    // ---- l'état de la génération (sans fenêtre d'IA) ------------------------------------------------------------------

    private UIElement GenerationBox()
    {
        var content = new StackPanel();
        content.Children.Add(_dataText);
        content.Children.Add(_genText);
        content.Children.Add(_genButtons);
        _genBox.Child = content;
        _genBox.Background = Charte.B(Cream);
        _genBox.BorderBrush = Charte.FixedInkBrush;
        _genText.Foreground = Charte.FixedInkBrush;
        RefreshGeneration();
        return _genBox;
    }

    /// <summary>La ligne « Séance en préparation : lecture de tes cours… (OpenAI · 1 min 12) » / « Ta séance est prête » / l'échec en français, avec les boutons qui conviennent.</summary>
    private void RefreshGeneration()
    {
        var run = GenerationStatusHub.Shared.Current;
        // Une seule ligne sur l'état des données, dans le même cadre : « Devoirs lus il y a 2 h » ou « Reconnecte EcoleDirecte » ; rien si tout va bien.
        var dataLine = _actions.DataLine?.Invoke();
        _dataText.Text = dataLine ?? "";
        _dataText.Foreground = Charte.FixedInkBrush;
        _dataText.Visibility = dataLine is null ? Visibility.Collapsed : Visibility.Visible;
        _genText.Visibility = run is null ? Visibility.Collapsed : Visibility.Visible;
        if (run is null)
        {
            _genBox.Visibility = dataLine is null ? Visibility.Collapsed : Visibility.Visible;
            _genButtons.Visibility = Visibility.Collapsed;
            _genSignature = "";
            return;
        }
        var symbol = run.Stage switch { GenerationStage.Ready => "✓ ", GenerationStage.Failed => "✗ ", _ => "● " };
        _genText.Text = symbol + GenerationStatusHub.Line(run, DateTimeOffset.Now);
        _genBox.Visibility = Visibility.Visible;
        var signature = $"{run.Id}|{run.Stage}|{run.Url}|{run.Failure?.Kind}";
        if (signature == _genSignature) return;
        _genSignature = signature;
        _genButtons.Children.Clear();
        void Add(string label, Action onClick, ButtonKind kind)
        {
            var button = Ui.Small(label, kind);
            button.Margin = new Thickness(0, 0, 8, 0);
            button.Click += (_, _) => { if (!_isLocked()) onClick(); };
            _genButtons.Children.Add(button);
        }
        switch (run.Stage)
        {
            case GenerationStage.Ready when run.Url is { Length: > 0 } url && _actions.OpenGenerated is { } open:
                Add("Ouvrir ma séance", () => open(url), ButtonKind.Primary);
                break;
            case GenerationStage.Failed:
                if (run.Failure?.Remedy == "ia") Add("Régler mon IA", () => _actions.OpenSettings("ia"), ButtonKind.Primary);
                if (run.Failure?.Remedy == "profil") Add("Me reconnecter", () => _actions.OpenSettings("profil"), ButtonKind.Primary);
                if (_actions.RetryGeneration is { } retry) Add("Réessayer", retry, run.Failure?.Remedy == "reessayer" ? ButtonKind.Primary : ButtonKind.Secondary);
                break;
        }
        _genButtons.Visibility = _genButtons.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshStart() => _start.Content = $"Commencer ma séance · {_state.Minutes} min";

    // ---- chiffres de la semaine ------------------------------------------------------------------------------------

    private UIElement Kpis(Overview o)
    {
        var w = o.Week;
        var has = w.Exercises > 0;
        var delta = w.Rate is { } r && w.PreviousRate is { } p ? (int)Math.Round((r - p) * 100) : (int?)null;
        var deltaText = !has ? "Termine un exercice pour la voir." : delta is null ? "sur 7 jours glissants" : delta >= 3 ? $"+{delta} pts vs semaine d'avant" : delta <= -3 ? $"{delta} pts vs semaine d'avant" : "stable vs semaine d'avant";
        var grade = w.Grade20 is { } g ? g.ToString("0.#", Fr) : "–";

        var dots = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var day in o.Activity.TakeLast(7))
            dots.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 11, Height = 11, Margin = new Thickness(0, 0, 5, 0), Stroke = Charte.LineBrush, StrokeThickness = 2,
                Fill = day.Count > 0 ? Charte.ActionBrush : Brushes.Transparent // jour actif : plein à l'accent (le neutre les laissait toujours vides)
            });

        // Un seul bloc : quatre repères en 2 x 2 séparés par un trait fin, une pastille de couleur chacun (au lieu de quatre gros blocs saturés).
        var strip = new Grid();
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        strip.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        strip.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        UIElement Stat(int column, Color color, string caption, UIElement value, string main, string? small, UIElement? extra = null, Action? onClick = null)
        {
            var box = new StackPanel { Margin = new Thickness(column % 2 == 0 ? 0 : 18, column < 2 ? 0 : 14, 8, column < 2 ? 14 : 0) };
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            // Plus de pastille de légende : toutes de la même couleur neutre, elles ne disaient plus rien.
            head.Children.Add(Charte.Caption(caption));
            box.Children.Add(head);
            // Une grille (valeur | texte) : le texte passe à la ligne dans la place qui reste au lieu d'être rogné.
            var line = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.Children.Add(value);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            Grid.SetColumn(texts, 1);
            texts.Children.Add(new TextBlock { Text = main, FontFamily = Charte.Body, FontSize = 17, FontWeight = FontWeights.ExtraBold, Foreground = Charte.InkBrush, TextWrapping = TextWrapping.Wrap });
            if (small is not null) texts.Children.Add(Ui.Hint(small, 0));
            line.Children.Add(texts);
            ((TextBlock)texts.Children[0]).FontSize = 16;
            box.Children.Add(line);
            if (extra is not null) box.Children.Add(extra);
            if (onClick is not null) box.Activatable(onClick, caption);
            Grid.SetColumn(box, column % 2);
            Grid.SetRow(box, column / 2);
            if (column % 2 == 1) strip.Children.Add(new Border { Width = 1, Background = new SolidColorBrush(Color.FromArgb(70, 128, 128, 128)), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 4) }.WithCell(column % 2, column / 2));
            if (column == 2) strip.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(70, 128, 128, 128)), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 0, 0) }.WithCell(0, 1, 2));
            return box;
        }

        strip.Children.Add(Stat(0, Charte.Ciel, "Note", new RingMark(has ? w.Rate : null, 58, 8, has ? grade : "–", animateHome: true), has ? $"≈ {grade} / 20" : "Pas encore de note", deltaText, onClick: () => _actions.OpenSite("bilan")));
        // La série du jeu (avec ses repos) : le même chiffre que l'accueil du site, la pastille et /jalons ; « jours d'affilée » (le mot « série » est réservé au jeu de questions).
        strip.Children.Add(Stat(1, Charte.Corail, "Jours d'affilée", Big(o.StreakDays), o.StreakDays == 1 ? "1 jour" : $"{o.StreakDays} jours", o.Rest > 0 ? $"{o.Rest} repos sur 2 cette semaine" : "Aucun repos utilisé cette semaine", dots));
        strip.Children.Add(Stat(2, Charte.Vert, "Exercices", Big(w.Exercises), "cette semaine", $"{w.ActiveDays} jour{(w.ActiveDays > 1 ? "s" : "")} sur 7"));
        strip.Children.Add(Stat(3, Charte.Jaune, "Questions", Big(w.Answered), "répondues", has && w.Rate is { } rate ? $"{Math.Round(rate * 100)} % de réussite" : "—"));
        var card = Charte.Card3(strip, padding: 18);
        card.Margin = new Thickness(0, 0, 0, 20);
        return card;
    }

    private static TextBlock Big(int value)
    {
        var text = new TextBlock
        {
            Text = value.ToString(CultureInfo.InvariantCulture), FontFamily = Charte.Display, FontSize = 42, Foreground = Charte.InkBrush,
            VerticalAlignment = VerticalAlignment.Center, MinWidth = 44, TextAlignment = TextAlignment.Center
        };
        Motion.HomeCounter(text, value);
        return text;
    }

    // ---- la semaine (barres par jour) --------------------------------------------------------------------------------

    private UIElement WeekCard()
    {
        var box = new Grid();
        box.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        box.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 90 });
        box.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new DockPanel();
        var summary = _data is { } d && d.Week.Exercises > 0
            ? $"{d.Week.Exercises} exercice{(d.Week.Exercises > 1 ? "s" : "")} · {d.Week.ActiveDays} jour{(d.Week.ActiveDays > 1 ? "s" : "")} actif{(d.Week.ActiveDays > 1 ? "s" : "")}"
            : _data is null ? "chiffres indisponibles" : "pas encore d'exercice";
        var meta = Charte.Body14(summary, muted: true);
        meta.FontSize = 13;
        meta.VerticalAlignment = VerticalAlignment.Bottom;
        DockPanel.SetDock(meta, Dock.Right);
        head.Children.Add(meta);
        head.Children.Add(Charte.Title("Cette semaine", 17));
        box.Children.Add(head);

        // Lundi à dimanche : un jour avec des exercices = barre pleine (jaune pour aujourd'hui), sinon pointillés (jour sans exercice ou à venir).
        var today = DateTime.Today;
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var counts = new Dictionary<DateTime, int>();
        foreach (var a in _data?.Activity ?? [])
            if (DateTime.TryParse(a.Date, Fr, DateTimeStyles.None, out var day)) counts[day.Date] = a.Count;
        var max = Math.Max(1, Enumerable.Range(0, 7).Select(i => counts.GetValueOrDefault(monday.AddDays(i))).Max());
        var bars = new Grid { Margin = new Thickness(0, 10, 0, 6) };
        var labels = new Grid();
        string[] letters = ["L", "M", "M", "J", "V", "S", "D"];
        for (var i = 0; i < 7; i++)
        {
            bars.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            labels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var date = monday.AddDays(i);
            var count = counts.GetValueOrDefault(date);
            var isToday = date == today;
            var on = count > 0 && date <= today;
            var frac = on ? Math.Clamp(0.2 + 0.8 * count / max, 0.1, 1.0) : 0.1; // borné : à 1,0000000000000002 la ligne du haut devenait négative et l'accueil plantait
            var cell = new Grid { Margin = new Thickness(i == 0 ? 0 : 6, 0, i == 6 ? 0 : 6, 0) };
            cell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Math.Max(0, 1 - frac), GridUnitType.Star) });
            cell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(frac, GridUnitType.Star) });
            FrameworkElement bar = on
                ? new Border
                {
                    Background = Charte.B(Charte.IsSobre ? (isToday ? Charte.Action : Color.FromArgb(150, Charte.Action.R, Charte.Action.G, Charte.Action.B)) : (isToday ? Charte.Jaune : Charte.Ciel)), BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8),
                    ToolTip = $"{date.ToString("dddd d MMMM", Fr)} : {count} exercice{(count > 1 ? "s" : "")}", Cursor = Cursors.Hand
                }
                : new System.Windows.Shapes.Rectangle
                {
                    Stroke = Charte.MutedBrush, StrokeThickness = 2, StrokeDashArray = [3, 2], RadiusX = 8, RadiusY = 8, Fill = Brushes.Transparent,
                    ToolTip = date > today ? date.ToString("dddd d MMMM", Fr) : $"{date.ToString("dddd d MMMM", Fr)} : aucun exercice"
                };
            if (on) bar.MouseLeftButtonUp += (_, _) => _actions.OpenSite("");
            if (on) Motion.HomeGrow(bar, vertical: true);
            Grid.SetRow(bar, 1);
            cell.Children.Add(bar);
            bars.Children.Add(cell.WithColumn(i));
            labels.Children.Add(new TextBlock
            {
                Text = letters[i], FontFamily = Charte.Body, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center,
                FontWeight = isToday ? FontWeights.ExtraBold : FontWeights.Normal, Foreground = isToday ? Charte.InkBrush : Charte.MutedBrush
            }.WithColumn(i));
        }
        Grid.SetRow(bars, 1);
        Grid.SetRow(labels, 2);
        box.Children.Add(bars);
        box.Children.Add(labels);
        return Charte.Card3(box, padding: 18);
    }

    // ---- les matières (barres de progression colorées) ---------------------------------------------------------------

    private UIElement SubjectsCard()
    {
        var box = new StackPanel();
        box.Children.Add(Charte.Title("Matières", 17));
        if (_data is not { Subjects.Count: > 0 })
        {
            box.Children.Add(Ui.Hint(_data is null ? "Les matières reviendront avec les chiffres." : "Ta première séance remplira cette carte.", 10));
            return Charte.Card3(box, padding: 18);
        }
        var rows = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var s in _data.Subjects.Take(5)) rows.Children.Add(SubjectRow(s));
        box.Children.Add(rows);
        return Charte.Card3(box, padding: 18);
    }

    private static string TrendText(string trend) => trend switch
    {
        "up" => "↗ en progrès", "down" => "↘ à reprendre", "flat" => "→ stable", "new" => "• nouveau", _ => "pas encore commencé"
    };

    private static string Ago(string? iso)
    {
        if (!DateTimeOffset.TryParse(iso, out var at)) return "";
        var days = (int)Math.Floor((DateTimeOffset.Now - at).TotalDays);
        return days <= 0 ? "aujourd'hui" : days == 1 ? "hier" : $"il y a {days} j";
    }

    /// <summary>Une matière : son nom, une barre à sa couleur (le dernier score), un clic la choisit pour la prochaine session.</summary>
    private UIElement SubjectRow(SubjectCard s)
    {
        // Les anciennes couleurs de la palette sont devenues un neutre (une seule apparence) : une barre neutre sur une carte neutre ne montrait
        // plus rien. La barre prend la couleur d'accent, ou la teinte de la matière en thème Sobre.
        var sobre = Charte.ThemeId == "sobre";
        var tint = sobre ? SubjectTints.ForSubject(s.Subject, Charte.IsDark) : null;
        var accent = tint is null ? Charte.Action : Charte.From(tint.Dot);
        var line = new Grid { Margin = new Thickness(0, 0, 0, 9), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.Children.Add(new TextBlock { Text = s.Subject, FontFamily = Charte.Body, FontSize = 13, Foreground = Charte.InkBrush, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        if (tint is not null && line.Children[0] is TextBlock label)
        {
            label.Foreground = Charte.B(Charte.From(tint.Ink));
            label.Background = Charte.B(Charte.From(tint.Background));
        }
        var fill = new Border { Background = Charte.B(accent), CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left };
        var frame = new Border { Height = 10, BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(6), Child = new Grid { Children = { fill } } };
        var ratio = s.Latest is { } latest ? Math.Clamp(latest, 0, 1) : 0;
        frame.SizeChanged += (_, e) => fill.Width = Math.Max(0, (e.NewSize.Width - 4) * ratio);
        Motion.HomeGrow(fill);
        Grid.SetColumn(frame, 1);
        line.Children.Add(frame);
        line.ToolTip = s.Sessions > 0 ? $"{s.Subject} : {Math.Round(ratio * 100)} % · {s.Sessions} résultat{(s.Sessions > 1 ? "s" : "")} · {Ago(s.LastAt)} · {TrendText(s.Trend)}" : $"{s.Subject} : pas encore d'exercice";
        line.MouseEnter += (_, _) => line.Background = new SolidColorBrush(Color.FromArgb(30, 128, 128, 128));
        line.MouseLeave += (_, _) => line.Background = Brushes.Transparent;
        line.Activatable(() => { _subject.Text = s.Subject; _state.Subject = s.Subject; _subject.Focus(); _subject.CaretIndex = _subject.Text.Length; _start.BringIntoView(); }, $"Réviser {s.Subject}", radius: 6);
        return line;
    }

    // ---- demander à Phiby (carte bleue) ---------------------------------------------------------------------------------

    /// <summary>« Demander à Phiby » : une question tapée ici ouvre le panneau et la lui pose tout de suite.</summary>
    private UIElement PhibyCard()
    {
        var box = new Grid();
        box.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        box.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        box.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        box.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        box.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        box.Children.Add(Ink(Charte.Title("Demander à Phiby", 17)));
        var label = Ink(Charte.Body14("Une question sur ton cours ?"));
        label.FontSize = 12;
        label.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(label, 1);
        box.Children.Add(label);
        var field = new TextBox { MaxLength = 600, Margin = new Thickness(0, 6, 0, 0), AcceptsReturn = false, ToolTip = "Entrée : ouvre Phiby et pose la question" };
        Charte.StyleField(field);
        void Ask()
        {
            if (string.IsNullOrWhiteSpace(field.Text)) { _actions.OpenPhiby(); return; }
            var question = field.Text.Trim();
            field.Clear();
            _actions.AskPhiby(question);
        }
        field.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Ask(); } };
        Grid.SetRow(field, 2);
        box.Children.Add(field);
        // « Devoirs » : Jacob, le mode Devoirs de Phiby (liste EcoleDirecte, aide par paliers, relecture).
        if (_actions.OpenJacob is { } openJacob)
        {
            var homework = Charte.MakeButton("Devoirs · Jacob", ButtonKind.Secondary);
            homework.HorizontalAlignment = HorizontalAlignment.Left;
            homework.VerticalAlignment = VerticalAlignment.Top;
            homework.Margin = new Thickness(0, 12, 0, 0);
            homework.ToolTip = "Ouvre Jacob : ta liste de devoirs EcoleDirecte, un plan, de l'aide par paliers et une relecture quand tu as fini";
            homework.Click += (_, _) => openJacob();
            Grid.SetRow(homework, 3);
            box.Children.Add(homework);
        }
        var hotkey = _phibyHotkey();
        var hint = Ink(new TextBlock { Text = hotkey.Length > 0 ? hotkey : "Entrée pour demander", FontFamily = Charte.Mono, FontSize = 12, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 10, 0, 0) });
        Grid.SetRow(hint, 4);
        box.Children.Add(hint);
        return Charte.Card3(box, padding: 18, fill: Charte.Ciel);
    }

    // ---- aujourd'hui (colonne de droite) ---------------------------------------------------------------------------------

    private IEnumerable<UIElement> Today()
    {
        var cards = new List<UIElement>();
        if (UpdateState.Status == UpdateStatus.Update)
            cards.Add(Note("Une mise à jour est prête", "Une version plus récente de Nemo PC existe. Elle se télécharge, est vérifiée et s'installe toute seule ; tes réglages restent.", Charte.Jaune, UpdateButton()));
        else if (UpdateState.Status == UpdateStatus.Required)
            cards.Add(Note("Mise à jour nécessaire", "Cette version est trop ancienne : certaines fonctions du site ne marchent plus avec elle. Un clic suffit pour installer la nouvelle.", Charte.Rose, UpdateButton()));

        // Prochain contrôle
        var exam = new StackPanel();
        exam.Children.Add(SideCaption("Prochain contrôle", Charte.Jaune));
        if (_data?.NextExam is { } e)
        {
            exam.Children.Add(new TextBlock { Text = $"{e.Subject} — {e.Label}", FontFamily = Charte.Body, FontSize = 17, FontWeight = FontWeights.ExtraBold, Foreground = Charte.InkBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            exam.Children.Add(Charte.Body14(e.TodaySession ? "Une séance du plan t'attend aujourd'hui." : "Ton plan est prêt.", muted: true));
            var progress = Math.Clamp(1 - e.DaysLeft / 14.0, 0.06, 1);
            var fill = new Border { Background = Charte.B(Charte.IsSobre ? Charte.Action : Charte.Jaune), CornerRadius = new CornerRadius(5) };
            var frame = new Border { BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(5), Child = new Grid { Children = { fill } } };
            fill.HorizontalAlignment = HorizontalAlignment.Left;
            frame.SizeChanged += (_, args) => fill.Width = Math.Max(0, (args.NewSize.Width - 4) * progress);
            exam.Children.Add(new Border { Margin = new Thickness(0, 8, 0, 0), Height = 10, Child = frame });
        }
        else
        {
            exam.Children.Add(new TextBlock { Text = "Déclarer un contrôle", FontFamily = Charte.Body, FontSize = 17, FontWeight = FontWeights.ExtraBold, Foreground = Charte.InkBrush, Margin = new Thickness(0, 4, 0, 0) });
            exam.Children.Add(Charte.Body14("On te prépare un petit plan.", muted: true));
        }
        cards.Add(Side(exam, null, () => _actions.OpenSite("controles")));

        if (_data is { } d)
        {
            // Bilan de la semaine
            var bilan = new StackPanel();
            bilan.Children.Add(SideCaption("Ma semaine", Charte.Corail));
            var headline = d.Week.Fragile is { } frag ? $"À consolider : {frag}" : d.Week.Best is { } best ? $"Point fort : {best}" : "Voir mon bilan";
            bilan.Children.Add(new TextBlock { Text = headline, FontFamily = Charte.Body, FontSize = 17, FontWeight = FontWeights.ExtraBold, Foreground = Charte.InkBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            bilan.Children.Add(Charte.Body14(d.Week.Exercises > 0 ? $"{d.Week.Exercises} exercice{(d.Week.Exercises > 1 ? "s" : "")} · {d.Week.ActiveDays} jour{(d.Week.ActiveDays > 1 ? "s" : "")} actif{(d.Week.ActiveDays > 1 ? "s" : "")}" : "Ce qui a avancé, ce qu'il reste à consolider.", muted: true));
            cards.Add(Side(bilan, null, () => _actions.OpenSite("bilan")));

            if (d.Due > 0)
            {
                var due = new StackPanel();
                due.Children.Add(SideCaption("Notions à revoir", Charte.Vert));
                due.Children.Add(new TextBlock { Text = d.Due == 1 ? "1 notion aujourd'hui" : $"{d.Due} notions aujourd'hui", FontFamily = Charte.Body, FontSize = 17, FontWeight = FontWeights.ExtraBold, Foreground = Charte.InkBrush, Margin = new Thickness(0, 4, 0, 0) });
                var review = Charte.MakeButton("Revoir maintenant");
                review.Margin = new Thickness(0, 10, 0, 0);
                review.HorizontalAlignment = HorizontalAlignment.Left;
                review.Click += (_, _) => { if (!_isLocked()) _actions.ReviewToday(); };
                _launch.Add(review);
                due.Children.Add(review);
                cards.Add(Side(due, null, null));
            }
        }

        // Raccourcis : une liste sobre, pas quatre gros boutons.
        var shortcuts = new StackPanel();
        shortcuts.Children.Add(Charte.Title("Raccourcis", 18));
        void Link(string label, Action onClick, bool launch = false)
        {
            var row = new Border { Padding = new Thickness(2, 7, 2, 7), Cursor = Cursors.Hand, Background = Brushes.Transparent, BorderBrush = new SolidColorBrush(Color.FromArgb(50, 128, 128, 128)), BorderThickness = new Thickness(0, 0, 0, 1) };
            var line = new DockPanel();
            var arrow = new TextBlock { Text = "→", FontFamily = Charte.Body, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Charte.ActionBrush };
            DockPanel.SetDock(arrow, Dock.Right);
            line.Children.Add(arrow);
            line.Children.Add(new TextBlock { Text = label, FontFamily = Charte.Body, FontSize = 14.5, FontWeight = FontWeights.Bold, Foreground = Charte.InkBrush });
            row.Child = line;
            row.MouseEnter += (_, _) => row.Background = new SolidColorBrush(Color.FromArgb(34, 128, 128, 128));
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            row.Activatable(() => { if (!launch || !_isLocked()) onClick(); }, label, radius: 4);
            shortcuts.Children.Add(row);
        }
        Link("Reprendre le dernier exercice", _actions.LastExercise, launch: true);
        Link("Mes contrôles", () => _actions.OpenSite("controles"));
        Link("Mon bilan", () => _actions.OpenSite("bilan"));
        Link("Mes exercices (site)", () => _actions.OpenSite(""));
        var shortcutCard = Charte.Card3(shortcuts, padding: 16);
        shortcutCard.Margin = new Thickness(0, 0, 8, 18);
        cards.Add(shortcutCard);
        return cards;
    }

    private static UIElement SideCaption(string text, Color dot)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = Charte.B(dot), Stroke = Charte.LineBrush, StrokeThickness = 2, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(Charte.Caption(text));
        return row;
    }

    private UIElement Side(UIElement content, Color? fill, Action? onClick)
    {
        var card = Charte.Card3(content, padding: 16, fill: fill);
        card.Margin = new Thickness(0, 0, 8, 14);
        if (onClick is not null) Clickable(card, onClick);
        return card;
    }

    // ---- petits outils ---------------------------------------------------------------------------------------------

    private Button UpdateButton()
    {
        var button = Charte.MakeButton("Installer", ButtonKind.Primary);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(0, 10, 0, 0);
        button.Click += (_, _) => _actions.UpdateNow?.Invoke();
        return button;
    }

    private UIElement Note(string title, string description, Color fill, UIElement? extra = null)
    {
        var box = new StackPanel();
        box.Children.Add(Ink(Charte.Title(title, 18)));
        var copy = Ink(Charte.Body14(description));
        copy.Margin = new Thickness(0, 6, 0, 0);
        box.Children.Add(copy);
        if (extra is not null) box.Children.Add(extra);
        var card = Charte.Card3(box, padding: 16, fill: fill);
        card.Margin = new Thickness(0, 0, 8, 14);
        return card;
    }

    private static TextBlock Ink(TextBlock text)
    {
        text.Foreground = Charte.FixedInkBrush;
        return text;
    }

    private static void Clickable(FrameworkElement element, Action onClick)
    {
        Motion.HoverLift(element, 2);
        element.Activatable(onClick, radius: Charte.Radius);
    }
}

internal static class UiExtensions
{
    /// <summary>Pose une marge et rend l'élément (pour l'écrire dans une ligne).</summary>
    public static T WithMargin<T>(this T element, double left, double top, double right, double bottom) where T : FrameworkElement
    {
        element.Margin = new Thickness(left, top, right, bottom);
        return element;
    }

    /// <summary>Pose l'élément dans une colonne de grille (pour écrire une ligne de séparateurs sans variable intermédiaire).</summary>
    public static T WithColumn<T>(this T element, int column) where T : UIElement
    {
        Grid.SetColumn(element, column);
        return element;
    }

    /// <summary>Pose l'élément dans une cellule de grille (colonne, ligne, étendue en colonnes).</summary>
    public static T WithCell<T>(this T element, int column, int row, int columnSpan = 1) where T : UIElement
    {
        Grid.SetColumn(element, column);
        Grid.SetRow(element, row);
        Grid.SetColumnSpan(element, columnSpan);
        return element;
    }
}
