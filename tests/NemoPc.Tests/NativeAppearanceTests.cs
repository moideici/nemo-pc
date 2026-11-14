using NemoPc.Core.Startup;

namespace NemoPc.Tests;

public class NativeAppearanceTests
{
    [Fact]
    public void Les_six_accents_sont_ceux_du_site()
        => Assert.Equal(["#4F8CFF", "#7A5CFF", "#17B8A6", "#F0763C", "#E8508A", "#E3A92C"], NativeAppearance.Accents.Select(a => a.Hex));

    [Theory]
    [InlineData("#4f8cff", "#4F8CFF")]
    [InlineData("#E3A92C", "#E3A92C")]
    [InlineData("#123456", "#4F8CFF")]
    [InlineData("", "#4F8CFF")]
    [InlineData(null, "#4F8CFF")]
    public void Un_accent_inconnu_retombe_sur_le_defaut(string? input, string expected) => Assert.Equal(expected, NativeAppearance.NormalizeAccent(input));

    [Fact]
    public void Le_texte_sur_chaque_accent_est_lisible_AA()
    {
        foreach (var (hex, _) in NativeAppearance.Accents)
            Assert.True(NativeAppearance.Contrast(hex, NativeAppearance.OnAccent(hex)) >= 4.5, hex);
    }

    [Fact]
    public void Le_texte_et_le_texte_attenue_sont_lisibles_sur_fond_et_panneau_en_clair_et_en_sombre()
    {
        foreach (var t in new[] { NativeAppearance.Light, NativeAppearance.Dark })
        {
            Assert.True(NativeAppearance.Contrast(t.Ink, t.Bg) >= 7, "texte / fond");
            Assert.True(NativeAppearance.Contrast(t.Ink, t.Card) >= 7, "texte / panneau");
            Assert.True(NativeAppearance.Contrast(t.Muted, t.Bg) >= 4.5, "atténué / fond");
            Assert.True(NativeAppearance.Contrast(t.Muted, t.Card) >= 4.5, "atténué / panneau");
            Assert.True(NativeAppearance.Contrast(t.Ink, t.Neutral) >= 7, "texte / neutre");
        }
    }

    [Fact]
    public void Un_ancien_fichier_de_preferences_sans_accent_prend_l_accent_par_defaut()
    {
        var prefs = LocalPrefsData.Parse("""{"ThemeChoice":"terminal","FestiveThemes":false}""");
        Assert.Equal(NativeAppearance.DefaultAccent, prefs.Accent);
        Assert.False(prefs.FestiveThemes);
    }
}
