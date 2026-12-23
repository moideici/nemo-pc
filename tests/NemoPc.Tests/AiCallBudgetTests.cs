using NemoPc.Core.Ai;
using NemoPc.Core.Scheduling;
using NemoPc.Core.Storage;

namespace NemoPc.Tests;

/// <summary>Combien d'appels au modèle coûte une construction : comptés avec de faux modèles.</summary>
public class AiCallBudgetTests
{
    private static BuildOrchestrator Make(IReadOnlyList<BuildAttempt> attempts, CallBudget? budget = null) =>
        new(attempts, _ => Task.FromResult<IToolSource>(new Fakes.Nemo()), delay: (_, _) => Task.CompletedTask, budget: budget);

    private static BuildAttempt Attempt(string id, ILlmClient client) => new(id, id, client, new ModelEffort("m", "auto"));

    [Fact]
    public async Task Une_seance_reussie_coute_trois_appels_aucun_apres_la_publication()
    {
        var model = new Fakes.Script(
            Fakes.Call("prepare_full_session"), Fakes.Call("publish_session", Fakes.Args(true)), Fakes.Call("publish_session", Fakes.Args(false)), Fakes.Say("Prête."));
        var outcome = await Make([Attempt("openai", model)]).RunAsync("d", null, false, CancellationToken.None);
        Assert.True(outcome.Published);
        Assert.Equal(3, model.Turns);
    }

    [Fact]
    public async Task Un_modele_qui_tourne_en_rond_est_arrete_au_budget_sans_essayer_les_autres()
    {
        var first = new Fakes.Script((object)Fakes.Call("prepare_full_session"));
        var second = new Fakes.Script((object)Fakes.Call("prepare_full_session"));
        var outcome = await Make([Attempt("openai", first), Attempt("gemini", second)]).RunAsync("d", null, false, CancellationToken.None);
        Assert.False(outcome.Published);
        Assert.Equal(BuildFailureKind.Budget, outcome.Failure!.Kind);
        Assert.Equal(CallBudget.PerTask, first.Turns + second.Turns);
    }

    [Fact]
    public async Task Le_budget_d_un_creneau_est_commun_a_toutes_ses_constructions_et_survit_au_redemarrage()
    {
        var path = Path.Combine(Path.GetTempPath(), "nemo-budget-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var total = 0;
            for (var run = 0; run < 4; run++)
            {
                var ledger = new GenerationLedgerStore(path); // l'app relancée relit le fichier
                var model = new Fakes.Script((object)Fakes.Say("Rien."));
                await Make([Attempt("openai", model), Attempt("gemini", model)], new CallBudget(() => ledger.TryTakeCall("s1", DateTimeOffset.Now)))
                    .RunAsync("d", "s1", false, CancellationToken.None);
                total += model.Turns;
            }
            Assert.Equal(CallBudget.PerTask, total);
            var after = new GenerationLedgerStore(path);
            Assert.Equal(0, after.CallsLeft("s1", DateTimeOffset.Now));
            Assert.Equal(CallBudget.PerTask, after.CallsLeft("s2", DateTimeOffset.Now));
            after.ResetCalls("s1"); // l'élève demande lui-même un nouvel essai
            Assert.Equal(CallBudget.PerTask, after.CallsLeft("s1", DateTimeOffset.Now));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("wait_for_result", false)]
    [InlineData("generate", false)]
    [InlineData("publish_session", true)]
    [InlineData("get_result", true)]
    public void Les_outils_de_construction(string name, bool allowed) => Assert.Equal(allowed, SessionBuildAgent.AllowsTool(name));

    [Fact]
    public void La_reserve_n_appelle_l_IA_que_si_elle_manque_ou_perime_et_une_fois_par_jour()
    {
        var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        Assert.True(ReservePolicy.MayUseAi(null, null, now));
        Assert.False(ReservePolicy.MayUseAi(null, now.AddMinutes(-15), now));
        Assert.True(ReservePolicy.MayUseAi(null, now.AddDays(-1), now));
        Assert.False(ReservePolicy.MayUseAi(now.AddDays(-2), null, now));
        Assert.True(ReservePolicy.MayUseAi(now.AddDays(-6), null, now));
    }

    [Fact]
    public void Une_reserve_non_mise_en_cache_est_remise_en_cache_et_une_reserve_jouee_remplacee()
    {
        var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        var cached = new ReserveExercise("https://nemo.test/exercise/0123456789abcdef", now.AddHours(-1));
        Assert.Equal(ReserveStep.Fetch, ReservePolicy.Next(null, false, now));
        Assert.Equal(ReserveStep.Keep, ReservePolicy.Next(cached, false, now));
        Assert.Equal(ReserveStep.Recache, ReservePolicy.Next(cached with { Cached = false }, false, now));
        Assert.Equal(ReserveStep.Fetch, ReservePolicy.Next(cached, true, now));
        Assert.Equal(ReserveStep.Fetch, ReservePolicy.Next(cached, false, now.AddDays(1)));
    }
}
