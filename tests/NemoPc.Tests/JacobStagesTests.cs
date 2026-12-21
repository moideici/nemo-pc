using NemoPc.Core.Ai;
using NemoPc.Core.Homework;

namespace NemoPc.Tests;

/// <summary>Les cinq étapes de l'aide de Jacob (comprendre, indice, essayer, vérifier, corriger) : l'étape se déduit de l'état, la correction attend un vrai essai, l'aide interrompue reprend au même endroit.</summary>
public class JacobStagesTests
{
    private const string Attempt = "J'ai dérivé f(x) = 3x² + 2 et trouvé 6x, puis résolu f'(x)=0.";

    private static async Task<EngineRig> Opened()
    {
        var rig = new EngineRig();
        await rig.Engine.HandleAsync(new JacobCommand.Refresh());
        await rig.Engine.HandleAsync(new JacobCommand.Select(rig.MathsId));
        return rig;
    }

    private static int Stage(EngineRig rig) => EngineRig.StateJson(rig.Engine).GetProperty("selected").GetProperty("stage").GetInt32();

    [Fact]
    public async Task L_etape_en_cours_suit_le_travail_et_les_cinq_etapes_sont_dans_le_panneau()
    {
        using var rig = await Opened();
        var selected = EngineRig.StateJson(rig.Engine).GetProperty("selected");
        Assert.Equal("Comprendre|Indice|Essayer|Vérifier|Corriger", string.Join("|", selected.GetProperty("stages").EnumerateArray().Select(e => e.GetString())));
        Assert.Equal(0, Stage(rig));
        await rig.Engine.HandleAsync(new JacobCommand.Ladder(rig.MathsId, 0));
        Assert.Equal(1, Stage(rig));
        await rig.Engine.HandleAsync(new JacobCommand.Tried(rig.MathsId, true));
        Assert.Equal(2, Stage(rig));
        await rig.Engine.HandleAsync(new JacobCommand.Attempt(rig.MathsId, Attempt));
        Assert.Equal(3, Stage(rig));
        await rig.Engine.HandleAsync(new JacobCommand.Ladder(rig.MathsId, 3));
        Assert.Equal(4, Stage(rig));
    }

    [Fact]
    public async Task La_correction_ne_se_debloque_qu_apres_un_vrai_essai_meme_en_forcant_la_commande()
    {
        using var rig = await Opened();
        await rig.Engine.HandleAsync(new JacobCommand.Tried(rig.MathsId, true));
        await rig.Engine.HandleAsync(new JacobCommand.Ladder(rig.MathsId, 3));
        await rig.Engine.HandleAsync(new JacobCommand.Attempt(rig.MathsId, "ok"));
        await rig.Engine.HandleAsync(new JacobCommand.Attempt(rig.MathsId, new string(' ', 40)));
        Assert.Empty(rig.Assistant.Asks);
        Assert.True(EngineRig.StateJson(rig.Engine).GetProperty("selected").GetProperty("ladder")[3].GetProperty("locked").GetBoolean());
        Assert.False(JacobLadder.CanRequest(3, JacobLadder.HasRealAttempt(rig.Store.Get(rig.MathsId))));
    }

    public static TheoryData<string> Explicit => new()
    {
        "Donne-moi la correction", "donne-moi la réponse", "Donne moi la solution", "Fais-moi mon exercice", "fais mon devoir de maths", "Résous la question 2",
        "résous-moi l'exercice 3", "Rédige-moi une dissertation", "rédige ma conclusion", "écris-le à ma place", "Écris-moi le compte rendu", "passe-moi directement le corrigé"
    };

    public static TheoryData<string> Legitimate => new()
    {
        "Qu'est-ce qu'une solution aqueuse ?", "Je ne comprends pas la réponse du prof", "Comment on rédige une introduction ?", "Comment on résout une équation du second degré ?",
        "Pourquoi cette solution est-elle saturée ?", "C'est quoi une solution tampon en chimie ?", "Comment écrire une conclusion de dissertation ?", "Peux-tu m'expliquer la correction du prof ?",
        "Comment rédiger un commentaire composé ?", "Quelle méthode pour résoudre un système ?", "Je bloque sur la question 2, un indice ?", "Dans le texte, quelle est la réponse de Candide à Pangloss ?",
        "Explique-moi la différence entre solution et mélange", "Comment faire un plan de dissertation ?"
    };

    [Theory]
    [MemberData(nameof(Explicit))]
    public void Une_demande_explicite_de_faire_le_travail_est_reconnue(string text) => Assert.True(JacobLadder.AsksForAnswer(text), text);

    [Theory]
    [MemberData(nameof(Legitimate))]
    public void Une_question_legitime_n_est_pas_bloquee(string text) => Assert.False(JacobLadder.AsksForAnswer(text), text);

    [Theory]
    [InlineData("Donne-moi la correction")]
    [InlineData("Donne-moi la réponse")]
    [InlineData("Résous la question 2")]
    [InlineData("fais-moi mon devoir")]
    public async Task Un_message_libre_qui_reclame_la_reponse_sans_essai_n_arrive_pas_a_l_IA(string text)
    {
        using var rig = await Opened();
        await rig.Engine.HandleAsync(new JacobCommand.Chat(rig.MathsId, text));
        Assert.Empty(rig.Assistant.Asks);
        Assert.Contains(rig.Engine.ChatOf(rig.MathsId), m => m.Text.StartsWith("D'abord ton essai"));
    }

    [Fact]
    public async Task Une_question_ordinaire_passe_et_la_consigne_dit_que_la_correction_est_interdite()
    {
        using var rig = await Opened();
        await rig.Engine.HandleAsync(new JacobCommand.Chat(rig.MathsId, "Je ne comprends pas la dérivée"));
        Assert.False(Assert.Single(rig.Assistant.Asks).CorrectionUnlocked);
    }

    [Fact]
    public async Task Un_travail_lu_par_Jacob_pendant_la_verification_compte_comme_un_essai()
    {
        using var rig = await Opened();
        rig.Assistant.OnAsk = (_, report, _) => { report(new AgentToolStarted("lire_fichier_ouvert", "{}")); report(new AgentText("C'est juste.")); return Task.CompletedTask; };
        await rig.Engine.HandleAsync(new JacobCommand.Ladder(rig.MathsId, 2));
        Assert.True(JacobLadder.HasRealAttempt(rig.Store.Get(rig.MathsId)));
        // Un indice qui lirait le fichier ne compte pas.
        using var other = await Opened();
        other.Assistant.OnAsk = (_, report, _) => { report(new AgentToolStarted("lire_fichier_ouvert", "{}")); return Task.CompletedTask; };
        await other.Engine.HandleAsync(new JacobCommand.Ladder(other.MathsId, 0));
        Assert.False(JacobLadder.HasRealAttempt(other.Store.Get(other.MathsId)));
    }

    [Fact]
    public async Task Une_aide_echouee_reprend_au_meme_palier_avec_le_meme_essai_meme_apres_redemarrage()
    {
        using var rig = await Opened();
        rig.Assistant.OnAsk = (_, _, _) => throw new LlmException("panne", authProblem: false);
        await rig.Engine.HandleAsync(new JacobCommand.Attempt(rig.MathsId, Attempt));
        var pending = rig.Store.Get(rig.MathsId).Pending;
        Assert.Equal(2, pending!.Level);
        Assert.Equal(Attempt, pending.Attempt);
        var resume = EngineRig.StateJson(rig.Engine).GetProperty("selected").GetProperty("resume");
        Assert.Equal(2, resume.GetProperty("level").GetInt32());

        var engine = rig.Restart(); // l'app a été fermée au milieu
        await engine.HandleAsync(new JacobCommand.Refresh());
        await engine.HandleAsync(new JacobCommand.Select(rig.MathsId));
        rig.Assistant.OnAsk = (_, report, _) => { report(new AgentText("Presque.")); return Task.CompletedTask; };
        await engine.HandleAsync(new JacobCommand.Resume(rig.MathsId));
        Assert.Equal(2, rig.Assistant.Asks.Count);
        Assert.Contains(Attempt, rig.Assistant.Asks[^1].Text);
        Assert.StartsWith("[Palier 3", rig.Assistant.Asks[^1].Text);
        var state = rig.Store.Get(rig.MathsId);
        Assert.Null(state.Pending);
        Assert.Equal(Attempt.Length, state.AttemptChars); // pas compté deux fois
        Assert.Equal(2, state.Level);
    }

    [Fact]
    public async Task Une_aide_arretee_reste_a_reprendre_et_une_reponse_complete_la_solde()
    {
        using var rig = await Opened();
        rig.Assistant.OnAsk = (_, _, ct) => throw new OperationCanceledException(ct);
        await rig.Engine.HandleAsync(new JacobCommand.Ladder(rig.MathsId, 0));
        Assert.NotNull(rig.Store.Get(rig.MathsId).Pending);
        Assert.Contains(rig.Engine.ChatOf(rig.MathsId), m => m.Text.Contains("Reprendre"));
        rig.Assistant.OnAsk = (_, report, _) => { report(new AgentText("Une piste.")); return Task.CompletedTask; };
        await rig.Engine.HandleAsync(new JacobCommand.Resume(rig.MathsId));
        Assert.Null(rig.Store.Get(rig.MathsId).Pending);
        Assert.Equal(0, rig.Store.Get(rig.MathsId).Level);
    }

    [Fact]
    public void Les_droits_de_Jacob_restent_eteints_par_defaut_sauf_les_cours_Nemo()
    {
        var rights = JacobPrefs.Default.Rights;
        Assert.False(rights.Screen);
        Assert.False(rights.Clipboard);
        Assert.False(rights.Edit);
        Assert.False(rights.Folder);
        Assert.False(rights.OpenFile);
        Assert.False(rights.WordComments);
        var system = JacobPrompt.Build(rights, false, null, null, DateTimeOffset.Now);
        Assert.DoesNotContain("capture_ecran", system);
        Assert.DoesNotContain("presse_papiers", system);
        Assert.DoesNotContain("modifier_fichier", system);
    }
}
