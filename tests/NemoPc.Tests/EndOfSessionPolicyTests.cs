using NemoPc.Core.Locking;
using static NemoPc.Tests.TestData;

namespace NemoPc.Tests;

public class EndOfSessionPolicyTests
{
    [Fact]
    public void Fin_sous_verrou_le_verrou_se_leve_et_la_page_reste()
    {
        var lockSession = new LockSession(Session("s1", Now, 30), Now);
        lockSession.OnServerConfirmed(Now.AddMinutes(10), Now.AddMinutes(10));
        Assert.Equal(LockEnd.Completed, lockSession.Tick(lockSession.ReleaseAt));
        Assert.False(lockSession.FinishedElsewhere);
        Assert.True(EndOfSessionPolicy.KeepPage(pageShown: true));
    }

    [Fact]
    public void Fin_sur_un_autre_appareil_le_pc_se_debloque_sans_fermer_la_page_en_cours()
    {
        var lockSession = new LockSession(Session("s1", Now, 30), Now);
        var now = Now.AddMinutes(5);
        Assert.Equal(LockEnd.Completed, lockSession.ReleaseFromElsewhere(now.AddMinutes(-5), now));
        Assert.True(lockSession.FinishedElsewhere);
        Assert.True(EndOfSessionPolicy.KeepPage(pageShown: true)); // avant : la page était fermée
        Assert.False(EndOfSessionPolicy.KeepPage(pageShown: false)); // sans page, rien à garder
    }

    [Fact]
    public void Fin_sans_verrou_la_fenetre_libre_ne_se_ferme_pas_a_l_expiration_du_temps()
    {
        Assert.False(EndOfSessionPolicy.CloseFreeWindowOnExpiry(finished: true));
        Assert.True(EndOfSessionPolicy.CloseFreeWindowOnExpiry(finished: false)); // séance non finie : le temps écoulé ferme comme avant
    }
}
