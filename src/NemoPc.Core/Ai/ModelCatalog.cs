using System.Text.Json;
using System.Text.RegularExpressions;

namespace NemoPc.Core.Ai;

/// <summary>Un modèle tel que le fournisseur le propose AUJOURD'HUI. <see cref="Efforts"/> : les niveaux d'effort qu'il accepte (null = on ne sait pas : tous).</summary>
public sealed record CatalogModel(string Id, string Label, IReadOnlyList<string>? Efforts = null, string? Description = null);

/// <summary>Un client qui sait demander au fournisseur la liste de ses modèles (avec le compte connecté) : celle de Nemo ne vieillit plus.</summary>
public interface IModelLister
{
    Task<IReadOnlyList<CatalogModel>> ListModelsAsync(CancellationToken ct = default);
}

/// <summary>Lecture des listes de modèles renvoyées par chaque fournisseur. Texte pur : testable sans réseau.</summary>
public static class ModelCatalogParser
{
    private static JsonElement? Root(string json)
    {
        try { return JsonDocument.Parse(json).RootElement.Clone(); }
        catch (JsonException) { return null; }
    }

    private static string? Str(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// ChatGPT (backend Codex, <c>GET /models</c>) : <c>{models:[{slug, display_name, description, visibility, priority, supported_reasoning_levels:[{effort}]}]}</c>.
    /// Seuls les modèles « list » (ceux que Codex propose) sont gardés, dans l'ordre de priorité.
    /// </summary>
    public static IReadOnlyList<CatalogModel> OpenAi(string json)
    {
        if (Root(json) is not { } root || root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array) return [];
        var list = new List<(int Priority, CatalogModel Model)>();
        foreach (var m in models.EnumerateArray())
        {
            var slug = Str(m, "slug");
            if (string.IsNullOrWhiteSpace(slug)) continue;
            if (Str(m, "visibility") is { } visibility && !string.Equals(visibility, "list", StringComparison.OrdinalIgnoreCase)) continue;
            var priority = m.TryGetProperty("priority", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : int.MaxValue;
            var efforts = new List<string>();
            if (m.TryGetProperty("supported_reasoning_levels", out var levels) && levels.ValueKind == JsonValueKind.Array)
                foreach (var level in levels.EnumerateArray())
                    if (Str(level, "effort") is { } effort && NormalizeEffort(effort) is { } known && !efforts.Contains(known)) efforts.Add(known);
            list.Add((priority, new CatalogModel(slug, Str(m, "display_name") ?? slug, efforts.Count > 0 ? efforts : null, Str(m, "description"))));
        }
        return list.OrderBy(x => x.Priority).Select(x => x.Model).ToList();
    }

    /// <summary>Les niveaux d'effort de Nemo (low, medium, high) : « minimal » devient low, « xhigh » et au-delà high ; le reste est ignoré.</summary>
    private static string? NormalizeEffort(string effort) => effort.ToLowerInvariant() switch
    {
        "minimal" or "low" => "low",
        "medium" => "medium",
        "high" or "xhigh" or "max" or "ultra" => "high",
        _ => null
    };

    /// <summary>
    /// Claude (<c>GET /v1/models</c>) : <c>{data:[{id, display_name, created_at}], has_more, last_id}</c>. Les plus récents d'abord. <paramref name="lastId"/> : de quoi demander la page suivante.
    /// </summary>
    public static IReadOnlyList<CatalogModel> Anthropic(string json, out string? lastId)
    {
        lastId = null;
        if (Root(json) is not { } root || root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return [];
        if (root.TryGetProperty("has_more", out var more) && more.ValueKind == JsonValueKind.True) lastId = Str(root, "last_id");
        return data.EnumerateArray()
            .Select(m => (Id: Str(m, "id"), Name: Str(m, "display_name"), Created: Str(m, "created_at") ?? ""))
            .Where(m => !string.IsNullOrWhiteSpace(m.Id) && m.Id!.StartsWith("claude-", StringComparison.Ordinal))
            .OrderByDescending(m => m.Created, StringComparer.Ordinal)
            .Select(m => new CatalogModel(m.Id!, m.Name ?? m.Id!))
            .ToList();
    }

    /// <summary>
    /// API compatible OpenAI (<c>GET /models</c>) : <c>{data:[{id, model_type?, supported_endpoints?}]}</c>. Ne garde que les modèles qui savent discuter :
    /// ni embedding, rerank, image, sécurité, traduction… ; ni ceux dont les points d'entrée annoncés n'incluent pas <c>/chat/completions</c>. Faux si la réponse n'a pas cette forme.
    /// </summary>
    public static bool TryOpenAiCompatible(string json, out IReadOnlyList<CatalogModel> models)
    {
        models = [];
        if (Root(json) is not { } root || root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return false;
        models = data.EnumerateArray().Where(IsChatModel).Select(m => Str(m, "id")!)
            .Select(id => new CatalogModel(id, id)).DistinctBy(m => m.Id).OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToList();
        return true;
    }

    public static IReadOnlyList<CatalogModel> OpenAiCompatible(string json) => TryOpenAiCompatible(json, out var models) ? models : [];

    private static bool IsChatModel(JsonElement m)
    {
        var id = Str(m, "id");
        if (string.IsNullOrWhiteSpace(id) || NotChat.IsMatch(id)) return false;
        if (Str(m, "model_type") is { } type && NotChatType.IsMatch(type)) return false;
        if (m.TryGetProperty("supported_endpoints", out var ends) && ends.ValueKind == JsonValueKind.Array
            && !ends.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.String && e.GetString()!.Contains("chat", StringComparison.OrdinalIgnoreCase))) return false;
        return true;
    }

    /// <summary>NVIDIA : comme <see cref="TryOpenAiCompatible"/>, avec les modèles Nemotron recommandés en tête (Ultra, Super, Lightning, puis les autres), le reste par nom.</summary>
    public static bool TryNvidia(string json, out IReadOnlyList<CatalogModel> models)
    {
        if (!TryOpenAiCompatible(json, out var all)) { models = []; return false; }
        models = all.OrderBy(m => NemotronRank(m.Id)).ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToList();
        return true;
    }

    private static int NemotronRank(string id) =>
        !id.Contains("nemotron", StringComparison.OrdinalIgnoreCase) ? 99
        : id.Contains("ultra", StringComparison.OrdinalIgnoreCase) ? 0
        : id.Contains("super", StringComparison.OrdinalIgnoreCase) ? 1
        : id.Contains("lightning", StringComparison.OrdinalIgnoreCase) ? 2
        : 3;

    private static readonly Regex NotChat = new(@"embed|rerank|guard|safety|reward|clip|vision-?encoder|image|diffusion|asr|tts|parse|retriev|nv-ingest|translate|detector|gliner|pii|calibration|decider", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex NotChatType = new(@"embed|rank|image|video|audio|speech|guard|safety|reward", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GeminiNotChat = new(@"embedding|tts|image|imagen|veo|live|native-audio|audio|aqa|computer-use|robotics|learnlm|gemma|vision$|exp-", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Gemini (<c>GET /v1beta/models</c>) : <c>{models:[{name:"models/gemini-…", displayName, supportedGenerationMethods}], nextPageToken}</c>. Seuls les modèles
    /// de conversation (generateContent) sont gardés ; les plus récents puis les plus puissants d'abord.
    /// </summary>
    public static IReadOnlyList<CatalogModel> Gemini(string json, out string? nextPageToken)
    {
        nextPageToken = null;
        if (Root(json) is not { } root || root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array) return [];
        nextPageToken = Str(root, "nextPageToken") is { Length: > 0 } token ? token : null;
        var list = new List<CatalogModel>();
        foreach (var m in models.EnumerateArray())
        {
            var name = Str(m, "name");
            if (string.IsNullOrWhiteSpace(name)) continue;
            var id = name.StartsWith("models/", StringComparison.Ordinal) ? name["models/".Length..] : name;
            if (!id.StartsWith("gemini", StringComparison.OrdinalIgnoreCase) || GeminiNotChat.IsMatch(id)) continue;
            if (m.TryGetProperty("supportedGenerationMethods", out var methods) && methods.ValueKind == JsonValueKind.Array
                && !methods.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == "generateContent")) continue;
            list.Add(new CatalogModel(id, Str(m, "displayName") ?? id, null, Str(m, "description")));
        }
        return SortGemini(list);
    }

    /// <summary>Les plus récents d'abord (gemini-3 avant gemini-2.5), puis pro avant flash avant lite.</summary>
    public static IReadOnlyList<CatalogModel> SortGemini(IEnumerable<CatalogModel> models) => models
        .Select(m => (Model: m,
            Version: Regex.Match(m.Id, @"gemini-(\d+(?:\.\d+)?)") is { Success: true } v && double.TryParse(v.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0,
            Tier: m.Id.Contains("pro", StringComparison.OrdinalIgnoreCase) ? 0 : m.Id.Contains("lite", StringComparison.OrdinalIgnoreCase) ? 2 : 1))
        .OrderByDescending(x => x.Version).ThenBy(x => x.Tier).ThenBy(x => x.Model.Id, StringComparer.Ordinal)
        .Select(x => x.Model).ToList();
}

/// <summary>La liste des modèles de chaque fournisseur, gardée sur le disque : l'app démarre avec la dernière liste connue, et la rafraîchit en arrière-plan.</summary>
public sealed class ModelCatalogStore
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

    private sealed record Entry(DateTimeOffset FetchedAt, List<CatalogModel> Models);

    private readonly string _path;
    private readonly object _gate = new();
    private Dictionary<string, Entry> _items;

    public ModelCatalogStore(string path)
    {
        _path = path;
        _items = Load(path);
    }

    public IReadOnlyList<CatalogModel> Get(string provider)
    {
        lock (_gate) return _items.TryGetValue(provider, out var entry) ? entry.Models : [];
    }

    public DateTimeOffset? FetchedAt(string provider)
    {
        lock (_gate) return _items.TryGetValue(provider, out var entry) ? entry.FetchedAt : null;
    }

    public bool IsStale(string provider, DateTimeOffset now) => FetchedAt(provider) is not { } at || now - at > Lifetime;

    public void Set(string provider, IReadOnlyList<CatalogModel> models, DateTimeOffset now)
    {
        lock (_gate)
        {
            _items[provider] = new Entry(now, models.ToList());
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_items));
            File.Move(temp, _path, overwrite: true);
        }
    }

    private static Dictionary<string, Entry> Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path)) ?? new() : new(); }
        catch (Exception ex) when (ex is JsonException or IOException) { return new(); }
    }
}

/// <summary>
/// Quel modèle utiliser vraiment, compte tenu de ce que le fournisseur propose maintenant : un modèle enregistré qui n'existe plus est remplacé par le premier
/// modèle proposé (jamais une question envoyée à un modèle retiré). Sans liste connue, le choix enregistré est gardé tel quel.
/// </summary>
public static class ModelChoiceResolver
{
    public static ModelEffort Resolve(ModelEffort saved, IReadOnlyList<CatalogModel> catalog, bool savedWasDefault)
    {
        if (catalog.Count == 0) return saved;
        var match = catalog.FirstOrDefault(m => string.Equals(m.Id, saved.Model, StringComparison.OrdinalIgnoreCase));
        var model = match ?? catalog[0];
        var effort = model.Efforts is { Count: > 0 } allowed && saved.Effort != "auto" && !allowed.Contains(saved.Effort)
            ? (allowed.Contains("medium") ? "medium" : allowed[0])
            : saved.Effort;
        return new ModelEffort(model.Id, effort);
    }

    /// <summary>Le modèle « le plus petit » de la liste (mini, nano, lite, flash, haiku…), ou null s'il n'y en a pas : pour les tâches de fond.</summary>
    public static CatalogModel? Smallest(IReadOnlyList<CatalogModel> catalog)
    {
        // Du plus petit au moins petit : « lite » avant « flash », « nano » avant « mini ».
        foreach (var pattern in new[] { "lite", "nano", "mini", "haiku", "flash", "luna" }) // « luna » : le palier rapide des modèles OpenAI actuels (GPT-6-Luna)
            if (catalog.FirstOrDefault(m => m.Id.Contains(pattern, StringComparison.OrdinalIgnoreCase)) is { } found) return found;
        return null;
    }
}

/// <summary>La liste est lisible mais pas dans la forme attendue (ni JSON, ni « data »).</summary>
public sealed class ModelListException(string message) : Exception(message);

/// <summary>Le résultat d'une relecture de la liste des modèles : <see cref="Why"/> dit, en une phrase, pourquoi elle a échoué.</summary>
public sealed record ModelRefreshResult(bool Ok, string? Why = null, int Count = 0);

public static class ModelRefresh
{
    /// <summary>Demande la liste au fournisseur et la garde ; une panne laisse la liste précédente (ou la liste de secours) et dit pourquoi, sans jamais lever.</summary>
    public static async Task<ModelRefreshResult> RunAsync(object client, string provider, string who, ModelCatalogStore store, DateTimeOffset now, CancellationToken ct = default)
    {
        if (client is not IModelLister lister) return new(false, $"{who} ne donne pas sa liste.");
        try
        {
            var models = await lister.ListModelsAsync(ct).ConfigureAwait(false);
            if (models.Count == 0) return new(false, $"{who} ne propose aucun modèle de conversation.");
            store.Set(provider, models, now);
            return new(true, null, models.Count);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new(false, Why(ex, who)); }
    }

    /// <summary>La cause, courte et juste : clé refusée, réseau, réponse illisible, ou le refus du fournisseur.</summary>
    public static string Why(Exception ex, string who) => ex switch
    {
        LlmException { AuthProblem: true } => $"clé refusée par {who}",
        LlmException { Status: 0 } => $"réseau : {who} est injoignable",
        LlmException { Status: 429 } => $"{who} limite les demandes, réessaie plus tard",
        LlmException { Status: >= 500 } e => $"{who} est en panne (code {e.Status})",
        LlmException e => $"{who} refuse (code {e.Status})",
        ModelListException => $"réponse illisible de {who}",
        _ => $"erreur inattendue ({ex.GetType().Name})"
    };
}
