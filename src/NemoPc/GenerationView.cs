using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using NemoPc.Core.Ai;

namespace NemoPc;

/// <summary>
/// L'écran d'attente pendant qu'une session se construit : à gauche le journal des actions réelles de l'assistant (une ligne par action, voir
/// <see cref="NemoPc.Core.Ai.GenerationFeed"/>), à droite le temps écoulé et le choix du fournisseur. Le journal se met à jour ligne par ligne : seule
/// une ligne qui change est retouchée, jamais tout le texte.
/// </summary>
internal sealed class GenerationView : Grid
{
    private static readonly Brush OkBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x2E, 0x9E, 0x5B)));
    private static readonly Brush FailBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xD6, 0x45, 0x45)));
    private static readonly Brush SwitchBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xC7, 0x77, 0x00)));

    private readonly StackPanel _lines = new() { Margin = new Thickness(2, 4, 8, 4) };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private string _feedText = "";
    private bool _stickToEnd = true;
    private readonly TextBlock _status = Charte.Body14("", muted: true);
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DateTimeOffset _since = DateTimeOffset.Now;
    private readonly Func<(string? Id, string Label)> _source;
    private readonly Func<IReadOnlyList<ProviderOption>> _options;
    private readonly bool _canConnectAccount;
    private readonly StackPanel _choice = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button _toggle;
    private bool _always;
    private string? _switching;

    /// <summary>Un fournisseur choisi dans la liste (le bool : « Toujours celui-ci »). L'appelant arrête la construction et relance avec lui.</summary>
    public event Action<ProviderOption, bool>? ProviderChosen;

    /// <summary>« Connecter un autre compte » (dernière ligne du choix : ajouter un compte ChatGPT quand les autres sont épuisés ou à reconnecter).</summary>
    public event Action? ConnectAccountRequested;

    /// <param name="source">Qui construit en ce moment (identifiant, nom court) : relu à chaque seconde et à l'ouverture du choix.</param>
    /// <param name="options">Les lignes du choix, relues à chaque ouverture (un compte peut se connecter entre-temps).</param>
    public GenerationView(Func<(string? Id, string Label)> source, Func<IReadOnlyList<ProviderOption>> options, bool canConnectAccount = true)
    {
        _source = source;
        _options = options;
        _canConnectAccount = canConnectAccount;
        Background = Charte.BgBrush;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 280 });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _scroll.Content = _lines;
        _scroll.ScrollChanged += (_, e) =>
        {
            // Suit la fin du journal, sauf si l'élève a remonté pour relire.
            if (e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0) _stickToEnd = _scroll.VerticalOffset >= _scroll.ScrollableHeight - 8;
        };
        var feedHead = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var copy = Charte.MakeButton("Copier le journal");
        copy.Click += (_, _) => { try { Clipboard.SetText(_feedText); } catch (System.Runtime.InteropServices.ExternalException) { } };
        DockPanel.SetDock(copy, Dock.Right);
        feedHead.Children.Add(copy);
        feedHead.Children.Add(Charte.Title("Ce que fait l'assistant", 20));
        var feedBody = new Grid();
        feedBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        feedBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        feedBody.Children.Add(feedHead);
        Grid.SetRow(_scroll, 1);
        feedBody.Children.Add(_scroll);
        var feedCard = Charte.Card3(feedBody, padding: 18);
        feedCard.Margin = new Thickness(24, 24, 12, 24);
        Children.Add(feedCard);

        var card = new StackPanel { Width = 440 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        head.Children.Add(Charte.Logo(30));
        card.Children.Add(head);
        card.Children.Add(Charte.Title("Ta séance prend forme", 28));
        _status.Margin = new Thickness(0, 6, 0, 10);
        card.Children.Add(_status);
        card.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 6, Margin = new Thickness(0, 0, 0, 14), Foreground = Charte.B(Charte.Rose) });
        // Un seul bouton : il ouvre le choix du fournisseur (la liste se déplie dans la carte).
        _toggle = Charte.MakeButton("Changer de fournisseur ▾");
        _toggle.HorizontalAlignment = HorizontalAlignment.Left;
        _toggle.Margin = new Thickness(0, 14, 0, 0);
        _toggle.Click += (_, _) => ToggleChoice();
        card.Children.Add(_toggle);
        card.Children.Add(_choice);
        var holder = Charte.Card3(card, padding: 22, fill: null);
        holder.HorizontalAlignment = HorizontalAlignment.Center;
        holder.VerticalAlignment = VerticalAlignment.Center;
        holder.Margin = new Thickness(12, 24, 24, 24);
        Grid.SetColumn(holder, 1);
        Children.Add(holder);

        _tick.Tick += (_, _) => UpdateStatus();
        IsVisibleChanged += (_, e) =>
        {
            if (IsVisible) { UpdateStatus(); _tick.Start(); }
            else _tick.Stop();
        };
        UpdateStatus();
    }

    private static Brush Frozen(SolidColorBrush brush) { brush.Freeze(); return brush; }

    /// <summary>Le journal (une ligne par action, voir <see cref="NemoPc.Core.Ai.GenerationFeed.Render"/>) : seules les lignes nouvelles ou changées sont touchées.</summary>
    public void SetPreview(string text)
    {
        if (text == _feedText) return;
        _feedText = text;
        var lines = text.Length == 0 ? [] : text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i < _lines.Children.Count)
            {
                var row = (Grid)_lines.Children[i];
                if (row.Tag as string != lines[i]) Colorize(row, lines[i]);
            }
            else
            {
                // Police normale de l'app ; l'heure a sa propre colonne (chiffres tabulaires) : elle reste alignée quelle que soit la police.
                var row = new Grid { Margin = new Thickness(0, 0, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 66 });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var time = new TextBlock { FontFamily = Charte.Body, FontSize = 13.5 };
                System.Windows.Documents.Typography.SetNumeralAlignment(time, FontNumeralAlignment.Tabular);
                var rest = new TextBlock { FontFamily = Charte.Body, FontSize = 14, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(rest, 1);
                row.Children.Add(time);
                row.Children.Add(rest);
                Colorize(row, lines[i]);
                _lines.Children.Add(row);
            }
        }
        while (_lines.Children.Count > lines.Length) _lines.Children.RemoveAt(_lines.Children.Count - 1);
        if (_stickToEnd) _scroll.ScrollToEnd();
    }

    // « 14:04:10 ✓ Publie la séance · 2,1 s » : l'heure à gauche, le reste à droite ; le symbole (→ ✓ ✗ ⇄ ·) donne la couleur de la ligne.
    private static void Colorize(Grid row, string line)
    {
        var timed = line.Length > 10 && line[2] == ':' && line[5] == ':';
        var symbol = timed ? line[9] : '\0';
        var time = (TextBlock)row.Children[0];
        var rest = (TextBlock)row.Children[1];
        row.Tag = line;
        time.Text = timed ? line[..8] : "";
        rest.Text = timed ? line[9..] : line;
        var brush = symbol switch { '✓' => OkBrush, '✗' => FailBrush, '⇄' => SwitchBrush, '·' => Charte.MutedBrush, _ => Charte.InkBrush };
        time.Foreground = Charte.MutedBrush;
        rest.Foreground = brush;
        rest.FontWeight = symbol == '✗' ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void UpdateStatus()
    {
        var elapsed = DateTimeOffset.Now - _since;
        _status.Text = _switching is { } next
            ? $"On passe à {next}… · {elapsed:m\\:ss}"
            : $"{_source().Label} prépare tes exercices · {elapsed:m\\:ss}. La séance s'ouvre dès qu'elle est publiée.";
    }

    /// <summary>Le nouveau fournisseur a pris la main : la ligne d'état redit qui construit, et le choix se rouvre.</summary>
    public void EndSwitch()
    {
        _switching = null;
        _toggle.IsEnabled = true;
        UpdateStatus();
    }

    public void OpenChoice() { if (_choice.Visibility != Visibility.Visible) ToggleChoice(); }

    private void ToggleChoice()
    {
        if (_choice.Visibility == Visibility.Visible) { _choice.Visibility = Visibility.Collapsed; return; }
        BuildChoice();
        _choice.Visibility = Visibility.Visible;
    }

    private void BuildChoice()
    {
        _choice.Children.Clear();
        var always = new CheckBox { Content = "Toujours celui-ci", IsChecked = _always, Foreground = Charte.InkBrush, FontFamily = Charte.Body, FontSize = 14, Margin = new Thickness(10, 0, 0, 6) };
        _choice.Children.Add(always);
        var rows = new List<(Button Button, ProviderOption Option)>();
        foreach (var option in _options())
        {
            var row = Row(option);
            rows.Add((row, option));
            _choice.Children.Add(row);
        }
        // Un site ne se garde pas comme habituel : coché, ces lignes se grisent (« une seule fois »).
        void Sync()
        {
            _always = always.IsChecked == true;
            foreach (var (button, option) in rows)
                if (option.IsSite) { button.IsEnabled = !_always; button.Opacity = _always ? 0.5 : 1; }
        }
        always.Click += (_, _) => Sync();
        Sync();
        if (_canConnectAccount)
        {
            _choice.Children.Add(new Border { Height = 1, Background = Charte.LineBrush, Margin = new Thickness(6, 6, 6, 4) });
            var connect = FlatRow();
            connect.Content = new TextBlock { Text = "Connecter un autre compte", FontFamily = Charte.Body, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Charte.InkBrush };
            connect.Click += (_, _) => { _choice.Visibility = Visibility.Collapsed; ConnectAccountRequested?.Invoke(); };
            _choice.Children.Add(connect);
        }
    }

    private Button Row(ProviderOption option)
    {
        var dim = !option.Ready;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new TextBlock { Text = option.Current ? "●" : "", Foreground = Charte.B(Charte.Action), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        var line = new TextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = Charte.Body, FontSize = 14 };
        line.Inlines.Add(new System.Windows.Documents.Run(option.Label) { FontWeight = FontWeights.SemiBold, Foreground = dim ? Charte.MutedBrush : Charte.InkBrush });
        if (option.Model is { Length: > 0 } model) line.Inlines.Add(new System.Windows.Documents.Run("  " + model) { Foreground = Charte.MutedBrush, FontSize = 13 });
        if (option.Reason is { Length: > 0 } reason) line.Inlines.Add(new System.Windows.Documents.Run("  " + reason) { Foreground = Charte.MutedBrush, FontSize = 13, FontStyle = FontStyles.Italic });
        Grid.SetColumn(line, 1);
        grid.Children.Add(line);
        var button = FlatRow();
        button.Content = grid;
        button.IsEnabled = option.Ready;
        System.Windows.Automation.AutomationProperties.SetName(button, option.Reason is null ? $"{option.Label}{(option.Current ? ", en cours" : "")}" : $"{option.Label}, indisponible : {option.Reason}");
        button.Click += (_, _) =>
        {
            _choice.Visibility = Visibility.Collapsed;
            if (option.Current) return; // déjà lui : rien à relancer
            _switching = option.Label;
            _toggle.IsEnabled = false;
            UpdateStatus();
            ProviderChosen?.Invoke(option, _always && !option.IsSite);
        };
        return button;
    }

    private static Button FlatRow() => new()
    {
        Template = FlatTemplate(), HorizontalContentAlignment = HorizontalAlignment.Stretch, Cursor = System.Windows.Input.Cursors.Hand,
        Background = Brushes.Transparent, Margin = new Thickness(0, 1, 0, 1), FocusVisualStyle = Charte.FocusRing(10)
    };

    private static ControlTemplate FlatTemplate()
    {
        var hover = Charte.Line;
        var tint = $"#33{hover.R:X2}{hover.G:X2}{hover.B:X2}";
        return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>" +
            "<Border x:Name='bd' Background='Transparent' CornerRadius='10' Padding='10,7,10,7'><ContentPresenter HorizontalAlignment='Stretch' VerticalAlignment='Center'/></Border>" +
            $"<ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bd' Property='Background' Value='{tint}'/></Trigger>" +
            $"<Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='bd' Property='Background' Value='{tint}'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");
    }
}

/// <summary>Se désabonner à la fin du bloc (<c>using var</c>).</summary>
internal sealed class Unsubscribe(Action undo) : IDisposable
{
    public void Dispose() => undo();
}
