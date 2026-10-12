using NemoPc.Core.Scheduling;
using static NemoPc.Tests.TestData;

namespace NemoPc.Tests;

public class LockSetupCheckTests
{
    private static readonly SchedulerOptions Defaults = new();

    private static LockSetupProblem? Problem(Core.Models.Plan? plan, SchedulerOptions? options = null, bool fetchFailed = false, bool autostartOff = false, DateTimeOffset? obtainedAt = null) =>
        LockSetupCheck.Problem(plan, obtainedAt ?? Now, Now, options ?? Defaults, fetchFailed, autostartOff);

    [Fact]
    public void Tout_est_en_place_rien_a_dire()
    {
        Assert.Null(Problem(PlanOf(true, Session("s1", Now.AddHours(2)))));
        Assert.Null(Problem(PlanOf(true, Session("s1", Now.AddMinutes(-5))))); // créneau en cours : il compte
    }

    [Fact]
    public void Pas_de_planning_ne_dit_rien_tant_que_le_premier_chargement_n_a_pas_echoue()
    {
        Assert.Null(Problem(null));
        var problem = Problem(null, fetchFailed: true);
        Assert.Equal(LockSetupFix.Settings, problem!.Fix);
    }

    [Fact]
    public void Verrouillage_desactive_est_signale_vers_le_planning()
    {
        var problem = Problem(PlanOf(true, Session("s1", Now.AddHours(2))), new SchedulerOptions { LockEnabled = false });
        Assert.Equal(LockSetupFix.Planning, problem!.Fix);
        Assert.Contains("désactivé", problem.Message);
    }

    [Fact]
    public void Une_pause_n_est_pas_un_probleme_de_configuration()
    {
        Assert.Null(Problem(PlanOf(true), new SchedulerOptions { PausedUntil = Now.AddHours(3) }));
    }

    [Fact]
    public void Planning_non_fiable_reprend_la_phrase_du_serveur()
    {
        var plan = PlanOf(false, Session("s1", Now.AddHours(2))) with { ReliableReason = "no-timetable" };
        var problem = Problem(plan);
        Assert.Equal(PlanReliability.Message(plan), problem!.Message);
    }

    [Fact]
    public void Planning_trop_vieux_est_signale()
    {
        var problem = Problem(PlanOf(true, Session("s1", Now.AddHours(2))), obtainedAt: Now.AddHours(-30));
        Assert.Contains("30 h", problem!.Message);
    }

    [Fact]
    public void Aucun_creneau_a_venir_est_signale()
    {
        Assert.Equal(LockSetupFix.Planning, Problem(PlanOf(true))!.Fix);
        Assert.NotNull(Problem(PlanOf(true, Session("old", Now.AddHours(-3))))); // fini : ne compte plus
    }

    [Fact]
    public void Pas_de_demarrage_avec_Windows_passe_avant_le_reste()
    {
        var problem = Problem(PlanOf(true), new SchedulerOptions { LockEnabled = false }, autostartOff: true);
        Assert.Equal(LockSetupFix.Autostart, problem!.Fix);
    }

    [Fact]
    public void On_renotifie_une_fois_par_jour_ou_quand_la_raison_change()
    {
        var problem = new LockSetupProblem("A", LockSetupFix.Planning);
        Assert.True(LockSetupCheck.ShouldNotify(problem, null, null, Now));
        Assert.False(LockSetupCheck.ShouldNotify(problem, "A", Now.AddHours(-2), Now));
        Assert.True(LockSetupCheck.ShouldNotify(problem, "A", Now.AddHours(-24), Now));
        Assert.True(LockSetupCheck.ShouldNotify(problem, "B", Now.AddMinutes(-1), Now));
        Assert.False(LockSetupCheck.ShouldNotify(null, "A", null, Now));
    }
}
