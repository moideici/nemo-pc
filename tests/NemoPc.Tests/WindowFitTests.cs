using NemoPc.Core.Ai;
using NemoPc.Core.Locking;

namespace NemoPc.Tests;

/// <summary>Fenêtres ordinaires ramenées dans la zone utile de leur écran (constat du 16/11/2026, écran 1920×1080 à 150 %).</summary>
public class WindowFitTests
{
    // Zone utile de l'écran principal de test : 1920×1032 (barre des tâches de 48 px en bas).
    private static readonly PixelRect Work = new(0, 0, 1920, 1032);

    [Fact]
    public void Fenetre_centree_trop_haute_redescend_dans_l_ecran()
    {
        // Mesure réelle : 1100×820 unités à 150 % = 1650×1106 px, centrée, partait à -111 px.
        var fitted = ScreenLayout.FitInside(new PixelRect(135, -111, 1650, 1106), Work);
        Assert.Equal(new PixelRect(135, 0, 1650, 1032), fitted);
    }

    [Fact]
    public void Fenetre_qui_tient_deja_ne_bouge_pas()
    {
        var window = new PixelRect(410, 106, 1100, 820);
        Assert.Equal(window, ScreenLayout.FitInside(window, Work));
    }

    [Fact]
    public void Fenetre_qui_deborde_a_droite_revient_sur_le_bord()
    {
        var fitted = ScreenLayout.FitInside(new PixelRect(1500, 100, 800, 600), Work);
        Assert.Equal(new PixelRect(1120, 100, 800, 600), fitted);
    }

    [Fact]
    public void Fenetre_plus_grande_que_l_ecran_secondaire_prend_toute_sa_zone()
    {
        // 2e écran 1360×768 à droite, décalé de 177 px vers le bas.
        var side = new PixelRect(1920, 177, 1360, 728);
        var fitted = ScreenLayout.FitInside(new PixelRect(1800, 100, 1650, 1106), side);
        Assert.Equal(side, fitted);
    }

    [Fact]
    public void Zone_inconnue_rien_ne_change()
    {
        var window = new PixelRect(-32000, -32000, 1100, 820);
        Assert.Equal(window, ScreenLayout.FitInside(window, new PixelRect(0, 0, 0, 0)));
    }
}
