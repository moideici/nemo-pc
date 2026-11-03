using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace NemoPc.Core.Ai;

/// <summary>Une ligne du résultat d'un test : la question, ce que l'élève a répondu, la bonne réponse et le verdict.</summary>
public sealed record TestReportItem(int Number, string Kind, string Prompt, IReadOnlyList<string> Data, string Given, string Correct, bool Answered, bool Ok, string Comment, string Explanation);

/// <summary>Le résultat d'un test terminé : de quoi le ranger dans l'historique et l'exporter (JSON, CSV, Markdown, PDF, fiche d'erreurs).</summary>
public sealed record TestReport(DateTimeOffset Date, string Title, string Subject, int Total, int Correct, double Points, int Hints, int BestStreak, int Seconds, IReadOnlyList<TestReportItem> Items)
{
    public int Percent => Total <= 0 ? 0 : (int)Math.Round(100.0 * Correct / Total);
    public IReadOnlyList<TestReportItem> Errors => Items.Where(i => !i.Ok).ToList();
}

/// <summary>Une ligne de l'historique des tests (tests.json) : assez pour la liste et les mini-barres, pas le détail des questions.</summary>
public sealed record TestRecord(DateTimeOffset Date, string Subject, string Title, int Questions, int Correct, double Points, int Seconds, IReadOnlyList<string> Errors)
{
    public int Percent => Questions <= 0 ? 0 : (int)Math.Round(100.0 * Correct / Questions);
}

/// <summary>Le score moyen d'une matière sur tous ses tests.</summary>
public sealed record SubjectScore(string Subject, int Tests, int Percent, int Best, int Last);

/// <summary>
/// L'historique local des tests (fichier tests.json) : chaque test terminé y ajoute une ligne. Lecture tolérante (un fichier abîmé repart à vide),
/// écriture atomique (fichier temporaire puis remplacement), 500 lignes au plus.
/// </summary>
public sealed class TestHistory
{
    public const int MaxRecords = 500;
    public const string NoSubject = "Sans matière";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _path;
    private readonly List<TestRecord> _records;

    public TestHistory(string path)
    {
        _path = path;
        _records = Read(path);
    }

    /// <summary>Les tests, du plus récent au plus ancien.</summary>
    public IReadOnlyList<TestRecord> All => _records.OrderByDescending(r => r.Date).ToList();

    private static List<TestRecord> Read(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<List<TestRecord>>(File.ReadAllText(path), Json) ?? [] : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public TestRecord Add(TestReport report)
    {
        var record = new TestRecord(report.Date, string.IsNullOrWhiteSpace(report.Subject) ? NoSubject : report.Subject.Trim(), report.Title, report.Total, report.Correct,
            Math.Round(report.Points, 1), report.Seconds, report.Errors.Select(e => e.Prompt).ToList());
        _records.Add(record);
        if (_records.Count > MaxRecords) _records.RemoveRange(0, _records.Count - MaxRecords);
        Save();
        return record;
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_records, Json));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // historique non écrit : le test, lui, est déjà corrigé et affiché
        }
    }

    /// <summary>Le score par matière (moyenne du pourcentage de bonnes réponses, meilleur et dernier test), de la meilleure à la moins bonne.</summary>
    public IReadOnlyList<SubjectScore> BySubject() =>
        _records.GroupBy(r => r.Subject).Select(g =>
        {
            var ordered = g.OrderBy(r => r.Date).ToList();
            return new SubjectScore(g.Key, ordered.Count, (int)Math.Round(ordered.Average(r => (double)r.Percent), MidpointRounding.AwayFromZero), ordered.Max(r => r.Percent), ordered[^1].Percent);
        }).OrderByDescending(s => s.Percent).ThenBy(s => s.Subject, StringComparer.CurrentCultureIgnoreCase).ToList();
}

/// <summary>Un test mis en pause : les questions AVEC leurs réponses (que la page n'a jamais) et l'avancement de la page (opaque pour l'application).</summary>
public sealed record PausedTest(DateTimeOffset SavedAt, string Title, string Subject, IReadOnlyList<TestQuestion> Questions, string ProgressJson, int Answered);

/// <summary>Le test en cours, sauvegardé dans un fichier pour être repris à la réouverture (un seul test en pause à la fois).</summary>
public sealed class PausedTestStore(string path)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Save(PausedTest test)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(test, Json));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // pas de reprise possible cette fois, sans gravité
        }
    }

    public PausedTest? Load()
    {
        try
        {
            if (!File.Exists(path)) return null;
            var test = JsonSerializer.Deserialize<PausedTest>(File.ReadAllText(path), Json);
            return test is { Questions.Count: > 0 } ? test : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Clear()
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* déjà parti ou verrouillé */ }
    }
}

/// <summary>Les formats d'export d'un résultat. Pur : produit du texte, l'application choisit le fichier.</summary>
public enum TestExportFormat { Json, Csv, Markdown, Pdf, Errors }

public static class TestExport
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    public static string Extension(TestExportFormat format) => format switch
    {
        TestExportFormat.Json => "json", TestExportFormat.Csv => "csv", TestExportFormat.Pdf => "pdf", _ => "md"
    };

    public static TestExportFormat? ParseFormat(string? name) => name?.ToLowerInvariant() switch
    {
        "json" => TestExportFormat.Json, "csv" => TestExportFormat.Csv, "md" or "markdown" => TestExportFormat.Markdown,
        "pdf" => TestExportFormat.Pdf, "errors" or "erreurs" => TestExportFormat.Errors, _ => null
    };

    /// <summary>Un nom de fichier sûr : « test-svt-2026-11-03 ».</summary>
    public static string FileName(TestReport report, TestExportFormat format)
    {
        var stem = string.Concat((string.IsNullOrWhiteSpace(report.Subject) ? report.Title : report.Subject).ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) ? c : '-')).Trim('-');
        while (stem.Contains("--")) stem = stem.Replace("--", "-");
        return $"{(format == TestExportFormat.Errors ? "erreurs" : "test")}-{(stem.Length == 0 ? "bilan" : stem)}-{report.Date:yyyy-MM-dd}.{Extension(format)}";
    }

    public static string Render(TestReport report, TestExportFormat format) => format switch
    {
        TestExportFormat.Json => ToJson(report),
        TestExportFormat.Csv => ToCsv(report),
        TestExportFormat.Pdf => ToHtml(report),
        TestExportFormat.Errors => ToErrorSheet(report),
        _ => ToMarkdown(report)
    };

    public static string ToJson(TestReport report) => JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });

    /// <summary>Une ligne par question, séparateur « ; » et BOM laissé à l'appelant : Excel en français ouvre ce format directement.</summary>
    public static string ToCsv(TestReport report)
    {
        var text = new StringBuilder("Numéro;Type;Question;Réponse donnée;Bonne réponse;Résultat;Commentaire\r\n");
        foreach (var i in report.Items)
            text.Append(i.Number.ToString(CultureInfo.InvariantCulture)).Append(';').Append(Cell(i.Kind)).Append(';').Append(Cell(i.Prompt)).Append(';').Append(Cell(i.Given)).Append(';')
                .Append(Cell(i.Correct)).Append(';').Append(!i.Answered ? "sans réponse" : i.Ok ? "juste" : "faux").Append(';').Append(Cell(i.Comment)).Append("\r\n");
        return text.ToString();
    }

    private static string Cell(string value)
    {
        value = (value ?? "").Replace("\r", " ").Replace("\n", " ");
        // Une cellule qui commence par = + - @ serait lue comme une formule par le tableur : on la neutralise.
        if (value.Length > 0 && "=+-@".Contains(value[0])) value = "'" + value;
        return value.Contains(';') || value.Contains('"') ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }

    private static string Duration(int seconds) => seconds <= 0 ? "—" : $"{seconds / 60} min {seconds % 60:00} s";

    private static string Points(double points) => Math.Max(0, points).ToString("0.#", Fr);

    private static void Header(StringBuilder text, TestReport report)
    {
        text.Append("# ").Append(report.Title.Length > 0 ? report.Title : "Test").Append("\n\n");
        if (report.Subject.Length > 0) text.Append("- Matière : ").Append(report.Subject).Append('\n');
        text.Append("- Date : ").Append(report.Date.ToLocalTime().ToString("dddd d MMMM yyyy, HH:mm", Fr)).Append('\n');
        text.Append("- Score : ").Append(report.Correct).Append(" / ").Append(report.Total).Append(" (").Append(report.Percent).Append(" %)\n");
        text.Append("- Points : ").Append(Points(report.Points)).Append(" · indices : ").Append(report.Hints).Append(" · meilleure série : ").Append(report.BestStreak).Append('\n');
        text.Append("- Durée : ").Append(Duration(report.Seconds)).Append("\n\n");
    }

    public static string ToMarkdown(TestReport report)
    {
        var text = new StringBuilder();
        Header(text, report);
        foreach (var i in report.Items)
        {
            text.Append("## ").Append(i.Number).Append(". ").Append(!i.Answered ? "Sans réponse" : i.Ok ? "Juste" : "Faux").Append("\n\n").Append(i.Prompt).Append("\n\n");
            if (i.Data.Count > 0) text.Append("Données : ").Append(string.Join(" ; ", i.Data)).Append("\n\n");
            text.Append("- Ta réponse : ").Append(i.Given.Length > 0 ? i.Given : "—").Append('\n');
            text.Append("- Bonne réponse : ").Append(i.Correct).Append('\n');
            if (i.Comment.Length > 0) text.Append("- Commentaire : ").Append(i.Comment).Append('\n');
            text.Append('\n');
        }
        return text.ToString();
    }

    /// <summary>La fiche d'erreurs : seulement ce qui était faux ou sans réponse, avec la bonne réponse et l'explication, à relire avant le prochain contrôle.</summary>
    public static string ToErrorSheet(TestReport report)
    {
        var text = new StringBuilder();
        text.Append("# Fiche d'erreurs — ").Append(report.Title.Length > 0 ? report.Title : "Test").Append("\n\n");
        text.Append(report.Subject.Length > 0 ? report.Subject + " · " : "").Append(report.Date.ToLocalTime().ToString("d MMMM yyyy", Fr)).Append(" · ").Append(report.Correct).Append(" / ").Append(report.Total).Append("\n\n");
        var errors = report.Errors;
        if (errors.Count == 0) return text.Append("Aucune erreur : tout est juste.\n").ToString();
        foreach (var e in errors)
        {
            text.Append("## ").Append(e.Number).Append(". ").Append(e.Prompt).Append("\n\n");
            if (e.Data.Count > 0) text.Append("Données : ").Append(string.Join(" ; ", e.Data)).Append("\n\n");
            text.Append("- Ta réponse : ").Append(e.Given.Length > 0 ? e.Given : "—").Append('\n');
            text.Append("- À retenir : ").Append(e.Correct).Append('\n');
            var why = string.Join(' ', new[] { e.Comment, e.Explanation }.Where(t => t.Length > 0).Distinct());
            if (why.Length > 0) text.Append("- Pourquoi : ").Append(why).Append('\n');
            text.Append('\n');
        }
        return text.ToString();
    }

    /// <summary>Le bilan en HTML imprimable : l'application l'imprime en PDF avec WebView2 (aucune bibliothèque PDF de plus).</summary>
    public static string ToHtml(TestReport report)
    {
        static string H(string s) => WebUtility.HtmlEncode(s ?? "");
        var html = new StringBuilder("<!doctype html><html lang=\"fr\"><head><meta charset=\"utf-8\"><title>" + H(report.Title) + "</title><style>" +
            "body{font:13px/1.45 'Segoe UI',sans-serif;color:#11161F;margin:0}h1{font-size:22px;margin:0 0 4px}.meta{color:#4B5361;margin-bottom:14px}" +
            ".q{border:1.5px solid #11161F;border-radius:8px;padding:8px 10px;margin:0 0 8px;break-inside:avoid}.q.ok{background:#E4F7EA}.q.ko{background:#FFE3DA}.q.na{background:#EEE}" +
            ".q b{display:block}.q small{display:block;color:#4B5361}</style></head><body>");
        html.Append("<h1>").Append(H(report.Title.Length > 0 ? report.Title : "Test")).Append("</h1><div class=\"meta\">")
            .Append(H(report.Subject.Length > 0 ? report.Subject + " · " : "")).Append(H(report.Date.ToLocalTime().ToString("d MMMM yyyy, HH:mm", Fr)))
            .Append(" · <b>").Append(report.Correct).Append(" / ").Append(report.Total).Append(" (").Append(report.Percent).Append(" %)</b> · ")
            .Append(H(Points(report.Points))).Append(" points · ").Append(H(Duration(report.Seconds))).Append("</div>");
        foreach (var i in report.Items)
        {
            html.Append("<div class=\"q ").Append(!i.Answered ? "na" : i.Ok ? "ok" : "ko").Append("\"><b>").Append(i.Number).Append(". ").Append(H(i.Prompt)).Append("</b>");
            if (i.Data.Count > 0) html.Append("<small>Données : ").Append(H(string.Join(" ; ", i.Data))).Append("</small>");
            html.Append("<small>Ta réponse : ").Append(H(i.Given.Length > 0 ? i.Given : "—")).Append(" · bonne réponse : ").Append(H(i.Correct)).Append("</small>");
            if (i.Comment.Length > 0) html.Append("<small>").Append(H(i.Comment)).Append("</small>");
            html.Append("</div>");
        }
        return html.Append("</body></html>").ToString();
    }
}
