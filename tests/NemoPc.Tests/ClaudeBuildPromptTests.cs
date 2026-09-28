using NemoPc.Core.Models;

namespace NemoPc.Tests;

/// <summary>Les prompts pré-remplis dans Claude. <c>ClaudeBuildPrompt.cs</c> est compilé dans ce projet de tests
/// (lien dans le .csproj) : logique de texte pure, sans WPF.</summary>
public class ClaudeBuildPromptTests
{
    private static readonly DateTimeOffset EndsAt = new(2026, 9, 28, 15, 55, 0, TimeSpan.Zero);
    private const string SubjectPhrase = "Travaille uniquement sur la matière : ";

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
        var plain = ClaudeBuildPrompt.BuildPromptText(reason, 30, EndsAt);

        Assert.DoesNotContain("uniquement sur la matière", plain);
        // null, vide ou blanc : même texte, au caractère près
        Assert.Equal(plain, ClaudeBuildPrompt.BuildPromptText(reason, 30, EndsAt, null));
        Assert.Equal(plain, ClaudeBuildPrompt.BuildPromptText(reason, 30, EndsAt, ""));
        Assert.Equal(plain, ClaudeBuildPrompt.BuildPromptText(reason, 30, EndsAt, "  \n "));
        Assert.Equal("", ClaudeBuildPrompt.SubjectInstruction(null));
    }

    [Fact]
    public void Sans_matiere_les_deux_prompts_de_session_gardent_exactement_leur_debut_et_leur_fin()
    {
        // Épingle l'endroit précis où la consigne de matière s'insère : sans matière, RIEN entre le contexte et les parties.
        var free = ClaudeBuildPrompt.BuildPromptText(BuildReason.FreeNormal, 30, EndsAt);
        Assert.StartsWith("Je veux faire une session de révision complète (~30 min).\n\nConstruis une session en au moins 5 parties, dans cet ordre :\n", free);
        Assert.EndsWith("\n\nPrécisions éventuelles : ", free);

        var scheduled = ClaudeBuildPrompt.BuildPromptText(BuildReason.Scheduled, 40, EndsAt);
        Assert.StartsWith("C'est l'heure de ma session de révision programmée (~40 min, jusqu'à ", scheduled);
        Assert.Contains($"jusqu'à {EndsAt.ToLocalTime():HH:mm}).\n\nConstruis une session en au moins 5 parties", scheduled);
        Assert.EndsWith("\n\nPrécisions éventuelles : ", scheduled);
    }

    [Theory]
    [MemberData(nameof(AllReasons))]
    public void Avec_matiere_seule_la_consigne_est_ajoutee_le_reste_du_texte_est_intact(BuildReason reason)
    {
        var plain = ClaudeBuildPrompt.BuildPromptText(reason, 30, EndsAt);
        var withSubject = ClaudeBuildPrompt.BuildPromptText(reason, 30, EndsAt, "Physique-Chimie");

        Assert.Contains(SubjectPhrase + "Physique-Chimie.", withSubject);
        Assert.NotEqual(plain, withSubject);
        // retirer exactement la consigne redonne le texte d'avant : elle est purement additive
        Assert.Equal(plain, withSubject.Replace(ClaudeBuildPrompt.SubjectInstruction("Physique-Chimie"), ""));
        // et elle vient avant les consignes de construction, pas noyée après elles
        Assert.True(withSubject.IndexOf(SubjectPhrase, StringComparison.Ordinal) < withSubject.IndexOf("Attention qualité", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(BuildReason.Scheduled)]
    [InlineData(BuildReason.FreeNormal)]
    public void La_consigne_de_matiere_precede_la_liste_des_parties_qu_elle_restreint(BuildReason reason)
    {
        var text = ClaudeBuildPrompt.BuildPromptText(reason, 30, EndsAt, "Histoire");
        Assert.True(text.IndexOf(SubjectPhrase, StringComparison.Ordinal) < text.IndexOf("Construis une session en au moins 5 parties", StringComparison.Ordinal));
        Assert.Contains("aucune autre", text); // contredit explicitement les parties « multi-matière »
    }

    [Fact]
    public void La_matiere_est_inseree_sans_ses_espaces_autour_et_le_prompt_finit_toujours_sur_la_ligne_a_remplir()
    {
        var text = ClaudeBuildPrompt.BuildPromptText(BuildReason.FreeNormal, 25, EndsAt, "  Maths  ");
        Assert.Contains(SubjectPhrase + "Maths.", text);
        Assert.DoesNotContain(SubjectPhrase + " ", text);
        Assert.Contains("(~25 min)", text);
        // le curseur reste sur la ligne « Précisions » (voir la doc de ClaudeBuildPrompt) : c'est la dernière
        Assert.EndsWith("\n\nPrécisions éventuelles : ", text);
    }
}
