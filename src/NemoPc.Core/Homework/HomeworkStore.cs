using System.Text.Json;
using System.Text.Json.Serialization;

namespace NemoPc.Core.Homework;

/// <summary>La dernière liste lue dans EcoleDirecte, avec l'heure de la lecture (de quoi travailler hors ligne et dire « lu à 17 h 42 »).</summary>
public sealed record CachedList(DateTimeOffset ReadAt, List<HomeworkItem> Items);

/// <summary>
/// Le fichier de données de Jacob (<c>jacob-devoirs.json</c>, écriture atomique) : l'état LOCAL de chaque devoir (statut, étapes, paliers, journal, dernière relecture), la dernière liste lue,
/// et les durées réellement passées par matière (elles corrigent les estimations). Rien de secret ici ; le texte des devoirs et des remarques reste sur ce PC. Jamais d'exception vers l'appelant :
/// un disque plein ne doit pas arrêter un devoir (l'état reste en mémoire).
/// </summary>
public sealed class HomeworkStore
{
    /// <summary>Un devoir qui n'est plus dans la liste et qu'on n'a pas touché depuis ce délai est oublié.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(45);
    public const int MaxDurationsPerSubject = 8;

    private sealed record Data
    {
        public int Version { get; init; } = 1;
        public Dictionary<string, TaskState> Tasks { get; init; } = new();
        public CachedList? Cache { get; init; }
        public Dictionary<string, List<int>> RealMinutes { get; init; } = new();
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    private readonly string _path;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();
    private Data _data;

    public HomeworkStore(string path, Func<DateTimeOffset>? now = null)
    {
        _path = path;
        _now = now ?? (() => DateTimeOffset.Now);
        _data = Load(path);
    }

    public CachedList? Cache { get { lock (_gate) return _data.Cache; } }

    public TaskState? Find(string id) { lock (_gate) return _data.Tasks.TryGetValue(id, out var state) ? state : null; }

    public TaskState Get(string id) => Find(id) ?? new TaskState();

    /// <summary>Change l'état d'un devoir (et le date : <see cref="TaskState.Touched"/>) ; renvoie le nouvel état.</summary>
    public TaskState Update(string id, Func<TaskState, TaskState> change)
    {
        lock (_gate)
        {
            var next = change(_data.Tasks.TryGetValue(id, out var current) ? current : new TaskState()) with { Touched = _now() };
            _data = _data with { Tasks = new Dictionary<string, TaskState>(_data.Tasks) { [id] = next } };
            Save();
            return next;
        }
    }

    /// <summary>Garde la liste lue (et oublie les états des devoirs disparus de la liste depuis plus de <see cref="Retention"/>).</summary>
    public void SaveCache(IReadOnlyList<HomeworkItem> items, DateTimeOffset readAt)
    {
        lock (_gate)
        {
            var live = items.Select(i => i.Id).ToHashSet();
            var kept = _data.Tasks.Where(kv => live.Contains(kv.Key) || readAt - kv.Value.Touched < Retention).ToDictionary(kv => kv.Key, kv => kv.Value);
            _data = _data with { Cache = new CachedList(readAt, items.ToList()), Tasks = kept };
            Save();
        }
    }

    /// <summary>Une durée RÉELLE (minutes) pour une matière : les 8 dernières servent à corriger les estimations.</summary>
    public void AddRealDuration(string subject, int minutes)
    {
        var key = HomeworkParser.Fold(subject);
        if (key.Length == 0 || minutes is < 3 or > 300) return;
        lock (_gate)
        {
            var list = (_data.RealMinutes.TryGetValue(key, out var old) ? old : []).Append(minutes).TakeLast(MaxDurationsPerSubject).ToList();
            _data = _data with { RealMinutes = new Dictionary<string, List<int>>(_data.RealMinutes) { [key] = list } };
            Save();
        }
    }

    public IReadOnlyList<int> RealDurations(string subject)
    {
        lock (_gate) return _data.RealMinutes.TryGetValue(HomeworkParser.Fold(subject), out var list) ? list.ToList() : [];
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_data, Json));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // l'état reste en mémoire pour cette session
        }
    }

    private static Data Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Data>(File.ReadAllText(path)) ?? new Data() : new Data(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new Data(); }
    }
}
