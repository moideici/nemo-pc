using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NemoPc.Core.Ai;
using NemoPc.Core.Api;
using NemoPc.Core.Assistants;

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
    Action OpenPhiby, Action<string> OpenSettings, Action<string> AskPhiby, Action? UpdateNow = null);

/// <summary>
/// L'accueil « Mon espace » : un bandeau de bienvenue (avec l'état de l'IA et le raccourci de Phiby), la session en grand, les chiffres de la semaine en une
/// bande, l'activité sur 14 jours, une carte par matière et, sur le côté, aujourd'hui (prochaine séance, contrôle, notions à revoir, Phiby). Mêmes chiffres que
/// le site et le téléphone (GET /api/me/overview). Sans chiffres (serveur ancien ou injoignable), la session reste là : rien d'autre n'est bloqué. Construit
/// sans fenêtre : <see cref="UiPreview"/> peut le montrer seul. Les blocs apparaissent en cascade.
/// </summary>
internal sealed class HomeDashboard
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
    // Même ordre que le site (ciel, rose, vert, jaune, corail) : une matière garde sa couleur partout.
    private static readonly Color[] Accents = [Charte.Ciel, Charte.Rose, Charte.Vert, Charte.Jaune, Charte.Corail];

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
        var header = Header();
        var hero = Hero();

        // À droite de la session : les chiffres de la semaine et l'activité.
        var right = new StackPanel();
        var rightBlocks = new List<UIElement>();
        if (_data is not null) { rightBlocks.Add(Kpis(_data)); rightBlocks.Add(Activity(_data)); }
        else rightBlocks.Add(Note("Chiffres indisponibles", "Le serveur ne répond pas (ou n'a pas encore la dernière version). Ta session reste disponible ci-contre ; les chiffres reviendront tout seuls.", Charte.Ciel));
        foreach (var block in rightBlocks) right.Children.Add(block);

        // En dessous : les matières à gauche, Phiby et « aujourd'hui » à droite.
        var subjects = _data is { Subjects.Count: > 0 } ? Subjects(_data) : new StackPanel();
        var side = new StackPanel();
        var sideBlocks = new List<UIElement> { AskPhibyTile() };
        sideBlocks.AddRange(Today());
        foreach (var card in sideBlocks) side.Children.Add(card);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star), MinWidth = 320 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });
        for (var i = 0; i < 4; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(hero);
        grid.Children.Add(right);
        grid.Children.Add(subjects);
        grid.Children.Add(side);
        void Layout(bool narrow)
        {
            // Deux colonnes sur une grande fenêtre ; une seule, les tuiles l'une sous l'autre, quand elle est étroite.
            grid.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            grid.ColumnDefinitions[1].MinWidth = narrow ? 0 : 300;
            void Put(UIElement element, int column, int row)
            {
                Grid.SetColumn(element, narrow ? 0 : column);
                Grid.SetRow(element, narrow ? row * 2 + column : row);
                Grid.SetColumnSpan(element, narrow ? 2 : 1);
                ((FrameworkElement)element).Margin = new Thickness(0, 0, narrow || column == 1 ? 0 : 22, 20);
            }
            if (narrow) while (grid.RowDefinitions.Count < 4) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Put(hero, 0, 0);
            Put(right, 1, 0);
            Put(subjects, 0, 1);
            Put(side, 1, 1);
        }
        Layout(false);
        grid.SizeChanged += (_, e) => Layout(e.NewSize.Width < 860);

        var root = new StackPanel();
        root.Children.Add(header);
        root.Children.Add(grid);
        // Les tuiles montent l'une après l'autre : la session d'abord, puis la colonne de droite, puis le bas.
        var cascade = new List<UIElement> { header, hero };
        cascade.AddRange(rightBlocks);
        Motion.Cascade(cascade, 70);
        Motion.Cascade(sideBlocks, 70, 360);
        Motion.Breathe(_start, 0.018, 2600);
        Tick();
        return root;
    }

    /// <summary>À appeler souvent (toutes les secondes ou deux) : le compte à rebours de la prochaine séance.</summary>
    public void Tick()
    {
        if (_countdown is null || _data?.NextSession is not { InProgress: false } next) return;
        var left = (int)Math.Round((next.StartsAt - DateTimeOffset.Now).TotalMinutes);
        _countdown.Text = left <= 0 ? "" : left >= 90 ? $"dans {left / 60} h {left % 60:00}" : $"dans {left} min";
    }

    // ---- bandeau --------------------------------------------------------------------------------------------------

    private UIElement Header()
    {
        var name = _data?.Name is { Length: > 0 } n ? " " + n : "";
        var line = _data switch
        {
            null => "Une petite session suffit pour démarrer.",
            { Due: > 0 } d => $"{d.Due} notion{(d.Due > 1 ? "s" : "")} à revoir aujourd'hui.",
            { StreakDays: >= 2 } d => $"{d.StreakDays} jours d'affilée : on continue.",
            { Week.Exercises: > 0 } d => $"{d.Week.Exercises} exercice{(d.Week.Exercises > 1 ? "s" : "")} cette semaine.",
            _ => "Une petite session suffit pour démarrer."
        };
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 20) };
        panel.Children.Add(Charte.Caption(DateTime.Now.ToString("dddd d MMMM", Fr)));
        var hello = Charte.Title(Overview.Greeting(DateTime.Now.Hour) + name, 36);
        hello.Margin = new Thickness(0, 2, 0, 0);
        panel.Children.Add(hello);
        var sub = Charte.Body14(line, muted: true);
        sub.FontSize = 16;
        sub.Margin = new Thickness(0, 2, 0, 12);
        panel.Children.Add(sub);

        // Deux pastilles cliquables : qui construit mes sessions, et le raccourci de Phiby.
        var chips = new WrapPanel();
        var provider = AiRuntime.SessionProviderIfNative();
        chips.Children.Add(Chip(provider is null ? $"Sessions : site {AssistantSite.Current.Label}" : $"Sessions : {provider.Label.Split(' ')[0]}", provider is null ? Charte.Ciel : Charte.Vert, () => _actions.OpenSettings("ia")));
        var hotkey = _phibyHotkey();
        chips.Children.Add(Chip(hotkey.Length > 0 ? $"Phiby · {hotkey}" : "Phiby", Charte.Rose, _actions.OpenPhiby));
        panel.Children.Add(chips);
        return panel;
    }

    private static Border Chip(string text, Color fill, Action onClick)
    {
        var chip = Ui.Tag(text, fill, 13);
        chip.Padding = new Thickness(12, 3, 12, 4);
        chip.Margin = new Thickness(0, 0, 8, 6);
        chip.Cursor = Cursors.Hand;
        Motion.HoverLift(chip, 2);
        chip.MouseLeftButtonUp += (_, _) => onClick();
        return chip;
    }

    // ---- la session de l'assistant ------------------------------------------------------------------------------------

    private UIElement Hero()
    {
        var by = AiRuntime.SessionProviderIfNative()?.Label.Split(' ')[0] ?? AssistantSite.Current.Label;

        // Bandeau jaune : le titre et ce qui va la construire.
        var band = new StackPanel { Margin = new Thickness(0) };
        band.Children.Add(Ink(Charte.Title("Ma session", 28)));
        var line = Ink(Charte.Body14($"Faite par {by} : tes devoirs, tes erreurs passées, ton plan de révision."));
        line.Margin = new Thickness(0, 4, 0, 0);
        band.Children.Add(line);
        var top = new Border { Padding = new Thickness(22, 20, 22, 4), Child = band };

        var body = new StackPanel { Margin = new Thickness(22, 16, 22, 18) };
        body.Children.Add(Ink(Charte.Caption("Durée")));
        var durations = new[] { 15, 25, 40, 60, 90 };
        var segmented = Ui.Segmented(durations.Select(m => $"{m} min").ToList(), Math.Max(0, Array.IndexOf(durations, _state.Minutes)), i => { _state.Minutes = durations[i]; RefreshStart(); }, Charte.Ciel);
        ((FrameworkElement)segmented).Margin = new Thickness(0, 6, 0, 14);
        body.Children.Add(segmented);

        Charte.StyleField(_subject);
        _subject.Text = _state.Subject;
        _subject.MaxLength = 80;
        _subject.TextChanged += (_, _) => _state.Subject = _subject.Text;
        body.Children.Add(Ink(Charte.Caption("Matière ou thème (facultatif)")));
        _subject.Margin = new Thickness(0, 4, 0, 12);
        body.Children.Add(_subject);

        // « Ce qu'on a vu aujourd'hui » : pré-rempli avec le cahier de texte de tes profs (GET /api/me/taught), corrigeable ; l'assistant en tire les bons passages du cours.
        Charte.StyleField(_seen);
        _seen.MaxLength = 400;
        if (string.IsNullOrEmpty(_state.Seen) && !_state.SeenEdited && _taught.Count > 0) _state.Seen = TaughtItem.Prefill(_taught);
        _seen.Text = _state.Seen;
        _seen.TextChanged += (_, _) => { _state.Seen = _seen.Text; if (_seen.IsKeyboardFocusWithin) _state.SeenEdited = true; };
        body.Children.Add(Ink(Charte.Caption("Ce qu'on a vu aujourd'hui (facultatif)")));
        _seen.Margin = new Thickness(0, 4, 0, 0);
        body.Children.Add(_seen);
        body.Children.Add(Ui.Hint(_taught.Count > 0 && !_state.SeenEdited
            ? "Pré-rempli avec le cahier de texte de tes profs : corrige si besoin. Il en tire les bons passages de ton cours, pas le début d'année."
            : "Ex. « Maths : le discriminant ; SVT : les enzymes ». Il en tire les bons passages de ton cours, pas le début d'année.", 5));
        Ink((TextBlock)body.Children[^1]).FontSize = 12;

        _start.FontSize = 17;
        _start.Padding = new Thickness(26, 10, 26, 11);
        _start.Click += (_, _) => { if (!_isLocked()) _actions.StartSession(_state.Minutes, string.IsNullOrWhiteSpace(_subject.Text) ? null : _subject.Text.Trim(), string.IsNullOrWhiteSpace(_seen.Text) ? null : _seen.Text.Trim()); };
        _launch.Add(_start);
        var row = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
        _start.Margin = new Thickness(0, 0, 12, 8);
        row.Children.Add(_start);
        var due = _data?.Due ?? 0;
        row.Children.Add(Secondary(due > 0 ? $"Revoir aujourd'hui ({due})" : "Revoir aujourd'hui", _actions.ReviewToday));
        row.Children.Add(Secondary("Approfondir", _actions.DeepDive));
        row.Children.Add(Secondary("Mon assistant, en libre", _actions.OpenAssistant));
        body.Children.Add(row);
        RefreshStart();

        var card = new StackPanel();
        card.Children.Add(top);
        card.Children.Add(body);
        var wrapper = Charte.Card3(card, padding: 0, fill: Charte.Rose);
        wrapper.Margin = new Thickness(0, 0, 0, 20);
        return wrapper;
    }

    private Button Secondary(string text, Action onClick)
    {
        var button = Charte.MakeButton(text);
        button.Margin = new Thickness(0, 0, 10, 8);
        button.Click += (_, _) => { if (!_isLocked()) onClick(); };
        _launch.Add(button);
        return button;
    }

    private void RefreshStart() => _start.Content = $"Lancer ma session · {_state.Minutes} min";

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
                Width = 11, Height = 11, Margin = new Thickness(0, 0, 5, 0), Stroke = Charte.InkBrush, StrokeThickness = 2,
                Fill = day.Count > 0 ? Charte.B(Charte.Corail) : Brushes.Transparent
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
            head.Children.Add(new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = Charte.B(color), Stroke = Charte.InkBrush, StrokeThickness = 2, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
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
            if (onClick is not null) { box.Cursor = Cursors.Hand; box.MouseLeftButtonUp += (_, _) => onClick(); }
            Grid.SetColumn(box, column % 2);
            Grid.SetRow(box, column / 2);
            if (column % 2 == 1) strip.Children.Add(new Border { Width = 1, Background = new SolidColorBrush(Color.FromArgb(70, 128, 128, 128)), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 4) }.WithCell(column % 2, column / 2));
            if (column == 2) strip.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(70, 128, 128, 128)), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 0, 0) }.WithCell(0, 1, 2));
            return box;
        }

        strip.Children.Add(Stat(0, Charte.Ciel, "Note", new RingMark(has ? w.Rate : null, 58, 8, has ? grade : "–"), has ? $"≈ {grade} / 20" : "Pas encore de note", deltaText, onClick: () => _actions.OpenSite("bilan")));
        strip.Children.Add(Stat(1, Charte.Corail, "Série", Big(o.StreakDays), o.StreakDays == 1 ? "1 jour" : $"{o.StreakDays} jours", null, dots));
        strip.Children.Add(Stat(2, Charte.Vert, "Exercices", Big(w.Exercises), "cette semaine", $"{w.ActiveDays} jour{(w.ActiveDays > 1 ? "s" : "")} sur 7"));
        strip.Children.Add(Stat(3, Charte.Jaune, "Questions", Big(w.Answered), "répondues", has && w.Rate is { } rate ? $"{Math.Round(rate * 100)} % de réussite" : "—"));
        var card = Charte.Card3(strip, padding: 18);
        card.Margin = new Thickness(0, 0, 0, 20);
        return card;
    }

    private static TextBlock Big(int value) => new()
    {
        Text = value.ToString(CultureInfo.InvariantCulture), FontFamily = Charte.Display, FontSize = 42, Foreground = Charte.InkBrush,
        VerticalAlignment = VerticalAlignment.Center, MinWidth = 44, TextAlignment = TextAlignment.Center
    };

    // ---- activité des 14 derniers jours -----------------------------------------------------------------------------

    private UIElement Activity(Overview o)
    {
        var max = Math.Max(1, o.Activity.Select(a => a.Count).DefaultIfEmpty(0).Max());
        var total = o.Activity.Sum(a => a.Count);
        var bars = new Grid { Height = 118 };
        for (var i = 0; i < o.Activity.Count; i++) bars.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < o.Activity.Count; i++)
        {
            var day = o.Activity[i];
            var isToday = i == o.Activity.Count - 1;
            var parsed = DateTime.TryParse(day.Date, Fr, DateTimeStyles.None, out var d) ? d : DateTime.Today;
            var height = day.Count > 0 ? Math.Max(16, 80.0 * day.Count / max) : 6;
            var on = day.Count > 0;
            var normal = on ? Charte.B(isToday ? Charte.Jaune : Charte.Ciel) : new SolidColorBrush(Color.FromArgb(46, 128, 128, 128));
            var bar = new Border
            {
                Height = height, MaxWidth = 30, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(3, 0, 3, 0), Background = normal,
                BorderBrush = on ? Charte.InkBrush : Brushes.Transparent, BorderThickness = new Thickness(on ? 2 : 0), CornerRadius = new CornerRadius(7, 7, 2, 2),
                ToolTip = $"{parsed.ToString("d MMMM", Fr)} : {day.Count} exercice{(day.Count > 1 ? "s" : "")}", Cursor = on ? Cursors.Hand : Cursors.Arrow,
                RenderTransformOrigin = new Point(0.5, 1)
            };
            if (on)
            {
                bar.MouseEnter += (_, _) => bar.Background = Charte.B(Charte.Rose);
                bar.MouseLeave += (_, _) => bar.Background = normal;
                bar.MouseLeftButtonUp += (_, _) => _actions.OpenSite("");
                // Les barres poussent depuis le bas, l'une après l'autre.
                if (Motion.Enabled)
                {
                    var grow = new ScaleTransform(1, 0);
                    bar.RenderTransform = grow;
                    grow.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(520)) { BeginTime = TimeSpan.FromMilliseconds(420 + i * 35), EasingFunction = Motion.SpringEase });
                }
            }
            var stack = new Grid { VerticalAlignment = VerticalAlignment.Stretch };
            stack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            stack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            stack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var count = new TextBlock { Text = on ? day.Count.ToString(CultureInfo.InvariantCulture) : "", FontFamily = Charte.Mono, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Charte.InkBrush, HorizontalAlignment = HorizontalAlignment.Center, Height = 15 };
            var letter = new TextBlock { Text = parsed.ToString("ddd", Fr)[..1].ToUpperInvariant(), FontFamily = Charte.Mono, FontSize = 11, FontWeight = isToday ? FontWeights.ExtraBold : FontWeights.Normal, Foreground = isToday ? Charte.InkBrush : Charte.MutedBrush, HorizontalAlignment = HorizontalAlignment.Center };
            Grid.SetRow(bar, 1);
            Grid.SetRow(letter, 2);
            stack.Children.Add(count);
            stack.Children.Add(bar);
            stack.Children.Add(letter);
            Grid.SetColumn(stack, i);
            bars.Children.Add(stack);
        }
        var box = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var caption = Charte.Caption(total > 0 ? $"{total} exercice{(total > 1 ? "s" : "")} en 14 jours" : "14 derniers jours");
        DockPanel.SetDock(caption, Dock.Right);
        head.Children.Add(caption);
        head.Children.Add(Charte.Title("Activité", 20));
        box.Children.Add(head);
        box.Children.Add(bars);
        var card = Charte.Card3(box, padding: 18);
        card.Margin = new Thickness(0, 0, 0, 20);
        return card;
    }

    // ---- matières --------------------------------------------------------------------------------------------------

    private UIElement Subjects(Overview o)
    {
        var box = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var hint = Charte.Caption("Clique : ta session portera sur la matière");
        DockPanel.SetDock(hint, Dock.Right);
        head.Children.Add(hint);
        head.Children.Add(Charte.Title("Mes matières", 20));
        box.Children.Add(head);
        var list = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        foreach (var s in o.Subjects) list.Children.Add(SubjectRow(s));
        box.Children.Add(list);
        var card = Charte.Card3(box, padding: 18);
        card.Margin = new Thickness(0, 0, 0, 20);
        return card;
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

    /// <summary>Une matière en une ligne : son nom, une barre de réussite à sa couleur, sa tendance. Un clic la choisit pour la prochaine session.</summary>
    private UIElement SubjectRow(SubjectCard s)
    {
        var accent = Accents[Math.Clamp(s.Accent, 0, 4)];
        var line = new StackPanel { Margin = new Thickness(0, 0, 14, 12), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        var top = new DockPanel();
        var trend = new TextBlock
        {
            Text = s.Trend switch { "up" => "↗", "down" => "↘", "flat" => "→", _ => "" }, FontFamily = Charte.Body, FontSize = 14, FontWeight = FontWeights.Bold, Margin = new Thickness(8, 0, 0, 0),
            Foreground = s.Trend == "up" ? Charte.B(Color.FromRgb(0x1F, 0x7A, 0x45)) : s.Trend == "down" ? Charte.B(Color.FromRgb(0xB3, 0x3A, 0x24)) : Charte.MutedBrush, ToolTip = TrendText(s.Trend)
        };
        DockPanel.SetDock(trend, Dock.Right);
        top.Children.Add(trend);
        top.Children.Add(new TextBlock { Text = s.Subject, FontFamily = Charte.Body, FontSize = 14.5, FontWeight = FontWeights.Bold, Foreground = Charte.InkBrush, TextTrimming = TextTrimming.CharacterEllipsis });
        line.Children.Add(top);

        var fill = new Border { Background = Charte.B(accent), CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left };
        var frame = new Border { Height = 12, Margin = new Thickness(0, 5, 0, 0), BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(6), Child = new Grid { Children = { fill } } };
        var ratio = s.Latest is { } latest ? Math.Clamp(latest, 0, 1) : 0;
        frame.SizeChanged += (_, e) => fill.Width = Math.Max(0, (e.NewSize.Width - 4) * ratio);
        line.Children.Add(frame);
        var meta = Charte.Body14(s.Sessions > 0 ? $"{s.Sessions} résultat{(s.Sessions > 1 ? "s" : "")} · {Ago(s.LastAt)}" : "Pas encore d'exercice", muted: true);
        meta.FontSize = 11.5;
        line.Children.Add(meta);
        line.MouseEnter += (_, _) => line.Background = new SolidColorBrush(Color.FromArgb(30, 128, 128, 128));
        line.MouseLeave += (_, _) => line.Background = Brushes.Transparent;
        line.MouseLeftButtonUp += (_, _) => { _subject.Text = s.Subject; _state.Subject = s.Subject; _subject.Focus(); _subject.CaretIndex = _subject.Text.Length; _start.BringIntoView(); };
        return line;
    }

    /// <summary>« Demander à Phiby » : une question tapée ici ouvre le panneau et la lui pose tout de suite.</summary>
    private UIElement AskPhibyTile()
    {
        var box = new StackPanel();
        var caption = Charte.Caption("Demander à Phiby");
        caption.Foreground = Charte.FixedInkBrush;
        box.Children.Add(caption);
        box.Children.Add(Ink(Charte.Body14("Une question sur ton cours ?")));
        var field = new TextBox { MaxLength = 600, Margin = new Thickness(0, 8, 0, 0), AcceptsReturn = false, ToolTip = "Entrée : ouvre Phiby et pose la question" };
        Charte.StyleField(field);
        void Ask()
        {
            if (string.IsNullOrWhiteSpace(field.Text)) { _actions.OpenPhiby(); return; }
            var question = field.Text.Trim();
            field.Clear();
            _actions.AskPhiby(question);
        }
        field.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Ask(); } };
        box.Children.Add(field);
        var hotkey = _phibyHotkey();
        var hint = Ink(new TextBlock { Text = hotkey.Length > 0 ? "Entrée pour demander · " + hotkey + " depuis n'importe où" : "Entrée pour demander", FontFamily = Charte.Mono, FontSize = 12, Margin = new Thickness(0, 8, 0, 0) });
        box.Children.Add(hint);
        var card = Charte.Card3(box, padding: 16, fill: Charte.Ciel);
        card.Margin = new Thickness(0, 0, 0, 14);
        return card;
    }

    // ---- aujourd'hui (colonne de droite) ---------------------------------------------------------------------------------

    private IEnumerable<UIElement> Today()
    {
        var cards = new List<UIElement>();
        if (UpdateState.Status == UpdateStatus.Update)
            cards.Add(Note("Nouvelle version disponible", "Une version plus récente de Nemo PC existe. Elle se télécharge et s'installe toute seule, tes réglages restent.", Charte.Jaune, UpdateButton()));
        else if (UpdateState.Status == UpdateStatus.Required)
            cards.Add(Note("Mise à jour nécessaire", "Cette version est trop ancienne : certaines fonctions du site ne marchent plus avec elle.", Charte.Rose, UpdateButton()));

        // Prochaine séance + compte à rebours : le point focal du côté.
        var session = new StackPanel();
        var head = new DockPanel();
        _countdown = new TextBlock { FontFamily = Charte.Body, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Charte.FixedInkBrush, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(_countdown, Dock.Right);
        head.Children.Add(_countdown);
        var cap = Charte.Caption("Prochaine session");
        cap.Foreground = Charte.FixedInkBrush;
        head.Children.Add(cap);
        session.Children.Add(head);
        if (_data?.NextSession is { } next)
        {
            var when = next.InProgress ? "En cours" : next.StartsAt.ToLocalTime().ToString("dddd d MMM", Fr);
            session.Children.Add(Ink(new TextBlock { Text = $"{when} · {next.Start} – {next.End}", FontFamily = Charte.Body, FontSize = 18, FontWeight = FontWeights.ExtraBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }));
            session.Children.Add(Ink(Charte.Body14($"{next.Label} · {next.Minutes} min")));
        }
        else
        {
            session.Children.Add(Ink(new TextBlock { Text = _data is null ? _nextSessionText() : "Aucune session prévue", FontFamily = Charte.Body, FontSize = 18, FontWeight = FontWeights.ExtraBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }));
            if (_data is not null) session.Children.Add(Ink(Charte.Body14("Rien dans les prochains jours.")));
        }
        cards.Add(Side(session, Charte.Ciel, () => _actions.OpenSite("planning")));

        // Prochain contrôle
        var exam = new StackPanel();
        exam.Children.Add(SideCaption("Prochain contrôle", Charte.Jaune));
        if (_data?.NextExam is { } e)
        {
            exam.Children.Add(new TextBlock { Text = $"{e.Subject} — {e.Label}", FontFamily = Charte.Body, FontSize = 17, FontWeight = FontWeights.ExtraBold, Foreground = Charte.InkBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            exam.Children.Add(Charte.Body14(e.TodaySession ? "Une séance du plan t'attend aujourd'hui." : "Ton plan est prêt.", muted: true));
            var progress = Math.Clamp(1 - e.DaysLeft / 14.0, 0.06, 1);
            var fill = new Border { Background = Charte.B(Charte.Jaune), CornerRadius = new CornerRadius(5) };
            var frame = new Border { BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(5), Child = new Grid { Children = { fill } } };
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
            row.MouseLeftButtonUp += (_, _) => { if (!launch || !_isLocked()) onClick(); };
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
        row.Children.Add(new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = Charte.B(dot), Stroke = Charte.InkBrush, StrokeThickness = 2, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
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
        var button = Charte.MakeButton("Mettre à jour", ButtonKind.Primary);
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
        element.Cursor = Cursors.Hand;
        Motion.HoverLift(element, 2);
        element.MouseLeftButtonUp += (_, _) => onClick();
    }
}

internal static class UiExtensions
{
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
