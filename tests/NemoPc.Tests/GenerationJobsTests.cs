using System.Net;
using System.Text;
using NemoPc.Core.Ai;
using NemoPc.Core.Api;
using NemoPc.Core.Storage;

namespace NemoPc.Tests;

/// <summary>Suivi du travail de génération du serveur (contrat §3) derrière une détection, et ligne d'état des sources (contrat §6).</summary>
public class GenerationJobsTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Method, string Url, string? Key)> Calls { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add((request.Method.Method, request.RequestUri!.ToString(), request.Headers.TryGetValues("Idempotency-Key", out var k) ? k.Single() : null));
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (NemoApiClient, Handler) Api(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new Handler(respond);
        return (new NemoApiClient(new HttpClient(handler), new AppConfig("https://nemo.test", "nm_tok")), handler);
    }

    private sealed class FakeJobs : IGenerationJobsApi
    {
        public Func<JobsProbe> Active { get; set; } = () => new JobsProbe(JobsSupport.Available, null);
        public Func<string, GenerationJob?> ById { get; set; } = _ => null;
        public int Polls;
        public Task<JobsProbe> GetActiveGenerationJobAsync(CancellationToken ct = default) { Polls++; return Task.FromResult(Active()); }
        public Task<GenerationJob?> GetGenerationJobAsync(string id, CancellationToken ct = default) => Task.FromResult(ById(id));
    }

    private static GenerationJob Job(string status, string stage = "redaction", int done = 1, int total = 4, string? url = null, string? code = null, string? message = null, int retry = 3000) =>
        new("j1", status, stage, done, total, url, code, message, retry);

    // ---- détection ----

    [Theory]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(501)]
    public async Task Route_absente_l_ancien_chemin_reste(int status)
    {
        var (api, _) = Api(_ => Json((HttpStatusCode)status, """{"error":"nope"}"""));
        var probe = await api.GetActiveGenerationJobAsync();
        Assert.Equal(JobsSupport.Unavailable, probe.Support);
    }

    [Fact]
    public async Task Une_page_HTML_ou_un_autre_JSON_n_est_pas_la_route()
    {
        var (html, _) = Api(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>app</html>", Encoding.UTF8, "text/html") });
        Assert.Equal(JobsSupport.Unavailable, (await html.GetActiveGenerationJobAsync()).Support);
        var (other, _) = Api(_ => Json(HttpStatusCode.OK, """{"hello":1}"""));
        Assert.Equal(JobsSupport.Unavailable, (await other.GetActiveGenerationJobAsync()).Support);
    }

    [Fact]
    public async Task Route_presente_sans_travail_actif_et_avec_un_travail()
    {
        var (none, handler) = Api(_ => Json(HttpStatusCode.OK, """{"job":null}"""));
        var probe = await none.GetActiveGenerationJobAsync();
        Assert.Equal(JobsSupport.Available, probe.Support);
        Assert.Null(probe.Job);
        Assert.Equal("https://nemo.test/api/generation/jobs?active=1", handler.Calls[0].Url);
        var (some, _) = Api(_ => Json(HttpStatusCode.OK, """{"job":{"id":"j1","status":"running","stage":"cours","done":0,"total":5,"retryAfterMs":2500}}"""));
        var job = (await some.GetActiveGenerationJobAsync()).Job!;
        Assert.Equal(("j1", "running", "cours", 5, 2500), (job.Id, job.Status, job.Stage, job.Total, job.RetryAfterMs));
        Assert.True(job.IsActive);
    }

    [Fact]
    public async Task Serveur_injoignable_ou_en_panne_n_est_pas_une_route_absente()
    {
        var (down, _) = Api(_ => throw new HttpRequestException("réseau coupé"));
        var ex = await Assert.ThrowsAsync<NemoApiException>(() => down.GetActiveGenerationJobAsync());
        Assert.Equal(0, ex.Status);
        var (broken, _) = Api(_ => Json(HttpStatusCode.InternalServerError, "{}"));
        Assert.Equal(500, (await Assert.ThrowsAsync<NemoApiException>(() => broken.GetActiveGenerationJobAsync())).Status);
    }

    [Fact]
    public async Task Creation_avec_la_cle_d_idempotence_annulation_et_lecture_d_un_travail_inconnu()
    {
        var (api, handler) = Api(r => r.Method == HttpMethod.Get ? Json(HttpStatusCode.NotFound, "{}") : Json(HttpStatusCode.Accepted, """{"job":{"id":"j9","status":"queued","stage":"attente","done":0,"total":0,"retryAfterMs":2000}}"""));
        var created = await api.CreateGenerationJobAsync("""{"type":"qcm","subject":"SVT"}""", "key-1");
        Assert.Equal("j9", created.Id);
        Assert.Equal(("POST", "https://nemo.test/api/generation/jobs", "key-1"), handler.Calls[0]);
        Assert.Null(await api.GetGenerationJobAsync("zzz"));
        Assert.Equal("https://nemo.test/api/generation/jobs/zzz", handler.Calls[1].Url);
        Assert.NotNull(await api.CancelGenerationJobAsync("j9"));
        Assert.EndsWith("/api/generation/jobs/j9/cancel", handler.Calls[2].Url);
        var (busy, _) = Api(_ => Json(HttpStatusCode.Conflict, """{"error":"busy"}"""));
        Assert.Equal(409, (await Assert.ThrowsAsync<NemoApiException>(() => busy.CreateGenerationJobAsync("{}", "k"))).Status);
    }

    // ---- suivi ----

    [Fact]
    public async Task Sans_la_route_rien_ne_change_et_le_serveur_n_est_revu_qu_apres_six_heures()
    {
        var now = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var api = new FakeJobs { Active = () => new JobsProbe(JobsSupport.Unavailable, null) };
        var hub = new GenerationStatusHub(() => now);
        var tracker = new GenerationJobTracker(api, hub, () => now);
        Assert.Null(await tracker.PollAsync());
        Assert.True(tracker.UseLegacyPath);
        Assert.Null(hub.Current);
        now += TimeSpan.FromHours(1);
        await tracker.PollAsync();
        Assert.Equal(1, api.Polls); // pas de nouvel appel
        now += TimeSpan.FromHours(6);
        await tracker.PollAsync();
        Assert.Equal(2, api.Polls);
    }

    [Fact]
    public async Task Un_travail_actif_rejoint_la_ligne_d_etat_etape_par_etape_puis_la_seance_est_prete()
    {
        var now = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var api = new FakeJobs();
        var hub = new GenerationStatusHub(() => now);
        var tracker = new GenerationJobTracker(api, hub, () => now);

        api.Active = () => new JobsProbe(JobsSupport.Available, Job("running", "cours", 0, 0, retry: 100));
        Assert.Equal(GenerationJobTracker.MinPoll, await tracker.PollAsync()); // retryAfterMs trop court : borné
        Assert.Equal(GenerationStage.Reading, hub.Current!.Stage);
        Assert.False(tracker.UseLegacyPath);

        api.Active = () => new JobsProbe(JobsSupport.Available, Job("running", "verification", 2, 4, retry: 60_000));
        Assert.Equal(GenerationJobTracker.MaxPoll, await tracker.PollAsync());
        Assert.Equal(GenerationStage.Checking, hub.Current!.Stage);
        Assert.Contains("(2/4)", hub.Current.Text);
        Assert.Single(new[] { hub.Current.Id }); // une seule ligne, mise à jour

        // Fini : le travail n'est plus « actif », on lit son état final.
        api.Active = () => new JobsProbe(JobsSupport.Available, null);
        api.ById = _ => Job("succeeded", "publication", 4, 4, url: "https://nemo.test/exercise/abc");
        Assert.Null(await tracker.PollAsync());
        Assert.Equal(GenerationStage.Ready, hub.Current!.Stage);
        Assert.Equal("https://nemo.test/exercise/abc", hub.Current.Url);
        Assert.Equal("Ta séance est prête.", GenerationStatusHub.Line(hub.Current, now));
    }

    [Fact]
    public async Task Un_echec_se_dit_en_francais_et_une_annulation_efface_la_ligne()
    {
        var now = DateTimeOffset.Now;
        var api = new FakeJobs { Active = () => new JobsProbe(JobsSupport.Available, Job("running")) };
        var hub = new GenerationStatusHub(() => now);
        var tracker = new GenerationJobTracker(api, hub, () => now);
        await tracker.PollAsync();
        api.Active = () => new JobsProbe(JobsSupport.Available, null);
        api.ById = _ => Job("failed", code: "quota", message: "Limite atteinte");
        await tracker.PollAsync();
        Assert.Equal(GenerationStage.Failed, hub.Current!.Stage);
        Assert.Contains("limite de séances", hub.Current.Failure!.UserMessage);

        var api2 = new FakeJobs { Active = () => new JobsProbe(JobsSupport.Available, Job("running")) };
        var hub2 = new GenerationStatusHub(() => now);
        var tracker2 = new GenerationJobTracker(api2, hub2, () => now);
        await tracker2.PollAsync();
        api2.Active = () => new JobsProbe(JobsSupport.Available, null);
        api2.ById = _ => Job("cancelled");
        await tracker2.PollAsync();
        Assert.Null(hub2.Current);
    }

    [Fact]
    public async Task Une_panne_reseau_laisse_l_etat_tel_quel_sans_lever()
    {
        var now = DateTimeOffset.Now;
        var api = new FakeJobs { Active = () => new JobsProbe(JobsSupport.Available, Job("running")) };
        var hub = new GenerationStatusHub(() => now);
        var tracker = new GenerationJobTracker(api, hub, () => now);
        await tracker.PollAsync();
        api.Active = () => throw new NemoApiException(0, "Serveur injoignable");
        Assert.Null(await tracker.PollAsync());
        Assert.True(hub.Current!.IsRunning);
    }

    [Theory]
    [InlineData("quota", "limite de séances")]
    [InlineData("busy", "déjà en préparation")]
    [InlineData("quality", "vérification")]
    [InlineData("provider", "IA du serveur")]
    [InlineData("timeout", "trop de temps")]
    [InlineData("cancelled", "arrêtée")]
    [InlineData("internal", "problème")]
    [InlineData("QUOTA", "limite de séances")]
    [InlineData("n_importe_quoi", "problème")]
    [InlineData(null, "problème")]
    public void Chaque_code_du_contrat_a_sa_phrase_et_un_code_inconnu_devient_internal(string? code, string expected)
    {
        Assert.Contains(expected, GenerationJobTracker.ShortSentence(code));
        Assert.Contains(GenerationJobTracker.NormalizeCode(code), GenerationJobTracker.ErrorCodes);
        if (code == "n_importe_quoi" || code is null) Assert.Equal("internal", GenerationJobTracker.NormalizeCode(code));
    }

    // ---- sources ----

    private static readonly DateTimeOffset At = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Tout_va_bien_rien_a_dire()
    {
        var info = SourcesInfo.Parse("""{"courses":{"status":"ok","at":"2026-12-21T11:00:00Z","unreadable":0,"message":null},"homework":{"status":"ok","at":"2026-12-21T11:30:00Z","message":null},"agent":{"online":true}}""");
        Assert.True(info!.AgentOnline);
        Assert.Null(SourcesLine.For(info, At, homeworkExpected: true));
    }

    [Fact]
    public void Devoirs_anciens_et_reconnexion_se_disent_en_une_ligne()
    {
        var old = SourcesInfo.Parse("""{"courses":{"status":"ok"},"homework":{"status":"ancien","at":"2026-12-21T10:00:00Z"},"agent":{"online":false}}""");
        Assert.Equal("Devoirs lus il y a 2 h", SourcesLine.For(old, At, true));
        var action = SourcesInfo.Parse("""{"courses":{"status":"ok"},"homework":{"status":"action","message":null},"agent":{"online":false}}""");
        Assert.Equal("Reconnecte EcoleDirecte", SourcesLine.For(action, At, true));
        var withMessage = SourcesInfo.Parse("""{"courses":{"status":"ok"},"homework":{"status":"action","message":"Reconnecte EcoleDirecte sur ce PC"},"agent":{"online":false}}""");
        Assert.Equal("Reconnecte EcoleDirecte sur ce PC", SourcesLine.For(withMessage, At, true));
    }

    [Fact]
    public void Une_donnee_absente_reste_absente_sans_date_inventee_et_seulement_si_la_lecture_est_branchee()
    {
        var absent = SourcesInfo.Parse("""{"courses":{"status":"absent"},"homework":{"status":"absent"},"agent":{"online":false}}""");
        Assert.Equal("Devoirs pas encore lus", SourcesLine.For(absent, At, homeworkExpected: true));
        Assert.Null(SourcesLine.For(absent, At, homeworkExpected: false));
        var noDate = SourcesInfo.Parse("""{"courses":{"status":"ok"},"homework":{"status":"ancien"},"agent":{"online":false}}""");
        Assert.Equal("Devoirs lus il y a longtemps", SourcesLine.For(noDate, At, true));
        Assert.Equal("il y a 3 j", SourcesLine.Ago(At.AddDays(-3), At));
        Assert.Equal("il y a 12 min", SourcesLine.Ago(At.AddMinutes(-12), At));
    }

    [Fact]
    public async Task Reponse_illisible_ou_route_absente_rien_a_dire()
    {
        Assert.Null(SourcesInfo.Parse("<html>"));
        Assert.Null(SourcesInfo.Parse("{}"));
        Assert.Null(SourcesLine.For(null, At, true));
        var (missing, _) = Api(_ => Json(HttpStatusCode.NotFound, "{}"));
        Assert.Null(await missing.GetSourcesAsync());
        var (api, handler) = Api(_ => Json(HttpStatusCode.OK, """{"courses":{"status":"ok"},"homework":{"status":"ok"},"agent":{"online":true}}"""));
        Assert.NotNull(await api.GetSourcesAsync());
        Assert.Equal("https://nemo.test/api/me/sources", handler.Calls[0].Url);
        var (html, _) = Api(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>", Encoding.UTF8, "text/html") });
        Assert.Null(await html.GetSourcesAsync());
    }
}
