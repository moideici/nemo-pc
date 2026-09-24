using NemoPc.Core.Scheduling;
using static NemoPc.Tests.TestData;

namespace NemoPc.Tests;

public class SessionSchedulerTests
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    private static SchedulerAction Decide(Core.Models.Plan? plan, DateTimeOffset now, IReadOnlySet<string>? handled = null, IReadOnlySet<string>? warned = null, DateTimeOffset? obtainedAt = null) =>
        SessionScheduler.Decide(plan, obtainedAt ?? now, now, handled ?? None, warned ?? None);

    [Fact]
    public void Aucune_session_en_cours_ne_fait_rien()
    {
        var plan = PlanOf(true, Session("s1", Now.AddHours(3)));
        Assert.Equal(ActionKind.None, Decide(plan, Now).Kind);
    }

    [Fact]
    public void Une_session_commencee_demarre_le_verrou()
    {
        var s = Session("s1", Now.AddMinutes(-1));
        var action = Decide(PlanOf(true, s), Now);
        Assert.Equal(ActionKind.Start, action.Kind);
        Assert.Equal("s1", action.Session!.Id);
    }

    [Fact]
    public void Pile_a_l_heure_de_debut_ca_demarre()
    {
        Assert.Equal(ActionKind.Start, Decide(PlanOf(true, Session("s1", Now)), Now).Kind);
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
        var recent = Decide(plan, Now, obtainedAt: Now.AddHours(-23));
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
        var s = Session("s1", Now.AddMinutes(-20), minutes: 40);
        Assert.Equal(ActionKind.Start, Decide(PlanOf(true, s), Now).Kind);
    }

    [Fact]
    public void On_previent_deux_minutes_avant_le_debut()
    {
        var s = Session("s1", Now.AddMinutes(2));
        var action = Decide(PlanOf(true, s), Now);
        Assert.Equal(ActionKind.Warn, action.Kind);
        Assert.Equal("s1", action.Session!.Id);
    }

    [Fact]
    public void On_ne_previent_pas_trop_tot_ni_deux_fois()
    {
        var s = Session("s1", Now.AddMinutes(3));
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
    public void Next_donne_la_prochaine_session_non_traitee()
    {
        var past = Session("s0", Now.AddHours(-3));
        var done = Session("s1", Now.AddMinutes(-10));
        var upcoming = Session("s2", Now.AddHours(1));
        var plan = PlanOf(true, past, done, upcoming);
        Assert.Equal("s2", SessionScheduler.Next(plan, Now, new HashSet<string> { "s1" })!.Id);
        Assert.Null(SessionScheduler.Next(null, Now, None));
    }
}
