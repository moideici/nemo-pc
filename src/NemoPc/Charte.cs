using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace NemoPc;

internal enum ButtonKind { Primary, Reward, Secondary }
internal enum StatusKind { Info, Ok, Error, Highlight }

/// <summary>
/// Charte Nemo V1 pour WPF : palette clair/sombre (suit le thème de Windows, ou NEMO_THEME=dark|light), polices
/// embarquées (Bricolage Grotesque / Atkinson Hyperlegible / DM Mono, repli Segoe UI / Consolas), coins 14 px, trait
/// 2 px, ombre pleine de 3 px sans flou, et des paires fond/texte TOUJOURS définies ensemble (le texte sur un fluo est
/// toujours l'encre, jamais la couleur du thème).
/// </summary>
internal static class Charte
{
    public const double Radius = 14;
    public const double Stroke = 2;
    public const double Shadow = 3;

    private static Color Hex(string h) => (Color)ColorConverter.ConvertFromString(h);

    // Fluos (identiques en clair et en sombre) ; le texte dessus est TOUJOURS EncreFixe.
    public static readonly Color Jaune = Hex("#F5EA4D");
    public static readonly Color Corail = Hex("#FF8A6D");
    public static readonly Color Vert = Hex("#7BE595");
    public static readonly Color Rose = Hex("#FF99C1");
    public static readonly Color Ciel = Hex("#BED8FF");
    public static readonly Color EncreFixe = Hex("#11161F");

    private static bool? _dark;
    /// <summary>Forçable avant le premier usage (aperçus / captures) ; sinon NEMO_THEME puis le thème Windows.</summary>
    public static bool IsDark
    {
        get => _dark ??= Detect();
        set => _dark = value;
    }

    private static bool Detect()
    {
        var forced = Environment.GetEnvironmentVariable("NEMO_THEME");
        if (string.Equals(forced, "dark", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(forced, "light", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch
        {
            return false;
        }
    }

    // Paires du thème.
    public static Color Bg => IsDark ? Hex("#0E141F") : Hex("#FCFAF4");          // Nuit / Papier
    public static Color Card => IsDark ? Hex("#1A2230") : Hex("#FFFFFF");        // Ardoise / Feuille
    public static Color Ink => IsDark ? Hex("#F3F2EC") : Hex("#11161F");         // Craie / Encre : texte ET traits
    public static Color Muted => IsDark ? Hex("#B8BCC6") : Hex("#4B5361");       // texte atténué (>= 4.5:1 sur fond et carte)
    public static Color Action => IsDark ? Hex("#7DAAFD") : Hex("#1D54C1");      // Bleu nuit / Bleu Nemo
    public static Color OnAction => IsDark ? Hex("#11161F") : Hex("#FFFFFF");    // texte sur le bouton d'action

    public static Brush B(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static Brush BgBrush => B(Bg);
    public static Brush CardBrush => B(Card);
    public static Brush InkBrush => B(Ink);
    public static Brush MutedBrush => B(Muted);
    public static Brush ActionBrush => B(Action);
    public static Brush FixedInkBrush => B(EncreFixe);

    // ---- Polices -------------------------------------------------------------------------------------------------

    private static FontFamily Family(string family, string fallback)
    {
        try
        {
            var f = new FontFamily(new Uri("pack://application:,,,/Assets/Fonts/"), "./#" + family);
            _ = f.FamilyNames; // force la résolution
            return f;
        }
        catch
        {
            return new FontFamily(fallback);
        }
    }

    private static FontFamily? _display, _body, _mono;
    public static FontFamily Display => _display ??= Family("Bricolage Grotesque ExtraBold 14pt", "Segoe UI Black");
    public static FontFamily Body => _body ??= Family("Atkinson Hyperlegible", "Segoe UI");
    public static FontFamily Mono => _mono ??= Family("DM Mono", "Consolas");

    // ---- Texte ---------------------------------------------------------------------------------------------------

    public static TextBlock Title(string text, double size = 28) => new()
    {
        Text = text, FontFamily = Display, FontSize = size, Foreground = InkBrush, TextWrapping = TextWrapping.Wrap
    };

    public static TextBlock Body14(string text, bool muted = false, bool bold = false) => new()
    {
        Text = text, FontFamily = Body, FontSize = 14, TextWrapping = TextWrapping.Wrap,
        FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
        Foreground = muted ? MutedBrush : InkBrush
    };

    /// <summary>Légende : 12 px, MAJUSCULES.</summary>
    public static TextBlock Caption(string text) => new()
    {
        Text = text.ToUpperInvariant(), FontFamily = Body, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = MutedBrush
    };

    // ---- Formes --------------------------------------------------------------------------------------------------

    /// <summary>Logo « nem » + bulle corail à la place du « o » ; surlignage jaune sous le mot sur papier (clair).</summary>
    public static FrameworkElement Logo(double fontSize)
    {
        var text = new TextBlock { Text = "nem", FontFamily = Display, FontSize = fontSize, Foreground = InkBrush, VerticalAlignment = VerticalAlignment.Center };
        var word = new Grid();
        if (!IsDark)
            word.Children.Add(new Border
            {
                Background = B(Jaune), Height = fontSize * 0.2, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, fontSize * 0.2)
            });
        word.Children.Add(text);
        var d = fontSize * 0.5;
        var bubble = new Ellipse
        {
            Width = d, Height = d, Fill = B(Corail), Stroke = InkBrush, StrokeThickness = Math.Max(1.5, fontSize / 14),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(fontSize * 0.04, fontSize * 0.1, 0, 0)
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        row.Children.Add(word);
        row.Children.Add(bubble);
        return row;
    }

    /// <summary>Pastille : fond fluo + texte encre fixe (jamais la couleur du thème), trait 2 px.</summary>
    public static Border Pill(string text, Color fill, bool mono = false) => new()
    {
        Background = B(fill), BorderBrush = InkBrush, BorderThickness = new Thickness(Stroke), CornerRadius = new CornerRadius(999),
        Padding = new Thickness(12, 3, 12, 4),
        Child = new TextBlock
        {
            Text = text, Foreground = FixedInkBrush, FontFamily = mono ? Mono : Body, FontSize = 14,
            FontWeight = mono ? FontWeights.Normal : FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center
        }
    };

    /// <summary>Carte : fond carte, trait 2 px, ombre pleine décalée de 3 px (réserve 3 px à droite/en bas).</summary>
    public static Grid Card3(UIElement content, Color? shadow = null, double padding = 16)
    {
        var g = new Grid();
        g.Children.Add(new Border { Margin = new Thickness(Shadow, Shadow, 0, 0), Background = B(shadow ?? Ink), CornerRadius = new CornerRadius(Radius) });
        g.Children.Add(new Border
        {
            Margin = new Thickness(0, 0, Shadow, Shadow), Background = CardBrush, BorderBrush = InkBrush,
            BorderThickness = new Thickness(Stroke), CornerRadius = new CornerRadius(Radius), Padding = new Thickness(padding), Child = content
        });
        return g;
    }

    /// <summary>Message d'état : pastille colorée + glyphe + texte encre (lisible sans la couleur).</summary>
    public static void SetStatus(Border host, StatusKind kind, string text)
    {
        var (fill, glyph) = kind switch
        {
            StatusKind.Ok => (Vert, "✓ "),
            StatusKind.Error => (Rose, "✕ "),
            StatusKind.Highlight => (Jaune, ""),
            _ => (Ciel, "")
        };
        host.Background = B(fill);
        host.BorderBrush = InkBrush;
        host.BorderThickness = new Thickness(Stroke);
        host.CornerRadius = new CornerRadius(Radius);
        host.Padding = new Thickness(12, 8, 12, 8);
        host.Child = new TextBlock { Text = glyph + text, Foreground = FixedInkBrush, FontFamily = Body, FontSize = 14, TextWrapping = TextWrapping.Wrap };
        host.Visibility = Visibility.Visible;
    }

    // ---- Contrôles -----------------------------------------------------------------------------------------------

    private static string X(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static ControlTemplate? _buttonTemplate;
    private static ControlTemplate ButtonTemplate => _buttonTemplate ??= (ControlTemplate)XamlReader.Parse(
        "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>" +
        "<Grid>" +
        $"<Border x:Name='sh' Margin='3,3,0,0' Background='{X(Ink)}' CornerRadius='14'/>" +
        $"<Border x:Name='bd' Margin='0,0,3,3' Background='{{TemplateBinding Background}}' BorderBrush='{X(Ink)}' BorderThickness='2' CornerRadius='14' Padding='{{TemplateBinding Padding}}'>" +
        "<ContentPresenter x:Name='cp' HorizontalAlignment='Center' VerticalAlignment='Center' TextElement.Foreground='{TemplateBinding Foreground}'/></Border>" +
        $"<Rectangle x:Name='dash' Margin='0,0,3,3' RadiusX='14' RadiusY='14' Stroke='{X(Muted)}' StrokeThickness='2' StrokeDashArray='3 2' Visibility='Collapsed'/>" +
        "</Grid>" +
        "<ControlTemplate.Triggers>" +
        "<Trigger Property='IsPressed' Value='True'><Setter TargetName='sh' Property='Visibility' Value='Collapsed'/><Setter TargetName='bd' Property='Margin' Value='3,3,0,0'/></Trigger>" +
        "<Trigger Property='IsEnabled' Value='False'><Setter TargetName='sh' Property='Visibility' Value='Collapsed'/><Setter TargetName='bd' Property='Background' Value='Transparent'/><Setter TargetName='bd' Property='BorderBrush' Value='Transparent'/><Setter TargetName='cp' Property='TextElement.Foreground' Value='"+X(Muted)+"'/><Setter TargetName='dash' Property='Visibility' Value='Visible'/></Trigger>" +
        "</ControlTemplate.Triggers></ControlTemplate>");

    public static Button MakeButton(string text, ButtonKind kind = ButtonKind.Secondary)
    {
        var (bg, fg) = kind switch
        {
            ButtonKind.Primary => (Action, OnAction),
            ButtonKind.Reward => (Jaune, EncreFixe),
            _ => (Card, Ink)
        };
        return new Button
        {
            Content = text, Template = ButtonTemplate, Background = B(bg), Foreground = B(fg), FontFamily = Body, FontSize = 15,
            FontWeight = FontWeights.Bold, Padding = new Thickness(18, 8, 18, 9), Cursor = System.Windows.Input.Cursors.Hand,
            Margin = new Thickness(0, 0, 8, 0)
        };
    }

    private static ControlTemplate FieldTemplate(string target) => (ControlTemplate)XamlReader.Parse(
        $"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{target}'>" +
        $"<Border x:Name='bd' Background='{X(Card)}' BorderBrush='{X(Ink)}' BorderThickness='2' CornerRadius='14' Padding='10,7,10,8'>" +
        "<ScrollViewer x:Name='PART_ContentHost' Focusable='False' HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden'/></Border>" +
        $"<ControlTemplate.Triggers><Trigger Property='IsKeyboardFocusWithin' Value='True'><Setter TargetName='bd' Property='BorderBrush' Value='{X(Action)}'/></Trigger></ControlTemplate.Triggers>" +
        "</ControlTemplate>");

    public static void StyleField(TextBox t)
    {
        t.Template = FieldTemplate("TextBox");
        t.FontFamily = Body;
        t.FontSize = 15;
        t.Foreground = InkBrush;
        t.CaretBrush = InkBrush;
        t.SelectionBrush = B(Ciel);
        t.SelectionTextBrush = FixedInkBrush;
    }

    public static void StyleField(PasswordBox p)
    {
        p.Template = FieldTemplate("PasswordBox");
        p.FontFamily = Body;
        p.FontSize = 15;
        p.Foreground = InkBrush;
        p.CaretBrush = InkBrush;
        p.SelectionBrush = B(Ciel);
        p.SelectionTextBrush = FixedInkBrush;
    }

    /// <summary>Applique le thème d'une fenêtre ordinaire (fond, texte, police, icône de la bulle).</summary>
    public static void StyleWindow(Window w)
    {
        w.Background = BgBrush;
        w.Foreground = InkBrush;
        w.FontFamily = Body;
        w.UseLayoutRounding = true;
        try { w.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/app.ico")); } catch { /* icône facultative */ }
    }

    /// <summary>Quadrillage fin du fond « papier » (accueil/hero de la charte).</summary>
    public static Brush GridBrush()
    {
        var line = B(IsDark ? Color.FromArgb(0x18, 0xF3, 0xF2, 0xEC) : Color.FromArgb(0x16, 0x11, 0x16, 0x1F));
        var g = new DrawingGroup();
        g.Children.Add(new GeometryDrawing(BgBrush, null, new RectangleGeometry(new Rect(0, 0, 32, 32))));
        g.Children.Add(new GeometryDrawing(line, null, new RectangleGeometry(new Rect(0, 0, 32, 1))));
        g.Children.Add(new GeometryDrawing(line, null, new RectangleGeometry(new Rect(0, 0, 1, 32))));
        var brush = new DrawingBrush(g) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 32, 32), ViewportUnits = BrushMappingMode.Absolute };
        brush.Freeze();
        return brush;
    }
}
