using System.Net;
using System.Text;
using NemoPc.Core.Api;
using NemoPc.Core.Storage;

namespace NemoPc.Tests;

/// <summary>Le créneau partagé entre appareils (téléphone + PC, voir SharedSlots.cs et nemo-https slotClaim.js) : une génération par créneau.</summary>
public class SharedSlotsTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public List<(string Method, string Url, string Body)> Calls { get; } = new();
        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request.Method.Method, request.RequestUri!.ToString(), body));
            return _respond(request);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (NemoApiClient, FakeHandler) Make(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new FakeHandler(respond);
        return (new NemoApiClient(new HttpClient(handler), new AppConfig("https://nemo.test", "nm_tok")), handler);
    }

    private static SlotResponse State(string? role, string? url = null, bool done = false, string? building = null) =>
        new("s1", role, url, done, null, building is null ? null : new SlotBuilding(building, false));

    [Fact]
    public void Les_deux_bloques_une_seule_seance()
    {
        const string slot = "https://nemo.test/exercise/0123456789abcdef", local = "https://nemo.test/exercise/fedcba9876543210";
        var ready = State("ready", slot);
        var waiter = State("waiter", building: "phone");
        // La séance du créneau passe avant celle gardée sur le PC ; un lien demandé explicitement reste.
        Assert.Equal((slot, false), SlotPolicy.ForLock(ready, null, local, false));
        Assert.Equal((local, false), SlotPolicy.ForLock(ready, local, local, false));
        // Le téléphone l'écrit : attendre, ne rien générer (sauf si une préparation de ce PC suit déjà, ou s'il a la sienne).
        Assert.Equal(((string?)null, true), SlotPolicy.ForLock(waiter, null, null, false));
        Assert.Equal(((string?)null, false), SlotPolicy.ForLock(waiter, null, null, true));
        Assert.Equal((local, false), SlotPolicy.ForLock(waiter, null, local, false));
        // Personne (ou serveur muet) : ce PC l'écrit, téléphone éteint ou non.
        Assert.Equal(((string?)null, false), SlotPolicy.ForLock(State("builder"), null, null, false));
        Assert.Equal(((string?)null, false), SlotPolicy.ForLock(null, null, null, false));
    }

    [Fact]
    public void Un_seul_appareil_genere_les_autres_ouvrent_son_lien()
    {
        Assert.Equal(SlotActionKind.Build, SlotPolicy.Decide(State("builder")).Kind);
        var wait = SlotPolicy.Decide(State("waiter", building: "phone"));
        Assert.Equal(SlotActionKind.Wait, wait.Kind);
        Assert.Equal("le téléphone", SlotPolicy.DeviceLabel(wait.Device));
        var open = SlotPolicy.Decide(State("ready", "https://nemo.test/exercise/0123456789abcdef"));
        Assert.Equal(SlotActionKind.Open, open.Kind);
        Assert.Equal("https://nemo.test/exercise/0123456789abcdef", open.Url);
        Assert.Equal(SlotActionKind.Skip, SlotPolicy.Decide(State("done", done: true) with { Confirmed = true, SinceConfirmedMs = 1000 }).Kind);
        Assert.Equal(SlotActionKind.Build, SlotPolicy.Decide(null).Kind); // serveur absent : comme avant
    }

    [Fact]
    public void Un_creneau_fait_sans_confirmation_ne_dispense_pas_du_verrou()
    {
        // Revue sécurité tour 3 (C1) : POST /api/slot/done de l'élève (sans séance confirmée) marquait le créneau « fait » et le PC ne verrouillait plus.
        Assert.Equal(SlotActionKind.Build, SlotPolicy.Decide(State("done", done: true)).Kind);
        Assert.Equal(SlotActionKind.Build, SlotPolicy.Decide(State("done", done: true) with { Confirmed = false }).Kind);
        var withLink = SlotPolicy.Decide(State("done", "https://nemo.test/exercise/0123456789abcdef", done: true));
        Assert.Equal(SlotActionKind.Open, withLink.Kind);
        // Confirmé mais sans horodatage serveur : pas une fin confirmée exploitable.
        Assert.Equal(SlotActionKind.Build, SlotPolicy.Decide(State("done", done: true) with { Confirmed = true }).Kind);
    }

    [Fact]
    public void Avant_chaque_appareil_generait_maintenant_un_seul()
    {
        var phoneBuilds = State("waiter", building: "phone");
        Assert.Equal(SlotActionKind.Build, SlotPolicy.DecideBefore(phoneBuilds).Kind);
        Assert.Equal(SlotActionKind.Wait, SlotPolicy.Decide(phoneBuilds).Kind);
        Assert.False(SlotPolicy.WaitedTooLong(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch + SlotPolicy.WaitMax - TimeSpan.FromSeconds(1)));
        Assert.True(SlotPolicy.WaitedTooLong(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch + SlotPolicy.WaitMax));
        Assert.True(SlotPolicy.BeatInterval < TimeSpan.FromSeconds(150), "le signe de vie arrive avant que le serveur détrône");
    }

    [Fact]
    public async Task Reclamer_envoie_le_creneau_l_appareil_et_pc()
    {
        var (api, handler) = Make(_ => Json(HttpStatusCode.OK, """{"sessionId":"s1","role":"waiter","exerciseUrl":null,"done":false,"building":{"device":"phone","mine":false}}"""));
        var state = await Slots.ClaimAsync(api, "s1", "pc-1");
        Assert.Equal("waiter", state!.Role);
        Assert.Equal("phone", state.Building!.Device);
        Assert.Equal(("POST", "https://nemo.test/api/slot/claim"), (handler.Calls[0].Method, handler.Calls[0].Url));
        Assert.Contains("\"device\":\"pc\"", handler.Calls[0].Body);
        Assert.Contains("\"deviceId\":\"pc-1\"", handler.Calls[0].Body);
    }

    [Fact]
    public async Task Serveur_pas_a_jour_ou_en_panne_null_jamais_d_exception()
    {
        var (old, _) = Make(_ => Json(HttpStatusCode.NotFound, """{"error":"Not found"}"""));
        Assert.Null(await Slots.ClaimAsync(old, "s1", "pc-1"));
        Assert.Null(await Slots.GetAsync(old, "s1", "pc-1"));
        await Slots.ReleaseAsync(old, "s1", "pc-1");
        var (down, _) = Make(_ => throw new HttpRequestException("réseau coupé"));
        Assert.Null(await Slots.DoneAsync(down, "s1", "pc-1"));
        Assert.Null(await Slots.PublishAsync(down, "s1", "pc-1", "https://nemo.test/exercise/0123456789abcdef"));
    }

    [Fact]
    public async Task Bail_refuse_pour_un_creneau_deja_fait_message_dedie_et_manual_transmis()
    {
        var (api, handler) = Make(_ => Json(HttpStatusCode.OK, """{"granted":false,"done":true,"confirmed":true,"doneBy":"ph-1","holder":null,"until":null}"""));
        var lease = await LockLease.AcquireAsync(api, "s1", "pc-1", DateTimeOffset.Now.AddMinutes(30));
        Assert.False(lease.ShouldLock);
        Assert.True(lease.Done);
        Assert.Contains("déjà faite", lease.DeniedMessage);
        Assert.DoesNotContain("manual", handler.Calls[0].Body);
        await LockLease.AcquireAsync(api, "s1", "pc-1", DateTimeOffset.Now.AddMinutes(30), manual: true);
        Assert.Contains("\"manual\":true", handler.Calls[1].Body);
        Assert.Equal("Le verrou est déjà actif sur le téléphone", new LeaseResult(LeaseOutcome.Denied, "phone").DeniedMessage);
    }

    [Fact]
    public async Task Bail_refuse_pour_un_creneau_fait_SANS_confirmation_on_ne_verrouille_pas()
    {
        // Revue sécurité tour 3 (C1) : vieux serveur (ou fin annoncée par l'élève) : « done » sans « confirmed » : jamais de verrou (la séance s'ouvre sans verrou).
        var (api, _) = Make(_ => Json(HttpStatusCode.OK, """{"granted":false,"done":true,"doneBy":"ph-1","holder":null,"until":null}"""));
        var lease = await LockLease.AcquireAsync(api, "s1", "pc-1", DateTimeOffset.Now.AddMinutes(30));
        Assert.False(lease.ShouldLock);
        Assert.False(lease.Done);
        var (api2, _) = Make(_ => Json(HttpStatusCode.OK, """{"granted":false,"done":true,"confirmed":false,"holder":null,"until":null}"""));
        Assert.False((await LockLease.AcquireAsync(api2, "s1", "pc-1", DateTimeOffset.Now.AddMinutes(30))).ShouldLock);
        // Bail tenu par un autre appareil (pas « fait ») : refus inchangé.
        var (api3, _) = Make(_ => Json(HttpStatusCode.OK, """{"granted":false,"holder":{"device":"phone","deviceId":"ph-1"},"until":null}"""));
        Assert.False((await LockLease.AcquireAsync(api3, "s1", "pc-1", DateTimeOffset.Now.AddMinutes(30))).ShouldLock);
    }

    [Fact]
    public void Le_creneau_part_dans_la_commande_et_dans_l_appel_du_brief_sans_deplacer_la_fin()
    {
        var prompt = NemoPc.ClaudeBuildPrompt.BuildCommandPromptText(NemoPc.Core.Models.BuildReason.FreeNormal, 30, DateTimeOffset.Now, null, slot: " 2026-10-25T17:00 ");
        Assert.StartsWith("/nemo:nemo-prompt-full minutes:30 appareil:pc creneau:2026-10-25T17:00\n\n", prompt);
        Assert.Contains("prepare_full_session({\"minutes\":30,\"device\":\"pc\",\"slot\":\"2026-10-25T17:00\"})", prompt);
        Assert.EndsWith("Précisions éventuelles : ", prompt);
        var plain = NemoPc.ClaudeBuildPrompt.BuildCommandPromptText(NemoPc.Core.Models.BuildReason.FreeNormal, 30, DateTimeOffset.Now, null);
        Assert.Equal(plain, NemoPc.ClaudeBuildPrompt.BuildCommandPromptText(NemoPc.Core.Models.BuildReason.FreeNormal, 30, DateTimeOffset.Now, null, slot: "  "));
        Assert.DoesNotContain("creneau", plain);
        Assert.DoesNotContain("slot", plain);
    }
}
