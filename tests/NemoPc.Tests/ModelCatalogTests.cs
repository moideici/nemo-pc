using System.Net;
using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public class ModelCatalogParserTests
{
    [Fact]
    public void ChatGPT_seuls_les_modeles_proposes_dans_l_ordre_de_priorite_avec_leurs_efforts()
    {
        const string json = """
            {"models":[
              {"slug":"gpt-5.2-codex","display_name":"GPT-5.2 Codex","visibility":"list","priority":2,"supported_reasoning_levels":[{"effort":"low"},{"effort":"medium"},{"effort":"high"},{"effort":"xhigh"}]},
              {"slug":"gpt-5.5","display_name":"GPT-5.5","description":"Le plus capable","visibility":"list","priority":1,"supported_reasoning_levels":[{"effort":"minimal"},{"effort":"medium"}]},
              {"slug":"vieux-modele","display_name":"Ancien","visibility":"hide","priority":0,"supported_reasoning_levels":[]},
              {"slug":"interne","display_name":"Interne","visibility":"none","priority":3,"supported_reasoning_levels":[]}
            ]}
            """;
        var models = ModelCatalogParser.OpenAi(json);
        Assert.Equal(["gpt-5.5", "gpt-5.2-codex"], models.Select(m => m.Id).ToArray());
        Assert.Equal("GPT-5.5", models[0].Label);
        Assert.Equal(["low", "medium"], models[0].Efforts);                 // « minimal » devient low
        Assert.Equal(["low", "medium", "high"], models[1].Efforts);         // « xhigh » devient high, sans doublon
        Assert.Equal("Le plus capable", models[0].Description);
    }

    [Theory]
    [InlineData("")]
    [InlineData("pas du json")]
    [InlineData("{}")]
    [InlineData("""{"models":"non"}""")]
    public void Reponse_illisible_donne_une_liste_vide_jamais_une_exception(string json)
    {
        Assert.Empty(ModelCatalogParser.OpenAi(json));
        Assert.Empty(ModelCatalogParser.Anthropic(json, out _));
        Assert.Empty(ModelCatalogParser.Gemini(json, out _));
    }

    [Fact]
    public void Claude_les_plus_recents_d_abord_et_pagination()
    {
        const string json = """
            {"data":[
              {"type":"model","id":"claude-haiku-5-5","display_name":"Claude Haiku 5.5","created_at":"2026-08-01T00:00:00Z"},
              {"type":"model","id":"claude-opus-5-5","display_name":"Claude Opus 5.5","created_at":"2026-09-15T00:00:00Z"},
              {"type":"model","id":"autre-chose","display_name":"Pas Claude","created_at":"2026-10-01T00:00:00Z"}
            ],"has_more":true,"last_id":"claude-haiku-5-5"}
            """;
        var models = ModelCatalogParser.Anthropic(json, out var lastId);
        Assert.Equal(["claude-opus-5-5", "claude-haiku-5-5"], models.Select(m => m.Id).ToArray());
        Assert.Equal("claude-haiku-5-5", lastId);
    }

    [Fact]
    public void Gemini_seulement_la_conversation_les_plus_recents_puis_les_plus_puissants()
    {
        const string json = """
            {"models":[
              {"name":"models/gemini-2.5-flash","displayName":"Gemini 2.5 Flash","supportedGenerationMethods":["generateContent","countTokens"]},
              {"name":"models/gemini-3-pro-preview","displayName":"Gemini 3 Pro Preview","supportedGenerationMethods":["generateContent"]},
              {"name":"models/gemini-3-flash","displayName":"Gemini 3 Flash","supportedGenerationMethods":["generateContent"]},
              {"name":"models/gemini-2.5-flash-lite","displayName":"Gemini 2.5 Flash-Lite","supportedGenerationMethods":["generateContent"]},
              {"name":"models/gemini-embedding-001","displayName":"Embedding","supportedGenerationMethods":["embedContent"]},
              {"name":"models/gemini-2.5-flash-preview-tts","displayName":"TTS","supportedGenerationMethods":["generateContent"]},
              {"name":"models/gemini-2.0-flash-live","displayName":"Live","supportedGenerationMethods":["bidiGenerateContent"]},
              {"name":"models/gemma-3-27b","displayName":"Gemma","supportedGenerationMethods":["generateContent"]},
              {"name":"models/text-bison","displayName":"Ancien","supportedGenerationMethods":["generateText"]}
            ],"nextPageToken":"abc"}
            """;
        var models = ModelCatalogParser.Gemini(json, out var next);
        Assert.Equal(["gemini-3-pro-preview", "gemini-3-flash", "gemini-2.5-flash", "gemini-2.5-flash-lite"], models.Select(m => m.Id).ToArray());
        Assert.Equal("abc", next);
    }
}

public class ModelCatalogStoreAndChoiceTests
{
    private static readonly CatalogModel[] Catalog =
    [
        new("gpt-5.5", "GPT-5.5", ["low", "medium"]),
        new("gpt-5.5-mini", "GPT-5.5 mini", ["low"]),
    ];

    [Fact]
    public void Un_modele_retire_est_remplace_par_le_premier_propose()
    {
        var resolved = ModelChoiceResolver.Resolve(new ModelEffort("gpt-5.1", "medium"), Catalog, savedWasDefault: true);
        Assert.Equal("gpt-5.5", resolved.Model);
        Assert.Equal("medium", resolved.Effort);
    }

    [Fact]
    public void Un_modele_toujours_propose_est_garde_et_un_effort_non_gere_est_ramene()
    {
        Assert.Equal(new ModelEffort("gpt-5.5-mini", "low"), ModelChoiceResolver.Resolve(new ModelEffort("GPT-5.5-MINI", "high"), Catalog, false) with { Model = "gpt-5.5-mini" });
        var corrected = ModelChoiceResolver.Resolve(new ModelEffort("gpt-5.5-mini", "high"), Catalog, false);
        Assert.Equal("low", corrected.Effort);       // mini n'accepte que « low »
        Assert.Equal("auto", ModelChoiceResolver.Resolve(new ModelEffort("gpt-5.5", "auto"), Catalog, false).Effort);
    }

    [Fact]
    public void Sans_liste_connue_le_choix_est_garde_tel_quel()
    {
        var saved = new ModelEffort("un-modele", "high");
        Assert.Equal(saved, ModelChoiceResolver.Resolve(saved, [], false));
    }

    [Fact]
    public void Le_plus_petit_modele_pour_les_taches_de_fond()
    {
        Assert.Equal("gemini-2.5-flash-lite", ModelChoiceResolver.Smallest([new("gemini-3-pro", "x"), new("gemini-2.5-flash", "x"), new("gemini-2.5-flash-lite", "x")])!.Id);
        Assert.Equal("gpt-5.5-mini", ModelChoiceResolver.Smallest(Catalog)!.Id);
        Assert.Null(ModelChoiceResolver.Smallest([new("gpt-5.5", "x")]));
    }

    [Fact]
    public void Le_catalogue_survit_au_redemarrage_et_vieillit()
    {
        var path = Path.Combine(Path.GetTempPath(), "nemo-catalog-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var now = new DateTimeOffset(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);
            var store = new ModelCatalogStore(path);
            Assert.True(store.IsStale(AiProviders.OpenAi, now));          // jamais lu
            store.Set(AiProviders.OpenAi, Catalog, now);
            var reopened = new ModelCatalogStore(path);
            Assert.Equal(["gpt-5.5", "gpt-5.5-mini"], reopened.Get(AiProviders.OpenAi).Select(m => m.Id).ToArray());
            Assert.False(reopened.IsStale(AiProviders.OpenAi, now.AddHours(11)));
            Assert.True(reopened.IsStale(AiProviders.OpenAi, now.AddHours(13)));
            Assert.Empty(reopened.Get(AiProviders.Gemini));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Les_clients_demandent_la_vraie_liste_avec_leurs_identifiants()
    {
        // Claude : x-api-key, pagination par after_id
        var claude = new FakeHandler()
            .Reply(HttpStatusCode.OK, """{"data":[{"id":"claude-opus-5-5","display_name":"Opus","created_at":"2026-09-01T00:00:00Z"}],"has_more":true,"last_id":"claude-opus-5-5"}""")
            .Reply(HttpStatusCode.OK, """{"data":[{"id":"claude-haiku-5-5","display_name":"Haiku","created_at":"2026-08-01T00:00:00Z"}],"has_more":false}""");
        var anthropic = new AnthropicClient(new HttpClient(claude), () => "sk-ant");
        Assert.Equal(["claude-opus-5-5", "claude-haiku-5-5"], (await anthropic.ListModelsAsync()).Select(m => m.Id).ToArray());
        Assert.Equal("sk-ant", claude.Seen[0].Request.Headers.GetValues("x-api-key").Single());
        Assert.Contains("after_id=claude-opus-5-5", claude.Seen[1].Request.RequestUri!.ToString());

        // Gemini : clé en en-tête (jamais dans l'adresse), pagination par pageToken
        var gemini = new FakeHandler()
            .Reply(HttpStatusCode.OK, """{"models":[{"name":"models/gemini-3-pro","supportedGenerationMethods":["generateContent"]}],"nextPageToken":"p2"}""")
            .Reply(HttpStatusCode.OK, """{"models":[{"name":"models/gemini-2.5-flash","supportedGenerationMethods":["generateContent"]}]}""");
        var google = new GeminiClient(new HttpClient(gemini), () => "AIza-key");
        Assert.Equal(["gemini-3-pro", "gemini-2.5-flash"], (await google.ListModelsAsync()).Select(m => m.Id).ToArray());
        Assert.DoesNotContain("AIza-key", gemini.Seen[0].Request.RequestUri!.ToString());
        Assert.Contains("pageToken=p2", gemini.Seen[1].Request.RequestUri!.ToString());

        // ChatGPT : jeton + compte, version du client
        var vault = new SecretVault(Path.Combine(Path.GetTempPath(), "nemo-vault-" + Guid.NewGuid().ToString("N") + ".json"), new XorProtector());
        vault.Set(SecretVault.OpenAiTokens, new OpenAiTokens("tok", "r", null, "acc-1", DateTimeOffset.Now.AddHours(1)).Serialize());
        var codex = new FakeHandler().Reply(HttpStatusCode.OK, """{"models":[{"slug":"gpt-5.5","display_name":"GPT-5.5","visibility":"list","priority":1,"supported_reasoning_levels":[]}]}""");
        var http = new HttpClient(codex);
        var openAi = new OpenAiCodexClient(http, new OpenAiDeviceAuth(http), vault);
        Assert.Equal(["gpt-5.5"], (await openAi.ListModelsAsync()).Select(m => m.Id).ToArray());
        Assert.Contains("/backend-api/codex/models?client_version=", codex.Seen[0].Request.RequestUri!.ToString());
        Assert.Equal("acc-1", codex.Seen[0].Request.Headers.GetValues("chatgpt-account-id").Single());
    }

    [Fact]
    public void Le_palier_luna_d_openai_est_le_plus_petit_modele_et_jamais_gpt_5_mini_invente()
    {
        // Catalogue réel d'un compte ChatGPT (17/11/2026) : aucun « mini », mais des « Luna » (rapides). Avant, Smallest rendait null et l'app
        // inventait gpt-5-mini, refusé par Codex : la génération en arrière-plan échouait à chaque fois.
        var catalog = new CatalogModel[] { new("gpt-6.1-sol", "x"), new("gpt-6-astra", "x"), new("gpt-6-luna", "x"), new("gpt-5.6-luna", "x") };
        Assert.Equal("gpt-6-luna", ModelChoiceResolver.Smallest(catalog)!.Id);
    }
}
