using System.Text.Json.Nodes;
using NemoPc.Core.Ai;

namespace NemoPc.Tests;

/// <summary>La rédaction longue seulement avant un contrôle (nemo-https redaction.js) : la consigne du modèle et le garde-fou de l'exception « demandée par l'élève ».</summary>
public class RedactionPolicyTests
{
    [Theory]
    [InlineData("Fais-moi une synthèse sur la métropolisation", true)]
    [InlineData("Je veux une rédaction pour m'entraîner", true)]
    [InlineData("prépare un paragraphe argumenté en histoire", true)]
    [InlineData("donne-moi un devoir à rendre", true)]
    [InlineData("Session complète de 30 minutes. Précisions éventuelles : maths", false)]
    [InlineData("Revois ce que j'ai vu aujourd'hui", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void La_demande_explicite_d_une_redaction_se_reconnait(string? prompt, bool expected) =>
        Assert.Equal(expected, RedactionPolicy.AskedExplicitly(prompt));

    [Fact]
    public void Le_modele_ne_s_accorde_pas_lui_meme_l_exception()
    {
        var args = """{"title":"x","redactionAsked":true,"items":[]}""";
        var stripped = RedactionPolicy.StripUnasked(args, asked: false);
        Assert.NotNull(stripped);
        Assert.Null(JsonNode.Parse(stripped!)!["redactionAsked"]);
        Assert.Equal("x", JsonNode.Parse(stripped!)!["title"]!.GetValue<string>());
        Assert.Null(RedactionPolicy.StripUnasked(args, asked: true));
        Assert.Null(RedactionPolicy.StripUnasked("""{"title":"x"}""", asked: false));
        Assert.Null(RedactionPolicy.StripUnasked("""{"redactionAsked":false}""", asked: false));
        Assert.NotNull(RedactionPolicy.StripUnasked("""{"redactionAsked":"true"}""", asked: false));
        Assert.Null(RedactionPolicy.StripUnasked("pas du json", asked: false));
    }

    [Fact]
    public async Task Le_garde_fou_retire_redactionAsked_de_la_publication_et_du_brouillon_corrige_sauf_demande_de_l_eleve()
    {
        var args = """{"title":"x","dryRun":true,"redactionAsked":true,"items":[{"type":"qcm","data":{"questions":[{"prompt":"Quelle est la dérivée ?"}]}}]}""";
        var refused = new Fakes.Nemo();
        await new BuildToolGuard(refused, new BuildGuardOptions()).CallAsync("publish_session", args, CancellationToken.None);
        Assert.DoesNotContain("redactionAsked", refused.Calls.Single().Args);

        var asked = new Fakes.Nemo();
        await new BuildToolGuard(asked, new BuildGuardOptions(RedactionAsked: true)).CallAsync("publish_session", args, CancellationToken.None);
        Assert.Contains("\"redactionAsked\":true", asked.Calls.Single().Args);

        // le modèle ne peut pas non plus l'ajouter par une correction du brouillon
        var edits = new Fakes.Nemo();
        var guard = new BuildToolGuard(edits, new BuildGuardOptions());
        await guard.CallAsync("publish_session", args.Replace("\"redactionAsked\":true,", ""), CancellationToken.None);
        await guard.CallAsync("edit_session_draft", """{"changes":[{"op":"set","path":"/redactionAsked","value":"true"}]}""", CancellationToken.None);
        Assert.Equal(2, edits.Calls.Count);
        Assert.DoesNotContain("redactionAsked", edits.Calls[1].Args);
    }

    [Fact]
    public void La_consigne_du_modele_dit_la_regle_des_trois_jours()
    {
        Assert.Equal(3, RedactionPolicy.WindowDays);
        Assert.Contains("3 jours", RedactionPolicy.Directive);
        Assert.Contains("redactionAsked:true", RedactionPolicy.Directive);
        Assert.Contains(RedactionPolicy.Directive, SessionBuildAgent.SystemPrompt);
    }
}
