using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public class PhibyFocusAndLayoutTests
{
    private static readonly PixelRect Work = new(0, 0, 1920, 1040);
    private static readonly PhibyWindowPrefs P = PhibyWindowPrefs.Default;

    // ---- activité et mémoire

    [Fact]
    public void L_activite_suit_la_priorite_test_seance_devoirs()
    {
        Assert.Equal("test", PhibyLayout.Context(true, true, true));
        Assert.Equal("session", PhibyLayout.Context(false, true, true));
        Assert.Equal("homework", PhibyLayout.Context(false, false, true));
        Assert.Equal("normal", PhibyLayout.Context(false, false, false));
    }

    [Fact]
    public void La_cle_de_memoire_reste_compatible_et_se_separe_par_activite()
    {
        Assert.Equal(@"\\.\DISPLAY1", PhibyLayout.MemoryKey(P, @"\\.\DISPLAY1", "normal"));
        Assert.Equal(@"\\.\DISPLAY1|session", PhibyLayout.MemoryKey(P, @"\\.\DISPLAY1", "session"));
        Assert.Equal(@"\\.\DISPLAY1", PhibyLayout.MemoryKey(P with { MemoryByContext = false }, @"\\.\DISPLAY1", "test"));
    }

    [Fact]
    public void Chaque_activite_retient_sa_propre_taille()
    {
        var p = P.Remember("A", width: 500).Remember("A|test", width: 900);
        Assert.Equal(500, p.MemoryFor("A").Width);
        Assert.Equal(900, p.MemoryFor("A|test").Width);
    }

    [Fact]
    public void Une_hauteur_retenue_ne_sert_que_detachee_et_reste_dans_les_bornes()
    {
        var floating = P with { Floating = true };
        var r = PhibyLayout.Compute(floating, Work, 1.0, new MonitorMemory(600, 100, 100, 500));
        Assert.Equal(500, r.Height);
        Assert.Equal(600, r.Width);
        Assert.Equal(1040, PhibyLayout.Compute(P, Work, 1.0, new MonitorMemory(600, 100, 100, 500)).Height); // collée : hauteur des réglages
        Assert.Equal(1040, PhibyLayout.Compute(floating, Work, 1.0, new MonitorMemory(null, 0, 0, 99999)).Height);
        Assert.Equal(300, PhibyLayout.Compute(floating, Work, 1.0, new MonitorMemory(null, 0, 0, 120)).Height);
    }

    // ---- redimensionnement, déplacement, aimantation

    [Fact]
    public void Tirer_le_coin_bas_droit_agrandit_sans_bouger_le_coin_oppose()
    {
        var start = new PixelRect(100, 100, 400, 500);
        var r = PhibyLayout.Resize("se", start, 800, 900, Work, 1.0, 0);
        Assert.Equal(new PixelRect(100, 100, 700, 800), r);
    }

    [Fact]
    public void Tirer_le_bord_haut_ou_gauche_garde_le_bord_oppose_et_respecte_les_minimums()
    {
        var start = new PixelRect(1000, 200, 400, 500);
        var r = PhibyLayout.Resize("nw", start, 5000, 5000, Work, 1.0, 0); // curseur bien au-delà : minimum 320 x 300
        Assert.Equal(1400, r.Right);
        Assert.Equal(700, r.Bottom);
        Assert.Equal(320, r.Width);
        Assert.Equal(300, r.Height);
        var big = PhibyLayout.Resize("w", start, -50, 0, Work, 1.0, 0);
        Assert.Equal(0, big.X); // jamais hors de l'écran
        Assert.Equal(1400, big.Right);
    }

    [Fact]
    public void Le_redimensionnement_s_aimante_aux_bords_de_l_ecran()
    {
        var start = new PixelRect(1000, 200, 400, 500);
        Assert.Equal(1920, PhibyLayout.Resize("e", start, 1910, 0, Work, 1.0, 18).Right);
        Assert.Equal(1895, PhibyLayout.Resize("e", start, 1895, 0, Work, 1.0, 18).Right); // trop loin pour s'aimanter
        Assert.Equal(1040, PhibyLayout.Resize("s", start, 0, 1030, Work, 1.0, 18).Bottom);
    }

    [Fact]
    public void Le_deplacement_reste_dans_l_ecran_et_s_aimante_aux_bords_et_aux_coins()
    {
        var start = new PixelRect(500, 300, 400, 500);
        var free = PhibyLayout.Move(start, 700, 400, 100, 50, Work, 18);
        Assert.Equal(new PixelRect(600, 350, 400, 500), free);
        var corner = PhibyLayout.Move(start, 1510, 530, 0, 0, Work, 18); // x+400 = 1910 -> bord droit, y+500 = 1030 -> bord bas
        Assert.Equal(1520, corner.X);
        Assert.Equal(540, corner.Y);
        var topLeft = PhibyLayout.Move(start, 12, 9, 0, 0, Work, 18);
        Assert.Equal(0, topLeft.X);
        Assert.Equal(0, topLeft.Y);
        var out1 = PhibyLayout.Move(start, 9000, 9000, 0, 0, Work, 0);
        Assert.Equal(Work.Right, out1.Right);
        Assert.Equal(Work.Bottom, out1.Bottom);
        Assert.Equal(7, PhibyLayout.Move(start, 7, 300, 0, 0, Work, 0).X); // aimantation coupée
    }

    [Fact]
    public void L_aimantation_est_coupee_ou_reglee_par_les_options()
    {
        Assert.Equal(18, PhibyLayout.SnapPixels(P, 1.0));
        Assert.Equal(27, PhibyLayout.SnapPixels(P, 1.5));
        Assert.Equal(0, PhibyLayout.SnapPixels(P with { Snap = false }, 1.0));
        Assert.Equal(60, (P with { SnapDistance = 5000 }).Normalized().SnapDistance);
    }

    // ---- tailles prédéfinies

    [Fact]
    public void Les_tailles_predefinies_ont_des_largeurs_croissantes_et_le_plein_ecran_prend_tout()
    {
        var n = PhibyLayout.PresetWidth("narrow", Work, 1.0);
        var m = PhibyLayout.PresetWidth("medium", Work, 1.0);
        var w = PhibyLayout.PresetWidth("wide", Work, 1.0);
        Assert.True(n < m && m < w);
        Assert.Equal(320, n); // 1920 / 8 = 240 < minimum
        Assert.Equal(640, w);
        Assert.Equal(1920, PhibyLayout.PresetWidth("full", Work, 1.0));
    }

    [Fact]
    public void Etroit_moyen_large_gardent_le_panneau_colle_au_bord()
    {
        var p = PhibyLayout.ApplyPreset(P, "A", "wide", Work, 1.0, new PixelRect(1520, 0, 400, 1040));
        Assert.False(p.Floating);
        Assert.Equal(640, p.MemoryFor("A").Width);
        var r = PhibyLayout.Compute(p, Work, 1.0, p.MemoryFor("A"));
        Assert.Equal(1920, r.Right);
    }

    [Fact]
    public void Plein_ecran_detache_le_panneau_sur_toute_la_zone_utile_et_se_recompose()
    {
        var p = PhibyLayout.ApplyPreset(P, "A", "full", Work, 1.0, new PixelRect(1520, 0, 400, 1040));
        Assert.True(p.Floating);
        Assert.Equal(Work, PhibyLayout.Compute(p, Work, 1.0, p.MemoryFor("A")));
    }

    [Fact]
    public void Une_taille_predefinie_sur_un_panneau_detache_garde_son_cote_et_sa_hauteur()
    {
        var floating = P with { Floating = true };
        var p = PhibyLayout.ApplyPreset(floating, "A", "medium", Work, 1.0, new PixelRect(1320, 100, 600, 700));
        var m = p.MemoryFor("A");
        Assert.Equal(1920 - m.Width, m.X); // reste collé à droite
        Assert.Equal(700, m.Height);
        Assert.Equal(100, m.Y);
    }

    [Fact]
    public void Reinitialiser_la_disposition_efface_la_memoire_mais_garde_le_reste()
    {
        var p = (P with { Side = "left", Floating = true, MarginX = 30, Opacity = 80, Locked = true, Zoom = 150 }).Remember("A", 500, 10, 10, 600);
        var r = p.ResetLayout();
        Assert.Empty(r.Memory);
        Assert.False(r.Floating);
        Assert.Equal(0, r.MarginX);
        Assert.Equal(100, r.Zoom);
        Assert.Equal("left", r.Side);
        Assert.Equal(80, r.Opacity);
        Assert.True(r.Locked);
    }

    // ---- loupe et effacement

    [Fact]
    public void La_loupe_va_de_100_a_200_par_pas_de_10_et_est_inactive_si_coupee()
    {
        Assert.Equal(110, PhibyLayout.ZoomStep(100, +1));
        Assert.Equal(100, PhibyLayout.ZoomStep(100, -1));
        Assert.Equal(200, PhibyLayout.ZoomStep(200, +1));
        Assert.Equal(100, P.EffectiveZoom);
        Assert.Equal(150, (P with { Loupe = true, Zoom = 150 }).EffectiveZoom);
        Assert.Equal(200, (P with { Zoom = 900 }).Normalized().Zoom);
    }

    [Fact]
    public void La_fenetre_s_efface_quand_la_souris_est_partie_depuis_assez_longtemps()
    {
        var ghost = P with { Ghost = true, GhostDelaySeconds = 3, GhostOpacity = 25 };
        Assert.False(PhibyLayout.ShouldGhost(P, false, false, TimeSpan.FromMinutes(1)));                 // réglage coupé
        Assert.False(PhibyLayout.ShouldGhost(ghost, true, false, TimeSpan.FromMinutes(1)));              // souris dessus
        Assert.False(PhibyLayout.ShouldGhost(ghost, false, true, TimeSpan.FromMinutes(1)));              // en cours d'utilisation
        Assert.False(PhibyLayout.ShouldGhost(ghost, false, false, TimeSpan.FromSeconds(2)));             // trop tôt
        Assert.True(PhibyLayout.ShouldGhost(ghost, false, false, TimeSpan.FromSeconds(3)));
        Assert.Equal(25, PhibyLayout.EffectiveOpacity(ghost, false, true));
        Assert.Equal(100, PhibyLayout.EffectiveOpacity(ghost, false, false));
        Assert.Equal(70, PhibyLayout.EffectiveOpacity(ghost, true, false));
        Assert.Equal(25, PhibyLayout.EffectiveOpacity(ghost with { Opacity = 60 }, false, true)); // jamais plus opaque que le réglage
    }

    // ---- focus

    [Fact]
    public void Le_voile_assombri_suit_l_intensite_sans_jamais_etre_noir()
    {
        Assert.Equal(0, PhibyFocus.Look(P with { FocusIntensity = 0 }, false).WpfAlpha);
        Assert.Equal((byte)217, PhibyFocus.Look(P with { FocusIntensity = 100 }, false).WpfAlpha); // 255 * 0,85
        Assert.True(PhibyFocus.Look(P with { FocusIntensity = 60 }, false).WpfAlpha < PhibyFocus.Look(P with { FocusIntensity = 80 }, false).WpfAlpha);
        Assert.False(PhibyFocus.Look(P, false).Blur);
    }

    [Fact]
    public void Le_flou_demande_le_flou_windows_et_se_replie_sur_le_voile_sombre()
    {
        var blur = P with { FocusStyle = "blur", FocusIntensity = 70 };
        var ok = PhibyFocus.Look(blur, blurWorks: true);
        Assert.True(ok.Blur);
        Assert.True(ok.BlurTintAlpha > 0);
        var dim = PhibyFocus.Look(blur, blurWorks: false);
        Assert.False(dim.Blur);
        Assert.Equal(PhibyFocus.Look(P with { FocusIntensity = 70 }, false).WpfAlpha, dim.WpfAlpha);
        Assert.True(ok.WpfAlpha < dim.WpfAlpha);
        Assert.False(PhibyFocus.Look(blur with { FocusIntensity = 0 }, true).Blur); // intensité nulle : rien à flouter
    }

    [Fact]
    public void Les_ecrans_voiles_suivent_le_choix_et_ne_restent_jamais_vides()
    {
        Assert.Equal([0, 1, 2], PhibyFocus.MonitorsToCover("all", 3, 1));
        Assert.Equal([1], PhibyFocus.MonitorsToCover("phiby", 3, 1));
        Assert.Equal([0, 2], PhibyFocus.MonitorsToCover("others", 3, 1));
        Assert.Equal([0], PhibyFocus.MonitorsToCover("others", 1, 0)); // un seul écran : tout de même voilé
        Assert.Equal([0, 1], PhibyFocus.MonitorsToCover("inconnu", 2, 0));
    }

    [Fact]
    public void Le_declenchement_automatique_suit_le_reglage()
    {
        Assert.False(PhibyFocus.AutoWanted(P, true, true));                                         // « off »
        Assert.True(PhibyFocus.AutoWanted(P with { FocusAuto = "session" }, true, false));
        Assert.False(PhibyFocus.AutoWanted(P with { FocusAuto = "session" }, false, true));
        Assert.True(PhibyFocus.AutoWanted(P with { FocusAuto = "test" }, false, true));
        Assert.True(PhibyFocus.AutoWanted(P with { FocusAuto = "both" }, false, true));
        Assert.False(PhibyFocus.AutoWanted(P with { FocusAuto = "both", FocusEnabled = false }, true, true)); // « jamais »
    }

    [Fact]
    public void Le_focus_automatique_demarre_s_arrete_et_respecte_la_sortie_manuelle_et_le_verrou()
    {
        var p = P with { FocusAuto = "session" };
        Assert.Equal(PhibyFocus.AutoAction.Start, PhibyFocus.Decide(p, true, false, false, false, false));
        Assert.Equal(PhibyFocus.AutoAction.None, PhibyFocus.Decide(p, true, true, true, false, false));
        Assert.Equal(PhibyFocus.AutoAction.Stop, PhibyFocus.Decide(p, false, true, true, false, false));
        // lancé à la main : la fin de séance ne le coupe pas
        Assert.Equal(PhibyFocus.AutoAction.None, PhibyFocus.Decide(p, false, true, false, false, false));
        // l'élève a quitté le focus pendant la séance : pas de relance
        Assert.Equal(PhibyFocus.AutoAction.None, PhibyFocus.Decide(p, true, false, false, true, false));
        // verrou de révision : jamais de voile, et il s'arrête
        Assert.Equal(PhibyFocus.AutoAction.None, PhibyFocus.Decide(p, true, false, false, false, true));
        Assert.Equal(PhibyFocus.AutoAction.Stop, PhibyFocus.Decide(p, true, true, false, false, true));
    }

    // ---- fichier de réglages et partage

    [Fact]
    public void Les_valeurs_de_focus_et_de_disposition_inconnues_reviennent_au_defaut()
    {
        var bad = (P with { FocusStyle = "x", FocusMonitors = "y", FocusAuto = "z", FocusIntensity = 900, GhostOpacity = 1, GhostDelaySeconds = 0 }).Normalized();
        Assert.Equal("dim", bad.FocusStyle);
        Assert.Equal("all", bad.FocusMonitors);
        Assert.Equal("off", bad.FocusAuto);
        Assert.Equal(100, bad.FocusIntensity);
        Assert.Equal(10, bad.GhostOpacity);
        Assert.Equal(1, bad.GhostDelaySeconds);
    }

    [Fact]
    public void Un_ancien_fichier_sans_les_nouveaux_champs_se_lit_avec_les_valeurs_par_defaut()
    {
        var p = PhibyWindowPrefs.Parse("{\"side\":\"left\",\"memory\":{\"A\":{\"width\":500,\"x\":10,\"y\":20}}}");
        Assert.Equal("left", p.Side);
        Assert.True(p.Snap);
        Assert.Equal("dim", p.FocusStyle);
        Assert.Equal(500, p.MemoryFor("A").Width);
        Assert.Null(p.MemoryFor("A").Height);
    }

    [Fact]
    public void Les_tailles_absurdes_du_fichier_sont_oubliees()
    {
        var p = PhibyWindowPrefs.Parse("{\"memory\":{\"A\":{\"width\":3,\"height\":999999,\"x\":10,\"y\":20}}}");
        Assert.Null(p.MemoryFor("A").Width);
        Assert.Null(p.MemoryFor("A").Height);
        Assert.Equal(10, p.MemoryFor("A").X);
    }

    [Fact]
    public void L_export_puis_l_import_redonnent_la_meme_disposition_sans_toucher_au_reste()
    {
        var source = (P with { Side = "left", Floating = true, MarginX = 12, Locked = true, Loupe = true, Zoom = 130, Ghost = true, Snap = false, FocusIntensity = 33 })
            .Remember("A", 500, 10, 20, 600).Remember("A|test", 900);
        var json = PhibyLayoutShare.Export(source);
        Assert.DoesNotContain("shortcut", json, StringComparison.OrdinalIgnoreCase);
        var target = P with { FocusIntensity = 90, Opacity = 70 };
        var imported = PhibyLayoutShare.Import(json, target, out var error);
        Assert.Null(error);
        Assert.NotNull(imported);
        Assert.Equal("left", imported!.Side);
        Assert.True(imported.Floating);
        Assert.True(imported.Locked);
        Assert.False(imported.Snap);
        Assert.Equal(130, imported.Zoom);
        Assert.Equal(600, imported.MemoryFor("A").Height);
        Assert.Equal(900, imported.MemoryFor("A|test").Width);
        Assert.Equal(90, imported.FocusIntensity); // le focus n'est pas dans la disposition
        Assert.Equal(70, imported.Opacity);
    }

    [Theory]
    [InlineData("")]
    [InlineData("pas du json")]
    [InlineData("{\"side\":\"left\"}")]
    [InlineData("[1,2]")]
    [InlineData("{\"nemo-phiby-disposition\":99}")]
    public void Un_fichier_invalide_est_refuse_avec_un_message(string json)
    {
        Assert.Null(PhibyLayoutShare.Import(json, P, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void Un_fichier_importe_est_ramene_dans_les_bornes()
    {
        var imported = PhibyLayoutShare.Import("{\"nemo-phiby-disposition\":1,\"side\":\"haut\",\"marginX\":99999,\"zoom\":1,\"snapDistance\":-5}", P, out var error);
        Assert.Null(error);
        Assert.Equal("right", imported!.Side);
        Assert.Equal(PhibyWindowPrefs.MaxMargin, imported.MarginX);
        Assert.Equal(100, imported.Zoom);
        Assert.Equal(0, imported.SnapDistance);
    }
}
