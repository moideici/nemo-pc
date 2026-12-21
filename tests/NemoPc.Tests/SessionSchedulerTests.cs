using NemoPc.Core.Scheduling;
using NemoPc.Core.Storage;
using static NemoPc.Tests.TestData;

namespace NemoPc.Tests;

public class SessionSchedulerTests
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    private static SchedulerAction Decide(Core.Models.Plan? plan, DateTimeOffset now, IReadOnlySet<string>? handled = null, IReadOnlySet<string>? warned = null, DateTimeOffset? obtainedAt = null, SchedulerOptions? options = null) =>
        SessionScheduler.Decide(plan, obtainedAt ?? now, now, handled ?? None, warned ?? None, options ?? new SchedulerOptions { LocalLockOptIn = true });

    private static readonly IReadOnlySet<string> S1Warned = new HashSet<string> { "s1" };

    /// <summary>Midi LOCAL d'un jour donné : les textes du menu sont en heure locale, les tests ne doivent pas dépendre du fuseau de la machine.</summary>
    private static DateTimeOffset LocalNoon(int day) => new(new DateTime(2026, 9, day, 12, 0, 0, DateTimeKind.Local));

    [Fact]
    public void Aucune_session_en_cours_ne_fait_rien()
    {
        var plan = PlanOf(true, Session("s1", Now.AddHours(3)));
        Assert.Equal(ActionKind.None, Decide(plan, Now).Kind);
    }

    [Fact]
    public void Une_session_commencee_et_deja_avertie_demarre_le_verrou()
    {
        var s = Session("s1", Now.AddMinutes(-1));
        var action = Decide(PlanOf(true, s), Now, warned: new HashSet<string> { "s1" });
        Assert.Equal(ActionKind.Start, action.Kind);
        Assert.Equal("s1", action.Session!.Id);
    }

    [Fact]
    public void Pile_a_l_heure_de_debut_et_deja_avertie_ca_demarre()
    {
        Assert.Equal(ActionKind.Start, Decide(PlanOf(true, Session("s1", Now)), Now, warned: new HashSet<string> { "s1" }).Kind);
    }

    [Fact]
    public void Une_session_active_jamais_avertie_verrouille_aussi()
    {
        // Le PC était éteint / en veille pendant le préavis (ou l'app vient de démarrer en plein dedans) :
        // allumer le PC en pleine session le verrouille.
        var s = Session("s1", Now.AddMinutes(-1));
        var action = Decide(PlanOf(true, s), Now);
        Assert.Equal(ActionKind.Start, action.Kind);
        Assert.Equal("s1", action.Session!.Id);
    }

    [Fact]
    public void Un_planning_non_fiable_ne_verrouille_jamais()
    {
        var plan = PlanOf(reliable: false, Session("s1", Now.AddMinutes(-1)));
        Assert.Equal(ActionKind.None, Decide(plan, Now).Kind);
    }

    [Fact]
    public void Pas_de_planning_ne_verrouille_jamais()
    {
        Assert.Equal(ActionKind.None, Decide(null, Now).Kind);
    }

    [Fact]
    public void Un_planning_trop_vieux_ne_verrouille_plus()
    {
        var plan = PlanOf(true, Session("s1", Now.AddMinutes(-1)));
        var stale = Decide(plan, Now, obtainedAt: Now.AddHours(-25));
        Assert.Equal(ActionKind.None, stale.Kind);
        var recent = Decide(plan, Now, obtainedAt: Now.AddHours(-23), warned: new HashSet<string> { "s1" });
        Assert.Equal(ActionKind.Start, recent.Kind);
    }

    [Fact]
    public void Une_session_deja_traitee_ne_reverrouille_pas()
    {
        var plan = PlanOf(true, Session("s1", Now.AddMinutes(-1)));
        Assert.Equal(ActionKind.None, Decide(plan, Now, handled: new HashSet<string> { "s1" }).Kind);
    }

    [Fact]
    public void Apres_une_session_traitee_la_suivante_peut_demarrer()
    {
        var first = Session("s1", Now.AddMinutes(-50));
        var second = Session("s2", Now.AddMinutes(-1));
        var action = Decide(PlanOf(true, first, second), Now, handled: new HashSet<string> { "s1" });
        Assert.Equal("s2", action.Session!.Id);
    }

    [Fact]
    public void Un_creneau_presque_fini_n_est_pas_rattrape()
    {
        // PC rallumé à 3 minutes de la fin : verrouiller pour si peu n'aurait aucun sens
        var s = Session("s1", Now.AddMinutes(-37), minutes: 40);
        Assert.Equal(ActionKind.None, Decide(PlanOf(true, s), Now).Kind);
    }

    [Fact]
    public void Un_creneau_avec_assez_de_temps_restant_est_rattrape_apres_un_demarrage_tardif()
    {
        // PC rallumé 20 min après le début d'un créneau de 40 : verrou, averti ou non.
        var s = Session("s1", Now.AddMinutes(-20), minutes: 40);
        Assert.Equal(ActionKind.Start, Decide(PlanOf(true, s), Now).Kind);
        Assert.Equal(ActionKind.Start, Decide(PlanOf(true, s), Now, warned: new HashSet<string> { "s1" }).Kind);
    }

    [Fact]
    public void On_previent_cinq_minutes_avant_le_debut()
    {
        var s = Session("s1", Now.AddMinutes(5));
        var action = Decide(PlanOf(true, s), Now);
        Assert.Equal(ActionKind.Warn, action.Kind);
        Assert.Equal("s1", action.Session!.Id);
    }

    [Fact]
    public void On_ne_previent_pas_trop_tot_ni_deux_fois()
    {
        var s = Session("s1", Now.AddMinutes(6));
        Assert.Equal(ActionKind.None, Decide(PlanOf(true, s), Now).Kind);

        var soon = Session("s2", Now.AddMinutes(1));
        Assert.Equal(ActionKind.None, Decide(PlanOf(true, soon), Now, warned: new HashSet<string> { "s2" }).Kind);
    }

    [Fact]
    public void Demarrer_prime_sur_prevenir()
    {
        var running = Session("s1", Now.AddMinutes(-5), minutes: 40);
        var next = Session("s2", Now.AddMinutes(1));
        Assert.Equal("s1", Decide(PlanOf(true, running, next), Now).Session!.Id);
    }

    [Fact]
    public void DecideResume_encore_dans_le_creneau_d_origine_propose_de_reprendre()
    {
        var resumable = new ResumableSession(Session("s1", Now.AddMinutes(-10), minutes: 40), "https://nemo/exercise/abc", Now.AddMinutes(-10));
        var decision = SessionScheduler.DecideResume(resumable, PlanOf(true, resumable.Session), Now);
        Assert.Equal(SessionScheduler.ResumeDecision.SameSlot, decision);
    }

    [Fact]
    public void DecideResume_creneau_d_origine_fini_sans_autre_creneau_actif_meme_jour_propose_un_choix()
    {
        var resumable = new ResumableSession(Session("s1", Now.AddHours(-2), minutes: 30), "https://nemo/exercise/abc", Now.AddHours(-2));
        var decision = SessionScheduler.DecideResume(resumable, PlanOf(true, resumable.Session), Now);
        Assert.Equal(SessionScheduler.ResumeDecision.Neutral, decision);
    }

    [Fact]
    public void DecideResume_un_autre_creneau_est_actif_abandonne_sans_rien_demander()
    {
        var resumable = new ResumableSession(Session("s1", Now.AddHours(-2), minutes: 30), "https://nemo/exercise/abc", Now.AddHours(-2));
        var other = Session("s2", Now.AddMinutes(-5), minutes: 40);
        var decision = SessionScheduler.DecideResume(resumable, PlanOf(true, resumable.Session, other), Now);
        Assert.Equal(SessionScheduler.ResumeDecision.Stale, decision);
    }

    [Fact]
    public void DecideResume_jour_different_abandonne_sans_rien_demander()
    {
        var savedYesterday = Now.AddDays(-1);
        var resumable = new ResumableSession(Session("s1", savedYesterday.AddMinutes(-10), minutes: 40), "https://nemo/exercise/abc", savedYesterday);
        var decision = SessionScheduler.DecideResume(resumable, PlanOf(true, resumable.Session), Now);
        Assert.Equal(SessionScheduler.ResumeDecision.Stale, decision);
    }

    [Fact]
    public void Next_donne_la_prochaine_session_non_traitee()
    {
        var past = Session("s0", Now.AddHours(-3));
        var done = Session("s1", Now.AddMinutes(-10));
        var upcoming = Session("s2", Now.AddHours(1));
        var plan = PlanOf(true, past, done, upcoming);
        Assert.Equal("s2", SessionScheduler.Next(plan, Now, new HashSet<string> { "s1" })!.Id);
        Assert.Null(SessionScheduler.Next(null, Now, None));
    }

    // --- Pause du verrouillage et interrupteur (réglages de /planning, appliqués tout de suite par le sync) ---

    [Fact]
    public void Par_defaut_le_serveur_est_actif_mais_le_consentement_local_est_absent()
    {
        var options = new SchedulerOptions();
        Assert.True(options.LockEnabled);
        Assert.Null(options.PausedUntil);
        Assert.False(options.IsPaused(Now));
        Assert.False(options.CanLock(Now));
    }

    [Fact]
    public void Des_reglages_explicitement_par_defaut_ne_changent_aucune_decision()
    {
        // Filet : ajouter la pause / l'interrupteur ne doit RIEN changer tant qu'on n'y touche pas.
        var explicitDefaults = new SchedulerOptions { LockEnabled = true, LocalLockOptIn = true, PausedUntil = null };
        var running = Session("s1", Now.AddMinutes(-1));
        var upcoming = Session("s1", Now.AddMinutes(4));
        var later = Session("s1", Now.AddHours(3));

        foreach (var (plan, warned) in new[]
                 {
                     (PlanOf(true, running), S1Warned),   // Start
                     (PlanOf(true, running), None),        // Start (jamais averti)
                     (PlanOf(true, upcoming), None),       // Warn
                     (PlanOf(true, later), None),          // rien
                     (PlanOf(false, running), S1Warned)    // planning non fiable : rien
                 })
        {
            Assert.Equal(Decide(plan, Now, warned: warned), Decide(plan, Now, warned: warned, options: explicitDefaults));
        }
        Assert.Equal(ActionKind.Start, Decide(PlanOf(true, running), Now, warned: S1Warned, options: explicitDefaults).Kind);
    }

    [Fact]
    public void Une_pause_en_cours_supprime_le_preavis()
    {
        var upcoming = Session("s1", Now.AddMinutes(4));
        Assert.Equal(ActionKind.Warn, Decide(PlanOf(true, upcoming), Now).Kind); // témoin : sans pause, on prévient
        var paused = new SchedulerOptions { PausedUntil = Now.AddHours(2) };
        Assert.Equal(ActionKind.None, Decide(PlanOf(true, upcoming), Now, options: paused).Kind);
    }

    [Fact]
    public void Une_pause_en_cours_supprime_le_verrou_et_meme_la_proposition()
    {
        var running = Session("s1", Now.AddMinutes(-1));
        var paused = new SchedulerOptions { PausedUntil = Now.AddHours(2) };
        Assert.Equal(ActionKind.Start, Decide(PlanOf(true, running), Now, warned: S1Warned).Kind); // témoin
        Assert.Equal(ActionKind.None, Decide(PlanOf(true, running), Now, warned: S1Warned, options: paused).Kind); // averti : pas de verrou
        Assert.Equal(ActionKind.None, Decide(PlanOf(true, running), Now, options: paused).Kind); // jamais averti : pas de proposition non plus
    }

    [Fact]
    public void La_pause_prend_fin_a_l_instant_exact_et_le_planificateur_reprend()
    {
        var running = Session("s1", Now.AddMinutes(-1));
        var upcoming = Session("s1", Now.AddMinutes(4));

        var justBefore = new SchedulerOptions { PausedUntil = Now.AddSeconds(1) };
        Assert.Equal(ActionKind.None, Decide(PlanOf(true, running), Now, warned: S1Warned, options: justBefore).Kind);

        var expiredNow = new SchedulerOptions { LocalLockOptIn = true, PausedUntil = Now };
        Assert.False(expiredNow.IsPaused(Now));
        Assert.Equal(ActionKind.Start, Decide(PlanOf(true, running), Now, warned: S1Warned, options: expiredNow).Kind);

        var expired = new SchedulerOptions { LocalLockOptIn = true, PausedUntil = Now.AddMinutes(-30) };
        Assert.Equal(ActionKind.Start, Decide(PlanOf(true, running), Now, warned: S1Warned, options: expired).Kind);
        Assert.Equal(ActionKind.Start, Decide(PlanOf(true, running), Now, options: expired).Kind);
        Assert.Equal(ActionKind.Warn, Decide(PlanOf(true, upcoming), Now, options: expired).Kind);
    }

    [Fact]
    public void Verrou_desactive_une_session_avertie_est_proposee_jamais_demarree()
    {
        var running = Session("s1", Now.AddMinutes(-1));
        var off = new SchedulerOptions { LockEnabled = false };

        var action = Decide(PlanOf(true, running), Now, warned: S1Warned, options: off);
        Assert.Equal(ActionKind.OfferStart, action.Kind);
        Assert.Equal("s1", action.Session!.Id);
        Assert.Equal(ActionKind.OfferStart, Decide(PlanOf(true, running), Now, options: off).Kind); // jamais avertie : idem
    }

    [Fact]
    public void Verrou_desactive_le_preavis_et_les_autres_garde_fous_restent_actifs()
    {
        var off = new SchedulerOptions { LockEnabled = false };

        // préavis (et donc pré-construction côté SessionRunner) conservé
        Assert.Equal(ActionKind.Warn, Decide(PlanOf(true, Session("s1", Now.AddMinutes(4))), Now, options: off).Kind);
        // session déjà traitée / planning non fiable / créneau presque fini : toujours rien
        var running = Session("s1", Now.AddMinutes(-1));
        Assert.Equal(ActionKind.None, Decide(PlanOf(true, running), Now, handled: S1Warned, options: off).Kind);
        Assert.Equal(ActionKind.None, Decide(PlanOf(false, running), Now, warned: S1Warned, options: off).Kind);
        Assert.Equal(ActionKind.None, Decide(PlanOf(true, Session("s1", Now.AddMinutes(-37), minutes: 40)), Now, options: off).Kind);
    }

    [Fact]
    public void Verrou_desactive_et_pause_ensemble_ne_font_rien()
    {
        var both = new SchedulerOptions { LockEnabled = false, PausedUntil = Now.AddHours(1) };
        Assert.Equal(ActionKind.None, Decide(PlanOf(true, Session("s1", Now.AddMinutes(-1))), Now, warned: S1Warned, options: both).Kind);
        Assert.Equal(ActionKind.None, Decide(PlanOf(true, Session("s1", Now.AddMinutes(4))), Now, options: both).Kind);
    }

    [Fact]
    public void CanLock_est_faux_si_l_interrupteur_est_coupe_ou_pendant_une_pause()
    {
        Assert.False(new SchedulerOptions { LockEnabled = false }.CanLock(Now));
        Assert.False(new SchedulerOptions { PausedUntil = Now.AddMinutes(1) }.CanLock(Now));
        Assert.True(new SchedulerOptions { LocalLockOptIn = true, PausedUntil = Now.AddMinutes(-1) }.CanLock(Now));
    }

    [Fact]
    public void Next_saute_les_sessions_que_la_pause_empeche_de_jamais_demarrer()
    {
        var soon = Session("s1", Now.AddMinutes(10));      // finit à +50 min
        var later = Session("s2", Now.AddHours(3));
        var plan = PlanOf(true, soon, later);
        var paused = new SchedulerOptions { PausedUntil = Now.AddHours(1) };

        Assert.Equal("s1", SessionScheduler.Next(plan, Now, None)!.Id);                // sans options : comme avant
        Assert.Equal("s1", SessionScheduler.Next(plan, Now, None, new SchedulerOptions())!.Id);
        Assert.Equal("s2", SessionScheduler.Next(plan, Now, None, paused)!.Id);         // s1 finit avant la reprise
        Assert.Null(SessionScheduler.Next(PlanOf(true, soon), Now, None, paused));
    }

    [Fact]
    public void Next_garde_un_creneau_a_cheval_sur_la_fin_de_la_pause_s_il_reste_assez_de_temps()
    {
        var running = Session("s1", Now.AddMinutes(-10));   // finit à +30 min ; démarrable jusqu'à +25 min (5 min de reste minimum)
        var plan = PlanOf(true, running);

        Assert.Equal("s1", SessionScheduler.Next(plan, Now, None, new SchedulerOptions { PausedUntil = Now.AddMinutes(10) })!.Id);
        Assert.Null(SessionScheduler.Next(plan, Now, None, new SchedulerOptions { PausedUntil = Now.AddMinutes(28) }));
    }

    [Fact]
    public void Next_ignore_une_pause_finie_et_l_interrupteur()
    {
        var plan = PlanOf(true, Session("s1", Now.AddMinutes(10)));
        Assert.Equal("s1", SessionScheduler.Next(plan, Now, None, new SchedulerOptions { PausedUntil = Now.AddMinutes(-5) })!.Id);
        Assert.Equal("s1", SessionScheduler.Next(plan, Now, None, new SchedulerOptions { LockEnabled = false })!.Id); // proposée, donc toujours « prochaine »
    }

    [Fact]
    public void Le_menu_dit_pause_jusqu_a_l_heure_le_meme_jour_et_avec_la_date_un_autre_jour()
    {
        var now = LocalNoon(28);
        Assert.Equal("Verrouillage suspendu jusqu'à 14:30",
            SessionScheduler.DescribeLockStatus(new SchedulerOptions { PausedUntil = LocalNoon(28).AddMinutes(150) }, now));
        Assert.Equal("Verrouillage suspendu jusqu'à 12:00 le 30/09",
            SessionScheduler.DescribeLockStatus(new SchedulerOptions { PausedUntil = LocalNoon(30) }, now));
    }

    [Fact]
    public void Le_menu_dit_desactive_et_ne_dit_rien_quand_tout_est_normal_ou_la_pause_finie()
    {
        var now = LocalNoon(28);
        Assert.Equal("Verrouillage désactivé", SessionScheduler.DescribeLockStatus(new SchedulerOptions { LockEnabled = false }, now));
        Assert.Equal("Verrouillage désactivé", SessionScheduler.DescribeLockStatus(new SchedulerOptions(), now));
        Assert.Null(SessionScheduler.DescribeLockStatus(new SchedulerOptions { LocalLockOptIn = true }, now));
        Assert.Null(SessionScheduler.DescribeLockStatus(new SchedulerOptions { LocalLockOptIn = true, PausedUntil = LocalNoon(28).AddMinutes(-1) }, now));
        Assert.Equal("Verrouillage désactivé", // pause finie + interrupteur coupé : c'est l'interrupteur qui parle
            SessionScheduler.DescribeLockStatus(new SchedulerOptions { LockEnabled = false, PausedUntil = LocalNoon(28).AddMinutes(-1) }, now));
    }

    [Fact]
    public void Le_menu_donne_la_priorite_a_la_pause_sur_l_interrupteur()
    {
        var now = LocalNoon(28);
        var both = new SchedulerOptions { LockEnabled = false, PausedUntil = LocalNoon(28).AddMinutes(90) };
        Assert.Equal("Verrouillage suspendu jusqu'à 13:30", SessionScheduler.DescribeLockStatus(both, now));
    }
}
