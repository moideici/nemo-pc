using NemoPc.Core.Startup;

namespace NemoPc.Tests;

public class NativeThemeEventsTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    [Fact]
    public void Le_catalogue_a_21_fetes_aux_ids_uniques()
    {
        Assert.Equal(21, NativeThemeEvents.Catalog.Count);
        Assert.Equal(21, NativeThemeEvents.Catalog.Select(e => e.Id).Distinct().Count());
        Assert.All(NativeThemeEvents.Catalog, e => { Assert.StartsWith("fete-", e.Id); Assert.Equal(3, e.Swatch.Count); Assert.NotEmpty(e.Emoji); });
    }

    [Theory]
    [InlineData(2025, 4, 20)]
    [InlineData(2026, 4, 5)]
    [InlineData(2027, 3, 28)]
    public void Paques_est_calcule(int year, int month, int day) => Assert.Equal(D(year, month, day), NativeThemeEvents.EasterSunday(year));

    [Fact]
    public void Saint_Valentin_2026_du_13_au_15_fevrier()
    {
        var w = NativeThemeEvents.Windows(2026).Single(x => x.Id == "fete-saint-valentin");
        Assert.Equal(D(2026, 2, 13), w.From);
        Assert.Equal(D(2026, 2, 15), w.To);
        Assert.Equal("fete-saint-valentin", NativeThemeEvents.ActiveEvent(D(2026, 2, 14))?.Id);
        Assert.Null(NativeThemeEvents.ActiveEvent(D(2026, 2, 12)));
    }

    [Fact]
    public void Noel_du_22_au_26_decembre()
    {
        var w = NativeThemeEvents.Windows(2026).Single(x => x.Id == "fete-noel");
        Assert.Equal((D(2026, 12, 22), D(2026, 12, 26)), (w.From, w.To));
        Assert.Equal("fete-noel", NativeThemeEvents.ActiveEvent(D(2026, 12, 24))?.Id);
    }

    [Fact]
    public void Halloween_du_28_octobre_au_1er_novembre()
    {
        var w = NativeThemeEvents.Windows(2026).Single(x => x.Id == "fete-halloween");
        Assert.Equal((D(2026, 10, 28), D(2026, 11, 1)), (w.From, w.To));
        Assert.Equal("fete-halloween", NativeThemeEvents.ActiveEvent(D(2026, 11, 1))?.Id);
        Assert.Null(NativeThemeEvents.ActiveEvent(D(2026, 11, 2)));
    }

    [Fact]
    public void Le_nouvel_an_deborde_sur_decembre()
    {
        Assert.Equal("fete-nouvel-an", NativeThemeEvents.ActiveEvent(D(2026, 12, 31))?.Id);
        Assert.Equal("fete-nouvel-an", NativeThemeEvents.ActiveEvent(D(2027, 1, 2))?.Id);
        Assert.Null(NativeThemeEvents.ActiveEvent(D(2027, 1, 3)));
    }

    [Fact]
    public void Un_jour_ordinaire_n_a_pas_de_fete()
    {
        Assert.Null(NativeThemeEvents.ActiveEvent(D(2026, 11, 3)));
        Assert.Null(NativeThemeEvents.ActiveEvent(D(2026, 8, 10)));
    }

    [Fact]
    public void Nouvel_an_chinois_en_table_et_rien_hors_table()
    {
        Assert.Equal(D(2026, 2, 17), NativeThemeEvents.ChineseNewYear(2026));
        Assert.Equal("fete-nouvel-an-chinois", NativeThemeEvents.ActiveEvent(D(2027, 2, 8))?.Id);
        Assert.Null(NativeThemeEvents.ChineseNewYear(2041));
        Assert.DoesNotContain(NativeThemeEvents.Windows(2041), w => w.Id == "fete-nouvel-an-chinois");
        Assert.Null(NativeThemeEvents.ActiveEvent(D(2041, 2, 10)));
    }

    [Fact]
    public void Mardi_gras_suit_paques()
    {
        var w = NativeThemeEvents.Windows(2026).Single(x => x.Id == "fete-mardi-gras");
        Assert.Equal(D(2026, 2, 16), w.From); // Pâques 5 avril - 47 jours = 17 février
        Assert.Equal(D(2026, 2, 18), w.To);
    }

    [Fact]
    public void Chaque_theme_de_fete_donne_un_style_lisible()
    {
        foreach (var ev in NativeThemeEvents.Catalog)
        {
            var s = NativeThemeEvents.Style(ev, systemDark: false);
            Assert.Equal(ev.Vars.ContainsKey("color-scheme"), s.Dark);
            Assert.Equal(Rgba.Parse(ev.Swatch[0]), s.Bg);
            Assert.Equal(Rgba.Parse(ev.Swatch[2]), s.Accent);
        }
        Assert.Equal("mono", NativeThemeEvents.Style(NativeThemeEvents.ById("fete-pi-day")!, false).BodyFont);
        Assert.Equal("serif", NativeThemeEvents.Style(NativeThemeEvents.ById("fete-livre")!, false).BodyFont);
    }

    [Fact]
    public void La_date_de_Paris_passe_minuit_avant_l_UTC()
    {
        Assert.Equal(D(2026, 12, 25), NativeThemeEvents.ParisToday(new DateTimeOffset(2026, 12, 24, 23, 30, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Les_preferences_activent_les_fetes_par_defaut()
    {
        Assert.True(new LocalPrefsData().FestiveThemes);
        Assert.True(LocalPrefsData.Parse("{\"themeChoice\":\"neon\"}").FestiveThemes);
        Assert.False(LocalPrefsData.Parse("{\"festiveThemes\":false}").FestiveThemes);
    }
}
