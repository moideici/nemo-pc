using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace NemoPc;

/// <summary>
/// L'écran d'attente pendant qu'une session se construit : derrière, le texte que le modèle écrit EN DIRECT (lisible, un peu estompé) ; devant, une carte avec le
/// temps écoulé et deux petits jeux pour patienter (des bulles à éclater, des paires à retrouver). Les jeux s'arrêtent dès que l'écran est caché.
/// </summary>
internal sealed class GenerationView : Grid
{
    private static readonly Color[] Fluos = [Charte.Corail, Charte.Jaune, Charte.Vert, Charte.Rose, Charte.Ciel];
    private static readonly Random Rng = new();
    private static int _bubbleRecord;

    private readonly TextBlock _preview = new() { FontFamily = Charte.Mono, FontSize = 15, TextWrapping = TextWrapping.Wrap, Foreground = Charte.InkBrush, Opacity = 0.42, Margin = new Thickness(40, 24, 40, 24) };
    private readonly ScrollViewer _previewScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, IsHitTestVisible = false };
    private readonly TextBlock _status = Charte.Body14("", muted: true);
    private readonly Grid _arena = new() { Height = 270, Width = 500, ClipToBounds = true };
    private readonly TextBlock _score = Charte.Body14("");
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly DateTimeOffset _since = DateTimeOffset.Now;
    private readonly string _label;
    private int _game;
    private int _popped;
    private double _spawn;
    private readonly List<(Ellipse Shape, double Speed, double Sway, double Phase)> _bubbles = [];
    private readonly Canvas _sky = new();
    private int? _flipped;
    private bool _locked;
    private int _matched, _moves;

    public event Action? RevealRequested;

    public GenerationView(string label, string revealText)
    {
        _label = label;
        Background = Charte.BgBrush;
        _previewScroll.Content = _preview;
        Children.Add(_previewScroll);

        var card = new StackPanel { Width = 540 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        head.Children.Add(Charte.Logo(30));
        card.Children.Add(head);
        card.Children.Add(Charte.Title("Ta session prend forme", 28));
        _status.Margin = new Thickness(0, 6, 0, 10);
        card.Children.Add(_status);
        card.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 6, Margin = new Thickness(0, 0, 0, 14), Foreground = Charte.B(Charte.Rose) });
        card.Children.Add(Ui.Segmented(["Bulles", "Paires"], 0, i => { _game = i; StartGame(); }, Charte.Rose));
        _arena.Margin = new Thickness(0, 12, 0, 6);
        card.Children.Add(Charte.Card3(_arena, padding: 0));
        card.Children.Add(_score);
        var reveal = Charte.MakeButton(revealText);
        reveal.Margin = new Thickness(0, 14, 0, 0);
        reveal.HorizontalAlignment = HorizontalAlignment.Left;
        reveal.Click += (_, _) => RevealRequested?.Invoke();
        card.Children.Add(reveal);
        var holder = Charte.Card3(card, padding: 22, fill: null);
        holder.HorizontalAlignment = HorizontalAlignment.Center;
        holder.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(holder);

        _tick.Tick += (_, _) => Step();
        IsVisibleChanged += (_, e) =>
        {
            if (IsVisible) { StartGame(); _tick.Start(); }
            else _tick.Stop();
        };
        UpdateStatus();
    }

    /// <summary>Le texte lisible de ce que le modèle écrit (voir <see cref="NemoPc.Core.Ai.StreamPreview"/>).</summary>
    public void SetPreview(string text)
    {
        _preview.Text = text;
        _previewScroll.ScrollToEnd();
    }

    private void UpdateStatus()
    {
        var elapsed = DateTimeOffset.Now - _since;
        _status.Text = $"{_label} prépare tes exercices · {elapsed:m\\:ss}. La séance s'ouvre dès qu'elle est publiée.";
    }

    private void StartGame()
    {
        _arena.Children.Clear();
        _bubbles.Clear();
        _sky.Children.Clear();
        _popped = 0;
        _matched = _moves = 0;
        _flipped = null;
        _locked = false;
        if (_game == 0)
        {
            _arena.Children.Add(_sky);
            _arena.Background = Charte.CardBrush;
            _score.Text = $"Éclate des bulles · record {_bubbleRecord}";
        }
        else BuildPairs();
    }

    private void Step()
    {
        UpdateStatus();
        if (_game != 0) return;
        _spawn -= 0.03;
        if (_spawn <= 0 && _bubbles.Count < 9)
        {
            _spawn = 0.45 + Rng.NextDouble() * 0.5;
            Spawn();
        }
        for (var i = _bubbles.Count - 1; i >= 0; i--)
        {
            var (shape, speed, sway, phase) = _bubbles[i];
            var top = Canvas.GetTop(shape) - speed * 0.03;
            Canvas.SetTop(shape, top);
            Canvas.SetLeft(shape, Canvas.GetLeft(shape) + Math.Sin(top / 28 + phase) * sway * 0.03);
            if (top < -shape.Height) { _sky.Children.Remove(shape); _bubbles.RemoveAt(i); }
        }
    }

    private void Spawn()
    {
        var size = 34 + Rng.NextDouble() * 38;
        var shape = new Ellipse { Width = size, Height = size, Fill = Charte.B(Fluos[Rng.Next(Fluos.Length)]), Stroke = Charte.LineBrush, StrokeThickness = 2.5, Cursor = Cursors.Hand };
        Canvas.SetLeft(shape, Rng.NextDouble() * (500 - size));
        Canvas.SetTop(shape, 270);
        var item = (shape, 45 + Rng.NextDouble() * 70, 20 + Rng.NextDouble() * 30, Rng.NextDouble() * 6);
        _bubbles.Add(item);
        _sky.Children.Add(shape);
        shape.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _bubbles.Remove(item);
            _popped++;
            _bubbleRecord = Math.Max(_bubbleRecord, _popped);
            _score.Text = $"{_popped} éclatée{(_popped > 1 ? "s" : "")} · record {_bubbleRecord}";
            if (Motion.Enabled)
            {
                shape.IsHitTestVisible = false;
                var pop = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220));
                pop.Completed += (_, _) => _sky.Children.Remove(shape);
                shape.RenderTransformOrigin = new Point(0.5, 0.5);
                shape.RenderTransform = new ScaleTransform(1, 1);
                ((ScaleTransform)shape.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 1.6, TimeSpan.FromMilliseconds(220)));
                ((ScaleTransform)shape.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 1.6, TimeSpan.FromMilliseconds(220)));
                shape.BeginAnimation(OpacityProperty, pop);
            }
            else _sky.Children.Remove(shape);
        };
    }

    // ---- les paires -----------------------------------------------------------------------------------------------

    private void BuildPairs()
    {
        _arena.Background = Charte.BgBrush;
        _score.Text = "Retrouve les 6 paires";
        var glyphs = new[] { "★", "●", "■", "▲", "♦", "♥" };
        var order = Enumerable.Range(0, 12).OrderBy(_ => Rng.Next()).ToList();
        var grid = new UniformGrid { Columns = 4, Rows = 3, Margin = new Thickness(10) };
        var cards = new Border[12];
        for (var slot = 0; slot < 12; slot++)
        {
            var kind = order[slot] % 6;
            var text = new TextBlock { Text = glyphs[kind], FontSize = 30, FontWeight = FontWeights.Bold, Foreground = Charte.FixedInkBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Hidden };
            var card = new Border { Margin = new Thickness(5), CornerRadius = new CornerRadius(12), BorderBrush = Charte.LineBrush, BorderThickness = new Thickness(2.5), Background = Charte.CardBrush, Cursor = Cursors.Hand, Child = text };
            cards[slot] = card;
            var index = slot;
            card.MouseLeftButtonDown += async (_, _) =>
            {
                if (_locked || text.Visibility == Visibility.Visible) return;
                card.Background = Charte.B(Fluos[kind % Fluos.Length]);
                text.Visibility = Visibility.Visible;
                if (_flipped is not { } first) { _flipped = index; return; }
                _moves++;
                _flipped = null;
                if (order[first] % 6 == kind)
                {
                    _matched++;
                    _score.Text = _matched == 6 ? $"Bravo ! {_moves} essais. Clique une carte pour rejouer." : $"{_matched} / 6 paires · {_moves} essais";
                    if (_matched == 6) _locked = false;
                    return;
                }
                _locked = true;
                await Task.Delay(650);
                foreach (var i in new[] { first, index })
                {
                    cards[i].Background = Charte.CardBrush;
                    ((TextBlock)cards[i].Child).Visibility = Visibility.Hidden;
                }
                _locked = false;
            };
            grid.Children.Add(card);
        }
        _arena.MouseLeftButtonDown += (_, _) => { if (_matched == 6) { _matched = 0; _arena.Children.Clear(); BuildPairs(); } };
        _arena.Children.Add(grid);
    }

    private sealed class UniformGrid : System.Windows.Controls.Primitives.UniformGrid { }
}
