using NemoPc.Core.Ai;
using NemoPc.Core.Homework;

namespace NemoPc.Tests;

public class LanguagePolicyTests
{
    private const string English = "What is the derivative of the function and how does it work with the chain rule?";

    [Fact]
    public void Un_texte_anglais_est_refuse_hors_cours_de_langue()
    {
        Assert.NotNull(LanguagePolicy.Problem(English));
        Assert.NotNull(LanguagePolicy.Problem(English, "Mathématiques"));
        Assert.Null(LanguagePolicy.Problem(English, "Anglais"));
        Assert.Null(LanguagePolicy.Problem(English, "Espagnol LV2"));
        Assert.Null(LanguagePolicy.Problem("Quelle est la dérivée de la fonction et que vaut le résultat ?"));
    }

    [Fact]
    public void Les_formules_ne_comptent_pas()
    {
        Assert.Null(LanguagePolicy.Problem("Calcule $the + the + the + is$ puis donne le résultat de la somme."));
    }

    [Fact]
    public void Le_json_d_une_seance_ignore_les_etapes_de_langue_et_les_noms_de_champs()
    {
        var mixed = $$$"""{"title":"Révision","items":[{"type":"qcm","subject":"Anglais","data":{"questions":[{"prompt":"{{{English}}}"}]}},{"type":"qcm","subject":"Physique-Chimie","data":{"questions":[{"prompt":"Quelle est la vitesse de la lumière ?"}]}}]}""";
        Assert.Null(LanguagePolicy.ProblemInJson(mixed));
        var bad = mixed.Replace("Anglais", "Physique-Chimie");
        Assert.NotNull(LanguagePolicy.ProblemInJson(bad));
        Assert.Null(LanguagePolicy.ProblemInJson("pas du json"));
    }

    [Fact]
    public void Tous_les_prompts_systeme_imposent_le_francais()
    {
        var rights = new JacobRights();
        var prompts = new[]
        {
            SessionBuildAgent.SystemPrompt, SessionBuildAgent.ScanSystemPrompt,
            PhibyPrompt.Build(TeachingStyle.Balanced, PhibyPermissions.None, false, null, DateTimeOffset.Now),
            JacobPrompt.Build(rights, false, null, null, DateTimeOffset.Now), JacobPlan.PlanSystem, JacobPlan.NotionSystem, ReviewPrompt.System
        };
        foreach (var prompt in prompts) Assert.Contains("français", prompt, StringComparison.OrdinalIgnoreCase);
        foreach (var prompt in new[] { prompts[0], prompts[2], prompts[3], prompts[6] }) Assert.Contains(LanguagePolicy.Directive, prompt);
        Assert.Contains("langue vivante", LanguagePolicy.Directive);
    }

    [Fact]
    public async Task Une_seance_en_anglais_est_refusee_une_fois_puis_la_reecriture_passe()
    {
        var nemo = new Fakes.Nemo();
        var guard = new BuildToolGuard(nemo, new BuildGuardOptions());
        var english = $$$"""{"title":"Energy","dryRun":true,"items":[{"type":"qcm","subject":"Physique-Chimie","data":{"questions":[{"prompt":"{{{English}}}"}]}}]}""";
        var first = await guard.CallAsync("publish_session", english, CancellationToken.None);
        Assert.True(first.IsError);
        Assert.Contains("français", first.Text);
        Assert.Empty(nemo.Calls); // rien n'a atteint le serveur
        var second = await guard.CallAsync("publish_session", english.Replace(English, "Quelle est la dérivée de la fonction ?"), CancellationToken.None);
        Assert.False(second.IsError);
        Assert.Single(nemo.Calls);
    }

    [Fact]
    public async Task Une_seance_de_langue_vivante_n_est_pas_refusee()
    {
        var nemo = new Fakes.Nemo();
        var guard = new BuildToolGuard(nemo, new BuildGuardOptions());
        var args = $$$"""{"title":"Reading","dryRun":true,"subject":"Anglais","items":[{"type":"qcm","data":{"questions":[{"prompt":"{{{English}}}"}]}}]}""";
        Assert.False((await guard.CallAsync("publish_session", args, CancellationToken.None)).IsError);
    }

    [Fact]
    public async Task Une_reponse_de_chat_en_anglais_est_redemandee_une_seule_fois()
    {
        var script = new Fakes.Script((object)Fakes.Say(English), Fakes.Say(English));
        var chat = new PhibyChat([]);
        await chat.AskAsync(script, new ModelEffort("m", "low"), "s", "Aide-moi", _ => { }, CancellationToken.None, subject: "Mathématiques");
        Assert.Equal(2, script.Turns);
        Assert.Contains(LanguagePolicy.RedoInFrench, script.UserTexts());
    }

    [Fact]
    public async Task Une_reponse_de_chat_francaise_ou_en_cours_de_langue_n_est_pas_redemandee()
    {
        var french = new Fakes.Script((object)Fakes.Say("Bien sûr, voici une piste pour le calcul de la dérivée."));
        await new PhibyChat([]).AskAsync(french, new ModelEffort("m", "low"), "s", "q", _ => { }, CancellationToken.None, subject: "Mathématiques");
        Assert.Equal(1, french.Turns);
        var english = new Fakes.Script((object)Fakes.Say(English));
        await new PhibyChat([]).AskAsync(english, new ModelEffort("m", "low"), "s", "q", _ => { }, CancellationToken.None, subject: "Anglais");
        Assert.Equal(1, english.Turns);
    }
}

public class ReadySoundPolicyTests
{
    [Theory]
    [InlineData(true, true, false, false, true)]
    [InlineData(false, true, false, false, false)] // échec ou annulation
    [InlineData(true, false, false, false, false)] // réglage éteint
    [InlineData(true, true, true, false, false)]   // mode Concentration
    [InlineData(true, true, false, true, false)]   // heures calmes
    public void La_decision_de_jouer_le_son(bool published, bool enabled, bool focus, bool quiet, bool expected) =>
        Assert.Equal(expected, ReadySoundPolicy.ShouldPlay(published, enabled, focus, quiet));

    [Fact]
    public void Le_son_est_active_par_defaut()
    {
        Assert.True(AiPrefs.Default.ReadySound);
        Assert.True(new AiPrefs().Normalized().ReadySound);
    }
}
