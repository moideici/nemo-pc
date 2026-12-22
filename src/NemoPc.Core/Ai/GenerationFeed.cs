using System.Globalization;
using System.Text;

namespace NemoPc.Core.Ai;

public enum FeedKind { Info, Tool, Ok, Fail, Switch }

public sealed record FeedEntry(DateTimeOffset At, FeedKind Kind, string Text);

/// <summary>
/// Le « lecteur » de la génération : TOUT ce que fait l'assistant pendant qu'il construit une séance, ligne par ligne — qui construit (fournisseur, compte,
/// modèle, effort), chaque outil appelé et son résultat (réussi ou refusé, avec le message), les bascules de compte ou de fournisseur, et le texte qu'il écrit
/// en direct en dernier. Avant, l'élève ne voyait qu'un texte estompé : impossible de savoir si ça avançait, ce qui échouait, ni pourquoi. Pur : testable sans fenêtre.
/// Chaque ligne commence par un symbole (→ outil, ✓ réussi, ✗ échec, ⇄ bascule, · information) que la fenêtre colore.
/// </summary>
public sealed class GenerationFeed
{
    private readonly List<FeedEntry> _entries = [];
    private readonly StreamPreview _live = new();
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();

    public GenerationFeed(Func<DateTimeOffset>? now = null) => _now = now ?? (() => DateTimeOffset.Now);

    public IReadOnlyList<FeedEntry> Entries { get { lock (_gate) return _entries.ToList(); } }

    public void Note(FeedKind kind, string text)
    {
        lock (_gate) _entries.Add(new FeedEntry(_now(), kind, Short(text, 300)));
    }

    /// <summary>Un événement de l'agent : texte du modèle, arguments en cours d'écriture, outil lancé, outil fini.</summary>
    public void Add(AgentEvent e)
    {
        lock (_gate)
        {
            switch (e)
            {
                case AgentText t: _live.AddText(t.Text); break;
                case AgentNote n: _entries.Add(new FeedEntry(_now(), FeedKind.Info, Short(n.Text, 300))); break;
                case AgentToolArgs a: _live.AddToolArgs(a.Name, a.Delta); break;
                case AgentToolStarted s:
                    _live.ToolStarted(s.Name, s.ArgumentsJson);
                    _entries.Add(new FeedEntry(_now(), FeedKind.Tool, Describe(s.Name, s.ArgumentsJson)));
                    break;
                case AgentToolFinished f:
                    var dry = f.ArgumentsJson is not null && PublishDetector.IsPublishTool(f.Name) && PublishDetector.IsDryRun(f.ArgumentsJson);
                    var name = dry ? "Vérifie la séance (rien n'est publié)" : Label(f.Name);
                    var verdict = f.Ok ? "fait" : dry ? "à corriger" : "refusé";
                    _entries.Add(new FeedEntry(_now(), f.Ok ? FeedKind.Ok : FeedKind.Fail, $"{name} : {verdict}{Detail(f.Summary)}"));
                    break;
            }
        }
    }

    /// <summary>Le nom lisible d'un outil du serveur Nemo.</summary>
    public static string Label(string tool) => tool switch
    {
        "prepare" or "prepare_full_session" => "Prépare ta séance",
        "generate" => "Écrit un exercice",
        "get_result" => "Attend ton résultat",
        "get_followup" => "Prépare le rattrapage",
        "get_insight" => "Regarde ton suivi",
        "get_school" => "Consulte ton école",
        "list_documents" => "Liste tes cours",
        "read_document" => "Lit tes cours",
        "validate" => "Vérifie la séance",
        "prepare_review_today" => "Prépare la révision du jour",
        "prepare_deep_dive" => "Prépare l'approfondissement",
        "prepare_restart" => "Prépare la reprise",
        "prepare_exam_scan" => "Cherche tes contrôles",
        "get_format_doc" => "Lit les règles d'un format d'exercice",
        "publish_session" => "Publie la séance",
        "edit_session_draft" => "Corrige les champs refusés",
        "publish_exercise" => "Publie l'exercice",
        "finish_exam_scan" => "Termine la recherche de contrôles",
        _ when tool.StartsWith("read_", StringComparison.Ordinal) => "Lit tes cours",
        _ when tool.StartsWith("list_", StringComparison.Ordinal) => "Liste tes cours",
        _ when tool.StartsWith("search_", StringComparison.Ordinal) => "Cherche dans tes manuels",
        _ when tool.StartsWith("get_", StringComparison.Ordinal) => "Consulte tes données",
        _ => tool
    };

    private static string Describe(string tool, string argumentsJson)
    {
        if (PublishDetector.IsPublishTool(tool) && PublishDetector.IsDryRun(argumentsJson)) return "Vérifie la séance (rien n'est publié)";
        var label = Label(tool);
        var step = ToolStepDescriber.Describe(tool, argumentsJson);
        var detail = tool == "get_format_doc" || tool.StartsWith("read_", StringComparison.Ordinal) ? Short(argumentsJson.Replace("\"", "").Trim('{', '}'), 70) : "";
        return detail.Length > 0 ? $"{label} ({detail})" : label + (step.Detail.Length > 0 && step.Detail != tool ? " · " + step.Detail : "");
    }

    private static string Detail(string? summary) => string.IsNullOrWhiteSpace(summary) ? "" : " — " + Short(summary.Replace('\n', ' ').Trim(), 200);

    private static string Short(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    private static string Symbol(FeedKind kind) => kind switch { FeedKind.Tool => "→", FeedKind.Ok => "✓", FeedKind.Fail => "✗", FeedKind.Switch => "⇄", _ => "·" };

    /// <summary>Le journal complet, une ligne par entrée (« 14:04:10 → Prépare la séance complète »), puis ce que le modèle écrit en ce moment.</summary>
    public string Render(int maxLiveChars = 3000)
    {
        List<FeedEntry> entries;
        string live;
        lock (_gate)
        {
            entries = _entries.ToList();
            live = _live.RenderForScreen(maxLiveChars).Trim();
        }
        var text = new StringBuilder();
        foreach (var entry in entries)
            text.Append(entry.At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)).Append(' ').Append(Symbol(entry.Kind)).Append(' ').Append(entry.Text).Append('\n');
        if (live.Length > 0) text.Append("\n… ").Append(live);
        return text.ToString().TrimEnd();
    }
}
