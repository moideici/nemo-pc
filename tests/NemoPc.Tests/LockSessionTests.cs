using NemoPc.Core.Api;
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

    // ---- Règle de sortie (contrat nemo-https docs/verrou-fin-confirmee.md) : créneau de 90 min, fin T = Now + 90 ----
    private static LockSession Slot90() => new(Session("s1", Now, 90), Now, TimeSpan.FromMinutes(120));
    private static DateTimeOffset T => Now.AddMinutes(90);

    [Theory]
    [InlineData(60, 55)] // fini à T-60 : sortie à T-55
    [InlineData(31, 26)] // T-31 : T-26
    [InlineData(34, 29)] // le délai n'est jamais raccourci par la fenêtre
    [InlineData(30, 30)] // T-30 : tout de suite
    [InlineData(5, 5)]   // T-5 : tout de suite
    public void Fin_confirmee_par_le_serveur_sortie_selon_la_regle(int finishedBefore, int releaseBefore)
    {
        var lockSession = Slot90();
        var finished = T.AddMinutes(-finishedBefore);
        Assert.True(lockSession.OnPageFinished(true, finished), "la page demande une vérification");
        Assert.Equal(LockEnd.None, lockSession.Tick(finished.AddSeconds(1)));
        lockSession.OnServerConfirmed(finished, finished.AddSeconds(2));
        Assert.Equal(T.AddMinutes(-releaseBefore), lockSession.ReleaseAt);
        if (releaseBefore != finishedBefore)
        {
            Assert.True(lockSession.WaitingRelease);
            Assert.Equal(LockEnd.None, lockSession.Tick(T.AddMinutes(-releaseBefore).AddSeconds(-1)));
            Assert.Equal("Fini : sortie dans 4:32", lockSession.ExitLabel(finished.AddSeconds(28)));
        }
        Assert.Equal(LockEnd.Completed, lockSession.Tick(T.AddMinutes(-releaseBefore)));
    }

    [Fact]
    public void Regle_pure_releaseAt()
    {
        Assert.Equal(T, ReleaseRule.ReleaseAt(T, null));
        Assert.Equal(T.AddMinutes(-55), ReleaseRule.ReleaseAt(T, T.AddMinutes(-60)));
        Assert.Equal(T.AddMinutes(-30), ReleaseRule.ReleaseAt(T, T.AddMinutes(-30)));
        Assert.Equal(T, ReleaseRule.ReleaseAt(T, T.AddMinutes(3)));
        Assert.Equal(TimeSpan.FromMinutes(30), ReleaseRule.Window);
        Assert.Equal(TimeSpan.FromMinutes(5), ReleaseRule.Delay);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void Fin_annoncee_par_la_page_sans_le_serveur_ne_libere_jamais(bool? completed)
    {
        // hors ligne, serveur qui ne confirme pas, ou résultat forgé : la page dit « fini », le verrou tient jusqu'à l'heure de fin
        var lockSession = Slot90();
        lockSession.OnPageFinished(completed, Now.AddMinutes(10));
        Assert.True(lockSession.AwaitingConfirmation);
        Assert.Equal("Fini : confirmation du serveur en attente…", lockSession.ExitLabel(Now.AddMinutes(11)));
        Assert.Equal(LockEnd.None, lockSession.Tick(Now.AddMinutes(89)));
        Assert.Equal(T, lockSession.ReleaseAt);
        // fin du créneau : la séance finie ICI compte comme faite (bilan gardé, « fait partout », rapport M4)
        Assert.Equal(LockEnd.Completed, lockSession.Tick(T));
    }

    [Fact]
    public void Fin_refusee_par_le_serveur_plus_d_attente_et_le_verrou_tient_jusqu_a_la_fin()
    {
        // essai du 16/11/2026 : après un refus (trop rapide, réponses manquantes…), la barre et « Retour » disaient encore
        // « confirmation du serveur en attente… » jusqu'à la fin, et la fin du créneau comptait la séance comme faite
        var lockSession = Slot90();
        Assert.True(lockSession.OnPageFinished(true, Now.AddMinutes(10)));
        lockSession.OnServerRefused();
        Assert.False(lockSession.AwaitingConfirmation);
        Assert.True(lockSession.Refused);
        Assert.StartsWith("Sortie à ", lockSession.ExitLabel(Now.AddMinutes(11)));
        Assert.Equal(T, lockSession.ReleaseAt);
        Assert.Equal(LockEnd.None, lockSession.Tick(T.AddSeconds(-1)));
        Assert.Equal(LockEnd.SlotEnded, lockSession.Tick(T)); // pas de « bravo », pas de « fait partout »
    }

    [Fact]
    public void Apres_un_refus_une_nouvelle_fin_repart_en_verification()
    {
        var lockSession = Slot90();
        lockSession.OnPageFinished(true, Now.AddMinutes(10));
        lockSession.OnServerRefused();
        Assert.True(lockSession.OnPageFinished(true, Now.AddMinutes(30))); // nouvelle série finie
        Assert.False(lockSession.Refused);
        Assert.True(lockSession.AwaitingConfirmation);
        lockSession.OnServerConfirmed(Now.AddMinutes(30), Now.AddMinutes(30));
        Assert.Equal(Now.AddMinutes(35), lockSession.ReleaseAt);
        Assert.Equal(LockEnd.Completed, lockSession.Tick(Now.AddMinutes(35)));
    }

    [Fact]
    public void Un_refus_sans_fin_annoncee_ou_apres_confirmation_ne_change_rien()
    {
        var idle = Slot90();
        idle.OnServerRefused();
        Assert.False(idle.Refused);
        var confirmed = Slot90();
        confirmed.OnPageFinished(true, Now.AddMinutes(10));
        confirmed.OnServerConfirmed(Now.AddMinutes(10), Now.AddMinutes(10));
        confirmed.OnServerRefused();
        Assert.False(confirmed.Refused);
        Assert.True(confirmed.WaitingRelease);
    }

    [Fact]
    public void Avis_de_refus()
    {
        var endsAt = new DateTimeOffset(2026, 11, 16, 18, 40, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 11, 16, 18, 40, 0)));
        Assert.Equal("Séance non validée par le serveur : le PC reste verrouillé jusqu'à 18:40.", ReleaseRule.RefusedLabel(endsAt));
    }

    [Fact]
    public void Arret_volontaire_ne_change_rien_et_le_creneau_finit_en_SlotEnded()
    {
        var lockSession = Slot90();
        Assert.False(lockSession.OnPageFinished(false, Now.AddMinutes(10)));
        Assert.Equal(1, lockSession.EarlyStops);
        Assert.False(lockSession.AwaitingConfirmation);
        Assert.Equal(LockEnd.SlotEnded, lockSession.Tick(T));
    }

    [Fact]
    public void Fini_apres_la_fin_du_creneau_le_creneau_a_deja_libere()
    {
        var lockSession = Slot90();
        Assert.Equal(LockEnd.SlotEnded, lockSession.Tick(T));
        Assert.False(lockSession.OnPageFinished(true, T.AddMinutes(1)));
        Assert.Equal(LockEnd.SlotEnded, lockSession.OnServerConfirmed(T.AddMinutes(1), T.AddMinutes(1)));
    }

    [Fact]
    public void Faite_ailleurs_et_confirmee_meme_regle_avec_l_ecart_du_serveur()
    {
        var lockSession = Slot90();
        var now = T.AddMinutes(-50);
        // le téléphone a fini il y a 3 min (sinceConfirmedMs) : sortie dans 2 min, pas 5
        Assert.Equal(LockEnd.None, lockSession.ReleaseFromElsewhere(SessionStatusPolicy.FinishedAt(now, 180_000), now));
        Assert.True(lockSession.FinishedElsewhere);
        Assert.Equal(now.AddMinutes(2), lockSession.ReleaseAt);
        var late = Slot90();
        Assert.Equal(LockEnd.Completed, late.ReleaseFromElsewhere(T.AddMinutes(-20), T.AddMinutes(-20)));
    }

    [Fact]
    public void Une_fin_confirmee_dans_le_futur_est_ramenee_a_maintenant()
    {
        var lockSession = Slot90();
        lockSession.OnServerConfirmed(Now.AddHours(5), Now.AddMinutes(10));
        Assert.Equal(Now.AddMinutes(10), lockSession.FinishedAt);
    }

    [Fact]
    public void Coupure_reseau_ne_libere_jamais_le_pc()
    {
        var lockSession = Slot90();
        Assert.False(lockSession.ShouldAbortOnUnreachable(Now.AddMinutes(1)));
        Assert.False(lockSession.ShouldAbortOnUnreachable(Now.AddMinutes(60)));
        Assert.Equal(LockEnd.Failed, lockSession.Abort()); // seule une page impossible à afficher (WebView2) libère
    }

    [Fact]
    public void Libelles_du_verrou_avant_la_fin()
    {
        var lockSession = Slot90();
        Assert.Matches(@"^Sortie à \d\d:\d\d — ou 5 min après avoir tout fini$", lockSession.ExitLabel(Now.AddMinutes(10)));
        Assert.Matches(@"^Sortie à \d\d:\d\d — ou dès que tu as tout fini$", lockSession.ExitLabel(Now.AddMinutes(70)));
        Assert.Equal("Créneau terminé : tu peux sortir", lockSession.ExitLabel(T));
    }

    [Fact]
    public void Horloge_du_verrou_monotone_changer_l_heure_de_windows_n_y_change_rien()
    {
        long ticks = 1_000;
        var clock = new LockClock(Now, () => ticks);
        ticks += 60_000;
        Assert.Equal(Now.AddMinutes(1), clock.Now);
        Assert.Null(ServerClock.Offset(null, Now));
        Assert.Equal(TimeSpan.Zero, ServerClock.Offset(Now.AddSeconds(30), Now));
        Assert.Equal(TimeSpan.FromDays(1), ServerClock.Offset(Now.AddDays(1), Now));
    }
}
