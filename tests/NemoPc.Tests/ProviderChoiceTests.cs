using System.Runtime.CompilerServices;
using NemoPc.Core.Ai;

namespace NemoPc.Tests;

/// <summary>« Changer de fournisseur » pendant une construction : quoi proposer, arrêt propre, relance sans doublon, choix gardé ou non. Faux clients seulement.</summary>
public class ProviderChoiceTests
{
    private static ProviderState State(string id, string? reason = null, bool configured = true, string model = "m") => new(id, model, reason, configured);

    private static readonly ProviderState[] Connected =
    [
        State(AiProviders.OpenAi, model: "gpt-6-luna"),
        State(AiProviders.Gemini, model: "gemini-2.5-flash"),
        State(AiProviders.ClaudeApi, "clé d'API pas enregistrée", configured: true, model: "claude-sonnet-5-5"),
        State(AiProviders.Nvidia, "clé d'API pas enregistrée", configured: false, model: "nvidia/nemotron-3.5-super-vl-120b-a12b")
    ];

    // ---- La décision : quels fournisseurs, dans quel ordre ----

    [Fact]
    public void Les_fournisseurs_prets_viennent_dans_l_ordre_de_la_chaine_puis_les_grises_puis_les_sites()
    {
        var options = ProviderChoices.Build(AiPrefs.Default, Connected, AiProviders.OpenAi);
        Assert.Equal([AiProviders.OpenAi, AiProviders.Gemini, AiProviders.ClaudeApi, AiProviders.ClaudeWeb, AiProviders.ChatGptWeb], options.Select(o => o.Id));
    }

    [Fact]
    public void Le_fournisseur_des_reglages_passe_en_premier()
    {
        var options = ProviderChoices.Build(AiPrefs.Default with { SessionProvider = AiProviders.Gemini }, Connected, null);
        Assert.Equal([AiProviders.Gemini, AiProviders.OpenAi], options.Where(o => !o.IsSite && o.Ready).Select(o => o.Id));
    }

    [Fact]
    public void Le_fournisseur_en_cours_est_marque_et_un_seul()
    {
        var options = ProviderChoices.Build(AiPrefs.Default, Connected, AiProviders.Gemini);
        Assert.Equal([AiProviders.Gemini], options.Where(o => o.Current).Select(o => o.Id));
        Assert.Equal([AiProviders.ClaudeWeb], ProviderChoices.Build(AiPrefs.Default, Connected, AiProviders.ClaudeWeb).Where(o => o.Current).Select(o => o.Id));
        Assert.DoesNotContain(ProviderChoices.Build(AiPrefs.Default, Connected, null), o => o.Current);
    }

    [Fact]
    public void Un_fournisseur_non_pret_est_grise_avec_sa_raison_et_un_jamais_connecte_n_est_pas_liste()
    {
        var options = ProviderChoices.Build(AiPrefs.Default, Connected, null);
        var claude = options.Single(o => o.Id == AiProviders.ClaudeApi);
        Assert.False(claude.Ready);
        Assert.Equal("clé d'API pas enregistrée", claude.Reason);
        Assert.DoesNotContain(options, o => o.Id == AiProviders.Nvidia);
    }

    [Fact]
    public void Chaque_ligne_native_porte_le_modele_court_sans_repeter_le_nom_du_fournisseur()
    {
        var options = ProviderChoices.Build(AiPrefs.Default, Connected, null);
        Assert.Equal("gpt-6-luna", options.Single(o => o.Id == AiProviders.OpenAi).Model);   // modèle inconnu de la liste : tel quel
        Assert.Equal("2.5 Flash", options.Single(o => o.Id == AiProviders.Gemini).Model);    // « Gemini 2.5 Flash » → « 2.5 Flash »
        Assert.Equal("nemotron-3.5-super", ProviderChoices.ModelShort(AiProviders.NvidiaInfo, "nvidia/nemotron-3.5-super"));
    }

    [Fact]
    public void Sous_verrou_pas_de_ChatGPT_site_et_l_option_site_seulement_des_reglages_ne_cache_rien()
    {
        var options = ProviderChoices.Build(AiPrefs.Default with { SiteOnly = true }, Connected, null, chatGptSite: false);
        Assert.Contains(options, o => o.Id == AiProviders.OpenAi);
        Assert.Contains(options, o => o.Id == AiProviders.ClaudeWeb);
        Assert.DoesNotContain(options, o => o.Id == AiProviders.ChatGptWeb);
    }

    // ---- Choix gardé ou non ----

    [Fact]
    public void Toujours_celui_ci_change_le_reglage_Qui_construit_mes_seances()
    {
        var kept = ProviderChoices.Remember(AiPrefs.Default with { SiteOnly = true }, AiProviders.Gemini);
        Assert.Equal(AiProviders.Gemini, kept.SessionProvider);
        Assert.False(kept.SiteOnly);
        Assert.Equal(AiProviders.Gemini, NativePolicy.Primary(kept, _ => true));
    }

    [Fact]
    public void Sans_toujours_les_reglages_ne_bougent_pas_et_un_site_ne_se_garde_pas()
    {
        var prefs = AiPrefs.Default with { SessionProvider = AiProviders.OpenAi };
        Assert.Equal(AiProviders.OpenAi, NativePolicy.Primary(prefs, _ => true)); // rien appelé : le choix ne vaut que pour cette séance
        Assert.Same(prefs, ProviderChoices.Remember(prefs, AiProviders.ClaudeWeb));
        Assert.Same(prefs, ProviderChoices.Remember(prefs, "inconnu"));
    }

    // ---- Arrêt propre et relance sans doublon (vraie boucle, faux modèles) ----

    private sealed class Hang : ILlmClient
    {
        public async IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            yield break;
        }
    }

    /// <summary>Joue ses tours puis ne répond plus (un modèle qui réfléchit encore quand on change de fournisseur).</summary>
    private sealed class ThenHang(params LlmEvent[][] turns) : ILlmClient
    {
        private int _turn;
        public async IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            if (_turn >= turns.Length) { await Task.Delay(Timeout.Infinite, ct); yield break; }
            foreach (var e in turns[_turn++]) yield return e;
        }
    }

    private sealed class Run : IStoppableBuild
    {
        private readonly CancellationTokenSource _cts = new();
        public Run(ILlmClient client, Fakes.Nemo nemo, string id)
        {
            var orchestrator = new BuildOrchestrator([new BuildAttempt(id, id, client, new ModelEffort("m", "auto"))], _ => Task.FromResult<IToolSource>(nemo), delay: (_, _) => Task.CompletedTask);
            Completed = orchestrator.RunAsync("d", "slot-1", false, _cts.Token);
            Stopped = Completed.ContinueWith(_ => { }, TaskScheduler.Default);
        }
        public Task<BuildOutcome> Completed { get; }
        public Task Stopped { get; }
        public void Cancel() => _cts.Cancel();
    }

    private static int RealPublishes(Fakes.Nemo nemo) => nemo.Calls.Count(c => c.Name == "publish_session" && !PublishDetector.IsDryRun(c.Args));

    [Fact]
    public async Task L_annulation_arrete_tout_et_ne_publie_rien()
    {
        var nemo = new Fakes.Nemo();
        var run = new Run(new ThenHang(Fakes.Call("prepare_full_session")), nemo, "openai");
        await Task.Delay(100);
        var decision = await ProviderSwitch.StopAsync(run, wait: TimeSpan.FromSeconds(5));
        Assert.True(run.Stopped.IsCompleted);
        Assert.True(run.Completed.IsCanceled);
        Assert.Equal(SwitchKind.Restart, decision.Kind);
        Assert.Equal(0, RealPublishes(nemo));
    }

    [Fact]
    public async Task Relancer_avec_un_autre_fournisseur_publie_une_seule_fois()
    {
        var nemo = new Fakes.Nemo();
        var first = new Run(new Hang(), nemo, "openai");
        var decision = await ProviderSwitch.StopAsync(first, wait: TimeSpan.FromSeconds(5));
        Assert.Equal(SwitchKind.Restart, decision.Kind);

        var second = new Run(new Fakes.Script(Fakes.Call("prepare_full_session"), Fakes.Call("publish_session", Fakes.Args(true), "2"), Fakes.Call("publish_session", Fakes.Args(false, "slot-1"), "3"), Fakes.Say("Prête.")), nemo, "gemini");
        var outcome = await second.Completed;
        Assert.True(outcome.Published);
        Assert.Equal(1, RealPublishes(nemo));
    }

    [Fact]
    public async Task Une_seance_publiee_juste_avant_le_changement_est_gardee_et_rien_n_est_relance()
    {
        var nemo = new Fakes.Nemo();
        var run = new Run(new ThenHang(Fakes.Call("publish_session", Fakes.Args(true)), Fakes.Call("publish_session", Fakes.Args(false, "slot-1"), "2")), nemo, "openai");
        await Task.Delay(300); // publiée ; le modèle « réfléchit » encore
        Assert.Equal(1, RealPublishes(nemo));
        var decision = await ProviderSwitch.StopAsync(run, wait: TimeSpan.FromSeconds(5));
        Assert.Equal(SwitchKind.AlreadyPublished, decision.Kind);
        Assert.Equal("https://nemo.test/exercise/x1", decision.Url);
        Assert.Equal(1, RealPublishes(nemo));
    }

    [Fact]
    public async Task Une_publication_partie_avant_l_annulation_est_retrouvee_sur_le_serveur()
    {
        var run = new Run(new Hang(), new Fakes.Nemo(), "openai");
        var decision = await ProviderSwitch.StopAsync(run, () => Task.FromResult<string?>("https://nemo.test/exercise/x9"), TimeSpan.FromSeconds(5));
        Assert.Equal(SwitchKind.AlreadyPublished, decision.Kind);
        Assert.Equal("https://nemo.test/exercise/x9", decision.Url);
    }

    // ---- L'écran ----

    private static string View([CallerFilePath] string here = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "NemoPc", "GenerationView.cs")));

    [Fact]
    public void Le_journal_est_en_police_normale_avec_l_heure_en_chiffres_tabulaires_et_un_seul_bouton()
    {
        var src = View();
        Assert.DoesNotContain("Charte.Mono", src);
        Assert.Contains("FontNumeralAlignment.Tabular", src);
        Assert.DoesNotContain("Passer par", src);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(src, "Charte\\.MakeButton\\(").Count - 1); // « Copier le journal » + le bouton du choix
    }
}
