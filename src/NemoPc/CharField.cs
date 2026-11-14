using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace NemoPc;

/// <summary>
/// Le fond en caractères de l'interface unique (comme sur le site, voir public/static/interface/chars.js) : une grille de chiffres, de lettres et de symboles qui bouge
/// lentement derrière le contenu. Sobre : jamais plus d'un millier de glyphes, ~7 images par seconde, arrêté quand la fenêtre est cachée, figé avec « Réduire les animations ».
/// Réagit aux réponses (<see cref="Pulse"/> : une vague verte ou rouge, discrète).
/// </summary>
internal sealed class CharField : FrameworkElement
{
    private const string Glyphs = "0123456789+-×÷=<>∑πθΔ√∞abcxyz{}[]()%";
    private const double CellW = 26, CellH = 32, Size = 15;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(140) };
    private readonly DateTime _start = DateTime.UtcNow;
    private FormattedText[][]? _cache; // [niveau][glyphe]
    private DateTime _pulseAt = DateTime.MinValue;
    private bool _pulseOk;
    private bool _lastDark;
    private Color _lastAccent;

    public CharField()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
        _timer.Tick += (_, _) => InvalidateVisual();
        IsVisibleChanged += (_, _) => UpdateTimer();
        Loaded += (_, _) => { Charte.ThemeChanged += OnTheme; UpdateTimer(); };
        Unloaded += (_, _) => { Charte.ThemeChanged -= OnTheme; _timer.Stop(); };
    }

    private void OnTheme() => Dispatcher.BeginInvoke(() => { _cache = null; InvalidateVisual(); });

    private void UpdateTimer()
    {
        if (IsVisible && Motion.Enabled) _timer.Start(); else _timer.Stop();
        InvalidateVisual();
    }

    /// <summary>Une réponse juste ou fausse : la grille prend brièvement la couleur du résultat.</summary>
    public void Pulse(bool correct)
    {
        _pulseAt = DateTime.UtcNow;
        _pulseOk = correct;
        InvalidateVisual();
    }

    private FormattedText[][] Build()
    {
        var typeface = new Typeface(Charte.Mono, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var levels = new[] { 0.045, 0.085, 0.14 };
        var ink = Charte.Ink;
        var result = new FormattedText[levels.Length][];
        for (var l = 0; l < levels.Length; l++)
        {
            var brush = new SolidColorBrush(Color.FromArgb((byte)(levels[l] * 255), ink.R, ink.G, ink.B));
            brush.Freeze();
            result[l] = Glyphs.Select(g => new FormattedText(g.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, Size, brush, 1.0)).ToArray();
        }
        return result;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 10 || ActualHeight < 10) return;
        var dark = Charte.IsDark;
        if (_cache is null || dark != _lastDark) { _cache = Build(); _lastDark = dark; }
        var t = Motion.Enabled ? (DateTime.UtcNow - _start).TotalSeconds : 0;
        var cols = (int)(ActualWidth / CellW) + 1;
        var rows = (int)(ActualHeight / CellH) + 1;
        var pulse = (DateTime.UtcNow - _pulseAt).TotalSeconds;
        var pulsing = pulse is >= 0 and < 1.6;
        FormattedText[]? tinted = null;
        if (pulsing)
        {
            var c = _pulseOk ? (dark ? Color.FromRgb(0x6F, 0xDC, 0xA6) : Color.FromRgb(0x1E, 0x7B, 0x52)) : (dark ? Color.FromRgb(0xF5, 0x9A, 0x80) : Color.FromRgb(0xB2, 0x3A, 0x22));
            var brush = new SolidColorBrush(Color.FromArgb((byte)(0.30 * 255 * (1 - pulse / 1.6)), c.R, c.G, c.B));
            brush.Freeze();
            var typeface = new Typeface(Charte.Mono, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            tinted = Glyphs.Select(g => new FormattedText(g.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, Size, brush, 1.0)).ToArray();
        }
        var bucket = (int)(t * 0.6); // la grille « change de glyphes » doucement
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                var h = (uint)(x * 73856093 ^ y * 19349663 ^ bucket * 83492791 ^ (x * y) * 2654435761u);
                var wave = Math.Sin(t * 0.7 + x * 0.17 + y * 0.11) + Math.Sin(t * 0.43 - x * 0.07 + y * 0.19);
                var level = wave > 1.2 ? 2 : wave > 0.2 ? 1 : 0;
                var glyph = (int)(h % (uint)Glyphs.Length);
                var ft = tinted is not null && Math.Abs(wave) > 0.6 ? tinted[glyph] : _cache[level][glyph];
                dc.DrawText(ft, new Point(x * CellW + (y % 2) * 6, y * CellH));
            }
        }
    }
}
