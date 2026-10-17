using System.Text.RegularExpressions;
using NemoPc.Core.Api;
using NemoPc.Core.Assistants;
using NemoPc.Core.Storage;

namespace NemoPc.Tests;

public class ModelChoiceTests
{
    private static readonly AssistantSite Claude = AssistantSite.Claude;
    private static readonly AssistantSite ChatGpt = AssistantSite.ChatGpt;

    private static bool Matches(string pattern, string label) => Regex.IsMatch(label, pattern, RegexOptions.IgnoreCase);

    [Fact]
    public void Par_defaut_au_premier_plan_rien_n_est_change()
    {
        var prefs = new ModelPrefs(BackgroundSmallest: true);
        Assert.True(prefs.PickFor(Claude, background: false).IsNone);
        Assert.True(prefs.PickFor(ChatGpt, background: false).IsNone);
    }

    [Fact]
    public void En_arriere_plan_le_plus_petit_modele_chez_les_deux_assistants_et_effort_faible_chez_Claude()
    {
        var prefs = ModelPrefs.Default;
        var claude = prefs.PickFor(Claude, background: true);
        Assert.Equal("claude", claude.Site);
        Assert.True(Matches(claude.ModelPattern!, "Claude Haiku 4.5"));
        Assert.False(Matches(claude.ModelPattern!, "Claude Sonnet 4.5"));
        Assert.NotNull(claude.EffortPattern);
        var gpt = prefs.PickFor(ChatGpt, background: true);
        Assert.Equal("chatgpt", gpt.Site);
        Assert.True(Matches(gpt.ModelPattern!, "GPT-5 mini"));
        Assert.Null(gpt.EffortPattern);
    }

    [Fact]
    public void L_option_arriere_plan_decochee_redonne_le_reglage_de_l_eleve()
    {
        var prefs = new ModelPrefs(ClaudeModel: "opus", ClaudeEffort: "high", ChatGptModel: "thinking", BackgroundSmallest: false);
        Assert.True(Matches(prefs.PickFor(Claude, background: true).ModelPattern!, "Claude Opus 4.1"));
        Assert.True(Matches(prefs.PickFor(ChatGpt, background: true).ModelPattern!, "GPT-5 Thinking"));
    }

    [Theory]
    [InlineData("haiku", "Claude Haiku 4.5", "Claude Sonnet 4.5")]
    [InlineData("sonnet", "Claude Sonnet 4.5", "Claude Opus 4.1")]
    [InlineData("opus", "Claude Opus 4.1", "Claude Haiku 4.5")]
    public void Chaque_modele_Claude_retrouve_sa_ligne_et_pas_les_autres(string choice, string yes, string no)
    {
        var pick = new ModelPrefs(ClaudeModel: choice).PickFor(Claude, background: false);
        Assert.True(Matches(pick.ModelPattern!, yes));
        Assert.False(Matches(pick.ModelPattern!, no));
        Assert.Null(pick.EffortPattern);
    }

    [Theory]
    [InlineData("low", "Faible", "Moyen")]
    [InlineData("low", "Low", "High")]
    [InlineData("medium", "Moyen", "Faible")]
    [InlineData("high", "Élevé", "Moyen")]
    [InlineData("high", "High", "Low")]
    public void Les_efforts_se_retrouvent_en_francais_comme_en_anglais(string choice, string yes, string no)
    {
        var pick = new ModelPrefs(ClaudeEffort: choice).PickFor(Claude, background: false);
        Assert.Null(pick.ModelPattern);
        Assert.True(Matches(pick.EffortPattern!, yes));
        Assert.False(Matches(pick.EffortPattern!, no));
    }

    [Theory]
    [InlineData("smallest", "GPT-5 mini", "GPT-5 Thinking")]
    [InlineData("smallest", "Instantané", "Pro")]
    [InlineData("thinking", "GPT-5 Thinking", "GPT-5 mini")]
    [InlineData("thinking", "Réflexion", "Instant")]
    public void Les_modeles_ChatGPT_se_retrouvent(string choice, string yes, string no)
    {
        var pick = new ModelPrefs(ChatGptModel: choice).PickFor(ChatGpt, background: false);
        Assert.True(Matches(pick.ModelPattern!, yes));
        Assert.False(Matches(pick.ModelPattern!, no));
    }

    [Fact]
    public void Une_valeur_inconnue_redevient_par_defaut()
    {
        var odd = new ModelPrefs("gpt-9000", "turbo", "???").Normalized();
        Assert.Equal("default", odd.ClaudeModel);
        Assert.Equal("default", odd.ClaudeEffort);
        Assert.Equal("default", odd.ChatGptModel);
        Assert.Equal("haiku", new ModelPrefs("haiku").Normalized().ClaudeModel);
    }

    [Fact]
    public void Rien_a_choisir_donne_un_script_vide_sinon_une_fonction_avec_sa_configuration()
    {
        Assert.Equal("", ModelPicker.Script(ModelPick.None("claude")));
        var script = ModelPicker.Script(new ModelPrefs().PickFor(Claude, background: true));
        Assert.Contains("function nemoPickModel()", script);
        Assert.DoesNotContain("__CONFIG__", script);
        Assert.Contains("\"site\":\"claude\"", script);
        Assert.Contains("haiku", script);
        Assert.Contains("window.__nemoPick", script);
        var chatgpt = ModelPicker.Script(new ModelPrefs().PickFor(ChatGpt, background: true));
        Assert.Contains("\"site\":\"chatgpt\"", chatgpt);
        Assert.Contains("\"effort\":null", chatgpt);
    }

    [Fact]
    public void Le_script_reste_equilibre_et_n_embarque_aucune_donnee_de_l_eleve()
    {
        var script = ModelPicker.Script(new ModelPrefs(ClaudeModel: "sonnet", ClaudeEffort: "medium").PickFor(Claude, background: false));
        Assert.Equal(script.Count(c => c == '{'), script.Count(c => c == '}'));
        Assert.Equal(script.Count(c => c == '('), script.Count(c => c == ')'));
        Assert.DoesNotContain("token", script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Les_reglages_survivent_a_un_redemarrage()
    {
        using var dir = new TempDir();
        var first = new StateStore(dir.File("state.json"));
        Assert.Equal(ModelPrefs.Default, first.ModelPrefs);
        first.SetModelPrefs(new ModelPrefs("haiku", "low", "smallest", BackgroundSmallest: false, ScanExams: false));
        var second = new StateStore(dir.File("state.json"));
        Assert.Equal(new ModelPrefs("haiku", "low", "smallest", false, false), second.ModelPrefs);
    }

    [Fact]
    public void La_detection_des_controles_garde_dernier_succes_et_dernier_essai()
    {
        using var dir = new TempDir();
        var store = new StateStore(dir.File("state.json"));
        Assert.Null(store.LastExamScan);
        var t1 = new DateTimeOffset(2026, 10, 15, 8, 0, 0, TimeSpan.Zero);
        store.SaveExamScanAttempt(t1);
        Assert.Null(store.LastExamScan);
        Assert.Equal(t1, store.LastExamScanAttempt);
        var t2 = t1.AddHours(1);
        store.SaveExamScanDone(t2);
        var again = new StateStore(dir.File("state.json"));
        Assert.Equal(t2, again.LastExamScan);
        Assert.Equal(t2, again.LastExamScanAttempt);
    }

    [Fact]
    public void Le_temoin_de_detection_du_serveur_est_lu_sans_exception()
    {
        var status = ExamScanStatus.Parse("{\"at\":\"2026-10-15T08:00:00.000Z\",\"found\":2}");
        Assert.Equal(2, status.Found);
        Assert.Equal(new DateTimeOffset(2026, 10, 15, 8, 0, 0, TimeSpan.Zero), status.At);
        Assert.Null(ExamScanStatus.Parse("{\"at\":\"\",\"found\":0}").At);
        foreach (var bad in new[] { null, "", "pas du json", "[]", "{\"found\":-4}" }) Assert.Equal(0, ExamScanStatus.Parse(bad).Found);
    }

    [Fact]
    public void Une_session_construite_mais_pas_commencee_reste_en_stock_36_heures_une_commencee_2_heures()
    {
        var saved = new DateTimeOffset(2026, 10, 17, 9, 0, 0, TimeSpan.Zero);
        var started = new NemoPc.Core.Storage.FreeResumable(NemoPc.Core.Models.BuildReason.FreeNormal, "https://x/exercise/a", saved);
        var stocked = started with { Unstarted = true };
        Assert.True(started.IsFresh(saved.AddMinutes(119)));
        Assert.False(started.IsFresh(saved.AddHours(3)), "commencée puis laissée : on la propose 2 h");
        Assert.True(stocked.IsFresh(saved.AddHours(3)), "pas commencée : encore là");
        Assert.True(stocked.IsFresh(saved.AddHours(35)));
        Assert.False(stocked.IsFresh(saved.AddHours(37)), "mais pas indéfiniment");
    }

    [Fact]
    public void Le_stock_survit_a_un_redemarrage_et_un_ancien_fichier_sans_ce_champ_se_lit_comme_commence()
    {
        using var dir = new TempDir();
        var first = new StateStore(dir.File("state.json"));
        var at = new DateTimeOffset(2026, 10, 17, 9, 0, 0, TimeSpan.Zero);
        first.SaveFreeResumable(new NemoPc.Core.Storage.FreeResumable(NemoPc.Core.Models.BuildReason.FreeNormal, "https://x/exercise/a", at, Unstarted: true));
        var second = new StateStore(dir.File("state.json"));
        Assert.True(second.LoadFreeResumable()!.Unstarted);
        File.WriteAllText(dir.File("old.json"), "{\"FreeResumable\":{\"Reason\":0,\"ExerciseUrl\":\"https://x/exercise/b\",\"SavedAt\":\"2026-10-17T09:00:00+00:00\"}}");
        var old = new StateStore(dir.File("old.json"));
        Assert.False(old.LoadFreeResumable()!.Unstarted);
    }
}
