using System.Text.Json;
using NemoPc.Core.Ai;
using NemoPc.Core.Homework;

namespace NemoPc.Tests;

/// <summary>Un faux assistant : répond comme on le lui dit, note ce qu'on lui demande, ne parle à aucun fournisseur.</summary>
internal sealed class FakeAssistant : IJacobAssistant
{
    public AssistantStatus Current { get; set; } = new("native", "Phiby · OpenAI", AssistantKind.Native, true, null);
    public Func<JacobAsk, Action<AgentEvent>, CancellationToken, Task> OnAsk { get; set; } = (ask, report, _) => { report(new AgentText("Voici une piste.")); return Task.CompletedTask; };
    public Func<string, string, string> OnComplete { get; set; } = (_, _) => "";
    public Func<ReviewRequest, ReviewOutcome> OnReview { get; set; } = _ => new ReviewOutcome(null, null, "rien", "");
    public Task Gate { get; set; } = Task.CompletedTask;
    public List<JacobAsk> Asks { get; } = [];
    public List<string> Completions { get; } = [];
    public List<ReviewRequest> Reviews { get; } = [];

    public AssistantStatus Status() => Current;
    public async Task AskAsync(JacobAsk ask, Action<AgentEvent> report, CancellationToken ct) { Asks.Add(ask); await OnAsk(ask, report, ct); }
    public Task<string> CompleteAsync(string system, string question, CancellationToken ct) { Completions.Add(question); return Task.FromResult(OnComplete(system, question)); }
    public async Task<ReviewOutcome> ReviewAsync(ReviewRequest request, Action<string>? progress, CancellationToken ct) { Reviews.Add(request); await Gate; return OnReview(request); }
    public void ResetConversation(string taskId) { }
}

internal sealed class FakeHost : IJacobHost
{
    public bool IsLocked { get; set; }
    public bool WindowFocused { get; set; }
    public List<(ReviewNotice.Message Message, string TaskId)> Notified { get; } = [];
    public List<string> Focused { get; } = [];
    public void NotifyReview(ReviewNotice.Message message, string taskId) => Notified.Add((message, taskId));
    public void FocusReview(string taskId) => Focused.Add(taskId);
}

/// <summary>Le moteur de Jacob avec un faux serveur Nemo, un faux assistant, un faux hôte et un vrai fichier temporaire.</summary>
internal sealed class EngineRig : IDisposable
{
    public readonly TempFile Temp = new();
    public readonly FakeAssistant Assistant = new();
    public readonly FakeHost Host = new();
    public readonly FakeNemoHomework Nemo = new(HomeworkSamples.List());
    public DateTimeOffset Clock = HomeworkSamples.Now;
    public JacobPrefs Prefs = new JacobPrefs { Rights = new JacobRights(OpenFile: true, Courses: true) }.Normalized();
    public readonly List<(string Subject, string Notion, string? Note)> Notions = [];
    public string? NotionProblem;
    public HomeworkStore Store;
    public JacobEngine Engine;
    public string MathsId = HomeworkParser.Parse(HomeworkSamples.List()).Items[0].Id;
    public string PhysiqueId = HomeworkParser.Parse(HomeworkSamples.List()).Items[1].Id;

    public EngineRig()
    {
        Store = new HomeworkStore(Temp.Path_(), () => Clock);
        Engine = Build();
    }

    private JacobEngine Build() => new(new HomeworkService(Nemo, Store, () => Clock), Store, () => Assistant, () => Prefs, change => Prefs = change(Prefs).Normalized(), Host, () => Clock,
        (subject, notion, note, _) => { Notions.Add((subject, notion, note)); return Task.FromResult(NotionProblem); }, studentName: () => "Léa", hotkey: () => "Ctrl+Alt+J");

    /// <summary>« Redémarre » l'app : un nouveau moteur sur le même fichier.</summary>
    public JacobEngine Restart()
    {
        Store = new HomeworkStore(Temp.Path_(), () => Clock);
        return Engine = Build();
    }

    public async Task WaitAsync(Func<bool> done)
    {
        for (var i = 0; i < 400 && !done(); i++) await Task.Delay(10);
        Assert.True(done(), "délai dépassé");
    }

    public static string State(JacobEngine engine) => JacobStateBuilder.Serialize(engine.BuildState());
    public static JsonElement StateJson(JacobEngine engine) => JsonDocument.Parse(State(engine)).RootElement;

    public void Dispose() { Engine.CancelAll(); Temp.Dispose(); }
}

public class JacobEngineTests
{
    private const string GoodReview = """{"criteria":["Objectif"],"remarks":[{"kind":"fix","where":"Conclusion","why":"L'énergie n'est pas détruite.","hint":"Parle des frottements."},{"kind":"imp","where":"Protocole","why":"Hauteur manquante.","hint":"Ajoute-la."}]}""";
    private const string ReadyReview = """{"criteria":[],"remarks":[{"kind":"good","where":"Ensemble","why":"Tout est présent."}]}""";

    private static ReviewOutcome ResultOf(string json, params ReviewSource[] sources) =>
        new(ReviewParser.Parse(json, sources, "OpenAI", HomeworkSamples.Now).Result, null, null, "OpenAI");

    [Fact]
    public async Task La_liste_est_lue_dans_EcoleDirecte_et_la_page_recoit_tout_de_C_sharp()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        var state = EngineRig.StateJson(rig.Engine);
        Assert.Equal(1, state.GetProperty("v").GetInt32());
        Assert.Equal("state", state.GetProperty("type").GetString());
        Assert.Equal(1, state.GetProperty("tonight").GetProperty("count").GetInt32());
        Assert.Matches(@"^\d\dh\d\d$", state.GetProperty("list").GetProperty("readAt").GetString()); // « lu à 17h42 » : l'heure locale dépend du fuseau de la machine
        var groups = state.GetProperty("groups").EnumerateArray().Select(g => g.GetProperty("label").GetString()).ToList();
        Assert.Equal(["Pour demain", "Cette semaine", "Plus tard", "Fait"], groups);
        var maths = state.GetProperty("groups")[0].GetProperty("items")[0];
        Assert.Equal("Maths", maths.GetProperty("subject").GetString());
        Assert.Equal("maths", maths.GetProperty("tint").GetString());
        Assert.Equal("demain", maths.GetProperty("due").GetString());
        // Rien n'est écrit en dur : sans lecture, la liste est vide.
        using var empty = new EngineRig { Nemo = { Json = """{"homework":[]}""" } };
        await empty.Engine.HandleAsync(new JacobCommand.Refresh());
        Assert.True(EngineRig.StateJson(empty.Engine).GetProperty("list").GetProperty("empty").GetBoolean());
    }

    [Fact]
    public async Task Hors_ligne_la_page_recoit_la_derniere_liste_avec_la_raison()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        rig.Clock = rig.Clock.AddHours(2);
        rig.Nemo.Fail = new LlmException("Serveur Nemo injoignable : réseau coupé");
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        var list = EngineRig.StateJson(rig.Engine).GetProperty("list");
        Assert.True(list.GetProperty("offline").GetBoolean());
        Assert.Contains("injoignable", list.GetProperty("error").GetString());
        Assert.False(list.GetProperty("empty").GetBoolean());
    }

    [Fact]
    public async Task Les_statuts_locaux_survivent_au_redemarrage_et_fait_reste_local()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        await rig.Engine.HandleAsync(new JacobCommand.SetStatus(rig.MathsId, HomeworkStatus.Doing));
        await rig.Engine.HandleAsync(new JacobCommand.SetStatus(rig.PhysiqueId, HomeworkStatus.Postponed));
        var anglais = rig.Engine.View().Entries.First(e => e.Item.Subject == "Anglais").Item.Id;
        await rig.Engine.HandleAsync(new JacobCommand.SetStatus(anglais, HomeworkStatus.Done));

        var after = rig.Restart();
        var byId = after.View().Entries.ToDictionary(e => e.Item.Id);
        Assert.Equal(HomeworkStatus.Doing, byId[rig.MathsId].Status);
        Assert.Equal(HomeworkStatus.Postponed, byId[rig.PhysiqueId].Status);
        Assert.Equal(HomeworkGroup.Later, byId[rig.PhysiqueId].Group);
        Assert.Equal(HomeworkStatus.Done, byId[anglais].Status);
        Assert.Contains("local", byId[anglais].State.Journal.Last().Text); // l'élève est prévenu : EcoleDirecte n'est pas modifié
        Assert.Equal(1, rig.Nemo.Reads);                                   // aucune écriture, aucune relecture inutile
        // Le report finit : le lendemain le devoir revient dans la liste.
        rig.Clock = rig.Clock.AddDays(1);
        Assert.Equal(HomeworkStatus.Todo, after.View().Entries.First(e => e.Item.Id == rig.PhysiqueId).Status);
    }

    [Fact]
    public async Task Marquer_fait_retient_la_duree_reelle_pour_mieux_estimer_la_suite()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        await rig.Engine.HandleAsync(new JacobCommand.Focus(rig.MathsId, 25 * 60));
        await rig.Engine.HandleAsync(new JacobCommand.Focus(rig.MathsId, 10 * 60));
        Assert.Equal(HomeworkStatus.Doing, rig.Engine.View().Entries.First(e => e.Item.Id == rig.MathsId).Status); // le minuteur lance « en cours »
        await rig.Engine.HandleAsync(new JacobCommand.SetStatus(rig.MathsId, HomeworkStatus.Done));
        Assert.Equal([35], rig.Store.RealDurations("Maths"));
        // Un second « fait » ne double pas la mesure.
        await rig.Engine.HandleAsync(new JacobCommand.SetStatus(rig.MathsId, HomeworkStatus.Done));
        Assert.Equal([35], rig.Store.RealDurations("Maths"));
    }

    [Fact]
    public async Task Le_plan_en_etapes_est_propose_par_l_IA_modifiable_et_la_duree_suit_les_etapes()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        rig.Assistant.OnComplete = (_, _) => """{"steps":[{"label":"Relire la dérivée d'un produit","minutes":5},{"label":"Exercice 12","minutes":12},{"label":"Exercice 14","minutes":13}]}""";
        await rig.Engine.HandleAsync(new JacobCommand.PlanAsk(rig.MathsId));
        var task = rig.Store.Get(rig.MathsId);
        Assert.Equal(3, task.Steps.Count);
        Assert.Equal(30, task.EstimateMinutes);
        Assert.Equal(30, rig.Engine.View().Entries.First(e => e.Item.Id == rig.MathsId).Minutes);
        Assert.Contains("Dérivées de produits", rig.Assistant.Completions[0]); // la consigne part en donnée

        await rig.Engine.HandleAsync(new JacobCommand.StepToggle(rig.MathsId, 0));
        await rig.Engine.HandleAsync(new JacobCommand.StepAdd(rig.MathsId, "Relire mes calculs", 5));
        await rig.Engine.HandleAsync(new JacobCommand.StepRename(rig.MathsId, 1, "Exercice 12 (a, b, c)"));
        await rig.Engine.HandleAsync(new JacobCommand.StepRemove(rig.MathsId, 2));
        task = rig.Store.Get(rig.MathsId);
        Assert.Equal(["Relire la dérivée d'un produit", "Exercice 12 (a, b, c)", "Relire mes calculs"], task.Steps.Select(s => s.Label));
        Assert.True(task.Steps[0].Done);
        Assert.Equal(22, task.EstimateMinutes); // 5 + 12 + 5
        Assert.Equal(HomeworkStatus.Doing, task.Status);

        rig.Assistant.OnComplete = (_, _) => "Je ne sais pas.";
        await rig.Engine.HandleAsync(new JacobCommand.PlanAsk(rig.MathsId));
        Assert.Equal(3, rig.Store.Get(rig.MathsId).Steps.Count); // un plan illisible ne remplace pas le plan de l'élève
        Assert.Contains("plan lisible", EngineRig.StateJson(rig.Engine).GetProperty("notice").GetString());
    }

    [Fact]
    public async Task Le_palier_4_demande_j_ai_essaye_et_chaque_demande_est_tracee_dans_le_journal()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        await rig.Engine.HandleAsync(new JacobCommand.Select(rig.MathsId));

        await rig.Engine.HandleAsync(new JacobCommand.Ladder(rig.MathsId, 3)); // sans « j'ai essayé »
        Assert.Empty(rig.Assistant.Asks);
        Assert.Contains("essai", EngineRig.StateJson(rig.Engine).GetProperty("notice").GetString());
        Assert.Equal(-1, rig.Store.Get(rig.MathsId).Level);

        await rig.Engine.HandleAsync(new JacobCommand.Ladder(rig.MathsId, 0));
        await rig.Engine.HandleAsync(new JacobCommand.Ladder(rig.MathsId, 1));
        Assert.StartsWith("[Palier 1 · Indice]", rig.Assistant.Asks[0].Text);
        Assert.StartsWith("[Palier 2 · Méthode]", rig.Assistant.Asks[1].Text);
        Assert.Equal(1, rig.Store.Get(rig.MathsId).Level);

        // Cocher « j'ai essayé » ne suffit pas : il faut un vrai essai écrit.
        await rig.Engine.HandleAsync(new JacobCommand.Tried(rig.MathsId, true));
        await rig.Engine.HandleAsync(new JacobCommand.Ladder(rig.MathsId, 3));
        Assert.Equal(2, rig.Assistant.Asks.Count);
        await rig.Engine.HandleAsync(new JacobCommand.Attempt(rig.MathsId, "trop court"));
        Assert.Equal(2, rig.Assistant.Asks.Count);
        await rig.Engine.HandleAsync(new JacobCommand.Attempt(rig.MathsId, "J'ai dérivé f(x) = 3x² + 2 et trouvé 6x, puis résolu f'(x)=0."));
        Assert.StartsWith("[Palier 3 · Vérifier ma réponse]", rig.Assistant.Asks[2].Text);
        Assert.Contains(JacobData.Open, rig.Assistant.Asks[2].Text); // l'essai est une donnée, pas un ordre
        await rig.Engine.HandleAsync(new JacobCommand.Ladder(rig.MathsId, 3));
        Assert.StartsWith("[Palier 4 · Correction]", rig.Assistant.Asks[3].Text);
        Assert.Contains("j'ai essayé par moi-même", rig.Assistant.Asks[3].Text);
        Assert.True(rig.Assistant.Asks[3].CorrectionUnlocked);
        Assert.False(rig.Assistant.Asks[0].CorrectionUnlocked);
        var journal = rig.Store.Get(rig.MathsId).Journal.Select(j => j.Text).ToList();
        Assert.Contains("Palier 1 demandé : indice", journal);
        Assert.Contains(journal, j => j.StartsWith("Palier 4 demandé") && j.Contains("« j'ai essayé » confirmé"));
        Assert.Contains(journal, j => j.StartsWith("Palier 3 demandé") && j.Contains("caractères écrits"));
        Assert.Equal(3, rig.Store.Get(rig.MathsId).Level);
        // Les paliers reviennent à la page avec leur verrou.
        var ladder = EngineRig.StateJson(rig.Engine).GetProperty("selected").GetProperty("ladder");
        Assert.Equal(4, ladder.GetArrayLength());
        Assert.False(ladder[3].GetProperty("locked").GetBoolean());
        // Et la réponse arrive dans la conversation.
        var chat = EngineRig.StateJson(rig.Engine).GetProperty("chat").EnumerateArray().ToList();
        Assert.Contains(chat, m => m.GetProperty("text").GetString() == "Voici une piste." && !m.GetProperty("me").GetBoolean());
        Assert.Contains(chat, m => m.GetProperty("me").GetBoolean() && m.GetProperty("text").GetString() == "Voir une correction");
    }

    [Fact]
    public void Les_paliers_se_decident_sans_fenetre()
    {
        Assert.True(JacobLadder.CanRequest(0, false));
        Assert.True(JacobLadder.CanRequest(2, false));
        Assert.False(JacobLadder.CanRequest(3, false));
        Assert.True(JacobLadder.CanRequest(3, true)); // le second argument est un VRAI essai, pas la case cochée
        Assert.False(JacobLadder.CanRequest(4, true));
        Assert.False(JacobLadder.CanRequest(-1, true));
    }

    [Fact]
    public async Task Pendant_un_verrou_Jacob_ne_fait_rien_aucune_IA_aucune_relecture_aucune_notion()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        rig.Host.IsLocked = true;

        await rig.Engine.HandleAsync(new JacobCommand.Chat(rig.MathsId, "Aide-moi"));
        await rig.Engine.HandleAsync(new JacobCommand.Ladder(rig.MathsId, 0));
        await rig.Engine.HandleAsync(new JacobCommand.PlanAsk(rig.MathsId));
        await rig.Engine.HandleAsync(new JacobCommand.Review(rig.MathsId));
        await rig.Engine.HandleAsync(new JacobCommand.Finish(rig.MathsId));
        await rig.Engine.HandleAsync(new JacobCommand.Blocked(rig.MathsId));

        Assert.Empty(rig.Assistant.Asks);
        Assert.Empty(rig.Assistant.Completions);
        Assert.Empty(rig.Assistant.Reviews);
        Assert.Empty(rig.Notions);
        Assert.Contains("séance verrouillée", EngineRig.StateJson(rig.Engine).GetProperty("notice").GetString());
    }

    [Fact]
    public async Task Sans_IA_prete_Jacob_le_dit_et_n_appelle_personne()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        rig.Assistant.Current = new AssistantStatus("native", "Aucune IA connectée", AssistantKind.Native, false, "Connecte OpenAI, Claude (clé d'API) ou Gemini dans Réglages → IA et comptes.");
        await rig.Engine.HandleAsync(new JacobCommand.Chat(rig.MathsId, "Aide-moi"));
        Assert.Empty(rig.Assistant.Asks);
        var state = EngineRig.StateJson(rig.Engine);
        Assert.Contains("Connecte OpenAI", state.GetProperty("notice").GetString());
        Assert.False(state.GetProperty("assistant").GetProperty("ready").GetBoolean());
    }

    [Fact]
    public async Task L_indicateur_d_assistant_dit_lequel_repond_quel_choix_est_retenu_et_propose_les_deux_sites()
    {
        using var rig = new EngineRig();
        var assistant = EngineRig.StateJson(rig.Engine).GetProperty("assistant");
        Assert.Equal("Phiby · OpenAI", assistant.GetProperty("label").GetString());
        Assert.Equal("native", assistant.GetProperty("kind").GetString());
        var sites = assistant.GetProperty("sites").EnumerateArray().ToList();
        Assert.Equal(["claude-site", "chatgpt-site"], sites.Select(s => s.GetProperty("id").GetString()));
        Assert.Equal(["Claude", "ChatGPT"], sites.Select(s => s.GetProperty("name").GetString()));
        Assert.Equal("auto", assistant.GetProperty("selected").GetString());
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Les_droits_se_changent_un_a_un_et_les_commentaires_Word_ne_peuvent_pas_etre_coches()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Right("screen", true));
        await rig.Engine.HandleAsync(new JacobCommand.Right("openFile", false));
        await rig.Engine.HandleAsync(new JacobCommand.Right("wordComments", true));
        Assert.True(rig.Prefs.Rights.Screen);
        Assert.False(rig.Prefs.Rights.OpenFile);
        Assert.False(rig.Prefs.Rights.WordComments); // la couture existe, l'écriture n'est pas là
        var rights = EngineRig.StateJson(rig.Engine).GetProperty("rights");
        Assert.True(rights.GetProperty("screen").GetBoolean());
        Assert.False(rights.GetProperty("wordCommentsAvailable").GetBoolean());
        // Jamais de droit « contrôler » ni « modifier » : ils n'existent pas dans le modèle de droits.
        var phiby = new JacobRights(true, true, true, true, true, true).ToPhiby();
        Assert.False(phiby.Control);
        Assert.False(phiby.Edit);
        Assert.False(phiby.Web);
        Assert.False(phiby.WebControl);
        Assert.DoesNotContain("control", JacobRights.Keys.Select(k => k.ToLowerInvariant()));
    }

    [Fact]
    public async Task J_ai_fini_lance_la_relecture_en_tache_de_fond_prevenir_quand_elle_est_prete_et_ne_rend_pas_fait_tant_qu_il_reste_des_remarques()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        await rig.Engine.HandleAsync(new JacobCommand.Select(rig.MathsId));
        var gate = new TaskCompletionSource();
        rig.Assistant.Gate = gate.Task;
        rig.Assistant.OnReview = _ => ResultOf(GoodReview, new ReviewSource("fichier", "Fichier ouvert", "read", "Devoir.docx"));

        await rig.Engine.HandleAsync(new JacobCommand.Finish(rig.MathsId));
        Assert.True(rig.Engine.ReviewRunning(rig.MathsId));
        var running = EngineRig.StateJson(rig.Engine).GetProperty("selected").GetProperty("review");
        Assert.Equal("running", running.GetProperty("state").GetString());
        Assert.Equal(HomeworkStatus.Doing, rig.Store.Get(rig.MathsId).Status);
        Assert.Empty(rig.Host.Notified);

        gate.SetResult();
        await rig.WaitAsync(() => !rig.Engine.ReviewRunning(rig.MathsId));

        var review = EngineRig.StateJson(rig.Engine).GetProperty("selected").GetProperty("review");
        Assert.Equal("result", review.GetProperty("state").GetString());
        Assert.Equal("notyet", review.GetProperty("verdict").GetString());
        Assert.Equal(1, review.GetProperty("fix").GetInt32());
        Assert.Equal(1, review.GetProperty("improve").GetInt32());
        Assert.Equal("fix", review.GetProperty("remarks")[0].GetProperty("kind").GetString());
        Assert.Equal(HomeworkStatus.Doing, rig.Store.Get(rig.MathsId).Status); // pas « fait » : il reste une remarque à corriger
        // Notification : l'élève n'est pas dans Jacob (il est dans Word).
        var (message, taskId) = Assert.Single(rig.Host.Notified);
        Assert.Equal("Jacob · relecture prête : 1 à corriger, 1 à améliorer", message.Title);
        Assert.Equal(rig.MathsId, taskId);
        Assert.Equal(1, EngineRig.StateJson(rig.Engine).GetProperty("unseenReviews").GetInt32()); // le badge de l'en-tête
        // Le droit « fichier ouvert » est celui qui était coché au lancement.
        Assert.True(rig.Assistant.Reviews[0].Rights.OpenFile);
        Assert.Equal("Léa", rig.Assistant.Reviews[0].StudentName);
    }

    [Fact]
    public async Task Les_droits_d_une_relecture_sont_figes_au_lancement()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        var gate = new TaskCompletionSource();
        rig.Assistant.Gate = gate.Task;
        rig.Assistant.OnReview = _ => ResultOf(ReadyReview);
        await rig.Engine.HandleAsync(new JacobCommand.Review(rig.MathsId));
        await rig.Engine.HandleAsync(new JacobCommand.Right("openFile", false)); // décoché PENDANT la relecture
        gate.SetResult();
        await rig.WaitAsync(() => !rig.Engine.ReviewRunning(rig.MathsId));
        Assert.True(rig.Assistant.Reviews[0].Rights.OpenFile);
        Assert.False(rig.Prefs.Rights.OpenFile);
    }

    [Fact]
    public async Task Pas_de_notification_pendant_un_verrou_ni_quand_l_eleve_regarde_deja_la_relecture()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        rig.Assistant.OnReview = _ => ResultOf(GoodReview);

        // Un verrou commence PENDANT la relecture : le résultat est gardé, rien ne sonne.
        var gate = new TaskCompletionSource();
        rig.Assistant.Gate = gate.Task;
        await rig.Engine.HandleAsync(new JacobCommand.Review(rig.MathsId));
        rig.Host.IsLocked = true;
        gate.SetResult();
        await rig.WaitAsync(() => !rig.Engine.ReviewRunning(rig.MathsId));
        Assert.Empty(rig.Host.Notified);
        Assert.NotNull(rig.Store.Get(rig.MathsId).Review?.Result);

        // L'élève regarde Jacob sur ce devoir : le badge suffit, et la relecture est déjà « vue ».
        rig.Host.IsLocked = false;
        rig.Host.WindowFocused = true;
        await rig.Engine.HandleAsync(new JacobCommand.Select(rig.MathsId));
        rig.Assistant.Gate = Task.CompletedTask;
        await rig.Engine.HandleAsync(new JacobCommand.Review(rig.MathsId));
        await rig.WaitAsync(() => !rig.Engine.ReviewRunning(rig.MathsId));
        Assert.Empty(rig.Host.Notified);
        Assert.True(rig.Store.Get(rig.MathsId).Review!.Seen);
    }

    [Fact]
    public async Task Ouvrir_la_relecture_depuis_la_notification_selectionne_le_devoir_et_enleve_le_badge()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        rig.Assistant.OnReview = _ => ResultOf(GoodReview);
        await rig.Engine.HandleAsync(new JacobCommand.Select(rig.PhysiqueId));
        await rig.Engine.HandleAsync(new JacobCommand.Review(rig.MathsId));
        await rig.WaitAsync(() => !rig.Engine.ReviewRunning(rig.MathsId));
        Assert.Equal(1, rig.Engine.UnseenReviews);

        await rig.Engine.HandleAsync(new JacobCommand.OpenReview(rig.MathsId));
        Assert.Equal(rig.MathsId, rig.Engine.SelectedId);
        Assert.Equal([rig.MathsId], rig.Host.Focused);
        Assert.Equal(0, rig.Engine.UnseenReviews);
    }

    [Fact]
    public async Task La_boucle_de_corrections_corrige_relance_et_ne_passe_a_fait_que_sur_un_prete_a_rendre()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        await rig.Engine.HandleAsync(new JacobCommand.Select(rig.MathsId));
        await rig.Engine.HandleAsync(new JacobCommand.Focus(rig.MathsId, 40 * 60));
        rig.Assistant.OnReview = _ => ResultOf(GoodReview);
        await rig.Engine.HandleAsync(new JacobCommand.Review(rig.MathsId));
        await rig.WaitAsync(() => !rig.Engine.ReviewRunning(rig.MathsId));

        // « C'est corrigé » : le verdict local s'ajuste, le devoir n'est PAS fait pour autant.
        await rig.Engine.HandleAsync(new JacobCommand.Resolve(rig.MathsId, 0, true));
        var review = EngineRig.StateJson(rig.Engine).GetProperty("selected").GetProperty("review");
        Assert.Equal("almost", review.GetProperty("verdict").GetString());
        Assert.True(review.GetProperty("remarks")[0].GetProperty("resolved").GetBoolean());
        Assert.NotEqual(HomeworkStatus.Done, rig.Store.Get(rig.MathsId).Status);
        await rig.Engine.HandleAsync(new JacobCommand.Resolve(rig.MathsId, 0, false));
        Assert.Equal("notyet", EngineRig.StateJson(rig.Engine).GetProperty("selected").GetProperty("review").GetProperty("verdict").GetString());
        await rig.Engine.HandleAsync(new JacobCommand.Resolve(rig.MathsId, 0, true));

        // On relance : la passe reçoit la relecture précédente et ce qui est corrigé ; elle conclut « prêt à rendre ».
        rig.Assistant.OnReview = _ => ResultOf(ReadyReview);
        await rig.Engine.HandleAsync(new JacobCommand.Review(rig.MathsId));
        await rig.WaitAsync(() => !rig.Engine.ReviewRunning(rig.MathsId));
        var second = rig.Assistant.Reviews[1];
        Assert.NotNull(second.Previous);
        Assert.Equal([0], second.Resolved);
        Assert.Equal(HomeworkStatus.Done, rig.Store.Get(rig.MathsId).Status);
        Assert.Equal([40], rig.Store.RealDurations("Maths"));
        Assert.Equal("ready", EngineRig.StateJson(rig.Engine).GetProperty("selected").GetProperty("review").GetProperty("verdict").GetString());
    }

    [Fact]
    public async Task Rendre_quand_meme_est_toujours_possible_l_IA_conseille_elle_ne_bloque_pas()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        rig.Assistant.OnReview = _ => ResultOf(GoodReview);
        await rig.Engine.HandleAsync(new JacobCommand.Review(rig.MathsId));
        await rig.WaitAsync(() => !rig.Engine.ReviewRunning(rig.MathsId));
        await rig.Engine.HandleAsync(new JacobCommand.SubmitAnyway(rig.MathsId));
        Assert.Equal(HomeworkStatus.Done, rig.Store.Get(rig.MathsId).Status);
        Assert.Contains(rig.Store.Get(rig.MathsId).Journal, j => j.Text.Contains("sans attendre la relecture"));
    }

    [Fact]
    public async Task J_ai_fini_sans_relecture_automatique_marque_fait_sans_appeler_l_IA()
    {
        using var rig = new EngineRig { Prefs = new JacobPrefs { AutoReview = false } };
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        await rig.Engine.HandleAsync(new JacobCommand.Finish(rig.MathsId));
        Assert.Equal(HomeworkStatus.Done, rig.Store.Get(rig.MathsId).Status);
        Assert.Empty(rig.Assistant.Reviews);
        Assert.Contains("Faire relire", rig.Engine.ChatOf(rig.MathsId).Last().Text);
    }

    [Fact]
    public async Task Une_relecture_sans_rien_a_lire_ou_en_echec_est_dite_sans_perdre_les_remarques_precedentes()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        await rig.Engine.HandleAsync(new JacobCommand.Select(rig.MathsId));
        rig.Assistant.OnReview = _ => new ReviewOutcome(null, null, "Jacob n'a rien à relire : coche « Fichier ouvert » ou « Écran » dans l'en-tête.", "");
        await rig.Engine.HandleAsync(new JacobCommand.Review(rig.MathsId));
        await rig.WaitAsync(() => !rig.Engine.ReviewRunning(rig.MathsId));
        var notice = EngineRig.StateJson(rig.Engine).GetProperty("selected").GetProperty("review");
        Assert.Equal("notice", notice.GetProperty("state").GetString());
        Assert.Contains("coche « Fichier ouvert »", notice.GetProperty("message").GetString());
        Assert.Empty(rig.Host.Notified);

        rig.Assistant.OnReview = _ => ResultOf(GoodReview);
        await rig.Engine.HandleAsync(new JacobCommand.Review(rig.MathsId));
        await rig.WaitAsync(() => !rig.Engine.ReviewRunning(rig.MathsId));
        rig.Assistant.OnReview = _ => new ReviewOutcome(null, new BuildFailure(BuildFailureKind.Quota, "limite", TimeSpan.FromHours(2)), null, "OpenAI");
        await rig.Engine.HandleAsync(new JacobCommand.Review(rig.MathsId));
        await rig.WaitAsync(() => !rig.Engine.ReviewRunning(rig.MathsId));
        var failed = EngineRig.StateJson(rig.Engine).GetProperty("selected").GetProperty("review");
        Assert.Equal("result", failed.GetProperty("state").GetString());          // les remarques de la dernière relecture restent visibles
        Assert.Contains("limite d'usage", failed.GetProperty("message").GetString());
        Assert.Equal(2, failed.GetProperty("remarks").GetArrayLength());
    }

    [Fact]
    public async Task Je_suis_bloque_ajoute_une_notion_a_revoir_une_seule_fois_et_repli_sur_le_titre_sans_IA()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        rig.Assistant.OnComplete = (_, _) => """{"notion":"dérivée d'un produit"}""";
        await rig.Engine.HandleAsync(new JacobCommand.Blocked(rig.MathsId));
        var (subject, notion, note) = Assert.Single(rig.Notions);
        Assert.Equal("Maths", subject);
        Assert.Equal("dérivée d'un produit", notion);
        Assert.Contains("Bloqué sur", note);
        Assert.True(rig.Store.Get(rig.MathsId).BlockedSent);
        Assert.Contains(rig.Store.Get(rig.MathsId).Journal, j => j.Kind == "blocked");
        await rig.Engine.HandleAsync(new JacobCommand.Blocked(rig.MathsId));
        Assert.Single(rig.Notions); // pas deux fois

        // L'IA est absente : le titre du devoir sert de notion, elle est quand même ajoutée.
        rig.Assistant.Current = rig.Assistant.Current with { Ready = false };
        await rig.Engine.HandleAsync(new JacobCommand.Blocked(rig.PhysiqueId));
        Assert.StartsWith("Rédiger le compte rendu du TP", rig.Notions[1].Notion);

        // Le serveur refuse : rien n'est marqué envoyé, l'élève le sait.
        rig.NotionProblem = "serveur Nemo injoignable";
        var anglais = rig.Engine.View().Entries.First(e => e.Item.Subject == "Anglais").Item.Id;
        await rig.Engine.HandleAsync(new JacobCommand.Blocked(anglais));
        Assert.False(rig.Store.Get(anglais).BlockedSent);
        Assert.Contains("injoignable", rig.Engine.ChatOf(anglais).Last().Text);
    }

    [Fact]
    public async Task L_arret_coupe_la_reponse_en_cours()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        await rig.Engine.HandleAsync(new JacobCommand.Select(rig.MathsId));
        rig.Assistant.OnAsk = async (ask, report, ct) => { report(new AgentText("début…")); await Task.Delay(Timeout.Infinite, ct); };
        var chat = rig.Engine.HandleAsync(new JacobCommand.Chat(rig.MathsId, "Aide-moi"));
        await rig.WaitAsync(() => rig.Engine.ChatBusy);
        await rig.Engine.HandleAsync(new JacobCommand.Stop());
        await chat;
        Assert.False(rig.Engine.ChatBusy);
        Assert.Contains("Réponse arrêtée", rig.Engine.ChatOf(rig.MathsId).Last().Text);
    }

    [Fact]
    public async Task Le_deplacement_a_la_main_reordonne_le_groupe_et_survit_au_redemarrage()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        var week = () => rig.Engine.View().Entries.Where(e => e.Group == HomeworkGroup.Week).Select(e => e.Item.Subject).ToList();
        Assert.Equal(["Anglais", "Physique-Chimie"], week());
        var anglais = rig.Engine.View().Entries.First(e => e.Item.Subject == "Anglais").Item.Id;
        await rig.Engine.HandleAsync(new JacobCommand.Move(anglais, 1));
        Assert.Equal(["Physique-Chimie", "Anglais"], week());
        await rig.Engine.HandleAsync(new JacobCommand.Move(anglais, 1)); // déjà le dernier
        Assert.Equal(["Physique-Chimie", "Anglais"], week());
        var after = rig.Restart();
        Assert.Equal(["Physique-Chimie", "Anglais"], after.View().Entries.Where(e => e.Group == HomeworkGroup.Week).Select(e => e.Item.Subject));
    }

    [Fact]
    public async Task Une_commande_inconnue_ou_sur_un_devoir_inexistant_ne_casse_rien()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        await rig.Engine.HandleAsync(new JacobCommand.SetStatus("n'existe-pas", HomeworkStatus.Done));
        await rig.Engine.HandleAsync(new JacobCommand.Chat("n'existe-pas", "x"));
        await rig.Engine.HandleAsync(new JacobCommand.Review("n'existe-pas"));
        Assert.Empty(rig.Assistant.Asks);
        Assert.Empty(rig.Assistant.Reviews);
        Assert.Null(rig.Store.Find("n'existe-pas"));
    }
}

public class JacobBridgeTests
{
    private static JacobCommand? Parse(string json) => JacobBridge.Parse(json);

    [Fact]
    public void Seuls_les_messages_versionnes_de_la_liste_blanche_passent()
    {
        Assert.IsType<JacobCommand.Ready>(Parse("""{"v":1,"type":"ready"}"""));
        Assert.Null(Parse("""{"type":"ready"}"""));               // sans version
        Assert.Null(Parse("""{"v":2,"type":"ready"}"""));         // autre version
        Assert.Null(Parse("""{"v":"1","type":"ready"}"""));
        Assert.Null(Parse("""{"v":1,"type":"controle_pc"}"""));   // type inconnu
        Assert.Null(Parse("""{"v":1,"type":"exec","cmd":"del *"}"""));
        Assert.Null(Parse("pas du json"));
        Assert.Null(Parse(""));
        Assert.Null(Parse("[1]"));
    }

    [Fact]
    public void Chaque_champ_est_borne()
    {
        var chat = Assert.IsType<JacobCommand.Chat>(Parse("""{"v":1,"type":"chat","id":"m1","text":"  Aide-moi  "}"""));
        Assert.Equal("Aide-moi", chat.Text);
        Assert.Equal(JacobBridge.MaxChatChars, Assert.IsType<JacobCommand.Chat>(Parse("{\"v\":1,\"type\":\"chat\",\"id\":\"m1\",\"text\":\"" + new string('x', 5000) + "\"}")).Text.Length);
        Assert.Null(Parse("""{"v":1,"type":"chat","id":"m1","text":"   "}"""));          // vide
        Assert.Null(Parse("""{"v":1,"type":"chat","text":"sans id"}"""));
        Assert.Null(Parse("{\"v\":1,\"type\":\"select\",\"id\":\"" + new string('a', 300) + "\"}"));
        Assert.Null(Parse("{\"v\":1,\"type\":\"select\",\"id\":\"a\\u0007b\"}"));            // caractère de contrôle
        Assert.Null(Parse("""{"v":1,"type":"ladder","id":"m1","level":4}"""));
        Assert.Null(Parse("""{"v":1,"type":"ladder","id":"m1","level":-1}"""));
        Assert.Equal(3, Assert.IsType<JacobCommand.Ladder>(Parse("""{"v":1,"type":"ladder","id":"m1","level":3}""")).Level);
        Assert.Null(Parse("""{"v":1,"type":"stepToggle","id":"m1","index":99}"""));
        Assert.Null(Parse("""{"v":1,"type":"stepAdd","id":"m1","label":"ab","minutes":5}""")); // trop court
        Assert.Equal(90, Assert.IsType<JacobCommand.StepAdd>(Parse("""{"v":1,"type":"stepAdd","id":"m1","label":"Relire","minutes":9000}""")).Minutes);
        Assert.Null(Parse("""{"v":1,"type":"focus","id":"m1","seconds":0}"""));
        Assert.Null(Parse("""{"v":1,"type":"focus","id":"m1","seconds":99999}"""));
        Assert.Null(Parse("""{"v":1,"type":"move","id":"m1","dir":0}"""));
        Assert.Null(Parse("""{"v":1,"type":"move","id":"m1","dir":5}"""));
        Assert.Equal(-1, Assert.IsType<JacobCommand.Move>(Parse("""{"v":1,"type":"move","id":"m1","dir":-1}""")).Direction);
        Assert.Null(Parse("""{"v":1,"type":"layout","mode":"plein-ecran"}"""));
        Assert.Equal("atelier", Assert.IsType<JacobCommand.SetLayout>(Parse("""{"v":1,"type":"layout","mode":"atelier"}""")).Mode);
        Assert.Null(Parse("""{"v":1,"type":"status","id":"m1","status":"deleted"}"""));
        Assert.Equal(HomeworkStatus.Postponed, Assert.IsType<JacobCommand.SetStatus>(Parse("""{"v":1,"type":"status","id":"m1","status":"postponed"}""")).Status);
        Assert.Null(Parse("{\"v\":1,\"type\":\"chat\",\"id\":\"m\",\"text\":\"" + new string('x', 9000) + "\"}")); // message entier trop gros
    }

    [Fact]
    public void Les_droits_ne_se_changent_que_par_leurs_noms_connus_et_les_liens_sont_http_seulement()
    {
        Assert.IsType<JacobCommand.Right>(Parse("""{"v":1,"type":"right","key":"screen","value":true}"""));
        Assert.Null(Parse("""{"v":1,"type":"right","key":"control","value":true}"""));
        Assert.IsType<JacobCommand.Right>(Parse("""{"v":1,"type":"right","key":"edit","value":true}"""));
        Assert.Null(Parse("""{"v":1,"type":"right","value":true}"""));
        Assert.IsType<JacobCommand.Link>(Parse("""{"v":1,"type":"link","url":"https://example.org/x"}"""));
        Assert.True(JacobBridge.IsSafeLink("https://example.org"));
        Assert.False(JacobBridge.IsSafeLink("file:///C:/Windows/system32/calc.exe"));
        Assert.False(JacobBridge.IsSafeLink("javascript:alert(1)"));
        Assert.False(JacobBridge.IsSafeLink("ms-settings:"));
        Assert.False(JacobBridge.IsSafeLink(null));
    }

    [Fact]
    public void Aucune_commande_de_la_page_ne_peut_ecrire_un_fichier_ni_piloter_le_PC()
    {
        var names = typeof(JacobCommand).GetNestedTypes().Select(t => t.Name.ToLowerInvariant()).ToList();
        Assert.DoesNotContain(names, n => n.Contains("control") || n.Contains("edit") || n.Contains("write") || n.Contains("file") || n.Contains("exec") || n.Contains("run"));
    }

    [Fact]
    public void Les_reglages_de_Jacob_sont_ramenes_dans_des_valeurs_sures()
    {
        var parsed = JacobPrefs.Parse("""{"shortcut":"n'importe quoi","assistant":"gemini-site","defaultLayout":"plein","focusMinutes":9999,"memory":{"k":{"mode":"cinema"},"ok":{"mode":"moitie","widthDip":50}}}""");
        Assert.Equal("Ctrl+Alt+J", parsed.Shortcut);
        Assert.Equal("auto", parsed.Assistant);      // un identifiant inconnu revient à l'automatique
        Assert.Equal("claude-site", JacobPrefs.Parse("""{"assistant":"claude-site"}""").Assistant);
        Assert.Equal("chatgpt-site", JacobPrefs.Parse("""{"assistant":"chatgpt-site"}""").Assistant);
        Assert.Equal("auto", parsed.DefaultLayout);
        Assert.Equal(30, parsed.FocusMinutes);
        Assert.Equal(["ok"], parsed.Memory.Keys);
        Assert.Null(parsed.Memory["ok"].WidthDip);
        Assert.True(parsed.AutoReview);
        Assert.False(parsed.Rights.Screen);          // décoché par défaut
        Assert.False(parsed.Rights.OpenFile);
        Assert.False(parsed.Rights.Folder);
        Assert.False(parsed.Rights.Clipboard);
        Assert.False(parsed.Rights.WordComments);
        Assert.True(parsed.Rights.Courses);
        Assert.Equal(JacobPrefs.Default, JacobPrefs.Parse("pas du json"));
        Assert.Equal("", JacobPrefs.Parse("""{"shortcut":""}""").Shortcut);
        var roundTrip = JacobPrefs.Parse(new JacobPrefs { Assistant = "openai", DefaultLayout = "atelier", Rights = new JacobRights(Screen: true) }.Serialize());
        Assert.Equal("openai", roundTrip.Assistant);
        Assert.Equal(NemoPc.Core.Layout.PanelMode.Workshop, roundTrip.DefaultMode);
        Assert.True(roundTrip.Rights.Screen);
    }
}
