using NemoPc.Core.Models;
using System.Text.Json;

namespace NemoPc.Tests;

/// <summary>Les prompts pré-remplis dans Claude. <c>ClaudeBuildPrompt.cs</c> est compilé dans ce projet de tests
/// (lien dans le .csproj) : logique de texte pure, sans WPF.</summary>
[Collection("ClaudePrompt")]
public class ClaudeBuildPromptTests
{
    private static readonly DateTimeOffset EndsAt = new(2026, 9, 28, 15, 55, 0, TimeSpan.Zero);
    private const string SubjectPhrase = "Travaille uniquement sur la matière : ";

    /// <summary>L'appel du tool « brief » contient la matière ; la retirer redonne le texte sans matière (la consigne reste purement additive).</summary>
    private static string StripSubjectArgs(string text, string subject) =>
        text.Replace($",\"subject\":\"{subject}\"", "")
            .Replace($"\"subject\":\"{subject}\"", "")
            .Replace($"\"subjects\":[\"{subject}\"]", "");

    public static TheoryData<BuildReason> AllReasons()
    {
        var data = new TheoryData<BuildReason>();
        foreach (var reason in Enum.GetValues<BuildReason>()) data.Add(reason);
        return data;
    }

    [Theory]
    [MemberData(nameof(AllReasons))]
    public void Sans_matiere_le_texte_est_celui_d_avant_aucune_consigne_ajoutee(BuildReason reason)
    {
        var plain = ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt);

        Assert.DoesNotContain("uniquement sur la matière", plain);
        // null, vide ou blanc : même texte, au caractère près
        Assert.Equal(plain, ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt, null));
        Assert.Equal(plain, ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt, ""));
        Assert.Equal(plain, ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt, "  \n "));
        Assert.Equal("", ClaudeBuildPrompt.SubjectInstruction(null));
    }

    [Fact]
    public void Sans_matiere_les_deux_prompts_de_session_gardent_exactement_leur_debut_et_leur_fin()
    {
        // Épingle l'endroit précis où la consigne de matière s'insère : sans matière, RIEN entre le contexte et les parties.
        var free = ClaudeBuildPrompt.BuildLongPromptText(BuildReason.FreeNormal, 30, EndsAt);
        Assert.StartsWith("Je veux faire une session de révision complète (~30 min).\n\nCommence par appeler prepare_full_session({\"minutes\":30}) sur le MCP nemo : ", free);
        Assert.Contains("\n\nConstruis une session en au moins 5 parties, dans cet ordre :\n", free);
        Assert.EndsWith("\n\nPrécisions éventuelles : ", free);

        var scheduled = ClaudeBuildPrompt.BuildLongPromptText(BuildReason.Scheduled, 40, EndsAt);
        Assert.StartsWith("C'est l'heure de ma session de révision programmée (~40 min, jusqu'à ", scheduled);
        Assert.Contains($"jusqu'à {EndsAt.ToLocalTime():HH:mm}).\n\nCommence par appeler prepare_full_session({{\"minutes\":40}})", scheduled);
        Assert.Contains("\n\nConstruis une session en au moins 5 parties", scheduled);
        Assert.EndsWith("\n\nPrécisions éventuelles : ", scheduled);
    }

    [Theory]
    [MemberData(nameof(AllReasons))]
    public void Avec_matiere_seule_la_consigne_est_ajoutee_le_reste_du_texte_est_intact(BuildReason reason)
    {
        var plain = ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt);
        var withSubject = ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt, "Physique-Chimie");

        Assert.Contains(SubjectPhrase + "Physique-Chimie.", withSubject);
        Assert.NotEqual(plain, withSubject);
        // retirer exactement la consigne redonne le texte d'avant : elle est purement additive
        Assert.Equal(plain, StripSubjectArgs(withSubject.Replace(ClaudeBuildPrompt.SubjectInstruction("Physique-Chimie"), ""), "Physique-Chimie"));
        // et elle vient avant les consignes de construction, pas noyée après elles
        Assert.True(withSubject.IndexOf(SubjectPhrase, StringComparison.Ordinal) < withSubject.IndexOf("Attention qualité", StringComparison.Ordinal));
        // et elle précède l'appel au tool brief, qui reçoit la même matière (le brief se restreint dès l'appel)
        Assert.True(withSubject.IndexOf(SubjectPhrase, StringComparison.Ordinal) < withSubject.IndexOf("Commence par appeler", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(BuildReason.Scheduled, "prepare_full_session({\"minutes\":30})", "suggest_focus")]
    [InlineData(BuildReason.FreeNormal, "prepare_full_session({\"minutes\":30})", "suggest_focus")]
    [InlineData(BuildReason.EarlyStopRestart, "prepare_restart({\"mode\":\"easier\"})", "create_followup_exercise")]
    [InlineData(BuildReason.CompletionRestart, "prepare_restart({\"mode\":\"deeper\"})", "create_followup_exercise")]
    [InlineData(BuildReason.ReviewToday, "prepare_review_today({})", "list_recent_course_changes")]
    [InlineData(BuildReason.DeepDive, "prepare_deep_dive({})", "get_grades")]
    public void Chaque_prompt_demande_d_abord_le_tool_brief_qui_lui_correspond_avec_un_repli(BuildReason reason, string call, string fallback)
    {
        var text = ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt);
        Assert.Contains($"Commence par appeler {call} sur le MCP nemo", text);
        Assert.Contains("Ne refais pas ces lectures à la main", text);
        Assert.Contains("S'il est indisponible, repli : ", text);
        Assert.Contains(fallback, text);
        // l'ancienne consigne « fais tes propres appels » a disparu ; la règle du UN SEUL publish reste martelée
        Assert.DoesNotContain("Utilise le MCP nemo", text);
        Assert.Contains("UN SEUL", text);
        // « approfondir » a sa propre consigne de publication (publish_session en un seul appel), sans le paragraphe d'explication
        if (reason != BuildReason.DeepDive) Assert.Contains("Nemo PC bascule sur le TOUT PREMIER contenu publié", text);
    }

    [Theory]
    [InlineData(BuildReason.Scheduled, "prepare_full_session({\"minutes\":30,\"subject\":\"Histoire-Géographie\"})")]
    [InlineData(BuildReason.ReviewToday, "prepare_review_today({\"subject\":\"Histoire-Géographie\"})")]
    [InlineData(BuildReason.DeepDive, "prepare_deep_dive({\"subjects\":[\"Histoire-Géographie\"]})")]
    public void La_matiere_demandee_est_passee_au_tool_brief_accents_conserves(BuildReason reason, string call)
    {
        var text = ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt, "  Histoire-Géographie ");
        Assert.Contains($"Commence par appeler {call} sur le MCP nemo", text);
    }

    [Fact]
    public void Un_nom_de_matiere_avec_des_guillemets_ne_casse_jamais_l_appel()
    {
        var call = ClaudeBuildPrompt.ToolCall("prepare_full_session", ("minutes", 45), ("subject", "Maths \"avancées\"\nligne 2"));
        var json = call["prepare_full_session(".Length..^1];
        var parsed = JsonDocument.Parse(json).RootElement; // du JSON valide, quelle que soit la matière
        Assert.Equal(45, parsed.GetProperty("minutes").GetInt32());
        Assert.Equal("Maths \"avancées\"\nligne 2", parsed.GetProperty("subject").GetString());
        Assert.Contains("avancées", json); // pas de \u00E9 : lisible par Claude
        Assert.Equal("prepare_x({})", ClaudeBuildPrompt.ToolCall("prepare_x", ("a", null)));
    }

    [Theory]
    [InlineData(BuildReason.Scheduled)]
    [InlineData(BuildReason.FreeNormal)]
    public void La_consigne_de_matiere_precede_la_liste_des_parties_qu_elle_restreint(BuildReason reason)
    {
        var text = ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt, "Histoire");
        Assert.True(text.IndexOf(SubjectPhrase, StringComparison.Ordinal) < text.IndexOf("Construis une session en au moins 5 parties", StringComparison.Ordinal));
        Assert.Contains("aucune autre", text); // contredit explicitement les parties « multi-matière »
    }

    [Fact]
    public void La_matiere_est_inseree_sans_ses_espaces_autour_et_le_prompt_finit_toujours_sur_la_ligne_a_remplir()
    {
        var text = ClaudeBuildPrompt.BuildLongPromptText(BuildReason.FreeNormal, 25, EndsAt, "  Maths  ");
        Assert.Contains(SubjectPhrase + "Maths.", text);
        Assert.DoesNotContain(SubjectPhrase + " ", text);
        Assert.Contains("(~25 min)", text);
        // le curseur reste sur la ligne « Précisions » (voir la doc de ClaudeBuildPrompt) : c'est la dernière
        Assert.EndsWith("\n\nPrécisions éventuelles : ", text);
    }
}

/// <summary>Les prompts COURTS (par défaut) : la commande /nemo-prompt-… + un repli d'une ligne ; le long prompt reste en repli.</summary>
[Collection("ClaudePrompt")]
public class ClaudeCommandPromptTests
{
    private static readonly DateTimeOffset EndsAt = new(2026, 9, 28, 15, 55, 0, TimeSpan.Zero);

    [Fact]
    public void Par_defaut_la_commande_courte_avec_ses_arguments_puis_la_ligne_de_precisions()
    {
        Assert.False(ClaudeBuildPrompt.LongPrompts);
        var free = ClaudeBuildPrompt.BuildPromptText(BuildReason.FreeNormal, 45, EndsAt, "Maths");
        Assert.StartsWith("/nemo-prompt-full minutes:45 matiere:Maths appareil:pc\n\n", free);
        Assert.EndsWith("\n\nPrécisions éventuelles : ", free);
        Assert.True(free.Length < 700, $"court ({free.Length})");
        Assert.DoesNotContain("Construis une session en au moins 5 parties", free);
    }

    [Theory]
    [InlineData(BuildReason.FreeNormal, "/nemo-prompt-full minutes:30", "prepare_full_session({\"minutes\":30,\"device\":\"pc\"})")]
    [InlineData(BuildReason.ReviewToday, "/nemo-prompt-today", "prepare_review_today({\"device\":\"pc\"})")]
    [InlineData(BuildReason.DeepDive, "/nemo-prompt-deep", "prepare_deep_dive({\"device\":\"pc\"})")]
    [InlineData(BuildReason.EarlyStopRestart, "/nemo-prompt-easier", "prepare_restart({\"mode\":\"easier\",\"device\":\"pc\"})")]
    [InlineData(BuildReason.CompletionRestart, "/nemo-prompt-further", "prepare_restart({\"mode\":\"deeper\",\"device\":\"pc\"})")]
    public void Chaque_scenario_a_sa_commande_et_son_repli_sur_le_bon_tool(BuildReason reason, string command, string call)
    {
        var text = ClaudeBuildPrompt.BuildCommandPromptText(reason, 30, EndsAt, null);
        Assert.StartsWith(command + " appareil:pc\n\n", text);
        Assert.Contains($"appelle {call} sur le MCP nemo", text);
        Assert.Contains("UN SEUL appel de publication", text, StringComparison.Ordinal);
        Assert.Contains("Nemo PC ne voit que le TOUT PREMIER contenu publié", text);
    }

    [Fact]
    public void Une_session_programmee_dit_jusqu_a_quelle_heure_et_la_matiere_passe_aux_arguments()
    {
        var text = ClaudeBuildPrompt.BuildCommandPromptText(BuildReason.Scheduled, 40, EndsAt, "Physique-Chimie");
        Assert.StartsWith($"/nemo-prompt-full minutes:40 matiere:Physique-Chimie appareil:pc   (session programmée, jusqu'à {EndsAt.ToLocalTime():HH:mm})\n\n", text);
        Assert.Contains("\"subject\":\"Physique-Chimie\"", text);
        var deep = ClaudeBuildPrompt.BuildCommandPromptText(BuildReason.DeepDive, 30, EndsAt, "Maths");
        Assert.StartsWith("/nemo-prompt-deep matieres:Maths appareil:pc\n\n", deep);
    }

    [Fact]
    public void Une_matiere_avec_des_retours_a_la_ligne_ne_casse_pas_la_commande()
    {
        var text = ClaudeBuildPrompt.BuildCommandPromptText(BuildReason.ReviewToday, 30, EndsAt, "Histoire\nGéo");
        Assert.StartsWith("/nemo-prompt-today matiere:Histoire Géo appareil:pc\n\n", text);
    }

    [Fact]
    public void Le_long_prompt_reste_disponible_en_repli()
    {
        try
        {
            ClaudeBuildPrompt.LongPrompts = true;
            var text = ClaudeBuildPrompt.BuildPromptText(BuildReason.FreeNormal, 30, EndsAt, null);
            Assert.StartsWith("Je veux faire une session de révision complète (~30 min).", text);
            Assert.DoesNotContain("/nemo-prompt-", text);
        }
        finally
        {
            ClaudeBuildPrompt.LongPrompts = false;
        }
    }

    [Fact]
    public void La_detection_des_controles_est_une_commande_courte_sans_publication()
    {
        ClaudeBuildPrompt.LongPrompts = false;
        var text = ClaudeBuildPrompt.BuildScanPromptText();
        Assert.StartsWith("/nemo-prompt-scan-exams appareil:pc", text);
        Assert.Contains("prepare_exam_scan({\"device\":\"pc\"})", text);
        Assert.Contains("declare_exam", text);
        Assert.Contains("finish_exam_scan", text);
        Assert.Contains("Aucun exercice à publier", text);
        Assert.DoesNotContain("publish_session", text);
    }

    [Fact]
    public void ChatGPT_recoit_la_detection_sans_la_ligne_de_commande()
    {
        ClaudeBuildPrompt.LongPrompts = false;
        var adapted = NemoPc.Core.Assistants.AssistantSite.ChatGpt.Adapt(ClaudeBuildPrompt.BuildScanPromptText());
        Assert.DoesNotContain("/nemo-prompt-scan-exams", adapted);
        Assert.Contains("prepare_exam_scan", adapted);
        Assert.Contains("declare_exam", adapted);
    }

    [Fact]
    public void FillComposerScript_clique_toujours_autoriser_tout_seul_et_jamais_refuser()
    {
        var script = ClaudeBuildPrompt.FillComposerScript("bonjour");
        Assert.Contains("__nemoAutoAllow", script);
        Assert.Contains("nemoSetAutoMode().then(start, start)", script);
        Assert.Contains("toujours autoriser", script);
        Assert.Contains(@"replace(/\s+/g", script);
        Assert.DoesNotContain("pick = buttons.find(function (b) { return /refuser", script);
    }

    [Fact]
    public void Le_script_de_remplissage_choisit_le_modele_avant_d_ecrire_seulement_s_il_y_a_un_choix()
    {
        var plain = ClaudeBuildPrompt.FillComposerScript("bonjour");
        Assert.DoesNotContain("function nemoPickModel", plain);
        Assert.Contains("nemoSetAutoMode().then(start, start)", plain);
        var pick = new NemoPc.Core.Assistants.ModelPrefs().PickFor(NemoPc.Core.Assistants.AssistantSite.Claude, background: true);
        var withModel = ClaudeBuildPrompt.FillComposerScript("bonjour", pick);
        Assert.Contains("function nemoPickModel", withModel);
        Assert.Contains("nemoPickModel().then(afterModel, afterModel)", withModel);
        Assert.True(withModel.IndexOf("function nemoPickModel", StringComparison.Ordinal) < withModel.IndexOf("function start", StringComparison.Ordinal));
        Assert.Contains("bonjour", withModel);
    }

    [Fact]
    public void Ce_que_l_eleve_a_vu_part_dans_la_commande_et_dans_l_appel_du_brief()
    {
        ClaudeBuildPrompt.LongPrompts = false;
        var text = ClaudeBuildPrompt.BuildPromptText(BuildReason.FreeNormal, 25, EndsAt, "Maths", "Maths : le discriminant ; SVT : les enzymes");
        Assert.StartsWith("/nemo-prompt-full minutes:25 matiere:Maths vu:Maths : le discriminant ; SVT : les enzymes appareil:pc", text);
        Assert.Contains("prepare_full_session({\"minutes\":25,\"subject\":\"Maths\",\"seen\":\"Maths : le discriminant ; SVT : les enzymes\",\"device\":\"pc\"})", text);
        var today = ClaudeBuildPrompt.BuildPromptText(BuildReason.ReviewToday, 25, EndsAt, null, "Français : séance 11");
        Assert.Contains("vu:Français : séance 11", today);
        Assert.Contains("prepare_review_today({\"seen\":\"Français : séance 11\",\"device\":\"pc\"})", today);
        var deep = ClaudeBuildPrompt.BuildPromptText(BuildReason.DeepDive, 25, EndsAt, null, "x");
        Assert.Contains("\"seen\":\"x\"", deep);
    }

    [Fact]
    public void Sans_texte_rien_ne_change_et_le_texte_est_borne_sur_une_ligne()
    {
        ClaudeBuildPrompt.LongPrompts = false;
        var without = ClaudeBuildPrompt.BuildPromptText(BuildReason.FreeNormal, 25, EndsAt, "Maths");
        Assert.DoesNotContain("vu:", without);
        Assert.DoesNotContain("seen", without);
        Assert.Equal(without, ClaudeBuildPrompt.BuildPromptText(BuildReason.FreeNormal, 25, EndsAt, "Maths", "   "));
        Assert.Null(ClaudeBuildPrompt.CleanSeen(null));
        Assert.Equal("a ; b", ClaudeBuildPrompt.CleanSeen("a ;\r\n  b  "));
        Assert.Equal(400, ClaudeBuildPrompt.CleanSeen(new string('a', 900))!.Length);
    }

    [Fact]
    public void Les_longs_prompts_gardent_ce_que_l_eleve_a_vu_et_le_passent_au_brief()
    {
        ClaudeBuildPrompt.LongPrompts = true;
        try
        {
            var text = ClaudeBuildPrompt.BuildPromptText(BuildReason.FreeNormal, 25, EndsAt, null, "SVT : les enzymes");
            Assert.Contains("Ce que j'ai vu aujourd'hui", text);
            Assert.Contains("SVT : les enzymes", text);
            Assert.Contains("\"seen\":\"SVT : les enzymes\"", text);
            Assert.DoesNotContain("Ce que j'ai vu", ClaudeBuildPrompt.BuildPromptText(BuildReason.FreeNormal, 25, EndsAt));
        }
        finally
        {
            ClaudeBuildPrompt.LongPrompts = false;
        }
    }
}
