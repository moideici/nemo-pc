using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using NemoPc.Core.Ai;
using NemoPc.Core.Homework;
using NemoPc.Core.Homework.Bridge;

namespace NemoPc.Tests;

/// <summary>Le pont MCP vers les sites de Claude et de ChatGPT : protocole, exécution filtrée sur le PC, relecture et plan remis par le site, connexion sortante.</summary>
public class JacobSiteBridgeTests
{
    private static JsonElement Args(string json) => JsonDocument.Parse(json).RootElement.Clone();
    private static HomeworkItem Maths() => HomeworkParser.Parse(HomeworkSamples.List()).Items[0];

    // ------------------------------------------------------------------ protocole

    [Fact]
    public void Seuls_les_appels_versionnes_d_outils_connus_sont_lus()
    {
        var call = PcBridgeProtocol.Parse("""{"v":1,"type":"call","id":"abc","tool":"dossier","args":{"action":"lister"},"assistant":"chatgpt"}""")!;
        Assert.Equal(("abc", "dossier", "chatgpt"), (call.Id, call.Tool, call.Assistant));
        Assert.Null(PcBridgeProtocol.Parse("""{"v":1,"type":"call","id":"a","tool":"etat","assistant":"autre"}""")!.Assistant);
        foreach (var bad in new[] { "", "ping", "pong", "[]", """{"v":2,"type":"call","id":"a","tool":"etat"}""", """{"v":1,"type":"call","id":"a","tool":"controle_pc"}""",
                     """{"v":1,"type":"call","id":"a","tool":"controle_pc"}""", """{"v":1,"type":"state","id":"a","tool":"etat"}""", """{"v":1,"type":"call","tool":"etat"}""", new string('x', 100_000) })
            Assert.Null(PcBridgeProtocol.Parse(bad));
        Assert.Contains("modifier_fichier", PcBridgeProtocol.Tools);
        Assert.DoesNotContain(PcBridgeProtocol.Tools, t => t.Contains("controle") || t.Contains("ecrire") || t.Contains("web"));
    }

    [Fact]
    public void La_reponse_est_bornee_et_l_adresse_du_pont_suit_celle_du_serveur()
    {
        var reply = Args(PcBridgeProtocol.Reply("i", new BridgeResult(true, new string('a', 90_000), new ImagePart("image/jpeg", new string('A', PcBridgeProtocol.MaxImageChars + 4)))));
        Assert.True(reply.GetProperty("text").GetString()!.Length <= PcBridgeProtocol.MaxTextChars);
        Assert.False(reply.TryGetProperty("image", out _));
        Assert.Equal("wss://nemo.moideici.tech/api/pc/bridge", PcBridgeProtocol.BridgeUri("https://nemo.moideici.tech/").ToString());
        Assert.Equal("ws://127.0.0.1:8787/api/pc/bridge", PcBridgeProtocol.BridgeUri("http://127.0.0.1:8787").ToString());
    }

    [Fact]
    public void Les_outils_du_pont_ne_sont_jamais_donnes_a_un_modele_appele_par_l_app()
    {
        foreach (var name in new[] { "pc_etat", "pc_voir_ecran", "pc_dossier", "devoirs_relecture_publier", "devoirs_plan_publier" }) Assert.True(PcBridgeProtocol.IsBridgeMcpTool(name), name);
        foreach (var name in new[] { "list_homework", "devoirs_pistes_revision", "publish_session", "read_course" }) Assert.False(PcBridgeProtocol.IsBridgeMcpTool(name), name);
        Assert.Contains("PcBridgeProtocol.IsBridgeMcpTool", File.ReadAllText(Path.Combine(TestPaths.RepoRoot(), "src", "NemoPc", "AiRuntime.cs")));
    }

    [Fact]
    public void Le_depot_de_Jacob_ne_clique_aucune_autorisation_et_la_fenetre_du_site_est_exclue_des_captures()
    {
        var window = File.ReadAllText(Path.Combine(TestPaths.RepoRoot(), "src", "NemoPc", "Jacob", "JacobSiteWindow.cs"));
        Assert.Contains("autoAllow: false", window);
        Assert.Contains("SetWindowDisplayAffinity", window);
        Assert.Contains("locked: false", window);
        var script = File.ReadAllText(Path.Combine(TestPaths.RepoRoot(), "src", "NemoPc", "ClaudeBuildPrompt.cs"));
        Assert.Contains("var allow = autoAllow ? AutoAllowScript : \"\";", script);
        Assert.Contains("var autoMode = autoAllow ? ModelPicker.AutoModeScript", script);
    }

    // ------------------------------------------------------------------ exécution sur le PC

    private sealed class Rig : IDisposable
    {
        private sealed class Approver : IPhibyApprover
        {
            public Task<bool> ApproveAsync(FileEditRequest request, CancellationToken ct) => Task.FromResult(true);
        }
        public readonly FakeJacobEnv Env = new();
        public JacobRights Rights = new();
        public bool Locked;
        public string Folder = "";
        public readonly SiteExchange Exchange = new(() => HomeworkSamples.Now);
        public readonly List<string> Seen = [];
        public ImagePart? Shrunk = new("image/jpeg", "QUJD");
        public readonly PcBridgeExecutor Executor;

        public Rig() => Executor = new PcBridgeExecutor(() => Rights, () => Locked, permissions => new PhibyTools(permissions, () => Folder, Env, approver: new Approver()), Exchange,
            rights => new { droitCours = rights.Courses }, _ => Shrunk, (who, what) => Seen.Add(who + " " + what));

        public Task<BridgeResult> Call(string tool, string args = "{}", string? assistant = "claude") => Executor.ExecuteAsync(new BridgeCall("1", tool, Args(args), assistant), CancellationToken.None);
        public void Dispose() { }
    }

    [Fact]
    public async Task L_ecriture_site_est_bloquee_sans_droit_et_approuvee_avant_modification()
    {
        var root = Directory.CreateTempSubdirectory("nemo-pont-edit-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "notes.md"), "Avant. Après.");
            using var rig = new Rig { Folder = root };
            Assert.Contains("Modifier mes fichiers texte", (await rig.Call("modifier_fichier", """{"chemin":"notes.md","remplacer":"Avant.","par":"Corrigé."}""")).Text);
            rig.Rights = new JacobRights(Edit: true);
            var result = await rig.Call("modifier_fichier", """{"chemin":"notes.md","remplacer":"Avant.","par":"Corrigé."}""");
            Assert.True(result.Ok, result.Text);
            Assert.Equal("Corrigé. Après.", File.ReadAllText(Path.Combine(root, "notes.md")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Sans_droit_coche_rien_n_est_lu_et_le_refus_dit_quelle_case()
    {
        using var rig = new Rig();
        foreach (var (tool, box) in new[] { ("voir_ecran", "Écran"), ("fenetre_active", "Écran"), ("presse_papiers", "Presse-papiers"), ("fichier_ouvert", "Fichier ouvert"), ("dossier", "Dossier de cours") })
        {
            var result = await rig.Call(tool, """{"action":"lister"}""");
            Assert.False(result.Ok);
            Assert.Contains($"« {box} » dans Jacob", result.Text);
        }
        Assert.Equal((0, 0, 0), (rig.Env.Captures, rig.Env.ClipboardCalls, rig.Env.OpenDocumentCalls));
        Assert.Empty(rig.Seen);
    }

    [Fact]
    public async Task Pendant_un_verrou_tout_est_refuse_meme_l_etat_et_la_publication()
    {
        using var rig = new Rig { Locked = true, Rights = new JacobRights(true, true, true, true) };
        foreach (var tool in PcBridgeProtocol.Tools)
        {
            var result = await rig.Call(tool);
            Assert.False(result.Ok, tool);
            Assert.Contains("verrouillée", result.Text);
        }
        Assert.Equal(0, rig.Env.Captures);
    }

    [Fact]
    public async Task La_capture_est_reduite_signalee_et_refusee_sur_une_fenetre_sensible()
    {
        using var rig = new Rig { Rights = new JacobRights(Screen: true) };
        var shot = await rig.Call("voir_ecran");
        Assert.True(shot.Ok);
        Assert.Equal("image/jpeg", shot.Image!.MimeType);
        Assert.Equal(["Claude a regardé ton écran"], rig.Seen);

        rig.Env.Title = "Bitwarden - coffre";
        var refused = await rig.Call("voir_ecran", assistant: "chatgpt");
        Assert.False(refused.Ok);
        Assert.Contains("sensible", refused.Text);
        Assert.Equal(1, rig.Env.Captures);

        rig.Env.Title = "Devoir - Word";
        rig.Shrunk = null;
        Assert.Contains("trop lourde", (await rig.Call("voir_ecran")).Text);
    }

    [Fact]
    public async Task Le_dossier_reste_borne_et_le_site_ne_choisit_ni_source_ni_mode_brut()
    {
        var root = Directory.CreateTempSubdirectory("nemo-pont-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "cours.md"), "Énergie cinétique : Ec = 1/2 m v²");
            using var rig = new Rig { Rights = new JacobRights(Folder: true), Folder = root };
            Assert.Contains("cours.md", (await rig.Call("dossier", """{"action":"lister"}""")).Text);
            Assert.Contains("Ec = 1/2", (await rig.Call("dossier", """{"action":"lire","chemin":"cours.md","source":"supplementaire","brut":true}""")).Text);
            Assert.False((await rig.Call("dossier", """{"action":"lire","chemin":"..\\..\\Windows\\win.ini"}""")).Ok);
            Assert.False((await rig.Call("dossier", """{"action":"effacer","chemin":"cours.md"}""")).Ok);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Un_pdf_ouvert_n_est_pas_transmis()
    {
        var path = Path.Combine(Path.GetTempPath(), "nemo-pont-" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes("%PDF-1.4"));
        try
        {
            using var rig = new Rig { Rights = new JacobRights(OpenFile: true) };
            rig.Env.Document = new OpenDocument("devoir.pdf", path, "Lecteur PDF");
            var result = await rig.Call("fichier_ouvert");
            Assert.False(result.Ok);
            Assert.Contains("PDF", result.Text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ------------------------------------------------------------------ relecture et plan remis par le site

    [Fact]
    public async Task La_relecture_publiee_passe_le_meme_filtre_que_la_native_et_une_seule_fois()
    {
        using var rig = new Rig { Rights = new JacobRights(OpenFile: true) };
        var (id, done) = rig.Exchange.OpenReview(Maths(), rig.Rights, "Claude (site)");
        var empty = await rig.Call("relecture_publier", $$"""{"demande":"{{id}}","remarks":[{"kind":"fix","why":"sans lieu"}]}""");
        Assert.False(empty.Ok);
        Assert.Contains("republie", empty.Text);
        Assert.False(done.IsCompleted);

        rig.Exchange.MarkRead("fichier", "Devoir.docx");
        var long_ = "« " + new string('a', 90) + " »";
        var ok = await rig.Call("relecture_publier", $$"""{"demande":"{{id}}","remarks":[{"kind":"fix","where":"conclusion","why":"l'unité manque","hint":"{{long_}}","correction":"texte refait"}]}""");
        Assert.True(ok.Ok, ok.Text);
        var result = await done;
        Assert.Equal("Claude (site)", result.Provider);
        Assert.Equal("«…»", result.Remarks[0].Hint); // la phrase réécrite entre guillemets est coupée
        Assert.Equal("read", result.Sources.Single(s => s.Key == "fichier").State);
        Assert.Equal("denied", result.Sources.Single(s => s.Key == "ecran").State);

        Assert.False((await rig.Call("relecture_publier", $$"""{"demande":"{{id}}","remarks":[]}""")).Ok);
        Assert.False((await rig.Call("relecture_publier", """{"demande":"r-inconnu","remarks":[]}""")).Ok);
    }

    private sealed class FakeSiteWindow : IJacobSiteWindow
    {
        public readonly List<(string Key, string Prompt)> Sent = [];
        public Action<string>? OnDeposit;
        private string? _key;
        public bool HasConversation(string key) => _key == key;
        public Task DepositAsync(string key, string prompt, CancellationToken ct)
        {
            _key = key;
            Sent.Add((key, prompt));
            OnDeposit?.Invoke(prompt);
            return Task.CompletedTask;
        }

        public SiteAnswer Answer = new("Voici un **indice**.", null);
        public readonly List<(string Key, bool WantReply)> Followed = [];
        public int Watching;
        public async Task<SiteAnswer> FollowAsync(string key, bool wantReply, CancellationToken ct)
        {
            Followed.Add((key, wantReply));
            if (wantReply) return Answer;
            Watching++;
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally { Watching--; }
            return new SiteAnswer(null, null);
        }
    }

    private static string DemandeIn(string prompt) => System.Text.RegularExpressions.Regex.Match(prompt, "demande=\"([rp]-[0-9a-f]{8})\"").Groups[1].Value;

    private static SiteJacobAssistant Assistant(FakeSiteWindow window, SiteExchange exchange, bool ready = true, HomeworkItem? planItem = null, TimeSpan? timeout = null) =>
        new(JacobSites.Claude, () => (ready, ready ? null : "Ton serveur Nemo n'a pas encore le pont (mise à jour du serveur en attente)."), window, exchange,
            () => new JacobRights(OpenFile: true, Courses: true), () => false, _ => planItem, () => HomeworkSamples.Now, timeout, timeout);

    [Fact]
    public async Task La_conversation_part_sur_le_site_avec_la_consigne_et_les_noms_des_outils_du_pont()
    {
        var window = new FakeSiteWindow();
        var assistant = Assistant(window, new SiteExchange());
        var item = Maths();
        var text = new StringBuilder();
        await assistant.AskAsync(new JacobAsk(item.Id, item, "Un indice ?", "Léa"), e => { if (e is AgentText t) text.Append(t.Text); }, CancellationToken.None);
        await assistant.AskAsync(new JacobAsk(item.Id, item, "Et après ?", "Léa"), _ => { }, CancellationToken.None);
        var first = window.Sent[0].Prompt;
        Assert.Contains("tu ne le fais JAMAIS à sa place", first);
        Assert.Contains("pc_fichier_ouvert", first);
        Assert.DoesNotContain("lire_fichier_ouvert", first);
        Assert.DoesNotContain("capture_ecran", first);
        Assert.Contains(JacobData.Open, first);
        Assert.EndsWith("MON MESSAGE : Un indice ?", first);
        Assert.Equal("[Jacob · correction interdite tant qu'il n'a pas fait de vrai essai] Et après ?", window.Sent[1].Prompt);
        Assert.Equal("[Jacob] Et après ?", SiteJacobPrompt.FollowUp(new JacobAsk("t", item, "Et après ?", null, CorrectionUnlocked: true)));
        Assert.Equal("Voici un **indice**.", text.ToString()); // la réponse du site arrive dans Jacob
        Assert.All(window.Followed, f => Assert.True(f.WantReply));
        window.Answer = new SiteAnswer(null, SiteNeed.Unreadable);
        text.Clear();
        await assistant.AskAsync(new JacobAsk(item.Id, item, "?", null), e => { if (e is AgentText t) text.Append(t.Text); }, CancellationToken.None);
        Assert.Contains("J'ai ouvert sa fenêtre", text.ToString());
    }

    [Fact]
    public async Task Sans_pont_ouvert_rien_n_est_depose()
    {
        var window = new FakeSiteWindow();
        var assistant = Assistant(window, new SiteExchange(), ready: false);
        var item = Maths();
        await Assert.ThrowsAsync<LlmException>(() => assistant.AskAsync(new JacobAsk(item.Id, item, "?", null), _ => { }, CancellationToken.None));
        var review = await assistant.ReviewAsync(new ReviewRequest(item, new JacobRights(OpenFile: true), null), null, CancellationToken.None);
        Assert.Contains("pas encore le pont", review.Notice);
        Assert.Empty(window.Sent);
        Assert.False(assistant.Status().Ready);
        Assert.Equal(AssistantKind.Site, assistant.Status().Kind);
    }

    [Fact]
    public async Task La_relecture_attend_la_publication_du_site()
    {
        var exchange = new SiteExchange(() => HomeworkSamples.Now);
        var window = new FakeSiteWindow();
        window.OnDeposit = prompt => _ = Task.Run(() => exchange.PublishReview(Args($$"""{"demande":"{{DemandeIn(prompt)}}","remarks":[{"kind":"imp","where":"intro","why":"phrase longue"}]}""")));
        var outcome = await Assistant(window, exchange).ReviewAsync(new ReviewRequest(Maths(), new JacobRights(OpenFile: true), "Léa"), null, CancellationToken.None);
        Assert.True(outcome.Ok, outcome.Notice);
        Assert.Equal("Claude (site)", outcome.ProviderLabel);
        Assert.Contains("devoirs_relecture_publier", window.Sent[0].Prompt);
        Assert.Contains("pc_fichier_ouvert", window.Sent[0].Prompt);
        Assert.DoesNotContain("réponds UNIQUEMENT par un objet JSON", window.Sent[0].Prompt);
        Assert.False(exchange.Any);
        Assert.False(Assert.Single(window.Followed).WantReply);
        Assert.Equal(0, window.Watching);
    }

    [Fact]
    public async Task Une_relecture_jamais_remise_finit_par_un_message_clair_et_sans_droit_rien_ne_part()
    {
        var exchange = new SiteExchange();
        var window = new FakeSiteWindow();
        var assistant = Assistant(window, exchange, timeout: TimeSpan.FromMilliseconds(40));
        var outcome = await assistant.ReviewAsync(new ReviewRequest(Maths(), new JacobRights(Screen: true), null), null, CancellationToken.None);
        Assert.False(outcome.Ok);
        Assert.Contains("n'a pas remis la relecture", outcome.Notice);
        Assert.False(exchange.Any);
        var nothing = await assistant.ReviewAsync(new ReviewRequest(Maths(), new JacobRights(), null), null, CancellationToken.None);
        Assert.Contains("rien à relire", nothing.Notice);
        Assert.Single(window.Sent);
    }

    [Fact]
    public async Task Le_plan_revient_par_le_pont_et_la_notion_se_passe_du_site()
    {
        var exchange = new SiteExchange();
        var window = new FakeSiteWindow();
        window.OnDeposit = prompt => _ = Task.Run(() => exchange.PublishPlan(Args($$"""{"demande":"{{DemandeIn(prompt)}}","steps":[{"label":"Lire l'énoncé","minutes":5},{"label":"Faire le calcul","minutes":15}]}""")));
        var item = Maths();
        var assistant = Assistant(window, exchange, planItem: item);
        var reply = await assistant.CompleteAsync(JacobPlan.PlanSystem, JacobPlan.PlanQuestion(item, []), CancellationToken.None);
        Assert.Equal(2, JacobPlan.ParseSteps(reply)!.Count);
        Assert.Contains("devoirs_plan_publier", window.Sent[0].Prompt);
        Assert.DoesNotContain("Réponds UNIQUEMENT par un objet JSON", window.Sent[0].Prompt);
        await Assert.ThrowsAsync<LlmException>(() => assistant.CompleteAsync(JacobPlan.NotionSystem, JacobPlan.NotionQuestion(item), CancellationToken.None));
    }

    [Fact]
    public async Task L_etat_pour_le_site_suit_le_droit_cours_Nemo_et_les_lectures_vont_au_journal()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        await rig.Engine.HandleAsync(new JacobCommand.Select(rig.MathsId));
        var closed = JsonSerializer.Serialize(rig.Engine.BridgeState(new JacobRights(Courses: false)), JacobStateBuilder.Json);
        Assert.DoesNotContain("devoirOuvert", closed);
        var open = JsonSerializer.Serialize(rig.Engine.BridgeState(new JacobRights()), JacobStateBuilder.Json);
        Assert.Contains("devoirOuvert", open);
        Assert.Contains(HomeworkParser.Parse(HomeworkSamples.List()).Items[0].Subject, open);
        rig.Engine.BridgeActivity("ChatGPT", "a lu ton fichier ouvert");
        Assert.Contains(rig.Store.Get(rig.MathsId).Journal, j => j.Kind == "bridge" && j.Text == "ChatGPT a lu ton fichier ouvert");
        Assert.Contains(rig.Engine.ChatOf(rig.MathsId), m => m.Tag == "Pont");
        var question = JacobPlan.PlanQuestion(HomeworkParser.Parse(HomeworkSamples.List()).Items[0], []);
        Assert.Equal(rig.MathsId, rig.Engine.ItemOfPlanQuestion(question)!.Id);
    }

    // ------------------------------------------------------------------ la page cachée du site : quand la montrer, quand la réponse est finie

    private sealed class Stage : ISiteStage
    {
        public readonly List<string> Events = [];
        public void Reveal(SiteNeed why) => Events.Add("montrer " + why);
        public void Conceal() => Events.Add("cacher");
    }

    private static SitePageState Seen(string reply = "", bool busy = false, bool permission = false, bool login = false, bool composer = true, int users = 1, int assistants = 1) =>
        new(composer, users, assistants, reply, busy, permission, login);

    private static readonly SitePageState Before = new(true, 0, 0, "", false, false, false);

    /// <summary>Fait défiler des états de page, un par tour (le dernier se répète), avec une horloge virtuelle.</summary>
    private static async Task<(SiteAnswer? Answer, Stage Stage, TimeSpan Elapsed)> Follow(bool wantReply, int maxTurns, params SitePageState?[] pages)
    {
        var stage = new Stage();
        var clock = TimeSpan.Zero;
        var turn = 0;
        using var cts = new CancellationTokenSource();
        try
        {
            var answer = await SiteFollower.RunAsync(_ => Task.FromResult(pages[Math.Min(turn, pages.Length - 1)]), Before, wantReply, stage, () => clock,
                (span, _) =>
                {
                    clock += span;
                    if (++turn > maxTurns) cts.Cancel();
                    cts.Token.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }, cts.Token);
            return (answer, stage, clock);
        }
        catch (OperationCanceledException)
        {
            return (null, stage, clock);
        }
    }

    [Fact]
    public async Task La_reponse_est_rendue_quand_le_site_a_fini_et_que_le_texte_ne_bouge_plus_sans_jamais_montrer_la_fenetre()
    {
        var (answer, stage, elapsed) = await Follow(true, 200, Seen("", busy: true), Seen("Un", busy: true), Seen("Un indice", busy: true), Seen("Un indice complet", busy: true), Seen("Un indice complet."));
        Assert.Equal("Un indice complet.", answer!.Reply);
        Assert.Empty(stage.Events);
        Assert.True(elapsed >= SiteFollower.Stable);
        var (waiting, _, _) = await Follow(true, 60, Seen("texte figé mais le site travaille encore", busy: true));
        Assert.Null(waiting);
    }

    [Fact]
    public async Task Une_autorisation_montre_la_fenetre_puis_la_recache_et_l_attente_de_l_eleve_ne_compte_pas()
    {
        var pages = Enumerable.Repeat<SitePageState?>(Seen(busy: true), 2).Concat(Enumerable.Repeat<SitePageState?>(Seen(permission: true), 700)).Append(Seen("Voilà.")).ToArray();
        var (answer, stage, elapsed) = await Follow(true, 800, pages);
        Assert.Equal("Voilà.", answer!.Reply);
        Assert.Equal(["montrer Permission", "cacher"], stage.Events);
        Assert.True(elapsed > SiteFollower.GiveUpAfter); // 8 minutes à attendre l'élève, sans abandon
    }

    [Fact]
    public async Task Sans_connexion_la_fenetre_se_montre_et_une_reponse_illisible_aussi()
    {
        var (_, signIn, _) = await Follow(true, 60, Seen(composer: false, users: 0, assistants: 0));
        Assert.Equal(["montrer SignIn", "cacher"], signIn.Events); // l'annulation recache
        var (_, early, _) = await Follow(true, 20, Seen(composer: false, users: 0, assistants: 0));
        Assert.Empty(early.Events); // pas avant 20 secondes : la page charge peut-être encore

        var (unreadable, stage, elapsed) = await Follow(true, 400, Seen(""));
        Assert.Equal(SiteNeed.Unreadable, unreadable!.Problem);
        Assert.Null(unreadable.Reply);
        Assert.Equal(["montrer Unreadable"], stage.Events); // elle reste ouverte : la réponse est là-bas
        Assert.True(elapsed >= SiteFollower.UnreadableAfter);
    }

    [Fact]
    public async Task Pour_un_plan_ou_une_relecture_le_suivi_ne_rend_rien_et_ne_sert_qu_a_montrer_ce_qui_attend_l_eleve()
    {
        var (answer, stage, _) = await Follow(false, 300, Seen("un texte quelconque"), Seen(permission: true), Seen("fini"));
        Assert.Null(answer);
        Assert.Equal(["montrer Permission", "cacher"], stage.Events);
    }

    [Fact]
    public void La_sonde_lit_seulement_et_ses_reponses_illisibles_sont_ignorees()
    {
        var script = SiteProbe.Script(3);
        Assert.Contains("assistants.slice(3)", script);
        foreach (var banned in new[] { ".click(", "execCommand", "dispatchEvent", ".submit(", ".value =", "fetch(", "XMLHttpRequest" }) Assert.DoesNotContain(banned, script);
        Assert.Null(SitePageState.Parse("null"));
        Assert.Null(SitePageState.Parse("pas du json"));
        var state = SitePageState.Parse("""{"composer":true,"users":2,"assistants":1,"reply":"ok","busy":false,"permission":true,"login":false}""")!;
        Assert.Equal((true, 2, 1, "ok", true), (state.Composer, state.Users, state.Assistants, state.Reply, state.Permission));
        var window = File.ReadAllText(Path.Combine(TestPaths.RepoRoot(), "src", "NemoPc", "Jacob", "JacobSiteWindow.cs"));
        Assert.Contains("ShowInTaskbar = false", window);
        Assert.Contains("Left = Offscreen", window);
        Assert.DoesNotContain(".click(", window);
    }

    // ------------------------------------------------------------------ la connexion sortante, contre un vrai serveur WebSocket local

    private sealed class LocalBridgeServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        public readonly Uri Uri;
        public string? Authorization;

        public LocalBridgeServer()
        {
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();
            Uri = new Uri($"ws://127.0.0.1:{port}/api/pc/bridge");
        }

        public async Task<WebSocket> AcceptAsync()
        {
            var context = await _listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Authorization = context.Request.Headers["Authorization"];
            return (await context.AcceptWebSocketAsync(null)).WebSocket;
        }

        public async Task RefuseAsync(int status)
        {
            var context = await _listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
            context.Response.StatusCode = status;
            context.Response.Close();
        }

        public static async Task<string> ReadAsync(WebSocket socket)
        {
            var buffer = new byte[256 * 1024];
            var total = 0;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true)
            {
                var received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, total, buffer.Length - total), cts.Token);
                total += received.Count;
                if (received.EndOfMessage) return Encoding.UTF8.GetString(buffer, 0, total);
            }
        }

        public static Task SendAsync(WebSocket socket, string text) => socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(text)), WebSocketMessageType.Text, true, CancellationToken.None);

        public void Dispose() => _listener.Close();
    }

    private static async Task Until(Func<bool> condition)
    {
        var end = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < end, "condition jamais remplie");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Le_client_envoie_son_jeton_en_en_tete_dit_bonjour_repond_aux_demandes_et_reconnait_le_remplacement()
    {
        using var server = new LocalBridgeServer();
        using var client = new PcBridgeClient(ct => PcBridgeClient.ConnectAsync(server.Uri, "jeton-secret", ct),
            (call, _) => Task.FromResult(new BridgeResult(true, "reçu " + call.Tool)), () => PcBridgeProtocol.Hello(new JacobRights(Screen: true), false));
        var accept = server.AcceptAsync();
        client.Start();
        var socket = await accept;
        Assert.Equal("Bearer jeton-secret", server.Authorization);
        var hello = Args(await LocalBridgeServer.ReadAsync(socket));
        Assert.Equal("hello", hello.GetProperty("type").GetString());
        Assert.True(hello.GetProperty("rights").GetProperty("screen").GetBoolean());
        await Until(() => client.State == BridgeState.Connected);

        await LocalBridgeServer.SendAsync(socket, """{"v":1,"type":"call","id":"n'importe","tool":"controle_pc","args":{}}"""); // ignoré
        await LocalBridgeServer.SendAsync(socket, """{"v":1,"type":"call","id":"d1","tool":"fenetre_active","args":{},"assistant":"claude"}""");
        var reply = Args(await LocalBridgeServer.ReadAsync(socket));
        Assert.Equal(("d1", "reçu fenetre_active"), (reply.GetProperty("id").GetString(), reply.GetProperty("text").GetString()));

        await socket.CloseOutputAsync((WebSocketCloseStatus)PcBridgeClient.ReplacedCloseCode, "remplace", CancellationToken.None);
        await Until(() => client.State == BridgeState.Replaced);
        await client.Completion.WaitAsync(TimeSpan.FromSeconds(10)); // aucune reconnexion
        Assert.Contains("autre PC", client.Problem);
    }

    [Fact]
    public async Task Un_serveur_sans_le_pont_est_dit_clairement_sans_insister()
    {
        using var server = new LocalBridgeServer();
        using var client = new PcBridgeClient(ct => PcBridgeClient.ConnectAsync(server.Uri, "t", ct), (_, _) => Task.FromResult(new BridgeResult(true, "")), () => "{}");
        var refuse = server.RefuseAsync(404);
        client.Start();
        await refuse;
        await client.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(BridgeState.Refused, client.State);
        Assert.Contains("pas encore le pont", client.Problem);
    }

    [Fact]
    public async Task Une_coupure_fait_une_nouvelle_connexion_et_l_arret_ferme_tout()
    {
        using var server = new LocalBridgeServer();
        using var client = new PcBridgeClient(ct => PcBridgeClient.ConnectAsync(server.Uri, "t", ct), (_, _) => Task.FromResult(new BridgeResult(true, "")),
            () => PcBridgeProtocol.Hello(new JacobRights(), false), delay: (_, _) => Task.CompletedTask);
        var first = server.AcceptAsync();
        client.Start();
        var socket = await first;
        await LocalBridgeServer.ReadAsync(socket);
        var second = server.AcceptAsync();
        socket.Abort();
        var again = await second;
        Assert.Equal("hello", Args(await LocalBridgeServer.ReadAsync(again)).GetProperty("type").GetString());
        client.Stop();
        await client.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(BridgeState.Off, client.State);
    }
}
