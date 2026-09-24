using NemoPc.Core.Locking;
using static NemoPc.Tests.TestData;

namespace NemoPc.Tests;

public class LockSessionTests
{
    [Fact]
    public void Le_verrou_prend_fin_a_l_heure_de_fin_du_creneau()
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now);
        Assert.Equal(Now.AddMinutes(40), lockSession.EndsAt);
        Assert.Equal(LockEnd.None, lockSession.Tick(Now.AddMinutes(39)));
        Assert.Equal(LockEnd.SlotEnded, lockSession.Tick(Now.AddMinutes(40)));
        Assert.Equal(LockEnd.SlotEnded, lockSession.Tick(Now.AddMinutes(60))); // reste terminé
    }

    [Fact]
    public void Garde_fou_anti_enfermement_le_verrou_ne_depasse_jamais_le_plafond_absolu()
    {
        var absurd = Session("s1", Now, minutes: 600); // un serveur qui annoncerait 10 h
        var lockSession = new LockSession(absurd, Now);
        Assert.Equal(Now + LockSession.MaxDuration, lockSession.EndsAt);
        Assert.Equal(LockEnd.SlotEnded, lockSession.Tick(Now + LockSession.MaxDuration));
    }

    [Fact]
    public void Un_rattrapage_tardif_finit_quand_meme_a_l_heure_du_creneau()
    {
        var s = Session("s1", Now.AddMinutes(-20), 40); // fin dans 20 min
        var lockSession = new LockSession(s, Now);
        Assert.Equal(TimeSpan.FromMinutes(20), lockSession.Remaining(Now));
    }

    [Fact]
    public void Le_temps_restant_n_est_jamais_negatif()
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now);
        Assert.Equal(TimeSpan.Zero, lockSession.Remaining(Now.AddHours(2)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void Une_session_terminee_deverrouille(bool? completed)
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now);
        Assert.Equal(LockEnd.Completed, lockSession.OnResultPosted(completed));
        Assert.Equal(LockEnd.Completed, lockSession.Ended);
    }

    [Fact]
    public void Arreter_avant_la_fin_ne_deverrouille_pas()
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now);
        Assert.Equal(LockEnd.None, lockSession.OnResultPosted(completed: false));
        Assert.Equal(1, lockSession.EarlyStops);
        Assert.Equal(LockEnd.None, lockSession.OnResultPosted(completed: false));
        Assert.Equal(2, lockSession.EarlyStops);
        // ... mais finir vraiment une serie ensuite deverrouille
        Assert.Equal(LockEnd.Completed, lockSession.OnResultPosted(completed: true));
    }

    [Fact]
    public void Apres_un_arret_anticipe_l_heure_de_fin_deverrouille_toujours()
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now);
        lockSession.OnResultPosted(false);
        Assert.Equal(LockEnd.SlotEnded, lockSession.Tick(Now.AddMinutes(41)));
    }

    [Fact]
    public void Une_page_inaccessible_libere_le_pc_sans_ecraser_une_fin_deja_actee()
    {
        var down = new LockSession(Session("s1", Now, 40), Now);
        Assert.Equal(LockEnd.Failed, down.Abort());
        Assert.Equal(LockEnd.Failed, down.Ended);

        var done = new LockSession(Session("s2", Now, 40), Now);
        done.OnResultPosted(true);
        Assert.Equal(LockEnd.Completed, done.Abort());
    }

    [Fact]
    public void Un_resultat_tardif_ne_change_pas_la_raison_de_fin()
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now);
        lockSession.Tick(Now.AddMinutes(45));
        Assert.Equal(LockEnd.SlotEnded, lockSession.OnResultPosted(true));
    }
}
