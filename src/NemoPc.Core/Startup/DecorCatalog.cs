using System.IO.Compression;
using System.Text.Json;

namespace NemoPc.Core.Startup;

/// <summary>Une image d'un décor de fête : son dessin (SVG statique) et sa légende (« Ton sapin : 7 boules, 3 cadeaux »).</summary>
public sealed record DecorFrame(string Caption, string Svg);

/// <summary>
/// Les décors de fête du site, exportés par <c>scripts/export-decors.mjs</c> avec les vraies règles <c>fromProgress</c> du site (<c>decors.json.gz</c>, ressource embarquée) : pour chaque fête,
/// les images distinctes et une table « (bonnes réponses, exercices terminés) → image ». Le décor de l'app est donc celui du site, sans réécrire 21 règles. Pur et testé.
/// </summary>
public sealed class DecorCatalog
{
    /// <summary>Une progression qui dépasse tous les paliers : le décor complet (aperçu des réglages).</summary>
    public const int FullAnswers = 120;
    public const int FullExercises = 12;

    private sealed record Scene(string Name, IReadOnlyList<DecorFrame> Frames, int[][] Table);

    private readonly Dictionary<string, Scene> _scenes;

    private DecorCatalog(Dictionary<string, Scene> scenes) => _scenes = scenes;

    public static DecorCatalog Empty { get; } = new([]);

    public IReadOnlyCollection<string> SceneIds => _scenes.Keys;

    public bool Has(string eventId) => _scenes.ContainsKey(eventId);

    /// <summary>Lit le fichier compressé (gzip) ; illisible = catalogue vide (jamais d'exception : le décor est un bonus).</summary>
    public static DecorCatalog LoadGzip(Stream gzip)
    {
        try
        {
            using var unzipped = new GZipStream(gzip, CompressionMode.Decompress);
            using var doc = JsonDocument.Parse(unzipped);
            return Parse(doc.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            return Empty;
        }
    }

    public static DecorCatalog Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Parse(doc.RootElement);
        }
        catch (JsonException) { return Empty; }
    }

    private static DecorCatalog Parse(JsonElement root)
    {
        var scenes = new Dictionary<string, Scene>();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("scenes", out var all) || all.ValueKind != JsonValueKind.Object) return Empty;
        foreach (var scene in all.EnumerateObject())
        {
            if (scene.Value.ValueKind != JsonValueKind.Object) continue;
            var frames = new List<DecorFrame>();
            if (scene.Value.TryGetProperty("frames", out var f) && f.ValueKind == JsonValueKind.Array)
                foreach (var frame in f.EnumerateArray())
                    frames.Add(new DecorFrame(Text(frame, "caption"), Text(frame, "svg")));
            var table = new List<int[]>();
            if (scene.Value.TryGetProperty("table", out var t) && t.ValueKind == JsonValueKind.Array)
                foreach (var row in t.EnumerateArray())
                    table.Add(row.ValueKind == JsonValueKind.Array ? row.EnumerateArray().Select(i => i.ValueKind == JsonValueKind.Number ? i.GetInt32() : 0).ToArray() : []);
            if (frames.Count == 0 || table.Count == 0) continue;
            scenes[scene.Name] = new Scene(Text(scene.Value, "name"), frames, table.ToArray());
        }
        return new DecorCatalog(scenes);
    }

    private static string Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    public string NameOf(string eventId) => _scenes.TryGetValue(eventId, out var s) ? s.Name : "";

    /// <summary>L'image du décor pour cette progression (bornée : au-delà de la table, le décor est complet). Null = pas de décor pour cette fête.</summary>
    public DecorFrame? FrameFor(string eventId, DecorProgress progress)
    {
        if (!_scenes.TryGetValue(eventId, out var scene)) return null;
        var row = scene.Table[Math.Clamp(progress.Answers, 0, scene.Table.Length - 1)];
        if (row.Length == 0) return null;
        var index = row[Math.Clamp(progress.Exercises, 0, row.Length - 1)];
        return index >= 0 && index < scene.Frames.Count ? scene.Frames[index] : null;
    }
}
