using System.Net;
using System.Text;
using System.Text.Json;
using NemoPc.Core.Api;
using NemoPc.Core.Storage;
using static NemoPc.Tests.TestData;

namespace NemoPc.Tests;

public class NemoApiClientTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public List<(HttpMethod Method, string Url, string? Auth, string Body)> Calls { get; } = new();

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), body));
            return _respond(request);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (NemoApiClient Client, FakeHandler Handler) Make(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new FakeHandler(respond);
        return (new NemoApiClient(new HttpClient(handler), new AppConfig("https://nemo.test", "nm_tok")), handler);
    }

    [Fact]
    public async Task GetPlan_envoie_le_jeton_et_lit_le_planning()
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK, PlanJson));
        var plan = await client.GetPlanAsync(3);

        Assert.True(plan.Reliable);
        var call = Assert.Single(handler.Calls);
        Assert.Equal(HttpMethod.Get, call.Method);
        Assert.Equal("https://nemo.test/api/plan?days=3", call.Url);
        Assert.Equal("Bearer nm_tok", call.Auth);
    }

    [Fact]
    public async Task GetFocusConfig_lit_regles_creneaux_et_limites_de_temps()
    {
        const string body = """
        {
          "rules": { "inclusion": [{ "id": "r1", "label": "Word", "value": "WINWORD.EXE" }], "exclusion": [] },
          "zones": [{ "id": "z1", "mode": "exclusion", "days": [1, 2], "start": "17:00", "end": "20:00", "label": "Soirée" }],
          "limits": [
            { "id": "l1", "kind": "site", "label": "YouTube", "value": "youtube.com", "minutes": 30 },
            { "id": "l2", "kind": "app", "label": "Ryujinx", "value": "Ryujinx.exe", "minutes": 90 }
          ]
        }
        """;
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK, body));
        var config = await client.GetFocusConfigAsync();

        Assert.Equal("https://nemo.test/api/focus/config", Assert.Single(handler.Calls).Url);
        Assert.Single(config.Zones);
        Assert.Equal(2, config.Limits.Count);
        Assert.True(config.Limits[0].IsSite);
        Assert.Equal(("youtube.com", 30), (config.Limits[0].Value, config.Limits[0].Minutes));
        Assert.True(config.Limits[1].IsApp);
        Assert.Equal("Ryujinx", config.Limits[1].DisplayName);
    }

    [Fact]
    public async Task GetFocusConfig_d_un_ancien_serveur_sans_limites_donne_une_liste_vide()
    {
        var (client, _) = Make(_ => Json(HttpStatusCode.OK, """{ "rules": { "inclusion": [], "exclusion": [] }, "zones": [] }"""));
        Assert.Empty((await client.GetFocusConfigAsync()).Limits);
    }

    [Fact]
    public async Task ClaimReviewNotice_dit_si_c_est_a_ce_PC_de_notifier()
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK, "{\"claimed\":false}"));
        Assert.False(await client.ClaimReviewNoticeAsync("dev1"));
        var call = Assert.Single(handler.Calls);
        Assert.Equal("https://nemo.test/api/notice/claim", call.Url);
        Assert.Contains("\"deviceId\":\"dev1\"", call.Body);
        Assert.Contains("\"kind\":\"review\"", call.Body);

        var (again, _) = Make(_ => Json(HttpStatusCode.OK, "{\"claimed\":true}"));
        Assert.True(await again.ClaimReviewNoticeAsync("dev1"));
    }

    [Fact]
    public async Task StartSession_poste_les_minutes_et_lit_le_lien_de_l_exercice()
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK,
            """{"kind":"review-due","minutes":30,"cards":4,"exerciseId":"abc","exerciseUrl":"https://nemo.test/exercise/abc"}"""));
        var started = await client.StartSessionAsync(30);

        Assert.Equal("https://nemo.test/exercise/abc", started.ExerciseUrl);
        Assert.Equal("review-due", started.Kind);
        Assert.Equal(4, started.Cards);
        var call = Assert.Single(handler.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("https://nemo.test/api/plan/start", call.Url);
        Assert.Contains("\"minutes\":30", call.Body);
    }

    [Fact]
    public async Task Une_erreur_du_serveur_remonte_son_message()
    {
        var (client, _) = Make(_ => Json(HttpStatusCode.BadRequest, """{"error":"Aucune matière disponible."}"""));
        var ex = await Assert.ThrowsAsync<NemoApiException>(() => client.StartSessionAsync(30));
        Assert.Equal(400, ex.Status);
        Assert.Equal("Aucune matière disponible.", ex.Message);
    }

    [Fact]
    public async Task Un_jeton_refuse_donne_401()
    {
        var (client, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("Unauthorized — ajoute ?key=<jeton>") });
        var ex = await Assert.ThrowsAsync<NemoApiException>(() => client.GetPlanAsync(1));
        Assert.Equal(401, ex.Status);
        Assert.Contains("401", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Une_panne_reseau_donne_le_statut_zero()
    {
        var (client, _) = Make(_ => throw new HttpRequestException("Connexion refusée"));
        var ex = await Assert.ThrowsAsync<NemoApiException>(() => client.GetPlanAsync(1));
        Assert.Equal(0, ex.Status);
        Assert.Contains("injoignable", ex.Message);
    }

    [Fact]
    public async Task Une_reponse_qui_n_est_pas_du_json_est_une_erreur_claire_pas_un_plantage()
    {
        var (client, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>maintenance</html>") });
        var ex = await Assert.ThrowsAsync<NemoApiException>(() => client.GetPlanAsync(1));
        Assert.Contains("illisible", ex.Message);
    }

    [Fact]
    public async Task Une_annulation_demandee_par_l_appelant_n_est_pas_prise_pour_une_panne_reseau()
    {
        var (client, _) = Make(_ => throw new TaskCanceledException());
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetPlanAsync(1, cts.Token));
    }

    // --- Sync (témoin de présence + demandes « Commencer sur le PC ») et accusé de réception ---

    private const string SyncWithRequestJson = """
    {
      "serverTime": "2026-09-28T15:25:00.000Z",
      "lockEnabled": false,
      "pausedUntil": "2026-09-29T22:00:00.000Z",
      "request": { "id": "abcdef0123456789", "minutes": 45, "subject": "Maths", "lock": true, "requestedAt": "2026-09-28T15:24:58.000Z" }
    }
    """;

    private static JsonElement ParseBody(string body) => JsonDocument.Parse(body).RootElement;

    [Fact]
    public async Task Sync_poste_l_etat_et_la_version_avec_le_jeton()
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK, """{"serverTime":"2026-09-28T15:25:00.000Z","lockEnabled":true,"pausedUntil":null,"request":null}"""));
        await client.SyncAsync("locked", "0.1.0");

        var call = Assert.Single(handler.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("https://nemo.test/api/pc/sync", call.Url);
        Assert.Equal("Bearer nm_tok", call.Auth);
        var body = ParseBody(call.Body);
        Assert.Equal("locked", body.GetProperty("state").GetString());
        Assert.Equal("0.1.0", body.GetProperty("version").GetString());
        // Sans deviceId ni verrou partagé à annoncer/publier/terminer : tout le reste est null (jamais omis - System.Text.Json
        // sérialise les propriétés null par défaut, contrairement à leur absence).
        Assert.True(body.GetProperty("deviceId").ValueKind == JsonValueKind.Null);
        Assert.True(body.GetProperty("lockAnnounce").ValueKind == JsonValueKind.Null);
        Assert.True(body.GetProperty("lockPublish").ValueKind == JsonValueKind.Null);
        Assert.True(body.GetProperty("lockComplete").ValueKind == JsonValueKind.Null);
        Assert.False(body.GetProperty("active").GetBoolean()); // « l'élève est devant ce PC » : faux par défaut
        Assert.Equal(new[] { "active", "deviceId", "lockAnnounce", "lockComplete", "lockPublish", "state", "version" }, body.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray()); // rien d'autre
    }

    [Fact]
    public async Task Sync_verrou_partage_poste_deviceId_et_les_champs_lock_renseignes()
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK, """{"serverTime":"2026-09-28T15:25:00.000Z","lockEnabled":true,"pausedUntil":null,"request":null}"""));
        await client.SyncAsync("locked", "0.1.0", deviceId: "pcA", announceSessionId: "s1");
        var announce = ParseBody(Assert.Single(handler.Calls).Body);
        Assert.Equal("pcA", announce.GetProperty("deviceId").GetString());
        Assert.Equal("s1", announce.GetProperty("lockAnnounce").GetProperty("sessionId").GetString());
        Assert.True(announce.GetProperty("lockPublish").ValueKind == JsonValueKind.Null);
        Assert.True(announce.GetProperty("lockComplete").ValueKind == JsonValueKind.Null);

        handler.Calls.Clear();
        await client.SyncAsync("locked", "0.1.0", deviceId: "pcA", publishSessionId: "s1", publishExerciseUrl: "https://nemo.test/exercise/abc");
        var publish = ParseBody(Assert.Single(handler.Calls).Body);
        Assert.Equal("s1", publish.GetProperty("lockPublish").GetProperty("sessionId").GetString());
        Assert.Equal("https://nemo.test/exercise/abc", publish.GetProperty("lockPublish").GetProperty("exerciseUrl").GetString());

        handler.Calls.Clear();
        await client.SyncAsync("locked", "0.1.0", deviceId: "pcA", completeSessionId: "s1");
        var complete = ParseBody(Assert.Single(handler.Calls).Body);
        Assert.Equal("s1", complete.GetProperty("lockComplete").GetProperty("sessionId").GetString());
    }

    [Fact]
    public async Task Sync_lit_activeLock_dans_la_reponse()
    {
        var (client, _) = Make(_ => Json(HttpStatusCode.OK,
            """{"serverTime":"2026-09-28T15:25:00.000Z","lockEnabled":true,"pausedUntil":null,"request":null,"activeLock":{"sessionId":"s1","exerciseUrl":"https://nemo.test/exercise/abc","completedAt":null,"isLeader":false}}"""));
        var response = await client.SyncAsync("locked", "0.1.0", deviceId: "pcB");
        Assert.NotNull(response.ActiveLock);
        Assert.Equal("s1", response.ActiveLock!.SessionId);
        Assert.Equal("https://nemo.test/exercise/abc", response.ActiveLock.ExerciseUrl);
        Assert.Null(response.ActiveLock.CompletedAt);
        Assert.False(response.ActiveLock.IsLeader);
    }

    [Fact]
    public async Task Sync_sans_demande_donne_request_null_et_relit_les_reglages()
    {
        var (client, _) = Make(_ => Json(HttpStatusCode.OK, """{"serverTime":"2026-09-28T15:25:00.000Z","lockEnabled":true,"pausedUntil":null,"request":null}"""));
        var response = await client.SyncAsync("idle", "0.1.0");

        Assert.Null(response.Request);
        Assert.True(response.LockEnabled);
        Assert.Null(response.PausedUntil);
        Assert.Equal(new DateTimeOffset(2026, 9, 28, 15, 25, 0, TimeSpan.Zero), response.ServerTime);
    }

    [Fact]
    public async Task Sync_lit_une_vraie_demande_et_les_reglages_du_verrouillage()
    {
        var (client, _) = Make(_ => Json(HttpStatusCode.OK, SyncWithRequestJson));
        var response = await client.SyncAsync("idle", "0.1.0");

        Assert.False(response.LockEnabled);
        Assert.Equal(new DateTimeOffset(2026, 9, 29, 22, 0, 0, TimeSpan.Zero), response.PausedUntil);
        var request = Assert.IsType<NemoPc.Core.Models.RemoteStartRequest>(response.Request);
        Assert.Equal("abcdef0123456789", request.Id);
        Assert.Equal(45, request.Minutes);
        Assert.Equal("Maths", request.Subject);
        Assert.True(request.Lock);
        Assert.Equal(new DateTimeOffset(2026, 9, 28, 15, 24, 58, TimeSpan.Zero), request.RequestedAt);
    }

    [Fact]
    public async Task Sync_lit_une_demande_sans_matiere_et_sans_verrou()
    {
        var (client, _) = Make(_ => Json(HttpStatusCode.OK,
            """{"serverTime":"2026-09-28T15:25:00.000Z","lockEnabled":true,"pausedUntil":null,"request":{"id":"r1","minutes":20,"subject":null,"lock":false,"requestedAt":"2026-09-28T15:24:58.000Z"}}"""));
        var request = (await client.SyncAsync("idle", "0.1.0")).Request!;

        Assert.Null(request.Subject);
        Assert.False(request.Lock);
        Assert.Equal(20, request.Minutes);
    }

    [Fact]
    public async Task Sync_d_un_serveur_qui_ne_dit_rien_du_verrouillage_laisse_le_verrou_eteint()
    {
        // Sans lockEnabled dans la réponse : verrou éteint (facultatif, éteint par défaut), pas de pause.
        var (client, _) = Make(_ => Json(HttpStatusCode.OK, """{"serverTime":"2026-09-28T15:25:00.000Z"}"""));
        var response = await client.SyncAsync("idle", "0.1.0");

        Assert.False(response.LockEnabled);
        Assert.Null(response.PausedUntil);
        Assert.Null(response.Request);
    }

    [Fact]
    public async Task Sync_erreurs_jeton_refuse_panne_reseau_serveur_en_panne_et_reponse_illisible()
    {
        var (unauthorized, _) = Make(_ => Json(HttpStatusCode.Unauthorized, """{"error":"Jeton invalide."}"""));
        var ex401 = await Assert.ThrowsAsync<NemoApiException>(() => unauthorized.SyncAsync("idle", "0.1.0"));
        Assert.Equal(401, ex401.Status);
        Assert.Equal("Jeton invalide.", ex401.Message);

        var (down, _) = Make(_ => throw new HttpRequestException("Connexion refusée"));
        var ex0 = await Assert.ThrowsAsync<NemoApiException>(() => down.SyncAsync("idle", "0.1.0"));
        Assert.Equal(0, ex0.Status);

        var (broken, _) = Make(_ => Json(HttpStatusCode.InternalServerError, "<html>oups</html>"));
        var ex500 = await Assert.ThrowsAsync<NemoApiException>(() => broken.SyncAsync("idle", "0.1.0"));
        Assert.Equal(500, ex500.Status);

        var (garbage, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>maintenance</html>") });
        var exJson = await Assert.ThrowsAsync<NemoApiException>(() => garbage.SyncAsync("idle", "0.1.0"));
        Assert.Contains("illisible", exJson.Message);
    }

    [Fact]
    public async Task Ack_started_poste_l_id_et_l_etat_avec_le_jeton()
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK, """{"ok":true}"""));
        await client.AckAsync("abcdef0123456789", "started", null, null);

        var call = Assert.Single(handler.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal("https://nemo.test/api/pc/ack", call.Url);
        Assert.Equal("Bearer nm_tok", call.Auth);
        var body = ParseBody(call.Body);
        Assert.Equal("abcdef0123456789", body.GetProperty("id").GetString());
        Assert.Equal("started", body.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("reason").ValueKind);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("detail").ValueKind);
    }

    [Fact]
    public async Task Ack_refused_joint_la_raison_et_le_detail()
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK, """{"ok":true}"""));
        await client.AckAsync("r1", "refused", "error", "WebView2 pas prêt après 20 s.");

        var body = ParseBody(Assert.Single(handler.Calls).Body);
        Assert.Equal("r1", body.GetProperty("id").GetString());
        Assert.Equal("refused", body.GetProperty("state").GetString());
        Assert.Equal("error", body.GetProperty("reason").GetString());
        Assert.Equal("WebView2 pas prêt après 20 s.", body.GetProperty("detail").GetString()); // les accents font l'aller-retour
    }

    [Fact]
    public async Task Ack_un_non_du_serveur_ou_une_erreur_est_une_exception()
    {
        var (no, _) = Make(_ => Json(HttpStatusCode.OK, """{"ok":false}"""));
        await Assert.ThrowsAsync<NemoApiException>(() => no.AckAsync("r1", "started", null, null));

        var (missing, _) = Make(_ => Json(HttpStatusCode.NotFound, """{"error":"Demande introuvable."}"""));
        var ex404 = await Assert.ThrowsAsync<NemoApiException>(() => missing.AckAsync("r1", "started", null, null));
        Assert.Equal(404, ex404.Status);
        Assert.Equal("Demande introuvable.", ex404.Message);

        var (down, _) = Make(_ => throw new HttpRequestException("Connexion refusée"));
        var ex0 = await Assert.ThrowsAsync<NemoApiException>(() => down.AckAsync("r1", "started", null, null));
        Assert.Equal(0, ex0.Status);
    }

    [Fact]
    public async Task PlanConfig_lit_l_interrupteur_et_la_pause_du_verrouillage()
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK,
            """{"settings":{"warnLeadMinutes":5,"minRemainingToStartMinutes":5,"lockMaxDurationMinutes":95,"planTrustMaxAgeHours":24,"timetableReliableMaxAgeHours":48,"lockEnabled":false,"pausedUntil":"2026-09-29T22:00:00.000Z"}}"""));
        var settings = (await client.GetPlanConfigAsync()).Settings;

        Assert.Equal("https://nemo.test/api/plan/config", Assert.Single(handler.Calls).Url);
        Assert.False(settings.LockEnabled);
        Assert.Equal(new DateTimeOffset(2026, 9, 29, 22, 0, 0, TimeSpan.Zero), settings.PausedUntil);
        Assert.Equal(95, settings.LockMaxDurationMinutes);
    }

    [Fact]
    public async Task PlanConfig_d_un_serveur_sans_ces_champs_laisse_le_verrou_eteint()
    {
        var (client, _) = Make(_ => Json(HttpStatusCode.OK,
            """{"settings":{"warnLeadMinutes":5,"minRemainingToStartMinutes":5,"lockMaxDurationMinutes":95,"planTrustMaxAgeHours":24,"timetableReliableMaxAgeHours":48}}"""));
        var settings = (await client.GetPlanConfigAsync()).Settings;

        Assert.False(settings.LockEnabled); // facultatif et éteint par défaut (contrats §1)
        Assert.Null(settings.PausedUntil);
    }

    [Fact]
    public async Task SetLockEnabled_allume_envoie_le_seul_reglage_et_leve_la_suspension()
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.OK, """{"settings":{"lockEnabled":true,"pausedUntil":null}}"""));
        var settings = (await client.SetLockEnabledAsync(true)).Settings;

        var call = Assert.Single(handler.Calls);
        Assert.Equal(HttpMethod.Put, call.Method);
        Assert.Equal("https://nemo.test/api/plan/config", call.Url);
        Assert.Equal("""{"settings":{"lockEnabled":true,"pausedUntil":null}}""", call.Body);
        Assert.True(settings.LockEnabled);
    }

    [Fact]
    public async Task SetLockEnabled_eteint_sans_toucher_a_la_suspension_et_dit_le_refus_du_serveur()
    {
        var (client, handler) = Make(_ => Json(HttpStatusCode.BadRequest, """{"error":"Le PC est verrouillé en ce moment : attends la fin de la session."}"""));
        var ex = await Assert.ThrowsAsync<NemoApiException>(() => client.SetLockEnabledAsync(false));

        Assert.Equal("""{"settings":{"lockEnabled":false}}""", Assert.Single(handler.Calls).Body);
        Assert.Equal(400, ex.Status);
        Assert.Contains("verrouillé en ce moment", ex.Message);
    }
}
