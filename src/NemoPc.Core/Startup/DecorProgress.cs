using System.Text.Json;

namespace NemoPc.Core.Startup;

/// <summary>
/// La progression d'un décor de fête pour une année : bonnes réponses et exercices terminés (même forme que la préférence « decor:fête:année » du serveur, écrite par le site).
/// Le PC ne compte rien lui-même : les exercices se jouent sur le site, qui enregistre la progression ; l'app la lit (GET /api/me/prefs) et en garde une copie locale pour l'afficher hors ligne.
/// </summary>
public readonly record struct DecorProgress(int Answers, int Exercises)
{
    public static DecorProgress Zero => new(0, 0);

    /// <summary>Le maximum de chaque compteur : une copie plus ancienne ne fait jamais reculer le décor.</summary>
    public static DecorProgress Merge(DecorProgress a, DecorProgress b) => new(Math.Max(a.Answers, b.Answers), Math.Max(a.Exercises, b.Exercises));

    public static string Key(string eventId, int year) => $"decor:{eventId}:{year}";

    /// <summary>Lit la valeur d'une préférence (un objet JSON avec answers et exercises) ; invalide ou négative = zéro.</summary>
    public static DecorProgress ParseValue(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Zero;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return Zero;
            return new DecorProgress(Count(r, "answers"), Count(r, "exercises"));
        }
        catch (JsonException) { return Zero; }
    }

    private static int Count(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? Math.Clamp(n, 0, 100_000) : 0;

    /// <summary>Extrait toutes les progressions « decor:… » de la réponse de GET /api/me/prefs (avec ou sans l'enveloppe « prefs »), clé → progression.</summary>
    public static Dictionary<string, DecorProgress> ParsePrefs(string? json)
    {
        var result = new Dictionary<string, DecorProgress>();
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("prefs", out var inner)) root = inner;
            if (root.ValueKind != JsonValueKind.Object) return result;
            foreach (var pref in root.EnumerateObject())
            {
                if (!pref.Name.StartsWith("decor:", StringComparison.Ordinal)) continue;
                // la valeur est une chaîne JSON, ou déjà un objet selon la version du serveur
                var text = pref.Value.ValueKind == JsonValueKind.String ? pref.Value.GetString() : pref.Value.ValueKind == JsonValueKind.Object ? pref.Value.GetRawText() : null;
                result[pref.Name] = ParseValue(text);
            }
        }
        catch (JsonException) { /* illisible : aucune progression */ }
        return result;
    }

    /// <summary>Fusionne la copie reçue du serveur dans la copie locale (maximum par compteur) ; renvoie la nouvelle table.</summary>
    public static Dictionary<string, DecorProgress> MergeAll(IReadOnlyDictionary<string, DecorProgress>? local, IReadOnlyDictionary<string, DecorProgress> remote)
    {
        var merged = new Dictionary<string, DecorProgress>(local ?? new Dictionary<string, DecorProgress>());
        foreach (var (key, value) in remote)
            merged[key] = merged.TryGetValue(key, out var mine) ? Merge(mine, value) : value;
        return merged;
    }
}
