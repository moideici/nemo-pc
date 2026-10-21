using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NemoPc.Core.Api;
using NemoPc.Core.Assistants;
using NemoPc.Core.Models;

namespace NemoPc;

/// <summary>Accueil de l'application : les actions du menu système sont aussi accessibles dans une vraie fenêtre.</summary>
internal sealed class HomeWindow : Window
{
    private readonly TrayController _tray;
    private readonly SessionRunner _runner;
    private readonly StackPanel _page = new();
    private readonly TextBlock _connection = Charte.Body14("", muted: true);
    private readonly Button _claude = Charte.MakeButton("Claude");
    private readonly Button _chatGpt = Charte.MakeButton("ChatGPT");
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly List<Button> _launchButtons = [];
    private readonly List<(TextBlock Text, Func<string> Read)> _liveText = [];
    private readonly List<(Button Button, Func<bool> Enabled)> _liveButtons = [];
    private readonly List<(string Name, Button Button)> _navigation = [];
    private string _section = "Accueil";
    private readonly HomeState _home = new();
    private Overview? _overview;
    private IReadOnlyList<TaughtItem> _taught = [];
    private string _taughtSignature = "";
    private string _overviewSignature = "";
    private HomeDashboard? _dashboard;
    private int _ticks;

    /// <summary>Une couleur de la palette par section (pastille de la barre latérale, bouton actif, trait sous le titre) : l'écran n'est plus gris.</summary>
    private static readonly Dictionary<string, System.Windows.Media.Color> SectionColors = new()
    {
        ["Accueil"] = Charte.Jaune, ["Ma session"] = Charte.Corail, ["Phiby"] = Charte.Rose, ["Planning"] = Charte.Ciel, ["Protection"] = Charte.Vert, ["Réglages"] = Charte.Jaune
    };
    private static readonly System.Windows.Media.Color[] Cycle = [Charte.Ciel, Charte.Jaune, Charte.Rose, Charte.Vert, Charte.Corail];
    private string _planSignature = "";
    private bool _exit;

    public HomeWindow(TrayController tray, SessionRunner runner)
    {
        _tray = tray;
        _runner = runner;
        Title = "Nemo";
        Width = 1120; Height = 820; MinWidth = 820; MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Charte.StyleWindow(this);
        Background = Charte.BgBrush;
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var top = new DockPanel { Margin = new Thickness(24, 20, 24, 18) };
        top.Children.Add(Charte.Logo(34));
        var providers = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        providers.Children.Add(Charte.Body14("Ton assistant", muted: true));
        _claude.Margin = _chatGpt.Margin = new Thickness(12, 0, 0, 0);
        _claude.Click += (_, _) => { _tray.OnAssistantChanged?.Invoke(AssistantSite.Claude); Refresh(); };
        _chatGpt.Click += (_, _) => { _tray.OnAssistantChanged?.Invoke(AssistantSite.ChatGpt); Refresh(); };
        providers.Children.Add(_claude); providers.Children.Add(_chatGpt);
        top.Children.Add(providers);
        root.Children.Add(new Border { BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(0, 0, 0, 2), Child = top });
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(185) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var sidebar = new StackPanel { Margin = new Thickness(18, 24, 18, 16) };
        foreach (var name in new[] { "Accueil", "Ma session", "Phiby", "Planning", "Protection", "Réglages" })
        {
            var navigation = Charte.MakeButton(name);
            var dot = new System.Windows.Shapes.Ellipse { Width = 12, Height = 12, Fill = Charte.B(SectionColors[name]), Stroke = Charte.InkBrush, StrokeThickness = 1.5, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(dot);
            label.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            navigation.Content = label;
            navigation.HorizontalContentAlignment = HorizontalAlignment.Left;
            navigation.Margin = new Thickness(0, 0, 0, 12);
            navigation.Click += (_, _) => Navigate(name);
            sidebar.Children.Add(navigation);
            _navigation.Add((name, navigation));
        }
        var sidebarHost = new Border { Background = Charte.CardBrush, BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(0, 0, 1, 0), Child = sidebar };
        body.Children.Add(sidebarHost);
        var scroll = new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _page.Margin = new Thickness(28, 24, 28, 24);
        Grid.SetColumn(scroll, 1); body.Children.Add(scroll);
        Grid.SetRow(body, 1); root.Children.Add(body);
        var footer = new DockPanel { Margin = new Thickness(24, 12, 24, 12) };
        footer.Children.Add(_connection);
        var background = Charte.Caption("Nemo reste actif quand tu fermes cette fenêtre.");
        background.HorizontalAlignment = HorizontalAlignment.Right;
        footer.Children.Add(background);
        var footerHost = new Border { BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(0, 1, 0, 0), Child = footer };
        Grid.SetRow(footerHost, 2); root.Children.Add(footerHost);
        Content = root;
        Closing += (_, e) => { if (!_exit) { e.Cancel = true; Hide(); } };
        Closed += (_, _) => _refresh.Stop();
        _refresh.Tick += (_, _) => Refresh();
        _refresh.Start();
        Navigate("Accueil");
    }

    public void Open()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        _ = RefreshOverviewAsync();
        _ = RefreshTaughtAsync();
        Refresh(); Activate(); NativeMethods.ForceForeground(new System.Windows.Interop.WindowInteropHelper(this).Handle);
    }
    public void Exit() { _exit = true; Close(); }

    /// <summary>Ouvre la fenêtre sur une section précise (« Phiby », « Réglages »…).</summary>
    public void OpenSection(string section)
    {
        Open();
        if (SectionColors.ContainsKey(section)) Navigate(section);
    }

    private void Navigate(string section)
    {
        _section = section;
        _page.Children.Clear(); _launchButtons.Clear(); _liveText.Clear(); _liveButtons.Clear(); _dashboard = null;
        foreach (var (name, button) in _navigation)
        {
            button.FontWeight = name == section ? FontWeights.Bold : FontWeights.Normal;
            button.Background = name == section ? Charte.B(SectionColors[name]) : Charte.CardBrush;
            button.Foreground = name == section ? Charte.FixedInkBrush : Charte.InkBrush;
        }
        switch (section)
        {
            case "Accueil": Home(); break;
            case "Ma session": Session(); break;
            case "Phiby": PhibySection(); break;
            case "Planning": Planning(); break;
            case "Protection": Protection(); break;
            case "Réglages": Settings(); break;
        }
        Refresh();
    }
    private void Heading(string title, string subtitle)
    {
        _page.Children.Add(Charte.Title(title, 30));
        var bar = Charte.AccentBar(SectionColors.GetValueOrDefault(_section, Charte.Jaune));
        bar.Margin = new Thickness(0, 10, 0, 0);
        _page.Children.Add(bar);
        var description = Charte.Body14(subtitle, muted: true);
        description.Margin = new Thickness(0, 12, 0, 24);
        _page.Children.Add(description);
    }
    private Button Action(string text, System.Action onClick, bool launch = false, bool primary = false)
    {
        var button = Charte.MakeButton(text, primary ? ButtonKind.Primary : ButtonKind.Secondary);
        button.Margin = new Thickness(0, 14, 0, 0);
        button.Click += (_, _) => { if (!launch || !_runner.IsLocked) onClick(); };
        if (launch) _launchButtons.Add(button);
        return button;
    }
    /// <summary>Carte ; avec <paramref name="fill"/> (un fluo de la palette) le fond est coloré et tout le texte passe à l'encre fixe, lisible en clair comme en sombre.</summary>
    private UIElement Card(string title, string description, UIElement? action = null, System.Windows.Media.Color? fill = null)
    {
        var content = new StackPanel();
        var heading = Charte.Title(title, 21);
        var copy = Charte.Body14(description, muted: true); copy.Margin = new Thickness(0, 10, 0, 0);
        if (fill is not null) { heading.Foreground = Charte.FixedInkBrush; copy.Foreground = Charte.FixedInkBrush; }
        content.Children.Add(heading);
        content.Children.Add(copy);
        if (action is not null) content.Children.Add(action);
        var card = Charte.Card3(content, padding: 20, fill: fill); card.Margin = new Thickness(0, 0, 0, 18);
        return card;
    }
    private TextBlock Live(Func<string> read)
    {
        var text = Charte.Body14(read());
        text.Margin = new Thickness(0, 8, 0, 8);
        _liveText.Add((text, read));
        return text;
    }
    private void Home()
    {
        string? Subject() => string.IsNullOrWhiteSpace(_home.Subject) ? null : _home.Subject.Trim();
        string? Seen() => string.IsNullOrWhiteSpace(_home.Seen) ? null : _home.Seen.Trim();
        var dashboard = new HomeDashboard(_overview, new HomeActions(
            StartSession: (minutes, subject, seen) => _ = _runner.StartFreeSessionAsync(BuildReason.FreeNormal, minutes, subject, seen),
            ReviewToday: () => _ = _runner.StartFreeSessionAsync(BuildReason.ReviewToday, _home.Minutes, Subject(), Seen()),
            DeepDive: () => _ = _runner.StartFreeSessionAsync(BuildReason.DeepDive, _home.Minutes, Subject(), Seen()),
            OpenAssistant: () => _tray.OnOpenAssistant?.Invoke(),
            LastExercise: () => _tray.OnLastExercise?.Invoke(),
            OpenSite: route => _tray.OnOpenSite?.Invoke(route)), _home, _tray.NextSessionText, () => _runner.IsLocked, _taught);
        _page.Children.Add(dashboard.Build());
        _launchButtons.AddRange(dashboard.LaunchButtons);
        _dashboard = dashboard;
    }
    private void Session()
    {
        Heading("Ma session", "Discute avec ton assistant, prépare un contrôle ou passe un examen blanc.");
        _page.Children.Add(Card("Une conversation, sans modèle", "Aucun message n’est envoyé automatiquement. Les liens et boutons vers tes exercices restent actifs, même après un retour à l’assistant.",
            Action("Ouvrir mon assistant", () => _tray.OnOpenAssistant?.Invoke(), launch: true, primary: true), Charte.Corail));
        _page.Children.Add(Card("Préparer ta séance en détail", "Tu peux demander une matière précise, un QCM, des exercices plus difficiles ou une autre durée. La détection de publication reste active pendant la conversation.", null, Charte.Rose));
        _page.Children.Add(Card("Préparer un contrôle", "Déclare ton contrôle (matière et date) : Nemo te prépare un plan, quelques minutes par jour, plus léger la veille.",
            Action("Mes contrôles", () => _tray.OnOpenSite?.Invoke("controles")), Charte.Vert));
        _page.Children.Add(Card("Examen blanc", "Un QCM chronométré, sans correction avant la fin, puis ta note sur 20. Lance-le depuis la page de tes contrôles.",
            Action("Ouvrir mes contrôles", () => _tray.OnOpenSite?.Invoke("controles")), Charte.Rose));
        _page.Children.Add(Card("Ma semaine", "Ce qui a avancé, ce qu’il reste à consolider. Individuel : jamais de comparaison avec les autres.",
            Action("Voir mon bilan", () => _tray.OnOpenSite?.Invoke("bilan")), Charte.Ciel));
        _page.Children.Add(Action("Ajouter Nemo à ChatGPT", () => _tray.OnAddToChatGpt?.Invoke(), launch: true));
    }
    private void PhibySection()
    {
        Heading("Phiby", "Ton compagnon de révision : un raccourci, un panneau sur le côté de l’écran, et un prof qui t’aide sans que tu aies à rien recopier.");
        _page.Children.Add(AiSettingsUi.PhibyPage(() => _tray.OnOpenPhiby?.Invoke(), () => Navigate("Réglages")));
    }
    private void Planning()
    {
        Heading("Ton planning", "Les prochaines séances, synchronisées avec ton profil Nemo.");
        _page.Children.Add(Live(_tray.NextSessionText));
        var sessions = _runner.UpcomingSessions;
        _planSignature = string.Join('|', sessions.Select(s => $"{s.Id}:{s.EndsAt}"));
        if (sessions.Count == 0) _page.Children.Add(Card("Aucune séance à venir", "Actualise le planning ou ajoute une séance depuis ton planning Nemo.", null, Charte.Ciel));
        // Une couleur par JOUR (les séances d'un même jour se ressemblent, deux jours voisins se distinguent d'un coup d'œil).
        var dayColors = new Dictionary<DateOnly, System.Windows.Media.Color>();
        foreach (var session in sessions)
        {
            var day = DateOnly.FromDateTime(session.StartsAt.ToLocalTime().DateTime);
            if (!dayColors.TryGetValue(day, out var tint)) dayColors[day] = tint = Cycle[dayColors.Count % Cycle.Length];
            _page.Children.Add(Card(session.StartsAt.ToLocalTime().ToString("dddd dd MMMM · HH:mm"), $"{session.Minutes} minutes · jusqu’à {session.EndsAt.ToLocalTime():HH:mm}", null, tint));
        }
        _page.Children.Add(Action("Modifier mon planning", () => _tray.OnOpenPlanning?.Invoke(), launch: true, primary: true));
        _page.Children.Add(Action("Actualiser", () => _tray.OnRefresh?.Invoke()));
    }
    private void Protection()
    {
        Heading("Concentration et limites", "Retrouve le temps disponible et les protections qui s’appliquent sur ce PC.");
        _page.Children.Add(Charte.Title("Mode concentration", 22));
        _page.Children.Add(Live(() => string.IsNullOrEmpty(_tray.FocusStatusText()) ? "Aucun mode concentration actif." : _tray.FocusStatusText()));
        _page.Children.Add(Charte.Title("Limites quotidiennes", 22));
        _page.Children.Add(Live(() => string.IsNullOrEmpty(_tray.LimitsStatusText()) ? "Aucune limite quotidienne configurée." : _tray.LimitsStatusText()));
        var bypass = Action("Utiliser un bypass de 5 minutes", () => { if (_tray.BypassState().Enabled) _tray.OnBypass?.Invoke(); });
        _liveButtons.Add((bypass, () => !string.IsNullOrEmpty(_tray.FocusStatusText()) && _tray.BypassState().Enabled));
        _page.Children.Add(bypass);
        _page.Children.Add(Live(() => _tray.BypassState().Text));
        _page.Children.Add(Action("Gérer les protections", () => _runner.OpenFocus(), launch: true, primary: true));
    }
    private void Settings()
    {
        Heading("Réglages", "Ton profil Nemo, les fournisseurs d’IA, et l’assistant du site choisi en haut pour les prochaines séances.");
        _page.Children.Add(Card("Connexion au profil Nemo", "Configure ton serveur et ton jeton, puis vérifie la connexion.", Action("Ouvrir les paramètres", () => _tray.OnSettings?.Invoke(), primary: true), Charte.Ciel));
        _page.Children.Add(AiSettingsUi.SessionProviderCard(() => Navigate("Réglages")));
        _page.Children.Add(AiSettingsUi.ProvidersSection(this, () => Navigate("Réglages")));
        _page.Children.Add(ModelCard());
        _page.Children.Add(Card("Connecteur : tout en automatique",
            "Claude et ChatGPT demandent une confirmation pour chaque outil qui ÉCRIT. Une seule fois, dans les réglages du connecteur Nemo de ton assistant (Autorisations des outils), mets « Toujours autoriser » sur : " +
            "publish_session, publish_exercise, update_progression, declare_exam, finish_exam_scan. Les autres outils (lecture, brief, plan) sont déjà automatiques. Sans ça, une session ou la détection des contrôles en arrière-plan attend ton clic.",
            null, Charte.Ciel));
        _page.Children.Add(Action("Se connecter à l’assistant", () => _tray.OnConnectClaude?.Invoke(), launch: true));
        _page.Children.Add(Action("Ajouter Nemo à ChatGPT", () => _tray.OnAddToChatGpt?.Invoke(), launch: true));
        var automatic = new CheckBox { Content = "Démarrer Nemo avec Windows", IsChecked = Autostart.IsEnabled(), Foreground = Charte.InkBrush, FontFamily = Charte.Body, Margin = new Thickness(0, 24, 0, 0) };
        automatic.Click += (_, _) =>
        {
            try { Autostart.Set(automatic.IsChecked == true); _tray.OnAutostartChanged?.Invoke(automatic.IsChecked == true); }
            catch (Exception ex) { automatic.IsChecked = Autostart.IsEnabled(); _tray.Notify("Nemo", "Démarrage automatique impossible : " + ex.Message); }
        };
        _page.Children.Add(automatic);
        var longPrompts = new CheckBox { Content = "Utiliser les prompts longs", IsChecked = _tray.LongPromptsState(), Foreground = Charte.InkBrush, FontFamily = Charte.Body, Margin = new Thickness(0, 16, 0, 0) };
        longPrompts.Click += (_, _) => _tray.OnLongPrompts?.Invoke(longPrompts.IsChecked == true);
        _page.Children.Add(longPrompts);
        _page.Children.Add(Action("Quitter Nemo", () => _tray.OnQuit?.Invoke(), launch: true));
    }
    /// <summary>Relit le cahier de texte (« ce qu'on a vu ») ; l'accueil ne se redessine que si le contenu a changé ET que l'élève n'a pas déjà corrigé le champ.</summary>
    private async Task RefreshTaughtAsync()
    {
        try
        {
            var taught = await _runner.GetTaughtAsync();
            var signature = string.Join('|', taught.Select(t => $"{t.Subject}:{t.Date}:{t.Text}"));
            if (signature == _taughtSignature) return;
            _taught = taught;
            _taughtSignature = signature;
        }
        catch (NemoApiException ex)
        {
            Log.Warn("Cahier de texte non lu : " + ex.Message);
            return;
        }
        if (_section == "Accueil" && !_home.SeenEdited) Navigate("Accueil");
    }

    /// <summary>Relit les chiffres de l'accueil ; l'accueil ne se redessine que si quelque chose a changé (sinon la saisie en cours serait perdue).</summary>
    private async Task RefreshOverviewAsync()
    {
        try
        {
            var overview = await _runner.GetOverviewAsync();
            if (overview.Signature == _overviewSignature && _overview is not null) return;
            _overview = overview;
            _overviewSignature = overview.Signature;
        }
        catch (NemoApiException ex)
        {
            Log.Warn("Chiffres de l'accueil non lus : " + ex.Message);
            if (_overview is not null) return; // on garde les derniers chiffres connus
            if (_overviewSignature == "x") return;
            _overviewSignature = "x"; // un seul redessin « sans chiffres »
        }
        if (_section == "Accueil") Navigate("Accueil");
    }

    /// <summary>Le modèle demandé à l'assistant (et l'effort chez Claude), et ce qui tourne en arrière-plan avec le plus petit modèle.</summary>
    private UIElement ModelCard()
    {
        var box = new StackPanel();
        var intro = Charte.Body14("Choisi dans le menu de l'assistant avant d'écrire ta demande. « Par défaut » ne change rien. Si la page de l'assistant change, le choix est simplement ignoré (voir le journal).", muted: true);
        intro.Margin = new Thickness(0, 0, 0, 10);
        box.Children.Add(intro);
        var now = ModelSettings.Current;
        box.Children.Add(Choice("Claude — modèle", ["default", "haiku", "sonnet", "opus"], ["Par défaut", "Haiku (le plus petit)", "Sonnet", "Opus"], now.ClaudeModel, v => ModelSettings.Update(p => p with { ClaudeModel = v })));
        box.Children.Add(Choice("Claude — effort", ["default", "low", "medium", "high"], ["Par défaut", "Faible", "Moyen", "Élevé"], now.ClaudeEffort, v => ModelSettings.Update(p => p with { ClaudeEffort = v })));
        box.Children.Add(Choice("ChatGPT — modèle", ["default", "smallest", "thinking"], ["Par défaut", "Le plus petit (mini)", "Réflexion"], now.ChatGptModel, v => ModelSettings.Update(p => p with { ChatGptModel = v })));
        var smallest = new CheckBox { Content = "En arrière-plan (pré-construction, détection des contrôles), toujours le plus petit modèle", IsChecked = now.BackgroundSmallest, Foreground = Charte.InkBrush, FontFamily = Charte.Body, Margin = new Thickness(0, 14, 0, 0) };
        smallest.Click += (_, _) => ModelSettings.Update(p => p with { BackgroundSmallest = smallest.IsChecked == true });
        box.Children.Add(smallest);
        var scan = new CheckBox { Content = "Détecter mes contrôles dans les énoncés de mes devoirs (une fois par jour, en arrière-plan)", IsChecked = now.ScanExams, Foreground = Charte.InkBrush, FontFamily = Charte.Body, Margin = new Thickness(0, 10, 0, 0) };
        scan.Click += (_, _) => ModelSettings.Update(p => p with { ScanExams = scan.IsChecked == true });
        box.Children.Add(scan);
        var card = Charte.Card3(box, padding: 20, fill: null);
        card.Margin = new Thickness(0, 24, 0, 18);
        var wrap = new StackPanel();
        wrap.Children.Add(Charte.Title("Modèle de l'assistant du site", 21));
        wrap.Children.Add(card);
        return wrap;
    }

    private static UIElement Choice(string label, string[] values, string[] labels, string current, System.Action<string> onChange)
    {
        var combo = new ComboBox { FontFamily = Charte.Body, FontSize = 15, MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        for (var i = 0; i < values.Length; i++) combo.Items.Add(new ComboBoxItem { Content = labels[i], Tag = values[i] });
        combo.SelectedIndex = Math.Max(0, Array.IndexOf(values, current));
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem { Tag: string v }) onChange(v); };
        var row = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        row.Children.Add(Charte.Caption(label));
        row.Children.Add(combo);
        return row;
    }

    private void Refresh()
    {
        var claudeOn = AssistantSite.Current == AssistantSite.Claude;
        _claude.Content = claudeOn ? "✓ Claude" : "Claude";
        _chatGpt.Content = !claudeOn ? "✓ ChatGPT" : "ChatGPT";
        // L'assistant choisi prend sa couleur (Claude corail, ChatGPT vert), l'autre reste une simple carte.
        _claude.Background = claudeOn ? Charte.B(Charte.Corail) : Charte.CardBrush; _claude.Foreground = claudeOn ? Charte.FixedInkBrush : Charte.InkBrush;
        _chatGpt.Background = !claudeOn ? Charte.B(Charte.Vert) : Charte.CardBrush; _chatGpt.Foreground = !claudeOn ? Charte.FixedInkBrush : Charte.InkBrush;
        _connection.Text = _tray.StatusText() + "  ·  version " + (UpdateState.Installed ?? "locale");
        foreach (var button in _launchButtons) button.IsEnabled = !_runner.IsLocked;
        foreach (var (button, enabled) in _liveButtons) button.IsEnabled = enabled();
        foreach (var (text, read) in _liveText) text.Text = read();
        _dashboard?.Tick();
        if (++_ticks % 30 == 0) _ = RefreshOverviewAsync(); // une minute : les chiffres de l'accueil
        if (_ticks % 150 == 0) _ = RefreshTaughtAsync(); // cinq minutes : le cahier de texte
        if (_section == "Planning" && _planSignature != string.Join('|', _runner.UpcomingSessions.Select(s => $"{s.Id}:{s.EndsAt}"))) Navigate("Planning");
    }
}
