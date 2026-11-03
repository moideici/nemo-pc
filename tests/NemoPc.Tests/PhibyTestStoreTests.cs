using NemoPc.Core.Ai;
using NemoPc.Core.Api;
using NemoPc.Core.Models;
using NemoPc.Core.Scheduling;

namespace NemoPc.Tests;

public class PhibyTestBatchTests
{
    [Theory]
    [InlineData(5, new[] { 5 })]
    [InlineData(8, new[] { 8 })]
    [InlineData(10, new[] { 8, 2 })]
    [InlineData(20, new[] { 8, 8, 4 })]
    [InlineData(30, new[] { 8, 8, 8, 6 })]
    [InlineData(99, new[] { 8, 8, 8, 6 })]   // plafonné à 30
    [InlineData(0, new int[0])]
    public void Les_lots_de_huit_et_le_reste_dans_le_dernier(int total, int[] expected) => Assert.Equal(expected, TestSpec.Batches(total));

    [Fact]
    public void Le_plafond_est_de_trente_questions()
    {
        Assert.Equal(30, TestSpec.MaxQuestions);
        Assert.Equal(30, new TestSpec(Questions: 50).Normalized().Questions);
        Assert.Equal(3, new TestSpec(Questions: 1).Normalized().Questions);
        Assert.Equal(25, new TestSpec(Questions: 25).Normalized().Questions);
    }

    [Fact]
    public void Un_lot_demande_sa_taille_et_evite_les_enonces_deja_poses()
    {
        var spec = new TestSpec(Questions: 20);
        var first = PhibyTestPrompt.Build(spec, "SVT", false, batch: 8);
        Assert.Contains("8 questions", first);
        Assert.Contains("premier lot", first);
        Assert.Contains("20 en tout", first);
        Assert.DoesNotContain("DÉJÀ POSÉES", first);

        var next = PhibyTestPrompt.Build(spec, "SVT", false, batch: 8, alreadyAsked: ["Qu'est-ce qu'une enzyme ?", "Citez un glucide."]);
        Assert.Contains("SUITE", next);
        Assert.Contains("QUESTIONS DÉJÀ POSÉES", next);
        Assert.Contains("Qu'est-ce qu'une enzyme ?", next);
        Assert.Contains("Citez un glucide.", next);

        // sans lot : le test entier, comme avant
        Assert.Contains("20 questions", PhibyTestPrompt.Build(spec, null, false));
    }

    [Fact]
    public void Un_lot_ne_depasse_jamais_le_total()
    {
        var text = PhibyTestPrompt.Build(new TestSpec(Questions: 5), null, false, batch: 8);
        Assert.Contains("5 questions", text);
        Assert.DoesNotContain("en tout", text);
    }
}

public class PhibyTestStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nemo-tests-" + Guid.NewGuid().ToString("N"));

    public PhibyTestStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Path1(string name) => Path.Combine(_dir, name);

    private static TestReportItem Item(int n, bool ok, bool answered = true, string given = "x") =>
        new(n, "qcm", $"Question {n} ?", [], given, "B", answered, ok, ok ? "" : "raté", "parce que");

    private static TestReport Report(string subject, int correct, int total, DateTimeOffset? date = null) =>
        new(date ?? new DateTimeOffset(2026, 11, 3, 10, 0, 0, TimeSpan.Zero), "Test " + subject, subject, total, correct, correct, 1, 2, 300,
            Enumerable.Range(1, total).Select(i => Item(i, i <= correct)).ToList());

    [Fact]
    public void L_historique_se_relit_apres_ecriture_du_plus_recent_au_plus_ancien()
    {
        var path = Path1("tests.json");
        var history = new TestHistory(path);
        history.Add(Report("SVT", 3, 4, new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero)));
        history.Add(Report("Maths", 1, 4, new DateTimeOffset(2026, 11, 2, 10, 0, 0, TimeSpan.Zero)));

        var again = new TestHistory(path).All;
        Assert.Equal(2, again.Count);
        Assert.Equal("Maths", again[0].Subject);
        Assert.Equal(25, again[0].Percent);
        Assert.Equal(3, again[0].Errors.Count);
        Assert.Equal("Question 2 ?", again[0].Errors[0]);
        Assert.Equal(300, again[1].Seconds);
    }

    [Fact]
    public void Le_score_par_matiere_fait_la_moyenne_et_garde_le_meilleur_et_le_dernier()
    {
        var history = new TestHistory(Path1("h.json"));
        history.Add(Report("SVT", 4, 4, new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero)));   // 100
        history.Add(Report("SVT", 1, 4, new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero)));   // 25
        history.Add(Report("Maths", 2, 4, new DateTimeOffset(2026, 11, 3, 0, 0, 0, TimeSpan.Zero))); // 50
        history.Add(Report("  ", 1, 2));                                                              // sans matière

        var scores = history.BySubject();
        Assert.Equal(["SVT", "Maths", TestHistory.NoSubject], scores.Select(s => s.Subject));
        var svt = scores[0];
        Assert.Equal((2, 63, 100, 25), (svt.Tests, svt.Percent, svt.Best, svt.Last));   // (100+25)/2 = 62,5 -> 63
        Assert.Equal(50, scores[1].Percent);
    }

    [Fact]
    public void Un_fichier_abime_repart_a_vide_sans_exception()
    {
        var path = Path1("abime.json");
        File.WriteAllText(path, "{ pas du json");
        Assert.Empty(new TestHistory(path).All);
        var history = new TestHistory(path);
        history.Add(Report("SVT", 1, 2));
        Assert.Single(new TestHistory(path).All);
    }

    [Fact]
    public void L_historique_est_plafonne()
    {
        var history = new TestHistory(Path1("max.json"));
        for (var i = 0; i < TestHistory.MaxRecords + 5; i++) history.Add(Report("SVT", 1, 2, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(i)));
        Assert.Equal(TestHistory.MaxRecords, history.All.Count);
    }

    [Fact]
    public void Le_test_en_pause_garde_les_questions_avec_leurs_reponses_et_l_avancement()
    {
        var store = new PausedTestStore(Path1("pause.json"));
        Assert.Null(store.Load());
        var questions = new List<TestQuestion>
        {
            new("qcm", "2+2 ?", [], ["3", "4"], 1, 0, "", [], 0, 0, "évident", ""),
            new("numeric", "v ?", ["d = 10 m"], [], -1, 5.4, "J", ["J", "kJ"], 0.05, 0, "", "")
        };
        store.Save(new PausedTest(DateTimeOffset.UtcNow, "Test", "Maths", questions, "{\"idx\":1,\"remaining\":412}", 1));

        var loaded = store.Load();
        Assert.NotNull(loaded);
        Assert.Equal(2, loaded!.Questions.Count);
        Assert.Equal(1, loaded.Questions[0].CorrectIndex);
        Assert.Equal(5.4, loaded.Questions[1].Answer);
        Assert.Equal(["J", "kJ"], loaded.Questions[1].UnitChoices);
        Assert.Contains("412", loaded.ProgressJson);
        Assert.Equal(1, loaded.Answered);

        store.Clear();
        Assert.Null(store.Load());
    }

    [Fact]
    public void Un_fichier_de_pause_illisible_ne_propose_rien()
    {
        var path = Path1("pause-abimee.json");
        File.WriteAllText(path, "n'importe quoi");
        Assert.Null(new PausedTestStore(path).Load());
    }

    // ---- exports

    [Fact]
    public void Export_json_se_relit()
    {
        var json = TestExport.ToJson(Report("SVT", 2, 3));
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(3, doc.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(3, doc.RootElement.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public void Export_csv_une_ligne_par_question_et_neutralise_les_formules()
    {
        var report = Report("SVT", 1, 1) with { Items = [new TestReportItem(1, "open", "Dis \"bonjour\" ; puis salut", [], "=1+1", "B; c", true, false, "ligne1\nligne2", "")] };
        var lines = TestExport.ToCsv(report).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("Numéro;Type;Question;", lines[0]);
        Assert.Contains("\"Dis \"\"bonjour\"\" ; puis salut\"", lines[1]);
        Assert.Contains(";'=1+1;", lines[1]);              // une cellule « =… » ne devient jamais une formule
        Assert.Contains(";\"B; c\";faux;ligne1 ligne2", lines[1]);
    }

    [Fact]
    public void Export_markdown_et_fiche_d_erreurs()
    {
        var report = Report("SVT", 1, 3);
        var md = TestExport.ToMarkdown(report);
        Assert.Contains("# Test SVT", md);
        Assert.Contains("- Score : 1 / 3 (33 %)", md);
        Assert.Contains("## 1. Juste", md);
        Assert.Contains("## 2. Faux", md);

        var sheet = TestExport.ToErrorSheet(report);
        Assert.Contains("Fiche d'erreurs", sheet);
        Assert.DoesNotContain("Question 1 ?", sheet);   // la question juste n'y est pas
        Assert.Contains("Question 2 ?", sheet);
        Assert.Contains("Question 3 ?", sheet);
        Assert.Contains("À retenir : B", sheet);
        Assert.Contains("parce que", sheet);

        Assert.Contains("Aucune erreur", TestExport.ToErrorSheet(Report("SVT", 2, 2)));
    }

    [Fact]
    public void Export_html_pour_le_pdf_echappe_le_contenu()
    {
        var report = Report("SVT", 0, 1) with { Items = [Item(1, false) with { Prompt = "<script>alert(1)</script> & co" }] };
        var html = TestExport.ToHtml(report);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("class=\"q ko\"", html);
    }

    [Fact]
    public void Noms_de_fichier_sans_caracteres_dangereux_et_formats_connus()
    {
        var report = Report("Physique-Chimie / Électricité", 1, 1);
        Assert.Equal("test-physique-chimie-électricité-2026-11-03.csv", TestExport.FileName(report, TestExportFormat.Csv));
        Assert.StartsWith("erreurs-", TestExport.FileName(report, TestExportFormat.Errors));
        Assert.Equal(TestExportFormat.Markdown, TestExport.ParseFormat("MD"));
        Assert.Equal(TestExportFormat.Errors, TestExport.ParseFormat("erreurs"));
        Assert.Null(TestExport.ParseFormat("docx"));
        Assert.Equal("pdf", TestExport.Extension(TestExportFormat.Pdf));
    }
}

public class SyncScheduleTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 3, 16, 0, 0, TimeSpan.Zero);

    private static PlanSession Session(int startsInMinutes, int minutes = 30) =>
        new() { StartsAt = Now.AddMinutes(startsInMinutes), EndsAt = Now.AddMinutes(startsInMinutes + minutes), Minutes = minutes };

    [Fact]
    public void Lent_par_defaut_et_jamais_au_dela_du_seuil_du_serveur()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), SyncSchedule.Next(Now, false, []));
        Assert.Equal(TimeSpan.FromSeconds(30), SyncSchedule.Next(Now, false, [Session(120)]));
        Assert.True(SyncSchedule.Slow < TimeSpan.FromSeconds(40), "le serveur compte le PC hors ligne après 40 s (PC_ONLINE_MS)");
    }

    [Fact]
    public void Rapide_en_seance_ou_a_moins_de_trente_minutes()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), SyncSchedule.Next(Now, true, []));                 // séance en cours (verrou, session libre)
        Assert.Equal(TimeSpan.FromSeconds(10), SyncSchedule.Next(Now, false, [Session(30)]));     // pile à 30 min
        Assert.Equal(TimeSpan.FromSeconds(10), SyncSchedule.Next(Now, false, [Session(5)]));
        Assert.Equal(TimeSpan.FromSeconds(10), SyncSchedule.Next(Now, false, [Session(-10, 40)])); // créneau du planning en cours
        Assert.Equal(TimeSpan.FromSeconds(30), SyncSchedule.Next(Now, false, [Session(31)]));
        Assert.Equal(TimeSpan.FromSeconds(30), SyncSchedule.Next(Now, false, [Session(-60, 30)])); // terminée depuis longtemps
    }
}

public class SelfUpdateTests
{
    [Fact]
    public void Trouve_gh_dans_le_PATH_puis_dans_les_dossiers_habituels()
    {
        var sep = Path.PathSeparator;
        var found = SelfUpdate.FindOnPath("gh.exe", $"C:\\a{sep}C:\\b", [], p => p == Path.Combine("C:\\b", "gh.exe"));
        Assert.Equal(Path.Combine("C:\\b", "gh.exe"), found);

        var extra = SelfUpdate.FindOnPath("gh.exe", "C:\\a", ["C:\\GitHub CLI"], p => p == Path.Combine("C:\\GitHub CLI", "gh.exe"));
        Assert.Equal(Path.Combine("C:\\GitHub CLI", "gh.exe"), extra);

        Assert.Null(SelfUpdate.FindOnPath("gh.exe", "C:\\a", [], _ => false));
        Assert.Null(SelfUpdate.FindOnPath("gh.exe", null, [], _ => false));
    }

    [Fact]
    public void La_ligne_de_commande_double_les_apostrophes_et_garde_la_fenetre_en_cas_d_echec()
    {
        var args = SelfUpdate.PowerShellArguments("C:\\Temp\\nemo-pc-update\\install.ps1", "C:\\Users\\L'élève\\NemoPc\\");
        Assert.Contains("-ExecutionPolicy Bypass", args);
        Assert.Contains("& 'C:\\Temp\\nemo-pc-update\\install.ps1'", args);
        Assert.Contains("-InstallDir 'C:\\Users\\L''élève\\NemoPc'", args);   // apostrophe doublée, barre finale retirée
        Assert.Contains("Read-Host", args);
        Assert.Equal("'a''b'", SelfUpdate.Quote("a'b"));
    }
}

public class HolidayPlanTests
{
    [Fact]
    public void Le_planning_lit_les_champs_des_sessions_de_vacances()
    {
        var plan = Plan.Parse("""
            {"reliable":true,"days":[{"date":"2026-12-21","weekday":1,"schoolDay":false,"sessions":[
              {"id":"2026-12-21T08:00","date":"2026-12-21","start":"08:00","end":"12:00","minutes":240,"startsAt":"2026-12-21T07:00:00Z","endsAt":"2026-12-21T11:00:00Z","manual":true,"reason":"manual","holiday":true,"label":"Vacances"},
              {"id":"a","date":"2026-12-21","start":"14:00","end":"14:30","minutes":30,"startsAt":"2026-12-21T13:00:00Z","endsAt":"2026-12-21T13:30:00Z","reason":"window-start"}]}]}
            """);
        var sessions = plan.Days[0].Sessions;
        Assert.True(sessions[0].Holiday);
        Assert.True(sessions[0].Manual);
        Assert.Equal("Vacances", sessions[0].Label);
        Assert.Equal("manual", sessions[0].Reason);
        Assert.False(sessions[1].Holiday);
        Assert.False(sessions[1].Manual);
        Assert.Null(sessions[1].Label);
        Assert.Equal("window-start", sessions[1].Reason);
        Assert.True(plan.Days[0].IsHoliday);
    }

    [Fact]
    public void Un_ancien_serveur_sans_ces_champs_reste_lisible()
    {
        var plan = Plan.Parse("""{"reliable":true,"days":[{"date":"2026-09-30","schoolDay":true,"sessions":[{"id":"x","minutes":25}]}]}""");
        Assert.False(plan.Days[0].IsHoliday);
        Assert.False(plan.Days[0].Sessions[0].Holiday);
    }

    private static DateTimeOffset At(int hour, int minute = 0) => new(new DateTime(2026, 12, 21, hour, minute, 0, DateTimeKind.Local));

    private static ReviewSummary Due() => new() { Date = "2026-12-21", Due = 4, Lists = [new ReviewList { Id = "0123456789abcdef", Title = "Verbes", Due = 4 }] };

    [Fact]
    public void Les_rappels_de_revision_ignorent_la_fenetre_scolaire_en_vacances()
    {
        // Un jour de vacances que le serveur a (par erreur ou héritage) marqué « jour de cours » avec une fenêtre à 17 h : en vacances, la règle est celle d'un jour libre (9 h).
        var holiday = new Plan
        {
            Reliable = true,
            Days = [new PlanDay { Date = "2026-12-21", SchoolDay = true, Window = new PlanWindow { Start = "17:25", End = "21:00" }, Sessions = [new PlanSession { Holiday = true }] }]
        };
        Assert.True(ReviewNotificationPolicy.ShouldNotify(Due(), holiday, At(9, 30), null, busy: false));
        Assert.False(ReviewNotificationPolicy.ShouldNotify(Due(), holiday, At(8, 30), null, busy: false));

        // Le même jour SANS vacances : on attend la fin des cours.
        var school = new Plan { Reliable = true, Days = [new PlanDay { Date = "2026-12-21", SchoolDay = true, Window = new PlanWindow { Start = "17:25", End = "21:00" } }] };
        Assert.False(ReviewNotificationPolicy.ShouldNotify(Due(), school, At(9, 30), null, busy: false));
        Assert.True(ReviewNotificationPolicy.ShouldNotify(Due(), school, At(17, 30), null, busy: false));
    }
}
