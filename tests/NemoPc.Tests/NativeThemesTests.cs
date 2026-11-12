using NemoPc.Core.Startup;

namespace NemoPc.Tests;

public class NativeThemesTests
{
    [Fact]
    public void Le_catalogue_a_les_18_themes_dans_l_ordre_des_paliers()
    {
        Assert.Equal(18, NativeThemes.Catalog.Count);
        Assert.Equal("", NativeThemes.Catalog[0].Id);
        Assert.Equal(0, NativeThemes.Catalog[0].Days);
        Assert.Equal(NativeThemes.Catalog.Select(t => t.Days).OrderBy(d => d), NativeThemes.Catalog.Select(t => t.Days));
        Assert.Equal(NativeThemes.Catalog.Count, NativeThemes.Catalog.Select(t => t.Id).Distinct().Count());
        Assert.Equal(200, NativeThemes.Catalog[^1].Days);
        Assert.Equal(["sobre", "epure", "pastel", "cahier", "tableau", "blueprint", "terminal", "arcade", "sable", "neon", "foret", "ocean", "crepuscule", "or", "cosmos", "glace", "encre"],
            NativeThemes.Catalog.Skip(1).Select(t => t.Id));
        Assert.Equal("sobre", NativeThemes.Resolve("sobre", 0).Id);
    }

    [Fact]
    public void Chaque_theme_a_un_nom_une_note_et_des_couleurs_lisibles()
    {
        foreach (var t in NativeThemes.Catalog)
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Name));
            Assert.False(string.IsNullOrWhiteSpace(t.Note));
            Assert.Equal(3, t.Swatch.Count);
            Assert.All(t.Swatch, c => Assert.NotNull(Rgba.Parse(c)));
            foreach (var (key, value) in t.Vars.Where(kv => kv.Key is "--bg" or "--bg-card" or "--text" or "--accent" or "--line"))
                Assert.True(Rgba.Parse(value) is not null, $"{t.Id} {key} = {value}");
        }
    }

    [Theory]
    [InlineData(0, "sobre")]
    [InlineData(2, "epure")]
    [InlineData(3, "pastel")]
    [InlineData(9, "tableau")]
    [InlineData(10, "blueprint")]
    [InlineData(200, "encre")]
    [InlineData(5000, "encre")]
    [InlineData(-4, "sobre")]
    public void Auto_donne_le_dernier_theme_debloque(int days, string expected) => Assert.Equal(expected, NativeThemes.Resolve("auto", days).Id);

    [Fact]
    public void Un_theme_choisi_reste_applique_tant_qu_il_est_debloque_sinon_auto()
    {
        Assert.Equal("pastel", NativeThemes.Resolve("pastel", 30).Id);
        Assert.Equal("", NativeThemes.Resolve("", 30).Id); // la charte d'origine reste un choix valable
        Assert.Equal("epure", NativeThemes.Resolve("neon", 2).Id); // série perdue : retombe sur le dernier débloqué
        Assert.Equal("epure", NativeThemes.Resolve("n'importe quoi", 2).Id);
        Assert.Equal("epure", NativeThemes.Resolve(null, 2).Id);
        Assert.Equal("auto", NativeThemes.NormalizeChoice("zzz"));
        Assert.Equal("neon", NativeThemes.NormalizeChoice("neon"));
    }

    [Fact]
    public void Le_prochain_theme_et_le_verrou_disent_combien_de_jours_il_reste()
    {
        var next = NativeThemes.Next(1)!.Value;
        Assert.Equal("pastel", next.Theme.Id);
        Assert.Equal(2, next.Remaining);
        Assert.Null(NativeThemes.Next(200));
        Assert.Equal("encore 2 jours", NativeThemes.LockText(NativeThemes.ById("pastel"), 1));
        Assert.Equal("encore 1 jour", NativeThemes.LockText(NativeThemes.ById("pastel"), 2));
        Assert.Equal("débloqué", NativeThemes.LockText(NativeThemes.ById("pastel"), 3));
        Assert.Equal(3, NativeThemes.Unlocked(1).Count);
    }

    [Fact]
    public void Les_couleurs_css_sont_lues()
    {
        Assert.Equal(new Rgba(255, 0x11, 0x16, 0x1F), Rgba.Parse("#11161F"));
        Assert.Equal(new Rgba(255, 0xFF, 0xAA, 0x00), Rgba.Parse("#fa0"));
        Assert.Equal(new Rgba(0, 0, 0, 0), Rgba.Parse("transparent"));
        Assert.Equal(new Rgba(255, 1, 2, 3), Rgba.Parse("rgb(1, 2, 3)"));
        Assert.Equal(new Rgba(46, 138, 92, 246), Rgba.Parse("rgba(138, 92, 246, 0.18)"));
        Assert.Null(Rgba.Parse("var(--line)"));
        Assert.Null(Rgba.Parse("#12"));
        Assert.Null(Rgba.Parse(""));
    }

    [Fact]
    public void Les_ombres_dures_sont_lues_et_les_ombres_floues_ou_absentes_donnent_aucune()
    {
        var line = Rgba.Parse("#000000")!.Value;
        var hard = NativeThemes.ParseShadow("5px 5px 0 #000000", line);
        Assert.Equal((5.0, 5.0), (hard.X, hard.Y));
        Assert.Equal(Rgba.Parse("#000000"), hard.Color);
        var soft = NativeThemes.ParseShadow("0 6px 0 rgba(138, 92, 246, 0.18)", line);
        Assert.Equal((0.0, 6.0), (soft.X, soft.Y));
        Assert.Equal((byte)46, soft.Color!.Value.A);
        Assert.Null(NativeThemes.ParseShadow("none", line).Color);
        Assert.Null(NativeThemes.ParseShadow("0 0 14px rgba(255, 46, 151, 0.55)", line).Color); // lueur : pas reproduite
        Assert.Null(NativeThemes.ParseShadow("n'importe quoi", line).Color);
    }

    [Fact]
    public void La_charte_d_origine_suit_le_theme_windows_et_les_autres_imposent_le_leur()
    {
        var charte = NativeThemes.ById("");
        Assert.False(NativeThemes.Style(charte, false).Dark);
        Assert.True(NativeThemes.Style(charte, true).Dark);
        Assert.Equal(14, NativeThemes.Style(charte, false).Radius);
        Assert.Equal(2, NativeThemes.Style(charte, false).Stroke);
        Assert.True(NativeThemes.Style(NativeThemes.ById("tableau"), false).Dark);
        Assert.False(NativeThemes.Style(NativeThemes.ById("ocean"), true).Dark);
    }

    [Fact]
    public void Un_theme_garde_les_valeurs_de_la_charte_qu_il_ne_surcharge_pas()
    {
        var epure = NativeThemes.Style(NativeThemes.ById("epure"), false);
        Assert.Equal(10, epure.Radius);
        Assert.Equal(1.5, epure.Stroke);
        Assert.Null(epure.ShadowColor);
        Assert.Equal(Rgba.Parse("#11161F"), epure.Text);
        var encre = NativeThemes.Style(NativeThemes.ById("encre"), false);
        Assert.Equal(0, encre.Radius);
        Assert.Equal((5.0, 5.0, 3.0), (encre.ShadowX, encre.ShadowY, encre.Stroke));
        Assert.Equal("impact", encre.DisplayFont);
        Assert.Equal("default", encre.BodyFont);
        var terminal = NativeThemes.Style(NativeThemes.ById("terminal"), false);
        Assert.Equal("mono", terminal.BodyFont);
        Assert.Equal(Rgba.Parse("#7BE595"), terminal.Accent);
        var cahier = NativeThemes.Style(NativeThemes.ById("cahier"), true);
        Assert.False(cahier.Dark);
        Assert.Equal("hand", cahier.BodyFont);
    }

    [Fact]
    public void Les_ombres_des_themes_suivent_leur_declaration()
    {
        Assert.Null(NativeThemes.Style(NativeThemes.ById("blueprint"), false).ShadowColor); // « none »
        var arcade = NativeThemes.Style(NativeThemes.ById("arcade"), false);
        Assert.Equal((4.0, 4.0), (arcade.ShadowX, arcade.ShadowY));
        Assert.Equal(Rgba.Parse("#F5EA4D"), arcade.ShadowColor);
        Assert.Null(NativeThemes.Style(NativeThemes.ById("neon"), false).ShadowColor); // lueur floue : aucune ombre dure
    }

    [Fact]
    public void Les_preferences_locales_gardent_le_theme_et_la_serie_et_les_anciens_fichiers_restent_lisibles()
    {
        var back = LocalPrefsData.Parse(new LocalPrefsData { ThemeChoice = "neon", StreakDays = 31 }.Serialize());
        Assert.Equal("neon", back.ThemeChoice);
        Assert.Equal(31, back.StreakDays);
        var old = LocalPrefsData.Parse("{\"reduceMotion\":true}");
        Assert.Equal("sobre", old.ThemeChoice);
        Assert.Equal(0, old.StreakDays);
        Assert.Equal("sobre", new LocalPrefsData().ThemeChoice);
        Assert.Equal("auto", LocalPrefsData.Parse("{\"themeChoice\":\"auto\"}").ThemeChoice);
    }

    [Fact]
    public void Sobre_suit_le_theme_windows_et_a_les_palettes_demandees_sans_ombre()
    {
        var light = NativeThemes.Style(NativeThemes.ById("sobre"), false);
        var dark = NativeThemes.Style(NativeThemes.ById("sobre"), true);
        Assert.Equal("#F2F4F5", light.Bg.Hex); Assert.Equal("#FBFBFC", light.Card.Hex);
        Assert.Equal("#14202B", light.Text.Hex); Assert.Equal("#5B6975", light.Muted.Hex);
        Assert.Equal("#7C8995", light.Border.Hex); Assert.Equal("#D9DEE2", light.Line.Hex);
        Assert.Equal("#2F5D7C", light.Accent.Hex); Assert.Equal("#E3ECF2", light.AccentBg.Hex); Assert.Equal("#FFFFFF", light.OnAccent.Hex);
        Assert.Equal("#0F1418", dark.Bg.Hex); Assert.Equal("#151C22", dark.Card.Hex);
        Assert.Equal("#E6ECF0", dark.Text.Hex); Assert.Equal("#93A1AD", dark.Muted.Hex);
        Assert.Equal("#66788A", dark.Border.Hex); Assert.Equal("#26313A", dark.Line.Hex);
        Assert.Equal("#7FB0D0", dark.Accent.Hex); Assert.Equal("#1B2A35", dark.AccentBg.Hex); Assert.Equal("#0F1418", dark.OnAccent.Hex);
        Assert.All(new[] { light, dark }, s => { Assert.Equal(8, s.Radius); Assert.Equal(1, s.Stroke); Assert.Null(s.ShadowColor); Assert.False(s.HasGlow); });
        Assert.True(Contrast(light.Text, light.Bg) >= 4.5); Assert.True(Contrast(dark.Text, dark.Bg) >= 4.5);
        Assert.True(Contrast(light.Border, light.Bg) >= 3); Assert.True(Contrast(dark.Border, dark.Bg) >= 3);
    }

    [Theory]
    [InlineData("default", "default")]
    [InlineData("serif", "Georgia")]
    [InlineData("system", "Segoe UI")]
    [InlineData("mono", "DM Mono")]
    [InlineData("unknown", "default")]
    public void Les_cles_de_police_sont_traduites_sans_WPF(string key, string family) => Assert.Equal(family, NativeThemes.FontFamilyForKey(key));

    private static double Contrast(Rgba a, Rgba b)
    {
        static double L(byte r, byte g, byte b)
        {
            static double C(byte c) { var x = c / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * C(r) + 0.7152 * C(g) + 0.0722 * C(b);
        }
        var x = L(a.R, a.G, a.B); var y = L(b.R, b.G, b.B);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static ThemeStyle StyleOf(string id) => NativeThemes.Style(NativeThemes.ById(id)!, false);

    [Theory]
    [InlineData("cahier", ThemeBackground.Grid, 26)]
    [InlineData("blueprint", ThemeBackground.Grid, 28)]
    [InlineData("neon", ThemeBackground.Grid, 34)]
    public void Les_themes_quadrilles_ont_un_fond_quadrille_au_bon_pas(string id, string kind, double step)
    {
        var bg = StyleOf(id).Background;
        Assert.NotNull(bg);
        Assert.Equal(kind, bg!.Kind);
        Assert.Equal(step, bg.Step);
        Assert.NotNull(bg.Line);
    }

    [Fact]
    public void Crepuscule_a_un_degrade_et_cosmos_des_etoiles()
    {
        var sunset = StyleOf("crepuscule").Background!;
        Assert.Equal(ThemeBackground.Gradient, sunset.Kind);
        Assert.Equal("#2A1038", sunset.From!.Value.Hex);
        Assert.Equal("#5A1F4F", sunset.To!.Value.Hex);
        Assert.Equal(ThemeBackground.Stars, StyleOf("cosmos").Background!.Kind);
    }

    [Fact]
    public void Les_autres_themes_n_ont_pas_de_fond_particulier()
    {
        foreach (var id in new[] { "epure", "pastel", "tableau", "terminal", "arcade", "sable", "foret", "ocean", "or", "glace", "encre" })
            Assert.Null(StyleOf(id).Background);
        Assert.Null(NativeThemes.Style(NativeThemes.Catalog[0], false).Background);
    }

    [Fact]
    public void Neon_et_cosmos_ont_une_lueur_floue_les_autres_non()
    {
        var neon = StyleOf("neon");
        Assert.True(neon.HasGlow);
        Assert.Equal(14, neon.GlowBlur);
        Assert.Equal(0.55, neon.GlowColor!.Value.A / 255.0, 2);
        Assert.Equal(18, StyleOf("cosmos").GlowBlur);
        Assert.False(StyleOf("encre").HasGlow);   // ombre dure : pas de lueur
        Assert.False(StyleOf("epure").HasGlow);   // « none »
        Assert.False(NativeThemes.Style(NativeThemes.Catalog[0], false).HasGlow);
    }

    [Theory]
    [InlineData("0 0 14px rgba(255, 46, 151, 0.55)", true, 14)]
    [InlineData("0 6px 0 rgba(1, 2, 3, 0.2)", false, 0)]
    [InlineData("none", false, 0)]
    [InlineData("n'importe quoi", false, 0)]
    [InlineData("", false, 0)]
    public void ParseGlow_ne_garde_que_les_ombres_floues(string css, bool glow, double blur)
    {
        var parsed = NativeThemes.ParseGlow(css);
        Assert.Equal(glow, parsed is not null);
        if (glow) Assert.Equal(blur, parsed!.Value.Blur);
    }
}
