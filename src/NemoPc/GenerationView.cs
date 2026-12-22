using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace NemoPc;

/// <summary>
/// L'écran d'attente pendant qu'une session se construit : à gauche le journal des actions réelles de l'assistant (une ligne par action, voir
/// <see cref="NemoPc.Core.Ai.GenerationFeed"/>), à droite le temps écoulé et les deux boutons de secours. Le journal se met à jour ligne par ligne : seule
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
    private readonly string _label;

    /// <summary>« Passer par le site de l'assistant à la place » : abandonner la construction native.</summary>
    public event Action? RevealRequested;

    /// <summary>« Connecter un autre compte » (ajouter un compte ChatGPT quand les autres sont épuisés ou à reconnecter).</summary>
    public event Action? ConnectAccountRequested;

    public GenerationView(string label, string revealText, bool canConnectAccount = true)
    {
        _label = label;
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
        var reveal = Charte.MakeButton(revealText);
        reveal.Click += (_, _) => RevealRequested?.Invoke();
        var buttons = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        reveal.Margin = new Thickness(0, 0, 8, 0);
        buttons.Children.Add(reveal);
        if (canConnectAccount)
        {
            var connect = Charte.MakeButton("Connecter un autre compte");
            connect.Click += (_, _) => ConnectAccountRequested?.Invoke();
            buttons.Children.Add(connect);
        }
        card.Children.Add(buttons);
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
                var existing = (TextBlock)_lines.Children[i];
                if (existing.Text != lines[i]) Colorize(existing, lines[i]);
            }
            else
            {
                var block = new TextBlock { FontFamily = Charte.Mono, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 3) };
                Colorize(block, lines[i]);
                _lines.Children.Add(block);
            }
        }
        while (_lines.Children.Count > lines.Length) _lines.Children.RemoveAt(_lines.Children.Count - 1);
        if (_stickToEnd) _scroll.ScrollToEnd();
    }

    // « 14:04:10 ✓ Publie la séance · 2,1 s » : le symbole (→ ✓ ✗ ⇄ ·) donne la couleur de la ligne.
    private static void Colorize(TextBlock block, string line)
    {
        var symbol = line.Length > 10 && line[2] == ':' && line[5] == ':' ? line[9] : '\0';
        block.Text = line;
        block.Foreground = symbol switch { '✓' => OkBrush, '✗' => FailBrush, '⇄' => SwitchBrush, '·' => Charte.MutedBrush, _ => Charte.InkBrush };
        block.FontWeight = symbol == '✗' ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void UpdateStatus()
    {
        var elapsed = DateTimeOffset.Now - _since;
        _status.Text = $"{_label} prépare tes exercices · {elapsed:m\\:ss}. La séance s'ouvre dès qu'elle est publiée.";
    }
}
