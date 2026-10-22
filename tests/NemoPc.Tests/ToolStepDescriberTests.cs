using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public class ToolStepDescriberTests
{
    [Theory]
    [InlineData("capture_ecran", "{}", "Regarde l'écran", "", "screen")]
    [InlineData("lire_fichier", """{"chemin":"maths/suites.md"}""", "Lit le fichier", "maths/suites.md", "read")]
    [InlineData("lister_dossier", "{}", "Liste le dossier", ".", "read")]
    [InlineData("chercher_dans_dossier", """{"requete":"limite"}""", "Cherche dans le dossier", "limite", "read")]
    [InlineData("modifier_fichier", """{"chemin":"a.md","remplacer":"x","par":"y"}""", "Édite le fichier", "a.md", "edit")]
    [InlineData("modifier_fichier", """{"chemin":"b.md","contenu":"z"}""", "Écrit le fichier", "b.md", "edit")]
    [InlineData("read_course", "{}", "Lit tes cours Nemo", "read_course", "read")]
    [InlineData("get_stats", "{}", "Consulte tes données Nemo", "get_stats", "read")]
    public void Chaque_outil_a_une_ligne_lisible(string tool, string args, string label, string detail, string kind)
    {
        var step = ToolStepDescriber.Describe(tool, args);
        Assert.Equal((label, detail, kind), (step.Label, step.Detail, step.Kind));
    }

    [Fact]
    public void Un_enchainement_de_controle_se_lit_dans_l_ordre()
    {
        const string args = """{"actions":[{"type":"click","x":320,"y":240},{"type":"type","text":"Bonjour"},{"type":"key","keys":"ctrl+s"},{"type":"key","keys":"enter"},{"type":"scroll","x":1,"y":2,"amount":-3},{"type":"wait","ms":500}]}""";
        var step = ToolStepDescriber.Describe("controle_pc", args);
        Assert.Equal("control", step.Kind);
        Assert.Equal("clic (320, 240) → texte « Bonjour » → Ctrl+S → Entrée → défile (1, 2) → pause", step.Detail);
    }

    [Theory]
    [InlineData("ctrl+s", "Ctrl+S")]
    [InlineData("Ctrl+Shift+T", "Ctrl+Maj+T")]
    [InlineData("alt+tab", "Alt+Tab")]
    [InlineData("escape", "Échap")]
    [InlineData("f5", "F5")]
    [InlineData("pagedown", "Page ↓")]
    public void Raccourcis_comme_sur_un_clavier(string keys, string label) => Assert.Equal(label, ToolStepDescriber.KeyLabel(keys));

    [Fact]
    public void Arguments_illisibles_ou_texte_long_ne_font_jamais_d_exception()
    {
        Assert.Equal("Lit le fichier", ToolStepDescriber.Describe("lire_fichier", "pas du json").Label);
        var longPath = new string('a', 300);
        Assert.True(ToolStepDescriber.Describe("lire_fichier", "{\"chemin\":\"" + longPath + "\"}").Detail.Length <= 71);
        var longText = ToolStepDescriber.Describe("controle_pc", "{\"actions\":[{\"type\":\"type\",\"text\":\"" + new string('b', 100) + "\"}]}");
        Assert.True(longText.Detail.Length <= 121);
    }
}
