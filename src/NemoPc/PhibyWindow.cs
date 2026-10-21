using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NemoPc.Core.Ai;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>Le choix fait dans le panneau pour la prochaine question (fournisseur, modèle, effort, prof, autorisations).</summary>
internal sealed record PhibyChoice(string Provider, string Model, string Effort, string? Subject, PhibyPermissions Permissions);

/// <summary>
/// Phiby : un panneau fin (1/6 de la largeur de l'écran, toute la hauteur utile) collé au bord droit, toujours au premier plan, qui s'ouvre au raccourci
/// clavier. Ici, seulement l'AFFICHAGE et les choix de l'élève ; la conversation est dans <see cref="PhibyController"/>. Windows exclut ce panneau des
/// captures d'écran : il n'apparaît jamais sur l'image que Phiby envoie au modèle.
/// </summary>
internal sealed class PhibyWindow : Window
{
    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

    private const uint ExcludeFromCapture = 0x11;

    public static readonly string[] EffortValues = ["auto", "low", "medium", "high"];
    private static readonly string[] EffortLabels = ["Auto", "Faible", "Moyen", "Élevé"];

    private readonly ComboBox _provider = Combo();
    private readonly ComboBox _model = Combo(editable: true);
    private readonly ComboBox _effort = Combo();
    private readonly ComboBox _subject = Combo();
    private readonly StackPanel _messages = new();
    private readonly ScrollViewer _scroll;
    private readonly TextBox _input = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 44, MaxHeight = 140, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Button _send = Charte.MakeButton("Envoyer", ButtonKind.Primary);
    private readonly Button _force = Charte.MakeButton("Donne la réponse");
    private readonly Button _stop = Charte.MakeButton("Arrêter");
    private readonly TextBlock _activity = Charte.Caption("");
    private readonly Border _notice = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8) };
    private readonly StackPanel _noticeBody = new();
    private readonly Dictionary<string, Border> _chips = new();
    private PhibyPermissions _permissions = PhibyPermissions.None;
    private bool _loading;
    private bool _busy;
    private AssistantBubble? _live;
    private readonly DispatcherTimer _render = new() { Interval = TimeSpan.FromMilliseconds(90) };

    public event Action<string>? SendRequested;
    public event Action? ForceRequested;
    public event Action? StopRequested;
    public event Action? NewConversationRequested;
    /// <summary>Le fournisseur, le modèle, l'effort ou une autorisation a changé (le contrôleur relit <see cref="Choice"/>).</summary>
    public event Action? ChoiceChanged;

    public PhibyWindow()
    {
        Title = "Phiby";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = true;
        Charte.StyleWindow(this);
        Background = Charte.BgBrush;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                         // en-tête
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                         // choix
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });    // conversation
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                         // avis + activité + saisie

        root.Children.Add(Header());
        var choices = Choices();
        Grid.SetRow(choices, 1);
        root.Children.Add(choices);

        _scroll = new ScrollViewer { Content = _messages, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 0), Padding = new Thickness(12, 4, 12, 4) };
        _messages.Margin = new Thickness(0, 4, 0, 8);
        Grid.SetRow(_scroll, 2);
        root.Children.Add(_scroll);

        var bottom = Bottom();
        Grid.SetRow(bottom, 3);
        root.Children.Add(bottom);

        Content = new Border { BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(2, 0, 0, 0), Child = root };

        _render.Tick += (_, _) => { _render.Stop(); _live?.Flush(); ScrollToEnd(); };
        _provider.SelectionChanged += (_, _) => { if (!_loading) { FillModels(); ChoiceChanged?.Invoke(); } };
        _model.LostFocus += (_, _) => { if (!_loading) ChoiceChanged?.Invoke(); };
        _model.SelectionChanged += (_, _) => { if (!_loading) ChoiceChanged?.Invoke(); };
        _effort.SelectionChanged += (_, _) => { if (!_loading) ChoiceChanged?.Invoke(); };
        _subject.SelectionChanged += (_, _) => { if (!_loading) ChoiceChanged?.Invoke(); };

        SourceInitialized += (_, _) => SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, ExcludeFromCapture);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
        };
        // Fermer = cacher : la conversation et les choix restent là pour la prochaine ouverture.
        Closing += (_, e) => { if (!AllowClose) { e.Cancel = true; Hide(); } };
    }

    public bool AllowClose { get; set; }

    // ------------------------------------------------------------------ construction

    private static ComboBox Combo(bool editable = false) => new()
    {
        FontFamily = Charte.Body, FontSize = 13, IsEditable = editable, Margin = new Thickness(0, 2, 6, 0), MinHeight = 28
    };

    private UIElement Header()
    {
        var bar = new DockPanel { Margin = new Thickness(12, 10, 8, 8) };
        var close = SmallButton("✕", "Cacher Phiby (Échap)", () => Hide());
        var fresh = SmallButton("Nouvelle conversation", "Effacer la conversation", () => NewConversationRequested?.Invoke(), wide: true);
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(fresh, Dock.Right);
        bar.Children.Add(close);
        bar.Children.Add(fresh);
        var title = Charte.Title("Phiby", 22);
        title.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(title);
        return new Border { BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(0, 0, 0, 2), Background = Charte.B(Charte.Rose), Child = Fixed(bar) };
    }

    /// <summary>Sur le bandeau coloré, tout le texte est à l'encre fixe (lisible en clair comme en sombre).</summary>
    private static UIElement Fixed(DockPanel bar)
    {
        foreach (var child in bar.Children.OfType<TextBlock>()) child.Foreground = Charte.FixedInkBrush;
        return bar;
    }

    private static Button SmallButton(string text, string tooltip, Action click, bool wide = false)
    {
        var button = Charte.MakeButton(text);
        button.FontSize = 12;
        button.Padding = wide ? new Thickness(10, 3, 10, 4) : new Thickness(8, 3, 8, 4);
        button.Margin = new Thickness(6, 0, 0, 0);
        button.ToolTip = tooltip;
        button.Click += (_, _) => click();
        return button;
    }

    private UIElement Choices()
    {
        var box = new StackPanel { Margin = new Thickness(12, 8, 6, 6) };

        var row1 = new Grid();
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row1.Children.Add(Labeled("Fournisseur", _provider));
        var effort = Labeled("Effort", _effort);
        _effort.MinWidth = 86;
        Grid.SetColumn(effort, 1);
        row1.Children.Add(effort);
        box.Children.Add(row1);

        var row2 = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
        row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row2.Children.Add(Labeled("Modèle", _model));
        var prof = Labeled("Prof", _subject);
        Grid.SetColumn(prof, 1);
        row2.Children.Add(prof);
        box.Children.Add(row2);

        var chips = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (key, label, color, tip) in new[]
        {
            ("screen", "Écran", Charte.Ciel, "Phiby peut regarder ton écran quand il en a besoin"),
            ("folder", "Dossier", Charte.Jaune, "Phiby peut lire ton dossier de cours (réglages de Phiby)"),
            ("clipboard", "Presse-papiers", Charte.Rose, "Phiby peut lire ce que tu as copié"),
            ("courses", "Cours Nemo", Charte.Corail, "Phiby peut consulter tes cours, notes, devoirs et agenda Nemo")
        })
            chips.Children.Add(Chip(key, label, color, tip));
        box.Children.Add(chips);
        return new Border { BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(0, 0, 0, 1), Child = box };
    }

    private static StackPanel Labeled(string label, Control control)
    {
        var panel = new StackPanel();
        panel.Children.Add(Charte.Caption(label));
        panel.Children.Add(control);
        return panel;
    }

    private Border Chip(string key, string label, System.Windows.Media.Color color, string tooltip)
    {
        var text = new TextBlock { Text = label, FontFamily = Charte.Body, FontSize = 12, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
        var chip = new Border
        {
            Child = text, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(2), Padding = new Thickness(10, 3, 10, 4),
            Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand, ToolTip = tooltip, Tag = color
        };
        chip.MouseLeftButtonUp += (_, _) =>
        {
            _permissions = key switch
            {
                "screen" => _permissions with { Screen = !_permissions.Screen },
                "folder" => _permissions with { Folder = !_permissions.Folder },
                "clipboard" => _permissions with { Clipboard = !_permissions.Clipboard },
                _ => _permissions with { Courses = !_permissions.Courses }
            };
            PaintChips();
            ChoiceChanged?.Invoke();
        };
        _chips[key] = chip;
        return chip;
    }

    private void PaintChips()
    {
        foreach (var (key, chip) in _chips)
        {
            var on = key switch { "screen" => _permissions.Screen, "folder" => _permissions.Folder, "clipboard" => _permissions.Clipboard, _ => _permissions.Courses };
            var color = (System.Windows.Media.Color)chip.Tag;
            chip.Background = on ? Charte.B(color) : Charte.CardBrush;
            chip.BorderBrush = Charte.InkBrush;
            ((TextBlock)chip.Child).Foreground = on ? Charte.FixedInkBrush : Charte.MutedBrush;
            ((TextBlock)chip.Child).Text = ((on ? "✓ " : "") + ((TextBlock)chip.Child).Text.TrimStart('✓', ' '));
        }
    }

    private UIElement Bottom()
    {
        var box = new StackPanel { Margin = new Thickness(12, 6, 12, 12) };
        box.Children.Add(_notice);
        _notice.Child = _noticeBody;
        _activity.Margin = new Thickness(2, 0, 0, 6);
        box.Children.Add(_activity);

        Charte.StyleField(_input);
        _input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                Submit();
            }
        };
        box.Children.Add(_input);

        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        _send.Click += (_, _) => Submit();
        _force.ToolTip = "Je force : donne-moi directement la réponse";
        _force.Click += (_, _) => { if (!_busy) ForceRequested?.Invoke(); };
        _stop.Click += (_, _) => StopRequested?.Invoke();
        _stop.Visibility = Visibility.Collapsed;
        foreach (var b in new[] { _send, _force, _stop }) { b.FontSize = 13; b.Padding = new Thickness(12, 5, 12, 6); b.Margin = new Thickness(0, 0, 6, 6); buttons.Children.Add(b); }
        box.Children.Add(buttons);
        return new Border { BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(0, 1, 0, 0), Child = box };
    }

    private void Submit()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0 || _busy) return;
        _input.Clear();
        SendRequested?.Invoke(text);
    }

    // ------------------------------------------------------------------ choix

    public PhibyChoice Choice => new(
        (_provider.SelectedItem as ComboBoxItem)?.Tag as string ?? AiProviders.OpenAi,
        string.IsNullOrWhiteSpace(_model.Text) ? "" : _model.Text.Trim(),
        EffortValues[Math.Max(0, _effort.SelectedIndex)],
        _subject.SelectedIndex <= 0 ? null : PhibyPrompt.Subjects[_subject.SelectedIndex - 1],
        _permissions);

    /// <summary>Remplit les listes (fournisseurs, modèles, efforts, profs) et pose les valeurs par défaut des réglages.</summary>
    public void Load(PhibyPrefs defaults)
    {
        _loading = true;
        try
        {
            _provider.Items.Clear();
            foreach (var info in AiProviders.Natives)
            {
                // Libellé court : le panneau est étroit (« OpenAI », « Gemini », « Claude API »), « ✕ » = pas connecté.
                var shortName = info.Id switch { AiProviders.OpenAi => "OpenAI", AiProviders.Gemini => "Gemini", _ => "Claude API" };
                _provider.Items.Add(new ComboBoxItem { Content = AiRuntime.IsReady(info.Id) ? shortName : shortName + "  ✕ non connecté", Tag = info.Id });
            }
            _provider.SelectedIndex = Math.Max(0, AiProviders.Natives.ToList().FindIndex(p => p.Id == defaults.Provider));
            FillModels(defaults.Model);
            _effort.Items.Clear();
            for (var i = 0; i < EffortValues.Length; i++) _effort.Items.Add(new ComboBoxItem { Content = EffortLabels[i], Tag = EffortValues[i] });
            _effort.SelectedIndex = Math.Max(0, Array.IndexOf(EffortValues, defaults.Effort));
            _subject.Items.Clear();
            _subject.Items.Add(new ComboBoxItem { Content = "Auto", Tag = "" });
            foreach (var subject in PhibyPrompt.Subjects) _subject.Items.Add(new ComboBoxItem { Content = subject, Tag = subject });
            _subject.SelectedIndex = 0;
            _permissions = defaults.Permissions;
            PaintChips();
        }
        finally
        {
            _loading = false;
        }
    }

    private void FillModels(string? preferred = null)
    {
        var info = AiProviders.Natives.ElementAtOrDefault(Math.Max(0, _provider.SelectedIndex)) ?? AiProviders.OpenAiInfo;
        var wasLoading = _loading;
        _loading = true;
        try
        {
            _model.Items.Clear();
            foreach (var m in info.Models) _model.Items.Add(m.Id);
            _model.Text = preferred is { Length: > 0 } ? preferred : AiRuntime.Prefs.ChoiceFor(info.Id).Model;
        }
        finally
        {
            _loading = wasLoading;
        }
    }

    // ------------------------------------------------------------------ conversation

    public void PlaceOn(Forms.Screen screen)
    {
        var work = screen.WorkingArea;
        var handle = new WindowInteropHelper(this).EnsureHandle();
        var dpi = VisualTreeHelper.GetDpi(this);
        var width = Math.Max(360 * dpi.DpiScaleX, work.Width / 6.0);   // 1/6 de l'écran, sans descendre sous une largeur lisible
        SetPixels(handle, (int)(work.Right - width), work.Top, (int)width, work.Height);
    }

    private void SetPixels(IntPtr handle, int x, int y, int w, int h)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        Left = x / dpi.DpiScaleX;
        Top = y / dpi.DpiScaleY;
        Width = w / dpi.DpiScaleX;
        Height = h / dpi.DpiScaleY;
    }

    public void FocusInput()
    {
        _input.Focus();
        Keyboard.Focus(_input);
    }

    public void Clear()
    {
        _messages.Children.Clear();
        _live = null;
        SetActivity("");
        HideNotice();
    }

    public void AddUser(string text)
    {
        var bubble = new Border
        {
            Background = Charte.B(Charte.Ciel), CornerRadius = new CornerRadius(14, 14, 3, 14), Padding = new Thickness(10, 7, 10, 8),
            Margin = new Thickness(28, 6, 0, 2), HorizontalAlignment = HorizontalAlignment.Right,
            Child = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Charte.FixedInkBrush, FontFamily = Charte.Body, FontSize = 14 }
        };
        _messages.Children.Add(bubble);
        ScrollToEnd();
    }

    public void BeginAssistant()
    {
        _live = new AssistantBubble();
        _messages.Children.Add(_live.Root);
        ScrollToEnd();
    }

    public void AppendAssistant(string delta)
    {
        if (_live is null) BeginAssistant();
        _live!.Text.Append(delta);
        if (!_render.IsEnabled) _render.Start();
    }

    public void EndAssistant()
    {
        _live?.Flush();
        _live = null;
        ScrollToEnd();
    }

    public void SetActivity(string text) => _activity.Text = text;

    public void SetBusy(bool busy)
    {
        _busy = busy;
        _send.IsEnabled = !busy;
        _force.IsEnabled = !busy;
        _stop.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _input.IsEnabled = !busy;
        if (!busy) FocusInput();
    }

    public void ShowNotice(string text, bool error, string? actionLabel = null, Action? action = null)
    {
        _noticeBody.Children.Clear();
        _notice.Background = Charte.B(error ? Charte.Corail : Charte.Jaune);
        _noticeBody.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Charte.FixedInkBrush, FontFamily = Charte.Body, FontSize = 13 });
        if (actionLabel is not null && action is not null)
        {
            var button = Charte.MakeButton(actionLabel);
            button.FontSize = 12;
            button.Margin = new Thickness(0, 6, 0, 0);
            button.Padding = new Thickness(10, 3, 10, 4);
            button.Click += (_, _) => action();
            _noticeBody.Children.Add(button);
        }
        _notice.Visibility = Visibility.Visible;
    }

    public void HideNotice() => _notice.Visibility = Visibility.Collapsed;

    private void ScrollToEnd() => _scroll.ScrollToEnd();

    /// <summary>Une réponse de Phiby : le texte arrive par morceaux, l'affichage est rafraîchi par petits coups (pas à chaque morceau).</summary>
    private sealed class AssistantBubble
    {
        public readonly System.Text.StringBuilder Text = new();
        public readonly Border Root;
        private readonly ContentControl _host = new();

        public AssistantBubble()
        {
            Root = new Border
            {
                Background = Charte.CardBrush, BorderBrush = Charte.InkBrush, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(14, 14, 14, 3),
                Padding = new Thickness(10, 8, 10, 4), Margin = new Thickness(0, 6, 18, 2), Child = _host
            };
        }

        public void Flush() => _host.Content = MiniMarkdown.Render(Text.ToString(), Charte.InkBrush, 14);
    }
}
