using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public class PhibyWindowPrefsTests
{
    private static readonly PixelRect Work = new(0, 0, 1920, 1040);
    private static readonly MonitorMemory None = new();

    [Fact]
    public void Par_defaut_le_panneau_est_colle_a_droite_sur_toute_la_hauteur()
    {
        var r = PhibyLayout.Compute(PhibyWindowPrefs.Default, Work, 1.0, None);
        Assert.Equal(400, r.Width); // 1920 / 6 = 320, mais jamais sous 400 pixels logiques
        Assert.Equal(1920, r.Right);
        Assert.Equal(0, r.Y);
        Assert.Equal(1040, r.Height);
    }

    [Fact]
    public void A_gauche_avec_marges_et_hauteur_en_pourcentage()
    {
        var prefs = PhibyWindowPrefs.Default with { Side = "left", MarginX = 20, MarginY = 10, HeightMode = "percent", HeightPercent = 80, Width = "large" };
        var r = PhibyLayout.Compute(prefs, Work, 1.0, None);
        Assert.Equal(20, r.X);
        Assert.Equal(480, r.Width); // 1920 / 4
        Assert.Equal((int)((1040 - 20) * 0.8), r.Height);
        Assert.Equal((1040 - r.Height) / 2, r.Y); // centré
    }

    [Fact]
    public void L_echelle_d_affichage_agrandit_les_marges_et_le_minimum()
    {
        var r = PhibyLayout.Compute(PhibyWindowPrefs.Default with { MarginX = 10 }, new PixelRect(0, 0, 2880, 1560), 1.5, None);
        Assert.Equal(2880 - 15 - r.Width, r.X);
        Assert.Equal(600, r.Width); // 400 * 1,5 (2880 / 6 = 480 < 600)
    }

    [Fact]
    public void La_largeur_retenue_l_emporte_et_reste_dans_les_bornes()
    {
        Assert.Equal(700, PhibyLayout.Compute(PhibyWindowPrefs.Default, Work, 1.0, new MonitorMemory(Width: 700)).Width);
        Assert.Equal(320, PhibyLayout.Compute(PhibyWindowPrefs.Default, Work, 1.0, new MonitorMemory(Width: 50)).Width);
        Assert.Equal((int)(1920 * 0.7), PhibyLayout.Compute(PhibyWindowPrefs.Default, Work, 1.0, new MonitorMemory(Width: 5000)).Width);
    }

    [Fact]
    public void Le_mode_test_elargit_et_le_mode_reduit_retrecit()
    {
        var wide = PhibyLayout.Compute(PhibyWindowPrefs.Default, Work, 1.0, None, wide: true).Width;
        Assert.True(wide >= 720);
        var normal = PhibyLayout.Compute(PhibyWindowPrefs.Default, Work, 1.0, None).Width;
        Assert.True(PhibyLayout.Compute(PhibyWindowPrefs.Default, Work, 1.0, None, shrink: true).Width < normal);
    }

    [Fact]
    public void Position_libre_retenue_mais_toujours_dans_l_ecran()
    {
        var prefs = PhibyWindowPrefs.Default with { Floating = true, HeightMode = "percent", HeightPercent = 50 };
        var r = PhibyLayout.Compute(prefs, Work, 1.0, new MonitorMemory(null, 100, 50));
        Assert.Equal(100, r.X);
        Assert.Equal(50, r.Y);
        var off = PhibyLayout.Compute(prefs, Work, 1.0, new MonitorMemory(null, 9000, 9000));
        Assert.Equal(Work.Right, off.Right);
        Assert.Equal(Work.Bottom, off.Bottom);
        // Libre mais jamais déplacé : retombe sur le bord choisi.
        Assert.Equal(1920, PhibyLayout.Compute(prefs, Work, 1.0, None).Right);
    }

    [Fact]
    public void Le_deplacement_a_la_souris_donne_la_largeur_dans_les_bornes()
    {
        var cur = new PixelRect(1520, 0, 400, 1040);
        Assert.Equal(600, PhibyLayout.WidthForDrag(PhibyWindowPrefs.Default, Work, 1.0, cur, 1320, anchoredLeft: false));
        Assert.Equal(320, PhibyLayout.WidthForDrag(PhibyWindowPrefs.Default, Work, 1.0, cur, 1900, anchoredLeft: false));
        var left = new PixelRect(0, 0, 400, 1040);
        Assert.Equal(550, PhibyLayout.WidthForDrag(PhibyWindowPrefs.Default with { Side = "left" }, Work, 1.0, left, 550, anchoredLeft: true));
    }

    [Fact]
    public void Les_valeurs_hors_bornes_sont_ramenees()
    {
        var n = (PhibyWindowPrefs.Default with { Side = "haut", Opacity = 3, FontScale = 900, MarginX = -5, MarginY = 999, HeightPercent = 1, AutoHideSeconds = 0, Animation = "x", WhenBusy = "?" }).Normalized();
        Assert.Equal("right", n.Side);
        Assert.Equal(PhibyWindowPrefs.MinOpacity, n.Opacity);
        Assert.Equal(PhibyWindowPrefs.MaxFont, n.FontScale);
        Assert.Equal(0, n.MarginX);
        Assert.Equal(PhibyWindowPrefs.MaxMargin, n.MarginY);
        Assert.Equal(PhibyWindowPrefs.MinHeightPercent, n.HeightPercent);
        Assert.Equal(1, n.AutoHideSeconds);
        Assert.Equal("soft", n.Animation);
        Assert.Equal("nothing", n.WhenBusy);
    }

    [Fact]
    public void Aller_retour_du_fichier_et_fichier_illisible()
    {
        var prefs = (PhibyWindowPrefs.Default with { Side = "left", Opacity = 70, Compact = true, EdgeHover = true }).Remember("\\\\.\\DISPLAY1", width: 640, x: 10, y: 20);
        var back = PhibyWindowPrefs.Parse(prefs.Serialize());
        Assert.Equal("left", back.Side);
        Assert.Equal(70, back.Opacity);
        Assert.True(back.Compact);
        Assert.Equal(new MonitorMemory(640, 10, 20), back.MemoryFor("\\\\.\\DISPLAY1"));
        Assert.Equal(PhibyWindowPrefs.Default.Side, PhibyWindowPrefs.Parse("{pas du json").Side);
        Assert.Equal(PhibyWindowPrefs.Default.Opacity, PhibyWindowPrefs.Parse(null).Opacity);
        Assert.Equal(100, PhibyWindowPrefs.Parse("{\"opacity\": 500}").Opacity);
    }

    [Fact]
    public void La_memoire_garde_l_ancien_quand_on_ne_change_qu_une_valeur()
    {
        var p = PhibyWindowPrefs.Default.Remember("A", width: 500).Remember("A", x: 3, y: 4);
        Assert.Equal(new MonitorMemory(500, 3, 4), p.MemoryFor("A"));
        Assert.Empty(p.ForgetMemory().Memory);
    }

    [Fact]
    public void Masquage_automatique_selon_le_delai()
    {
        var prefs = PhibyWindowPrefs.Default with { AutoHide = true, AutoHideSeconds = 5 };
        Assert.False(PhibyLayout.ShouldAutoHide(prefs, focused: true, false, TimeSpan.FromMinutes(1)));
        Assert.False(PhibyLayout.ShouldAutoHide(prefs, false, false, TimeSpan.FromSeconds(4)));
        Assert.True(PhibyLayout.ShouldAutoHide(prefs, false, false, TimeSpan.FromSeconds(5)));
        Assert.False(PhibyLayout.ShouldAutoHide(prefs, false, busyWithAction: true, TimeSpan.FromMinutes(1)), "pas pendant une réponse en cours");
        Assert.False(PhibyLayout.ShouldAutoHide(PhibyWindowPrefs.Default, false, false, TimeSpan.FromHours(1)));
    }

    [Fact]
    public void Ouverture_au_survol_du_bord()
    {
        var prefs = PhibyWindowPrefs.Default with { EdgeHover = true };
        Assert.True(PhibyLayout.AtHotEdge(prefs, Work, 1919, 500));
        Assert.False(PhibyLayout.AtHotEdge(prefs, Work, 1900, 500));
        Assert.False(PhibyLayout.AtHotEdge(prefs, Work, 1919, 10), "pas dans un coin");
        Assert.True(PhibyLayout.AtHotEdge(prefs with { Side = "left" }, Work, 0, 500));
        Assert.False(PhibyLayout.AtHotEdge(PhibyWindowPrefs.Default, Work, 1919, 500), "option coupée");
    }

    [Fact]
    public void Comportement_quand_une_seance_est_ouverte()
    {
        var prefs = PhibyWindowPrefs.Default with { WhenBusy = "hide" };
        Assert.Equal("hide", PhibyLayout.WhenBusy(prefs, sessionOpen: true));
        Assert.Equal("allow", PhibyLayout.WhenBusy(prefs, sessionOpen: false));
        Assert.Equal("allow", PhibyLayout.WhenBusy(PhibyWindowPrefs.Default, true));
    }

    [Fact]
    public void Animation_et_mouvement_reduit()
    {
        var soft = PhibyWindowPrefs.Default;
        Assert.Equal(300, PhibyLayout.SlideMilliseconds(soft, motion: true));
        Assert.Equal(150, PhibyLayout.SlideMilliseconds(soft with { Animation = "vivid" }, true));
        Assert.Equal(0, PhibyLayout.SlideMilliseconds(soft with { Animation = "none" }, true));
        Assert.Equal(0, PhibyLayout.SlideMilliseconds(soft, motion: false));
    }

    [Fact]
    public void La_calculatrice_va_du_cote_libre()
    {
        var panel = new PixelRect(1520, 0, 400, 1040);
        Assert.Equal("left", PhibyLayout.CalculatorSide(PhibyWindowPrefs.Default, panel, Work, 312));
        // pas de place à droite du panneau : de l'autre côté
        Assert.Equal("left", PhibyLayout.CalculatorSide(PhibyWindowPrefs.Default with { CalcSide = "right" }, panel, Work, 312));
        Assert.Equal("right", PhibyLayout.CalculatorSide(PhibyWindowPrefs.Default, new PixelRect(0, 0, 400, 1040), Work, 312));
    }

    [Fact]
    public void Raccourcis_reserves_et_conflits()
    {
        Assert.True(Hotkey.TryParse("Alt+F4", out var altF4));
        Assert.NotNull(HotkeyRules.Reserved(altF4));
        Assert.True(Hotkey.TryParse("Ctrl+C", out var copy));
        Assert.NotNull(HotkeyRules.Reserved(copy));
        Assert.True(Hotkey.TryParse("Ctrl+Alt+P", out var ok));
        Assert.Null(HotkeyRules.Reserved(ok));
        var others = new Dictionary<string, Hotkey> { ["la calculatrice"] = ok };
        Assert.Contains("calculatrice", HotkeyRules.Problem(ok, others)!);
        Assert.Null(HotkeyRules.Problem(ok, new Dictionary<string, Hotkey>()));
    }

    [Fact]
    public void La_capture_exige_un_modificateur_et_une_touche_connue()
    {
        Assert.True(HotkeyRules.TryFromCapture(Hotkey.Ctrl | Hotkey.Alt, 'K', out var h));
        Assert.Equal("Ctrl+Alt+K", h.Display());
        Assert.False(HotkeyRules.TryFromCapture(0, 'K', out _), "une touche seule volerait la frappe");
        Assert.False(HotkeyRules.TryFromCapture(Hotkey.Ctrl, 0x25 /* flèche gauche */, out _));
        Assert.True(HotkeyRules.TryFromCapture(Hotkey.Alt, 0x70, out var f1));
        Assert.Equal("Alt+F1", f1.Display());
    }

    [Fact]
    public void Apercu_en_fractions_de_l_ecran()
    {
        var (x, y, w, h) = PhibyLayout.Preview(PhibyWindowPrefs.Default with { Side = "left", HeightMode = "percent", HeightPercent = 50 });
        Assert.Equal(0, x);
        Assert.InRange(w, 0.19, 0.22);
        Assert.InRange(h, 0.49, 0.51);
        Assert.InRange(y, 0.24, 0.26);
    }
}
