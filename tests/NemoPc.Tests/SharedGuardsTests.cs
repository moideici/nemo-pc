using System.Net;
using System.Text;
using NemoPc.Core.Api;
using NemoPc.Core.Locking;
using NemoPc.Core.Models;
using NemoPc.Core.Scheduling;
using NemoPc.Core.Storage;
using static NemoPc.Tests.TestData;

namespace NemoPc.Tests;

public class SharedGuardsTests : IDisposable
{
    private static readonly HttpRequestOptionsKey<CancellationToken> CtKey = new("ct");

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _respond;
        public List<(string Url, string Body)> Calls { get; } = new();
        public FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) => _respond = respond;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request.RequestUri!.ToString(), body));
            request.Options.Set(CtKey, ct);
            return await _respond(request);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (NemoApiClient, FakeHandler) Make(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        MakeAsync(r => Task.FromResult(respond(r)));

    private static (NemoApiClient, FakeHandler) MakeAsync(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond)
    {
        var handler = new FakeHandler(respond);
        return (new NemoApiClient(new HttpClient(handler), new AppConfig("https://nemo.test", "nm_tok")), handler);
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nemo-guards-" + Guid.NewGuid().ToString("N"));
    private StateStore NewState() => new(Path.Combine(_dir, "state.json"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static readonly DateTimeOffset EndsAt = Now.AddMinutes(40);

    // ---- bail ----

    [Fact]
    public async Task Bail_accorde_on_verrouille_et_le_corps_suit_le_contrat()
    {
        var (api, h) = Make(_ => Json(HttpStatusCode.OK, """{"granted":true,"holder":{"device":"pc","deviceId":"d1"},"until":"2026-09-28T16:05:00Z"}"""));
        var r = await LockLease.AcquireAsync(api, "s1", "d1", EndsAt);
        Assert.Equal(LeaseOutcome.Granted, r.Outcome);
        Assert.True(r.ShouldLock);
        var call = Assert.Single(h.Calls);
        Assert.Equal("https://nemo.test/api/lock/lease", call.Url);
        Assert.Contains("\"sessionId\":\"s1\"", call.Body);
        Assert.Contains("\"device\":\"pc\"", call.Body);
        Assert.Contains("\"deviceId\":\"d1\"", call.Body);
        Assert.Contains("\"endsAt\":\"2026-09-28T16:05:00", call.Body);
    }

    [Theory]
    [InlineData("phone", "Le verrou est déjà actif sur le téléphone")]
    [InlineData("pc", "Le verrou est déjà actif sur le PC")]
    public async Task Bail_refuse_on_ne_verrouille_pas_et_on_dit_ou(string device, string message)
    {
        var (api, _) = Make(_ => Json(HttpStatusCode.OK, "{\"granted\":false,\"holder\":{\"device\":\"" + device + "\",\"deviceId\":\"x\"},\"until\":\"2026-09-28T16:05:00Z\"}"));
        var r = await LockLease.AcquireAsync(api, "s1", "d1", EndsAt);
        Assert.Equal(LeaseOutcome.Denied, r.Outcome);
        Assert.False(r.ShouldLock);
        Assert.Equal(message, r.DeniedMessage);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(500)]
    [InlineData(401)]
    public async Task Bail_route_absente_ou_erreur_on_ne_verrouille_pas(int status)
    {
        var (api, _) = Make(_ => Json((HttpStatusCode)status, """{"error":"nope"}"""));
        var r = await LockLease.AcquireAsync(api, "s1", "d1", EndsAt);
        Assert.Equal(LeaseOutcome.Fallback, r.Outcome);
        Assert.False(r.ShouldLock);
    }

    [Fact]
    public async Task Bail_serveur_injoignable_ou_reponse_sans_champ_on_ne_verrouille_pas()
    {
        var (down, _) = Make((HttpRequestMessage _) => throw new HttpRequestException("réseau coupé"));
        Assert.False((await LockLease.AcquireAsync(down, "s1", "d1", EndsAt)).ShouldLock);

        var (odd, _) = Make(_ => Json(HttpStatusCode.OK, "{}"));
        var r = await LockLease.AcquireAsync(odd, "s1", "d1", EndsAt);
        Assert.Equal(LeaseOutcome.Fallback, r.Outcome);

        var (html, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") });
        Assert.False((await LockLease.AcquireAsync(html, "s1", "d1", EndsAt)).ShouldLock);
    }

    [Fact]
    public async Task Bail_accorde_sans_echeance_ne_verrouille_pas_mais_reste_a_rendre()
    {
        var (api, _) = Make(_ => Json(HttpStatusCode.OK, """{"granted":true}"""));
        var r = await LockLease.AcquireAsync(api, "s1", "d1", EndsAt);
        Assert.False(r.ShouldLock);
        Assert.True(r.Acquired);
    }

    private static LockSession Session30(DateTimeOffset start) =>
        new(new PlanSession { Id = "s1", StartsAt = start, EndsAt = start.AddMinutes(30), Minutes = 30 }, start);

    [Fact]
    public async Task Bail_plus_court_que_demande_est_accepte_tel_quel_et_ne_rallonge_jamais()
    {
        var (api, _) = Make(_ => Json(HttpStatusCode.OK, "{\"granted\":true,\"until\":\"" + Now.AddMinutes(12).ToString("O") + "\"}"));
        var r = await LockLease.AcquireAsync(api, "s1", "d1", Now.AddMinutes(30));
        Assert.True(r.ShouldLock);
        var session = Session30(Now);
        Assert.True(session.ApplyLease(r.Until, Now));
        Assert.Equal(Now.AddMinutes(12), session.EndsAt);
        // Un bail plus long ne prolonge pas la séance de 30 minutes.
        var longer = Session30(Now);
        Assert.True(longer.ApplyLease(Now.AddMinutes(40), Now));
        Assert.Equal(Now.AddMinutes(30), longer.EndsAt);
        // Échéance déjà passée : pas de verrou.
        Assert.False(Session30(Now).ApplyLease(Now.AddMinutes(-1), Now));
        // Une seconde échéance plus lointaine (reprise, horloge changée) ne rallonge rien.
        var again = Session30(Now);
        Assert.True(again.ApplyLease(Now.AddMinutes(10), Now));
        again.ApplyLease(Now.AddMinutes(25), Now.AddMinutes(1));
        Assert.Equal(Now.AddMinutes(10), again.EndsAt);
    }

    [Fact]
    public async Task Signe_de_vie_perdu_en_cours_de_route_rend_la_main()
    {
        var calls = 0;
        var (api, _) = Make(_ => ++calls < 3 ? Json(HttpStatusCode.OK, """{"ok":true}""") : Json(HttpStatusCode.InternalServerError, "{}"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.False(await LockHeartbeat.RunAsync(api, "s1", "d1", cts.Token, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(5)));
        Assert.Equal(3 + LockHeartbeat.Retries, calls);
    }

    [Fact]
    public async Task Signe_de_vie_une_micro_coupure_ne_libere_pas()
    {
        var calls = 0;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var (api, _) = Make(_ =>
        {
            if (++calls == 4) cts.Cancel();
            return calls == 1 ? Json(HttpStatusCode.InternalServerError, "{}") : Json(HttpStatusCode.OK, """{"ok":true}""");
        });
        Assert.True(await LockHeartbeat.RunAsync(api, "s1", "d1", cts.Token, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(5)));
        Assert.Equal(4, calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"ok":false}""")]
    [InlineData(HttpStatusCode.Forbidden, "{}")]
    public async Task Signe_de_vie_refuse_libere_au_premier_essai(HttpStatusCode code, string body)
    {
        var calls = 0;
        var (api, _) = Make(_ => { calls++; return Json(code, body); });
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.False(await LockHeartbeat.RunAsync(api, "s1", "d1", cts.Token, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(5)));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Bail_delai_depasse_pas_de_verrou_sans_attendre()
    {
        var (api, _) = MakeAsync(async r => { await Task.Delay(TimeSpan.FromSeconds(30), r.Options.TryGetValue(CtKey, out var ct) ? ct : default); return Json(HttpStatusCode.OK, """{"granted":false}"""); });
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var r = await LockLease.AcquireAsync(api, "s1", "d1", EndsAt, TimeSpan.FromMilliseconds(150));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3));
        Assert.Equal(LeaseOutcome.Fallback, r.Outcome);
    }

    [Fact]
    public async Task Liberation_envoie_le_bail_et_ne_leve_jamais()
    {
        var (api, h) = Make(_ => Json(HttpStatusCode.OK, """{"released":true}"""));
        Assert.True(await LockLease.ReleaseAsync(api, "s1", "d1"));
        Assert.Equal("https://nemo.test/api/lock/release", h.Calls[0].Url);
        Assert.Contains("\"sessionId\":\"s1\"", h.Calls[0].Body);

        var (gone, _) = Make(_ => Json(HttpStatusCode.NotFound, "{}"));
        Assert.False(await LockLease.ReleaseAsync(gone, "s1", "d1"));
        var (down, _) = Make((HttpRequestMessage _) => throw new HttpRequestException("x"));
        Assert.False(await LockLease.ReleaseAsync(down, "s1", "d1"));
    }

    // ---- sorties d'urgence ----

    [Fact]
    public async Task Urgence_accordee_par_le_serveur_et_le_compteur_local_suit()
    {
        var state = NewState();
        var (api, h) = Make(_ => Json(HttpStatusCode.OK, """{"allowed":true,"usedToday":1,"remaining":1,"until":"2026-09-28T15:30:00Z"}"""));
        var o = await EmergencyExits.UseAsync(api, state, "d1", "focus-1", Now);
        Assert.Equal(EmergencyKind.Granted, o.Kind);
        Assert.Equal(5, o.Minutes);
        Assert.Equal(1, o.Remaining);
        Assert.Equal(1, state.FocusBypassRemaining(Now));
        Assert.Equal("https://nemo.test/api/emergency/use", h.Calls[0].Url);
        Assert.Contains("\"deviceId\":\"d1\"", h.Calls[0].Body);
        Assert.Contains("\"sessionId\":\"focus-1\"", h.Calls[0].Body);
    }

    [Fact]
    public async Task Urgence_refusee_par_le_serveur_meme_si_le_local_en_aurait_donne()
    {
        var state = NewState();
        var (api, _) = Make(_ => Json(HttpStatusCode.OK, """{"allowed":false,"usedToday":2,"remaining":0}"""));
        var o = await EmergencyExits.UseAsync(api, state, "d1", null, Now);
        Assert.Equal(EmergencyKind.Denied, o.Kind);
        Assert.False(o.Allowed);
        Assert.Equal("Tu as déjà utilisé tes 2 sorties d'urgence aujourd'hui sur tes appareils", EmergencyOutcome.DeniedMessage);
        Assert.Equal(2, state.FocusBypassRemaining(Now)); // rien consommé localement
    }

    [Theory]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(500)]
    public async Task Urgence_serveur_en_erreur_ou_route_absente_repli_sur_le_compteur_local(int status)
    {
        var state = NewState();
        var (api, _) = Make(_ => Json((HttpStatusCode)status, "{}"));
        Assert.Equal(EmergencyKind.GrantedLocal, (await EmergencyExits.UseAsync(api, state, "d1", null, Now)).Kind);
        Assert.Equal(EmergencyKind.GrantedLocal, (await EmergencyExits.UseAsync(api, state, "d1", null, Now)).Kind);
        var third = await EmergencyExits.UseAsync(api, state, "d1", null, Now);
        Assert.Equal(EmergencyKind.DeniedLocal, third.Kind); // jamais piégé, mais pas de sorties infinies hors ligne
    }

    [Fact]
    public async Task Urgence_injoignable_ou_delai_depasse_repli_local()
    {
        var state = NewState();
        var (down, _) = Make((HttpRequestMessage _) => throw new HttpRequestException("x"));
        Assert.True((await EmergencyExits.UseAsync(down, state, "d1", null, Now)).Allowed);

        var (slow, _) = MakeAsync(async r => { await Task.Delay(TimeSpan.FromSeconds(30), r.Options.TryGetValue(CtKey, out var ct) ? ct : default); return Json(HttpStatusCode.OK, """{"allowed":false}"""); });
        var o = await EmergencyExits.UseAsync(slow, state, "d1", null, Now, TimeSpan.FromMilliseconds(150));
        Assert.Equal(EmergencyKind.GrantedLocal, o.Kind);
    }

    [Fact]
    public async Task Urgence_idempotente_cote_client_meme_couple_deviceId_sessionId()
    {
        // Le serveur est idempotent sur (deviceId, sessionId) : deux appels identiques portent exactement le même couple.
        var state = NewState();
        var (api, h) = Make(_ => Json(HttpStatusCode.OK, """{"allowed":true,"usedToday":1,"remaining":1}"""));
        await EmergencyExits.UseAsync(api, state, "d1", "focus-202609281525", Now);
        await EmergencyExits.UseAsync(api, state, "d1", "focus-202609281525", Now);
        Assert.Equal(h.Calls[0].Body, h.Calls[1].Body);
    }

    [Fact]
    public async Task Restant_affiche_serveur_sinon_local()
    {
        var state = NewState();
        state.TryUseFocusBypass(Now);
        var (api, h) = Make(_ => Json(HttpStatusCode.OK, """{"usedToday":2,"max":2,"minutes":5,"remaining":0}"""));
        Assert.Equal(0, await EmergencyExits.RemainingAsync(api, state, Now));
        Assert.Equal("https://nemo.test/api/emergency", h.Calls[0].Url);
        var (gone, _) = Make(_ => Json(HttpStatusCode.NotFound, "{}"));
        Assert.Equal(1, await EmergencyExits.RemainingAsync(gone, state, Now));
    }

    // ---- planning non fiable ----

    [Fact]
    public void Planning_non_fiable_message_du_serveur_sinon_phrase_selon_la_raison()
    {
        Assert.Null(PlanReliability.Message(PlanOf(true)));
        Assert.Null(PlanReliability.Message(null));
        var withMessage = PlanOf(false) with { ReliableReason = "timetable-stale", ReliableMessage = " Ton emploi du temps est trop ancien. " };
        Assert.Equal("Ton emploi du temps est trop ancien.", PlanReliability.Message(withMessage));
        Assert.Contains("indisponible", PlanReliability.Message(PlanOf(false) with { ReliableReason = "timetable-unavailable" }));
        Assert.NotNull(PlanReliability.Message(PlanOf(false))); // ancien serveur : sans champs, jamais de silence
    }

    [Fact]
    public void Plan_lit_les_nouveaux_champs_et_reste_compatible_sans()
    {
        var json = PlanJson.Replace("\"reliable\": true", "\"reliable\": false, \"reliableReason\": \"no-timetable\", \"reliableMessage\": \"Aucun emploi du temps.\"");
        var plan = Plan.Parse(json);
        Assert.Equal("no-timetable", plan.ReliableReason);
        Assert.Equal("Aucun emploi du temps.", plan.ReliableMessage);
        var old = Plan.Parse(PlanJson);
        Assert.Null(old.ReliableMessage);
        Assert.Null(old.Timetable.AgeHours);
    }
}
