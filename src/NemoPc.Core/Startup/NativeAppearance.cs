namespace NemoPc.Core.Startup;

/// <summary>
/// Interface unique : plus de thèmes à choisir (même règle que le site). Deux réglages d'apparence seulement : la couleur d'accent (6 choix, les mêmes que le site et l'app
/// Android) et le mode fêtes. Le clair/sombre suit Windows. Valeurs du site : <c>public/static/interface/tokens.css</c> de nemo-https.
/// </summary>
public static class NativeAppearance
{
    public static readonly IReadOnlyList<(string Hex, string Name)> Accents =
    [
        ("#4F8CFF", "Bleu"), ("#7A5CFF", "Violet"), ("#17B8A6", "Sarcelle"), ("#F0763C", "Orange"), ("#E8508A", "Rose"), ("#E3A92C", "Ambre")
    ];

    public const string DefaultAccent = "#4F8CFF";

    /// <summary>Une couleur d'accent connue, sinon la couleur par défaut (un réglage d'un ancien thème ou corrompu ne casse rien).</summary>
    public static string NormalizeAccent(string? hex)
    {
        var h = (hex ?? "").Trim().ToUpperInvariant();
        return Accents.Any(a => a.Hex == h) ? h : DefaultAccent;
    }

    private static (int R, int G, int B) Rgb(string hex) => (Convert.ToInt32(hex.Substring(1, 2), 16), Convert.ToInt32(hex.Substring(3, 2), 16), Convert.ToInt32(hex.Substring(5, 2), 16));

    private static double Luminance(int r, int g, int b)
    {
        static double Lin(int v) { var c = v / 255.0; return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
        return 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
    }

    /// <summary>Contraste WCAG entre deux couleurs « #RRGGBB » (1 à 21).</summary>
    public static double Contrast(string a, string b)
    {
        var (ar, ag, ab) = Rgb(a); var (br, bg, bb) = Rgb(b);
        var x = Luminance(ar, ag, ab); var y = Luminance(br, bg, bb);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>Le texte posé sur l'accent : noir ou blanc, selon le meilleur contraste (≥ 4,5:1 pour les six accents).</summary>
    public static string OnAccent(string accent) => Contrast(accent, "#000000") >= Contrast(accent, "#FFFFFF") ? "#000000" : "#FFFFFF";

    /// <summary>
    /// Accent LISIBLE (même calcul que readableAccent de nemo-https, src/appearance.js) : l'accent mélangé vers l'encre (clair) ou vers le
    /// blanc (sombre) juste assez pour 4,6:1 contre le fond le plus défavorable. Sert à l'anneau de focus (≥ 3:1 exigé par WCAG 1.4.11 ;
    /// avec l'accent brut, Ambre tombait à 1,9:1 et Sarcelle à 2,2:1 en clair).
    /// </summary>
    public static string ReadableAccent(string hex, bool dark)
    {
        var worst = dark ? "#1E2128" : "#EAE9E4";
        var (tr, tg, tb) = dark ? (255, 255, 255) : (0x14, 0x16, 0x1B);
        var (r, g, b) = Rgb(NormalizeAccent(hex));
        var result = NormalizeAccent(hex);
        for (var t = 0.0; t <= 1.0001; t += 0.02)
        {
            result = $"#{(int)Math.Round(r * (1 - t) + tr * t):X2}{(int)Math.Round(g * (1 - t) + tg * t):X2}{(int)Math.Round(b * (1 - t) + tb * t):X2}";
            if (Contrast(result, worst) >= 4.6) break;
        }
        return result;
    }

    /// <summary>Jetons de base (clair, sombre) : fond, panneau, texte, texte atténué, trait, neutre (ex-pastels).</summary>
    public readonly record struct Tokens(string Bg, string Card, string Ink, string Muted, string Line, string Neutral);
    public static readonly Tokens Light = new("#F2F1ED", "#FFFFFF", "#14161B", "#555B68", "#DCDAD3", "#F7F6F2");
    public static readonly Tokens Dark = new("#0C0D10", "#15171C", "#ECEDEF", "#A2A7B2", "#2A2D35", "#1A1D23");
}
