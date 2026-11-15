using NemoPc.Core.Locking;

namespace NemoPc.Tests;

/// <summary>La 2e fenêtre ne garde le clavier que si l'élève l'a cliquée ou si l'app l'a demandé (Alt+K) — essai réel du 15/11/2026.</summary>
public class SideFocusGuardTests
{
    private static readonly DateTime T0 = new(2026, 11, 15, 20, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Activation_au_chargement_sans_clic_rend_le_clavier_a_la_question()
    {
        Assert.True(SideFocusGuard.ShouldReturnFocus(T0.AddSeconds(1), loadedAt: T0, requestedAt: null, mouseDown: false));
        Assert.True(SideFocusGuard.ShouldReturnFocus(T0.AddSeconds(4.9), T0, null, false));
    }

    [Fact]
    public void Clic_ou_demande_gardent_le_clavier_sur_la_seconde_fenetre()
    {
        Assert.False(SideFocusGuard.ShouldReturnFocus(T0.AddSeconds(1), T0, null, mouseDown: true));
        Assert.False(SideFocusGuard.ShouldReturnFocus(T0.AddSeconds(1), T0, requestedAt: T0.AddSeconds(0.5), mouseDown: false)); // Alt+K
        Assert.True(SideFocusGuard.ShouldReturnFocus(T0.AddSeconds(4), T0, requestedAt: T0.AddSeconds(0.5), mouseDown: false)); // demande ancienne
    }

    [Fact]
    public void Hors_de_la_fenetre_de_chargement_rien_n_est_annule()
    {
        // Alt+Tab (hors verrou), clavier rendu plus tard : on laisse faire.
        Assert.False(SideFocusGuard.ShouldReturnFocus(T0.AddSeconds(6), T0, null, false));
        Assert.False(SideFocusGuard.ShouldReturnFocus(T0, loadedAt: null, null, false));
    }
}
