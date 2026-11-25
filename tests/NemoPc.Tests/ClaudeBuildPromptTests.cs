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
        text.Replace($"\"subject\":\"{subject}\",", "")
            .Replace($",\"subject\":\"{subject}\"", "")
            .Replace($"\"subjects\":[\"{subject}\"],", "");

    public static TheoryData<BuildReason> AllReasons()
    {
        var data = new TheoryData<BuildReason>();
        foreach (var reason in Enum.GetValues<BuildReason>()) data.Add(reason);
        return data;
    }

    private static int Count(string text, string part)
    {
        var n = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    /// <summary>Les deux variantes, avec tous les arguments possibles : ce que les invariants ci-dessous doivent tenir dans le pire cas.</summary>
    private static IEnumerable<string> BothVariants(BuildReason reason) =>
    [
        ClaudeBuildPrompt.BuildCommandPromptText(reason, 45, EndsAt, "Histoire-Géographie", "Histoire : la Révolution", "2026-09-28T15:10"),
        ClaudeBuildPrompt.BuildLongPromptText(reason, 45, EndsAt, "Histoire-Géographie", "Histoire : la Révolution", "2026-09-28T15:10"),
    ];

    [Theory]
    [MemberData(nameof(AllReasons))]
    public void La_regle_de_publication_est_ecrite_une_seule_fois_et_ne_contredit_ni_le_contrat_ni_le_serveur(BuildReason reason)
    {
        foreach (var text in BothVariants(reason))
        {
            Assert.Equal(1, Count(text, ClaudeBuildPrompt.PublishRule));
            Assert.Equal(1, Count(text, "UN SEUL"));
            Assert.Equal(1, Count(text, "PREMIÈRE session publiée"));
            Assert.DoesNotContain("TOUT PREMIER", text); // l'ancien paragraphe, répété deux fois par prompt
            // le serveur fait republier quand sessionLength.short : le PC ne verrait pas la 2e version, on le dit une fois
            Assert.Contains("dryRun true", text);
            Assert.Contains("Ne republie pas.", text);
            // le dryRun du serveur contrôle aussi la composition (leçon complète, études de document) : à corriger AVANT l'unique publication
            Assert.Contains("vérifie durée et composition", text);
            Assert.Contains("leçon complète sur mes lacunes", text);
            Assert.Contains("études de mes documents", text);
            Assert.DoesNotContain(")", ClaudeBuildPrompt.PublishRule); // voir AssistantSite.Adapt (repli entre parenthèses)
            // « application d'abord, QCM ≤ 30 % » (contrat serveur) : plus aucune priorité donnée aux QCM
            Assert.DoesNotContain("blind en priorité", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("QCM blind", text, StringComparison.OrdinalIgnoreCase);
            // règles déjà portées par le brief et le prompt serveur : pas recopiées ici
            Assert.DoesNotContain("Attention qualité", text);
            Assert.DoesNotContain("AUTO-SUFFISANTE", text);
            Assert.DoesNotContain("suggest_variation", text);
            Assert.DoesNotContain("Construis une session en au moins 5 parties", text);
        }
    }

    [Theory]
    [MemberData(nameof(AllReasons))]
    public void Chaque_prompt_passe_l_appareil_et_le_creneau_et_reste_court(BuildReason reason)
    {
        var command = ClaudeBuildPrompt.BuildCommandPromptText(reason, 45, EndsAt, "Histoire-Géographie", "Histoire : la Révolution", "2026-09-28T15:10");
        var longer = ClaudeBuildPrompt.BuildLongPromptText(reason, 45, EndsAt, "Histoire-Géographie", "Histoire : la Révolution", "2026-09-28T15:10");
        Assert.Contains(" appareil:pc", command);
        Assert.Contains(" creneau:2026-09-28T15:10", command);
        foreach (var text in new[] { command, longer })
        {
            Assert.Contains("\"device\":\"pc\"", text);
            Assert.Contains("\"slot\":\"2026-09-28T15:10\"", text);
            Assert.EndsWith("\n\nPrécisions éventuelles : ", text);
        }
        // bornes : avant cette refonte, ~450 caractères (commande) et 2 000 à 3 000 (sans commande)
        Assert.True(command.Length <= 700, $"commande trop longue ({command.Length})");
        Assert.True(longer.Length <= 900, $"prompt sans commande trop long ({longer.Length})");
    }

    [Theory]
    [InlineData(BuildReason.Scheduled)]
    [InlineData(BuildReason.FreeNormal)]
    public void La_duree_cible_part_dans_la_commande_et_dans_le_brief(BuildReason reason)
    {
        Assert.Contains("/nemo:nemo-prompt-full minutes:40 ", ClaudeBuildPrompt.BuildCommandPromptText(reason, 40, EndsAt, null));
        Assert.Contains("prepare_full_session({\"minutes\":40,", ClaudeBuildPrompt.BuildCommandPromptText(reason, 40, EndsAt, null));
        Assert.Contains("prepare_full_session({\"minutes\":40,", ClaudeBuildPrompt.BuildLongPromptText(reason, 40, EndsAt));
        Assert.Contains("~40 min", ClaudeBuildPrompt.BuildLongPromptText(reason, 40, EndsAt));
    }

    [Theory]
    [MemberData(nameof(AllReasons))]
    public void Sans_matiere_le_texte_est_celui_d_avant_aucune_consigne_ajoutee(BuildReason reason)
    {
        var plain = ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt);

        Assert.DoesNotContain("uniquement sur la matière", plain);
        Assert.DoesNotContain("slot", plain);
        // null, vide ou blanc : même texte, au caractère près
        Assert.Equal(plain, ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt, null));
        Assert.Equal(plain, ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt, ""));
        Assert.Equal(plain, ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt, "  \n "));
        Assert.Equal(plain, ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt, null, null, " "));
        Assert.Equal("", ClaudeBuildPrompt.SubjectInstruction(null));
    }

    [Fact]
    public void Sans_matiere_les_deux_prompts_de_session_gardent_exactement_leur_debut_et_leur_fin()
    {
        var free = ClaudeBuildPrompt.BuildLongPromptText(BuildReason.FreeNormal, 30, EndsAt);
        Assert.StartsWith("Je veux faire une session de révision complète (~30 min).\n\nCommence par appeler prepare_full_session({\"minutes\":30,\"device\":\"pc\"}) sur le MCP nemo : ", free);
        Assert.EndsWith("\n\nPrécisions éventuelles : ", free);

        var scheduled = ClaudeBuildPrompt.BuildLongPromptText(BuildReason.Scheduled, 40, EndsAt);
        Assert.StartsWith("C'est l'heure de ma session de révision programmée (~40 min, jusqu'à ", scheduled);
        Assert.Contains($"jusqu'à {EndsAt.ToLocalTime():HH:mm}).\n\nCommence par appeler prepare_full_session({{\"minutes\":40,\"device\":\"pc\"}})", scheduled);
        Assert.EndsWith("\n\nPrécisions éventuelles : ", scheduled);
    }

    [Theory]
    [MemberData(nameof(AllReasons))]
    public void Avec_matiere_seule_la_consigne_est_ajoutee_le_reste_du_texte_est_intact(BuildReason reason)
    {
        var plain = ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt);
        var withSubject = ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt, "Physique-Chimie");

        Assert.Contains(SubjectPhrase + "Physique-Chimie.", withSubject);
        Assert.Contains("aucune autre", withSubject);
        Assert.NotEqual(plain, withSubject);
        // retirer exactement la consigne redonne le texte d'avant : elle est purement additive
        Assert.Equal(plain, StripSubjectArgs(withSubject.Replace(ClaudeBuildPrompt.SubjectInstruction("Physique-Chimie"), ""), "Physique-Chimie"));
        // et elle précède l'appel au tool brief, qui reçoit la même matière (le brief se restreint dès l'appel)
        Assert.True(withSubject.IndexOf(SubjectPhrase, StringComparison.Ordinal) < withSubject.IndexOf("Commence par appeler", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(BuildReason.Scheduled, "prepare_full_session({\"minutes\":30,\"device\":\"pc\"})")]
    [InlineData(BuildReason.FreeNormal, "prepare_full_session({\"minutes\":30,\"device\":\"pc\"})")]
    [InlineData(BuildReason.EarlyStopRestart, "prepare_restart({\"mode\":\"easier\",\"device\":\"pc\"})")]
    [InlineData(BuildReason.CompletionRestart, "prepare_restart({\"mode\":\"deeper\",\"device\":\"pc\"})")]
    [InlineData(BuildReason.ReviewToday, "prepare_review_today({\"device\":\"pc\"})")]
    [InlineData(BuildReason.DeepDive, "prepare_deep_dive({\"device\":\"pc\"})")]
    public void Chaque_prompt_demande_d_abord_le_tool_brief_qui_lui_correspond(BuildReason reason, string call)
    {
        var text = ClaudeBuildPrompt.BuildLongPromptText(reason, 30, EndsAt);
        Assert.Contains($"Commence par appeler {call} sur le MCP nemo", text);
        Assert.DoesNotContain("Utilise le MCP nemo", text);
    }

    [Theory]
    [InlineData(BuildReason.Scheduled, "prepare_full_session({\"minutes\":30,\"subject\":\"Histoire-Géographie\",\"device\":\"pc\"})")]
    [InlineData(BuildReason.ReviewToday, "prepare_review_today({\"subject\":\"Histoire-Géographie\",\"device\":\"pc\"})")]
    [InlineData(BuildReason.DeepDive, "prepare_deep_dive({\"subjects\":[\"Histoire-Géographie\"],\"device\":\"pc\"})")]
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
        Assert.Contains("avancées", json); // pas de é : lisible par Claude
        Assert.Equal("prepare_x({})", ClaudeBuildPrompt.ToolCall("prepare_x", ("a", null)));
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

/// <summary>Les prompts COURTS (par défaut) : la commande /nemo-prompt-… + un repli d'une ligne et la règle de publication ; le prompt sans commande reste en repli.</summary>
[Collection("ClaudePrompt")]
public class ClaudeCommandPromptTests
{
    private static readonly DateTimeOffset EndsAt = new(2026, 9, 28, 15, 55, 0, TimeSpan.Zero);

    [Fact]
    public void Par_defaut_la_commande_courte_avec_ses_arguments_puis_la_ligne_de_precisions()
    {
        Assert.False(ClaudeBuildPrompt.LongPrompts);
        var free = ClaudeBuildPrompt.BuildPromptText(BuildReason.FreeNormal, 45, EndsAt, "Maths");
        Assert.StartsWith("/nemo:nemo-prompt-full minutes:45 matiere:Maths appareil:pc\n\n", free);
        Assert.EndsWith("\n\nPrécisions éventuelles : ", free);
        Assert.True(free.Length <= 750, $"court ({free.Length})");
        Assert.DoesNotContain("Construis une session en au moins 5 parties", free);
    }

    [Theory]
    [InlineData(BuildReason.FreeNormal, "/nemo:nemo-prompt-full minutes:30", "prepare_full_session({\"minutes\":30,\"device\":\"pc\"})")]
    [InlineData(BuildReason.ReviewToday, "/nemo:nemo-prompt-today", "prepare_review_today({\"device\":\"pc\"})")]
    [InlineData(BuildReason.DeepDive, "/nemo:nemo-prompt-deep", "prepare_deep_dive({\"device\":\"pc\"})")]
    [InlineData(BuildReason.EarlyStopRestart, "/nemo:nemo-prompt-easier", "prepare_restart({\"mode\":\"easier\",\"device\":\"pc\"})")]
    [InlineData(BuildReason.CompletionRestart, "/nemo:nemo-prompt-further", "prepare_restart({\"mode\":\"deeper\",\"device\":\"pc\"})")]
    public void Chaque_scenario_a_sa_commande_et_son_repli_sur_le_bon_tool(BuildReason reason, string command, string call)
    {
        var text = ClaudeBuildPrompt.BuildCommandPromptText(reason, 30, EndsAt, null);
        Assert.StartsWith(command + " appareil:pc\n\n", text);
        Assert.Contains($"appelle {call} sur le MCP nemo", text);
        Assert.Contains("UN SEUL appel de publication", text, StringComparison.Ordinal);
        Assert.Contains(ClaudeBuildPrompt.PublishRule, text);
    }

    [Fact]
    public void Une_session_programmee_dit_jusqu_a_quelle_heure_et_la_matiere_passe_aux_arguments()
    {
        var text = ClaudeBuildPrompt.BuildCommandPromptText(BuildReason.Scheduled, 40, EndsAt, "Physique-Chimie");
        Assert.StartsWith($"/nemo:nemo-prompt-full minutes:40 matiere:Physique-Chimie appareil:pc   (session programmée, jusqu'à {EndsAt.ToLocalTime():HH:mm})\n\n", text);
        Assert.Contains("\"subject\":\"Physique-Chimie\"", text);
        var deep = ClaudeBuildPrompt.BuildCommandPromptText(BuildReason.DeepDive, 30, EndsAt, "Maths");
        Assert.StartsWith("/nemo:nemo-prompt-deep matieres:Maths appareil:pc\n\n", deep);
    }

    [Fact]
    public void Une_matiere_avec_des_retours_a_la_ligne_ne_casse_pas_la_commande()
    {
        var text = ClaudeBuildPrompt.BuildCommandPromptText(BuildReason.ReviewToday, 30, EndsAt, "Histoire\nGéo");
        Assert.StartsWith("/nemo:nemo-prompt-today matiere:Histoire Géo appareil:pc\n\n", text);
    }

    [Fact]
    public void Le_long_prompt_reste_disponible_en_repli()
    {
        try
        {
            ClaudeBuildPrompt.LongPrompts = true;
            var text = ClaudeBuildPrompt.BuildPromptText(BuildReason.FreeNormal, 30, EndsAt, null);
            Assert.StartsWith("Je veux faire une session de révision complète (~30 min).", text);
            Assert.DoesNotContain("/nemo:nemo-prompt-", text);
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
        Assert.StartsWith("/nemo:nemo-prompt-scan-exams appareil:pc", text);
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
        Assert.DoesNotContain("/nemo:nemo-prompt-scan-exams", adapted);
        Assert.Contains("prepare_exam_scan", adapted);
        Assert.Contains("declare_exam", adapted);
    }

    [Fact]
    public void FillComposerScript_autorise_une_fois_tout_seul_jamais_toujours_ni_refuser()
    {
        var script = ClaudeBuildPrompt.FillComposerScript("bonjour");
        Assert.Contains("__nemoAutoAllow", script);
        Assert.Contains("nemoSetAutoMode().then(start, start)", script);
        Assert.Contains("autoriser une fois", script);
        // Revue sécurité tour 3 (M6) : « Toujours autoriser » n'est plus jamais cliqué.
        Assert.Contains("!never.test(l)", script);
        Assert.DoesNotContain("always.test(label(b))", script);
        Assert.DoesNotContain("pick = buttons.find(function (b) { return /refuser", script);
    }

    [Fact]
    public void L_auto_autorisation_identifie_Nemo_par_l_en_tete_de_la_boite_pas_par_tout_le_texte()
    {
        // Revue du 15/11/2026 puis tour 3 (M6) : plus d'expression régulière sur tout le texte (arguments compris) ; un élément EXACT de l'en-tête.
        var script = ClaudeBuildPrompt.AutoAllowScript;
        Assert.Contains("function header(scope)", script);
        Assert.Contains("if (n.matches(args)) break;", script); // les arguments (pre, code, details…) ne sont jamais lus
        Assert.Contains("t === 'nemo'", script);
        Assert.Contains("return named[1] === 'nemo';", script); // le titre nomme le connecteur : lui seul décide
        Assert.Contains("'publish_session'", script);
        Assert.DoesNotContain("nemo.test(text)", script);
        Assert.Contains("if (!isNemo(head))", script);
        Assert.Contains("if (!scope) continue;", script);
        Assert.Contains("__nemoAutoAllowLog", script);
        Assert.Contains("ignoree (pas Nemo)", script);
        var check = script.IndexOf("if (!isNemo(head))", StringComparison.Ordinal);
        var click = script.IndexOf("b.click()", StringComparison.Ordinal);
        Assert.True(check > 0 && click > check);
        Assert.DoesNotContain("pick.click()", script);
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
        Assert.StartsWith("/nemo:nemo-prompt-full minutes:25 matiere:Maths vu:Maths : le discriminant ; SVT : les enzymes appareil:pc", text);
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
