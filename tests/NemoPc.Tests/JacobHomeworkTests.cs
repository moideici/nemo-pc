using System.Text.Json;
using NemoPc.Core.Ai;
using NemoPc.Core.Homework;

namespace NemoPc.Tests;

/// <summary>Un dossier temporaire par test (statuts persistés sur un vrai fichier, jamais dans les données de l'élève).</summary>
internal sealed class TempFile : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "nemo-jacob-tests-" + Guid.NewGuid().ToString("N"));
    public TempFile() => Directory.CreateDirectory(Dir);
    public string Path_(string name = "jacob-devoirs.json") => Path.Combine(Dir, name);
    public void Dispose() { try { Directory.Delete(Dir, true); } catch (IOException) { } }
}

/// <summary>Un faux serveur Nemo : répond à list_homework avec ce qu'on lui donne, compte les lectures, peut tomber en panne.</summary>
internal sealed class FakeNemoHomework(string json) : IHomeworkSource
{
    public string Json { get; set; } = json;
    public Exception? Fail { get; set; }
    public int Reads { get; private set; }

    public Task<string> ReadHomeworkAsync(CancellationToken ct)
    {
        Reads++;
        return Fail is not null ? Task.FromException<string>(Fail) : Task.FromResult(Json);
    }
}

internal static class HomeworkSamples
{
    public static string List() => """
        {"homework":[
          {"date":"2026-11-26","matiere":"Maths","idDevoir":101,"given":"2026-11-20","done":false,"isTest":false,"submitOnline":false,"hasAttachment":true,
           "text":"Dérivées de produits et de quotients : exercices 12 et 14 page 87. Détailler les calculs.","attachments":[{"id":1,"name":"Fiche dérivées.pdf","sizeBytes":12000}],
           "sessionContent":{"text":"Cours sur les dérivées.","attachments":[]}},
          {"date":"2026-11-28","matiere":"Physique-Chimie","idDevoir":102,"given":"2026-11-21","done":false,"isTest":false,"submitOnline":true,"hasAttachment":false,
           "text":"Rédiger le compte rendu du TP : objectif, protocole, résultats, conclusion.","attachments":[],"sessionContent":null},
          {"date":"2026-11-27","matiere":"Anglais","idDevoir":103,"given":"2026-11-22","done":false,"isTest":true,"text":"Apprendre le vocabulaire.","attachments":["Vocabulaire.pdf"]},
          {"date":"2026-12-20","matiere":"Histoire-Géo","idDevoir":104,"done":false,"text":"Croquis 1830-1848."},
          {"date":"2026-11-25","matiere":"SVT","idDevoir":105,"done":true,"text":"Fiche sur les enzymes."},
          {"matiere":"Français","text":"Lire le chapitre 3, pour la prochaine fois."}
        ]}
        """;

    public static readonly DateOnly Today = new(2026, 11, 25);
    public static readonly DateTimeOffset Now = new(2026, 11, 25, 17, 42, 0, TimeSpan.Zero);
}

public class JacobHomeworkTests
{
    [Fact]
    public async Task Le_devoir_est_choisi_explicitement_et_ne_change_pas_a_l_actualisation()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        Assert.Null(rig.Engine.SelectedId);
        Assert.Equal(JsonValueKind.Null, EngineRig.StateJson(rig.Engine).GetProperty("selected").ValueKind);
        await rig.Engine.HandleAsync(new JacobCommand.Chat(rig.MathsId, "Aide-moi"));
        Assert.Empty(rig.Assistant.Asks);
        await rig.Engine.HandleAsync(new JacobCommand.Select(rig.PhysiqueId));
        await rig.Engine.HandleAsync(new JacobCommand.Select("inconnu"));
        rig.Clock = rig.Clock.AddMinutes(1);
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        Assert.Equal(rig.PhysiqueId, rig.Engine.SelectedId);
        await rig.Engine.HandleAsync(new JacobCommand.Chat(rig.MathsId, "Mauvais devoir"));
        Assert.Empty(rig.Assistant.Asks);
        rig.Nemo.Json = """{"homework":[]}""";
        rig.Clock = rig.Clock.AddMinutes(1);
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        Assert.Equal(JsonValueKind.Null, EngineRig.StateJson(rig.Engine).GetProperty("selected").ValueKind);
    }

    [Fact]
    public async Task Flux_arret_et_reprise_restent_lies_au_devoir_sans_fausse_demande_concurrente()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        await rig.Engine.HandleAsync(new JacobCommand.Select(rig.MathsId));
        var chunk = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Assistant.OnAsk = async (_, report, ct) =>
        {
            report(new AgentText("Première "));
            report(new AgentText("piste"));
            chunk.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };
        var running = rig.Engine.HandleAsync(new JacobCommand.Ladder(rig.MathsId, 0));
        await chunk.Task;
        Assert.Equal("Première piste", rig.Engine.ChatOf(rig.MathsId).Last().Text);
        Assert.Equal(rig.MathsId, EngineRig.StateJson(rig.Engine).GetProperty("busy").GetProperty("chatTaskId").GetString());
        await rig.Engine.HandleAsync(new JacobCommand.Select(rig.PhysiqueId));
        await rig.Engine.HandleAsync(new JacobCommand.Ladder(rig.PhysiqueId, 1));
        Assert.Equal(-1, rig.Store.Get(rig.PhysiqueId).Level);
        Assert.Empty(rig.Engine.ChatOf(rig.PhysiqueId));
        await rig.Engine.HandleAsync(new JacobCommand.Stop());
        await running;
        Assert.Contains("Réponse arrêtée", rig.Engine.ChatOf(rig.MathsId).Last().Text);
        rig.Assistant.OnAsk = (_, report, _) => { report(new AgentText("Nouvelle piste")); return Task.CompletedTask; };
        await rig.Engine.HandleAsync(new JacobCommand.Select(rig.MathsId));
        await rig.Engine.HandleAsync(new JacobCommand.Ladder(rig.MathsId, 1));
        Assert.Equal("Nouvelle piste", rig.Engine.ChatOf(rig.MathsId).Last().Text);
        Assert.Equal(1, rig.Store.Get(rig.MathsId).Level);
        Assert.Equal(2, rig.Assistant.Asks.Count);
    }

    [Fact]
    public async Task Un_message_intercale_ne_recoit_pas_la_suite_du_flux()
    {
        using var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        await rig.Engine.HandleAsync(new JacobCommand.Select(rig.MathsId));
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Assistant.OnAsk = async (_, report, _) =>
        {
            report(new AgentText("Première "));
            await next.Task;
            report(new AgentText("piste"));
        };
        var running = rig.Engine.HandleAsync(new JacobCommand.Chat(rig.MathsId, "Aide-moi"));
        rig.Engine.BridgeActivity("Site", "a reçu une information");
        next.SetResult();
        await running;
        var chat = rig.Engine.ChatOf(rig.MathsId);
        Assert.Contains(chat, m => m.Text == "Première piste");
        Assert.Contains(chat, m => m.Tag == "Pont" && m.Text == "Site a reçu une information.");
    }

    [Fact]
    public void La_reponse_de_list_homework_se_lit_avec_ses_pieces_jointes_ses_dates_et_son_contenu_de_seance()
    {
        var parsed = HomeworkParser.Parse(HomeworkSamples.List());
        Assert.True(parsed.Valid);
        Assert.Equal(6, parsed.Items.Count);
        var maths = parsed.Items[0];
        Assert.Equal("Maths", maths.Subject);
        Assert.Equal(new DateOnly(2026, 11, 26), maths.Due);
        Assert.Equal(new DateOnly(2026, 11, 20), maths.Given);
        Assert.Equal("Fiche dérivées.pdf", Assert.Single(maths.Attachments).Name);
        Assert.Equal(12000, maths.Attachments[0].SizeBytes);
        Assert.Equal("Cours sur les dérivées.", maths.SessionNote);
        Assert.StartsWith("Dérivées de produits et de quotients", maths.Title);
        Assert.True(parsed.Items[1].SubmitOnline);
        Assert.True(parsed.Items[2].IsTest);
        Assert.Equal("Vocabulaire.pdf", parsed.Items[2].Attachments[0].Name); // une pièce jointe donnée en simple texte
        Assert.True(parsed.Items[4].RemoteDone);
        Assert.Null(parsed.Items[5].Due); // « pour la prochaine fois » : sans date
    }

    [Fact]
    public void Une_reponse_illisible_ou_d_une_autre_forme_n_est_jamais_une_exception()
    {
        foreach (var bad in new[] { null, "", "pas du json", "{}", """{"homework":"x"}""" })
            Assert.False(HomeworkParser.Parse(bad).Valid);
        var numbers = HomeworkParser.Parse("[1,2]"); // un tableau, mais aucun devoir dedans
        Assert.True(numbers.Valid);
        Assert.Empty(numbers.Items);
    }

    [Fact]
    public void Deux_devoirs_sans_identifiant_le_meme_jour_ne_se_confondent_pas()
    {
        var parsed = HomeworkParser.Parse("""[{"date":"2026-11-26","matiere":"Maths","text":"A"},{"date":"2026-11-26","matiere":"Maths","text":"A"}]""");
        Assert.Equal(2, parsed.Items.Select(i => i.Id).Distinct().Count());
    }

    [Fact]
    public void Les_groupes_suivent_l_echeance_le_report_et_le_statut()
    {
        var today = HomeworkSamples.Today;
        var items = HomeworkParser.Parse(HomeworkSamples.List()).Items;
        var groups = items.ToDictionary(i => i.Subject, i => HomeworkGroups.Of(i, HomeworkGroups.Effective(i, null, today), today));
        Assert.Equal(HomeworkGroup.Tomorrow, groups["Maths"]);          // demain
        Assert.Equal(HomeworkGroup.Week, groups["Physique-Chimie"]);   // vendredi
        Assert.Equal(HomeworkGroup.Week, groups["Anglais"]);
        Assert.Equal(HomeworkGroup.Later, groups["Histoire-Géo"]);      // dans trois semaines
        Assert.Equal(HomeworkGroup.Done, groups["SVT"]);                // EcoleDirecte le dit fait
        Assert.Equal(HomeworkGroup.Later, groups["Français"]);          // sans date
        // Un report sort le devoir du « pour demain » jusqu'à la date voulue.
        var maths = items[0];
        Assert.Equal(HomeworkGroup.Later, HomeworkGroups.Of(maths, HomeworkStatus.Postponed, today));
        var back = HomeworkGroups.Effective(maths, new TaskState { Status = HomeworkStatus.Postponed, PostponedUntil = today, Touched = HomeworkSamples.Now }, today);
        Assert.Equal(HomeworkStatus.Todo, back);
    }

    [Fact]
    public void Un_devoir_fait_dans_EcoleDirecte_peut_etre_rouvert_localement()
    {
        var done = HomeworkParser.Parse(HomeworkSamples.List()).Items[4];
        Assert.Equal(HomeworkStatus.Done, HomeworkGroups.Effective(done, null, HomeworkSamples.Today));
        Assert.Equal(HomeworkStatus.Todo, HomeworkGroups.Effective(done, new TaskState { Status = HomeworkStatus.Todo, Touched = HomeworkSamples.Now }, HomeworkSamples.Today));
    }

    [Fact]
    public void Les_statuts_etapes_et_journal_survivent_a_un_redemarrage()
    {
        using var temp = new TempFile();
        var id = HomeworkParser.Parse(HomeworkSamples.List()).Items[0].Id;
        var store = new HomeworkStore(temp.Path_(), () => HomeworkSamples.Now);
        store.Update(id, t => t with
        {
            Status = HomeworkStatus.Doing, Steps = [new StepState("Relire la règle", 5, true), new StepState("Exercice 12", 12, false)], EstimateMinutes = 17, Level = 1, Tried = true,
            Journal = [new JournalEntry(HomeworkSamples.Now, "ladder", "Palier 2 demandé : méthode")],
            Review = new StoredReview("result", new ReviewResult(["a"], [new ReviewRemark(RemarkKind.Fix, "Ligne 3", "u′v − uv′", "Signe", "Reprends la règle")], [new ReviewSource("fichier", "Fichier ouvert", "read", "Devoir.docx")], "OpenAI", HomeworkSamples.Now), [0], HomeworkSamples.Now)
        });
        store.SaveCache(HomeworkParser.Parse(HomeworkSamples.List()).Items, HomeworkSamples.Now);
        store.AddRealDuration("Maths", 35);

        var reopened = new HomeworkStore(temp.Path_(), () => HomeworkSamples.Now);
        var state = reopened.Get(id);
        Assert.Equal(HomeworkStatus.Doing, state.Status);
        Assert.Equal(2, state.Steps.Count);
        Assert.True(state.Steps[0].Done);
        Assert.Equal(17, state.EstimateMinutes);
        Assert.Equal(1, state.Level);
        Assert.True(state.Tried);
        Assert.Equal("Palier 2 demandé : méthode", Assert.Single(state.Journal).Text);
        Assert.Equal(RemarkKind.Fix, state.Review!.Result!.Remarks[0].Kind);
        Assert.Equal([0], state.Review.Resolved);
        Assert.Equal(6, reopened.Cache!.Items.Count);
        Assert.Equal(new DateOnly(2026, 11, 26), reopened.Cache.Items[0].Due);
        Assert.Equal([35], reopened.RealDurations("maths"));
    }

    [Fact]
    public void Un_fichier_abime_ou_absent_donne_un_etat_vide_sans_exception()
    {
        using var temp = new TempFile();
        File.WriteAllText(temp.Path_(), "{ pas du json");
        var store = new HomeworkStore(temp.Path_());
        Assert.Null(store.Cache);
        Assert.Equal(HomeworkStatus.Todo, store.Get("x").Status);
        store.Update("x", t => t with { Status = HomeworkStatus.Done }); // réécrit un fichier sain
        Assert.Equal(HomeworkStatus.Done, new HomeworkStore(temp.Path_()).Get("x").Status);
        Assert.Equal(HomeworkStatus.Todo, new HomeworkStore(Path.Combine(temp.Dir, "absent", "x.json")).Get("y").Status);
    }

    [Fact]
    public void Les_etats_des_devoirs_disparus_sont_oublies_apres_45_jours_sans_toucher_aux_autres()
    {
        using var temp = new TempFile();
        var clock = HomeworkSamples.Now;
        var store = new HomeworkStore(temp.Path_(), () => clock);
        store.Update("vieux", t => t with { Status = HomeworkStatus.Done });
        store.Update("recent", t => t with { Status = HomeworkStatus.Done });
        clock = clock.AddDays(46);
        store.Update("recent", t => t with { Tried = true });
        store.SaveCache([], clock);
        Assert.Null(store.Find("vieux"));
        Assert.NotNull(store.Find("recent"));
    }

    [Fact]
    public async Task La_liste_est_lue_une_fois_puis_servie_par_le_cache_et_une_lecture_forcee_ne_part_pas_en_rafale()
    {
        using var temp = new TempFile();
        var clock = HomeworkSamples.Now;
        var nemo = new FakeNemoHomework(HomeworkSamples.List());
        var store = new HomeworkStore(temp.Path_(), () => clock);
        var service = new HomeworkService(nemo, store, () => clock);

        var first = await service.GetAsync(false, default);
        Assert.False(first.Offline);
        Assert.Equal(6, first.Items.Count);
        Assert.Equal(clock, first.ReadAt);
        Assert.Equal(1, nemo.Reads);

        clock = clock.AddMinutes(5);
        await service.GetAsync(false, default); // le cache est frais (10 min)
        Assert.Equal(1, nemo.Reads);

        clock = clock.AddSeconds(10);
        await service.GetAsync(true, default);  // forcé, mais 30 s ne se sont pas écoulées depuis la dernière lecture réelle ? Si : 5 min 10 s -> lecture
        Assert.Equal(2, nemo.Reads);
        await service.GetAsync(true, default);  // une autre tout de suite : refusée (rafale)
        Assert.Equal(2, nemo.Reads);

        clock = clock.AddMinutes(11);
        await service.GetAsync(false, default); // le cache est périmé : relecture
        Assert.Equal(3, nemo.Reads);
    }

    [Fact]
    public async Task Les_lectures_simultanees_partagent_un_seul_appel_au_serveur()
    {
        using var temp = new TempFile();
        var gate = new TaskCompletionSource<string>();
        var slow = new SlowSource(gate.Task);
        var service = new HomeworkService(slow, new HomeworkStore(temp.Path_(), () => HomeworkSamples.Now), () => HomeworkSamples.Now);
        var a = service.GetAsync(false, default);
        var b = service.GetAsync(true, default);
        var c = service.GetAsync(false, default);
        gate.SetResult(HomeworkSamples.List());
        await Task.WhenAll(a, b, c);
        Assert.Equal(1, slow.Reads);
    }

    private sealed class SlowSource(Task<string> answer) : IHomeworkSource
    {
        public int Reads { get; private set; }
        public Task<string> ReadHomeworkAsync(CancellationToken ct) { Reads++; return answer; }
    }

    [Fact]
    public async Task Hors_ligne_la_derniere_liste_est_rendue_avec_l_heure_de_sa_lecture_et_la_raison()
    {
        using var temp = new TempFile();
        var clock = HomeworkSamples.Now;
        var nemo = new FakeNemoHomework(HomeworkSamples.List());
        var service = new HomeworkService(nemo, new HomeworkStore(temp.Path_(), () => clock), () => clock);
        var read = clock;
        await service.GetAsync(false, default);

        clock = clock.AddHours(1);
        nemo.Fail = new LlmException("Serveur Nemo injoignable : réseau coupé");
        var offline = await service.GetAsync(false, default);
        Assert.True(offline.Offline);
        Assert.Equal(6, offline.Items.Count);
        Assert.Equal(read, offline.ReadAt);
        Assert.Contains("injoignable", offline.Error);

        // Même après un redémarrage, sans réseau : la dernière liste est là.
        var restarted = new HomeworkService(new FakeNemoHomework("") { Fail = new HttpRequestException("non") }, new HomeworkStore(temp.Path_(), () => clock), () => clock);
        Assert.Equal(6, restarted.Cached().Items.Count);
        Assert.Equal(read, restarted.Cached().ReadAt);
    }

    [Fact]
    public async Task Sans_cache_et_sans_reseau_la_liste_est_vide_avec_la_raison_et_une_reponse_inattendue_n_ecrase_pas_le_cache()
    {
        using var temp = new TempFile();
        var nemo = new FakeNemoHomework("") { Fail = new HttpRequestException("non") };
        var service = new HomeworkService(nemo, new HomeworkStore(temp.Path_(), () => HomeworkSamples.Now), () => HomeworkSamples.Now);
        var none = await service.GetAsync(true, default);
        Assert.True(none.Offline);
        Assert.Empty(none.Items);
        Assert.Contains("Lecture impossible", none.Error);

        var clock = HomeworkSamples.Now;
        var good = new FakeNemoHomework(HomeworkSamples.List());
        var svc = new HomeworkService(good, new HomeworkStore(temp.Path_("b.json"), () => clock), () => clock);
        await svc.GetAsync(false, default);
        clock = clock.AddHours(1);
        good.Json = "Erreur EcoleDirecte : identifiants refusés";
        var degraded = await svc.GetAsync(false, default);
        Assert.True(degraded.Offline);
        Assert.Equal(6, degraded.Items.Count);
        Assert.Contains("identifiants refusés", degraded.Error);
    }

    [Fact]
    public async Task L_outil_list_homework_est_appele_une_fois_et_une_session_expiree_se_reconnecte_une_fois()
    {
        var calls = new List<string>();
        var connects = 0;
        var failNext = true;
        var tools = new ResilientToolSource(ct =>
        {
            connects++;
            return Task.FromResult<IToolSource>(new Fakes.Nemo((name, args) =>
            {
                calls.Add(name + args);
                if (failNext) { failNext = false; throw new LlmException("Serveur Nemo : session expirée"); }
                return new ToolOutcome(HomeworkSamples.List());
            }));
        });
        var source = new McpHomeworkSource(tools);
        Assert.Contains("Maths", await source.ReadHomeworkAsync(default));
        Assert.Equal(2, connects);
        Assert.All(calls, c => Assert.Contains("includeDetails", c));

        var failing = new McpHomeworkSource(new ResilientToolSource(_ => Task.FromResult<IToolSource>(new Fakes.Nemo((_, _) => new ToolOutcome("EcoleDirecte non connecté", IsError: true)))));
        await Assert.ThrowsAsync<HomeworkReadException>(() => failing.ReadHomeworkAsync(default));
    }

    [Fact]
    public void Ce_soir_additionne_les_devoirs_de_demain_et_le_plus_proche_passe_en_premier()
    {
        using var temp = new TempFile();
        var store = new HomeworkStore(temp.Path_(), () => HomeworkSamples.Now);
        var snapshot = new HomeworkSnapshot(HomeworkParser.Parse(HomeworkSamples.List()).Items, HomeworkSamples.Now, false, null);
        var view = HomeworkViews.Build(snapshot, store, HomeworkSamples.Today);
        Assert.Equal(1, view.TonightCount);   // seulement les maths sont pour demain
        Assert.Equal(view.Entries.First(e => e.Item.Subject == "Maths").Minutes, view.TonightMinutes);
        Assert.Equal(2, view.WeekCount);
        Assert.Equal(1, view.DoneCount);
        Assert.Equal(6, view.Total);
        // Ordre : groupes (demain, semaine, plus tard, fait), puis échéance : l'anglais (vendredi 27, contrôle) avant la physique (samedi 28).
        Assert.Equal(["Maths", "Anglais", "Physique-Chimie"], view.Entries.Where(e => e.Group is HomeworkGroup.Tomorrow or HomeworkGroup.Week).Select(e => e.Item.Subject));
        Assert.Equal("contrôle annoncé", view.Entries.First(e => e.Item.Subject == "Anglais").ExamLabel);
    }

    [Fact]
    public void Un_controle_declare_dans_la_matiere_est_associe_aux_devoirs_et_la_main_de_l_eleve_change_l_ordre()
    {
        using var temp = new TempFile();
        var store = new HomeworkStore(temp.Path_(), () => HomeworkSamples.Now);
        var items = HomeworkParser.Parse(HomeworkSamples.List()).Items;
        var snapshot = new HomeworkSnapshot(items, HomeworkSamples.Now, false, null);
        var exams = new[] { new ExamHint("physique-chimie", new DateOnly(2026, 11, 30), "Contrôle chap. 7") };
        var view = HomeworkViews.Build(snapshot, store, HomeworkSamples.Today, exams);
        Assert.Equal("contrôle dans 5 jours", view.Entries.First(e => e.Item.Subject == "Physique-Chimie").ExamLabel);
        Assert.Null(view.Entries.First(e => e.Item.Subject == "Maths").ExamLabel);

        // L'élève remonte la physique : son rang l'emporte dans le groupe.
        var physique = items[1].Id;
        var anglais = items[2].Id;
        store.Update(physique, t => t with { Rank = 0 });
        store.Update(anglais, t => t with { Rank = 1 });
        var reordered = HomeworkViews.Build(snapshot, store, HomeworkSamples.Today);
        Assert.Equal(["Physique-Chimie", "Anglais"], reordered.Entries.Where(e => e.Group == HomeworkGroup.Week).Select(e => e.Item.Subject));
    }

    [Fact]
    public void La_duree_est_une_estimation_corrigee_par_ce_que_l_eleve_met_vraiment()
    {
        var maths = HomeworkParser.Parse(HomeworkSamples.List()).Items[0];
        var (start, source) = DurationEstimator.Estimate(maths, null, []);
        Assert.Equal(0, DurationEstimator.Heuristic(maths) % 5);
        Assert.Equal("estimation", source);

        // Le plan de Jacob (somme des étapes) remplace l'estimation de départ.
        var (planned, plannedSource) = DurationEstimator.Estimate(maths, new TaskState { EstimateMinutes = 30 }, []);
        Assert.Equal(30, planned);
        Assert.Equal("plan de Jacob", plannedSource);

        // Deux mesures réelles à 60 min : moitié-moitié, arrondi à 5 minutes, et la source le dit.
        var (corrected, correctedSource) = DurationEstimator.Estimate(maths, new TaskState { EstimateMinutes = 30 }, [60, 60]);
        Assert.Equal(45, corrected);
        Assert.Contains("corrigée par tes derniers devoirs", correctedSource);
        // Une seule mesure ne suffit pas.
        Assert.Equal(30, DurationEstimator.Estimate(maths, new TaskState { EstimateMinutes = 30 }, [90]).Minutes);
        Assert.True(start is >= DurationEstimator.Min and <= DurationEstimator.Max);
        Assert.Equal("1 h 35", DurationEstimator.Format(95));
        Assert.Equal("45 min", DurationEstimator.Format(45));
    }

    [Fact]
    public void Les_durees_reelles_aberrantes_sont_ignorees_et_seules_les_huit_dernieres_comptent()
    {
        using var temp = new TempFile();
        var store = new HomeworkStore(temp.Path_());
        store.AddRealDuration("Maths", 1);
        store.AddRealDuration("Maths", 900);
        store.AddRealDuration("", 30);
        Assert.Empty(store.RealDurations("Maths"));
        for (var i = 0; i < 12; i++) store.AddRealDuration("Maths", 10 + i);
        Assert.Equal(8, store.RealDurations("Maths").Count);
        Assert.Equal(21, store.RealDurations("Maths")[^1]);
    }

    [Fact]
    public void Les_jours_s_ecrivent_en_francais_pour_la_page()
    {
        var today = HomeworkSamples.Today;
        Assert.Equal("demain", HomeworkViews.DueText(today.AddDays(1), today));
        Assert.Equal("aujourd'hui", HomeworkViews.DueText(today, today));
        Assert.Equal("sans date", HomeworkViews.DueText(null, today));
        Assert.StartsWith("en retard", HomeworkViews.DueText(today.AddDays(-2), today));
        Assert.Equal("vendredi", HomeworkViews.DueText(new DateOnly(2026, 11, 27), today));
        Assert.Equal("20 décembre", HomeworkViews.DueText(new DateOnly(2026, 12, 20), today));
    }

    [Fact]
    public void Le_modele_serialise_ne_garde_pas_de_champ_calcule()
    {
        var item = HomeworkParser.Parse(HomeworkSamples.List()).Items[0];
        Assert.DoesNotContain("Title", JsonSerializer.Serialize(item));
    }
}
