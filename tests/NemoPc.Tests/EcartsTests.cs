using System.Text.Json.Nodes;
using NemoPc.Core.Ai;
using NemoPc.Core.Api;

namespace NemoPc.Tests;

public class BriefJointTests
{
    private const string Prompt = """Avec le connecteur Nemo : appelle prepare_full_session({"minutes":30,"seen":"f(x) })","device":"pc","slot":"slot-1"}) et suis sa réponse.""";
    private const string Brief = """{"kind":"full-session","rules":["Règle entière"],"parts":[{"suggestedSteps":[{"type":"qcm"},{"type":"dossier"},{"type":"lesson","optional":true}]},{"suggestedSteps":[{"type":"qcm"}]}]}""";

    private sealed class Nemo(Func<string, string, ToolOutcome> handler) : IToolSource
    {
        public List<(string Name, string Args)> Calls { get; } = [];
        public IReadOnlyList<LlmTool> Tools { get; } = new[] { "prepare_full_session", "get_format_doc", "read_class_course", "publish_session" }.Select(n => new LlmTool(n, "", """{"type":"object"}""")).ToList();
        public bool Owns(string toolName) => Tools.Any(t => t.Name == toolName);
        public Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct)
        {
            Calls.Add((toolName, argumentsJson));
            return Task.FromResult(handler(toolName, argumentsJson));
        }
    }

    private static ToolOutcome Server(string name, string args, Func<ToolOutcome> publish) => name switch
    {
        "prepare_full_session" => new ToolOutcome(Brief),
        "get_format_doc" => new ToolOutcome(new JsonObject { ["doc"] = "DOC " + JsonNode.Parse(args)!["type"]!.GetValue<string>(), ["commonRules"] = "COMMUNES" }.ToJsonString()),
        _ => publish()
    };

    private static BuildOrchestrator Orchestrator(ILlmClient model, IToolSource nemo) =>
        new([new BuildAttempt("p", "P", model, new ModelEffort("m", "auto"))], _ => Task.FromResult(nemo), delay: (_, _) => Task.CompletedTask);

    [Fact]
    public async Task Une_seance_nominale_coute_un_appel_au_modele_avec_le_brief_joint()
    {
        var nemo = new Nemo((n, a) => Server(n, a, () => new ToolOutcome(Fakes.Published)));
        var model = new Fakes.Script(Fakes.Call("publish_session", Fakes.Args(false)), Fakes.Say("ok"));
        var outcome = await Orchestrator(model, nemo).RunAsync(Prompt, "slot-1", scan: false, CancellationToken.None);

        Assert.True(outcome.Published);
        Assert.Equal(1, model.Turns);
        Assert.True(JsonNode.Parse(nemo.Calls[0].Args)!["details"]!.GetValue<bool>());
        Assert.Equal(["prepare_full_session", "get_format_doc", "get_format_doc", "publish_session"], nemo.Calls.Select(c => c.Name));
        var sent = string.Join("\n", model.UserTexts());
        Assert.Contains("Règle entière", sent);
        Assert.Contains("DOC dossier", sent);
        Assert.Single(sent.Split("COMMUNES").Skip(1));
        Assert.DoesNotContain(model.Requests[0].Tools, t => t.Name.StartsWith("prepare", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Un_refus_puis_une_correction_coutent_deux_appels()
    {
        var publishes = 0;
        var nemo = new Nemo((n, a) => Server(n, a, () => ++publishes == 1 ? new ToolOutcome(Fakes.DryRunRefusal, IsError: true) : new ToolOutcome(Fakes.Published)));
        var fix = """{"changes":[{"op":"set","path":"/title","value":"Corrigé"}]}""";
        var model = new Fakes.Script(Fakes.Call("publish_session", Fakes.Args(false)), Fakes.Call("edit_session_draft", fix), Fakes.Say("ok"));
        var outcome = await Orchestrator(model, nemo).RunAsync(Prompt, null, scan: false, CancellationToken.None);

        Assert.True(outcome.Published);
        Assert.Equal(2, model.Turns);
        var last = JsonNode.Parse(nemo.Calls[^1].Args)!;
        Assert.Equal("Corrigé", last["title"]!.GetValue<string>());
        Assert.False(last["dryRun"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Une_seance_refusee_apres_correction_n_est_ni_reenvoyee_ni_reconstruite()
    {
        var nemo = new Nemo((n, a) => Server(n, a, () => new ToolOutcome(Fakes.DryRunRefusal, IsError: true)));
        var model = new Fakes.Script((object)Fakes.Call("publish_session", Fakes.Args(false)));
        var outcome = await Orchestrator(model, nemo).RunAsync(Prompt, null, scan: false, CancellationToken.None);

        Assert.False(outcome.Published);
        Assert.Equal(BuildFailureKind.Refused, outcome.Failure!.Kind);
        Assert.Equal(2, model.Turns);
        Assert.Equal(2, nemo.Calls.Count(c => c.Name == "publish_session"));
    }

    [Fact]
    public async Task Un_modele_qui_tourne_en_rond_est_arrete_par_le_plafond()
    {
        var nemo = new Nemo((n, a) => Server(n, a, () => new ToolOutcome(Fakes.Published)));
        var model = new Fakes.Script((object)Fakes.Call("read_class_course"));
        var result = await SessionBuildAgent.RunAsync(model, nemo, new ModelEffort("m", "auto"), "d", null, CancellationToken.None, briefAttached: true);
        Assert.False(result.Published);
        Assert.Equal(SessionBuildAgent.MaxPreparedCalls, model.Turns);
    }

    [Fact]
    public async Task Sans_brief_lisible_le_modele_le_demande_lui_meme()
    {
        var nemo = new Nemo((_, _) => new ToolOutcome("panne", IsError: true));
        Assert.Null(await PreparedBrief.LoadAsync(nemo, Prompt, CancellationToken.None));
        Assert.Null(PreparedBrief.FindCall("demande sans appel"));
        Assert.Null(PreparedBrief.FindCall("""prepare_exam_scan({"device":"pc"})"""));
        Assert.Equal("f(x) })", PreparedBrief.FindCall(Prompt)!.Value.Args["seen"]!.GetValue<string>());
    }
}

public class DetectionDesControlesTests
{
    private sealed class Scan : IToolSource
    {
        public IReadOnlyList<LlmTool> Tools { get; } = [new LlmTool("finish_exam_scan", "", """{"type":"object"}""")];
        public bool Owns(string toolName) => toolName == "finish_exam_scan";
        public Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct) => Task.FromResult(new ToolOutcome("""{"ok":true}"""));
    }

    [Fact]
    public async Task L_outil_de_fin_suffit_a_reconnaitre_la_reussite_et_le_nombre_trouve()
    {
        var model = new Fakes.Script((object)Fakes.Call("finish_exam_scan", """{"found":2}"""));
        var orchestrator = new BuildOrchestrator([new BuildAttempt("p", "P", model, new ModelEffort("m", "auto"))], _ => Task.FromResult<IToolSource>(new Scan()));
        var outcome = await orchestrator.RunAsync("scan", null, scan: true, CancellationToken.None);
        Assert.True(outcome.Published);
        Assert.Equal(2, outcome.Found);
        Assert.Equal(1, model.Turns);
    }
}

public class VerificationPeriodiqueTests
{
    private DateTimeOffset _now = new(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);
    private bool _locked;
    private string? _notified;
    private (UpdateStatus, string)? _server = (UpdateStatus.Update, "0.1.276");
    private int _checks;
    private readonly List<UpdateStatus> _notices = [];

    private UpdateWatcher Watcher() => new(
        () => { _checks++; return Task.FromResult(_server); },
        () => _locked, () => _notified, v => _notified = v, _notices.Add, () => _now);

    [Fact]
    public async Task Quelques_verifications_par_jour_et_une_notification_par_version()
    {
        var watcher = Watcher();
        for (var i = 0; i < 144; i++, _now += TimeSpan.FromMinutes(10)) await watcher.TickAsync(); // 24 h
        Assert.Equal(4, _checks);
        Assert.Single(_notices);

        _server = (UpdateStatus.Update, "0.1.277");
        await watcher.TickAsync();
        Assert.Equal(2, _notices.Count);
        await Watcher().TickAsync(); // relance de l'app : version déjà annoncée
        Assert.Equal(2, _notices.Count);
    }

    [Fact]
    public async Task Rien_pendant_un_verrou()
    {
        var watcher = Watcher();
        _locked = true;
        await watcher.TickAsync();
        Assert.Equal(0, _checks);
        _locked = false;
        await watcher.TickAsync();
        Assert.Single(_notices);
    }

    [Fact]
    public async Task Serveur_injoignable_nouvel_essai_une_demi_heure_apres()
    {
        var watcher = Watcher();
        _server = null;
        await watcher.TickAsync();
        _now += UpdateWatcher.RetryAfter - TimeSpan.FromMinutes(1);
        await watcher.TickAsync();
        Assert.Equal(1, _checks);
        _now += TimeSpan.FromMinutes(1);
        await watcher.TickAsync();
        Assert.Equal(2, _checks);
    }
}

/// <summary>Le créneau ajouté par l'app, refusé par le serveur, ne mange pas la correction du modèle.</summary>
public class RefusDuCreneauTests
{
    private sealed class Outils : NemoPc.Core.Ai.IToolSource
    {
        public Queue<NemoPc.Core.Ai.ToolOutcome> Reponses = new();
        public IReadOnlyList<NemoPc.Core.Ai.LlmTool> Tools => [];
        public bool Owns(string toolName) => true;
        public Task<NemoPc.Core.Ai.ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct) => Task.FromResult(Reponses.Dequeue());
    }

    [Fact]
    public async Task Refus_du_creneau_non_compte()
    {
        var outils = new Outils();
        outils.Reponses.Enqueue(new("Le slot demandé est inconnu.", IsError: true));
        outils.Reponses.Enqueue(new("étape 1 : explication manquante", IsError: true));
        var guard = new NemoPc.Core.Ai.BuildToolGuard(outils, new NemoPc.Core.Ai.BuildGuardOptions(Slot: "2026-12-23T18:00"));
        await guard.CallAsync("publish_session", "{\"items\":[]}", default);
        Assert.Equal(0, guard.Refusals);
        await guard.CallAsync("publish_session", "{\"items\":[]}", default);
        Assert.Equal(1, guard.Refusals);
    }
}
