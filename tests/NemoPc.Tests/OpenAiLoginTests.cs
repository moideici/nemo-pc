using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using NemoPc.Core.Ai;

namespace NemoPc.Tests;

/// <summary>Connexion ChatGPT par navigateur et renouvellement : tout contre de faux serveurs, jamais auth.openai.com.</summary>
public class OpenAiLoginTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private const string TokenBody = """{"access_token":"a.b.c","refresh_token":"r1"}""";

    private static OpenAiBrowserLogin Start(FakeHandler handler) => OpenAiBrowserLogin.Start(new OpenAiDeviceAuth(new HttpClient(handler)), ports: [0], clock: () => Now);

    private static async Task<(int Status, string Body)> Get(OpenAiBrowserLogin login, string pathAndQuery, string? host = null)
    {
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{login.Port}{pathAndQuery}");
        if (host is not null) request.Headers.Host = host;
        using var response = await client.SendAsync(request);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static Dictionary<string, string> Query(string url) =>
        System.Web.HttpUtility.ParseQueryString(new Uri(url).Query).AllKeys.ToDictionary(k => k!, k => System.Web.HttpUtility.ParseQueryString(new Uri(url).Query)[k]!);

    [Fact]
    public void Adresse_d_autorisation_conforme_au_cli_codex()
    {
        using var login = Start(new FakeHandler());
        var uri = new Uri(login.AuthorizeUrl);
        Assert.Equal("https://auth.openai.com/oauth/authorize", uri.GetLeftPart(UriPartial.Path));
        var q = Query(login.AuthorizeUrl);
        Assert.Equal("code", q["response_type"]);
        Assert.Equal("app_EMoamEEZ73f0CkXaXp7hrann", q["client_id"]);
        Assert.Equal($"http://127.0.0.1:{login.Port}/auth/callback", q["redirect_uri"]);
        Assert.Equal("openid profile email offline_access api.connectors.read api.connectors.invoke", q["scope"]);
        Assert.Equal("S256", q["code_challenge_method"]);
        Assert.Equal("true", q["id_token_add_organizations"]);
        Assert.Equal("true", q["codex_cli_simplified_flow"]);
        Assert.Equal("codex_cli_rs", q["originator"]);
        Assert.Equal(43, q["state"].Length);
        Assert.Equal(43, q["code_challenge"].Length);
    }

    [Fact]
    public void Defi_pkce_sha256_en_base64_url()
    {
        // Exemple de la RFC 7636, annexe B.
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", OpenAiBrowserLogin.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
    }

    [Fact]
    public async Task Redirection_simulee_puis_echange_du_code_avec_le_bon_verifier()
    {
        var handler = new FakeHandler().Reply(HttpStatusCode.OK, TokenBody);
        using var login = Start(handler);
        var q = Query(login.AuthorizeUrl);
        var wait = login.WaitAsync(TimeSpan.FromSeconds(20));
        var (status, page) = await Get(login, $"/auth/callback?code=CODE123&state={Uri.EscapeDataString(q["state"])}");
        var tokens = await wait;

        Assert.Equal(200, status);
        Assert.Contains("Connecté", page);
        Assert.Equal("r1", tokens.RefreshToken);
        var exchange = handler.Seen.Single();
        Assert.Equal("https://auth.openai.com/oauth/token", exchange.Request.RequestUri!.ToString());
        Assert.Contains("grant_type=authorization_code", exchange.Body);
        Assert.Contains("code=CODE123", exchange.Body);
        Assert.Contains(Uri.EscapeDataString(q["redirect_uri"]), exchange.Body);
        var verifier = exchange.Body.Split('&').Single(p => p.StartsWith("code_verifier=")).Split('=')[1];
        Assert.Equal(q["code_challenge"], OpenAiBrowserLogin.Challenge(verifier));
    }

    [Fact]
    public async Task Requetes_parasites_ignorees_et_hote_inattendu_refuse()
    {
        var handler = new FakeHandler().Reply(HttpStatusCode.OK, TokenBody);
        using var login = Start(handler);
        var state = Query(login.AuthorizeUrl)["state"];
        var wait = login.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(404, (await Get(login, "/favicon.ico")).Status);
        Assert.Equal(400, (await Get(login, $"/auth/callback?code=X&state={state}", host: "evil.example")).Status);
        Assert.False(wait.IsCompleted);
        Assert.Equal(200, (await Get(login, $"/auth/callback?code=X&state={state}")).Status);
        Assert.Equal("r1", (await wait).RefreshToken);
        Assert.Single(handler.Seen);
    }

    [Fact]
    public async Task Etat_invalide_refuse_sans_echanger_le_code()
    {
        var handler = new FakeHandler();
        using var login = Start(handler);
        var wait = login.WaitAsync(TimeSpan.FromSeconds(20));
        var (status, _) = await Get(login, "/auth/callback?code=X&state=autre");
        var ex = await Assert.ThrowsAsync<AiAuthException>(() => wait);
        Assert.Equal(400, status);
        Assert.Equal(AuthFailure.StateMismatch, ex.Kind);
        Assert.Empty(handler.Seen);
    }

    [Fact]
    public async Task Refus_sur_la_page_d_openai_est_lisible()
    {
        using var login = Start(new FakeHandler());
        var state = Query(login.AuthorizeUrl)["state"];
        var wait = login.WaitAsync(TimeSpan.FromSeconds(20));
        await Get(login, $"/auth/callback?error=access_denied&error_description=user_cancelled&state={state}");
        var ex = await Assert.ThrowsAsync<AiAuthException>(() => wait);
        Assert.Equal(AuthFailure.Denied, ex.Kind);
        Assert.Contains("refusée", ex.Message);
    }

    [Fact]
    public async Task Code_rejete_par_le_serveur_remonte_une_erreur_sans_corps_brut()
    {
        var handler = new FakeHandler().Reply(HttpStatusCode.BadRequest, """{"error":"invalid_grant","secret":"NE-PAS-AFFICHER"}""");
        using var login = Start(handler);
        var state = Query(login.AuthorizeUrl)["state"];
        var wait = login.WaitAsync(TimeSpan.FromSeconds(20));
        await Get(login, $"/auth/callback?code=X&state={state}");
        var ex = await Assert.ThrowsAsync<AiAuthException>(() => wait);
        Assert.DoesNotContain("NE-PAS-AFFICHER", ex.Message);
        Assert.Contains("400", ex.Message);
    }

    [Fact]
    public async Task Delai_depasse_libere_le_port()
    {
        var login = Start(new FakeHandler());
        var port = login.Port;
        var ex = await Assert.ThrowsAsync<AiAuthException>(() => login.WaitAsync(TimeSpan.FromMilliseconds(200)));
        Assert.Equal(AuthFailure.Timeout, ex.Kind);
        var again = new TcpListener(IPAddress.Loopback, port);
        again.Start();
        again.Stop();
    }

    [Fact]
    public async Task Fenetre_fermee_annule_et_libere_le_port_pour_reprendre()
    {
        var login = Start(new FakeHandler());
        var port = login.Port;
        using var cts = new CancellationTokenSource();
        var wait = login.WaitAsync(ct: cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
        var again = new TcpListener(IPAddress.Loopback, port);
        again.Start();
        again.Stop();
    }

    [Fact]
    public void Port_occupe_donne_une_erreur_lisible_et_le_repli_sert()
    {
        var busy = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        busy.Start();
        try
        {
            var taken = ((IPEndPoint)busy.LocalEndpoint).Port;
            var auth = new OpenAiDeviceAuth(new HttpClient(new FakeHandler()));
            var ex = Assert.Throws<AiAuthException>(() => OpenAiBrowserLogin.Start(auth, ports: [taken, taken]));
            Assert.Equal(AuthFailure.PortBusy, ex.Kind);
            Assert.Contains("1455", ex.Message);
            using var fallback = OpenAiBrowserLogin.Start(auth, ports: [taken, 0]);
            Assert.NotEqual(taken, fallback.Port);
        }
        finally { busy.Stop(); }
    }

    // ---- renouvellement ----

    private static OpenAiDeviceAuth Auth(FakeHandler h) => new(new HttpClient(h));
    private static readonly OpenAiTokens Old = new("old", "r0", null, "acc", Now);

    [Theory]
    [InlineData("""{"error":"refresh_token_reused"}""", "renouvelée ailleurs")]
    [InlineData("""{"error":{"code":"refresh_token_expired","message":"x"}}""", "expiré")]
    [InlineData("""{"error":"refresh_token_invalidated"}""", "révoquée")]
    public async Task Refus_definitif_du_renouvellement_dit_pourquoi(string body, string expected)
    {
        var ex = await Assert.ThrowsAsync<AiAuthException>(() => Auth(new FakeHandler().Reply(HttpStatusCode.Unauthorized, body)).RefreshAsync(Old, Now));
        Assert.Equal(AuthFailure.Expired, ex.Kind);
        Assert.Contains(expected, ex.Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task Panne_passagere_n_est_pas_un_refus(HttpStatusCode status)
    {
        var ex = await Assert.ThrowsAsync<AiAuthException>(() => Auth(new FakeHandler().Reply(status, "{}")).RefreshAsync(Old, Now));
        Assert.Equal(AuthFailure.Transient, ex.Kind);
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new HttpRequestException("coupé");
    }

    private static (OpenAiCodexClient Client, SecretVault Vault) Client(HttpMessageHandler handler, OpenAiTokens tokens, string? path = null)
    {
        path ??= Path.Combine(Path.GetTempPath(), "nemo-vault-" + Guid.NewGuid().ToString("N") + ".json");
        var vault = new SecretVault(path, new XorProtector());
        vault.Set(SecretVault.OpenAiTokens, tokens.Serialize());
        var http = new HttpClient(handler);
        return (new OpenAiCodexClient(http, new OpenAiDeviceAuth(http), vault, () => Now), vault);
    }

    [Fact]
    public async Task Reseau_coupe_pendant_le_renouvellement_garde_la_connexion()
    {
        var soon = new OpenAiTokens("encore-bon", "r0", null, "acc", Now.AddMinutes(1)); // à renouveler, mais pas encore expiré
        var (client, vault) = Client(new ThrowingHandler(), soon);
        // le jeton encore valable sert tel quel : on arrive au modèle (qui échoue ici car le faux serveur coupe aussi), sans erreur de connexion
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => client.UsageSummaryAsync());
        Assert.False(ex is LlmException { AuthProblem: true });
        Assert.Equal(soon, OpenAiTokens.Parse(vault.Get(SecretVault.OpenAiTokens)));
    }

    [Fact]
    public async Task Jeton_expire_et_serveur_en_panne_ne_deconnecte_pas()
    {
        var expired = new OpenAiTokens("vieux", "r0", null, "acc", Now.AddMinutes(-5));
        var (client, vault) = Client(new FakeHandler().Reply(HttpStatusCode.ServiceUnavailable, "{}"), expired);
        var ex = await Assert.ThrowsAsync<LlmException>(() => client.UsageSummaryAsync());
        Assert.False(ex.AuthProblem);
        Assert.Equal(expired, OpenAiTokens.Parse(vault.Get(SecretVault.OpenAiTokens)));
    }

    [Fact]
    public async Task Refus_definitif_demande_de_se_reconnecter_sans_effacer_le_coffre()
    {
        var expired = new OpenAiTokens("vieux", "r0", null, "acc", Now.AddMinutes(-5));
        var (client, vault) = Client(new FakeHandler().Reply(HttpStatusCode.Unauthorized, """{"error":"refresh_token_expired"}"""), expired);
        var ex = await Assert.ThrowsAsync<LlmException>(() => client.UsageSummaryAsync());
        Assert.True(ex.AuthProblem);
        Assert.Contains("expiré", ex.Message);
        Assert.NotNull(vault.Get(SecretVault.OpenAiTokens));
    }

    [Fact]
    public async Task Autre_processus_a_deja_renouvele_sa_paire_est_reutilisee()
    {
        var path = Path.Combine(Path.GetTempPath(), "nemo-vault-" + Guid.NewGuid().ToString("N") + ".json");
        var expired = new OpenAiTokens("vieux", "r0", null, "acc", Now.AddMinutes(-5));
        var fresh = new OpenAiTokens("frais", "r1", null, "acc", Now.AddHours(1));
        // Le faux serveur refuse (jeton déjà consommé) ; pendant ce temps, un autre processus (autre instance du coffre) écrit la paire fraîche.
        var other = new SecretVault(path, new XorProtector());
        var handler = new RacingHandler(() => other.Set(SecretVault.OpenAiTokens, fresh.Serialize()));
        var (client, _) = Client(handler, expired, path);
        await client.UsageSummaryAsync(); // pas d'erreur de connexion : la paire fraîche de l'autre processus est reprise
        Assert.EndsWith("/oauth/token", handler.Paths[0]);
        Assert.Equal(2, handler.Paths.Count);
        Assert.Equal(fresh, OpenAiTokens.Parse(other.Get(SecretVault.OpenAiTokens)));
    }

    private sealed class RacingHandler(Action beforeRefuse) : HttpMessageHandler
    {
        public readonly List<string> Paths = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            if (Paths.Count == 1)
            {
                beforeRefuse();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("""{"error":"refresh_token_reused"}""") });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"plan_type":"plus"}""") });
        }
    }

    // ---- coffre partagé entre processus ----

    [Fact]
    public void Deux_instances_du_coffre_ne_s_ecrasent_pas()
    {
        var path = Path.Combine(Path.GetTempPath(), "nemo-vault-" + Guid.NewGuid().ToString("N") + ".json");
        var a = new SecretVault(path, new XorProtector());
        var b = new SecretVault(path, new XorProtector());
        a.Set("openai-tokens", "paire-1");
        b.Set("autre", "x");           // b n'avait pas vu paire-1 au départ
        Assert.Equal("paire-1", a.Get("openai-tokens"));
        Assert.Equal("paire-1", b.Get("openai-tokens"));
        a.Set("openai-tokens", "paire-2");
        Assert.Equal("paire-2", b.Get("openai-tokens"));
        Assert.Equal("x", a.Get("autre"));
    }
}
