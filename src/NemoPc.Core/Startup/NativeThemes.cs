using System.Globalization;

namespace NemoPc.Core.Startup;

/// <summary>Une couleur RGBA (alpha 0-255) : de quoi décrire une couleur CSS sans dépendre de WPF.</summary>
public readonly record struct Rgba(byte A, byte R, byte G, byte B)
{
    public string Hex => A == 255 ? $"#{R:X2}{G:X2}{B:X2}" : $"#{A:X2}{R:X2}{G:X2}{B:X2}";

    /// <summary>« #RGB », « #RRGGBB », « rgb(r, g, b) », « rgba(r, g, b, a) » ou « transparent » ; autre chose = null.</summary>
    public static Rgba? Parse(string? css)
    {
        if (string.IsNullOrWhiteSpace(css)) return null;
        var s = css.Trim();
        if (s.Equals("transparent", StringComparison.OrdinalIgnoreCase)) return new Rgba(0, 0, 0, 0);
        if (s.StartsWith('#'))
        {
            var h = s[1..];
            if (h.Length == 3) h = string.Concat(h.Select(c => $"{c}{c}"));
            if (h.Length != 6 || !int.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return null;
            return new Rgba(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        }
        var open = s.IndexOf('(');
        if (open > 0 && s.EndsWith(')') && s[..open].Trim() is "rgb" or "rgba")
        {
            var parts = s[(open + 1)..^1].Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length is < 3 or > 4) return null;
            var nums = new double[parts.Length];
            for (var i = 0; i < parts.Length; i++)
                if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out nums[i])) return null;
            byte C(double d) => (byte)Math.Clamp(Math.Round(d), 0, 255);
            return new Rgba(parts.Length == 4 ? C(nums[3] * 255) : (byte)255, C(nums[0]), C(nums[1]), C(nums[2]));
        }
        return null;
    }
}

/// <summary>Un thème d'écran du site (même catalogue que <c>nemo-https/src/themes.js</c>) : id vide = la charte Nemo, <c>Days</c> = la série de jours qui le débloque, <c>Vars</c> = ses variables CSS.</summary>
public sealed record NativeTheme(string Id, string Name, int Days, string Note, bool Dark, IReadOnlyList<string> Swatch, IReadOnlyDictionary<string, string> Vars);

/// <summary>Un thème prêt à peindre : couleurs, rayon, épaisseur de trait, ombre dure (ou aucune), familles de police (clés « default », « mono », « hand », « serif », « impact »).</summary>
public sealed record ThemeStyle(
    bool Dark, Rgba Bg, Rgba Card, Rgba Text, Rgba Muted, Rgba Line, Rgba Border, Rgba Accent, Rgba OnAccent, Rgba AccentBg,
    double Radius, double Stroke, double ShadowX, double ShadowY, Rgba? ShadowColor, string BodyFont, string DisplayFont,
    ThemeBackground? Background = null, Rgba? GlowColor = null, double GlowBlur = 0)
{
    /// <summary>Vrai si le thème a une lueur floue (Néon, Cosmos…) : une ombre floue colorée autour des cartes, à la place de l'ombre dure.</summary>
    public bool HasGlow => GlowColor is not null && GlowBlur > 0;
}

/// <summary>Le fond d'un thème : « grid » (quadrillé, <see cref="Step"/> px, trait <see cref="Line"/>), « gradient » (dégradé vertical From → To) ou « stars » (ciel étoilé sur <see cref="From"/>).</summary>
public sealed record ThemeBackground(string Kind, Rgba? Line, double Step, Rgba? From, Rgba? To)
{
    public const string Grid = "grid", Gradient = "gradient", Stars = "stars";
}

/// <summary>
/// Les thèmes natifs : le catalogue du site (18 thèmes débloqués par la SÉRIE DE JOURS), le choix (« auto » = le dernier débloqué, ou un thème précis tant qu'il est
/// débloqué) et la traduction des variables CSS en un <see cref="ThemeStyle"/> que l'app peint. Pur et testé ; la série vient de /api/me/overview (<c>streakDays</c>).
/// Limites des fenêtres natives : une ombre floue (« 0 0 14px … ») n'est pas reproduite (pas d'ombre) ; les fonds quadrillés ou dégradés ne sont pas repris.
/// </summary>
public static class NativeThemes
{
    public static readonly IReadOnlyList<NativeTheme> Catalog =
    [
        new("", "Charte Nemo", 0, "Le style d'origine : contours francs, couleurs vives.", false, ["#FCFAF4", "#FFFFFF", "#F5EA4D"], new Dictionary<string, string> {  }),
        new("sobre", "Sobre", 0, "Un thème calme, lisible et sans effets superflus.", false, ["#F2F4F5", "#FBFBFC", "#2F5D7C"], new Dictionary<string, string> { }),
        new("epure", "Épuré", 1, "Presque rien : du blanc et du texte.", false, ["#FFFFFF", "#FFFFFF", "#CFCABB"], new Dictionary<string, string> { ["--bg"] = "#FFFFFF", ["--bg-card"] = "#FFFFFF", ["--line"] = "#CFCABB", ["--border"] = "#E6E2D6", ["--radius"] = "10px", ["--stroke"] = "1.5px", ["--shadow"] = "none", ["--grid"] = "transparent", ["--text-secondary"] = "#5A6272" }),
        new("pastel", "Pastel", 3, "Doux, arrondi, violet.", false, ["#FFF7FB", "#FFFFFF", "#8A5CF6"], new Dictionary<string, string> { ["--bg"] = "#FFF7FB", ["--bg-card"] = "#FFFFFF", ["--text"] = "#3A2B4D", ["--text-secondary"] = "#6A5A80", ["--line"] = "#3A2B4D", ["--border"] = "#EBD8EA", ["--accent"] = "#8A5CF6", ["--on-accent"] = "#FFFFFF", ["--accent-bg"] = "#EFE6FF", ["--radius"] = "22px", ["--stroke"] = "1.5px", ["--shadow"] = "0 6px 0 rgba(138, 92, 246, 0.18)", ["--grid"] = "transparent" }),
        new("cahier", "Cahier", 5, "Papier quadrillé et écriture à la main.", false, ["#FBF8EE", "#FFFEF8", "#1B2A5C"], new Dictionary<string, string> { ["--bg"] = "#FBF8EE", ["--bg-card"] = "#FFFEF8", ["--text"] = "#1B2A5C", ["--text-secondary"] = "#3D4D80", ["--line"] = "#1B2A5C", ["--border"] = "#C9D9EE", ["--accent"] = "#1B2A5C", ["--on-accent"] = "#FBF8EE", ["--radius"] = "4px", ["--shadow"] = "2px 2px 0 rgba(27, 42, 92, 0.25)", ["--grid"] = "#C9D9EE", ["--font-body"] = "hand", ["--font-display"] = "hand" }),
        new("tableau", "Tableau noir", 7, "Craie sur ardoise verte.", true, ["#24362F", "#2D4339", "#F5EA4D"], new Dictionary<string, string> { ["color-scheme"] = "dark", ["--bg"] = "#24362F", ["--bg-card"] = "#2D4339", ["--text"] = "#F1F4EE", ["--text-secondary"] = "#C9D6CC", ["--line"] = "#C9D6CC", ["--border"] = "#4C6558", ["--accent"] = "#F5EA4D", ["--on-accent"] = "#11161F", ["--accent-bg"] = "#34503F", ["--radius"] = "6px", ["--shadow"] = "none", ["--grid"] = "rgba(241, 244, 238, 0.05)", ["--font-body"] = "hand", ["--font-display"] = "hand" }),
        new("blueprint", "Plan bleu", 10, "Le calque de l'ingénieur.", true, ["#0F3B66", "#134A7E", "#FFE27A"], new Dictionary<string, string> { ["color-scheme"] = "dark", ["--bg"] = "#0F3B66", ["--bg-card"] = "#134A7E", ["--text"] = "#EAF4FF", ["--text-secondary"] = "#BFE1FF", ["--line"] = "#BFE1FF", ["--border"] = "#2B6AA3", ["--accent"] = "#FFE27A", ["--on-accent"] = "#0F3B66", ["--accent-bg"] = "#1B5A94", ["--radius"] = "2px", ["--shadow"] = "none", ["--grid"] = "rgba(191, 225, 255, 0.12)" }),
        new("terminal", "Terminal", 14, "Vert sur noir, comme un vrai shell.", true, ["#050805", "#0B120B", "#7BE595"], new Dictionary<string, string> { ["color-scheme"] = "dark", ["--bg"] = "#050805", ["--bg-card"] = "#0B120B", ["--text"] = "#7BE595", ["--text-secondary"] = "#4FA868", ["--line"] = "#7BE595", ["--border"] = "#1F4A2B", ["--accent"] = "#7BE595", ["--on-accent"] = "#050805", ["--accent-bg"] = "#0F2A16", ["--radius"] = "2px", ["--shadow"] = "none", ["--grid"] = "rgba(123, 229, 149, 0.06)", ["--font-body"] = "mono", ["--font-display"] = "mono" }),
        new("arcade", "Arcade", 20, "Pixels, néons et gros contours.", true, ["#12102B", "#1B1840", "#F5EA4D"], new Dictionary<string, string> { ["color-scheme"] = "dark", ["--bg"] = "#12102B", ["--bg-card"] = "#1B1840", ["--text"] = "#F3F2EC", ["--text-secondary"] = "#B9B4E0", ["--line"] = "#BED8FF", ["--border"] = "#3A3680", ["--accent"] = "#F5EA4D", ["--on-accent"] = "#12102B", ["--accent-bg"] = "#2A2660", ["--radius"] = "0px", ["--stroke"] = "3px", ["--shadow"] = "4px 4px 0 #F5EA4D", ["--grid"] = "rgba(190, 216, 255, 0.07)", ["--font-body"] = "mono", ["--font-display"] = "mono" }),
        new("sable", "Sable", 25, "Papier chaud, encre brune, terre cuite.", false, ["#F6EAD3", "#FFF8EA", "#C2693B"], new Dictionary<string, string> { ["--bg"] = "#F6EAD3", ["--bg-card"] = "#FFF8EA", ["--text"] = "#4A3420", ["--text-secondary"] = "#7B5E43", ["--line"] = "#4A3420", ["--border"] = "#E4CDA3", ["--accent"] = "#C2693B", ["--on-accent"] = "#FFF8EA", ["--accent-bg"] = "#F4DDBC", ["--radius"] = "12px", ["--shadow"] = "3px 3px 0 rgba(74, 52, 32, 0.3)", ["--grid"] = "transparent", ["--font-body"] = "serif", ["--font-display"] = "serif" }),
        new("neon", "Néon", 30, "Synthwave : rose et cyan sur nuit violette.", true, ["#0B0221", "#170A3A", "#00F0FF"], new Dictionary<string, string> { ["color-scheme"] = "dark", ["--bg"] = "#0B0221", ["--bg-card"] = "#170A3A", ["--text"] = "#F6EFFF", ["--text-secondary"] = "#C9B6FF", ["--line"] = "#FF2E97", ["--border"] = "#3B1D7A", ["--accent"] = "#00F0FF", ["--on-accent"] = "#0B0221", ["--accent-bg"] = "#1F0F52", ["--radius"] = "8px", ["--stroke"] = "2px", ["--shadow"] = "0 0 14px rgba(255, 46, 151, 0.55)", ["--grid"] = "rgba(0, 240, 255, 0.07)" }),
        new("foret", "Forêt", 40, "Vert profond, feuillage clair.", true, ["#10231A", "#17301F", "#B8E986"], new Dictionary<string, string> { ["color-scheme"] = "dark", ["--bg"] = "#10231A", ["--bg-card"] = "#17301F", ["--text"] = "#E8F3E4", ["--text-secondary"] = "#B5CDB6", ["--line"] = "#9BD18B", ["--border"] = "#2D5A3A", ["--accent"] = "#B8E986", ["--on-accent"] = "#10231A", ["--accent-bg"] = "#1F4630", ["--radius"] = "14px", ["--shadow"] = "3px 3px 0 #0A140F", ["--grid"] = "transparent" }),
        new("ocean", "Océan", 50, "Bleu lagon, coins ronds.", false, ["#EAF6FB", "#FFFFFF", "#0E7FA8"], new Dictionary<string, string> { ["--bg"] = "#EAF6FB", ["--bg-card"] = "#FFFFFF", ["--text"] = "#0B2A3C", ["--text-secondary"] = "#3C6277", ["--line"] = "#0B2A3C", ["--border"] = "#BCDCE9", ["--accent"] = "#0E7FA8", ["--on-accent"] = "#FFFFFF", ["--accent-bg"] = "#D5EEF7", ["--radius"] = "16px", ["--shadow"] = "0 5px 0 rgba(14, 127, 168, 0.2)", ["--grid"] = "transparent" }),
        new("crepuscule", "Crépuscule", 60, "Prune et orange, l'heure dorée.", true, ["#2A1038", "#3B1A4D", "#FF8A5C"], new Dictionary<string, string> { ["color-scheme"] = "dark", ["--bg"] = "#2A1038", ["--bg-card"] = "#3B1A4D", ["--text"] = "#FFF1E6", ["--text-secondary"] = "#F2C9B5", ["--line"] = "#FFB38A", ["--border"] = "#6C3A70", ["--accent"] = "#FF8A5C", ["--on-accent"] = "#2A1038", ["--accent-bg"] = "#4D2460", ["--radius"] = "12px", ["--shadow"] = "4px 4px 0 #FF8A5C", ["--grid"] = "transparent" }),
        new("or", "Or", 80, "Noir profond et dorure.", true, ["#14110A", "#1E190D", "#E3B94A"], new Dictionary<string, string> { ["color-scheme"] = "dark", ["--bg"] = "#14110A", ["--bg-card"] = "#1E190D", ["--text"] = "#F7EBC7", ["--text-secondary"] = "#D2BE82", ["--line"] = "#E3B94A", ["--border"] = "#4A3C15", ["--accent"] = "#E3B94A", ["--on-accent"] = "#14110A", ["--accent-bg"] = "#2B2410", ["--radius"] = "10px", ["--stroke"] = "2.5px", ["--shadow"] = "4px 4px 0 #E3B94A", ["--grid"] = "transparent", ["--font-display"] = "serif" }),
        new("cosmos", "Cosmos", 100, "L'espace profond et ses étoiles.", true, ["#05060F", "#0E1026", "#A78BFF"], new Dictionary<string, string> { ["color-scheme"] = "dark", ["--bg"] = "#05060F", ["--bg-card"] = "#0E1026", ["--text"] = "#EEF1FF", ["--text-secondary"] = "#A9B2E3", ["--line"] = "#7C8CFF", ["--border"] = "#232A5E", ["--accent"] = "#A78BFF", ["--on-accent"] = "#05060F", ["--accent-bg"] = "#181C45", ["--radius"] = "14px", ["--shadow"] = "0 0 18px rgba(124, 140, 255, 0.35)", ["--grid"] = "transparent" }),
        new("glace", "Glace", 150, "Cristal clair, bleu givré.", false, ["#F2FAFF", "#FFFFFF", "#38B6E8"], new Dictionary<string, string> { ["--bg"] = "#F2FAFF", ["--bg-card"] = "#FFFFFF", ["--text"] = "#12324A", ["--text-secondary"] = "#4F7791", ["--line"] = "#7FC4E8", ["--border"] = "#CBE8F6", ["--accent"] = "#38B6E8", ["--on-accent"] = "#062033", ["--accent-bg"] = "#DDF2FC", ["--radius"] = "20px", ["--shadow"] = "0 6px 0 rgba(56, 182, 232, 0.25)", ["--grid"] = "transparent" }),
        new("encre", "Encre", 200, "Noir, blanc et un seul rouge. Pour les plus assidus.", false, ["#FFFFFF", "#FFFFFF", "#E10600"], new Dictionary<string, string> { ["--bg"] = "#FFFFFF", ["--bg-card"] = "#FFFFFF", ["--text"] = "#000000", ["--text-secondary"] = "#333333", ["--line"] = "#000000", ["--border"] = "#000000", ["--accent"] = "#E10600", ["--on-accent"] = "#FFFFFF", ["--accent-bg"] = "#FFE5E3", ["--radius"] = "0px", ["--stroke"] = "3px", ["--shadow"] = "5px 5px 0 #000000", ["--grid"] = "transparent", ["--font-display"] = "impact" }),
    ];

    public const string Auto = "auto";

    public static NativeTheme ById(string? id) => Catalog.FirstOrDefault(t => t.Id == id) ?? Catalog[0];

    /// <summary>Le choix lu dans les préférences : un id du catalogue ou « auto » ; le reste (vide, inconnu) = « auto ».</summary>
    public static string NormalizeChoice(string? choice) => choice is not null && (choice == Auto || Catalog.Any(t => t.Id == choice)) ? choice : Auto;

    public static IReadOnlyList<NativeTheme> Unlocked(int streakDays) => Catalog.Where(t => t.Days <= Math.Max(0, streakDays)).ToList();

    /// <summary>Le prochain thème à débloquer et le nombre de jours qu'il reste ; null s'ils le sont tous.</summary>
    public static (NativeTheme Theme, int Remaining)? Next(int streakDays)
    {
        var days = Math.Max(0, streakDays);
        var next = Catalog.FirstOrDefault(t => t.Days > days);
        return next is null ? null : (next, next.Days - days);
    }

    /// <summary>« encore 3 jours », « demain » : ce qu'affiche le verrou d'un thème pas encore débloqué.</summary>
    public static string LockText(NativeTheme theme, int streakDays)
    {
        var left = theme.Days - Math.Max(0, streakDays);
        return left <= 0 ? "débloqué" : left == 1 ? "encore 1 jour" : $"encore {left} jours";
    }

    /// <summary>
    /// Le thème à appliquer : « auto » = le débloqué le plus récent (palier le plus haut atteint) ; un thème choisi reste appliqué tant qu'il est débloqué,
    /// sinon (série perdue) on retombe sur « auto ». Comme <c>resolveTheme</c> du site.
    /// </summary>
    public static NativeTheme Resolve(string? choice, int streakDays)
    {
        var unlocked = Unlocked(streakDays);
        var picked = NormalizeChoice(choice);
        if (picked != Auto && unlocked.FirstOrDefault(t => t.Id == picked) is { } chosen) return chosen;
        return unlocked[^1];
    }

    // Les valeurs de base de la charte (ce que le site définit dans :root) : un thème qui n'en surcharge qu'une partie garde le reste.
    private static readonly ThemeStyle BaseLight = new(false, C("#FCFAF4"), C("#FFFFFF"), C("#11161F"), C("#4B5361"), C("#11161F"), C("#E6E2D6"), C("#1D54C1"), C("#FFFFFF"), C("#DCE8FF"),
        14, 2, 3, 3, C("#11161F"), "default", "default");
    private static readonly ThemeStyle BaseDark = new(true, C("#0E141F"), C("#1A2230"), C("#F3F2EC"), C("#B8BCC6"), C("#F3F2EC"), C("#2A3345"), C("#7DAAFD"), C("#11161F"), C("#22304A"),
        14, 2, 3, 3, C("#F3F2EC"), "default", "default");

    private static readonly ThemeStyle SobreLight = new(false, C("#F2F4F5"), C("#FBFBFC"), C("#14202B"), C("#5B6975"), C("#D9DEE2"), C("#7C8995"), C("#2F5D7C"), C("#FFFFFF"), C("#E3ECF2"),
        8, 1, 0, 0, null, "default", "default");
    private static readonly ThemeStyle SobreDark = new(true, C("#0F1418"), C("#151C22"), C("#E6ECF0"), C("#93A1AD"), C("#26313A"), C("#66788A"), C("#7FB0D0"), C("#0F1418"), C("#1B2A35"),
        8, 1, 0, 0, null, "default", "default");

    private static Rgba C(string hex) => Rgba.Parse(hex)!.Value;

    /// <summary>Les variables d'un thème traduites pour l'app. <paramref name="systemDark"/> : le thème Windows, qui décide du clair/sombre de la charte d'origine (id vide) ; un autre thème impose le sien.</summary>
    public static ThemeStyle Style(NativeTheme theme, bool systemDark)
    {
        if (theme.Id == "sobre") return systemDark ? SobreDark : SobreLight;
        var dark = theme.Id.Length == 0 ? systemDark : theme.Dark;
        var s = dark ? BaseDark : BaseLight;
        if (theme.Id.Length == 0) return s;
        Rgba Color(string key, Rgba fallback) => theme.Vars.TryGetValue(key, out var v) && Rgba.Parse(v) is { } c ? c : fallback;
        double Px(string key, double fallback) => theme.Vars.TryGetValue(key, out var v) && TryPx(v, out var d) ? d : fallback;
        string Font(string key) => theme.Vars.TryGetValue(key, out var v) ? v : "default";
        var line = Color("--line", s.Line);
        // Sans --shadow, le site garde « 3px 3px 0 var(--line) ».
        double sx = 3, sy = 3;
        Rgba? shadowColor = line;
        (Rgba Color, double Blur)? glow = null;
        if (theme.Vars.TryGetValue("--shadow", out var shadow)) { (sx, sy, shadowColor) = ParseShadow(shadow, line); glow = ParseGlow(shadow); }
        return s with
        {
            Bg = Color("--bg", s.Bg), Card = Color("--bg-card", s.Card), Text = Color("--text", s.Text), Muted = Color("--text-secondary", s.Muted), Line = line,
            Border = Color("--border", s.Border), Accent = Color("--accent", s.Accent), OnAccent = Color("--on-accent", s.OnAccent), AccentBg = Color("--accent-bg", s.AccentBg),
            Radius = Px("--radius", s.Radius), Stroke = Px("--stroke", s.Stroke), ShadowX = sx, ShadowY = sy, ShadowColor = shadowColor,
            BodyFont = Font("--font-body"), DisplayFont = Font("--font-display"),
            Background = BackgroundOf(theme, Color("--bg", s.Bg)), GlowColor = glow?.Color, GlowBlur = glow?.Blur ?? 0
        };
    }

    /// <summary>Traduit une clé de police en famille système, sans dépendance WPF.</summary>
    public static string FontFamilyForKey(string? key) => key switch
    {
        "serif" => "Georgia",
        "system" => "Segoe UI",
        "mono" => "DM Mono",
        _ => "default"
    };

    // Les fonds que le site peint avec du CSS (quadrillé, dégradé, étoiles) : repris ici pour les thèmes qui en ont un. Seuls Cahier, Plan bleu et Néon ont un quadrillé de fond sur le site (la couleur vient de --grid) ; les autres thèmes gardent leur couleur unie.
    private static readonly Dictionary<string, double> GridStep = new() { ["cahier"] = 26, ["blueprint"] = 28, ["neon"] = 34 };

    private static ThemeBackground? BackgroundOf(NativeTheme theme, Rgba bg)
    {
        if (theme.Id == "crepuscule") return new ThemeBackground(ThemeBackground.Gradient, null, 0, C("#2A1038"), C("#5A1F4F"));
        if (theme.Id == "cosmos") return new ThemeBackground(ThemeBackground.Stars, null, 0, bg, null);
        if (GridStep.TryGetValue(theme.Id, out var step) && theme.Vars.TryGetValue("--grid", out var grid) && Rgba.Parse(grid) is { } line && line.A > 0)
            return new ThemeBackground(ThemeBackground.Grid, line, step, null, null);
        return null;
    }

    /// <summary>Une ombre floue CSS (« 0 0 18px rgba(…) ») → couleur et flou (lueur) ; une ombre dure, « none » ou illisible = null.</summary>
    public static (Rgba Color, double Blur)? ParseGlow(string? css)
    {
        if (string.IsNullOrWhiteSpace(css) || css.Trim().Equals("none", StringComparison.OrdinalIgnoreCase)) return null;
        var tokens = Tokens(css);
        if (tokens.Count < 4 || !TryPx(tokens[0], out _) || !TryPx(tokens[1], out _) || !TryPx(tokens[2], out var blur) || blur <= 0) return null;
        return Rgba.Parse(string.Join(' ', tokens.Skip(3))) is { } color ? (color, blur) : null;
    }

    private static bool TryPx(string value, out double px) =>
        double.TryParse(value.Trim().Replace("px", "", StringComparison.OrdinalIgnoreCase), NumberStyles.Float, CultureInfo.InvariantCulture, out px);

    /// <summary>
    /// Une ombre CSS « x y flou couleur » → décalage et couleur. « none », une ombre floue (flou &gt; 0 : lueur) ou une couleur illisible = aucune ombre (décalage 0, couleur null) :
    /// une fenêtre WPF dessine ici une ombre DURE (sans flou), comme la charte.
    /// </summary>
    public static (double X, double Y, Rgba? Color) ParseShadow(string? css, Rgba line)
    {
        if (string.IsNullOrWhiteSpace(css) || css.Trim().Equals("none", StringComparison.OrdinalIgnoreCase)) return (0, 0, null);
        var tokens = Tokens(css);
        if (tokens.Count < 3 || !TryPx(tokens[0], out var x) || !TryPx(tokens[1], out var y) || !TryPx(tokens[2], out var blur)) return (0, 0, null);
        if (blur > 0) return (0, 0, null);
        var color = tokens.Count > 3 ? Rgba.Parse(string.Join(' ', tokens.Skip(3))) : line;
        return color is null ? (0, 0, null) : (x, y, color);
    }

    // Découpe sur les espaces hors parenthèses (« 0 5px 0 rgba(1, 2, 3, 0.2) »).
    private static List<string> Tokens(string css)
    {
        var tokens = new List<string>();
        var depth = 0;
        var current = new System.Text.StringBuilder();
        foreach (var ch in css.Trim())
        {
            if (ch == '(') depth++;
            if (ch == ')') depth--;
            if (char.IsWhiteSpace(ch) && depth == 0) { if (current.Length > 0) { tokens.Add(current.ToString()); current.Clear(); } }
            else current.Append(ch);
        }
        if (current.Length > 0) tokens.Add(current.ToString());
        return tokens;
    }
}
