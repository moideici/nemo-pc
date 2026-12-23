using System.Text.Json;
using NemoPc.Core.Models;

namespace NemoPc.Core.Ai;

public enum LedgerState { Running, Published, Failed, Abandoned }

/// <summary>Une génération lancée par l'app (pré-construction d'un créneau…), gardée sur le disque : si l'app se ferme en cours, le démarrage suivant sait quoi reprendre.</summary>
public sealed record LedgerEntry(string Id, string Kind, string? Slot, int Minutes, DateTimeOffset StartedAt, LedgerState State, string? Url = null, string? Error = null, string? Provider = null);

/// <summary>Le fichier du journal des générations (JSON, écriture atomique). Jamais de secret ni de contenu de cours ici : seulement qui, quand, où ça en est.</summary>
public sealed class GenerationLedgerStore
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(3);

    private sealed record Data(List<LedgerEntry> Entries, string? LastAdvice, Dictionary<string, SlotCalls>? Calls = null);

    private sealed record SlotCalls(int Count, DateTimeOffset At);

    private readonly string _path;
    private readonly object _gate = new();
    private Data _data;

    public GenerationLedgerStore(string path)
    {
        _path = path;
        _data = Load(path);
    }

    public IReadOnlyList<LedgerEntry> Entries { get { lock (_gate) return _data.Entries.ToList(); } }
    public string? LastAdvice { get { lock (_gate) return _data.LastAdvice; } }

    public void Upsert(LedgerEntry entry, DateTimeOffset now)
    {
        lock (_gate)
        {
            var entries = _data.Entries.Where(e => e.Id != entry.Id && now - e.StartedAt < Retention).Append(entry).TakeLast(60).ToList();
            _data = _data with { Entries = entries };
            Save();
        }
    }

    /// <summary>Combien d'appels au modèle ce créneau peut encore faire (voir <see cref="CallBudget"/>).</summary>
    public int CallsLeft(string slot, DateTimeOffset now)
    {
        lock (_gate) return Math.Max(0, CallBudget.PerTask - Used(slot, now));
    }

    /// <summary>Prend un appel sur le budget du créneau ; faux quand il est dépensé.</summary>
    public bool TryTakeCall(string slot, DateTimeOffset now)
    {
        lock (_gate)
        {
            var used = Used(slot, now);
            if (used >= CallBudget.PerTask) return false;
            SetCalls(slot, used + 1, now);
            return true;
        }
    }

    /// <summary>L'élève demande lui-même un nouvel essai : le budget repart.</summary>
    public void ResetCalls(string slot)
    {
        lock (_gate) SetCalls(slot, 0, DateTimeOffset.Now);
    }

    private int Used(string slot, DateTimeOffset now) =>
        _data.Calls is { } calls && calls.TryGetValue(slot, out var c) && now - c.At < Retention ? c.Count : 0;

    private void SetCalls(string slot, int count, DateTimeOffset now)
    {
        var calls = (_data.Calls ?? []).Where(c => now - c.Value.At < Retention).ToDictionary(c => c.Key, c => c.Value);
        calls[slot] = new SlotCalls(count, now);
        _data = _data with { Calls = calls };
        Save();
    }

    public void SaveAdvice(string day)
    {
        lock (_gate)
        {
            _data = _data with { LastAdvice = day };
            Save();
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_data));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // le journal est un plus : un disque plein ne doit jamais arrêter une génération
        }
    }

    private static Data Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Data>(File.ReadAllText(path)) ?? new Data([], null) : new Data([], null); }
        catch (Exception ex) when (ex is JsonException or IOException) { return new Data([], null); }
    }
}

/// <summary>Ce qu'il faut faire au démarrage des générations laissées en cours par une fermeture de l'app.</summary>
public sealed record ResumePlan(IReadOnlyList<PlanSession> Resume, IReadOnlyList<LedgerEntry> Expire);

/// <summary>
/// La reprise après une fermeture de l'app en pleine génération. Une pré-construction d'un créneau du planning encore à venir (ou en cours) est relancée :
/// elle réclame d'abord le créneau au serveur, qui répond « déjà publiée » si le modèle avait eu le temps de publier avant la fermeture — jamais de doublon.
/// Tout le reste (créneau fini ou déjà traité, génération libre vieille de plus de 30 min, ancienne de plus de 6 h) est classé « abandonné ».
/// </summary>
public static class GenerationResume
{
    public static readonly TimeSpan AbsoluteMaxAge = TimeSpan.FromHours(6);

    public static ResumePlan Decide(IEnumerable<LedgerEntry> entries, IEnumerable<PlanSession> sessions, IReadOnlySet<string> handled, DateTimeOffset now)
    {
        var bySlot = sessions.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
        var resume = new List<PlanSession>();
        var expire = new List<LedgerEntry>();
        foreach (var entry in entries.Where(e => e.State == LedgerState.Running).OrderBy(e => e.StartedAt))
        {
            var tooOld = now - entry.StartedAt > AbsoluteMaxAge;
            if (entry.Slot is { Length: > 0 } slot && !tooOld && bySlot.TryGetValue(slot, out var session) && session.EndsAt > now && !handled.Contains(slot))
            {
                if (resume.All(s => s.Id != slot)) resume.Add(session);
                else expire.Add(entry); // deux lignes pour le même créneau : une seule reprise
            }
            else expire.Add(entry);
        }
        return new ResumePlan(resume, expire);
    }
}
