using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;
using NemoPc.Core.Startup;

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
    // Rayon, trait et ombre dure : ceux de la charte, ou ceux du thème choisi (voir ApplyTheme).
    // Interface unique : surfaces plates (aucune ombre, aucun halo), cartes très arrondies, boutons en pilule, trait fin. Les fêtes ne changent que les couleurs.
    public static double Radius => 24;
    public static double FieldRadius => 16;
    public static double PillRadius => 20; // un bouton fait ~40 px de haut : 20 = une vraie pilule (WPF ne plafonne pas un rayon trop grand)
    public static double Stroke => 1;
    /// <summary>Plus d'ombre dure (gardé à 0 pour le code qui réserve encore une marge).</summary>
    public static double ShadowX => 0;
    public static double ShadowY => 0;
    public static double Shadow => 0;
    public static bool HasShadow => false;

    private static ThemeStyle? _style;
    private static string _themeId = "";
    public static string ThemeId => _themeId;

    /// <summary>La couleur d'accent a changé (réglage d'apparence) : les pinceaux sont relus à la prochaine construction des fenêtres.</summary>
    public static void AccentChanged()
    {
        _buttonTemplate = null;
        ThemeChanged?.Invoke();
    }

    /// <summary>Un thème a été appliqué : les fenêtres ouvertes se redessinent (l'accueil le fait ; les autres le prennent à leur prochaine ouverture).</summary>
    public static event Action? ThemeChanged;

    /// <summary>
    /// Applique un thème d'écran (voir <see cref="NativeThemes"/>) : couleurs, rayon, trait, ombre, polices. Le thème d'origine (id vide) remet la charte et le thème de Windows.
    /// Les pinceaux sont relus à chaque construction : on ne touche pas aux fenêtres ici, on prévient (<see cref="ThemeChanged"/>).
    /// </summary>
    public static void ApplyTheme(NativeTheme theme)
    {
        var systemDark = _baseDark ?? Detect();
        var style = theme.Id.Length == 0 ? null : NativeThemes.Style(theme, systemDark);
        if (_themeId == theme.Id && _style == style) return;
        _themeId = theme.Id;
        _style = style;
        _dark = style?.Dark ?? systemDark;
        _display = _body = null;
        _buttonTemplate = null;
        _themedBackground = null;
        ThemeChanged?.Invoke();
    }

    internal static void RefreshFonts()
    {
        _display = _body = null;
        ThemeChanged?.Invoke();
    }

    private static Color Hex(string h) => (Color)ColorConverter.ConvertFromString(h);

    // Fluos (identiques en clair et en sombre) ; le texte dessus est TOUJOURS EncreFixe.
    // Sous le thème Sobre, les fluos deviennent des teintes douces (les mêmes que les fonds de matière du site) : rien ne crie, le texte reste à l'encre.
    private static bool Calm => true;
    /// <summary>Vrai sous le thème Sobre : les remplissages de graphiques prennent l'accent du thème (les fluos pastel y seraient presque invisibles).</summary>
    public static bool IsSobre => Calm;
    private static readonly Color JauneFluo = Hex("#F5EA4D"), CorailFluo = Hex("#FF8A6D"), VertFluo = Hex("#7BE595"), RoseFluo = Hex("#FF99C1"), CielFluo = Hex("#BED8FF");
    // Les anciens fonds de couleur (jaune, corail, vert, rose, ciel) sont devenus UN neutre : l'interface ne crie plus, le texte dessus est l'encre du thème.
    private static Color Neutral => _style is { } st ? Of(st.Card) : Hex(IsDark ? NativeAppearance.Dark.Neutral : NativeAppearance.Light.Neutral);
    public static Color Jaune => Neutral;
    public static Color Corail => Neutral;
    public static Color Vert => Neutral;
    public static Color Rose => Neutral;
    /// <summary>Le rose de Phiby (charte V1 du site, <c>--pink: #FF99C1</c>), le même en clair et en sombre : le texte dessus est TOUJOURS l'encre fixe (9,1:1). Réservé aux
    /// traits, aux pastilles et aux cartes de Phiby dont le texte est à l'encre fixe ; le reste de l'app reste neutre.</summary>
    public static Color PhibyRose => RoseFluo;
    public static Color Ciel => Neutral;
    public static Color EncreFixe => Ink;
    /// <summary>La bulle du logo : le corail de la marque, dans tous les modes.</summary>
    public static Color Bubble => Hex("#FF8A6D");
    /// <summary>Juste / faux (interface unique) : vert et rouge sobres, lisibles en clair et en sombre.</summary>
    public static Color OkColor => Hex(IsDark ? "#6FDCA6" : "#1E7B52");
    public static Color KoColor => Hex(IsDark ? "#F59A80" : "#B23A22");
    /// <summary>Attention (`--warn` du site) : ambre sobre, lisible en clair et en sombre.</summary>
    public static Color WarnColor => Hex(IsDark ? "#E5C063" : "#8F6200");

    private static bool? _dark;
    /// <summary>Clair/sombre de la charte d'origine (Windows, ou forcé par le mode confort / un aperçu) : un thème d'écran peut imposer le sien, le thème d'origine le retrouve.</summary>
    private static bool? _baseDark;
    /// <summary>Forçable avant le premier usage (aperçus / captures) ; sinon NEMO_THEME puis le thème Windows.</summary>
    public static bool IsDark
    {
        get => _dark ??= Detect();
        set => _dark = _baseDark = value;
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
    public static Color From(Rgba c) => Of(c);
    private static Color Of(Rgba c) => Color.FromArgb(c.A, c.R, c.G, c.B);
    private static NativeAppearance.Tokens Tok => IsDark ? NativeAppearance.Dark : NativeAppearance.Light;
    public static Color Bg => _style is { } st ? Of(st.Bg) : Hex(Tok.Bg);
    public static Color Card => _style is { } st ? Of(st.Card) : Hex(Tok.Card);
    public static Color Ink => _style is { } st ? Of(st.Text) : Hex(Tok.Ink);         // le TEXTE
    /// <summary>La couleur des TRAITS (contours, ombre) : l'encre dans la charte, mais un thème peut avoir un trait d'une autre couleur que son texte.</summary>
    public static Color Line => _style is { } st ? Of(st.Line) : Hex(Tok.Line);
    public static Color Muted => _style is { } st ? Of(st.Muted) : Hex(Tok.Muted);       // texte atténué (>= 4.5:1 sur fond et carte)
    private static string AccentHex => NativeAppearance.NormalizeAccent(LocalPrefs.Current.Accent);
    public static Color Action => _style is { } st ? Of(st.Accent) : Hex(AccentHex);      // la couleur d'accent choisie (réglage d'apparence)
    public static Color OnAction => _style is { } st ? Of(st.OnAccent) : Hex(NativeAppearance.OnAccent(AccentHex));    // texte sur le bouton d'action
    public static Color ShadowColor => _style?.ShadowColor is { } sc ? Of(sc) : Line;

    public static Brush B(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static Brush BgBrush => B(Bg);
    public static Brush CardBrush => B(Card);
    public static Brush InkBrush => B(Ink);
    public static Brush LineBrush => B(Line);
    public static Brush MutedBrush => B(Muted);
    public static Brush ActionBrush => B(Action);
    public static Brush FixedInkBrush => B(EncreFixe);
    /// <summary>Le texte à poser sur un fond <paramref name="fill"/> : l'encre sombre de la charte (#11161F) sur un fond clair (le rose de Phiby, en clair comme en sombre : 9,1:1),
    /// l'encre du thème sur un fond sombre. « EncreFixe » suit le thème : en sombre elle est CLAIRE, donc illisible sur un fond rose.</summary>
    public static Brush InkOn(Color fill)
    {
        var luma = (0.2126 * fill.R + 0.7152 * fill.G + 0.0722 * fill.B) / 255.0;
        return luma > 0.5 ? B(Hex("#11161F")) : FixedInkBrush;
    }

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
    /// <summary>La police d'un thème : « hand » (écriture à la main), « serif », « impact », « mono » (DM Mono) ou « default » (celle de la charte).</summary>
    private static FontFamily? Themed(string key) => key switch
    {
        "mono" => Mono,
        "hand" => new FontFamily("Segoe Print, Bradley Hand ITC, Comic Sans MS"),
        "serif" => new FontFamily("Georgia, Times New Roman"),
        "impact" => new FontFamily("Impact, Arial Black"),
        _ => null
    };

    private static FontFamily? SobreFont() => NativeThemes.FontFamilyForKey(LocalPrefs.Current.FontFamily) switch
    {
        "Georgia" => new FontFamily("Georgia, Times New Roman"),
        "Segoe UI" => new FontFamily("Segoe UI"),
        "DM Mono" => Mono,
        _ => null
    };

    // Interface unique : une seule famille (Segoe UI Variable sur Windows 11, Segoe UI sinon), propre et lisible ; les fêtes peuvent imposer la leur.
    public static FontFamily Display => _display ??= (_style is { } st ? Themed(st.DisplayFont) : null) ?? new FontFamily("Segoe UI Variable Display, Segoe UI Semibold, Segoe UI");
    public static FontFamily Body => _body ??= (_style is { } st ? Themed(st.BodyFont) : null) ?? new FontFamily("Segoe UI Variable Text, Segoe UI");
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

    /// <summary>Logo « nem » + bulle corail à la place du « o » (centrée sur les minuscules) ; surlignage jaune sous le mot
    /// sur papier (clair). Animable : voir <see cref="LogoMark"/>.</summary>
    public static LogoMark Logo(double fontSize) => new(fontSize);

    /// <summary>Pastille : fond fluo + texte encre fixe (jamais la couleur du thème), trait 2 px.</summary>
    public static Border Pill(string text, Color fill, bool mono = false) => new Border
    {
        Background = B(fill), BorderBrush = LineBrush, BorderThickness = new Thickness(Stroke),
        Padding = new Thickness(12, 3, 12, 4),
        Child = new TextBlock
        {
            Text = text, Foreground = FixedInkBrush, FontFamily = mono ? Mono : Body, FontSize = 14,
            FontWeight = mono ? FontWeights.Normal : FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center
        }
    }.Round();

    /// <summary>Carte : fond carte, trait 2 px, ombre pleine décalée de 3 px (réserve 3 px à droite/en bas).</summary>
    public static Grid Card3(UIElement content, Color? shadow = null, double padding = 16, Color? fill = null)
    {
        var g = new Grid();
        if (HasShadow) g.Children.Add(new Border { Margin = new Thickness(ShadowX, ShadowY, 0, 0), Background = B(shadow ?? ShadowColor), CornerRadius = new CornerRadius(Radius) });
        var card = new Border
        {
            Background = fill is { } f ? B(f) : CardBrush, BorderBrush = LineBrush,
            BorderThickness = new Thickness(Stroke), CornerRadius = new CornerRadius(Radius), Padding = new Thickness(padding), Child = content
        };
        g.Children.Add(card);
        return g;
    }

    /// <summary>Petit trait de couleur sous un titre : donne à chaque section sa couleur de la palette (trait encre 2 px, aucun texte dessus).</summary>
    public static Border AccentBar(Color fill, double width = 64) => new()
    {
        Width = width, Height = 8, HorizontalAlignment = HorizontalAlignment.Left, Background = B(fill), BorderBrush = LineBrush,
        BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(4)
    };

    /// <summary>
    /// Message d'état, sans fond criard mais reconnaissable d'un coup d'œil : un trait de 4 px à gauche et une icône à la couleur du rôle
    /// (✕ erreur = rouge, ⚠ attention = ambre, ✓ réussi = vert), texte à l'encre. Une information reste neutre, sans trait ni icône.
    /// </summary>
    public static void SetStatus(Border host, StatusKind kind, string text)
    {
        var (role, glyph, spoken) = kind switch
        {
            StatusKind.Ok => (OkColor, "✓", "Réussi"),
            StatusKind.Error => (KoColor, "✕", "Erreur"),
            StatusKind.Highlight => (WarnColor, "⚠", "Attention"),
            _ => (Line, "", "")
        };
        var info = glyph.Length == 0;
        host.Background = CardBrush;
        host.BorderBrush = B(role);
        host.BorderThickness = info ? new Thickness(Stroke) : new Thickness(4, Stroke, Stroke, Stroke);
        host.CornerRadius = new CornerRadius(info ? Radius : 12);
        host.Padding = new Thickness(12, 8, 12, 8);
        var line = new TextBlock { Foreground = InkBrush, FontFamily = Body, FontSize = 14, TextWrapping = TextWrapping.Wrap };
        if (!info) line.Inlines.Add(new System.Windows.Documents.Run(glyph + " ") { Foreground = B(role), FontWeight = FontWeights.Bold });
        line.Inlines.Add(new System.Windows.Documents.Run(text));
        System.Windows.Automation.AutomationProperties.SetName(host, info ? text : spoken + " : " + text);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(host, System.Windows.Automation.AutomationLiveSetting.Polite);
        host.Child = line;
        host.Visibility = Visibility.Visible;
    }

    // ---- Contrôles -----------------------------------------------------------------------------------------------

    private static string X(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
    private static string I(double d) => d.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static ControlTemplate? _buttonTemplate;
    private static ControlTemplate ButtonTemplate => _buttonTemplate ??= (ControlTemplate)XamlReader.Parse(
        "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>" +
        "<Grid>" +
        $"<Border x:Name='sh' Margin='{I(ShadowX)},{I(ShadowY)},0,0' Background='{X(ShadowColor)}' CornerRadius='{I(PillRadius)}' Visibility='Collapsed'/>" +
        $"<Border x:Name='bd' Margin='0,0,{I(ShadowX)},{I(ShadowY)}' Background='{{TemplateBinding Background}}' BorderBrush='{X(Line)}' BorderThickness='{I(Stroke)}' CornerRadius='{I(PillRadius)}' Padding='{{TemplateBinding Padding}}'>" +
        "<ContentPresenter x:Name='cp' HorizontalAlignment='Center' VerticalAlignment='Center' TextElement.Foreground='{TemplateBinding Foreground}'/></Border>" +
        $"<Rectangle x:Name='dash' Margin='0,0,{I(ShadowX)},{I(ShadowY)}' RadiusX='{I(18)}' RadiusY='{I(18)}' Stroke='{X(Muted)}' StrokeThickness='2' StrokeDashArray='3 2' Visibility='Collapsed'/>" +
        "</Grid>" +
        "<ControlTemplate.Triggers>" +
        $"<Trigger Property='IsPressed' Value='True'><Setter TargetName='sh' Property='Visibility' Value='Collapsed'/><Setter TargetName='bd' Property='Margin' Value='{I(ShadowX)},{I(ShadowY)},0,0'/></Trigger>" +
        "<Trigger Property='IsEnabled' Value='False'><Setter TargetName='sh' Property='Visibility' Value='Collapsed'/><Setter TargetName='bd' Property='Background' Value='Transparent'/><Setter TargetName='bd' Property='BorderBrush' Value='Transparent'/><Setter TargetName='cp' Property='TextElement.Foreground' Value='"+X(Muted)+"'/><Setter TargetName='dash' Property='Visibility' Value='Visible'/></Trigger>" +
        "</ControlTemplate.Triggers></ControlTemplate>");

    /// <summary>
    /// L'anneau de focus clavier (Tab) : un trait à la couleur d'accent autour de l'élément, lisible en clair comme en sombre (le pointillé noir de
    /// Windows disparaissait sur les fonds sombres). Recréé à chaque appel : il suit la couleur d'accent du moment.
    /// </summary>
    public static Style FocusRing(double radius = 14)
    {
        // Deux tons (audit WCAG 1.4.11) : l'accent LISIBLE (≥ 4,5:1 sur le fond, NativeAppearance.ReadableAccent) dehors, un liseré de la
        // couleur du fond dedans ; en fête, l'encre du thème. Avec l'accent brut, Ambre et Sarcelle tombaient sous 3:1 en clair.
        var ring = _style is not null ? Ink : Hex(NativeAppearance.ReadableAccent(AccentHex, IsDark));
        var key = X(ring) + "/" + X(Bg) + "/" + I(radius);
        if (FocusRings.TryGetValue(key, out var cached)) return cached;
        var style = (Style)XamlReader.Parse(
            "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Setter Property='Control.Template'><Setter.Value><ControlTemplate><Grid>" +
            $"<Rectangle Margin='-4' Stroke='{X(ring)}' StrokeThickness='2.5' RadiusX='{I(radius + 1)}' RadiusY='{I(radius + 1)}' SnapsToDevicePixels='True'/>" +
            $"<Rectangle Margin='-1.5' Stroke='{X(Bg)}' StrokeThickness='1.5' RadiusX='{I(radius)}' RadiusY='{I(radius)}' SnapsToDevicePixels='True'/>" +
            "</Grid></ControlTemplate></Setter.Value></Setter></Style>");
        style.Seal();
        return FocusRings[key] = style;
    }

    private static readonly Dictionary<string, Style> FocusRings = new();

    public static Button MakeButton(string text, ButtonKind kind = ButtonKind.Secondary)
    {
        var (bg, fg) = kind switch
        {
            ButtonKind.Primary => (Action, OnAction),
            ButtonKind.Reward => (Action, OnAction),
            _ => (Card, Ink)
        };
        return new Button
        {
            Content = text, Template = ButtonTemplate, Background = B(bg), Foreground = B(fg), FontFamily = Body, FontSize = 15,
            FontWeight = FontWeights.Bold, Padding = new Thickness(18, 8, 18, 9), Cursor = System.Windows.Input.Cursors.Hand,
            Margin = new Thickness(0, 0, 8, 0), FocusVisualStyle = FocusRing(PillRadius)
        };
    }

    private static ControlTemplate FieldTemplate(string target) => (ControlTemplate)XamlReader.Parse(
        $"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{target}'>" +
        $"<Border x:Name='bd' Background='{X(Card)}' BorderBrush='{X(Line)}' BorderThickness='{I(Stroke)}' CornerRadius='{I(FieldRadius)}' Padding='12,8,12,9'>" +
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
        w.Background = PageBrush;
        w.Foreground = InkBrush;
        w.FontFamily = Body;
        w.UseLayoutRounding = true;
        try { w.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/app.ico")); } catch { /* icône facultative */ }
    }

    /// <summary>
    /// La lueur floue des thèmes Néon et Cosmos (« 0 0 14px rose ») sous forme d'effet WPF : jamais avec « Réduire les animations » (ni le mode de mouvement réduit), jamais sur un thème sans lueur.
    /// Les cartes d'un thème à lueur n'ont pas d'ombre dure : la lueur la remplace.
    /// </summary>
    public static System.Windows.Media.Effects.DropShadowEffect? GlowEffect()
    {
        return null; // interface unique : aucun halo lumineux
    }

    private static Brush? _themedBackground;

    /// <summary>Le fond du thème : quadrillé (Cahier, Plan bleu, Néon), dégradé (Crépuscule) ou étoiles (Cosmos) ; null pour un thème sans fond particulier.</summary>
    public static Brush? ThemedBackground()
    {
        if (_style?.Background is not { } bg) return null;
        return _themedBackground ??= BuildThemedBackground(bg);
    }

    /// <summary>Le fond d'une page : celui du thème s'il en a un, sinon la couleur unie du thème.</summary>
    public static Brush PageBrush => ThemedBackground() ?? BgBrush;

    private static Brush BuildThemedBackground(ThemeBackground bg)
    {
        Brush brush;
        switch (bg.Kind)
        {
            case ThemeBackground.Gradient:
                brush = new LinearGradientBrush(From(bg.From ?? default), From(bg.To ?? default), 90);
                break;
            case ThemeBackground.Stars:
            {
                // un ciel étoilé : quelques points de taille et de teinte différentes, répétés sur une tuile de 180 px
                var g = new DrawingGroup();
                g.Children.Add(new GeometryDrawing(B(Bg), null, new RectangleGeometry(new Rect(0, 0, 180, 180))));
                (double X, double Y, double R, string C)[] stars = [(20, 30, 1.5, "#FFFFFF"), (90, 80, 1, "#CFD6FF"), (160, 20, 1.5, "#FFFFFF"), (60, 140, 1, "#B9C2FF"), (130, 120, 1.5, "#FFFFFF"), (40, 100, 0.8, "#FFFFFF"), (150, 165, 1, "#CFD6FF")];
                foreach (var s in stars) g.Children.Add(new GeometryDrawing(B(Hex(s.C)), null, new EllipseGeometry(new Point(s.X, s.Y), s.R, s.R)));
                var tile = new DrawingBrush(g) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 180, 180), ViewportUnits = BrushMappingMode.Absolute };
                tile.Freeze();
                return tile;
            }
            default:
            {
                var step = Math.Max(8, bg.Step);
                var line = B(From(bg.Line ?? default));
                var g = new DrawingGroup();
                g.Children.Add(new GeometryDrawing(B(Bg), null, new RectangleGeometry(new Rect(0, 0, step, step))));
                g.Children.Add(new GeometryDrawing(line, null, new RectangleGeometry(new Rect(0, 0, step, 1))));
                g.Children.Add(new GeometryDrawing(line, null, new RectangleGeometry(new Rect(0, 0, 1, step))));
                var tile = new DrawingBrush(g) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, step, step), ViewportUnits = BrushMappingMode.Absolute };
                tile.Freeze();
                return tile;
            }
        }
        brush.Freeze();
        return brush;
    }

    /// <summary>Le fond des fenêtres plein écran : plat (interface unique) ; le fond en caractères vit dans <see cref="CharField"/>.</summary>
    public static Brush GridBrush() => PageBrush;
}
