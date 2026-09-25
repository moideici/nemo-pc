using System.Text.Json;
using NemoPc.Core.Models;

namespace NemoPc.Core.Storage;

/// <summary>Le dernier exercice affiché (construit par Claude, ou repris) : de quoi reprendre le PC verrouillé
/// dessus après une mise en veille/fermeture, plutôt que d'en reconstruire un autre.</summary>
public sealed record ResumableSession(PlanSession Session, string ExerciseUrl, DateTimeOffset SavedAt);

/// <summary>Même chose que <see cref="ResumableSession"/>, mais pour une session « Réviser maintenant » (pas de
/// <see cref="PlanSession"/> : ni créneau ni verrou).</summary>
public sealed record FreeResumable(BuildReason Reason, string ExerciseUrl, DateTimeOffset SavedAt);

/// <summary>Un exercice construit en trop (pré-construction en arrière-plan divergée par une personnalisation,
/// voir SessionRunner) : gardé de côté au lieu d'être jeté, pour servir à UNE AUTRE session du même jour plutôt
/// que d'en reconstruire une pour rien.</summary>
public sealed record SpareExercise(string ExerciseUrl, DateTimeOffset SavedAt);

/// <summary>
/// Le filet de secours hors ligne : un exercice du chemin froid (cartes dues, sans IA — voir
/// <c>RefreshReserveExerciseAsync</c>), pré-visité pour que le service worker de nemo-https le mette en cache.
/// Utilisé SEULEMENT si la construction d'une session (Claude) échoue totalement sans rien avoir publié — jamais
/// à la place d'une vraie session normalement construite.
/// </summary>
public sealed record ReserveExercise(string ExerciseUrl, DateTimeOffset CachedAt);

/// <summary>
/// Ce que l'app retient d'un lancement à l'autre : quelles sessions sont déjà traitées (terminées ou terminées par
/// l'heure) et quelles sont déjà annoncées. Sans ça, redémarrer l'app en pleine session la reverrouillerait
/// indéfiniment, ou refairait la notification de chaque session.
/// </summary>
public sealed class StateStore
{
    private static readonly TimeSpan Retention = TimeSpan.FromDays(7);
    private readonly string _path;
    private readonly object _gate = new();
    private State _state;

    public StateStore(string path)
    {
        _path = path;
        _state = Load(path);
    }

    public IReadOnlySet<string> Handled { get { lock (_gate) return _state.Handled.Keys.ToHashSet(); } }
    public IReadOnlySet<string> Warned { get { lock (_gate) return _state.Warned.Keys.ToHashSet(); } }

    public void MarkHandled(string sessionId, DateTimeOffset now) => Mutate(s => s.Handled[sessionId] = now, now);
    public void MarkWarned(string sessionId, DateTimeOffset now) => Mutate(s => s.Warned[sessionId] = now, now);

    public ResumableSession? LoadResumable() { lock (_gate) return _state.Resumable; }
    public void SaveResumable(ResumableSession resumable) => Mutate(s => s.Resumable = resumable, DateTimeOffset.Now);
    public void ClearResumable() => Mutate(s => s.Resumable = null, DateTimeOffset.Now);

    public FreeResumable? LoadFreeResumable() { lock (_gate) return _state.FreeResumable; }
    public void SaveFreeResumable(FreeResumable resumable) => Mutate(s => s.FreeResumable = resumable, DateTimeOffset.Now);
    public void ClearFreeResumable() => Mutate(s => s.FreeResumable = null, DateTimeOffset.Now);

    public SpareExercise? LoadSpareExercise() { lock (_gate) return _state.Spare; }
    public void SaveSpareExercise(SpareExercise spare) => Mutate(s => s.Spare = spare, DateTimeOffset.Now);
    public void ClearSpareExercise() => Mutate(s => s.Spare = null, DateTimeOffset.Now);

    public ReserveExercise? LoadReserveExercise() { lock (_gate) return _state.Reserve; }
    public void SaveReserveExercise(ReserveExercise reserve) => Mutate(s => s.Reserve = reserve, DateTimeOffset.Now);

    private void Mutate(Action<State> change, DateTimeOffset now)
    {
        lock (_gate)
        {
            change(_state);
            Prune(_state, now);
            Save();
        }
    }

    private static void Prune(State state, DateTimeOffset now)
    {
        foreach (var dict in new[] { state.Handled, state.Warned })
            foreach (var old in dict.Where(kv => now - kv.Value > Retention).Select(kv => kv.Key).ToList())
                dict.Remove(old);
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_state));
        File.Move(temp, _path, overwrite: true);
    }

    private static State Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<State>(File.ReadAllText(path)) ?? new State() : new State();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new State(); // fichier abîmé : on repart de zéro plutôt que de planter au démarrage
        }
    }

    private sealed class State
    {
        public Dictionary<string, DateTimeOffset> Handled { get; set; } = new();
        public Dictionary<string, DateTimeOffset> Warned { get; set; } = new();
        public ResumableSession? Resumable { get; set; }
        public FreeResumable? FreeResumable { get; set; }
        public SpareExercise? Spare { get; set; }
        public ReserveExercise? Reserve { get; set; }
    }
}
