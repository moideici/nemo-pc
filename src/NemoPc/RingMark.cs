using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace NemoPc;

/// <summary>
/// Anneau de progression (même dessin que le site et le téléphone) : l'arc part du haut et suit le pourcentage ; la couleur dit la zone
/// (vert à l'aise, jaune à consolider, corail à reprendre), le texte au centre dit la valeur. Sans valeur : un anneau vide et un tiret.
/// </summary>
internal sealed class RingMark : FrameworkElement
{
    private readonly double _ratio;
    private readonly double _stroke;
    private readonly string _label;
    private readonly Brush _arc;
    private readonly Brush _track;
    private readonly Brush _text;
    private double _progress = 1;

    public RingMark(double? ratio, double size, double stroke, string? label = null, Brush? textBrush = null, bool onFluo = false, bool animateHome = false)
    {
        _ratio = ratio is null ? 0 : Math.Clamp(ratio.Value, 0, 1);
        _stroke = stroke;
        _label = label ?? (ratio is null ? "–" : Math.Round(ratio.Value * 100).ToString(CultureInfo.InvariantCulture));
        Width = Height = size;
        // Sur un fond fluo (tuile de couleur) : encre fixe ; sur une carte : la zone dit la couleur de l'arc.
        _arc = onFluo ? Charte.FixedInkBrush : Charte.B(ZoneColor(ratio));
        _track = new SolidColorBrush(Color.FromArgb(onFluo ? (byte)45 : (byte)40, 128, 128, 128));
        _text = textBrush ?? (onFluo ? Charte.FixedInkBrush : Charte.InkBrush);
        if (_arc.CanFreeze) _arc.Freeze();
        _track.Freeze();
        if (animateHome) Motion.HomeProgress(this, value => { _progress = value; InvalidateVisual(); }, counter: true);
    }

    /// <summary>La couleur d'une zone : au moins 75 % vert, au moins 50 % jaune foncé, en dessous corail ; sans valeur : gris.</summary>
    public static Color ZoneColor(double? ratio) => ratio switch
    {
        null => Color.FromRgb(0x9A, 0xA0, 0xAB),
        >= 0.75 => Color.FromRgb(0x1F, 0x9D, 0x55),
        >= 0.5 => Color.FromRgb(0xC9, 0x97, 0x00),
        _ => Color.FromRgb(0xD6, 0x45, 0x2B)
    };

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        var radius = (size - _stroke) / 2;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.DrawEllipse(null, new Pen(_track, _stroke), center, radius, radius);
        var ratio = _ratio * _progress;
        if (ratio > 0.0005)
        {
            var pen = new Pen(_arc, _stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (ratio >= 0.999) dc.DrawEllipse(null, pen, center, radius, radius);
            else
            {
                var angle = ratio * 2 * Math.PI;
                var start = new Point(center.X, center.Y - radius);
                var end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
                var figure = new PathFigure { StartPoint = start, IsClosed = false };
                figure.Segments.Add(new ArcSegment(end, new Size(radius, radius), 0, angle > Math.PI, SweepDirection.Clockwise, true));
                dc.DrawGeometry(null, pen, new PathGeometry([figure]));
            }
        }
        var typeface = new Typeface(Charte.Display, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var text = new FormattedText(_label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, Math.Max(11, size * 0.3), _text, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
    }
}
