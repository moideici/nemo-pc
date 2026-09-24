using System.Net;
using System.Text;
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
}
