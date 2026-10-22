using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public class StreamPreviewTests
{
    [Fact]
    public void Un_json_complet_ne_montre_que_les_textes_jamais_les_champs()
    {
        const string json = """{"title":"Énergie","items":[{"type":"qcm","questions":[{"prompt":"Ec vaut ?","choices":["½mv²","mv"],"correctIndex":0,"explanation":"définition"}]}]}""";
        var text = StreamPreview.ReadableStrings(json);
        Assert.Equal("Énergie\nqcm\nEc vaut ?\n½mv²\nmv\ndéfinition", text);
        Assert.DoesNotContain("title", text);
        Assert.DoesNotContain("correctIndex", text);
    }

    [Fact]
    public void Un_json_coupe_en_plein_texte_montre_ce_qui_est_ecrit_comme_une_frappe()
    {
        Assert.Equal("Énergie\nEc vaut qu", StreamPreview.ReadableStrings("""{"title":"Énergie","prompt":"Ec vaut qu"""));
        Assert.Equal("", StreamPreview.ReadableStrings("""{"ti"""));                       // un nom de champ en cours de frappe n'est jamais montré
        Assert.Equal("", StreamPreview.ReadableStrings(""));
    }

    [Fact]
    public void Les_echappements_sont_lus()
    {
        Assert.Equal("a\"b\nc é", StreamPreview.ReadableStrings("{\"x\":\"a\\\"b\\nc \\u00e9\"}"));
        Assert.Equal("x", StreamPreview.ReadableStrings("{\"k\\\"\":\"x\"}"));             // un nom de champ échappé reste un nom de champ
    }

    [Fact]
    public void Texte_du_modele_et_outils_se_suivent_dans_l_ordre()
    {
        var preview = new StreamPreview();
        preview.AddText("Je lis tes cours.");
        preview.AddToolArgs("read_course", """{"path":"maths/suites.md"}""");
        preview.ToolStarted("read_course", """{"path":"maths/suites.md"}""");
        preview.AddText("Maintenant j'écris.");
        preview.AddToolArgs("publish_session", """{"title":"Suites","items":[{"type":"lesson","sections":[{"heading":"Limite","body":"Quand n grandit"}]}]}""");
        var text = preview.Render();
        Assert.True(text.IndexOf("Je lis tes cours.", StringComparison.Ordinal) < text.IndexOf("Lecture de tes cours", StringComparison.Ordinal));
        Assert.True(text.IndexOf("Lecture de tes cours", StringComparison.Ordinal) < text.IndexOf("Maintenant j'écris.", StringComparison.Ordinal));
        Assert.Contains("▸ Écriture de ta session", text);
        Assert.Contains("Quand n grandit", text);
        Assert.DoesNotContain("\"title\"", text);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "Lecture de tes cours"));
    }

    [Fact]
    public void Des_arguments_envoyes_d_un_bloc_sont_montres_quand_l_outil_demarre()
    {
        var preview = new StreamPreview();
        preview.ToolStarted("publish_session", """{"title":"Un bloc"}""");
        Assert.Contains("Un bloc", preview.Render());
    }

    [Fact]
    public void Le_rendu_garde_la_fin_quand_il_depasse_la_limite()
    {
        var preview = new StreamPreview();
        preview.AddText(new string('a', 500) + "FIN");
        var text = preview.Render(100);
        Assert.StartsWith("…", text);
        Assert.EndsWith("FIN", text);
        Assert.True(text.Length <= 101);
    }
}
