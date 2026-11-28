using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using NemoPc.Core.Ai;

namespace NemoPc.Tests;

/// <summary>Un serveur HTTP de poche : répond par une file de réponses prévues et garde les requêtes reçues.</summary>
internal sealed class FakeHandler : HttpMessageHandler
{
    public readonly List<(HttpRequestMessage Request, string Body)> Seen = [];
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _replies = new();

    public FakeHandler Reply(HttpStatusCode status, string body, string contentType = "application/json", string? requestId = null)
    {
        _replies.Enqueue(_ =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, contentType) };
            if (requestId is not null) response.Headers.Add("x-request-id", requestId);
            return response;
        });
        return this;
    }

    public FakeHandler Sse(string body) => Reply(HttpStatusCode.OK, body, "text/event-stream");

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Seen.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
        if (_replies.Count == 0) throw new InvalidOperationException("Réponse non prévue : " + request.RequestUri);
        return _replies.Dequeue()(request);
    }
}

public class HotkeyTests
{
    [Theory]
    [InlineData("Ctrl+Alt+Space", 3, 0x20)]
    [InlineData("ctrl+shift+p", 6, 'P')]
    [InlineData("Win+F9", 8, 0x78)]
    [InlineData("Alt+1", 1, '1')]
    public void Raccourcis_valides(string text, int modifiers, int key)
    {
        Assert.True(Hotkey.TryParse(text, out var hotkey));
        Assert.Equal(modifiers, hotkey.Modifiers);
        Assert.Equal(key, hotkey.VirtualKey);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Space")]          // sans modificateur : volerait la frappe à tout le monde
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+A+B")]       // deux touches
    [InlineData("Ctrl+Banane")]
    public void Raccourcis_refuses(string? text) => Assert.False(Hotkey.TryParse(text, out _));

    [Fact]
    public void Affichage_relisible()
    {
        Hotkey.TryParse("alt+ctrl+space", out var hotkey);
        Assert.Equal("Ctrl+Alt+Space", hotkey.Display());
    }
}

public class AiPrefsTests
{
    [Fact]
    public void Valeurs_par_defaut_utilisables()
    {
        var prefs = AiPrefs.Default.Normalized();
        Assert.Equal("", prefs.SessionProvider); // vide = le site de l'assistant, comme avant
        Assert.Equal(AiProviders.OpenAi, prefs.Phiby.Provider);
        Assert.Equal("gpt-5.1", prefs.Phiby.Model);
        Assert.Equal("medium", prefs.Phiby.Effort);
        Assert.Equal("Ctrl+Alt+P", prefs.Phiby.Shortcut);
        Assert.False(prefs.Phiby.Permissions.Screen); // rien d'ouvert par défaut, sauf les cours Nemo
        Assert.True(prefs.Phiby.Permissions.Courses);
    }

    [Fact]
    public void Un_fournisseur_web_ne_peut_pas_etre_celui_de_phiby()
    {
        var prefs = new AiPrefs { Phiby = new PhibyPrefs { Provider = AiProviders.ClaudeWeb } }.Normalized();
        Assert.Equal(AiProviders.OpenAi, prefs.Phiby.Provider);
    }

    [Fact]
    public void Valeurs_inconnues_retombent_sur_des_valeurs_sures()
    {
        var prefs = new AiPrefs
        {
            SessionProvider = "n'importe quoi",
            Phiby = new PhibyPrefs { Provider = AiProviders.Gemini, Effort = "enorme", Shortcut = "pas un raccourci", Model = "  " }
        }.Normalized();
        Assert.Equal("", prefs.SessionProvider);
        Assert.Equal("gemini-2.5-flash", prefs.Phiby.Model);
        Assert.Equal("auto", prefs.Phiby.Effort);
        Assert.Equal("Ctrl+Alt+P", prefs.Phiby.Shortcut);
    }

    [Fact]
    public void Choix_par_fournisseur_garde_un_modele_libre()
    {
        var prefs = AiPrefs.Default.WithChoice(AiProviders.Gemini, new ModelEffort("gemini-3-pro", "high"));
        Assert.Equal(new ModelEffort("gemini-3-pro", "high"), prefs.ChoiceFor(AiProviders.Gemini));
        Assert.Equal("gpt-5.1", prefs.ChoiceFor(AiProviders.OpenAi).Model);
        Assert.Equal("auto", AiPrefs.Default.WithChoice(AiProviders.Gemini, new ModelEffort("x", "nul")).ChoiceFor(AiProviders.Gemini).Effort);
    }

    [Fact]
    public void Les_fournisseurs_natifs_sont_ceux_sans_interface()
    {
        Assert.All(AiProviders.Natives, p => Assert.True(p.IsNative));
        Assert.DoesNotContain(AiProviders.Natives, p => p.Id is AiProviders.ClaudeWeb or AiProviders.ChatGptWeb);
        Assert.Equal(AiProviders.ClaudeWeb, AiProviders.FindOrDefault("?").Id);
    }
}

public class SecretVaultTests
{
    [Fact]
    public void Aller_retour_chiffre_sur_le_disque()
    {
        var path = Path.Combine(Path.GetTempPath(), "nemo-vault-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var vault = new SecretVault(path, new XorProtector());
            vault.Set("apikey-gemini", "AIza-secret");
            Assert.Equal("AIza-secret", new SecretVault(path, new XorProtector()).Get("apikey-gemini"));
            Assert.DoesNotContain("AIza-secret", File.ReadAllText(path));
            vault.Remove("apikey-gemini");
            Assert.False(new SecretVault(path, new XorProtector()).Has("apikey-gemini"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Fichier_abime_donne_un_coffre_vide()
    {
        var path = Path.Combine(Path.GetTempPath(), "nemo-vault-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, "{ pas du json");
        try { Assert.Null(new SecretVault(path, new XorProtector()).Get("x")); }
        finally { File.Delete(path); }
    }
}

public class OpenAiDeviceAuthTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 21, 10, 0, 0, TimeSpan.Zero);

    private static string Jwt(object claims)
    {
        static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return B64("{\"alg\":\"none\"}") + "." + B64(System.Text.Json.JsonSerializer.Serialize(claims)) + ".sig";
    }

    private static string TokenJson(string account = "acc-42", long exp = 1_900_000_000) =>
        $$"""{"id_token":"{{Jwt(new Dictionary<string, object> { ["https://api.openai.com/auth"] = new { chatgpt_account_id = account } })}}","access_token":"{{Jwt(new { exp })}}","refresh_token":"r1"}""";

    [Fact]
    public async Task Code_demande_avec_le_client_id_du_cli_officiel()
    {
        var handler = new FakeHandler().Reply(HttpStatusCode.OK, """{"device_auth_id":"dev1","user_code":"ABCD-1234","interval":"5"}""");
        var code = await new OpenAiDeviceAuth(new HttpClient(handler)).RequestCodeAsync(Now);
        Assert.Equal("ABCD-1234", code.UserCode);
        Assert.Equal("https://auth.openai.com/codex/device", code.VerificationUrl);
        Assert.Equal(TimeSpan.FromSeconds(5), code.Interval);
        Assert.Equal(Now + OpenAiDeviceAuth.Timeout, code.ExpiresAt);
        Assert.Equal("https://auth.openai.com/api/accounts/deviceauth/usercode", handler.Seen[0].Request.RequestUri!.ToString());
        Assert.Contains("app_EMoamEEZ73f0CkXaXp7hrann", handler.Seen[0].Body);
    }

    [Fact]
    public async Task Connexion_par_code_non_activee_est_expliquee()
    {
        var handler = new FakeHandler().Reply(HttpStatusCode.NotFound, "{}");
        var ex = await Assert.ThrowsAsync<AiAuthException>(() => new OpenAiDeviceAuth(new HttpClient(handler)).RequestCodeAsync(Now));
        Assert.True(ex.NotEnabled);
    }

    [Fact]
    public async Task Attente_puis_echange_contre_les_jetons()
    {
        var handler = new FakeHandler()
            .Reply(HttpStatusCode.Forbidden, "{}")     // pas encore saisi
            .Reply(HttpStatusCode.NotFound, "{}")      // pas encore non plus
            .Reply(HttpStatusCode.OK, """{"authorization_code":"AUTH","code_challenge":"c","code_verifier":"V"}""")
            .Reply(HttpStatusCode.OK, TokenJson());
        var code = new DeviceCode("dev1", "ABCD", "https://auth.openai.com/codex/device", TimeSpan.FromSeconds(5), Now.AddMinutes(15));
        var waits = new List<TimeSpan>();
        var tokens = await new OpenAiDeviceAuth(new HttpClient(handler)).WaitForTokensAsync(code, () => Now, (span, _) => { waits.Add(span); return Task.CompletedTask; });

        Assert.Equal(2, waits.Count);
        Assert.Equal("acc-42", tokens.AccountId);
        Assert.Equal("r1", tokens.RefreshToken);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_900_000_000), tokens.ExpiresAt);
        var exchange = handler.Seen[3];
        Assert.Equal("https://auth.openai.com/oauth/token", exchange.Request.RequestUri!.ToString());
        Assert.Contains("grant_type=authorization_code", exchange.Body);
        Assert.Contains("code_verifier=V", exchange.Body);
        Assert.Contains(Uri.EscapeDataString("https://auth.openai.com/deviceauth/callback"), exchange.Body);
    }

    [Fact]
    public async Task Code_expire_apres_quinze_minutes()
    {
        var handler = new FakeHandler();
        var code = new DeviceCode("d", "u", "v", TimeSpan.FromSeconds(5), Now);
        await Assert.ThrowsAsync<AiAuthException>(() => new OpenAiDeviceAuth(new HttpClient(handler)).WaitForTokensAsync(code, () => Now.AddSeconds(1), (_, _) => Task.CompletedTask));
    }

    [Fact]
    public async Task Renouvellement_en_json_garde_le_compte()
    {
        var handler = new FakeHandler().Reply(HttpStatusCode.OK, """{"access_token":"new.token.x","refresh_token":"r2"}""");
        var old = new OpenAiTokens("old", "r1", null, "acc-1", Now);
        var fresh = await new OpenAiDeviceAuth(new HttpClient(handler)).RefreshAsync(old, Now);
        Assert.Equal("r2", fresh.RefreshToken);
        Assert.Equal("acc-1", fresh.AccountId);
        Assert.Contains("\"grant_type\":\"refresh_token\"", handler.Seen[0].Body);
    }

    [Fact]
    public void Jetons_a_renouveler_deux_minutes_avant_la_fin()
    {
        var tokens = new OpenAiTokens("a", "r", null, null, Now.AddMinutes(10));
        Assert.False(tokens.NeedsRefresh(Now));
        Assert.True(tokens.NeedsRefresh(Now.AddMinutes(8).AddSeconds(1)));
        Assert.Equal(tokens, OpenAiTokens.Parse(tokens.Serialize()));
    }
}

public class SseTests
{
    [Fact]
    public async Task Evenements_nommes_commentaires_et_donnees_multilignes()
    {
        var text = ": ping\nevent: a\ndata: un\n\ndata: deux\ndata: lignes\n\ndata: [DONE]\n\n";
        var items = new List<Sse.Message>();
        await foreach (var m in Sse.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(text)))) items.Add(m);
        Assert.Equal([new Sse.Message("a", "un"), new Sse.Message(null, "deux\nlignes"), new Sse.Message(null, "[DONE]")], items);
    }
}

public class LlmClientTests
{
    private sealed class ConcurrentRefreshHandler : HttpMessageHandler
    {
        private int _refreshCount;
        private int _responseCount;
        public int RefreshCount => Volatile.Read(ref _refreshCount);
        public int ResponseCount => Volatile.Read(ref _responseCount);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/oauth/token", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _refreshCount);
                await Task.Delay(80, cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"access_token\":\"fresh.token.x\",\"refresh_token\":\"r2\"}", Encoding.UTF8, "application/json")
                };
            }

            Interlocked.Increment(ref _responseCount);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("data: {\"type\":\"response.completed\",\"response\":{}}\n\n", Encoding.UTF8, "text/event-stream")
            };
        }
    }

    private static LlmRequest Request(params LlmMessage[] messages) =>
        new("m", "high", "Tu es Phiby.", messages, [new LlmTool("lire", "Lit un fichier", """{"type":"object","properties":{"chemin":{"type":"string"}}}""")]);

    private static async Task<List<LlmEvent>> Collect(ILlmClient client, LlmRequest request)
    {
        var events = new List<LlmEvent>();
        await foreach (var e in client.StreamAsync(request)) events.Add(e);
        return events;
    }

    // ---- OpenAI (abonnement) ----

    private static OpenAiCodexClient OpenAi(FakeHandler handler, out SecretVault vault, OpenAiTokens? tokens = null)
    {
        var path = Path.Combine(Path.GetTempPath(), "nemo-vault-" + Guid.NewGuid().ToString("N") + ".json");
        vault = new SecretVault(path, new XorProtector());
        vault.Set(SecretVault.OpenAiTokens, (tokens ?? new OpenAiTokens("tok", "r", null, "acc-9", DateTimeOffset.Now.AddHours(1))).Serialize());
        var http = new HttpClient(handler);
        return new OpenAiCodexClient(http, new OpenAiDeviceAuth(http), vault);
    }

    [Fact]
    public async Task OpenAi_texte_et_appel_d_outil()
    {
        var handler = new FakeHandler().Sse("""
            event: response.output_text.delta
            data: {"type":"response.output_text.delta","delta":"Bon"}

            event: response.output_text.delta
            data: {"type":"response.output_text.delta","delta":"jour"}

            data: {"type":"response.output_item.done","item":{"type":"function_call","call_id":"c1","name":"lire","arguments":"{\"chemin\":\"a.md\"}"}}

            data: {"type":"response.completed","response":{}}

            """.Replace("\r", ""));
        var events = await Collect(OpenAi(handler, out _), Request(LlmMessage.User("salut")));

        Assert.Equal("Bonjour", string.Concat(events.OfType<TextDelta>().Select(e => e.Text)));
        var call = Assert.Single(events.OfType<ToolCallEvent>()).Call;
        Assert.Equal(("c1", "lire", """{"chemin":"a.md"}"""), (call.Id, call.Name, call.ArgumentsJson));
        Assert.IsType<DoneEvent>(events.Last());

        var (sent, body) = handler.Seen[0];
        Assert.Equal("https://chatgpt.com/backend-api/codex/responses", sent.RequestUri!.ToString());
        Assert.Equal("Bearer tok", sent.Headers.Authorization!.ToString());
        Assert.Equal("acc-9", sent.Headers.GetValues("chatgpt-account-id").Single());
        Assert.Equal("nemo-pc", sent.Headers.GetValues("originator").Single());
        Assert.Equal(OpenAiCodexClient.CatalogClientVersion, sent.Headers.GetValues("version").Single());
        Assert.Equal($"nemo-pc/{OpenAiCodexClient.CatalogClientVersion}", sent.Headers.UserAgent.ToString());
        var json = JsonNode.Parse(body)!;
        Assert.True(json["stream"]!.GetValue<bool>());
        Assert.False(json["store"]!.GetValue<bool>());
        Assert.Equal("Tu es Phiby.", json["instructions"]!.GetValue<string>());
        Assert.Equal("high", json["reasoning"]!["effort"]!.GetValue<string>());
        Assert.Equal("function", json["tools"]![0]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void OpenAi_historique_avec_outil_et_image()
    {
        var request = Request(
            LlmMessage.User("regarde"),
            LlmMessage.Assistant([new TextPart("Je regarde."), new ToolCallPart("c1", "lire", "{}")]),
            LlmMessage.User([new ToolResultPart("c1", "lire", "contenu"), new ImagePart("image/png", "AAA")]));
        var input = (JsonArray)OpenAiCodexClient.BuildBody(request)["input"]!;
        Assert.Equal(["message", "message", "function_call", "function_call_output", "message"], input.Select(i => i!["type"]!.GetValue<string>()).ToArray());
        Assert.Equal("contenu", input[3]!["output"]!.GetValue<string>());
        Assert.Equal("data:image/png;base64,AAA", input[4]!["content"]![0]!["image_url"]!.GetValue<string>());
    }

    [Fact]
    public void Un_pdf_est_envoye_comme_fichier_ou_document_selon_le_fournisseur()
    {
        var request = Request(LlmMessage.User([new TextPart("lis"), new ImagePart("application/pdf", "JVBER")]));
        var openAi = (JsonArray)OpenAiCodexClient.BuildBody(request)["input"]!;
        Assert.Equal("input_file", openAi[0]!["content"]![1]!["type"]!.GetValue<string>());
        var claude = (JsonArray)AnthropicClient.BuildBody(request)["messages"]!;
        Assert.Equal("document", claude[0]!["content"]![1]!["type"]!.GetValue<string>());
        var gemini = (JsonArray)GeminiClient.BuildBody(request)["contents"]!;
        Assert.Equal("application/pdf", gemini[0]!["parts"]![1]!["inlineData"]!["mimeType"]!.GetValue<string>());
    }

    [Fact]
    public async Task OpenAi_renouvelle_le_jeton_et_le_range_dans_le_coffre()
    {
        var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, """{"access_token":"fresh.tok.x","refresh_token":"r2"}""")
            .Sse("data: {\"type\":\"response.completed\",\"response\":{}}\n\n");
        var client = OpenAi(handler, out var vault, new OpenAiTokens("old", "r1", null, "acc-9", DateTimeOffset.Now.AddSeconds(30)));
        await Collect(client, Request(LlmMessage.User("x")));
        Assert.Equal("Bearer fresh.tok.x", handler.Seen[1].Request.Headers.Authorization!.ToString());
        Assert.Equal("r2", OpenAiTokens.Parse(vault.Get(SecretVault.OpenAiTokens))!.RefreshToken);
    }

    [Fact]
    public async Task OpenAi_sans_connexion_demande_de_se_connecter()
    {
        var vault = new SecretVault(Path.Combine(Path.GetTempPath(), "nemo-vault-" + Guid.NewGuid().ToString("N") + ".json"), new XorProtector());
        var http = new HttpClient(new FakeHandler());
        var ex = await Assert.ThrowsAsync<LlmException>(() => Collect(new OpenAiCodexClient(http, new OpenAiDeviceAuth(http), vault), Request(LlmMessage.User("x"))));
        Assert.True(ex.AuthProblem);
    }

    [Fact]
    public async Task OpenAi_erreur_401_apres_renouvellement_reste_un_probleme_de_connexion()
    {
        // 401 -> renouvellement forcé du jeton -> nouvel essai -> toujours 401 : compte à reconnecter.
        var handler = new FakeHandler()
            .Reply(HttpStatusCode.Unauthorized, """{"error":{"message":"Token expired"}}""")
            .Reply(HttpStatusCode.OK, """{"access_token":"fresh.tok.x","refresh_token":"r2"}""")
            .Reply(HttpStatusCode.Unauthorized, """{"error":{"message":"Token expired"}}""");
        var ex = await Assert.ThrowsAsync<LlmException>(() => Collect(OpenAi(handler, out _), Request(LlmMessage.User("x"))));
        Assert.True(ex.AuthProblem);
        Assert.Contains("Token expired", ex.Message);
    }

    [Fact]
    public async Task OpenAi_jeton_expire_malgre_une_date_valide_est_renouvele_de_force_puis_reessaye()
    {
        // Constaté le 18/11/2026 : « Your authentication token has expired » alors que l'expiration lue dans le jeton paraissait lointaine.
        var handler = new FakeHandler()
            .Reply(HttpStatusCode.Unauthorized, """{"error":{"message":"Your authentication token has expired. Please try refreshing it."}}""")
            .Reply(HttpStatusCode.OK, """{"access_token":"fresh.tok.x","refresh_token":"r2"}""")
            .Sse("data: {\"type\":\"response.completed\",\"response\":{}}\n\n");
        var client = OpenAi(handler, out var vault, new OpenAiTokens("old", "r1", null, "acc-9", DateTimeOffset.Now.AddHours(5)));
        await Collect(client, Request(LlmMessage.User("x")));
        Assert.Equal("Bearer fresh.tok.x", handler.Seen[2].Request.Headers.Authorization!.ToString());
        Assert.Equal("r2", OpenAiTokens.Parse(vault.Get(SecretVault.OpenAiTokens))!.RefreshToken);
    }

    [Fact]
    public async Task OpenAi_refus_invalid_api_key_ne_consomme_pas_le_refresh_token()
    {
        const string leakedKey = "sk-svcac-test-secret-abcdef";
        var handler = new FakeHandler().Reply(HttpStatusCode.Unauthorized,
            $$$"""{"error":{"code":"invalid_api_key","message":"Incorrect API key provided: {{{leakedKey}}}"}}""",
            requestId: "req-test-123");

        var ex = await Assert.ThrowsAsync<LlmException>(() => Collect(OpenAi(handler, out _), Request(LlmMessage.User("x"))));

        Assert.True(ex.AuthProblem);
        Assert.Contains("invalid_api_key", ex.Message);
        Assert.Contains("référence req-test-123", ex.Message);
        Assert.DoesNotContain(leakedKey, ex.Message);
        Assert.Single(handler.Seen); // aucune tentative de refresh ne part à auth.openai.com
        Assert.False(OpenAiCodexClient.IsExpiredToken(ex));
    }

    [Fact]
    public async Task OpenAi_renouvellements_concurrents_du_meme_compte_sont_coalesces()
    {
        var path = Path.Combine(Path.GetTempPath(), "nemo-vault-" + Guid.NewGuid().ToString("N") + ".json");
        var vault = new SecretVault(path, new XorProtector());
        vault.Set("shared-oauth-test", new OpenAiTokens("old", "r1", null, "acc-9", DateTimeOffset.Now.AddSeconds(30)).Serialize());
        var handler = new ConcurrentRefreshHandler();
        using var http = new HttpClient(handler);
        var auth = new OpenAiDeviceAuth(http);
        var first = new OpenAiCodexClient(http, auth, vault, secretName: "shared-oauth-test");
        var second = new OpenAiCodexClient(http, auth, vault, secretName: "shared-oauth-test");

        await Task.WhenAll(Collect(first, Request(LlmMessage.User("un"))), Collect(second, Request(LlmMessage.User("deux"))));

        Assert.Equal(1, handler.RefreshCount);
        Assert.Equal(2, handler.ResponseCount);
        Assert.Equal("r2", OpenAiTokens.Parse(vault.Get("shared-oauth-test"))!.RefreshToken);
    }

    // ---- Gemini ----

    [Fact]
    public async Task Gemini_texte_appel_d_outil_et_cle_en_en_tete()
    {
        var handler = new FakeHandler().Sse("""
            data: {"candidates":[{"content":{"parts":[{"text":"Salut "}]}}]}

            data: {"candidates":[{"content":{"parts":[{"text":"!"},{"functionCall":{"name":"lire","args":{"chemin":"a.md"}},"thoughtSignature":"sig"}]},"finishReason":"STOP"}]}

            """.Replace("\r", ""));
        var events = await Collect(new GeminiClient(new HttpClient(handler), () => "AIza-key"), Request(LlmMessage.User("x")));

        Assert.Equal("Salut !", string.Concat(events.OfType<TextDelta>().Select(e => e.Text)));
        var call = Assert.Single(events.OfType<ToolCallEvent>()).Call;
        Assert.Equal("lire", call.Name);
        Assert.Equal("sig", call.Signature);
        Assert.Equal("""{"chemin":"a.md"}""", call.ArgumentsJson);
        var sent = handler.Seen[0].Request;
        Assert.Equal("AIza-key", sent.Headers.GetValues("x-goog-api-key").Single());
        Assert.DoesNotContain("AIza-key", sent.RequestUri!.ToString()); // jamais dans l'adresse
        Assert.Contains(":streamGenerateContent?alt=sse", sent.RequestUri.ToString());
    }

    [Fact]
    public void Gemini_corps_effort_outils_et_resultats()
    {
        var request = Request(
            LlmMessage.User("x"),
            LlmMessage.Assistant([new ToolCallPart("c1", "lire", "{\"chemin\":\"a\"}", "sig")]),
            LlmMessage.User([new ToolResultPart("c1", "lire", "contenu")])) with { Effort = "low" };
        var body = GeminiClient.BuildBody(request);
        Assert.Equal("Tu es Phiby.", body["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>());
        Assert.Equal(512, body["generationConfig"]!["thinkingConfig"]!["thinkingBudget"]!.GetValue<int>());
        var contents = (JsonArray)body["contents"]!;
        Assert.Equal("model", contents[1]!["role"]!.GetValue<string>());
        Assert.Equal("sig", contents[1]!["parts"]![0]!["thoughtSignature"]!.GetValue<string>());
        Assert.Equal("contenu", contents[2]!["parts"]![0]!["functionResponse"]!["response"]!["result"]!.GetValue<string>());
        Assert.NotNull(body["tools"]![0]!["functionDeclarations"]);
        Assert.Null(GeminiClient.BuildBody(request with { Effort = "auto" })["generationConfig"]!["thinkingConfig"]);
    }

    [Fact]
    public async Task Gemini_cle_invalide_repond_400_mais_reste_un_probleme_de_connexion()
    {
        var handler = new FakeHandler().Reply(HttpStatusCode.BadRequest, """{"error":{"code":400,"message":"API key not valid. Please pass a valid API key.","status":"INVALID_ARGUMENT","details":[{"reason":"API_KEY_INVALID"}]}}""");
        var ex = await Assert.ThrowsAsync<LlmException>(() => Collect(new GeminiClient(new HttpClient(handler), () => "mauvaise"), Request(LlmMessage.User("x"))));
        Assert.True(ex.AuthProblem);
        Assert.Contains("API key not valid", ex.Message);
    }

    [Fact]
    public async Task Gemini_sans_cle_demande_la_cle()
    {
        var ex = await Assert.ThrowsAsync<LlmException>(() => Collect(new GeminiClient(new HttpClient(new FakeHandler()), () => null), Request(LlmMessage.User("x"))));
        Assert.True(ex.AuthProblem);
    }

    // ---- Claude (clé d'API) ----

    [Fact]
    public async Task Claude_flux_texte_reflexion_et_outil()
    {
        var handler = new FakeHandler().Sse("""
            event: content_block_start
            data: {"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}

            event: content_block_delta
            data: {"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"SIG"}}

            event: content_block_stop
            data: {"type":"content_block_stop","index":0}

            event: content_block_start
            data: {"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}

            event: content_block_delta
            data: {"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"Voyons."}}

            event: content_block_start
            data: {"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"tu1","name":"lire","input":{}}}

            event: content_block_delta
            data: {"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{\"chemin\":"}}

            event: content_block_delta
            data: {"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"\"a.md\"}"}}

            event: content_block_stop
            data: {"type":"content_block_stop","index":2}

            event: message_delta
            data: {"type":"message_delta","delta":{"stop_reason":"tool_use"}}

            event: message_stop
            data: {"type":"message_stop"}

            """.Replace("\r", ""));
        var events = await Collect(new AnthropicClient(new HttpClient(handler), () => "sk-ant-key"), Request(LlmMessage.User("x")));

        Assert.Equal("Voyons.", string.Concat(events.OfType<TextDelta>().Select(e => e.Text)));
        Assert.Equal("SIG", Assert.Single(events.OfType<ThinkingEvent>()).Thinking.Signature);
        var call = Assert.Single(events.OfType<ToolCallEvent>()).Call;
        Assert.Equal(("tu1", "lire", """{"chemin":"a.md"}"""), (call.Id, call.Name, call.ArgumentsJson));

        var sent = handler.Seen[0];
        Assert.Equal("sk-ant-key", sent.Request.Headers.GetValues("x-api-key").Single());
        Assert.Equal("2023-06-01", sent.Request.Headers.GetValues("anthropic-version").Single());
        var json = JsonNode.Parse(sent.Body)!;
        Assert.Equal("high", json["output_config"]!["effort"]!.GetValue<string>());
        Assert.Null(json["thinking"]);      // refusé (400) par les modèles Claude 5
        Assert.Null(json["temperature"]);
        Assert.Equal("auto", json["tool_choice"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void Claude_renvoie_la_reflexion_et_les_resultats_d_outils()
    {
        var request = Request(
            LlmMessage.User("x"),
            LlmMessage.Assistant([new ThinkingPart("", "SIG"), new ToolCallPart("tu1", "lire", "{}")]),
            LlmMessage.User([new ToolResultPart("tu1", "lire", "boum", IsError: true), new ImagePart("image/png", "AAA")]));
        var messages = (JsonArray)AnthropicClient.BuildBody(request)["messages"]!;
        Assert.Equal("thinking", messages[1]!["content"]![0]!["type"]!.GetValue<string>());
        Assert.Equal("SIG", messages[1]!["content"]![0]!["signature"]!.GetValue<string>());
        Assert.Equal("tool_result", messages[2]!["content"]![0]!["type"]!.GetValue<string>()); // d'abord les résultats, puis l'image
        Assert.True(messages[2]!["content"]![0]!["is_error"]!.GetValue<bool>());
        Assert.Equal("image", messages[2]!["content"]![1]!["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task Claude_effort_auto_n_envoie_rien()
    {
        var handler = new FakeHandler().Sse("event: message_stop\ndata: {\"type\":\"message_stop\"}\n\n");
        await Collect(new AnthropicClient(new HttpClient(handler), () => "k"), Request(LlmMessage.User("x")) with { Effort = "auto" });
        Assert.Null(JsonNode.Parse(handler.Seen[0].Body)!["output_config"]);
    }
}

public class AgentLoopTests
{
    private sealed class ScriptedClient(params LlmEvent[][] turns) : ILlmClient
    {
        public readonly List<LlmRequest> Requests = [];
        private int _turn;

        public async IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            Requests.Add(request with { Messages = request.Messages.ToList() });
            foreach (var e in turns[Math.Min(_turn++, turns.Length - 1)]) yield return e;
            await Task.CompletedTask;
        }
    }

    private sealed class FakeTools(Func<string, ToolOutcome> run) : IToolSource
    {
        public IReadOnlyList<LlmTool> Tools { get; } = [new LlmTool("lire", "", """{"type":"object"}""")];
        public bool Owns(string toolName) => toolName == "lire";
        public Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct) => Task.FromResult(run(argumentsJson));
    }

    [Fact]
    public async Task Outil_appele_puis_reponse_finale()
    {
        var client = new ScriptedClient(
            [new TextDelta("Je lis. "), new ToolCallEvent(new ToolCallPart("c1", "lire", """{"a":1}""")), new DoneEvent()],
            [new TextDelta("Voilà."), new DoneEvent()]);
        var history = new List<LlmMessage> { LlmMessage.User("aide-moi") };
        var events = new List<AgentEvent>();
        await new AgentLoop(client, [new FakeTools(_ => new ToolOutcome("contenu", Image: new ImagePart("image/png", "AAA")))])
            .RunAsync("m", "auto", "sys", history, events.Add, CancellationToken.None);

        Assert.Equal(["user", "assistant", "user", "assistant"], history.Select(m => m.Role.ToString().ToLowerInvariant()).ToArray());
        var results = history[2].Parts;
        Assert.IsType<ToolResultPart>(results[0]);
        Assert.IsType<ImagePart>(results[1]);               // l'image suit les résultats
        Assert.Equal(2, client.Requests.Count);
        Assert.Equal(3, client.Requests[1].Messages.Count);  // le 2e tour voit l'appel et son résultat
        Assert.Contains(events, e => e is AgentToolStarted { Name: "lire" });
        Assert.Contains(events, e => e is AgentToolFinished { Ok: true });
        Assert.Equal("Je lis. Voilà.", string.Concat(events.OfType<AgentText>().Select(e => e.Text)));
        Assert.IsType<AgentFinished>(events.Last());
    }

    [Fact]
    public async Task Un_outil_qui_plante_renvoie_l_erreur_au_modele()
    {
        var client = new ScriptedClient(
            [new ToolCallEvent(new ToolCallPart("c1", "lire", "{}")), new DoneEvent()],
            [new TextDelta("Désolé."), new DoneEvent()]);
        var history = new List<LlmMessage> { LlmMessage.User("x") };
        await new AgentLoop(client, [new FakeTools(_ => throw new IOException("disque absent"))]).RunAsync("m", "auto", "s", history, _ => { }, CancellationToken.None);
        var result = Assert.IsType<ToolResultPart>(history[2].Parts[0]);
        Assert.True(result.IsError);
        Assert.Contains("disque absent", result.Text);
    }

    [Fact]
    public async Task Outil_inconnu_est_une_erreur_pas_un_plantage()
    {
        var client = new ScriptedClient(
            [new ToolCallEvent(new ToolCallPart("c1", "fantome", "{}")), new DoneEvent()],
            [new DoneEvent()]);
        var history = new List<LlmMessage> { LlmMessage.User("x") };
        await new AgentLoop(client, [new FakeTools(_ => new ToolOutcome("ok"))]).RunAsync("m", "auto", "s", history, _ => { }, CancellationToken.None);
        Assert.True(Assert.IsType<ToolResultPart>(history[2].Parts[0]).IsError);
    }

    [Fact]
    public async Task Un_modele_qui_boucle_est_arrete()
    {
        var client = new ScriptedClient([new ToolCallEvent(new ToolCallPart("c", "lire", "{}")), new DoneEvent()]);
        var history = new List<LlmMessage> { LlmMessage.User("x") };
        var events = new List<AgentEvent>();
        await new AgentLoop(client, [new FakeTools(_ => new ToolOutcome("ok"))]).RunAsync("m", "auto", "s", history, events.Add, CancellationToken.None);
        Assert.Equal(AgentLoop.MaxSteps, client.Requests.Count);
        Assert.True(Assert.IsType<AgentFinished>(events.Last()).StepLimit);
    }

    [Fact]
    public async Task La_borne_d_etapes_se_regle_mais_reste_plafonnee()
    {
        var client = new ScriptedClient([new ToolCallEvent(new ToolCallPart("c", "lire", "{}")), new DoneEvent()]);
        await new AgentLoop(client, [new FakeTools(_ => new ToolOutcome("ok"))]).RunAsync("m", "auto", "s", [LlmMessage.User("x")], _ => { }, CancellationToken.None, maxSteps: 16);
        Assert.Equal(16, client.Requests.Count);
        var greedy = new ScriptedClient([new ToolCallEvent(new ToolCallPart("c", "lire", "{}")), new DoneEvent()]);
        await new AgentLoop(greedy, [new FakeTools(_ => new ToolOutcome("ok"))]).RunAsync("m", "auto", "s", [LlmMessage.User("x")], _ => { }, CancellationToken.None, maxSteps: 1000);
        Assert.Equal(30, greedy.Requests.Count);
    }
}

public class McpClientTests
{
    [Fact]
    public async Task Connexion_liste_filtree_et_appel()
    {
        var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, """{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"2025-03-26"}}""")
            .Reply(HttpStatusCode.Accepted, "")
            .Reply(HttpStatusCode.OK, """{"jsonrpc":"2.0","id":2,"result":{"tools":[{"name":"read_class_course","description":"Lit un cours","inputSchema":{"type":"object","properties":{"path":{"type":"string"}}}},{"name":"publish_exercise","description":"x","inputSchema":{"type":"object"}}]}}""")
            .Sse("event: message\ndata: {\"jsonrpc\":\"2.0\",\"id\":3,\"result\":{\"content\":[{\"type\":\"text\",\"text\":\"Chapitre 1\"}]}}\n\n");
        var mcp = new McpClient(new HttpClient(handler), "https://nemo.example/mcp?key=nm_x", name => name.StartsWith("read_"));
        await mcp.ConnectAsync(CancellationToken.None);

        Assert.Equal(["read_class_course"], mcp.Tools.Select(t => t.Name).ToArray());
        Assert.True(mcp.Owns("read_class_course"));
        Assert.False(mcp.Owns("publish_exercise")); // filtré : Phiby ne publie rien

        var outcome = await mcp.CallAsync("read_class_course", """{"path":"maths/ch1"}""", CancellationToken.None);
        Assert.Equal("Chapitre 1", outcome.Text);
        Assert.False(outcome.IsError);
        Assert.Contains("\"method\":\"tools/call\"", handler.Seen[3].Body);
        Assert.Contains("maths/ch1", handler.Seen[3].Body);
    }

    [Fact]
    public async Task Erreur_d_outil_et_erreur_http()
    {
        var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, """{"jsonrpc":"2.0","id":1,"result":{}}""")
            .Reply(HttpStatusCode.Accepted, "")
            .Reply(HttpStatusCode.OK, """{"jsonrpc":"2.0","id":2,"result":{"tools":[]}}""")
            .Reply(HttpStatusCode.OK, """{"jsonrpc":"2.0","id":3,"result":{"isError":true,"content":[{"type":"text","text":"cours introuvable"}]}}""")
            .Reply(HttpStatusCode.Unauthorized, """{"error":"jeton refusé"}""");
        var mcp = new McpClient(new HttpClient(handler), "https://nemo.example/mcp?key=nm_x");
        await mcp.ConnectAsync(CancellationToken.None);
        var failed = await mcp.CallAsync("x", "{}", CancellationToken.None);
        Assert.True(failed.IsError);
        var ex = await Assert.ThrowsAsync<LlmException>(() => mcp.CallAsync("x", "{}", CancellationToken.None));
        Assert.True(ex.AuthProblem);
    }

    [Fact]
    public async Task Arguments_invalides_ne_partent_pas_au_serveur()
    {
        var handler = new FakeHandler();
        var outcome = await new McpClient(new HttpClient(handler), "https://x/mcp").CallAsync("x", "{ pas du json", CancellationToken.None);
        Assert.True(outcome.IsError);
        Assert.Empty(handler.Seen);
    }
}

public class NativeSessionPromptTests
{
    [Fact]
    public void La_commande_du_site_devient_une_consigne_ecrite_pour_un_modele_natif()
    {
        var command = NemoPc.ClaudeBuildPrompt.BuildCommandPromptText(NemoPc.Core.Models.BuildReason.FreeNormal, 25, DateTimeOffset.Now.AddMinutes(25), "Maths", "le discriminant");
        Assert.StartsWith("/nemo:nemo-prompt-full", command);
        var written = NemoPc.Core.Assistants.AssistantSite.ChatGpt.Adapt(command);
        Assert.DoesNotContain("/nemo:nemo-prompt-", written);                 // pas de commande à barre oblique hors du site
        Assert.Contains("prepare_full_session", written);                // l'appel d'outil que le modèle doit faire
        Assert.Contains("\"subject\":\"Maths\"", written);
        Assert.Contains("\"device\":\"pc\"", written);                   // le serveur adapte la forme à un grand écran
        Assert.Contains("UN SEUL appel de publication", written);
    }

    [Fact]
    public void Le_modele_natif_doit_publier_pour_que_la_construction_compte()
    {
        Assert.True(SessionBuildAgent.IsPublishTool("publish_session"));
        Assert.True(SessionBuildAgent.IsPublishTool("publish_exercise"));
        Assert.False(SessionBuildAgent.IsPublishTool("prepare_full_session"));
        Assert.True(SessionBuildAgent.IsScanDoneTool("finish_exam_scan"));
    }

    private sealed class Script(params LlmEvent[][] turns) : ILlmClient
    {
        private int _turn;
        public async IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            foreach (var e in turns[Math.Min(_turn++, turns.Length - 1)]) yield return e;
        }
    }

    private sealed class Tools : IToolSource
    {
        public IReadOnlyList<LlmTool> Tools1 { get; } = [new LlmTool("prepare_full_session", "", """{"type":"object"}"""), new LlmTool("publish_session", "", """{"type":"object"}""")];
        public IReadOnlyList<LlmTool> ToolsList => Tools1;
        IReadOnlyList<LlmTool> IToolSource.Tools => Tools1;
        public bool Owns(string toolName) => true;
        public Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct) => Task.FromResult(new ToolOutcome("ok"));
    }

    [Fact]
    public async Task Construction_reussie_seulement_si_une_publication_a_abouti()
    {
        var ok = await SessionBuildAgent.RunAsync(
            new Script([new ToolCallEvent(new ToolCallPart("1", "prepare_full_session", "{}")), new DoneEvent()],
                       [new ToolCallEvent(new ToolCallPart("2", "publish_session", "{}")), new DoneEvent()],
                       [new TextDelta("Prête."), new DoneEvent()]),
            new Tools(), new ModelEffort("m", "auto"), "demande", null, CancellationToken.None);
        Assert.True(ok.Published);

        var silent = await SessionBuildAgent.RunAsync(new Script([new TextDelta("Voilà ta séance : …"), new DoneEvent()]), new Tools(), new ModelEffort("m", "auto"), "demande", null, CancellationToken.None);
        Assert.False(silent.Published);          // le modèle a « répondu » au lieu de publier : l'app retombe sur le site
        Assert.NotNull(silent.Error);
    }

    [Fact]
    public async Task Echec_du_fournisseur_est_un_resultat_pas_une_exception()
    {
        var failing = new FailingClient();
        var result = await SessionBuildAgent.RunAsync(failing, new Tools(), new ModelEffort("m", "auto"), "demande", null, CancellationToken.None);
        Assert.False(result.Published);
        Assert.Contains("réseau", result.Error);
    }

    private sealed class FailingClient : ILlmClient
    {
        public async IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            throw new LlmException("réseau coupé");
#pragma warning disable CS0162
            yield break;
#pragma warning restore CS0162
        }
    }
}
