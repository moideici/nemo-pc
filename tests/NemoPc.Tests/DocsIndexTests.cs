using System.Text.RegularExpressions;

namespace NemoPc.Tests;

/// <summary>
/// Garde-fou de documentation (comme nemo-https test/docsIndex.test.js) : chaque fichier de docs/ figure dans docs/README.md
/// avec un statut connu. Sans lui, les plans s'accumulent sans que l'on sache lesquels sont encore vrais.
/// </summary>
public class DocsIndexTests
{
    private static string DocsDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NemoPc.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "docs");
    }

    [Fact]
    public void Chaque_document_de_docs_est_indexe()
    {
        var docs = DocsDir();
        var index = File.ReadAllText(Path.Combine(docs, "README.md"));
        var missing = Directory.GetFiles(docs, "*.md")
            .Select(Path.GetFileName)
            .Where(name => name != "README.md")
            .Where(name => !index.Contains($"({name})") && !index.Contains($"[{name}]"))
            .ToList();
        Assert.True(missing.Count == 0, "à ajouter à docs/README.md (avec statut) : " + string.Join(", ", missing));
    }

    [Fact]
    public void Chaque_ligne_du_tableau_porte_un_statut_connu()
    {
        var index = File.ReadAllLines(Path.Combine(DocsDir(), "README.md"));
        var rows = index.Where(line => Regex.IsMatch(line, @"^\|\s*\[[^\]]+\.md\]")).ToList();
        Assert.NotEmpty(rows);
        foreach (var row in rows)
            Assert.True(Regex.IsMatch(row, @"\|\s*(Réalisé|En cours|Obsolète|Idée)\s*\|"), "statut manquant ou inconnu : " + row[..Math.Min(80, row.Length)]);
    }
}
