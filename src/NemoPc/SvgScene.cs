using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;

namespace NemoPc;

/// <summary>
/// Dessine nativement (sans dépendance, sans navigateur) le petit sous-ensemble de SVG utilisé par les décors de fête du site : g, path, circle, ellipse, rect, text,
/// dégradé radial, remplissage / trait / opacité / transformations simples. Les animations (style) sont ignorées : le décor est figé, ce qui convient à « Réduire les animations ».
/// Jamais d'exception : un élément illisible est simplement sauté.
/// </summary>
internal static partial class SvgScene
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Un style hérité d'un parent (fill, stroke, épaisseur, opacité).</summary>
    private sealed record Style(string? Fill, string? Stroke, double StrokeWidth, double Opacity, string? Cap, string? Join, string? Dash)
    {
        public static readonly Style Root = new("#000000", null, 1, 1, null, null, null);
    }

    /// <summary>Le dessin du SVG (taille = viewBox), ou null si illisible.</summary>
    public static DrawingImage? Render(string svg)
    {
        try
        {
            var root = XDocument.Parse(svg).Root;
            if (root is null) return null;
            var box = ViewBox(root);
            var gradients = new Dictionary<string, Brush>();
            foreach (var g in root.Descendants().Where(e => e.Name.LocalName == "radialGradient"))
                if (g.Attribute("id")?.Value is { } id) gradients[id] = RadialGradient(g);
            var group = new DrawingGroup();
            // le cadre transparent fixe la taille de la scène (viewBox) même si le dessin n'en remplit pas tous les bords
            group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(box)));
            foreach (var child in root.Elements()) Draw(child, group, Style.Root, gradients);
            group.Freeze();
            var image = new DrawingImage(group);
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or FormatException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    public static Size SizeOf(string svg)
    {
        try
        {
            var box = ViewBox(XDocument.Parse(svg).Root!);
            return new Size(box.Width, box.Height);
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or NullReferenceException or FormatException)
        {
            return new Size(100, 100);
        }
    }

    private static Rect ViewBox(XElement root)
    {
        var parts = (root.Attribute("viewBox")?.Value ?? "0 0 100 100").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 4 && parts.All(p => double.TryParse(p, NumberStyles.Float, Inv, out _))
            ? new Rect(double.Parse(parts[0], Inv), double.Parse(parts[1], Inv), double.Parse(parts[2], Inv), double.Parse(parts[3], Inv))
            : new Rect(0, 0, 100, 100);
    }

    private static double Num(XElement e, string name, double fallback = 0) =>
        e.Attribute(name)?.Value is { } v && double.TryParse(v.TrimEnd('%', 'p', 'x'), NumberStyles.Float, Inv, out var n) ? n : fallback;

    private static Style Inherit(XElement e, Style parent)
    {
        var fill = e.Attribute("fill")?.Value ?? parent.Fill;
        var stroke = e.Attribute("stroke")?.Value ?? parent.Stroke;
        var opacity = parent.Opacity * (e.Attribute("opacity") is null ? 1 : Math.Clamp(Num(e, "opacity", 1), 0, 1));
        return new Style(fill, stroke, Num(e, "stroke-width", parent.StrokeWidth), opacity, e.Attribute("stroke-linecap")?.Value ?? parent.Cap, e.Attribute("stroke-linejoin")?.Value ?? parent.Join, e.Attribute("stroke-dasharray")?.Value ?? parent.Dash);
    }

    private static void Draw(XElement e, DrawingGroup into, Style parent, Dictionary<string, Brush> gradients)
    {
        var name = e.Name.LocalName;
        if (name is "style" or "defs" or "radialGradient" or "linearGradient" or "title" or "desc") return;
        var style = Inherit(e, parent);
        try
        {
            if (name == "g")
            {
                var group = new DrawingGroup();
                if (Transform(e.Attribute("transform")?.Value) is { } t) group.Transform = t;
                foreach (var child in e.Elements()) Draw(child, group, style, gradients);
                into.Children.Add(group);
                return;
            }
            Geometry? geometry = name switch
            {
                "path" => e.Attribute("d")?.Value is { } d ? Geometry.Parse(d) : null,
                "circle" => new EllipseGeometry(new Point(Num(e, "cx"), Num(e, "cy")), Num(e, "r"), Num(e, "r")),
                "ellipse" => new EllipseGeometry(new Point(Num(e, "cx"), Num(e, "cy")), Num(e, "rx"), Num(e, "ry")),
                "rect" => new RectangleGeometry(new Rect(Num(e, "x"), Num(e, "y"), Num(e, "width"), Num(e, "height")), Num(e, "rx", Num(e, "ry")), Num(e, "ry", Num(e, "rx"))),
                "text" => TextGeometry(e),
                _ => null
            };
            if (geometry is null) return;
            var drawing = new GeometryDrawing(FillBrush(style, gradients), StrokePen(style), geometry);
            if (e.Attribute("transform")?.Value is { } tr && Transform(tr) is { } tf)
            {
                var wrap = new DrawingGroup { Transform = tf };
                wrap.Children.Add(drawing);
                into.Children.Add(wrap);
            }
            else into.Children.Add(drawing);
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException)
        {
            // un élément illisible est sauté : le reste du décor s'affiche
        }
    }

    private static Brush? FillBrush(Style s, Dictionary<string, Brush> gradients)
    {
        if (s.Fill is null or "none") return null;
        var brush = s.Fill.StartsWith("url(#", StringComparison.Ordinal) && gradients.TryGetValue(s.Fill[5..s.Fill.IndexOf(')')], out var g) ? g.CloneCurrentValue() : ParseColor(s.Fill) is { } c ? new SolidColorBrush(c) : null;
        if (brush is not null && s.Opacity < 1) brush.Opacity = s.Opacity;
        return brush;
    }

    private static Pen? StrokePen(Style s)
    {
        if (s.Stroke is null or "none" || ParseColor(s.Stroke) is not { } color) return null;
        var brush = new SolidColorBrush(color) { Opacity = s.Opacity };
        var pen = new Pen(brush, Math.Max(0.01, s.StrokeWidth));
        var cap = s.Cap switch { "round" => PenLineCap.Round, "square" => PenLineCap.Square, _ => PenLineCap.Flat };
        pen.StartLineCap = pen.EndLineCap = cap;
        pen.LineJoin = s.Join switch { "round" => PenLineJoin.Round, "bevel" => PenLineJoin.Bevel, _ => PenLineJoin.Miter };
        if (s.Dash is { } dash)
        {
            var values = dash.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(v => double.TryParse(v, NumberStyles.Float, Inv, out var n) ? n / Math.Max(0.01, s.StrokeWidth) : 0).ToArray();
            if (values.Length > 0 && values.Any(v => v > 0)) pen.DashStyle = new DashStyle(values, 0);
        }
        return pen;
    }

    private static Geometry? TextGeometry(XElement e)
    {
        var text = e.Value;
        if (string.IsNullOrWhiteSpace(text)) return null;
        var size = Num(e, "font-size", 10);
        var family = (e.Attribute("font-family")?.Value ?? "Segoe UI").Split(',')[0].Trim().Trim('\'', '"');
        var weight = e.Attribute("font-weight")?.Value is "bold" or "700" or "800" or "900" ? FontWeights.Bold : FontWeights.Normal;
        var formatted = new FormattedText(text, Inv, FlowDirection.LeftToRight, new Typeface(new FontFamily(family), FontStyles.Normal, weight, FontStretches.Normal), size, Brushes.Black, 1.0);
        var x = Num(e, "x");
        if (e.Attribute("text-anchor")?.Value == "middle") x -= formatted.Width / 2;
        else if (e.Attribute("text-anchor")?.Value == "end") x -= formatted.Width;
        return formatted.BuildGeometry(new Point(x, Num(e, "y") - formatted.Baseline));
    }

    private static Brush RadialGradient(XElement g)
    {
        var brush = new RadialGradientBrush();
        foreach (var stop in g.Elements().Where(s => s.Name.LocalName == "stop"))
        {
            var offset = stop.Attribute("offset")?.Value ?? "0";
            var position = offset.EndsWith('%') ? Num(stop, "offset") / 100 : Num(stop, "offset");
            var color = ParseColor(stop.Attribute("stop-color")?.Value ?? "#000000") ?? Colors.Black;
            color.A = (byte)Math.Round(255 * Math.Clamp(Num(stop, "stop-opacity", 1), 0, 1));
            brush.GradientStops.Add(new GradientStop(color, Math.Clamp(position, 0, 1)));
        }
        if (brush.GradientStops.Count == 0) brush.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
        return brush;
    }

    private static Color? ParseColor(string value)
    {
        try
        {
            var v = value.Trim();
            if (v.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase) || v.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase))
            {
                var nums = Regex.Matches(v, @"[\d.]+").Select(m => double.Parse(m.Value, Inv)).ToArray();
                if (nums.Length < 3) return null;
                return Color.FromArgb((byte)(nums.Length > 3 ? Math.Round(Math.Clamp(nums[3], 0, 1) * 255) : 255), (byte)nums[0], (byte)nums[1], (byte)nums[2]);
            }
            return (Color)ColorConverter.ConvertFromString(v);
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or OverflowException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"(translate|scale|rotate)\(([^)]*)\)")]
    private static partial Regex TransformPart();

    private static Transform? Transform(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var group = new TransformGroup();
        foreach (Match m in TransformPart().Matches(value))
        {
            var n = m.Groups[2].Value.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(v => double.TryParse(v, NumberStyles.Float, Inv, out var d) ? d : 0).ToArray();
            if (n.Length == 0) continue;
            switch (m.Groups[1].Value)
            {
                case "translate": group.Children.Add(new TranslateTransform(n[0], n.Length > 1 ? n[1] : 0)); break;
                case "scale": group.Children.Add(new ScaleTransform(n[0], n.Length > 1 ? n[1] : n[0])); break;
                case "rotate": group.Children.Add(n.Length >= 3 ? new RotateTransform(n[0], n[1], n[2]) : new RotateTransform(n[0])); break;
            }
        }
        return group.Children.Count == 0 ? null : group;
    }
}
