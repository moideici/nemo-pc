using System.Net;
using System.Text;
using NemoPc.Core.Ai;

namespace NemoPc.Tests;

/// <summary>Un vrai petit serveur HTTP local (boucle locale) : répond à la file de réponses prévues et garde ce qu'il a reçu. Aucun appel réel.</summary>
internal sealed class LocalServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Queue<(int Status, string Body, string Type)> _replies = new();
    public readonly List<(string Path, string? Auth)> Seen = [];
    public string Url { get; }

    public LocalServer()
    {
        var port = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        port.Start();
        var number = ((IPEndPoint)port.LocalEndpoint).Port;
        port.Stop();
        Url = $"http://127.0.0.1:{number}/v1";
        _listener.Prefixes.Add($"http://127.0.0.1:{number}/");
        _listener.Start();
        _ = Task.Run(Loop);
    }

    public LocalServer Reply(int status, string body, string type = "application/json")
    {
        _replies.Enqueue((status, body, type));
        return this;
    }

    private async Task Loop()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception) { return; }
            Seen.Add((context.Request.Url!.AbsolutePath, context.Request.Headers["Authorization"]));
            var (status, body, type) = _replies.Count > 0 ? _replies.Dequeue() : (500, "{}", "application/json");
            var bytes = Encoding.UTF8.GetBytes(body);
            context.Response.StatusCode = status;
            context.Response.ContentType = type;
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        }
    }

    public void Dispose() => _listener.Close();
}

/// <summary>La liste des modèles NVIDIA : lecture, filtre, ordre, causes d'échec, liste de secours. Faux serveur local seulement.</summary>
public class NvidiaModelListTests
{
    private const string Key = "nvapi-FAKE-test-key-0123456789";

    // La forme réelle de GET /v1/models (22/12/2026), réduite : chat, embedding, rerank/décision, sécurité, image.
    private const string Real = """
        {"object":"list","data":[
        {"id":"bigcode/starcoder2-15b","object":"model"},
        {"id":"google/gemma-3-4b-it","object":"model"},
        {"id":"moonshotai/kimi-k3.1-pro","object":"model","model_type":"vlm","supports_tools":true},
        {"id":"nvidia/ai-synthetic-video-detector","object":"model"},
        {"id":"nvidia/embed-qa-4","object":"model"},
        {"id":"nvidia/llama-3.1-nemotron-safety-guard-8b-v3","object":"model"},
        {"id":"nvidia/llama-3.2-nemoretriever-1b-vlm-embed-v1","object":"model"},
        {"id":"nvidia/nemotron-3-ultra-550b-a55b","object":"model"},
        {"id":"nvidia/nemotron-3.5-decision-8b","object":"model","supported_endpoints":["/v1/decisions","/v1/systemone"]},
        {"id":"nvidia/nemotron-3.5-embed-8b","object":"model"},
        {"id":"nvidia/nemotron-3.5-lightning-30b-a3b","object":"model"},
        {"id":"nvidia/nemotron-3.5-super-vl-120b-a12b","object":"model"},
        {"id":"nvidia/nvclip","object":"model"},
        {"id":"nvidia/riva-translate-4b-instruct-v2","object":"model"},
        {"id":"perplexity-ai/pplx-decider-v1.3","object":"model","supported_endpoints":["/v1/decisions"]},
        {"id":"snowflake/arctic-embed-l","object":"model"},
        {"id":"z-ai/glm-5.3-flash","object":"model"}]}
        """;

    private static (NvidiaClient Client, LocalServer Server) Make(string? key = Key)
    {
        var server = new LocalServer();
        return (new NvidiaClient(new HttpClient(), () => key, server.Url), server);
    }

    [Fact]
    public async Task La_liste_ne_garde_que_les_modeles_qui_discutent_Nemotron_en_tete()
    {
        var (client, server) = Make();
        using var _ = server.Reply(200, Real);
        var ids = (await client.ListModelsAsync()).Select(m => m.Id).ToList();
        Assert.Equal(
        [
            "nvidia/nemotron-3-ultra-550b-a55b", "nvidia/nemotron-3.5-super-vl-120b-a12b", "nvidia/nemotron-3.5-lightning-30b-a3b",
            "bigcode/starcoder2-15b", "google/gemma-3-4b-it", "moonshotai/kimi-k3.1-pro", "z-ai/glm-5.3-flash"
        ], ids);
    }

    [Fact]
    public async Task La_cle_est_jointe_si_elle_existe_sinon_la_liste_se_lit_sans()
    {
        var (withKey, server1) = Make();
        using (server1.Reply(200, Real))
        {
            await withKey.ListModelsAsync();
            Assert.Equal(("/v1/models", "Bearer " + Key), server1.Seen.Single());
        }
        var (without, server2) = Make(key: null);
        using (server2.Reply(200, Real))
        {
            Assert.NotEmpty(await without.ListModelsAsync());
            Assert.Null(server2.Seen.Single().Auth);
        }
    }

    [Theory]
    [InlineData(401, "clé refusée par NVIDIA")]
    [InlineData(403, "clé refusée par NVIDIA")]
    [InlineData(429, "NVIDIA limite les demandes, réessaie plus tard")]
    [InlineData(503, "NVIDIA est en panne (code 503)")]
    [InlineData(404, "NVIDIA refuse (code 404)")]
    public async Task Un_echec_dit_pourquoi_et_garde_la_liste_precedente(int status, string why)
    {
        var (client, server) = Make();
        using var _ = server.Reply(status, """{"error":"non"}""");
        var path = Path.Combine(Path.GetTempPath(), "nemo-catalog-" + Guid.NewGuid().ToString("N") + ".json");
        var store = new ModelCatalogStore(path);
        store.Set(AiProviders.Nvidia, [new CatalogModel("nvidia/ancien", "ancien")], DateTimeOffset.Now);

        var result = await ModelRefresh.RunAsync(client, AiProviders.Nvidia, "NVIDIA", store, DateTimeOffset.Now);

        Assert.False(result.Ok);
        Assert.Equal(why, result.Why);
        Assert.Equal("nvidia/ancien", store.Get(AiProviders.Nvidia).Single().Id);
        File.Delete(path);
    }

    [Theory]
    [InlineData("<html>pas du json</html>")]
    [InlineData("""{"models":[]}""")]
    public async Task Une_reponse_illisible_est_dite_illisible(string body)
    {
        var (client, server) = Make();
        using var _ = server.Reply(200, body);
        var store = new ModelCatalogStore(Path.Combine(Path.GetTempPath(), "nemo-catalog-" + Guid.NewGuid().ToString("N") + ".json"));
        var result = await ModelRefresh.RunAsync(client, AiProviders.Nvidia, "NVIDIA", store, DateTimeOffset.Now);
        Assert.Equal((false, "réponse illisible de NVIDIA"), (result.Ok, result.Why));
        Assert.Empty(store.Get(AiProviders.Nvidia));
    }

    [Fact]
    public async Task Une_liste_sans_modele_de_conversation_n_ecrase_rien()
    {
        var (client, server) = Make();
        using var _ = server.Reply(200, """{"data":[{"id":"nvidia/embed-qa-4"}]}""");
        var store = new ModelCatalogStore(Path.Combine(Path.GetTempPath(), "nemo-catalog-" + Guid.NewGuid().ToString("N") + ".json"));
        var result = await ModelRefresh.RunAsync(client, AiProviders.Nvidia, "NVIDIA", store, DateTimeOffset.Now);
        Assert.False(result.Ok);
        Assert.Empty(store.Get(AiProviders.Nvidia));
    }

    [Fact]
    public async Task Un_serveur_injoignable_est_un_probleme_de_reseau()
    {
        var server = new LocalServer();
        var client = new NvidiaClient(new HttpClient(), () => Key, server.Url);
        server.Dispose(); // plus personne n'écoute sur ce port
        var store = new ModelCatalogStore(Path.Combine(Path.GetTempPath(), "nemo-catalog-" + Guid.NewGuid().ToString("N") + ".json"));
        var result = await ModelRefresh.RunAsync(client, AiProviders.Nvidia, "NVIDIA", store, DateTimeOffset.Now);
        Assert.Equal((false, "réseau : NVIDIA est injoignable"), (result.Ok, result.Why));
    }

    [Fact]
    public async Task Une_lecture_reussie_est_gardee_dans_le_catalogue()
    {
        var (client, server) = Make();
        using var _ = server.Reply(200, Real);
        var store = new ModelCatalogStore(Path.Combine(Path.GetTempPath(), "nemo-catalog-" + Guid.NewGuid().ToString("N") + ".json"));
        var result = await ModelRefresh.RunAsync(client, AiProviders.Nvidia, "NVIDIA", store, DateTimeOffset.Now);
        Assert.Equal((true, 7), (result.Ok, result.Count));
        Assert.Equal("nvidia/nemotron-3-ultra-550b-a55b", store.Get(AiProviders.Nvidia)[0].Id);
    }

    [Fact]
    public async Task Le_client_enveloppe_par_le_bail_de_generation_sait_encore_lire_la_liste()
    {
        // La cause du « Impossible de lire la liste » : le bail enveloppait le client, qui n'était plus un lecteur de liste.
        var (inner, server) = Make();
        using var _ = server.Reply(200, Real);
        var wrapped = new SharedGenerationClient(inner, null!, "appareil");
        var result = await ModelRefresh.RunAsync(wrapped, AiProviders.Nvidia, "NVIDIA",
            new ModelCatalogStore(Path.Combine(Path.GetTempPath(), "nemo-catalog-" + Guid.NewGuid().ToString("N") + ".json")), DateTimeOffset.Now);
        Assert.True(result.Ok);
    }

    [Fact]
    public void Les_autres_fournisseurs_ne_sont_pas_touches_par_le_nouveau_filtre()
    {
        Assert.Equal(["gpt-x"], ModelCatalogParser.OpenAiCompatible("""{"data":[{"id":"gpt-x"}]}""").Select(m => m.Id));
        Assert.False(ModelCatalogParser.TryOpenAiCompatible("pas du json", out _));
    }

    [Fact]
    public void La_liste_de_secours_integree_commence_par_des_Nemotron()
    {
        Assert.All(AiProviders.NvidiaInfo.Models, m => Assert.Contains("nemotron", m.Id));
        Assert.True(AiProviders.NvidiaInfo.HasModel(AiProviders.NvidiaInfo.DefaultModel));
    }

    [Fact]
    public async Task Tester_donne_un_resultat_juste_avec_une_reponse_et_avec_une_cle_refusee()
    {
        var ok = new LocalServer().Reply(200, "data: {\"choices\":[{\"delta\":{\"content\":\"ok\"}}]}\n\ndata: [DONE]\n\n", "text/event-stream");
        using (ok)
        {
            var steps = await AiHealthCheck.RunAsync(new NvidiaClient(new HttpClient(), () => Key, ok.Url), new ModelEffort("nvidia/nemotron-3.5-super-vl-120b-a12b", "auto"),
                _ => Task.FromResult<IReadOnlyList<string>>(AiHealthCheck.RequiredTools), null, CancellationToken.None);
            Assert.True(AiHealthCheck.AllOk(steps));
            Assert.Equal("/v1/chat/completions", ok.Seen.Single().Path);
        }
        var refused = new LocalServer().Reply(401, """{"error":{"message":"Authentication failed"}}""");
        using (refused)
        {
            var steps = await AiHealthCheck.RunAsync(new NvidiaClient(new HttpClient(), () => Key, refused.Url), new ModelEffort("nvidia/nemotron-3.5-super-vl-120b-a12b", "auto"),
                _ => Task.FromResult<IReadOnlyList<string>>(AiHealthCheck.RequiredTools), null, CancellationToken.None);
            Assert.False(steps[0].Ok);
            Assert.Contains("Authentication failed", steps[0].Detail);
        }
    }
}
