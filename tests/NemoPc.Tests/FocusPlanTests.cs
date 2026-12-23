using NemoPc.Core.Focus;

namespace NemoPc.Tests;

public class FocusPlanTests
{
    // Le decalage (offset) est ignore par FocusPlan.ActiveMode : seuls Hour/Minute/DayOfWeek comptent
    // (voir le commentaire sur ActiveMode) — TimeSpan.Zero est un choix arbitraire, comme TestData.Now.
    private static DateTimeOffset At(int hour, int minute) => new(2026, 9, 28, hour, minute, 0, TimeSpan.Zero); // lundi

    private static FocusZone Zone(string mode, string start, string end, int[]? days = null, string? date = null) => new()
    {
        Id = "z", Mode = mode, Start = start, End = end, Days = days?.ToList(), Date = date
    };

    [Fact]
    public void Rien_d_actif_en_dehors_des_creneaux()
    {
        var zones = new[] { Zone("inclusion", "08:00", "17:00", days: new[] { 1 }) };
        Assert.Null(FocusPlan.ActiveMode(zones, At(7, 0)));
        Assert.Null(FocusPlan.ActiveMode(zones, At(17, 0))); // fin exclue
        Assert.Equal("inclusion", FocusPlan.ActiveMode(zones, At(8, 0))); // debut inclus
    }

    [Fact]
    public void Chevauchement_de_modes_differents_inclusion_l_emporte()
    {
        var zones = new[]
        {
            Zone("exclusion", "08:00", "20:00", days: new[] { 1 }),
            Zone("inclusion", "09:00", "17:00", days: new[] { 1 })
        };
        Assert.Equal("exclusion", FocusPlan.ActiveMode(zones, At(8, 30)));
        Assert.Equal("inclusion", FocusPlan.ActiveMode(zones, At(10, 0)));
        Assert.Equal("exclusion", FocusPlan.ActiveMode(zones, At(18, 0)));
    }

    [Fact]
    public void Deux_creneaux_du_meme_mode_qui_se_touchent_restent_actifs_sans_trou()
    {
        var zones = new[]
        {
            Zone("exclusion", "08:00", "12:00", days: new[] { 1 }),
            Zone("exclusion", "12:00", "18:00", days: new[] { 1 })
        };
        Assert.Equal("exclusion", FocusPlan.ActiveMode(zones, At(11, 59)));
        Assert.Equal("exclusion", FocusPlan.ActiveMode(zones, At(12, 0)));
    }

    [Fact]
    public void Un_creneau_ponctuel_ne_s_applique_qu_a_ce_jour_la()
    {
        var zones = new[] { Zone("inclusion", "08:00", "17:00", date: "2026-09-29") };
        Assert.Null(FocusPlan.ActiveMode(zones, At(10, 0))); // 2026-09-28, pas le bon jour
    }

    [Fact]
    public void Un_mode_annonce_puis_termine_ne_s_applique_plus()
    {
        var zones = new[] { Zone("inclusion", "08:00", "16:45", days: new[] { 1 }) };
        Assert.Equal("inclusion", FocusPlan.StillActive("inclusion", zones, At(16, 30)));
        Assert.Null(FocusPlan.StillActive("inclusion", zones, At(17, 0))); // sortie d'un verrou après la fin du créneau
        Assert.Null(FocusPlan.StillActive(null, zones, At(10, 0))); // pas encore annoncé
    }

    [Fact]
    public void Aucun_creneau_ne_donne_rien()
    {
        Assert.Null(FocusPlan.ActiveMode(Array.Empty<FocusZone>(), At(10, 0)));
    }
}
