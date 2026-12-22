using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NemoPc.Core.Ai;
using NemoPc.Core.Api;
using NemoPc.Core.Assistants;
using NemoPc.Core.Models;

namespace NemoPc;

/// <summary>
/// La fenêtre principale de Nemo : une barre latérale rangée par groupes (Réviser · Organiser · Réglages), l'état de l'IA toujours sous les yeux, et des pages
/// à la charte qui apparaissent en cascade. Fermer la fenêtre laisse les protections actives (Nemo reste dans la barre des tâches).
/// </summary>
internal sealed class HomeWindow : Window
{
    private sealed record Section(string Name, string Group, Color Color, string Glyph);

    private static readonly Section[] Sections =
    [
        new("Accueil", "Réviser", Charte.Jaune, "⌂"),
        new("Ma séance", "Réviser", Charte.Corail, "▶"),
        new("Phiby", "Réviser", Charte.PhibyRose, "✦"),
        new("Jacob", "Réviser", Charte.Ciel, "✎"),
        new("Planning", "Organiser", Charte.Ciel, "▦"),
        new("Distractions", "Organiser", Charte.Vert, "◍"),
        new("Réglages", "", Charte.Jaune, "⚙")
    ];

    private static readonly string[] SettingsTabs = ["Profil", "IA et comptes", "Apparence", "Système"];

    private readonly TrayController _tray;
    private readonly SessionRunner _runner;
    private readonly StackPanel _page = new();
    private readonly ScrollViewer _scroll;
    private readonly WrapPanel _nav = new();
    private TextBlock _aiLine = new();
    private TextBlock _connection = new();
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly List<Button> _launchButtons = [];
    private readonly List<(TextBlock Text, Func<string> Read)> _liveText = [];
    private readonly List<(Button Button, Func<bool> Enabled)> _liveButtons = [];
    private readonly Dictionary<string, (Border Main, Border Shadow, TextBlock Label)> _navItems = new();
    private string _section = "Accueil";

    /// <summary>La section affichée si la fenêtre est visible (sinon null) : Phiby s'en sert pour retenir une disposition « devoirs » quand le planning est ouvert.</summary>
    public string? VisibleSection => IsVisible && WindowState != WindowState.Minimized ? _section : null;
    private int _settingsTab;
    private readonly HomeState _home = new();
    private Overview? _overview;
    private IReadOnlyList<TaughtItem> _taught = [];
    private string _taughtSignature = "";
    private string _overviewSignature = "";
    private HomeDashboard? _dashboard;
    private int _ticks;
    private string _planSignature = "";
    private bool _exit;

    public HomeWindow(TrayController tray, SessionRunner runner)
    {
        _tray = tray;
        _runner = runner;
        Title = "Nemo";
        Width = 1180; Height = 860; MinWidth = 860; MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Charte.StyleWindow(this);
        Background = Charte.PageBrush;

        _page.Margin = new Thickness(32, 20, 32, 32);
        _scroll = new ScrollViewer { Content = _page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Content = BuildRoot();
        Charte.ThemeChanged += OnThemeChanged;

        Closing += (_, e) => { if (!_exit) { e.Cancel = true; Hide(); } };
        Closed += (_, _) => _refresh.Stop();
        _refresh.Tick += (_, _) => Refresh();
        // Fermer la fenêtre la cache seulement : sans cette pause, le minuteur tournait toutes les 2 s pour rien et relisait les chiffres
        // (réseau) chaque minute, toute la journée, fenêtre fermée. Rouverte, elle se remet à jour tout de suite (voir Open).
        IsVisibleChanged += (_, _) => { if (IsVisible) _refresh.Start(); else _refresh.Stop(); };
        AiRuntime.Changed += OnAiChanged;
        Navigate("Accueil");
    }

    // ------------------------------------------------------------------ en-tête (logo, navigation en pastilles, état)

    private UIElement BuildRoot()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var field = new CharField();
        Grid.SetRowSpan(field, 2);
        root.Children.Add(field); // le fond en caractères, derrière tout
        root.Children.Add(BuildHeader());
        Grid.SetRow(_scroll, 1);
        root.Children.Add(_scroll);
        return root;
    }

    /// <summary>Le thème d'écran a changé : fond, en-tête et page courante se redessinent tout de suite.</summary>
    private void OnThemeChanged() => Dispatcher.BeginInvoke(() =>
    {
        try
        {
            Charte.StyleWindow(this);
            Background = Charte.PageBrush;
            if (Content is Grid old) old.Children.Remove(_scroll);
            Content = BuildRoot();
            Navigate(_section);
        }
        catch (Exception ex)
        {
            Log.Error("Accueil : le changement de thème a échoué.", ex);
        }
    });

    /// <summary>Comme le canvas : le logo « nem● », la navigation en pastilles (la page courante en jaune, ombre dure), puis l'état de l'IA et de la connexion.</summary>
    private UIElement BuildHeader()
    {
        _navItems.Clear();
        // Au changement de thème l'en-tête est reconstruit : la rangée de pastilles (champ persistant) doit quitter l'ancien en-tête avant d'entrer dans le nouveau.
        if (_nav.Parent is Panel oldParent) oldParent.Children.Remove(_nav);
        _nav.Children.Clear();
        _nav.VerticalAlignment = VerticalAlignment.Center;
        foreach (var section in Sections) _nav.Children.Add(NavItem(section));

        var bar = new Grid { Margin = new Thickness(32, 18, 28, 4) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var logo = Charte.Logo(30);
        logo.Margin = new Thickness(0, 0, 24, 0);
        logo.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(logo);
        Grid.SetColumn(_nav, 1);
        bar.Children.Add(_nav);

        _aiLine = StatusText(300);
        _connection = StatusText(280);
        var status = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 640 };
        status.Children.Add(StatusPill(_aiLine));
        status.Children.Add(StatusPill(_connection));
        Grid.SetColumn(status, 2);
        bar.Children.Add(status);
        PaintNav();
        UpdateAiLine();
        _connection.Text = ConnectionLine();
        return bar;
    }

    private static TextBlock StatusText(double maxWidth) => new()
    {
        FontFamily = Charte.Body, FontSize = 13, Foreground = Charte.InkBrush, MaxWidth = maxWidth, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
    };

    private static Border StatusPill(TextBlock text) => new Border
    {
        Child = text, Background = Charte.CardBrush, BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(Charte.Stroke),
        Padding = new Thickness(14, 5, 14, 6), Margin = new Thickness(6, 2, 0, 2)
    }.Round();

    private UIElement NavItem(Section section)
    {
        var label = new TextBlock { Text = section.Name, FontFamily = Charte.Body, FontSize = 14, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
        var main = new Border
        {
            Child = label, Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, Charte.ShadowX, Charte.ShadowY), Cursor = Cursors.Hand,
            BorderThickness = new Thickness(Charte.Stroke), BorderBrush = Brushes.Transparent, Background = Brushes.Transparent
        }.Round();
        var shadow = new Border { Margin = new Thickness(Charte.ShadowX, Charte.ShadowY, 0, 0), Background = Charte.B(Charte.ShadowColor), Visibility = Visibility.Collapsed }.Round();
        var host = new Grid { Margin = new Thickness(0, 0, 4, 4) };
        host.Children.Add(shadow);
        host.Children.Add(main);
        main.Activatable(() => Navigate(section.Name), section.Name, radius: 20);
        main.MouseEnter += (_, _) => { if (_section != section.Name) main.Background = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)); };
        main.MouseLeave += (_, _) => { if (_section != section.Name) main.Background = Brushes.Transparent; };
        _navItems[section.Name] = (main, shadow, label);
        return host;
    }

    private void PaintNav()
    {
        foreach (var (name, item) in _navItems)
        {
            var on = name == _section;
            item.Main.Background = on ? Charte.B(Charte.Jaune) : Brushes.Transparent;
            item.Main.BorderBrush = on ? Charte.LineBrush : Brushes.Transparent;
            item.Label.Foreground = on ? Charte.FixedInkBrush : Charte.InkBrush;
            item.Shadow.Visibility = on && Charte.HasShadow ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ------------------------------------------------------------------ ouverture

    public void Open()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        _ = RefreshOverviewAsync();
        _ = RefreshTaughtAsync();
        Refresh(); Activate(); NativeMethods.ForceForeground(new System.Windows.Interop.WindowInteropHelper(this).Handle);
    }

    public void Exit() { _exit = true; AiRuntime.Changed -= OnAiChanged; Charte.ThemeChanged -= OnThemeChanged; Close(); }

    /// <summary>Ouvre la fenêtre sur une section précise : « Phiby », « Réglages », ou « Réglages:ia » / « Réglages:site » / « Réglages:systeme » pour un onglet.</summary>
    public void OpenSection(string target)
    {
        Open();
        var parts = target.Split(':', 2);
        if (!Sections.Any(s => s.Name == parts[0])) return;
        if (parts[0] == "Réglages" && parts.Length == 2)
            _settingsTab = parts[1] switch { "ia" => 1, "site" => 1, "apparence" => 2, "systeme" => 3, _ => 0 };
        Navigate(parts[0]);
    }

    /// <summary>Aperçu de développement (NEMO_SHOT_HOME) : va sur une section, attend la fin des animations, écrit la fenêtre en PNG.</summary>
    public async Task ShotAsync(string path, string section, int delayMs)
    {
        OpenSection(section);
        await Task.Delay(delayMs);
        var root = (FrameworkElement)Content;
        var w = (int)Math.Ceiling(root.ActualWidth);
        var h = (int)Math.Ceiling(root.ActualHeight);
        var bmp = new RenderTargetBitmap(w * 2, h * 2, 192, 192, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var dc = back.RenderOpen()) dc.DrawRectangle(Background, null, new Rect(0, 0, w, h));
        back.Transform = new ScaleTransform(2, 2);
        bmp.Render(back);
        bmp.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using (var file = File.Create(path)) encoder.Save(file);
        Log.Info("Capture de la fenêtre principale écrite : " + path);
    }

    /// <summary>Un compte ajouté, une migration faite… : l'état de l'IA dans la barre latérale suit tout de suite (les pages se redessinent par leurs propres boutons).</summary>
    private void OnAiChanged() => Dispatcher.BeginInvoke(UpdateAiLine);

    private void Navigate(string section)
    {
        _section = section;
        _page.Children.Clear(); _launchButtons.Clear(); _liveText.Clear(); _liveButtons.Clear(); _dashboard = null;
        PaintNav();
        switch (section)
        {
            case "Accueil": Home(); break;
            case "Ma séance": Session(); break;
            case "Phiby": PhibySection(); break;
            case "Jacob": JacobSection(); break;
            case "Planning": Planning(); break;
            case "Distractions": Protection(); break;
            case "Réglages": Settings(); break;
        }
        Refresh();
        // Apparition en cascade : chaque bloc de la page monte l'un après l'autre (rien ne bloque : les boutons répondent tout de suite).
        Motion.Cascade(_page.Children.Cast<UIElement>().Take(12), 55);
        _scroll.ScrollToTop();
    }

    private Color SectionColor => Sections.First(s => s.Name == _section).Color;

    private void Heading(string title, string subtitle)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(Charte.Title(title, 32));
        _page.Children.Add(line);
        var bar = Charte.AccentBar(SectionColor);
        bar.Margin = new Thickness(0, 10, 0, 0);
        _page.Children.Add(bar);
        var description = Charte.Body14(subtitle, muted: true);
        description.Margin = new Thickness(0, 12, 0, 26);
        description.MaxWidth = 760;
        description.HorizontalAlignment = HorizontalAlignment.Left;
        _page.Children.Add(description);
    }

    private Button Action(string text, System.Action onClick, bool launch = false, bool primary = false)
    {
        var button = Charte.MakeButton(text, primary ? ButtonKind.Primary : ButtonKind.Secondary);
        button.Margin = new Thickness(0, 12, 8, 0);
        button.Click += (_, _) => { if (!launch || !_runner.IsLocked) onClick(); };
        if (launch) _launchButtons.Add(button);
        return button;
    }

    private UIElement Card(string title, string description, UIElement? action = null, Color? fill = null) => Ui.Panel(title, description, action, fill);

    private TextBlock Live(Func<string> read)
    {
        var text = Charte.Body14(read());
        text.Margin = new Thickness(0, 8, 0, 8);
        _liveText.Add((text, read));
        return text;
    }

    // ------------------------------------------------------------------ pages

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
            OpenSite: route => _tray.OnOpenSite?.Invoke(route),
            OpenPhiby: () => _tray.OnOpenPhiby?.Invoke(),
            OpenJacob: () => _tray.OnOpenJacob?.Invoke(),
            OpenSettings: tab => OpenSection("Réglages:" + tab),
            AskPhiby: question => _tray.OnAskPhiby?.Invoke(question),
            UpdateNow: () => _tray.OnUpdateNow?.Invoke(),
            OpenGenerated: url => _runner.OpenReadySession(url),
            RetryGeneration: () => _ = _runner.StartFreeSessionAsync(BuildReason.FreeNormal, _home.Minutes, Subject(), Seen()),
            DataLine: _runner.DataStateLine),
            _home, _tray.NextSessionText, () => _runner.IsLocked, _taught, () => _tray.PhibyHotkeyText());
        _page.Margin = new Thickness(32, 24, 28, 32);
        _page.Children.Add(dashboard.Build());
        _launchButtons.AddRange(dashboard.LaunchButtons);
        _dashboard = dashboard;
    }

    private void Session()
    {
        _page.Margin = new Thickness(36, 28, 36, 32);
        Heading("Ma séance", "Discute avec ton assistant, prépare un contrôle ou passe un examen blanc.");
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        UIElement Tile(string title, string text, UIElement? action, Color fill)
        {
            var panel = Ui.Panel(title, text, action, fill, 14);
            panel.Margin = new Thickness(0, 0, 14, 14);
            return panel;
        }
        grid.Children.Add(Tile("Conversation libre", "Ouvre ton assistant sans rien lui envoyer. Les liens et boutons vers tes exercices restent actifs, même après un retour à l'assistant.",
            Action("Ouvrir mon assistant", () => _tray.OnOpenAssistant?.Invoke(), launch: true, primary: true), Charte.Corail));
        grid.Children.Add(Tile("Jacob, tes devoirs", "Ta liste de devoirs EcoleDirecte au bord de l'écran, un plan en étapes, de l'aide par paliers et une relecture par l'IA quand tu as fini. Il ne fait jamais le devoir à ta place.",
            Action("Ouvrir mes devoirs", () => _tray.OnOpenJacob?.Invoke()), Charte.Ciel));
        grid.Children.Add(Tile("Phiby, ton compagnon", "Une question en travaillant ? Le raccourci ouvre un panneau sur le côté de l'écran : il regarde ce que tu autorises et t'aide étape par étape.",
            Action("Ouvrir Phiby", () => _tray.OnOpenPhiby?.Invoke()), Charte.Rose));
        grid.Children.Add(Tile("Préparer un contrôle", "Déclare ton contrôle (matière et date) : Nemo te prépare un plan, quelques minutes par jour, plus léger la veille.",
            Action("Mes contrôles", () => _tray.OnOpenSite?.Invoke("controles")), Charte.Vert));
        grid.Children.Add(Tile("Examen blanc", "Un QCM chronométré, sans correction avant la fin, puis ta note sur 20. Lance-le depuis la page de tes contrôles.",
            Action("Ouvrir mes contrôles", () => _tray.OnOpenSite?.Invoke("controles")), Charte.Jaune));
        grid.Children.Add(Tile("Ma semaine", "Ce qui a avancé, ce qu'il reste à consolider. Individuel : jamais de comparaison avec les autres.",
            Action("Voir mon bilan", () => _tray.OnOpenSite?.Invoke("bilan")), Charte.Ciel));
        grid.Children.Add(Tile("Un autre compte pour construire tes séances", "Un compte ChatGPT à court de crédit ou à reconnecter ? Ajoute-en un autre : Nemo passe tout seul au suivant, sans rien interrompre.",
            Action("Connecter un autre compte", () => AiSettingsUi.ConnectAnotherAccount(this, () => { _ = Dispatcher.BeginInvoke(() => { }); })), Charte.Rose));
        _page.Children.Add(grid);
    }

    private void PhibySection()
    {
        _page.Margin = new Thickness(36, 28, 36, 32);
        Heading("Phiby", "Ton compagnon de révision : un raccourci, un panneau sur le côté de l'écran, et un prof qui t'aide sans que tu aies à rien recopier.");
        _page.Children.Add(AiSettingsUi.PhibyPage(() => _tray.OnOpenPhiby?.Invoke(), () => OpenSection("Réglages:ia")));
    }

    private void JacobSection()
    {
        _page.Margin = new Thickness(36, 28, 36, 32);
        Heading("Jacob", "Ton mode Devoirs : ta liste EcoleDirecte au bord de l'écran, un plan, de l'aide par paliers et une relecture quand tu as fini.");
        _page.Children.Add(Jacob.JacobSettingsUi.Page(() => _tray.OnOpenJacob?.Invoke()));
    }

    private void Planning()
    {
        _page.Margin = new Thickness(36, 28, 36, 32);
        Heading("Ton planning", "Les prochaines séances, synchronisées avec ton profil Nemo.");
        _page.Children.Add(Live(_tray.NextSessionText));
        var sessions = _runner.UpcomingSessions;
        _planSignature = string.Join('|', sessions.Select(s => $"{s.Id}:{s.EndsAt}"));
        if (sessions.Count == 0) _page.Children.Add(Card("Aucune séance à venir", "Actualise le planning ou ajoute une séance depuis ton planning Nemo.", null, Charte.Ciel));
        // Une couleur par JOUR (les séances d'un même jour se ressemblent, deux jours voisins se distinguent d'un coup d'œil).
        var cycle = new[] { Charte.Ciel, Charte.Jaune, Charte.Rose, Charte.Vert, Charte.Corail };
        var dayColors = new Dictionary<DateOnly, Color>();
        foreach (var session in sessions)
        {
            var day = DateOnly.FromDateTime(session.StartsAt.ToLocalTime().DateTime);
            if (!dayColors.TryGetValue(day, out var tint)) dayColors[day] = tint = cycle[dayColors.Count % cycle.Length];
            // Badge « Vacances » : la session vient du mode vacances de /planning (nom donné à la session si elle en a un).
            UIElement? badge = null;
            if (session.Holiday)
            {
                var pills = new WrapPanel();
                pills.Children.Add(Charte.Pill("Vacances", Charte.Vert));
                if (!string.IsNullOrWhiteSpace(session.Label) && !string.Equals(session.Label, "Vacances", StringComparison.OrdinalIgnoreCase))
                    pills.Children.Add(new TextBlock { Text = session.Label, FontFamily = Charte.Body, FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Charte.FixedInkBrush, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                badge = pills;
            }
            var card = Ui.Panel(session.StartsAt.ToLocalTime().ToString("dddd dd MMMM · HH:mm"), $"{session.Minutes} minutes · jusqu'à {session.EndsAt.ToLocalTime():HH:mm}", badge, tint, 12);
            _page.Children.Add(card);
        }
        var row = new WrapPanel();
        row.Children.Add(Action("Modifier mon planning", () => _tray.OnOpenPlanning?.Invoke(), launch: true, primary: true));
        row.Children.Add(Action("Actualiser", () => _tray.OnRefresh?.Invoke()));
        _page.Children.Add(row);
    }

    /// <summary>La carte « Blocage pendant les séances » : l'interrupteur unique (réglage du serveur). Isolée pour l'aperçu (--preview blocage).</summary>
    internal static UIElement SessionLockPanel(Func<bool> current, Func<bool, Task<(bool Ok, string? Error)>> save)
    {
        var sessionLock = new StackPanel();
        // UN interrupteur, celui du site (Moi et Planning) : il s'écrit sur le serveur, ce PC le suit. Éteint par défaut.
        var optIn = new CheckBox { Content = "Bloquer le PC pendant mes séances", IsChecked = current(), Foreground = Charte.InkBrush, FontFamily = Charte.Body, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 4, 0, 4) };
        var lockNote = Ui.Hint("", 4);
        var changing = false;
        async void Change(bool value)
        {
            if (changing) return;
            changing = true;
            optIn.IsEnabled = false;
            lockNote.Text = "";
            var (ok, error) = await save(value);
            if (!ok) { optIn.IsChecked = !value; lockNote.Text = error ?? "Le réglage n'a pas changé."; }
            optIn.IsEnabled = true;
            changing = false;
        }
        optIn.Checked += (_, _) => Change(true);
        optIn.Unchecked += (_, _) => Change(false);
        sessionLock.Children.Add(optIn);
        sessionLock.Children.Add(Ui.Hint("Ton PC se bloque pendant ta séance, 30 minutes au plus. Si le blocage ne peut pas se poser, la séance s'ouvre quand même. C'est le même réglage que sur le site.", 8));
        sessionLock.Children.Add(lockNote);
        return Ui.Panel("Blocage pendant les séances", null, sessionLock);
    }

    private void Protection()
    {
        _page.Margin = new Thickness(36, 28, 36, 32);
        Heading("Blocage des distractions", "Mode concentration, jeux et sites bloqués pendant tes séances, et limites de temps sur ce PC.");
        _page.Children.Add(SessionLockPanel(() => _runner.SessionLockOptIn, _runner.SetSessionLockAsync));
        var focus = new StackPanel();
        focus.Children.Add(Live(() => string.IsNullOrEmpty(_tray.FocusStatusText()) ? "Aucun mode concentration actif." : _tray.FocusStatusText()));
        var bypass = Action("Utiliser un bypass de 5 minutes", () => { if (_tray.BypassState().Enabled) _tray.OnBypass?.Invoke(); });
        _liveButtons.Add((bypass, () => !string.IsNullOrEmpty(_tray.FocusStatusText()) && _tray.BypassState().Enabled));
        focus.Children.Add(bypass);
        focus.Children.Add(Live(() => _tray.BypassState().Text));
        _page.Children.Add(Ui.Panel("Mode concentration", "École : seules les apps autorisées restent ouvertes. Maison : les sites qui distraient sont bloqués.", focus, Charte.Vert));
        var limits = new StackPanel();
        limits.Children.Add(Live(() => string.IsNullOrEmpty(_tray.LimitsStatusText()) ? "Aucune limite quotidienne configurée." : _tray.LimitsStatusText()));
        _page.Children.Add(Ui.Panel("Limites quotidiennes", "Un temps maximum par jour sur un site ou une app.", limits));
        var row = new WrapPanel();
        row.Children.Add(Action("Gérer les protections", () => _runner.OpenFocus(), launch: true, primary: true));
        _page.Children.Add(row);
    }

    // ------------------------------------------------------------------ réglages (par onglets)

    private void Settings()
    {
        _page.Margin = new Thickness(36, 28, 36, 32);
        Heading("Réglages", "Ton profil, l'IA, l'apparence et le système. Phiby et le blocage ont leur propre page.");
        _page.Children.Add(Ui.Segmented(SettingsTabs, _settingsTab, index => { _settingsTab = index; BuildSettingsBody(); }, Charte.Jaune, 15));
        _settingsBody.Children.Clear();
        _page.Children.Add(_settingsBody);
        BuildSettingsBody();
    }

    private readonly StackPanel _settingsBody = new();

    private void BuildSettingsBody()
    {
        _settingsBody.Children.Clear();
        _launchButtons.RemoveAll(b => !_page.IsAncestorOf(b));
        switch (_settingsTab)
        {
            case 0: SettingsProfile(); break;
            case 1: _settingsBody.Children.Add(Ui.GroupTitle("Qui construit mes séances", Charte.Ciel)); SettingsAi(); _settingsBody.Children.Add(Ui.GroupTitle("Assistant du site", Charte.Corail)); SettingsSite(); break;
            case 2: _settingsBody.Children.Add(Ui.GroupTitle("Apparence", Charte.Jaune)); _settingsBody.Children.Add(AppearanceSettingsUi.Build(() => BuildSettingsBody())); break;
            default: SettingsSystem(); break;
        }
        Motion.Cascade(_settingsBody.Children.Cast<UIElement>().Take(8), 45);
    }

    private void SettingsProfile()
    {
        _settingsBody.Children.Add(Ui.GroupTitle("Profil et connexion", Charte.Ciel));
        var content = new StackPanel();
        content.Children.Add(Action("Modifier la connexion", () => _tray.OnSettings?.Invoke(), primary: true));
        _settingsBody.Children.Add(Ui.Panel("Connexion au profil Nemo", "Ce qui relie cette app à ton planning et à tes exercices. Le plus simple : le code de liaison affiché sur le site.", content, Charte.Ciel));
        var status = new StackPanel();
        status.Children.Add(Live(_tray.StatusText));
        _settingsBody.Children.Add(Ui.Panel("État de la connexion", null, status));
        _settingsBody.Children.Add(Ui.GroupTitle("EcoleDirecte", Charte.Ciel));
        _settingsBody.Children.Add(EcoleDirecte.EdSettingsUi.Panel());
    }

    private void SettingsAi()
    {
        if (AiSettingsUi.MigrationCard(this, () => BuildSettingsBody()) is { } migration) _settingsBody.Children.Add(migration);
        _settingsBody.Children.Add(AiSettingsUi.SessionProviderCard());
        _settingsBody.Children.Add(Action("Connecter un autre compte", () => AiSettingsUi.ConnectAnotherAccount(this, () => BuildSettingsBody())));
        _settingsBody.Children.Add(AiSettingsUi.ProvidersSection(this, () => BuildSettingsBody()));
    }

    private void SettingsSite()
    {
        // L'assistant du site (Claude / ChatGPT) : le mode historique, qui reste le repli des fournisseurs natifs.
        var pick = new StackPanel();
        pick.Children.Add(Ui.Segmented(["Claude", "ChatGPT"], AssistantSite.Current == AssistantSite.Claude ? 0 : 1,
            i => { _tray.OnAssistantChanged?.Invoke(i == 0 ? AssistantSite.Claude : AssistantSite.ChatGpt); UpdateAiLine(); }, AssistantSite.Current == AssistantSite.Claude ? Charte.Corail : Charte.Vert));
        pick.Children.Add(Ui.Hint("L'assistant du site travaille dans sa page web, que Nemo pilote. Il construit tes séances quand aucun fournisseur d'IA n'est choisi (onglet « IA et comptes »), et sert de repli si un fournisseur échoue.", 0));
        var buttons = Ui.Buttons(Action("Se connecter à l'assistant", () => _tray.OnConnectClaude?.Invoke(), launch: true), Action("Ajouter Nemo à ChatGPT", () => _tray.OnAddToChatGpt?.Invoke(), launch: true));
        pick.Children.Add(buttons);
        _settingsBody.Children.Add(Ui.Panel("Assistant du site", null, pick));
        _settingsBody.Children.Add(Ui.Advanced("Réglages avancés", _advancedOpen, open => _advancedOpen = open, ModelCard(), Card("Connecteur : tout en automatique",
            "Claude et ChatGPT demandent une confirmation pour chaque outil qui ÉCRIT. Une seule fois, dans les réglages du connecteur Nemo de ton assistant (Autorisations des outils), mets « Toujours autoriser » sur : " +
            "publish_session, publish_exercise, update_progression, declare_exam, finish_exam_scan. Les autres outils (lecture, brief, plan) sont déjà automatiques. Sans ça, une session ou la détection des contrôles en arrière-plan attend ton clic.",
            null, Charte.Ciel)));
    }

    /// <summary>« Réglages avancés » déplié ou non : gardé quand la page se redessine (changement d'onglet, compte ajouté).</summary>
    private bool _advancedOpen;

    private void SettingsSystem()
    {
        _settingsBody.Children.Add(Ui.GroupTitle("Système", Charte.Vert));
        var system = new StackPanel();
        var automatic = new CheckBox { Content = "Démarrer Nemo avec Windows", IsChecked = Autostart.IsEnabled(), Foreground = Charte.InkBrush, FontFamily = Charte.Body };
        automatic.Click += (_, _) =>
        {
            try { Autostart.Set(automatic.IsChecked == true); _tray.OnAutostartChanged?.Invoke(automatic.IsChecked == true); }
            catch (Exception ex) { automatic.IsChecked = Autostart.IsEnabled(); _tray.Notify("Nemo", UserMessage.Sentence("Démarrage automatique impossible", ex)); }
        };
        system.Children.Add(automatic);
        var reduce = new CheckBox { Content = "Réduire les animations (Nemo et Phiby)", IsChecked = LocalPrefs.Current.ReduceMotion, Foreground = Charte.InkBrush, FontFamily = Charte.Body, Margin = new Thickness(0, 14, 0, 0) };
        reduce.Click += (_, _) => LocalPrefs.Update(p => p with { ReduceMotion = reduce.IsChecked == true });
        system.Children.Add(reduce);
        system.Children.Add(Ui.Hint(Motion.Enabled
            ? "Les animations suivent Windows (Paramètres → Accessibilité → Effets d'animation) et le mode confort de ton profil."
            : "Les animations sont coupées (réglage Windows ou mode confort « mouvement réduit »).", 14));
        _settingsBody.Children.Add(Ui.Panel("Système", null, system));
        var longPrompts = new CheckBox { Content = "Utiliser les prompts longs (si les commandes /nemo-prompt ne marchent pas)", IsChecked = _tray.LongPromptsState(), Foreground = Charte.InkBrush, FontFamily = Charte.Body };
        longPrompts.Click += (_, _) => _tray.OnLongPrompts?.Invoke(longPrompts.IsChecked == true);
        _settingsBody.Children.Add(Ui.Advanced("Réglages avancés", _advancedOpen, open => _advancedOpen = open,
            Ui.Panel("Assistant du site", null, longPrompts),
            Ui.Panel("Diagnostic", "Pour demander de l'aide : version, dernière synchro et dernières erreurs. Les jetons et clés en sont retirés avant la copie.", DiagnosticBox())));
        var about = new StackPanel();
        about.Children.Add(Charte.Body14("Version " + (UpdateState.Installed ?? "locale")));
        about.Children.Add(Action("Revoir les nouveautés", () => WhatsNew.Review(this)));
        about.Children.Add(Action("Quitter Nemo", () => _tray.OnQuit?.Invoke(), launch: true));
        _settingsBody.Children.Add(Ui.Panel("À propos", null, about));
    }

    private UIElement DiagnosticBox()
    {
        string Report() => NemoPc.Core.Startup.DiagnosticReport.Build(UpdateState.Installed, _runner.LastSyncText, _runner.LastSyncError, Log.Recent, DateTimeOffset.Now);
        var box = new StackPanel();
        var text = new TextBox { Text = Report(), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MinHeight = 140, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = Charte.Mono, FontSize = 12 };
        Charte.StyleField(text);
        box.Children.Add(text);
        var status = new Border { Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        var copy = Action("Copier le diagnostic", () =>
        {
            text.Text = Report();
            try { Clipboard.SetText(text.Text); Charte.SetStatus(status, StatusKind.Ok, "Copié : colle-le dans ton message."); }
            catch (System.Runtime.InteropServices.COMException) { Charte.SetStatus(status, StatusKind.Error, "Le presse-papiers est occupé : réessaie."); }
        }, launch: false);
        var refresh = Action("Actualiser", () => text.Text = Report(), launch: false);
        var row = Ui.Buttons(copy, refresh);
        row.Margin = new Thickness(0, 10, 0, 0);
        box.Children.Add(row);
        box.Children.Add(status);
        return box;
    }

    /// <summary>Le modèle demandé à l'assistant du site (et l'effort chez Claude), et ce qui tourne en arrière-plan avec le plus petit modèle.</summary>
    private UIElement ModelCard()
    {
        var box = new StackPanel();
        box.Children.Add(Ui.Hint("Choisi dans le menu de l'assistant avant d'écrire ta demande. « Par défaut » ne change rien. Si la page de l'assistant change, le choix est simplement ignoré (voir le journal).", 0));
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
        return Ui.Panel("Modèle de l'assistant du site", null, box);
    }

    private static UIElement Choice(string label, string[] values, string[] labels, string current, System.Action<string> onChange)
    {
        var combo = new ComboBox { FontFamily = Charte.Body, FontSize = 15, MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        for (var i = 0; i < values.Length; i++) combo.Items.Add(new ComboBoxItem { Content = labels[i], Tag = values[i] });
        combo.SelectedIndex = Math.Max(0, Array.IndexOf(values, current));
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem { Tag: string v }) onChange(v); };
        var row = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        row.Children.Add(Charte.Caption(label));
        row.Children.Add(combo);
        return row;
    }

    // ------------------------------------------------------------------ données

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

    /// <summary>Le décor de la fête : la progression du site (jamais bloquant : sans réponse, la copie locale reste).</summary>
    private async Task<bool> RefreshDecorAsync()
    {
        if (AppThemes.ActiveFestive is null) return false;
        try
        {
            return DecorView.Absorb(await _runner.GetDecorProgressAsync());
        }
        catch (NemoApiException ex)
        {
            Log.Warn("Progression du décor non lue : " + ex.Message);
            return false;
        }
    }

    /// <summary>Relit les chiffres de l'accueil ; l'accueil ne se redessine que si quelque chose a changé (sinon la saisie en cours serait perdue).</summary>
    private async Task RefreshOverviewAsync()
    {
        var decorChanged = await RefreshDecorAsync();
        try
        {
            var overview = await _runner.GetOverviewAsync();
            AppThemes.SetStreak(overview.StreakDays); // la série débloque les thèmes (le thème d'écran suit)
            if (overview.Signature == _overviewSignature && _overview is not null && !decorChanged) return;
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

    /// <summary>L'état de l'IA en une ligne : qui construit les sessions, combien de comptes, et le repli.</summary>
    private void UpdateAiLine()
    {
        var provider = AiRuntime.SessionProviderIfNative();
        var accounts = provider is null ? 0 : AiRuntime.Prefs.Ordered(provider.Id).Count(AiRuntime.AccountReady);
        var noneConnected = provider is null && !AiRuntime.Prefs.SiteOnly;
        _aiLine.Text = provider is null
            ? (noneConnected ? $"IA : aucune connectée (séances par le site {AssistantSite.Current.Label})" : $"IA : site {AssistantSite.Current.Label}")
            : $"IA : {provider.Label.Split(' ')[0]} · {accounts} compte{(accounts > 1 ? "s" : "")}";
        _aiLine.ToolTip = provider is null
            ? (noneConnected ? "Aucune IA n'est connectée : connecte OpenAI, Claude (clé d'API) ou Gemini dans Réglages → IA et comptes pour que tes séances se préparent toutes seules." : "Les séances sont construites par l'assistant du site (choix « Site seulement »).")
            : $"Repli : les autres IA connectées, puis le site {AssistantSite.Current.Label}";
    }

    private string ConnectionLine() => _tray.StatusText().Replace("\n", " · ") + " · v" + (UpdateState.Installed ?? "locale");

    private void Refresh()
    {
        UpdateAiLine();
        _connection.Text = ConnectionLine();
        _connection.ToolTip = _tray.StatusText() + "\nversion " + (UpdateState.Installed ?? "locale");
        foreach (var button in _launchButtons) button.IsEnabled = !_runner.IsLocked;
        foreach (var (button, enabled) in _liveButtons) button.IsEnabled = enabled();
        foreach (var (text, read) in _liveText) text.Text = read();
        _dashboard?.Tick();
        if (++_ticks % 30 == 0) _ = RefreshOverviewAsync(); // une minute : les chiffres de l'accueil
        if (_ticks % 150 == 0) _ = RefreshTaughtAsync(); // cinq minutes : le cahier de texte
        if (_section == "Planning" && _planSignature != string.Join('|', _runner.UpcomingSessions.Select(s => $"{s.Id}:{s.EndsAt}"))) Navigate("Planning");
    }
}
