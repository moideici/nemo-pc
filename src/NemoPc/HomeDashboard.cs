using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
    Action<int, string?, string?> StartSession, Action ReviewToday, Action DeepDive, Action OpenAssistant, Action LastExercise, Action<string> OpenSite);

/// <summary>
/// L'accueil « Mon espace » de l'app PC : la session de l'assistant en grand, les chiffres de la semaine, l'activité sur 14 jours, une carte par
/// matière (Réviser prépare la session sur elle) et, sur le côté, aujourd'hui (prochaine séance avec compte à rebours, prochain contrôle,
/// notions à revoir). Mêmes chiffres que le site et le téléphone (GET /api/me/overview). Sans chiffres (serveur ancien ou injoignable), la
/// session de l'assistant reste là : rien d'autre n'est bloqué. Construit sans fenêtre : <see cref="UiPreview"/> peut le montrer seul.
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
    private readonly List<Button> _launch = [];
    private readonly List<(Border Chip, TextBlock Label, int Minutes)> _chips = [];
    private readonly TextBox _subject = new();
    private readonly Button _start;
    private TextBlock? _countdown;

    public HomeDashboard(Overview? data, HomeActions actions, HomeState state, Func<string> nextSessionText, Func<bool> isLocked, IReadOnlyList<TaughtItem>? taught = null)
    {
        _data = data;
        _taught = taught ?? [];
        _actions = actions;
        _state = state;
        _nextSessionText = nextSessionText;
        _isLocked = isLocked;
        _start = Charte.MakeButton("", ButtonKind.Primary);
    }

    /// <summary>Les boutons qui ouvrent une séance : désactivés pendant qu'un verrou est actif (comme ceux des autres pages).</summary>
    public IReadOnlyList<Button> LaunchButtons => _launch;

    public UIElement Build()
    {
        var main = new StackPanel();
        main.Children.Add(Header());
        main.Children.Add(Hero());
        if (_data is not null)
        {
            main.Children.Add(Kpis(_data));
            main.Children.Add(Activity(_data));
            if (_data.Subjects.Count > 0) main.Children.Add(Subjects(_data));
        }
        else main.Children.Add(Card("Chiffres indisponibles", "Le serveur ne répond pas (ou n'a pas encore la dernière version). Ta session reste disponible ci-dessus ; les chiffres reviendront tout seuls.", Charte.Ciel));

        var side = new StackPanel();
        foreach (var card in Today()) side.Children.Add(card);

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 340 });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.Margin = new Thickness(0, 0, 18, 0);
        Grid.SetColumn(side, 1);
        root.Children.Add(main);
        root.Children.Add(side);
        // Fenêtre étroite : la colonne « aujourd'hui » passe sous la colonne principale.
        root.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 760;
            root.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(300);
            Grid.SetRow(side, narrow ? 1 : 0);
            Grid.SetColumn(side, narrow ? 0 : 1);
            Grid.SetColumnSpan(main, narrow ? 2 : 1);
            Grid.SetColumnSpan(side, narrow ? 2 : 1);
            main.Margin = narrow ? new Thickness(0) : new Thickness(0, 0, 18, 0);
        };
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
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
        panel.Children.Add(Charte.Caption(DateTime.Now.ToString("dddd d MMMM", Fr)));
        var hello = Charte.Title(Overview.Greeting(DateTime.Now.Hour) + name, 32);
        hello.Margin = new Thickness(0, 2, 0, 0);
        panel.Children.Add(hello);
        panel.Children.Add(Charte.Body14(line, muted: true));
        return panel;
    }

    // ---- la session de l'assistant ------------------------------------------------------------------------------------

    private UIElement Hero()
    {
        var box = new StackPanel();
        box.Children.Add(Ink(Charte.Title("Ma session", 26)));
        var by = Ink(Charte.Body14($"Faite par {AssistantSite.Current.Label} : tes devoirs, tes erreurs passées, ton plan de révision."));
        by.Margin = new Thickness(0, 6, 0, 12);
        box.Children.Add(by);

        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var minutes in new[] { 15, 25, 40, 60, 90 })
        {
            var label = new TextBlock { Text = $"{minutes} min", FontFamily = Charte.Body, FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Charte.FixedInkBrush, VerticalAlignment = VerticalAlignment.Center };
            var chip = new Border
            {
                Child = label, BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(Charte.Stroke), CornerRadius = new CornerRadius(999),
                Padding = new Thickness(14, 5, 14, 6), Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand
            };
            var m = minutes;
            chip.MouseLeftButtonUp += (_, _) => { _state.Minutes = m; RefreshHero(); };
            _chips.Add((chip, label, minutes));
            chips.Children.Add(chip);
        }
        box.Children.Add(chips);

        Charte.StyleField(_subject);
        _subject.Text = _state.Subject;
        _subject.MaxLength = 80;
        _subject.TextChanged += (_, _) => _state.Subject = _subject.Text;
        var subjectRow = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        subjectRow.Children.Add(Ink(Charte.Caption("Matière ou thème (facultatif)")));
        _subject.Margin = new Thickness(0, 4, 0, 0);
        subjectRow.Children.Add(_subject);
        box.Children.Add(subjectRow);

        // « Ce qu'on a vu aujourd'hui » : pré-rempli avec le cahier de texte de tes profs (GET /api/me/taught), corrigeable ; l'assistant en tire les bons passages du cours.
        Charte.StyleField(_seen);
        _seen.MaxLength = 400;
        if (string.IsNullOrEmpty(_state.Seen) && !_state.SeenEdited && _taught.Count > 0) _state.Seen = TaughtItem.Prefill(_taught);
        _seen.Text = _state.Seen;
        _seen.TextChanged += (_, _) => { _state.Seen = _seen.Text; if (_seen.IsKeyboardFocusWithin) _state.SeenEdited = true; };
        var seenRow = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        seenRow.Children.Add(Ink(Charte.Caption("Ce qu'on a vu aujourd'hui (facultatif)")));
        _seen.Margin = new Thickness(0, 4, 0, 0);
        seenRow.Children.Add(_seen);
        var seenHint = Ink(Charte.Body14(_taught.Count > 0 && !_state.SeenEdited ? "Pré-rempli avec le cahier de texte de tes profs : corrige si besoin. L'assistant en tire les bons passages de ton cours, pas le début d'année." : "Ex. « Maths : le discriminant ; SVT : les enzymes ». L'assistant en tire les bons passages de ton cours, pas le début d'année."));
        seenHint.FontSize = 12;
        seenHint.Margin = new Thickness(0, 4, 0, 0);
        seenRow.Children.Add(seenHint);
        box.Children.Add(seenRow);

        _start.Click += (_, _) => { if (!_isLocked()) _actions.StartSession(_state.Minutes, string.IsNullOrWhiteSpace(_subject.Text) ? null : _subject.Text.Trim(), string.IsNullOrWhiteSpace(_seen.Text) ? null : _seen.Text.Trim()); };
        _launch.Add(_start);
        var row = new WrapPanel();
        _start.Margin = new Thickness(0, 0, 10, 8);
        row.Children.Add(_start);
        var due = _data?.Due ?? 0;
        row.Children.Add(Secondary(due > 0 ? $"Revoir aujourd'hui ({due})" : "Revoir aujourd'hui", _actions.ReviewToday));
        row.Children.Add(Secondary("Approfondir", _actions.DeepDive));
        row.Children.Add(Secondary("Mon assistant, en libre", _actions.OpenAssistant));
        box.Children.Add(row);
        RefreshHero();
        var card = Charte.Card3(box, padding: 22, fill: Charte.Jaune);
        card.Margin = new Thickness(0, 0, 0, 18);
        return card;
    }

    private Button Secondary(string text, Action onClick)
    {
        var button = Charte.MakeButton(text);
        button.Margin = new Thickness(0, 0, 10, 8);
        button.Click += (_, _) => { if (!_isLocked()) onClick(); };
        _launch.Add(button);
        return button;
    }

    private void RefreshHero()
    {
        _start.Content = $"Lancer ma session · {_state.Minutes} min";
        foreach (var (chip, label, minutes) in _chips)
        {
            var on = minutes == _state.Minutes;
            chip.Background = on ? Charte.B(Charte.Ciel) : Charte.B(Color.FromArgb(180, 255, 255, 255));
            label.FontWeight = on ? FontWeights.ExtraBold : FontWeights.Bold;
        }
    }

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
                Width = 12, Height = 12, Margin = new Thickness(0, 0, 5, 0), Stroke = Charte.FixedInkBrush, StrokeThickness = 2,
                Fill = day.Count > 0 ? Charte.FixedInkBrush : Brushes.Transparent
            });

        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 6) };
        grid.Children.Add(Tile(Charte.Ciel, new RingMark(has ? w.Rate : null, 64, 8, has ? grade : "–", onFluo: true), "Note de la semaine", has ? $"≈ {grade} / 20" : "Pas encore de note", deltaText, () => _actions.OpenSite("bilan")));
        grid.Children.Add(Tile(Charte.Corail, Big(o.StreakDays), "Série", o.StreakDays == 1 ? "1 jour" : $"{o.StreakDays} jours", null, null, dots));
        grid.Children.Add(Tile(Charte.Vert, Big(w.Exercises), "Exercices", "cette semaine", $"{w.ActiveDays} jour{(w.ActiveDays > 1 ? "s" : "")} actif{(w.ActiveDays > 1 ? "s" : "")} sur 7"));
        grid.Children.Add(Tile(Charte.Jaune, Big(w.Answered), "Questions", "répondues", has && w.Rate is { } rate ? $"{Math.Round(rate * 100)} % de réussite" : "—"));
        return grid;
    }

    private static TextBlock Big(int value) => new()
    {
        Text = value.ToString(CultureInfo.InvariantCulture), FontFamily = Charte.Display, FontSize = 40, Foreground = Charte.FixedInkBrush,
        VerticalAlignment = VerticalAlignment.Center, MinWidth = 52, TextAlignment = TextAlignment.Center
    };

    private UIElement Tile(Color fill, UIElement visual, string title, string main, string? small, Action? onClick = null, UIElement? extra = null)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        var caption = Charte.Caption(title);
        caption.Foreground = Charte.FixedInkBrush;
        text.Children.Add(caption);
        text.Children.Add(Ink(new TextBlock { Text = main, FontFamily = Charte.Body, FontSize = 18, FontWeight = FontWeights.ExtraBold, TextWrapping = TextWrapping.Wrap }));
        if (small is not null) text.Children.Add(Ink(Charte.Body14(small)));
        if (extra is not null) text.Children.Add(extra);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(visual);
        row.Children.Add(text);
        var card = Charte.Card3(row, padding: 14, fill: fill);
        card.Margin = new Thickness(0, 0, 8, 10);
        if (onClick is not null) Clickable(card, onClick);
        return card;
    }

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
                ToolTip = $"{parsed.ToString("d MMMM", Fr)} : {day.Count} exercice{(day.Count > 1 ? "s" : "")}", Cursor = on ? Cursors.Hand : Cursors.Arrow
            };
            if (on)
            {
                bar.MouseEnter += (_, _) => bar.Background = Charte.B(Charte.Rose);
                bar.MouseLeave += (_, _) => bar.Background = normal;
                bar.MouseLeftButtonUp += (_, _) => _actions.OpenSite("");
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
        var card = Charte.Card3(box, padding: 16);
        card.Margin = new Thickness(0, 0, 8, 18);
        return card;
    }

    // ---- matières --------------------------------------------------------------------------------------------------

    private UIElement Subjects(Overview o)
    {
        var box = new StackPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var hint = Charte.Caption("Réviser : ta session ne porte que sur la matière");
        DockPanel.SetDock(hint, Dock.Right);
        head.Children.Add(hint);
        head.Children.Add(Charte.Title("Mes matières", 20));
        box.Children.Add(head);
        var wrap = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        foreach (var s in o.Subjects) wrap.Children.Add(SubjectTile(s));
        box.Children.Add(wrap);
        return box;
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

    private UIElement SubjectTile(SubjectCard s)
    {
        var accent = Accents[Math.Clamp(s.Accent, 0, 4)];
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        top.Children.Add(new RingMark(s.Latest, 52, 7));
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        names.Children.Add(Charte.Title(s.Subject, 17));
        var trend = Charte.Body14(TrendText(s.Trend), muted: true);
        trend.FontSize = 12;
        trend.Foreground = s.Trend == "up" ? Charte.B(Color.FromRgb(0x1F, 0x7A, 0x45)) : s.Trend == "down" ? Charte.B(Color.FromRgb(0xB3, 0x3A, 0x24)) : Charte.MutedBrush;
        names.Children.Add(trend);
        top.Children.Add(names);

        var box = new StackPanel();
        box.Children.Add(Charte.AccentBar(accent, 56));
        top.Margin = new Thickness(0, 8, 0, 6);
        box.Children.Add(top);
        var meta = Charte.Body14(s.Sessions > 0 ? $"{s.Sessions} résultat{(s.Sessions > 1 ? "s" : "")} · {Ago(s.LastAt)}" : "Pas encore d'exercice", muted: true);
        meta.FontSize = 12;
        box.Children.Add(meta);
        var go = Charte.MakeButton("Réviser");
        go.Background = Charte.B(accent);
        go.Foreground = Charte.FixedInkBrush;
        go.Margin = new Thickness(0, 10, 0, 0);
        go.HorizontalAlignment = HorizontalAlignment.Left;
        go.Click += (_, _) => { _subject.Text = s.Subject; _state.Subject = s.Subject; _subject.Focus(); _subject.CaretIndex = _subject.Text.Length; BringHeroIntoView(); };
        box.Children.Add(go);
        var card = Charte.Card3(box, padding: 14);
        card.Margin = new Thickness(0, 0, 8, 10);
        card.MouseEnter += (_, _) => card.RenderTransform = new TranslateTransform(-1.5, -1.5);
        card.MouseLeave += (_, _) => card.RenderTransform = Transform.Identity;
        return card;
    }

    private void BringHeroIntoView() => _start.BringIntoView();

    // ---- aujourd'hui (colonne de droite) ---------------------------------------------------------------------------------

    private IEnumerable<UIElement> Today()
    {
        var cards = new List<UIElement>();
        if (UpdateState.Status == UpdateStatus.Update)
            cards.Add(Card("Nouvelle version disponible", "Une version plus récente de Nemo PC existe. Lance scripts\\install.ps1 : tes réglages restent.", Charte.Jaune));
        else if (UpdateState.Status == UpdateStatus.Required)
            cards.Add(Card("Mise à jour nécessaire", "Cette version est trop ancienne : certaines fonctions du site ne marchent plus avec elle. Lance scripts\\install.ps1.", Charte.Rose));

        // Prochaine séance + compte à rebours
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
            session.Children.Add(Ink(new TextBlock { Text = $"{when} · {next.Start} – {next.End}", FontFamily = Charte.Body, FontSize = 17, FontWeight = FontWeights.ExtraBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }));
            session.Children.Add(Ink(Charte.Body14($"{next.Label} · {next.Minutes} min")));
        }
        else
        {
            session.Children.Add(Ink(new TextBlock { Text = _data is null ? _nextSessionText() : "Aucune session prévue", FontFamily = Charte.Body, FontSize = 17, FontWeight = FontWeights.ExtraBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }));
            if (_data is not null) session.Children.Add(Ink(Charte.Body14("Rien dans les prochains jours.")));
        }
        cards.Add(Side(Charte.Ciel, session, () => _actions.OpenSite("planning")));

        // Prochain contrôle
        var exam = new StackPanel();
        var examCap = Charte.Caption("Prochain contrôle");
        examCap.Foreground = Charte.FixedInkBrush;
        exam.Children.Add(examCap);
        if (_data?.NextExam is { } e)
        {
            exam.Children.Add(Ink(new TextBlock { Text = $"{e.Subject} — {e.Label}", FontFamily = Charte.Body, FontSize = 17, FontWeight = FontWeights.ExtraBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }));
            exam.Children.Add(Ink(Charte.Body14(e.TodaySession ? "Une séance du plan t'attend aujourd'hui." : "Ton plan est prêt.")));
            var progress = Math.Clamp(1 - e.DaysLeft / 14.0, 0.06, 1);
            var fill = new Border { Background = Charte.FixedInkBrush, CornerRadius = new CornerRadius(5) };
            var frame = new Border { BorderBrush = Charte.FixedInkBrush, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(5), Child = new Grid { Children = { fill } } };
            // la barre pleine est le cadre ; le remplissage va jusqu'à `progress`
            fill.HorizontalAlignment = HorizontalAlignment.Left;
            frame.SizeChanged += (_, args) => fill.Width = Math.Max(0, (args.NewSize.Width - 4) * progress);
            exam.Children.Add(new Border { Margin = new Thickness(0, 8, 0, 0), Height = 10, Child = frame });
        }
        else
        {
            exam.Children.Add(Ink(new TextBlock { Text = "Déclarer un contrôle", FontFamily = Charte.Body, FontSize = 17, FontWeight = FontWeights.ExtraBold, Margin = new Thickness(0, 4, 0, 0) }));
            exam.Children.Add(Ink(Charte.Body14("On te prépare un petit plan.")));
        }
        cards.Add(Side(Charte.Jaune, exam, () => _actions.OpenSite("controles")));

        // Bilan de la semaine
        if (_data is { } d)
        {
            var bilan = new StackPanel();
            var bilanCap = Charte.Caption("Ma semaine");
            bilanCap.Foreground = Charte.FixedInkBrush;
            bilan.Children.Add(bilanCap);
            var headline = d.Week.Fragile is { } frag ? $"À consolider : {frag}" : d.Week.Best is { } best ? $"Point fort : {best}" : "Voir mon bilan";
            bilan.Children.Add(Ink(new TextBlock { Text = headline, FontFamily = Charte.Body, FontSize = 17, FontWeight = FontWeights.ExtraBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }));
            bilan.Children.Add(Ink(Charte.Body14(d.Week.Exercises > 0 ? $"{d.Week.Exercises} exercice{(d.Week.Exercises > 1 ? "s" : "")} · {d.Week.ActiveDays} jour{(d.Week.ActiveDays > 1 ? "s" : "")} actif{(d.Week.ActiveDays > 1 ? "s" : "")}" : "Ce qui a avancé, ce qu'il reste à consolider.")));
            cards.Add(Side(Charte.Rose, bilan, () => _actions.OpenSite("bilan")));

            if (d.Due > 0)
            {
                var due = new StackPanel();
                var dueCap = Charte.Caption("Notions à revoir");
                dueCap.Foreground = Charte.FixedInkBrush;
                due.Children.Add(dueCap);
                due.Children.Add(Ink(new TextBlock { Text = d.Due == 1 ? "1 notion aujourd'hui" : $"{d.Due} notions aujourd'hui", FontFamily = Charte.Body, FontSize = 17, FontWeight = FontWeights.ExtraBold, Margin = new Thickness(0, 4, 0, 0) }));
                var review = Charte.MakeButton("Revoir maintenant");
                review.Margin = new Thickness(0, 10, 0, 0);
                review.HorizontalAlignment = HorizontalAlignment.Left;
                review.Click += (_, _) => { if (!_isLocked()) _actions.ReviewToday(); };
                _launch.Add(review);
                due.Children.Add(review);
                cards.Add(Side(Charte.Vert, due, null));
            }
        }

        // Raccourcis
        var shortcuts = new StackPanel();
        shortcuts.Children.Add(Charte.Title("Raccourcis", 18));
        var last = Charte.MakeButton("Reprendre le dernier exercice");
        last.Margin = new Thickness(0, 10, 0, 0);
        last.HorizontalAlignment = HorizontalAlignment.Stretch;
        last.HorizontalContentAlignment = HorizontalAlignment.Left;
        last.Click += (_, _) => { if (!_isLocked()) _actions.LastExercise(); };
        _launch.Add(last);
        shortcuts.Children.Add(last);
        foreach (var (label, route) in new[] { ("Mes contrôles", "controles"), ("Mon bilan", "bilan"), ("Mes exercices (site)", "") })
        {
            var button = Charte.MakeButton(label);
            button.Margin = new Thickness(0, 8, 0, 0);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            var r = route;
            button.Click += (_, _) => _actions.OpenSite(r);
            shortcuts.Children.Add(button);
        }
        var shortcutCard = Charte.Card3(shortcuts, padding: 16);
        shortcutCard.Margin = new Thickness(0, 0, 8, 18);
        cards.Add(shortcutCard);
        return cards;
    }

    private UIElement Side(Color fill, UIElement content, Action? onClick)
    {
        var card = Charte.Card3(content, padding: 16, fill: fill);
        card.Margin = new Thickness(0, 0, 8, 14);
        if (onClick is not null) Clickable(card, onClick);
        return card;
    }

    // ---- petits outils ---------------------------------------------------------------------------------------------

    private UIElement Card(string title, string description, Color fill)
    {
        var box = new StackPanel();
        box.Children.Add(Ink(Charte.Title(title, 18)));
        var copy = Ink(Charte.Body14(description));
        copy.Margin = new Thickness(0, 6, 0, 0);
        box.Children.Add(copy);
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
        element.MouseEnter += (_, _) => element.RenderTransform = new TranslateTransform(-1.5, -1.5);
        element.MouseLeave += (_, _) => element.RenderTransform = Transform.Identity;
        element.MouseLeftButtonUp += (_, _) => onClick();
    }
}
