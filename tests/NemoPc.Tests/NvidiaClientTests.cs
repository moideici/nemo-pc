using System.Net;
using System.Text.Json.Nodes;
using NemoPc.Core.Ai;

namespace NemoPc.Tests;

/// <summary>NVIDIA (API compatible OpenAI) contre un faux serveur : aucun appel réel, aucune vraie clé.</summary>
public class NvidiaClientTests
{
    private const string Key = "nvapi-FAKE-test-key-0123456789";

    private static LlmRequest Request(params LlmMessage[] messages) =>
        new("meta/llama-3.3-70b-instruct", "auto", "Tu es Phiby.", messages, [new LlmTool("lire", "Lit un fichier", """{"type":"object","properties":{"chemin":{"type":"string"}}}""")]);

    private static async Task<List<LlmEvent>> Collect(ILlmClient client, LlmRequest request)
    {
        var events = new List<LlmEvent>();
        await foreach (var e in client.StreamAsync(request)) events.Add(e);
        return events;
    }

    [Fact]
    public async Task Texte_et_appel_d_outil_en_flux_avec_la_cle_en_en_tete_jamais_dans_l_adresse()
    {
        var handler = new FakeHandler().Sse("""
            data: {"choices":[{"delta":{"content":"Salut "}}]}

            data: {"choices":[{"delta":{"content":"!"}}]}

            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"c1","function":{"name":"lire","arguments":"{\"chem"}}]}}]}

            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"in\":\"a.md\"}"}}]},"finish_reason":"tool_calls"}]}

            data: [DONE]

            """.Replace("\r", ""));
        var events = await Collect(new NvidiaClient(new HttpClient(handler), () => Key), Request(LlmMessage.User("x")));

        Assert.Equal("Salut !", string.Concat(events.OfType<TextDelta>().Select(e => e.Text)));
        var call = Assert.Single(events.OfType<ToolCallEvent>()).Call;
        Assert.Equal(("c1", "lire", """{"chemin":"a.md"}"""), (call.Id, call.Name, call.ArgumentsJson));
        Assert.False(events.OfType<DoneEvent>().Single().Truncated);
        var sent = handler.Seen[0].Request;
        Assert.Equal("https://integrate.api.nvidia.com/v1/chat/completions", sent.RequestUri!.ToString());
        Assert.Equal("Bearer " + Key, sent.Headers.GetValues("Authorization").Single());
        Assert.DoesNotContain("nvapi", sent.RequestUri.ToString());
        Assert.DoesNotContain("nvapi", handler.Seen[0].Body);
    }

    [Fact]
    public void Corps_modele_systeme_outils_et_resultats()
    {
        var request = Request(
            LlmMessage.User("x"),
            LlmMessage.Assistant([new ToolCallPart("c1", "lire", "{\"chemin\":\"a\"}")]),
            LlmMessage.User([new ToolResultPart("c1", "lire", "contenu")]));
        var body = NvidiaClient.BuildBody(request);
        Assert.Equal("meta/llama-3.3-70b-instruct", body["model"]!.GetValue<string>());
        var messages = (JsonArray)body["messages"]!;
        Assert.Equal("system", messages[0]!["role"]!.GetValue<string>());
        Assert.Equal("assistant", messages[2]!["role"]!.GetValue<string>());
        Assert.Equal("lire", messages[2]!["tool_calls"]![0]!["function"]!["name"]!.GetValue<string>());
        Assert.Equal("tool", messages[3]!["role"]!.GetValue<string>());
        Assert.Equal("c1", messages[3]!["tool_call_id"]!.GetValue<string>());
        Assert.Equal("function", body["tools"]![0]!["type"]!.GetValue<string>());
        Assert.True(body["stream"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Cle_refusee_est_un_probleme_de_connexion_et_la_cle_ne_fuit_pas_dans_l_erreur()
    {
        var handler = new FakeHandler().Reply(HttpStatusCode.Unauthorized, "{\"error\":{\"message\":\"Invalid key " + Key + "\"}}");
        var ex = await Assert.ThrowsAsync<LlmException>(() => Collect(new NvidiaClient(new HttpClient(handler), () => Key), Request(LlmMessage.User("x"))));
        Assert.True(ex.AuthProblem);
        Assert.DoesNotContain(Key, ex.Message);
        Assert.Contains("nvapi-[masqué]", ex.Message);
    }

    [Fact]
    public async Task Sans_cle_demande_la_cle_sans_appel_reseau()
    {
        var handler = new FakeHandler();
        var ex = await Assert.ThrowsAsync<LlmException>(() => Collect(new NvidiaClient(new HttpClient(handler), () => null), Request(LlmMessage.User("x"))));
        Assert.True(ex.AuthProblem);
        Assert.Empty(handler.Seen);
    }

    [Fact]
    public async Task Quota_atteint_et_serveur_en_panne_laissent_la_main_au_compte_suivant()
    {
        var quota = new FakeHandler().Reply(HttpStatusCode.TooManyRequests, """{"error":{"message":"Too many requests"}}""");
        var ex = await Assert.ThrowsAsync<LlmException>(() => Collect(new NvidiaClient(new HttpClient(quota), () => Key), Request(LlmMessage.User("x"))));
        Assert.True(FailoverClient.ShouldFailOver(ex));
        var down = new FakeHandler().Reply(HttpStatusCode.BadGateway, "<html>");
        Assert.True(FailoverClient.ShouldFailOver(await Assert.ThrowsAsync<LlmException>(() => Collect(new NvidiaClient(new HttpClient(down), () => Key), Request(LlmMessage.User("x"))))));
    }

    [Fact]
    public async Task Fin_tronquee_et_liste_des_modeles_sans_embeddings()
    {
        var handler = new FakeHandler()
            .Sse("data: {\"choices\":[{\"delta\":{\"content\":\"a\"},\"finish_reason\":\"length\"}]}\n\ndata: [DONE]\n\n")
            .Reply(HttpStatusCode.OK, """{"data":[{"id":"meta/llama-3.3-70b-instruct"},{"id":"nvidia/nv-embedqa-e5-v5"},{"id":"nvidia/llama-3.1-nemotron-70b-instruct"}]}""");
        var client = new NvidiaClient(new HttpClient(handler), () => Key);
        Assert.True((await Collect(client, Request(LlmMessage.User("x")))).OfType<DoneEvent>().Single().Truncated);
        var models = await client.ListModelsAsync();
        Assert.Equal(["nvidia/llama-3.1-nemotron-70b-instruct", "meta/llama-3.3-70b-instruct"], models.Select(m => m.Id).ToArray());
        Assert.Equal("https://integrate.api.nvidia.com/v1/models", handler.Seen[1].Request.RequestUri!.ToString());
    }

    [Fact]
    public void NVIDIA_est_eteint_par_defaut_absent_de_l_ordre_automatique_tant_qu_aucune_cle_n_est_donnee()
    {
        Assert.True(AiProviders.NvidiaInfo.IsNative);
        Assert.Equal("nvidia/nemotron-3.5-super-vl-120b-a12b", AiProviders.NvidiaInfo.DefaultModel);
        Assert.Equal("nvidia/nemotron-3.5-lightning-30b-a3b", AiProviders.NvidiaInfo.Models[2].Id);
        Assert.Empty(AiPrefs.Default.Accounts);
        var allReadyButNvidia = NativePolicy.Chain(AiPrefs.Default, id => id != AiProviders.Nvidia);
        Assert.DoesNotContain(AiProviders.Nvidia, allReadyButNvidia);
        Assert.Empty(NativePolicy.Chain(AiPrefs.Default, _ => false));
        // Avec une clé donnée (compte prêt), il entre dans l'ordre, tout à la fin.
        Assert.Equal(AiProviders.Nvidia, NativePolicy.Chain(AiPrefs.Default, _ => true).Last());
        Assert.Equal([AiProviders.Nvidia], NativePolicy.Chain(AiPrefs.Default, id => id == AiProviders.Nvidia));
    }

    [Fact]
    public void La_cle_NVIDIA_passe_par_le_coffre_chiffre_comme_les_autres_et_le_compte_ne_porte_aucun_secret()
    {
        var account = AiAccount.New(AiProviders.Nvidia, "Clé NVIDIA");
        var prefs = AiPrefs.Default.WithAccount(account);
        Assert.Equal(AiProviders.Nvidia, Assert.Single(prefs.Accounts).Provider);
        Assert.DoesNotContain(Key, System.Text.Json.JsonSerializer.Serialize(prefs));
        Assert.Equal(SecretVault.AccountSecret(account.Id), account.SecretName);
    }
}
