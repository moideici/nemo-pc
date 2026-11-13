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
        Assert.Equal(LockEnd.Completed, lockSession.OnResultPosted(completed, Now.AddMinutes(15)));
        Assert.Equal(LockEnd.Completed, lockSession.Ended);
    }

    [Fact]
    public void Arreter_avant_la_fin_ne_deverrouille_pas()
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now);
        Assert.Equal(LockEnd.None, lockSession.OnResultPosted(completed: false, Now.AddMinutes(15)));
        Assert.Equal(1, lockSession.EarlyStops);
        Assert.Equal(LockEnd.None, lockSession.OnResultPosted(completed: false, Now.AddMinutes(15)));
        Assert.Equal(2, lockSession.EarlyStops);
        // ... mais finir vraiment une serie ensuite deverrouille
        Assert.Equal(LockEnd.Completed, lockSession.OnResultPosted(completed: true, Now.AddMinutes(15)));
    }

    [Fact]
    public void Apres_un_arret_anticipe_l_heure_de_fin_deverrouille_toujours()
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now);
        lockSession.OnResultPosted(false, Now.AddMinutes(15));
        Assert.Equal(LockEnd.SlotEnded, lockSession.Tick(Now.AddMinutes(41)));
    }

    [Fact]
    public void Une_page_inaccessible_libere_le_pc_sans_ecraser_une_fin_deja_actee()
    {
        var down = new LockSession(Session("s1", Now, 40), Now);
        Assert.Equal(LockEnd.Failed, down.Abort());
        Assert.Equal(LockEnd.Failed, down.Ended);

        var done = new LockSession(Session("s2", Now, 40), Now);
        done.OnResultPosted(true, Now.AddMinutes(15));
        Assert.Equal(LockEnd.Completed, done.Abort());
    }

    [Fact]
    public void Un_resultat_tardif_ne_change_pas_la_raison_de_fin()
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now);
        lockSession.Tick(Now.AddMinutes(45));
        Assert.Equal(LockEnd.SlotEnded, lockSession.OnResultPosted(true, Now.AddMinutes(15)));
    }

    // ---- fin de session enregistrée en LOCAL (réseau coupé au dernier écran) ----

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void Une_fin_enregistree_en_local_attend_la_confirmation_puis_libere_le_pc_apres_le_delai_de_grace(bool? completed)
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now);
        var at = Now.AddMinutes(10);
        lockSession.OnLocalResult(completed, at);

        Assert.True(lockSession.AwaitingConfirmation);
        Assert.Equal(at, lockSession.LocalCompletionAt);
        Assert.Equal(LockEnd.None, lockSession.Tick(at + LockSession.LocalCompletionGrace - TimeSpan.FromSeconds(1)));
        Assert.Equal(LockEnd.Completed, lockSession.Tick(at + LockSession.LocalCompletionGrace));
        Assert.False(lockSession.AwaitingConfirmation, "une fois fini, plus rien n'est attendu");
    }

    [Fact]
    public void La_confirmation_du_serveur_libere_tout_de_suite_sans_attendre_le_delai_de_grace()
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now);
        lockSession.OnLocalResult(true, Now.AddMinutes(10));
        Assert.Equal(LockEnd.Completed, lockSession.OnResultPosted(true, Now.AddMinutes(15)));
        Assert.Equal(LockEnd.Completed, lockSession.Tick(Now.AddMinutes(10)));
    }

    [Fact]
    public void Un_arret_volontaire_enregistre_en_local_ne_libere_jamais_le_pc()
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now);
        lockSession.OnLocalResult(completed: false, Now.AddMinutes(10));
        Assert.False(lockSession.AwaitingConfirmation);
        Assert.Equal(LockEnd.None, lockSession.Tick(Now.AddHours(0.5))); // bien après le délai de grâce
        // ... et seule l'heure de fin libère, comme pour tout arrêt anticipé
        Assert.Equal(LockEnd.SlotEnded, lockSession.Tick(Now.AddMinutes(40)));
    }

    [Fact]
    public void L_heure_de_fin_du_creneau_passe_avant_le_delai_de_grace()
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now);
        lockSession.OnLocalResult(true, Now.AddMinutes(39).AddSeconds(30));
        Assert.Equal(LockEnd.SlotEnded, lockSession.Tick(Now.AddMinutes(40)));
    }

    [Fact]
    public void Un_deuxieme_signal_local_ne_repousse_pas_l_echeance_ni_ne_touche_une_session_finie()
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now);
        var first = Now.AddMinutes(10);
        lockSession.OnLocalResult(true, first);
        lockSession.OnLocalResult(true, first.AddSeconds(30)); // ne doit pas relancer le compte à rebours
        Assert.Equal(LockEnd.Completed, lockSession.Tick(first + LockSession.LocalCompletionGrace));

        var done = new LockSession(Session("s2", Now, 40), Now);
        done.OnResultPosted(true, Now.AddMinutes(15));
        done.OnLocalResult(true, Now);
        Assert.False(done.AwaitingConfirmation);
    }

    // ---- page injoignable en pleine session (coupure réseau) ----

    [Fact]
    public void Coupure_avec_le_parcours_deja_en_memoire_ne_libere_jamais_le_pc()
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now) { OfflineReady = true };
        Assert.False(lockSession.ShouldAbortOnUnreachable(Now.AddMinutes(1)));
        Assert.False(lockSession.ShouldAbortOnUnreachable(Now.AddMinutes(30)), "même après très longtemps : la session reste finissable");
        // ... l'heure de fin, elle, libère toujours
        Assert.Equal(LockEnd.SlotEnded, lockSession.Tick(Now.AddMinutes(40)));
    }

    [Fact]
    public void Coupure_sans_pre_chargement_laisse_une_chance_au_reseau_puis_libere_apres_le_delai_de_grace()
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now); // OfflineReady = false
        var firstFailure = Now.AddMinutes(5);
        Assert.False(lockSession.ShouldAbortOnUnreachable(firstFailure));
        Assert.False(lockSession.ShouldAbortOnUnreachable(firstFailure + LockSession.UnreachableGrace - TimeSpan.FromSeconds(1)));
        Assert.True(lockSession.ShouldAbortOnUnreachable(firstFailure + LockSession.UnreachableGrace));
    }

    [Fact]
    public void Une_page_qui_recharge_remet_le_delai_de_grace_a_zero()
    {
        var lockSession = new LockSession(Session("s1", Now, 40), Now);
        Assert.False(lockSession.ShouldAbortOnUnreachable(Now.AddMinutes(1)));
        lockSession.OnPageReachable(); // le réseau est revenu un instant
        // nouvelle coupure bien plus tard : le compte repart de zéro, pas de libération immédiate
        Assert.False(lockSession.ShouldAbortOnUnreachable(Now.AddMinutes(20)));
        Assert.False(lockSession.ShouldAbortOnUnreachable(Now.AddMinutes(20) + LockSession.UnreachableGrace - TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void Les_delais_de_grace_restent_bornes_et_raisonnables()
    {
        Assert.InRange(LockSession.LocalCompletionGrace, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(2));
        Assert.InRange(LockSession.UnreachableGrace, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10));
    }

    // ---- libération anticipée : tout fait ET au plus 30 min restantes (règle du 13/11/2026) ----
    [Fact]
    public void Tout_fini_avec_plus_de_30_minutes_restantes_ne_libere_pas_le_pc()
    {
        var lockSession = new LockSession(Session("s1", Now, 60), Now);
        Assert.Equal(LockEnd.None, lockSession.OnResultPosted(true, Now.AddMinutes(10))); // 50 min restantes
        Assert.True(lockSession.FinishedTooEarly);
        Assert.Equal(LockEnd.None, lockSession.Tick(Now.AddMinutes(29)));
    }

    [Fact]
    public void Apres_une_fin_trop_tot_le_pc_se_libere_des_que_30_minutes_restent()
    {
        var lockSession = new LockSession(Session("s1", Now, 60), Now);
        lockSession.OnResultPosted(true, Now.AddMinutes(10));
        Assert.Equal(LockEnd.None, lockSession.Tick(Now.AddMinutes(29).AddSeconds(59)));
        Assert.Equal(LockEnd.Completed, lockSession.Tick(Now.AddMinutes(30)));
        Assert.False(lockSession.FinishedTooEarly);
    }

    [Fact]
    public void Tout_fini_avec_exactement_30_minutes_restantes_libere_tout_de_suite()
    {
        var lockSession = new LockSession(Session("s1", Now, 60), Now);
        Assert.Equal(LockEnd.Completed, lockSession.OnResultPosted(true, Now.AddMinutes(30)));
    }

    [Fact]
    public void Une_fin_locale_trop_tot_n_attend_pas_de_confirmation_et_ne_libere_pas()
    {
        var lockSession = new LockSession(Session("s1", Now, 60), Now);
        lockSession.OnLocalResult(true, Now.AddMinutes(5));
        Assert.False(lockSession.AwaitingConfirmation);
        Assert.Equal(LockEnd.None, lockSession.Tick(Now.AddMinutes(20)));
        Assert.Equal(LockEnd.Completed, lockSession.Tick(Now.AddMinutes(30)));
    }

    [Fact]
    public void Une_session_faite_ailleurs_suit_la_meme_regle_des_30_minutes()
    {
        var lockSession = new LockSession(Session("s1", Now, 60), Now);
        Assert.Equal(LockEnd.None, lockSession.ReleaseFromElsewhere(Now.AddMinutes(5)));
        Assert.True(lockSession.FinishedTooEarly);
        Assert.Equal(LockEnd.Completed, lockSession.Tick(Now.AddMinutes(30)));

        var late = new LockSession(Session("s2", Now, 60), Now);
        Assert.Equal(LockEnd.Completed, late.ReleaseFromElsewhere(Now.AddMinutes(31)));
    }
}
