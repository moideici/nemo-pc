using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NemoPc.Core.Ai;

/// <summary>
/// Le brief lu par l'APP avant le premier appel au modèle : le <c>prepare_…</c> nommé dans la demande, avec <c>details:true</c> (règles entières, cours
/// lus), et la documentation des formats prévus. Joint à la demande, il évite au modèle les allers-retours de lecture.
/// </summary>
public sealed class PreparedBrief
{
    private const int MaxFormats = 8;
    private static readonly Regex CallStart = new(@"\b(prepare_(?!exam)[a-z_]+)\(\{");

    private readonly string _tool;
    private readonly string _brief;
    private readonly string _formats;

    private PreparedBrief(string tool, string brief, string formats) => (_tool, _brief, _formats) = (tool, brief, formats);

    /// <summary>L'appel <c>prepare_…({…})</c> écrit dans la demande, ou null.</summary>
    public static (string Tool, JsonObject Args)? FindCall(string prompt)
    {
        var start = CallStart.Match(prompt);
        if (!start.Success) return null;
        var open = start.Index + start.Length - 1;
        // Les accolades peuvent aussi figurer dans une chaîne (« seen ») : on essaie chaque fin jusqu'à un JSON valide.
        for (var end = prompt.IndexOf("})", open, StringComparison.Ordinal); end >= 0; end = prompt.IndexOf("})", end + 1, StringComparison.Ordinal))
        {
            try
            {
                if (JsonNode.Parse(prompt[open..(end + 1)]) is JsonObject args) return (start.Groups[1].Value, args);
            }
            catch (JsonException)
            {
            }
        }
        return null;
    }

    /// <summary>null = rien à joindre (pas d'appel dans la demande, outil absent ou en échec) : le modèle appellera le brief lui-même.</summary>
    public static async Task<PreparedBrief?> LoadAsync(IToolSource tools, string prompt, CancellationToken ct)
    {
        if (FindCall(prompt) is not var (tool, args) || !tools.Owns(tool)) return null;
        args["details"] = true;
        try
        {
            var brief = await tools.CallAsync(tool, args.ToJsonString(LlmHttp.Json), ct).ConfigureAwait(false);
            if (brief.IsError) return null;
            return new PreparedBrief(tool, brief.Text, await FormatsAsync(tools, brief.Text, ct).ConfigureAwait(false));
        }
        catch (LlmException)
        {
            return null;
        }
    }

    public string AttachTo(string prompt, bool compact = false)
    {
        var brief = JsonShrinker.Fit(_brief, compact ? 55_000 : 130_000, out _);
        var text = new StringBuilder(prompt)
            .Append("\n\n=== Brief déjà préparé par l'application (").Append(_tool).Append(") : ne le rappelle pas, publie directement ===\n")
            .Append(brief);
        if (_formats.Length > 0) text.Append("\n\n=== Formats prévus ===\n").Append(_formats);
        return text.ToString();
    }

    private static async Task<string> FormatsAsync(IToolSource tools, string brief, CancellationToken ct)
    {
        if (!tools.Owns("get_format_doc")) return "";
        var types = new List<string>();
        try { Collect(JsonNode.Parse(brief), types); }
        catch (JsonException) { return ""; }
        var text = new StringBuilder();
        string? common = null;
        foreach (var type in types.Distinct().Take(MaxFormats))
        {
            var doc = await tools.CallAsync("get_format_doc", new JsonObject { ["type"] = type }.ToJsonString(), ct).ConfigureAwait(false);
            if (doc.IsError) continue;
            try
            {
                if (JsonNode.Parse(doc.Text) is JsonObject o && o["doc"]?.GetValue<string>() is { } body)
                {
                    text.Append(body).Append('\n');
                    common ??= o["commonRules"]?.GetValue<string>(); // les mêmes pour tous les formats : une seule fois
                    continue;
                }
            }
            catch (JsonException)
            {
            }
            text.Append(doc.Text).Append('\n');
        }
        if (common is not null) text.Append('\n').Append(common);
        return text.ToString().TrimEnd();
    }

    /// <summary>Les types des <c>suggestedSteps</c> du brief (hors étapes facultatives).</summary>
    private static void Collect(JsonNode? node, List<string> types)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (key, child) in o)
                {
                    if (key == "suggestedSteps" && child is JsonArray steps)
                    {
                        foreach (var step in steps)
                            if (step is JsonObject s && s["type"] is JsonValue v && v.TryGetValue<string>(out var type) && !(s["optional"] is JsonValue f && f.TryGetValue<bool>(out var optional) && optional))
                                types.Add(type);
                    }
                    else Collect(child, types);
                }
                break;
            case JsonArray a:
                foreach (var child in a) Collect(child, types);
                break;
        }
    }
}
