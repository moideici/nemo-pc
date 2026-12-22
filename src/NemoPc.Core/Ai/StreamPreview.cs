using System.Text;

namespace NemoPc.Core.Ai;

/// <summary>
/// Ce qu'on montre pendant que le modèle construit une session : son texte, et le contenu qu'il écrit dans ses appels d'outils (les questions d'une session se
/// trouvent dans les ARGUMENTS de publish_session, en JSON, au fil de l'eau). Le JSON partiel est rendu lisible — seulement les textes, sans accolades ni noms de champs —
/// pour qu'on puisse suivre la génération en direct. Pur : testable sans fenêtre.
/// </summary>
public sealed class StreamPreview
{
    private sealed class Segment(string? tool)
    {
        public string? Tool { get; } = tool;
        public StringBuilder Raw { get; } = new();
    }

    private readonly List<Segment> _segments = [];
    private Segment? _openTool;

    /// <summary>Le texte du modèle (commentaires entre deux outils).</summary>
    public void AddText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        _openTool = null;
        if (_segments.Count == 0 || _segments[^1].Tool is not null) _segments.Add(new Segment(null));
        _segments[^1].Raw.Append(text);
    }

    /// <summary>Un morceau des arguments d'un outil en cours d'écriture.</summary>
    public void AddToolArgs(string tool, string delta)
    {
        if (string.IsNullOrEmpty(delta)) return;
        if (_openTool is null || (tool.Length > 0 && _openTool.Tool != tool))
        {
            _openTool = new Segment(tool);
            _segments.Add(_openTool);
        }
        _openTool.Raw.Append(delta);
    }

    /// <summary>L'outil s'exécute : ses arguments sont complets. S'ils n'ont pas été vus au fil de l'eau (Gemini les envoie d'un bloc), on les montre maintenant.</summary>
    public void ToolStarted(string tool, string argumentsJson)
    {
        if (_openTool is null || _openTool.Tool != tool)
        {
            var segment = new Segment(tool);
            segment.Raw.Append(argumentsJson);
            _segments.Add(segment);
        }
        _openTool = null;
    }

    public string Render(int maxChars = 8000) => RenderCore(maxChars, condensed: false);

    /// <summary>Version destinée au lecteur : résume l'envoi du brouillon de séance au lieu d'afficher tout son JSON.</summary>
    public string RenderForScreen(int maxChars = 3000) => RenderCore(maxChars, condensed: true);

    private string RenderCore(int maxChars, bool condensed)
    {
        var text = new StringBuilder();
        foreach (var segment in _segments)
        {
            if (text.Length > 0) text.Append("\n\n");
            if (segment.Tool is null) { text.Append(segment.Raw.ToString().Trim()); continue; }
            var isPublish = segment.Tool is "publish_session" or "publish_exercise";
            text.Append("▸ ").Append(condensed && isPublish ? "Préparation du brouillon de séance" : Label(segment.Tool));
            if (!condensed || !isPublish)
            {
                var body = ReadableStrings(segment.Raw.ToString());
                if (body.Length > 0) text.Append('\n').Append(body);
            }
        }
        var all = text.ToString();
        return all.Length <= maxChars ? all : "…" + all[^maxChars..];
    }

    public static string Label(string tool) => tool switch
    {
        "publish_session" or "publish_exercise" => "Écriture de ta séance",
        "edit_session_draft" => "Correction ciblée du brouillon",
        "create_followup_exercise" or "get_followup" => "Écriture d'un exercice de rattrapage",
        "wait_for_result" or "get_result" => "Attente de ton résultat",
        "suggest_focus" or "suggest_daily_review" or "get_stats" or "get_insight" or "get_school" or "get_grades" or "list_homework" or "get_agenda" or "get_profile" => "Lecture de ton suivi",
        _ when tool == "prepare" || tool.StartsWith("prepare_", StringComparison.Ordinal) => "Préparation du plan de ta séance",
        _ when tool.StartsWith("read_", StringComparison.Ordinal) || tool.StartsWith("list_", StringComparison.Ordinal) || tool.StartsWith("search_", StringComparison.Ordinal) => "Lecture de tes cours",
        "" => "Écriture",
        _ => tool
    };

    /// <summary>
    /// Les textes d'un JSON, même coupé en plein milieu, dans l'ordre, un par ligne : les valeurs seulement (jamais les noms de champs), les nombres et les accolades
    /// sont ignorés. Le dernier texte, s'il n'est pas fini, est montré tel quel (effet de frappe).
    /// </summary>
    public static string ReadableStrings(string json)
    {
        var result = new StringBuilder();
        var stack = new Stack<char>();
        var afterColon = false;
        var inString = false;
        var isKey = false;
        var escape = false;
        var unicode = -1;
        var hex = new StringBuilder();
        foreach (var c in json)
        {
            if (inString)
            {
                if (unicode >= 0)
                {
                    hex.Append(c);
                    if (++unicode == 4)
                    {
                        if (!isKey && int.TryParse(hex.ToString(), System.Globalization.NumberStyles.HexNumber, null, out var code)) result.Append((char)code);
                        unicode = -1;
                        hex.Clear();
                    }
                    continue;
                }
                if (escape)
                {
                    escape = false;
                    if (c == 'u') { unicode = 0; continue; }
                    if (!isKey) result.Append(c switch { 'n' => '\n', 't' => ' ', 'r' => '\0', _ => c });
                    continue;
                }
                if (c == '\\') { escape = true; continue; }
                if (c == '"')
                {
                    inString = false;
                    if (!isKey) result.Append('\n');
                    afterColon = false;
                    continue;
                }
                if (!isKey && c != '\0') result.Append(c);
                continue;
            }
            switch (c)
            {
                case '"':
                    inString = true;
                    isKey = stack.Count > 0 && stack.Peek() == '{' && !afterColon;
                    break;
                case '{': case '[': stack.Push(c); afterColon = false; break;
                case '}': case ']': if (stack.Count > 0) stack.Pop(); afterColon = false; break;
                case ':': afterColon = true; break;
                case ',': afterColon = false; break;
            }
        }
        return result.ToString().Replace("\0", "").TrimEnd('\n').Replace("\n\n\n", "\n\n");
    }
}
