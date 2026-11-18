using System.Text.Json.Nodes;
using NemoPc.Core.Ai;

namespace NemoPc.Tests;

/// <summary>Gemini accepte les outils de Nemo ; une limite d'usage dit le forfait et le renouvellement ; le forfait OpenAI se lit (18/11/2026).</summary>
public class AiResilienceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Gemini_ne_recoit_plus_schema_ni_additionalProperties()
    {
        // Le schéma réel d'un outil MCP : « $schema » et « additionalProperties » faisaient refuser TOUS les outils par Gemini.
        const string json = """
        {"$schema":"http://json-schema.org/draft-07/schema#","type":"object","additionalProperties":false,
         "properties":{"minutes":{"type":"integer","minimum":5,"exclusiveMinimum":0,"default":30},
                       "subject":{"type":["string","null"],"description":"Matière"},
                       "mode":{"const":"easier"},
                       "items":{"type":"array","items":{"type":"object","additionalProperties":true,"properties":{"title":{"type":"string"}}}}},
         "required":["minutes"]}
        """;
        var schema = (JsonObject)GeminiSchema.Sanitize(JsonNode.Parse(json));
        Assert.Null(schema["$schema"]);
        Assert.Null(schema["additionalProperties"]);
        var props = (JsonObject)schema["properties"]!;
        Assert.Equal("integer", props["minutes"]!["type"]!.GetValue<string>());
        Assert.Null(props["minutes"]!["exclusiveMinimum"]);
        Assert.Null(props["minutes"]!["default"]);
        Assert.Equal("string", props["subject"]!["type"]!.GetValue<string>());
        Assert.True(props["subject"]!["nullable"]!.GetValue<bool>());
        Assert.Equal("easier", props["mode"]!["enum"]![0]!.GetValue<string>());
        Assert.Null(props["items"]!["items"]!["additionalProperties"]);
        Assert.Equal("minutes", schema["required"]![0]!.GetValue<string>());
    }

    [Fact]
    public void Un_nom_de_champ_qui_ressemble_a_un_mot_cle_est_conserve_et_les_ref_sont_remplaces()
    {
        const string json = """{"type":"object","properties":{"type":{"type":"string"},"format":{"$ref":"#/$defs/F"}},"$defs":{"F":{"type":"string","enum":["a","b"],"$comment":"x"}}}""";
        var schema = (JsonObject)GeminiSchema.Sanitize(JsonNode.Parse(json));
        var props = (JsonObject)schema["properties"]!;
        Assert.True(props.ContainsKey("type"));
        Assert.Equal(2, props["format"]!["enum"]!.AsArray().Count);
        Assert.Null(schema["$defs"]);
        Assert.Null(props["format"]!["$comment"]);
    }

    [Fact]
    public void Le_corps_gemini_n_a_plus_de_schema_interdit_ni_de_parametres_vides()
    {
        var tools = new List<LlmTool>
        {
            new("prepare", "x", """{"$schema":"http://json-schema.org/draft-07/schema#","type":"object","additionalProperties":false,"properties":{"minutes":{"type":"integer"}}}"""),
            new("ping", "y", """{"type":"object","properties":{},"additionalProperties":false}""")
        };
        var body = GeminiClient.BuildBody(new LlmRequest("gemini-3.6-flash", "auto", "sys", [LlmMessage.User("x")], tools, 1000)).ToJsonString();
        Assert.DoesNotContain("$schema", body);
        Assert.DoesNotContain("additionalProperties", body);
        var declarations = JsonNode.Parse(body)!["tools"]![0]!["functionDeclarations"]!.AsArray();
        Assert.NotNull(declarations[0]!["parameters"]);
        Assert.Null(declarations[1]!["parameters"]); // un outil sans paramètre : Gemini refuse « properties » vide
    }

    [Fact]
    public void Limite_d_usage_dit_le_forfait_et_le_renouvellement()
    {
        const string body = """{"error":{"type":"usage_limit_reached","message":"The usage limit has been reached","plan_type":"plus","resets_in_seconds":8040}}""";
        var usage = UsageLimit.Parse(body, Now)!;
        Assert.Equal("plus", usage.Plan);
        Assert.Equal(TimeSpan.FromSeconds(8040), usage.ResetsIn);
        Assert.Contains("forfait Plus", usage.Message);
        Assert.Contains("revient dans 2 h 14", usage.Message);
        Assert.Contains("usage limit", usage.Message); // le relais sur un autre compte le reconnaît
        Assert.True(FailoverClient.ShouldFailOver(new LlmException(usage.Message, 429)));
    }

    [Fact]
    public void Limite_d_usage_avec_une_date_de_renouvellement_absolue_et_un_autre_message_ignore()
    {
        var at = Now.AddMinutes(37).ToUnixTimeSeconds();
        var usage = UsageLimit.Parse("{\"error\":{\"type\":\"usage_limit_reached\",\"resets_at\":" + at + "}}", Now)!;
        Assert.Equal(TimeSpan.FromMinutes(37), usage.ResetsIn);
        Assert.Null(UsageLimit.Parse("""{"error":{"message":"Invalid API key"}}""", Now));
        Assert.Null(UsageLimit.Parse("pas du json", Now));
    }

    [Fact]
    public async Task Le_relais_de_compte_attend_le_renouvellement_annonce()
    {
        var cooldowns = new CooldownBook(() => Now);
        var limited = new FailClient(new LlmException("limite", 429, retryAfter: TimeSpan.FromHours(2)));
        var ok = new FailClient(null);
        var client = new FailoverClient([(new AiAccount("a", "openai", "A"), limited), (new AiAccount("b", "openai", "B"), ok)], cooldowns);
        await foreach (var _ in client.StreamAsync(new LlmRequest("m", "auto", "", [LlmMessage.User("x")], [], 10))) { }
        Assert.Equal(Now.AddHours(2), cooldowns.CoolingUntil("a"));
    }

    private sealed class FailClient(LlmException? error) : ILlmClient
    {
        public async IAsyncEnumerable<LlmEvent> StreamAsync(LlmRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            if (error is not null) throw error;
            yield return new DoneEvent();
        }
    }

    [Fact]
    public void Le_forfait_openai_se_lit_avec_ses_fenetres()
    {
        const string json = """{"plan_type":"plus","rate_limit":{"allowed":false,"limit_reached":true,"primary_window":{"used_percent":100,"limit_window_seconds":18000,"reset_after_seconds":4320},"secondary_window":{"used_percent":38.4,"limit_window_seconds":604800,"reset_after_seconds":200000}}}""";
        var text = OpenAiUsage.Summarize(json, Now);
        Assert.Contains("Forfait Plus", text);
        Assert.Contains("5 h : 100 % utilisé, revient dans 1 h 12", text);
        Assert.Contains("7 j : 38 % utilisé", text);
        Assert.Contains("limite atteinte", text);
    }

    [Fact]
    public void Le_forfait_illisible_reste_honnete()
    {
        Assert.Contains("n'est pas lisible", OpenAiUsage.Summarize("{}", Now));
        Assert.Contains("illisible", OpenAiUsage.Summarize("pas du json", Now));
    }
}

public class AiTransientTests
{
    [Theory]
    [InlineData("Gemini : This model is currently experiencing high demand. Spikes in demand are usually temporary. Please try again later.", true)]
    [InlineData("OpenAI injoignable : timeout", true)]
    [InlineData("Claude : Overloaded", true)]
    [InlineData("Gemini : Invalid API key", false)]
    [InlineData("OpenAI : Limite d'usage atteinte (usage limit) — forfait Free : revient dans 21 j", false)]
    [InlineData(null, false)]
    public void Une_panne_passagere_se_reessaie_pas_une_cle_refusee_ni_un_quota(string? error, bool transient)
    {
        Assert.Equal(transient, NemoPc.Core.Ai.UsageLimit.IsTransient(error));
    }
}
