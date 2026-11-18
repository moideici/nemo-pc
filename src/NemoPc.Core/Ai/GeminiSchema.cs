using System.Text.Json.Nodes;

namespace NemoPc.Core.Ai;

/// <summary>
/// Gemini n'accepte qu'un SOUS-ENSEMBLE d'OpenAPI dans le schéma des outils : un schéma JSON ordinaire (celui des outils du serveur Nemo, par MCP) est refusé en bloc
/// — « Unknown name "$schema" at 'tools[0].function_declarations[0].parameters' » (constaté le 18/11/2026, la génération de repli échouait à chaque appel).
/// Ici on ne garde que ce que Gemini comprend, on remplace <c>$ref</c> par la définition, <c>oneOf</c> par <c>anyOf</c>, <c>const</c> par <c>enum</c>, et un type
/// « ["string","null"] » par <c>type</c> + <c>nullable</c>. Pur : testable sans réseau.
/// </summary>
public static class GeminiSchema
{
    private static readonly HashSet<string> Allowed = ["type", "format", "description", "nullable", "enum", "items", "properties", "required", "minItems", "maxItems", "minimum", "maximum", "anyOf", "title"];
    private const int MaxDepth = 24;

    /// <summary>Le schéma accepté par Gemini ; un schéma illisible devient un objet sans paramètres.</summary>
    public static JsonNode Sanitize(JsonNode? schema)
    {
        if (schema is not JsonObject root) return new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
        var defs = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (var key in new[] { "$defs", "definitions" })
            if (root[key] is JsonObject map)
                foreach (var (name, value) in map)
                    if (value is not null) defs[$"#/{key}/{name}"] = value;
        var clean = Clean(root, defs, 0) as JsonObject ?? new JsonObject();
        if (clean["type"] is null) clean["type"] = "object";
        if (clean["type"]?.GetValue<string>() == "object" && clean["properties"] is null) clean["properties"] = new JsonObject();
        return clean;
    }

    private static JsonNode Clean(JsonNode node, Dictionary<string, JsonNode> defs, int depth)
    {
        if (node is not JsonObject obj || depth > MaxDepth) return new JsonObject { ["type"] = "string" };
        if (obj["$ref"]?.GetValue<string>() is { } reference && defs.TryGetValue(reference, out var target)) return Clean(target, defs, depth + 1);

        var result = new JsonObject();
        foreach (var (key, value) in obj)
        {
            if (value is null) continue;
            switch (key)
            {
                case "type":
                    if (value is JsonArray types)
                    {
                        var names = types.Select(t => t?.GetValue<string>()).Where(t => t is not null).ToList();
                        if (names.Contains("null")) result["nullable"] = true;
                        if (names.FirstOrDefault(t => t != "null") is { } first) result["type"] = first;
                    }
                    else result["type"] = value.DeepClone();
                    break;
                case "properties":
                    if (value is JsonObject props)
                    {
                        var cleaned = new JsonObject();
                        foreach (var (name, prop) in props)
                            if (prop is not null) cleaned[name] = Clean(prop, defs, depth + 1); // les NOMS de champs ne sont jamais filtrés
                        result["properties"] = cleaned;
                    }
                    break;
                case "items":
                    result["items"] = Clean(value is JsonArray arr && arr.Count > 0 ? arr[0]! : value, defs, depth + 1);
                    break;
                case "anyOf":
                case "oneOf":
                    if (value is JsonArray options)
                    {
                        var any = new JsonArray();
                        foreach (var option in options)
                            if (option is not null) any.Add(Clean(option, defs, depth + 1));
                        if (any.Count > 0) result["anyOf"] = any;
                    }
                    break;
                case "const":
                    result["enum"] = new JsonArray(value.DeepClone());
                    break;
                case "enum":
                    result["enum"] = value.DeepClone();
                    break;
                default:
                    if (Allowed.Contains(key)) result[key] = value.DeepClone();
                    break;
            }
        }
        // Un « type: object » sans propriétés ou un type absent avec propriétés : Gemini veut un type explicite.
        if (result["type"] is null && result["anyOf"] is null) result["type"] = result["properties"] is not null ? "object" : result["items"] is not null ? "array" : "string";
        return result;
    }
}
