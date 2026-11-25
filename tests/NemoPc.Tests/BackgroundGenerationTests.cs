using System.Text.Json.Nodes;
using NemoPc.Core.Ai;
using NemoPc.Core.Models;

namespace NemoPc.Tests;

/// <summary>Les faux outils Nemo et les faux modèles de ces tests : aucun réseau, aucune clé, aucun vrai fournisseur.</summary>
internal static class Fakes
{
    public const string DryRunOk = """{"dryRun":true,"published":false,"stageCount":8,"next":"Rien n'est publié ; tout a été vérifié."}""";
    public const string DryRunRefusal = "Parcours refusé (rien n'a été publié) : 2 problème(s) (1 étape(s) à corriger + règles de séance), TOUS listés ici.\n1) Etape 3 (numeric) : explanation manquante.\n2) Séance de ~90 min : au moins 1 leçon complète.";
    public const string Published = """{"exerciseId":"x1","exerciseUrl":"https://nemo.test/exercise/x1","stages":[]}""";

    public static string Args(bool dryRun, string? slot = null) =>
        new JsonObject { ["title"] = "Énergie", ["items"] = new JsonArray(), ["dryRun"] = dryRun ? true : null, ["slot"] = slot }.ToJsonString();

    public static LlmEvent[] Call(string name, string args = "{}", string id = "1") => [new ToolCallEvent(new ToolCallPart(id, name, args)), new DoneEvent()];
    public static LlmEvent[] Say(string text) => [new TextDelta(text), new DoneEvent()];

    /// <summary>Un modèle scripté : chaque tour est un tableau d'événements, ou une exception levée au début du flux. Le dernier tour se répète. Garde ce qu'il a reçu.</summary>
    public sealed class Script(params object[] turns) : ILlmClient
    {
        private int _turn;
        public List<LlmRequest> Requests { get; } = [];
        public int Turns => _turn;

        public async IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            Requests.Add(request);
            var turn = turns[Math.Min(_turn++, turns.Length - 1)];
            if (turn is Exception ex) throw ex;
            foreach (var e in (LlmEvent[])turn) yield return e;
        }

        /// <summary>Les textes envoyés par l'« utilisateur » (la demande, les relances) au dernier appel.</summary>
        public IEnumerable<string> UserTexts() => Requests.Count == 0 ? [] : Requests[^1].Messages.Where(m => m.Role == LlmRole.User).SelectMany(m => m.Parts.OfType<TextPart>()).Select(p => p.Text);
    }

    /// <summary>Un serveur Nemo simulé : répond selon l'outil, et compte les appels.</summary>
    public sealed class Nemo(Func<string, string, ToolOutcome>? handler = null) : IToolSource
    {
        public List<(string Name, string Args)> Calls { get; } = [];
        public IReadOnlyList<LlmTool> Tools { get; } = new[] { "prepare_full_session", "read_class_course", "publish_session", "publish_exercise", "list_recent_exercises" }.Select(n => new LlmTool(n, "", """{"type":"object"}""")).ToList();
        public bool Owns(string toolName) => Tools.Any(t => t.Name == toolName);

        public Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct)
        {
            Calls.Add((toolName, argumentsJson));
            if (handler is not null) return Task.FromResult(handler(toolName, argumentsJson));
            var dry = PublishDetector.IsDryRun(argumentsJson);
            return Task.FromResult(toolName switch
            {
                "publish_session" or "publish_exercise" => new ToolOutcome(dry ? DryRunOk : Published),
                _ => new ToolOutcome("{}")
            });
        }
    }
}

public class PublishDetectorTests
{
    [Fact]
    public void Un_dryRun_reussi_ne_publie_rien()
    {
        Assert.Equal(PublishKind.DryRunOk, PublishDetector.Classify("publish_session", Fakes.Args(true), true, Fakes.DryRunOk));
        Assert.Equal(PublishKind.DryRunRefused, PublishDetector.Classify("publish_session", Fakes.Args(true), false, Fakes.DryRunRefusal));
        Assert.Equal(PublishKind.Published, PublishDetector.Classify("publish_session", Fakes.Args(false), true, Fakes.Published));
        Assert.Equal(PublishKind.Refused, PublishDetector.Classify("publish_session", Fakes.Args(false), false, Fakes.DryRunRefusal));
        Assert.Equal(PublishKind.NotPublish, PublishDetector.Classify("prepare_full_session", "{}", true, "{}"));
    }

    [Fact]
    public void Le_serveur_qui_dit_dryRun_vrai_dans_sa_reponse_suffit()
    {
        // le modèle a oublié le drapeau dans ses arguments mais la réponse dit « dryRun »: rien n'est publié
        Assert.Equal(PublishKind.DryRunOk, PublishDetector.Classify("publish_session", "{}", true, Fakes.DryRunOk));
    }

    [Theory]
    [InlineData("""{"dryRun":true}""", true)]
    [InlineData("""{"dryRun":"true"}""", true)]
    [InlineData("""{"dryRun":false}""", false)]
    [InlineData("""{}""", false)]
    [InlineData("pas du json", false)]
    [InlineData(null, false)]
    public void Lecture_du_drapeau_dryRun(string? json, bool expected) => Assert.Equal(expected, PublishDetector.IsDryRun(json));

    [Fact]
    public void Le_lien_de_la_seance_se_lit_dans_la_reponse()
    {
        Assert.Equal("https://nemo.test/exercise/x1", PublishDetector.UrlOf(Fakes.Published));
        Assert.Null(PublishDetector.UrlOf(Fakes.DryRunOk));
    }
}

public class SessionBuildAgentRobustnessTests
{
    private static readonly ModelEffort Choice = new("m", "auto");

    [Fact]
    public async Task Un_dryRun_reussi_suivi_d_un_arret_est_relance_pour_publier_et_ne_compte_pas_comme_publie()
    {
        var nemo = new Fakes.Nemo();
        var model = new Fakes.Script(
            Fakes.Call("prepare_full_session"),
            Fakes.Call("publish_session", Fakes.Args(true)),
            Fakes.Say("La vérification est passée."),            // s'arrête sans publier
            Fakes.Call("publish_session", Fakes.Args(false)),     // relancé : publie
            Fakes.Say("Prête."));
        var result = await SessionBuildAgent.RunAsync(model, nemo, Choice, "demande", null, CancellationToken.None);
        Assert.True(result.Published);
        Assert.Equal("https://nemo.test/exercise/x1", result.Url);
        Assert.Equal(1, result.Nudges);
        Assert.Contains(SessionBuildAgent.PublishAfterDryRunNudge, model.UserTexts());
        Assert.Equal(1, nemo.Calls.Count(c => c.Name == "publish_session" && !PublishDetector.IsDryRun(c.Args)));
    }

    [Fact]
    public async Task Seulement_des_dryRun_jamais_de_publication_est_un_echec_pas_un_succes()
    {
        var nemo = new Fakes.Nemo();
        var model = new Fakes.Script(Fakes.Call("publish_session", Fakes.Args(true)), Fakes.Say("Voilà."));
        var result = await SessionBuildAgent.RunAsync(model, nemo, Choice, "demande", null, CancellationToken.None);
        Assert.False(result.Published);
        Assert.Equal(SessionBuildAgent.MaxNudges, result.Nudges);
        Assert.NotNull(result.Failure);
        Assert.Equal(BuildFailureKind.ModelStopped, result.Failure!.Kind);
    }

    [Fact]
    public async Task Une_verification_refusee_puis_un_arret_relance_la_correction_de_tous_les_problemes()
    {
        var nemo = new Fakes.Nemo((name, args) => name == "publish_session" && PublishDetector.IsDryRun(args) ? new ToolOutcome(Fakes.DryRunRefusal, IsError: true) : new ToolOutcome(Fakes.Published));
        var model = new Fakes.Script(
            Fakes.Call("publish_session", Fakes.Args(true)),
            Fakes.Say("Je ne peux pas."),
            Fakes.Call("publish_session", Fakes.Args(false)),
            Fakes.Say("Fait."));
        var result = await SessionBuildAgent.RunAsync(model, nemo, Choice, "demande", null, CancellationToken.None);
        Assert.True(result.Published);
        Assert.Contains(SessionBuildAgent.FixRefusalNudge, model.UserTexts());
    }

    [Fact]
    public async Task Une_verification_jamais_corrigee_donne_l_echec_refuse()
    {
        var nemo = new Fakes.Nemo((_, _) => new ToolOutcome(Fakes.DryRunRefusal, IsError: true));
        var model = new Fakes.Script(Fakes.Call("publish_session", Fakes.Args(true)), Fakes.Say("Désolé."));
        var result = await SessionBuildAgent.RunAsync(model, nemo, Choice, "demande", null, CancellationToken.None);
        Assert.False(result.Published);
        Assert.Equal(BuildFailureKind.Refused, result.Failure!.Kind);
    }

    [Fact]
    public async Task Deux_publications_dans_le_meme_tour_n_en_envoient_qu_une_au_serveur()
    {
        var nemo = new Fakes.Nemo();
        var both = new LlmEvent[] { new ToolCallEvent(new ToolCallPart("1", "publish_session", Fakes.Args(false))), new ToolCallEvent(new ToolCallPart("2", "publish_session", Fakes.Args(false))), new DoneEvent() };
        var result = await SessionBuildAgent.RunAsync(new Fakes.Script(both, Fakes.Say("ok")), nemo, Choice, "demande", null, CancellationToken.None);
        Assert.True(result.Published);
        Assert.Single(nemo.Calls, c => c.Name == "publish_session");
    }

    [Fact]
    public async Task Le_creneau_est_ajoute_a_la_publication_si_le_modele_l_oublie_et_jamais_ecrase()
    {
        var nemo = new Fakes.Nemo();
        var options = new BuildGuardOptions(Slot: "slot-42");
        await SessionBuildAgent.RunAsync(new Fakes.Script(Fakes.Call("publish_session", Fakes.Args(false)), Fakes.Say("ok")), nemo, Choice, "d", null, CancellationToken.None, guard: options);
        Assert.Equal("slot-42", JsonNode.Parse(nemo.Calls[0].Args)!["slot"]!.GetValue<string>());

        var other = new Fakes.Nemo();
        await SessionBuildAgent.RunAsync(new Fakes.Script(Fakes.Call("publish_session", Fakes.Args(false, "slot-7")), Fakes.Say("ok")), other, Choice, "d", null, CancellationToken.None, guard: options);
        Assert.Equal("slot-7", JsonNode.Parse(other.Calls[0].Args)!["slot"]!.GetValue<string>());
    }

    [Fact]
    public async Task Items_ecrits_en_texte_json_et_dryRun_en_texte_sont_corriges_avant_l_envoi()
    {
        var nemo = new Fakes.Nemo();
        var args = new JsonObject { ["title"] = "x", ["items"] = "[{\"type\":\"qcm\"}]", ["dryRun"] = "true" }.ToJsonString();
        await SessionBuildAgent.RunAsync(new Fakes.Script(Fakes.Call("publish_session", args), Fakes.Say("ok")), nemo, Choice, "d", null, CancellationToken.None);
        var sent = JsonNode.Parse(nemo.Calls[0].Args)!;
        Assert.IsType<JsonArray>(sent["items"]);
        Assert.True(sent["dryRun"]!.GetValue<bool>());
        Assert.Null(BuildToolGuard.NormalizeArguments("""{"items":[],"dryRun":false}"""));
        Assert.Null(BuildToolGuard.NormalizeArguments("pas du json"));
    }

    [Fact]
    public async Task Un_creneau_refuse_par_le_serveur_n_est_plus_ajoute()
    {
        var calls = 0;
        var nemo = new Fakes.Nemo((name, args) =>
        {
            calls++;
            return JsonNode.Parse(args)!["slot"] is not null
                ? new ToolOutcome("slot « slot-42 » n'est aucun créneau à venir du planning de l'élève : recopie le « slot » donné par l'app Nemo, ou retire slot. Rien n'a été publié.", IsError: true)
                : new ToolOutcome(Fakes.Published);
        });
        var model = new Fakes.Script(Fakes.Call("publish_session", Fakes.Args(false)), Fakes.Call("publish_session", Fakes.Args(false)), Fakes.Say("ok"));
        var result = await SessionBuildAgent.RunAsync(model, nemo, Choice, "d", null, CancellationToken.None, guard: new BuildGuardOptions(Slot: "slot-42"));
        Assert.True(result.Published);
        Assert.Equal(2, calls);
        Assert.Null(JsonNode.Parse(nemo.Calls[1].Args)!["slot"]);
    }

    [Fact]
    public async Task Une_publication_dont_la_reponse_est_perdue_demande_de_verifier_avant_de_republier()
    {
        var nemo = new Fakes.Nemo((name, args) => throw new LlmException("Serveur Nemo injoignable : délai dépassé"));
        // 1er échec de transport : le modèle reçoit la consigne de vérifier ; un 2e échec de suite arrête la construction
        var model = new Fakes.Script(Fakes.Call("publish_session", Fakes.Args(false)), Fakes.Call("publish_session", Fakes.Args(false), "2"), Fakes.Say("ok"));
        var seen = new List<string>();
        var result = await SessionBuildAgent.RunAsync(model, nemo, Choice, "d", e => { if (e is AgentToolFinished f) seen.Add(f.FullText ?? ""); }, CancellationToken.None);
        Assert.False(result.Published);
        Assert.Contains(seen, t => t.Contains("list_recent_exercises"));
        Assert.Equal(BuildFailureKind.NemoUnreachable, result.Failure!.Kind);
    }

    [Fact]
    public async Task Le_serveur_qui_refuse_la_connexion_arrete_tout_de_suite()
    {
        var nemo = new Fakes.Nemo((_, _) => throw new LlmException("Serveur Nemo : jeton invalide", 401, authProblem: true));
        var result = await SessionBuildAgent.RunAsync(new Fakes.Script(Fakes.Call("prepare_full_session"), Fakes.Say("ok")), nemo, Choice, "d", null, CancellationToken.None);
        Assert.False(result.Published);
        Assert.Equal(BuildFailureKind.NemoAuth, result.Failure!.Kind);
    }

    [Fact]
    public async Task Un_brief_enorme_est_reduit_sans_etre_casse_et_la_reduction_est_dite()
    {
        var big = new JsonObject
        {
            ["kind"] = "full-session",
            ["parts"] = new JsonArray { new JsonObject { ["sources"] = new JsonObject { ["courses"] = new JsonArray { new JsonObject { ["path"] = "Maths/cours.pdf", ["text"] = new string('a', 400_000) } } } } },
            ["rules"] = new JsonArray { "Règle 1", "Règle 2" }
        }.ToJsonString();
        var nemo = new Fakes.Nemo((name, _) => name == "prepare_full_session" ? new ToolOutcome(big) : new ToolOutcome(Fakes.Published));
        var model = new Fakes.Script(Fakes.Call("prepare_full_session"), Fakes.Call("publish_session", Fakes.Args(false), "2"), Fakes.Say("ok"));
        var notes = new List<string>();
        string? briefAsSeen = null;
        var result = await SessionBuildAgent.RunAsync(model, nemo, Choice, "d", e =>
        {
            if (e is AgentNote note) notes.Add(note.Text);
            if (e is AgentToolFinished { Name: "prepare_full_session" } f) briefAsSeen = f.FullText;
        }, CancellationToken.None);
        Assert.True(result.Published);
        Assert.Contains(notes, n => n.Contains("prepare_full_session") && n.Contains("réduit"));
        Assert.NotNull(briefAsSeen);
        Assert.True(briefAsSeen!.Length <= 130_000);
        var parsed = JsonNode.Parse(briefAsSeen)!;
        Assert.Equal("Règle 2", parsed["rules"]![1]!.GetValue<string>());
        Assert.Contains("réduit", parsed["nemoNote"]!.GetValue<string>());
        Assert.Contains("[…tronqué]", parsed["parts"]![0]!["sources"]!["courses"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task Le_scan_de_controles_se_termine_par_son_outil_pas_par_une_publication()
    {
        var model = new Fakes.Script(Fakes.Call("finish_exam_scan"), Fakes.Say("Terminé."));
        var result = await SessionBuildAgent.RunAsync(model, new ScanTools(), Choice, "scan", null, CancellationToken.None, SessionBuildAgent.ScanSystemPrompt, SessionBuildAgent.IsScanDoneTool, SessionBuildAgent.ScanNudge);
        Assert.True(result.Published);
        Assert.Null(result.Url);
    }

    private sealed class ScanTools : IToolSource
    {
        public IReadOnlyList<LlmTool> Tools { get; } = [new LlmTool("finish_exam_scan", "", """{"type":"object"}""")];
        public bool Owns(string toolName) => toolName == "finish_exam_scan";
        public Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct) => Task.FromResult(new ToolOutcome("{}"));
    }
}

public class JsonShrinkerTests
{
    [Fact]
    public void Un_petit_resultat_reste_intact()
    {
        Assert.Equal("{\"a\":1}", JsonShrinker.Fit("{\"a\":1}", 1000, out var omitted));
        Assert.Equal(0, omitted);
    }

    [Fact]
    public void Un_json_trop_gros_reste_un_json_valide_avec_sa_structure_et_une_note()
    {
        var json = new JsonObject
        {
            ["a"] = new string('x', 50_000), ["b"] = new string('y', 30_000), ["c"] = new JsonArray { new string('z', 20_000), "court" }, ["rules"] = new JsonArray { "une", "deux" }
        }.ToJsonString();
        var fitted = JsonShrinker.Fit(json, 20_000, out var omitted);
        Assert.True(fitted.Length <= 20_000, fitted.Length.ToString());
        Assert.True(omitted > 50_000);
        var parsed = JsonNode.Parse(fitted)!;
        Assert.Equal("deux", parsed["rules"]![1]!.GetValue<string>());
        Assert.Equal("court", parsed["c"]![1]!.GetValue<string>());
        Assert.NotNull(parsed["nemoNote"]);
    }

    [Fact]
    public void Un_texte_non_json_garde_son_debut_et_sa_fin_et_dit_ce_qui_manque()
    {
        var text = "DEBUT" + new string('m', 100_000) + "FIN";
        var fitted = JsonShrinker.Fit(text, 5_000, out var omitted);
        Assert.StartsWith("DEBUT", fitted);
        Assert.EndsWith("FIN", fitted);
        Assert.Contains("caractères omis", fitted);
        Assert.True(omitted > 90_000);
        Assert.True(fitted.Length < 6_000);
    }

    [Fact]
    public void Un_json_sans_texte_long_a_raccourcir_est_coupe_franchement()
    {
        var many = new JsonArray();
        for (var i = 0; i < 20_000; i++) many.Add(i);
        var fitted = JsonShrinker.Fit(many.ToJsonString(), 10_000, out _);
        Assert.True(fitted.Length < 11_000);
        Assert.Contains("caractères omis", fitted);
    }
}

public class BuildFailureTests
{
    [Theory]
    [InlineData("OpenAI : Limite d'usage atteinte (usage limit) — forfait Plus : revient dans 2 h 14", 429, false, BuildFailureKind.Quota)]
    [InlineData("OpenAI : You exceeded your current quota", 429, false, BuildFailureKind.RateLimit)]
    [InlineData("Claude : rate limit exceeded", 429, false, BuildFailureKind.RateLimit)]
    [InlineData("Claude : invalid x-api-key", 401, true, BuildFailureKind.Auth)]
    [InlineData("Gemini : API_KEY_INVALID", 400, true, BuildFailureKind.Auth)]
    [InlineData("Claude : prompt is too long: 212345 tokens > 200000 maximum", 400, false, BuildFailureKind.ContextTooLarge)]
    [InlineData("OpenAI : Request too large for gpt-5.1 on tokens per min (TPM)", 429, false, BuildFailureKind.ContextTooLarge)]
    [InlineData("Gemini : The input token count (1200000) exceeds the maximum number of tokens allowed", 400, false, BuildFailureKind.ContextTooLarge)]
    [InlineData("Gemini : This model is currently experiencing high demand. Please try again later.", 503, false, BuildFailureKind.Transient)]
    [InlineData("OpenAI injoignable : réseau coupé", 0, false, BuildFailureKind.Transient)]
    [InlineData("Serveur Nemo injoignable : délai dépassé", 0, false, BuildFailureKind.NemoUnreachable)]
    [InlineData("Serveur Nemo : jeton invalide", 401, true, BuildFailureKind.NemoAuth)]
    [InlineData("Serveur Nemo : erreur HTTP 502", 502, false, BuildFailureKind.NemoUnreachable)]
    [InlineData("quelque chose d'inconnu", 0, false, BuildFailureKind.Unknown)]
    public void Les_echecs_se_classent(string message, int status, bool auth, BuildFailureKind expected) =>
        Assert.Equal(expected, BuildFailure.FromLlm(new LlmException(message, status, auth)).Kind);

    [Fact]
    public void Chaque_echec_a_une_phrase_en_francais_et_un_remede()
    {
        foreach (var kind in Enum.GetValues<BuildFailureKind>())
        {
            var failure = new BuildFailure(kind, "détail");
            Assert.False(string.IsNullOrWhiteSpace(failure.UserMessage), kind.ToString());
            Assert.DoesNotContain("Exception", failure.UserMessage);
        }
        Assert.Equal("ia", new BuildFailure(BuildFailureKind.NoProvider, "").Remedy);
        Assert.Equal("profil", new BuildFailure(BuildFailureKind.NemoAuth, "").Remedy);
        Assert.Equal("reessayer", new BuildFailure(BuildFailureKind.Transient, "").Remedy);
        Assert.Contains("revient dans 2 h", new BuildFailure(BuildFailureKind.Quota, "x", TimeSpan.FromHours(2)).UserMessage);
    }

    [Fact]
    public void Un_probleme_cote_nemo_ne_justifie_pas_de_changer_de_fournisseur()
    {
        Assert.True(new BuildFailure(BuildFailureKind.NemoUnreachable, "").IsNemoSide);
        Assert.False(new BuildFailure(BuildFailureKind.NemoUnreachable, "").OtherProviderMayHelp);
        Assert.True(new BuildFailure(BuildFailureKind.Quota, "").OtherProviderMayHelp);
    }

    [Fact]
    public void La_politique_de_reprise()
    {
        var transient = new BuildFailure(BuildFailureKind.Transient, "");
        Assert.Equal(RetryAction.RetrySame, BuildRetryPolicy.Decide(transient, 1, false).Action);
        Assert.Equal(TimeSpan.FromSeconds(6), BuildRetryPolicy.Decide(transient, 1, false).Delay);
        Assert.Equal(TimeSpan.FromSeconds(15), BuildRetryPolicy.Decide(transient, 2, false).Delay);
        Assert.Equal(RetryAction.NextProvider, BuildRetryPolicy.Decide(transient, 3, false).Action);

        var limited = new BuildFailure(BuildFailureKind.RateLimit, "", TimeSpan.FromSeconds(30));
        Assert.Equal(TimeSpan.FromSeconds(31), BuildRetryPolicy.Decide(limited, 1, false).Delay);
        Assert.Equal(RetryAction.NextProvider, BuildRetryPolicy.Decide(limited with { RetryAfter = TimeSpan.FromMinutes(10) }, 1, false).Action);

        var big = new BuildFailure(BuildFailureKind.ContextTooLarge, "");
        Assert.True(BuildRetryPolicy.Decide(big, 1, false).Compact);
        Assert.Equal(RetryAction.NextProvider, BuildRetryPolicy.Decide(big, 2, true).Action);

        Assert.Equal(RetryAction.Abort, BuildRetryPolicy.Decide(new BuildFailure(BuildFailureKind.NemoAuth, ""), 1, false).Action);
        Assert.Equal(RetryAction.Abort, BuildRetryPolicy.Decide(new BuildFailure(BuildFailureKind.NemoUnreachable, ""), 4, false).Action);
        Assert.Equal(RetryAction.NextProvider, BuildRetryPolicy.Decide(new BuildFailure(BuildFailureKind.Auth, ""), 1, false).Action);
        Assert.Equal(RetryAction.RetrySame, BuildRetryPolicy.Decide(new BuildFailure(BuildFailureKind.ModelStopped, ""), 1, false).Action);
        Assert.Equal(RetryAction.NextProvider, BuildRetryPolicy.Decide(new BuildFailure(BuildFailureKind.ModelStopped, ""), 2, false).Action);
    }
}

public class BuildOrchestratorTests
{
    private static readonly List<TimeSpan> Delays = [];

    private static BuildOrchestrator Make(IReadOnlyList<BuildAttempt> attempts, Func<CancellationToken, Task<IToolSource>>? connect = null, List<TimeSpan>? delays = null, Action<GenerationStage, string, string>? progress = null) =>
        new(attempts, connect ?? (_ => Task.FromResult<IToolSource>(new Fakes.Nemo())), new GenerationFeed(), (span, _) => { (delays ?? Delays).Add(span); return Task.CompletedTask; }, null, progress);

    private static BuildAttempt Attempt(string id, ILlmClient client, ModelEffort? choice = null, ModelEffort? stronger = null) => new(id, id, client, choice ?? new ModelEffort(id + "-model", "auto"), stronger);

    private static readonly object[] GoodRun = [Fakes.Call("prepare_full_session"), Fakes.Call("publish_session", Fakes.Args(true), "2"), Fakes.Call("publish_session", Fakes.Args(false), "3"), Fakes.Say("Prête.")];

    [Fact]
    public async Task Sans_fournisseur_l_echec_est_dit_clairement()
    {
        var outcome = await Make([]).RunAsync("d", null, false, CancellationToken.None);
        Assert.False(outcome.Published);
        Assert.Equal(BuildFailureKind.NoProvider, outcome.Failure!.Kind);
        Assert.Contains("Réglages", outcome.Failure.UserMessage);
    }

    [Fact]
    public async Task La_boucle_complete_prepare_verifie_publie_et_rend_le_lien()
    {
        var stages = new List<GenerationStage>();
        var outcome = await Make([Attempt("openai", new Fakes.Script(GoodRun))], progress: (stage, _, _) => stages.Add(stage)).RunAsync("d", "slot-1", false, CancellationToken.None);
        Assert.True(outcome.Published);
        Assert.Equal("https://nemo.test/exercise/x1", outcome.Url);
        Assert.Contains(GenerationStage.Reading, stages);
        Assert.Contains(GenerationStage.Checking, stages);
        Assert.Contains(GenerationStage.Publishing, stages);
        Assert.True(stages.IndexOf(GenerationStage.Checking) < stages.IndexOf(GenerationStage.Publishing));
    }

    [Fact]
    public async Task Un_quota_epuise_passe_au_fournisseur_suivant()
    {
        var first = new Fakes.Script(new LlmException("OpenAI : Limite d'usage atteinte (usage limit) — forfait Plus", 429, retryAfter: TimeSpan.FromHours(2)));
        var second = new Fakes.Script(GoodRun);
        var orchestrator = Make([Attempt("openai", first), Attempt("gemini", second)]);
        var outcome = await orchestrator.RunAsync("d", null, false, CancellationToken.None);
        Assert.True(outcome.Published);
        Assert.Equal("gemini", outcome.ProviderLabel);
        Assert.Equal(1, first.Turns);
        Assert.Contains(orchestrator.Feed.Entries, e => e.Kind == FeedKind.Switch && e.Text.Contains("Bascule sur gemini"));
    }

    [Fact]
    public async Task Une_panne_passagere_est_reessayee_chez_le_meme_fournisseur_apres_un_delai()
    {
        var delays = new List<TimeSpan>();
        var model = new Fakes.Script(new LlmException("Gemini : high demand, try again later", 503), new LlmException("Gemini : high demand", 503), GoodRun[0], GoodRun[1], GoodRun[2], GoodRun[3]);
        var outcome = await Make([Attempt("gemini", model)], delays: delays).RunAsync("d", null, false, CancellationToken.None);
        Assert.True(outcome.Published);
        Assert.Equal([TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(15)], delays);
    }

    [Fact]
    public async Task Une_limite_de_debit_attend_le_delai_annonce()
    {
        var delays = new List<TimeSpan>();
        var model = new Fakes.Script(new LlmException("Claude : rate limit", 429, retryAfter: TimeSpan.FromSeconds(10)), GoodRun[0], GoodRun[1], GoodRun[2], GoodRun[3]);
        var outcome = await Make([Attempt("claude-api", model)], delays: delays).RunAsync("d", null, false, CancellationToken.None);
        Assert.True(outcome.Published);
        Assert.Equal([TimeSpan.FromSeconds(11)], delays);
    }

    [Fact]
    public async Task Un_brief_trop_gros_est_retente_une_fois_en_version_reduite()
    {
        var model = new Fakes.Script(new LlmException("Claude : prompt is too long: 250000 tokens > 200000 maximum", 400), GoodRun[0], GoodRun[1], GoodRun[2], GoodRun[3]);
        var orchestrator = Make([Attempt("claude-api", model)]);
        var outcome = await orchestrator.RunAsync("d", null, false, CancellationToken.None);
        Assert.True(outcome.Published);
        Assert.Contains(orchestrator.Feed.Entries, e => e.Text.Contains("version réduite"));
    }

    [Fact]
    public async Task Un_brief_trop_gros_meme_reduit_ne_boucle_pas()
    {
        var model = new Fakes.Script(new LlmException("Claude : prompt is too long", 400));
        var outcome = await Make([Attempt("claude-api", model)]).RunAsync("d", null, false, CancellationToken.None);
        Assert.False(outcome.Published);
        Assert.Equal(2, model.Turns); // l'essai normal, puis l'essai réduit, puis fin
        Assert.Equal(BuildFailureKind.ContextTooLarge, outcome.Failure!.Kind);
    }

    [Fact]
    public async Task Le_petit_modele_qui_n_a_pas_publie_est_remplace_par_le_modele_habituel()
    {
        var model = new Fakes.Script(Fakes.Say("Je ne sais pas."), Fakes.Say("Toujours rien."), Fakes.Say("Rien."), Fakes.Say("Rien."), GoodRun[0], GoodRun[1], GoodRun[2], GoodRun[3]);
        var small = new ModelEffort("petit", "medium");
        var usual = new ModelEffort("habituel", "auto");
        var outcome = await Make([Attempt("openai", model, small, usual)]).RunAsync("d", null, false, CancellationToken.None);
        Assert.True(outcome.Published);
        Assert.Equal("petit", model.Requests[0].Model);
        Assert.Equal("habituel", model.Requests[^1].Model);
    }

    [Fact]
    public async Task Le_serveur_injoignable_est_retente_puis_l_echec_dit_que_c_est_nemo()
    {
        var delays = new List<TimeSpan>();
        var model = new Fakes.Script(GoodRun);
        var outcome = await Make([Attempt("openai", model)], _ => throw new LlmException("Serveur Nemo injoignable : réseau coupé"), delays).RunAsync("d", null, false, CancellationToken.None);
        Assert.False(outcome.Published);
        Assert.Equal(BuildFailureKind.NemoUnreachable, outcome.Failure!.Kind);
        Assert.Equal(0, model.Turns); // aucun modèle n'a été appelé pour rien
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)], delays);
    }

    [Fact]
    public async Task Le_serveur_qui_revient_apres_une_coupure_laisse_la_construction_aboutir()
    {
        var connects = 0;
        var outcome = await Make([Attempt("openai", new Fakes.Script(GoodRun))], _ => ++connects < 3 ? throw new LlmException("Serveur Nemo injoignable") : Task.FromResult<IToolSource>(new Fakes.Nemo())).RunAsync("d", null, false, CancellationToken.None);
        Assert.True(outcome.Published);
        Assert.Equal(3, connects);
    }

    [Fact]
    public async Task Une_connexion_refusee_par_nemo_arrete_sans_essayer_les_modeles()
    {
        var model = new Fakes.Script(GoodRun);
        var outcome = await Make([Attempt("openai", model)], _ => throw new LlmException("Serveur Nemo : jeton invalide", 401, authProblem: true)).RunAsync("d", null, false, CancellationToken.None);
        Assert.Equal(BuildFailureKind.NemoAuth, outcome.Failure!.Kind);
        Assert.Equal(0, model.Turns);
    }

    [Fact]
    public async Task Tous_les_fournisseurs_en_echec_donne_un_message_qui_les_nomme()
    {
        var one = new Fakes.Script(new LlmException("OpenAI : invalid token", 401, authProblem: true));
        var two = new Fakes.Script(new LlmException("Gemini : API_KEY_INVALID", 400, authProblem: true));
        var outcome = await Make([Attempt("openai", one), Attempt("gemini", two)]).RunAsync("d", null, false, CancellationToken.None);
        Assert.Equal(BuildFailureKind.AllFailed, outcome.Failure!.Kind);
        Assert.Contains("openai", outcome.Failure.UserMessage);
        Assert.Contains("gemini", outcome.Failure.UserMessage);
    }

    [Fact]
    public async Task L_annulation_se_propage_sans_echec_ni_bruit()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Make([Attempt("openai", new Fakes.Script(GoodRun))]).RunAsync("d", null, false, cts.Token));
    }
}

public class NativePolicyTests
{
    private static Func<string, bool> Ready(params string[] ids) => id => ids.Contains(id);

    [Fact]
    public void Par_defaut_un_fournisseur_connecte_construit_tout_meme_sans_choix()
    {
        var prefs = AiPrefs.Default; // SessionProvider vide : avant, le site passait toujours en premier
        Assert.Equal(AiProviders.OpenAi, NativePolicy.Primary(prefs, Ready(AiProviders.OpenAi, AiProviders.Gemini)));
        Assert.Equal([AiProviders.OpenAi, AiProviders.Gemini], NativePolicy.Chain(prefs, Ready(AiProviders.OpenAi, AiProviders.Gemini)));
        Assert.Equal(AiProviders.Gemini, NativePolicy.Primary(prefs, Ready(AiProviders.Gemini)));
    }

    [Fact]
    public void Le_choix_de_l_eleve_passe_en_premier_puis_l_ordre_de_repli()
    {
        var prefs = AiPrefs.Default with { SessionProvider = AiProviders.Gemini };
        Assert.Equal([AiProviders.Gemini, AiProviders.OpenAi, AiProviders.ClaudeApi], NativePolicy.Chain(prefs, Ready(AiProviders.OpenAi, AiProviders.ClaudeApi, AiProviders.Gemini)));
    }

    [Fact]
    public void Un_fournisseur_choisi_mais_deconnecte_est_remplace_et_l_eleve_en_est_prevenu()
    {
        var prefs = AiPrefs.Default with { SessionProvider = AiProviders.OpenAi };
        Assert.Equal(AiProviders.Gemini, NativePolicy.Primary(prefs, Ready(AiProviders.Gemini)));
        var advice = NativePolicy.Advise(prefs, Ready(AiProviders.Gemini));
        Assert.Equal(AdviceKind.ChosenNotReady, advice!.Kind);
        Assert.Contains("Gemini", advice.Text);
    }

    [Fact]
    public void Site_seulement_est_respecte_sans_avertissement()
    {
        var prefs = AiPrefs.Default with { SiteOnly = true };
        Assert.Empty(NativePolicy.Chain(prefs, Ready(AiProviders.OpenAi)));
        Assert.Null(NativePolicy.Primary(prefs, Ready(AiProviders.OpenAi)));
        Assert.Null(NativePolicy.Advise(prefs, Ready()));
    }

    [Fact]
    public void Aucune_ia_connectee_est_dit_clairement()
    {
        var advice = NativePolicy.Advise(AiPrefs.Default, Ready());
        Assert.Equal(AdviceKind.NoProvider, advice!.Kind);
        Assert.Contains("Réglages → IA et comptes", advice.Text);
        Assert.Null(NativePolicy.Advise(AiPrefs.Default, Ready(AiProviders.OpenAi)));
    }

    [Fact]
    public void Un_seul_avertissement_par_jour()
    {
        var now = new DateTimeOffset(2026, 11, 24, 10, 0, 0, TimeSpan.Zero);
        Assert.True(NativePolicy.ShouldAdviseToday(null, now));
        Assert.True(NativePolicy.ShouldAdviseToday("2026-11-23", now));
        Assert.False(NativePolicy.ShouldAdviseToday(now.ToLocalTime().ToString("yyyy-MM-dd"), now));
    }

    [Fact]
    public void Le_nouveau_reglage_site_seulement_se_relit_depuis_un_ancien_fichier()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<AiPrefs>("""{"SessionProvider":"","Choices":{},"Accounts":[]}""")!;
        Assert.False(old.SiteOnly);
        Assert.False(old.Normalized().SiteOnly);
        Assert.True((AiPrefs.Default with { SiteOnly = true }).Normalized().SiteOnly);
    }
}

public class GenerationStatusTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 24, 17, 55, 0, TimeSpan.Zero);

    [Fact]
    public void Le_deroule_en_cours_puis_prete_est_visible_sans_fenetre()
    {
        var now = T0;
        var hub = new GenerationStatusHub(() => now);
        var changes = 0;
        hub.Changed += () => changes++;
        Assert.Null(hub.Current);
        var id = hub.Begin("Séance de 18 h", "slot-1", background: true, provider: "OpenAI");
        Assert.True(hub.Current!.IsRunning);
        hub.Update(id, GenerationStage.Reading, "lecture de tes cours…");
        now = T0.AddSeconds(72);
        Assert.Equal("Séance en préparation : lecture de tes cours… (OpenAI · 1 min 12)", GenerationStatusHub.Line(hub.Current!, now));
        hub.Update(id, GenerationStage.Checking, "vérification de la séance…");
        Assert.Contains("vérification", GenerationStatusHub.Line(hub.Current!, now));
        hub.Complete(id, "https://nemo.test/exercise/x1");
        Assert.Equal("Ta séance est prête.", GenerationStatusHub.Line(hub.Current!, now));
        Assert.Equal("https://nemo.test/exercise/x1", hub.Current!.Url);
        Assert.True(changes >= 4);
    }

    [Fact]
    public void L_echec_dit_la_cause_en_francais_et_reste_visible_un_moment_puis_s_efface()
    {
        var now = T0;
        var hub = new GenerationStatusHub(() => now);
        var id = hub.Begin("Séance", null, false);
        hub.Fail(id, new BuildFailure(BuildFailureKind.Auth, "401"));
        Assert.Contains("reconnecte-la", GenerationStatusHub.Line(hub.Current!, now));
        now = T0 + GenerationStatusHub.FinishedVisibleFor + TimeSpan.FromMinutes(1);
        Assert.Null(hub.Current);
    }

    [Fact]
    public void Une_nouvelle_generation_du_meme_creneau_remplace_la_trace_de_l_ancienne_et_une_en_cours_prime()
    {
        var hub = new GenerationStatusHub(() => T0);
        var first = hub.Begin("A", "slot-1", true);
        hub.Fail(first, new BuildFailure(BuildFailureKind.Transient, ""));
        var second = hub.Begin("A", "slot-1", true);
        Assert.Null(hub.Get(first));
        Assert.Equal(second, hub.Current!.Id);
        var other = hub.Begin("B", null, false);
        hub.Complete(other, null);
        Assert.Equal(second, hub.Current!.Id); // celle qui travaille encore passe avant la terminée
    }

    [Fact]
    public void Une_annulation_ne_laisse_aucune_trace_et_les_mises_a_jour_tardives_sont_ignorees()
    {
        var hub = new GenerationStatusHub(() => T0);
        var id = hub.Begin("A", null, true);
        hub.Complete(id, "u");
        hub.Update(id, GenerationStage.Reading, "tard"); // déjà finie : ignoré
        Assert.Equal(GenerationStage.Ready, hub.Get(id)!.Stage);
        hub.Dismiss(id);
        Assert.Null(hub.Current);
    }

    [Fact]
    public void Un_echec_s_efface_plus_vite_qu_une_seance_prete_et_quand_la_seance_arrive_ailleurs()
    {
        var now = T0;
        var hub = new GenerationStatusHub(() => now);
        var failed = hub.Begin("A", null, true);
        hub.Fail(failed, new BuildFailure(BuildFailureKind.Quota, "x"));
        var ready = hub.Begin("B", null, true);
        hub.Complete(ready, "u");
        now = T0 + GenerationStatusHub.FailedVisibleFor + TimeSpan.FromMinutes(1);
        Assert.Equal(ready, hub.Current!.Id); // l'échec est oublié, la séance prête non
        hub.Fail(hub.Begin("C", null, true), new BuildFailure(BuildFailureKind.Auth, "x"));
        hub.ClearFailed();
        Assert.Equal(ready, hub.Current!.Id);
        Assert.Null(hub.Get(failed));
    }

    [Theory]
    [InlineData("prepare_full_session", "{}", GenerationStage.Reading)]
    [InlineData("read_class_course", "{}", GenerationStage.Reading)]
    [InlineData("publish_session", """{"dryRun":true}""", GenerationStage.Checking)]
    [InlineData("publish_session", """{"dryRun":false}""", GenerationStage.Publishing)]
    public void L_etape_se_deduit_de_l_outil(string tool, string args, GenerationStage expected) => Assert.Equal(expected, GenerationStages.FromTool(tool, args).Stage);

    [Fact]
    public void Le_journal_distingue_la_verification_de_la_publication()
    {
        var feed = new GenerationFeed();
        feed.Add(new AgentToolStarted("publish_session", Fakes.Args(true)));
        feed.Add(new AgentToolFinished("publish_session", false, "Parcours refusé", Fakes.Args(true), Fakes.DryRunRefusal));
        feed.Add(new AgentNote("« prepare_full_session » : résultat volumineux"));
        var text = feed.Render();
        Assert.Contains("Vérifie la séance (rien n'est publié) : à corriger", text);
        Assert.Contains("résultat volumineux", text);
    }
}

public class GenerationLedgerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 24, 18, 0, 0, TimeSpan.FromHours(1));

    private static PlanSession Session(string id, int startsInMinutes, int minutes = 45) =>
        new() { Id = id, Minutes = minutes, StartsAt = Now.AddMinutes(startsInMinutes), EndsAt = Now.AddMinutes(startsInMinutes + minutes) };

    private static LedgerEntry Entry(string id, string? slot, int startedMinutesAgo, LedgerState state = LedgerState.Running) =>
        new(id, "scheduled", slot, 45, Now.AddMinutes(-startedMinutesAgo), state);

    [Fact]
    public void Le_journal_survit_a_une_fermeture_de_l_app()
    {
        var path = Path.Combine(Path.GetTempPath(), "nemo-ledger-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new GenerationLedgerStore(path);
            store.Upsert(Entry("a", "slot-1", 2), Now);
            store.Upsert(Entry("a", "slot-1", 2, LedgerState.Published) with { Url = "https://nemo.test/exercise/x1" }, Now);
            store.SaveAdvice("2026-11-24");
            var reopened = new GenerationLedgerStore(path);
            Assert.Single(reopened.Entries);
            Assert.Equal(LedgerState.Published, reopened.Entries[0].State);
            Assert.Equal("2026-11-24", reopened.LastAdvice);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Un_fichier_illisible_repart_a_vide_sans_planter()
    {
        var path = Path.Combine(Path.GetTempPath(), "nemo-ledger-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{pas du json");
            Assert.Empty(new GenerationLedgerStore(path).Entries);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Une_preconstruction_interrompue_d_un_creneau_a_venir_est_reprise_une_seule_fois()
    {
        var plan = Decide([Entry("a", "slot-1", 3), Entry("b", "slot-1", 2)], [Session("slot-1", 4)]);
        Assert.Equal(["slot-1"], plan.Resume.Select(s => s.Id));
        Assert.Single(plan.Expire);
    }

    [Fact]
    public void Un_creneau_deja_traite_fini_ou_inconnu_n_est_pas_repris()
    {
        Assert.Empty(Decide([Entry("a", "slot-1", 3)], [Session("slot-1", 4)], handled: ["slot-1"]).Resume);
        Assert.Empty(Decide([Entry("a", "slot-1", 3)], [Session("slot-1", -60)]).Resume);
        Assert.Empty(Decide([Entry("a", "slot-9", 3)], [Session("slot-1", 4)]).Resume);
        Assert.Empty(Decide([Entry("a", null, 3)], [Session("slot-1", 4)]).Resume);
        Assert.Empty(Decide([Entry("a", "slot-1", 7 * 60)], [Session("slot-1", 4)]).Resume); // trop ancienne
    }

    [Fact]
    public void Seules_les_generations_en_cours_comptent()
    {
        var plan = Decide([Entry("a", "slot-1", 3, LedgerState.Published), Entry("b", "slot-1", 3, LedgerState.Failed)], [Session("slot-1", 4)]);
        Assert.Empty(plan.Resume);
        Assert.Empty(plan.Expire);
    }

    private static ResumePlan Decide(IEnumerable<LedgerEntry> entries, IEnumerable<PlanSession> sessions, IEnumerable<string>? handled = null) =>
        GenerationResume.Decide(entries, sessions, (handled ?? []).ToHashSet(), Now);
}
