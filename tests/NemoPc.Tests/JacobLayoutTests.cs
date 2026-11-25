using NemoPc.Core.Ai;
using NemoPc.Core.Layout;

namespace NemoPc.Tests;

/// <summary>L'agencement de Jacob (quart, moitié du 2e écran, atelier) : calcul pur, sans fenêtre ni Windows.</summary>
public class JacobLayoutTests
{
    /// <summary>Un écran dont la zone utile perd 48 px en bas (barre des tâches), à l'échelle donnée ; tailles en pixels PHYSIQUES.</summary>
    private static PanelScreen Screen(string id, int x, int y, int width, int height, bool primary = false, double scale = 1.0, int taskbar = 48) =>
        new(id, new PixelRect(x, y, width, height), new PixelRect(x, y, width, height - taskbar), primary, scale);

    private static readonly PanelScreen Main = Screen(@"\\.\DISPLAY1", 0, 0, 1920, 1080, primary: true);
    private static readonly PanelScreen Second = Screen(@"\\.\DISPLAY2", 1920, 0, 2560, 1440);

    [Fact]
    public void Un_seul_ecran_donne_le_quart_au_bord_droit_sur_toute_la_hauteur_utile()
    {
        var plan = PanelLayout.Plan([Main], wanted: null)!;
        Assert.Equal(PanelMode.Quarter, plan.Mode);
        Assert.True(plan.Reserve);
        // 25 % de 1920 = 480 px (entre 420 et 620) ; collé au bord droit, de haut en bas de la zone utile.
        Assert.Equal(new PixelRect(1920 - 480, 0, 480, 1032), plan.Rect);
        Assert.Null(plan.Note);
    }

    [Theory]
    [InlineData(1280, 420)]   // 25 % = 320 : relevé à 420
    [InlineData(1600, 420)]   // 400 : relevé à 420
    [InlineData(2000, 500)]   // 25 % exact
    [InlineData(2560, 620)]   // 640 : plafonné à 620
    [InlineData(3840, 620)]
    public void La_largeur_du_quart_est_bornee_entre_420_et_620_pixels_logiques(int width, int expected)
    {
        Assert.Equal(expected, PanelLayout.QuarterWidthDip(Screen("A", 0, 0, width, 1080, primary: true)));
    }

    [Fact]
    public void Sur_un_tres_petit_ecran_le_quart_ne_depasse_jamais_la_moitie()
    {
        var tiny = Screen("A", 0, 0, 640, 480, primary: true);
        Assert.Equal(320, PanelLayout.QuarterWidthDip(tiny));
        Assert.True(PanelLayout.Plan([tiny], null)!.Rect.Width <= 320);
    }

    [Fact]
    public void Avec_plusieurs_ecrans_Jacob_prend_la_moitie_droite_du_plus_grand_ecran_secondaire()
    {
        var small = Screen(@"\\.\DISPLAY3", -1280, 0, 1280, 720);
        var plan = PanelLayout.Plan([Main, small, Second], null)!;
        Assert.Equal(PanelMode.Half, plan.Mode);
        Assert.Equal(Second.Id, plan.ScreenId); // le plus grand des écrans non principaux, comme DualScreen.Plan
        Assert.Equal(new PixelRect(1920 + 1280, 0, 1280, 1440 - 48), plan.Rect);
        Assert.True(plan.Reserve);
    }

    [Fact]
    public void Demander_la_moitie_sans_ecran_secondaire_donne_le_quart_avec_une_phrase()
    {
        var plan = PanelLayout.Plan([Main], PanelMode.Half)!;
        Assert.Equal(PanelMode.Quarter, plan.Mode);
        Assert.Contains("seul écran", plan.Note);
    }

    [Fact]
    public void L_atelier_prend_toute_la_zone_utile_sans_reserver_de_bord_et_seulement_sur_un_grand_ecran()
    {
        var plan = PanelLayout.Plan([Main, Second], PanelMode.Workshop)!;
        Assert.Equal(PanelMode.Workshop, plan.Mode);
        Assert.Equal(Second.Work, plan.Rect);
        Assert.False(plan.Reserve);

        // Un seul écran de 1 366 px : trop étroit pour trois colonnes -> quart, et on le dit.
        var laptop = Screen("L", 0, 0, 1366, 768, primary: true);
        var small = PanelLayout.Plan([laptop], PanelMode.Workshop)!;
        Assert.Equal(PanelMode.Quarter, small.Mode);
        Assert.Contains("trop étroit", small.Note);
        Assert.False(PanelLayout.CanWorkshop(laptop));
        Assert.True(PanelLayout.CanWorkshop(Main));
    }

    [Fact]
    public void Un_ecran_secondaire_trop_etroit_pour_l_atelier_donne_la_moitie()
    {
        var portrait = Screen("P", 1920, 0, 1080, 1920);
        var plan = PanelLayout.Plan([Main, portrait], PanelMode.Workshop)!;
        Assert.Equal(PanelMode.Half, plan.Mode);
        Assert.Equal("P", plan.ScreenId);
        Assert.Equal(540, plan.Rect.Width);
    }

    [Fact]
    public void Les_dpi_melanges_donnent_des_pixels_physiques_selon_l_echelle_de_chaque_ecran()
    {
        // 125 % : 1920x1080 physiques = 1536 px logiques ; le quart = 25 % = 384 -> relevé à 420 logiques = 525 physiques.
        var scaled = Screen("A", 0, 0, 1920, 1080, primary: true, scale: 1.25);
        Assert.Equal(525, PanelLayout.Plan([scaled], null)!.Rect.Width);
        // 100 % : 480 physiques ; la même disposition sur l'autre écran n'est pas la même en pixels, mais la même en logique.
        var plain = Screen("B", 0, 0, 1920, 1080, primary: true);
        Assert.Equal(480, PanelLayout.Plan([plain], null)!.Rect.Width);
        // 150 % sur le secondaire : la moitié se compte sur la zone utile physique, pas sur l'échelle.
        var second150 = Screen("C", 1920, 0, 3840, 2160, scale: 1.5);
        Assert.Equal(1920, PanelLayout.Plan([scaled, second150], null)!.Rect.Width);
    }

    [Fact]
    public void La_largeur_tiree_a_la_souris_est_ramenee_dans_des_bornes_sures()
    {
        Assert.Equal(700, PanelLayout.Plan([Main], PanelMode.Quarter, widthDip: 700)!.Rect.Width);
        Assert.Equal(PanelLayout.MinResizeDip, PanelLayout.Plan([Main], PanelMode.Quarter, widthDip: 50)!.Rect.Width);
        Assert.Equal(PanelLayout.MaxResizeDip, PanelLayout.Plan([Main], PanelMode.Quarter, widthDip: 5000)!.Rect.Width); // 900 < 960 (la moitié de 1920)
        // Moitié : entre 30 % et 70 % de l'écran.
        Assert.Equal((int)Math.Round(2560 * 0.3), PanelLayout.Plan([Main, Second], PanelMode.Half, widthDip: 100)!.Rect.Width);
        Assert.Equal((int)Math.Round(2560 * 0.7), PanelLayout.Plan([Main, Second], PanelMode.Half, widthDip: 9999)!.Rect.Width);
    }

    [Fact]
    public void La_configuration_d_ecrans_ne_depend_ni_de_l_ordre_ni_de_la_place_ni_de_l_echelle()
    {
        var a = PanelLayout.ConfigKey([Main, Second]);
        Assert.Equal(a, PanelLayout.ConfigKey([Second, Main]));
        Assert.Equal(a, PanelLayout.ConfigKey([Main with { Scale = 1.5 }, Second with { Bounds = new PixelRect(-2560, 0, 2560, 1440) }]));
        Assert.NotEqual(a, PanelLayout.ConfigKey([Main])); // débranché
        Assert.NotEqual(a, PanelLayout.ConfigKey([Main, Second with { Bounds = new PixelRect(1920, 0, 1920, 1080) }])); // autre résolution
        Assert.NotEqual(PanelLayout.ConfigKey([Main]), PanelLayout.ConfigKey([Main with { Primary = false }])); // l'écran principal est marqué
    }

    [Fact]
    public void Le_choix_est_retenu_par_configuration_et_retrouve_au_rebranchement()
    {
        var one = PanelLayout.ConfigKey([Main]);
        var two = PanelLayout.ConfigKey([Main, Second]);
        var memory = PanelLayout.Remember(null, two, PanelMode.Workshop, null);
        memory = PanelLayout.Remember(memory, one, PanelMode.Quarter, 560);

        Assert.Equal((PanelMode.Workshop, (int?)null), PanelLayout.Recall(memory, two));
        Assert.Equal((PanelMode.Quarter, (int?)560), PanelLayout.Recall(memory, one));
        Assert.Null(PanelLayout.Recall(memory, "autre"));
        Assert.Null(PanelLayout.Recall(null, one));
        // Remember ne modifie pas le dictionnaire reçu.
        var before = PanelLayout.Remember(null, one, PanelMode.Half, null);
        _ = PanelLayout.Remember(before, two, PanelMode.Quarter, null);
        Assert.Single(before);
    }

    [Fact]
    public void Une_memoire_absurde_est_ignoree_et_la_memoire_reste_bornee()
    {
        var bad = new Dictionary<string, PanelMemoryEntry> { ["k"] = new("cinema", 50) };
        Assert.Null(PanelLayout.Recall(bad, "k"));
        var memory = new Dictionary<string, PanelMemoryEntry>();
        for (var i = 0; i < 40; i++) memory = PanelLayout.Remember(memory, "cfg" + i, PanelMode.Half, 20000);
        Assert.Equal(24, memory.Count);
        Assert.Contains("cfg39", memory.Keys);
        Assert.DoesNotContain("cfg0", memory.Keys);
        Assert.All(memory.Values, e => Assert.Null(e.WidthDip)); // 20000 px n'est pas une largeur
    }

    [Fact]
    public void Apres_la_requete_de_barre_d_application_on_garde_le_bord_rendu_et_notre_largeur()
    {
        // Windows rétrécit la zone demandée (une autre barre occupe 70 px à droite) : notre largeur est remise contre CE bord.
        var queried = new PixelRect(0, 0, 1850, 1032);
        Assert.Equal(new PixelRect(1850 - 480, 0, 480, 1032), PanelLayout.SettleAppBar(queried, 480));
        // Jamais plus large que la zone rendue.
        Assert.Equal(300, PanelLayout.SettleAppBar(new PixelRect(0, 0, 300, 500), 900).Width);
    }

    [Fact]
    public void Sans_ecran_il_n_y_a_pas_de_plan_et_un_ecran_sans_drapeau_principal_sert_quand_meme()
    {
        Assert.Null(PanelLayout.Plan([], null));
        var noPrimary = Screen("X", 0, 0, 1920, 1080);
        Assert.Equal("X", PanelLayout.Main([noPrimary])!.Value.Id);
        Assert.Equal(PanelMode.Quarter, PanelLayout.Automatic([noPrimary]));
    }

    [Fact]
    public void Les_noms_de_disposition_se_lisent_et_s_ecrivent_sans_perte()
    {
        foreach (var mode in Enum.GetValues<PanelMode>()) Assert.Equal(mode, PanelModes.Parse(PanelModes.Id(mode)));
        Assert.Equal(PanelMode.Half, PanelModes.Parse("moitié"));
        Assert.Null(PanelModes.Parse("auto"));
        Assert.Null(PanelModes.Parse(null));
    }

    [Fact]
    public void La_zone_utile_rendue_par_Windows_apres_la_reservation_ne_decale_pas_Jacob_a_chaque_calcul()
    {
        var ours = new PixelRect(1440, 0, 480, 1032);
        var shrunk = new PixelRect(0, 0, 1440, 1032); // Windows : la zone utile s'arrête au bord de Jacob
        Assert.Equal(new PixelRect(0, 0, 1920, 1032), PanelLayout.WithoutOwnBar(shrunk, ours));
        Assert.Equal(shrunk, PanelLayout.WithoutOwnBar(shrunk, null));                              // pas réservé : rien à rendre
        Assert.Equal(shrunk, PanelLayout.WithoutOwnBar(shrunk, new PixelRect(1800, 0, 120, 1032))); // une autre barre, pas la nôtre
        // Rejouer le calcul sur la zone « rendue » donne le même plan, au pixel près, à chaque tour.
        var screen = Screen("A", 0, 0, 1920, 1080, primary: true);
        var first = PanelLayout.Plan([screen], null)!.Rect;
        var again = PanelLayout.Plan([screen with { Work = PanelLayout.WithoutOwnBar(new PixelRect(0, 0, 1920 - first.Width, 1032), first) }], null)!.Rect;
        Assert.Equal(first, again);
    }

    [Fact]
    public void Un_replacement_n_a_lieu_que_si_le_rectangle_a_vraiment_change()
    {
        var a = new PixelRect(1440, 0, 480, 1032);
        Assert.False(PanelLayout.Differs(a, a with { X = 1441 }));
        Assert.True(PanelLayout.Differs(a, a with { Width = 520 }));
    }
}
