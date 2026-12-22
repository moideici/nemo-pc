using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public class AiAccountBookTests
{
    private static SecretVault Vault() => new(Path.Combine(Path.GetTempPath(), "nemo-vault-" + Guid.NewGuid().ToString("N") + ".json"), new XorProtector());

    [Fact]
    public void Plusieurs_comptes_par_fournisseur_le_premier_est_par_defaut()
    {
        var a = new AiAccount("a", AiProviders.OpenAi, "Perso");
        var b = new AiAccount("b", AiProviders.OpenAi, "Famille");
        var g = new AiAccount("g", AiProviders.Gemini, "Clé 1");
        var prefs = AiPrefs.Default.WithAccount(a).WithAccount(b).WithAccount(g);
        Assert.Equal(["a", "b"], prefs.Ordered(AiProviders.OpenAi).Select(x => x.Id).ToArray());
        Assert.Equal(["g"], prefs.Ordered(AiProviders.Gemini).Select(x => x.Id).ToArray());
        Assert.Equal("a", prefs.DefaultAccount[AiProviders.OpenAi]);
    }

    [Fact]
    public void Compte_par_defaut_passe_en_tete_et_la_suppression_en_designe_un_autre()
    {
        var prefs = AiPrefs.Default
            .WithAccount(new AiAccount("a", AiProviders.OpenAi, "A")).WithAccount(new AiAccount("b", AiProviders.OpenAi, "B")).WithAccount(new AiAccount("c", AiProviders.OpenAi, "C"))
            .WithDefaultAccount("c");
        Assert.Equal(["c", "a", "b"], prefs.Ordered(AiProviders.OpenAi).Select(x => x.Id).ToArray());
        var without = prefs.WithoutAccount("c");
        Assert.Equal("a", without.DefaultAccount[AiProviders.OpenAi]);
        Assert.Equal(2, without.Accounts.Count);
        Assert.Empty(without.WithoutAccount("a").WithoutAccount("b").DefaultAccount);
    }

    [Fact]
    public void Renommer_ne_vide_jamais_le_nom_et_un_fournisseur_web_n_a_pas_de_compte()
    {
        var prefs = AiPrefs.Default.WithAccount(new AiAccount("a", AiProviders.Gemini, "Clé"));
        Assert.Equal("Clé", prefs.Renamed("a", "  ").Accounts[0].Label);
        Assert.Equal("École", prefs.Renamed("a", " École ").Accounts[0].Label);
        Assert.Empty(AiPrefs.Default.WithAccount(new AiAccount("w", AiProviders.ClaudeWeb, "Site")).Accounts);
    }

    [Fact]
    public void Comptes_survivent_a_l_enregistrement_sans_jamais_contenir_de_secret()
    {
        var path = Path.Combine(Path.GetTempPath(), "nemo-state-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new NemoPc.Core.Storage.StateStore(path);
            store.SetAiPrefs(AiPrefs.Default.WithAccount(new AiAccount("a", AiProviders.Gemini, "Clé perso")));
            Assert.Equal("Clé perso", new NemoPc.Core.Storage.StateStore(path).AiPrefs.Accounts.Single().Label);
            Assert.DoesNotContain("AIza", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Anciens_secrets_uniques_deviennent_le_compte_principal()
    {
        var vault = Vault();
        vault.Set(SecretVault.OpenAiTokens, """{"accessToken":"t"}""");
        vault.Set(SecretVault.ApiKey(AiProviders.Gemini), "AIza-legacy");
        var prefs = AiPrefs.Default.MigrateLegacySecrets(vault);

        var openAi = Assert.Single(prefs.Ordered(AiProviders.OpenAi));
        Assert.Equal("""{"accessToken":"t"}""", vault.Get(openAi.SecretName));
        Assert.Equal("AIza-legacy", vault.Get(Assert.Single(prefs.Ordered(AiProviders.Gemini)).SecretName));
        Assert.False(vault.Has(SecretVault.OpenAiTokens));   // déplacé, pas copié : un seul endroit

        var again = prefs.MigrateLegacySecrets(vault);        // idempotent
        Assert.Equal(prefs.Accounts.Count, again.Accounts.Count);
    }
}

public class FailoverClientTests
{
    private sealed class Scripted(Func<IAsyncEnumerable<LlmEvent>> run) : ILlmClient
    {
        public int Calls;
        public IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, CancellationToken ct = default) { Calls++; return run(); }
    }

    private static async IAsyncEnumerable<LlmEvent> Ok(string text)
    {
        await Task.CompletedTask;
        yield return new TextDelta(text);
        yield return new DoneEvent();
    }

    private static async IAsyncEnumerable<LlmEvent> Fail(LlmException ex)
    {
        await Task.CompletedTask;
        throw ex;
#pragma warning disable CS0162
        yield break;
#pragma warning restore CS0162
    }

    private static async IAsyncEnumerable<LlmEvent> FailAfterText()
    {
        await Task.CompletedTask;
        yield return new TextDelta("début");
        throw new LlmException("coupé", 429);
    }

    private static readonly LlmRequest Req = new("m", "auto", "s", [LlmMessage.User("x")], []);
    private static readonly AiAccount A = new("a", AiProviders.OpenAi, "A"), B = new("b", AiProviders.OpenAi, "B");

    private static async Task<string> Text(ILlmClient client)
    {
        var text = "";
        await foreach (var e in client.StreamAsync(Req)) if (e is TextDelta t) text += t.Text;
        return text;
    }

    [Fact]
    public async Task Quota_atteint_le_compte_suivant_prend_le_relais_et_le_premier_est_mis_en_pause()
    {
        var now = DateTimeOffset.Now;
        var cooldowns = new CooldownBook(() => now);
        var first = new Scripted(() => Fail(new LlmException("usage limit reached", 429)));
        var second = new Scripted(() => Ok("réponse de B"));
        var switched = new List<string>();
        var client = new FailoverClient([(A, first), (B, second)], cooldowns, (acc, _) => switched.Add(acc.Id));

        Assert.Equal("réponse de B", await Text(client));
        Assert.Equal(["a"], switched);
        Assert.True(cooldowns.IsCooling("a"));

        // Question suivante : A est en pause, on part directement sur B.
        Assert.Equal("réponse de B", await Text(client));
        Assert.Equal(1, first.Calls);
        Assert.Equal(2, second.Calls);

        now = now.AddMinutes(11); // la pause est finie : A est réessayé en premier
        await Text(new FailoverClient([(A, first), (B, second)], cooldowns));
        Assert.Equal(2, first.Calls);
    }

    [Fact]
    public async Task Une_demande_invalide_ne_change_pas_de_compte()
    {
        var first = new Scripted(() => Fail(new LlmException("Invalid request", 400)));
        var second = new Scripted(() => Ok("B"));
        var client = new FailoverClient([(A, first), (B, second)], new CooldownBook(() => DateTimeOffset.Now));
        await Assert.ThrowsAsync<LlmException>(() => Text(client));
        Assert.Equal(0, second.Calls);
    }

    [Fact]
    public async Task Une_coupure_en_pleine_reponse_n_est_jamais_rejouee_ailleurs()
    {
        var second = new Scripted(() => Ok("B"));
        var client = new FailoverClient([(A, new Scripted(FailAfterText)), (B, second)], new CooldownBook(() => DateTimeOffset.Now));
        await Assert.ThrowsAsync<LlmException>(() => Text(client));
        Assert.Equal(0, second.Calls); // la réponse serait coupée ou doublée
    }

    [Fact]
    public async Task Dernier_compte_en_echec_l_erreur_remonte()
    {
        var client = new FailoverClient(
            [(A, new Scripted(() => Fail(new LlmException("jeton refusé", 401, authProblem: true)))), (B, new Scripted(() => Fail(new LlmException("quota", 429))))],
            new CooldownBook(() => DateTimeOffset.Now));
        var ex = await Assert.ThrowsAsync<LlmException>(() => Text(client));
        Assert.Contains("quota", ex.Message);                      // l'erreur du DERNIER compte
        await Assert.ThrowsAsync<LlmException>(() => Text(new FailoverClient([], new CooldownBook(() => DateTimeOffset.Now))));
    }

    [Theory]
    [InlineData(429, "x", true)]
    [InlineData(503, "x", true)]
    [InlineData(402, "x", true)]
    [InlineData(400, "You exceeded your current quota", true)]
    [InlineData(400, "bad json", false)]
    [InlineData(404, "model not found", false)]
    public void Quand_changer_de_compte(int status, string message, bool expected) =>
        Assert.Equal(expected, FailoverClient.ShouldFailOver(new LlmException(message, status)));
}

public class MigrationTests
{
    [Theory]
    [InlineData("default", "gpt-5.1", "medium")]
    [InlineData("smallest", "gpt-5-mini", "low")]
    [InlineData("thinking", "gpt-5.1", "high")]
    [InlineData(null, "gpt-5.1", "medium")]
    public void Le_modele_du_site_devient_son_equivalent_natif(string? old, string model, string effort) =>
        Assert.Equal(new ModelEffort(model, effort), ChatGptMigration.MapModel(old));

    [Fact]
    public void La_migration_bascule_tout_d_un_coup_et_se_defait()
    {
        var account = new AiAccount("x", AiProviders.OpenAi, "Mon ChatGPT");
        var migrated = ChatGptMigration.Apply(AiPrefs.Default, "thinking", account);
        Assert.Equal(AiProviders.OpenAi, migrated.SessionProvider);
        Assert.Equal(new ModelEffort("gpt-5.1", "high"), migrated.ChoiceFor(AiProviders.OpenAi));
        Assert.Equal("x", migrated.DefaultAccount[AiProviders.OpenAi]);
        Assert.Equal(AiProviders.OpenAi, migrated.Phiby.Provider);
        Assert.Equal("high", migrated.Phiby.Effort);

        var reverted = ChatGptMigration.Revert(migrated);
        Assert.Equal("", reverted.SessionProvider);
        Assert.Single(reverted.Accounts);          // les comptes restent
    }

    [Fact]
    public void La_migration_n_est_proposee_que_depuis_ChatGPT_sur_le_site()
    {
        Assert.True(ChatGptMigration.ShouldOffer(AiPrefs.Default, "chatgpt"));
        Assert.False(ChatGptMigration.ShouldOffer(AiPrefs.Default, "claude"));
        Assert.False(ChatGptMigration.ShouldOffer(AiPrefs.Default with { SessionProvider = AiProviders.OpenAi }, "chatgpt"));
    }

    private sealed class Fake(Func<IAsyncEnumerable<LlmEvent>> run) : ILlmClient
    {
        public IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, CancellationToken ct = default) => run();
    }

    private static async IAsyncEnumerable<LlmEvent> Say(string text)
    {
        await Task.CompletedTask;
        yield return new TextDelta(text);
        yield return new DoneEvent();
    }

    private static async IAsyncEnumerable<LlmEvent> Boom()
    {
        await Task.CompletedTask;
        throw new LlmException("Token expired", 401, authProblem: true);
#pragma warning disable CS0162
        yield break;
#pragma warning restore CS0162
    }

    [Fact]
    public async Task Verification_modele_et_outils_chacun_son_verdict()
    {
        var reported = new List<HealthStep>();
        var ok = await AiHealthCheck.RunAsync(new Fake(() => Say("ok")), new ModelEffort("gpt-5.1", "auto"),
            _ => Task.FromResult<IReadOnlyList<string>>(["prepare_full_session", "publish_session", "get_grades"]), reported.Add, CancellationToken.None);
        Assert.True(AiHealthCheck.AllOk(ok));
        Assert.Equal(2, reported.Count);

        var bad = await AiHealthCheck.RunAsync(new Fake(Boom), new ModelEffort("m", "auto"),
            _ => Task.FromResult<IReadOnlyList<string>>(["get_grades"]), null, CancellationToken.None);
        Assert.False(bad[0].Ok);
        Assert.Contains("Token expired", bad[0].Detail);
        Assert.False(bad[1].Ok);
        Assert.Contains("publier une séance", bad[1].Detail);   // dit CE qui manque, en français
        Assert.DoesNotContain("publish_session", bad[1].Detail);
    }

    [Theory]
    [InlineData("prepare_full_session")]
    [InlineData("prepare")]
    public async Task Verification_des_outils_accepte_l_ancien_ou_le_nouveau_nom(string prepare)
    {
        var steps = await AiHealthCheck.RunAsync(new Fake(() => Say("ok")), new ModelEffort("m", "auto"),
            _ => Task.FromResult<IReadOnlyList<string>>([prepare, "publish_session", "get_school"]), null, CancellationToken.None);
        Assert.True(AiHealthCheck.AllOk(steps));

        var sansPublier = await AiHealthCheck.RunAsync(new Fake(() => Say("ok")), new ModelEffort("m", "auto"),
            _ => Task.FromResult<IReadOnlyList<string>>([prepare]), null, CancellationToken.None);
        Assert.False(sansPublier[1].Ok);
        Assert.Contains("publier une séance", sansPublier[1].Detail);
        Assert.DoesNotContain("préparer", sansPublier[1].Detail);
    }

    [Fact]
    public void Libelles_et_etapes_connaissent_les_nouveaux_noms_d_outils()
    {
        foreach (var tool in new[] { "prepare", "get_result", "get_followup", "get_insight", "get_school", "list_documents", "read_document", "validate", "generate" })
            Assert.NotEqual(tool, GenerationFeed.Label(tool));
        Assert.Equal(GenerationStage.Reading, GenerationStages.FromTool("prepare", null).Stage);
        Assert.Equal("Préparation du plan de ta séance", StreamPreview.Label("prepare"));
        Assert.Equal("Attente de ton résultat", StreamPreview.Label("get_result"));
        Assert.True(PhibyPrompt.IsReadOnlyNemoTool("get_insight"));
        Assert.True(PhibyPrompt.IsReadOnlyNemoTool("list_documents"));
    }

    [Fact]
    public async Task Modele_muet_ou_serveur_Nemo_injoignable_sont_des_echecs_lisibles()
    {
        var steps = await AiHealthCheck.RunAsync(new Fake(() => Say("")), new ModelEffort("m", "auto"),
            _ => throw new LlmException("Serveur Nemo injoignable : timeout"), null, CancellationToken.None);
        Assert.False(steps[0].Ok);
        Assert.Contains("rien répondu", steps[0].Detail);
        Assert.Contains("injoignable", steps[1].Detail);
    }
}
