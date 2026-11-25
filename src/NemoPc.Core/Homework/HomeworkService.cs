using System.Globalization;
using NemoPc.Core.Ai;

namespace NemoPc.Core.Homework;

/// <summary>D'où viennent les devoirs : la réponse brute de <c>list_homework</c> (outil du serveur Nemo). Abstrait pour les tests (faux serveur Nemo).</summary>
public interface IHomeworkSource
{
    /// <summary>Le texte JSON de la réponse. Lève une exception lisible (serveur injoignable, EcoleDirecte non connecté…) quand la lecture échoue.</summary>
    Task<string> ReadHomeworkAsync(CancellationToken ct);
}

/// <summary>
/// Les outils du serveur Nemo, connectés au premier besoin et RECONNECTÉS une fois quand un appel échoue (session MCP expirée, serveur redémarré). Un appel annulé ou une réponse « erreur »
/// de l'outil lui-même ne déclenche pas de reconnexion. Sert à lire les devoirs et à envoyer « je suis bloqué » (une seule connexion, jamais plusieurs en parallèle).
/// </summary>
public sealed class ResilientToolSource(Func<CancellationToken, Task<IToolSource>> connect) : IToolSource
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IToolSource? _tools;

    public IReadOnlyList<LlmTool> Tools => _tools?.Tools ?? [];
    public bool Owns(string toolName) => _tools?.Owns(toolName) ?? false;

    public async Task<ToolOutcome> CallAsync(string toolName, string argumentsJson, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    _tools ??= await connect(ct).ConfigureAwait(false);
                    return await _tools.CallAsync(toolName, argumentsJson, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException && attempt == 0)
                {
                    _tools = null; // une nouvelle connexion, une seule fois
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>
/// La lecture réelle : l'outil MCP <c>list_homework</c> du serveur Nemo (le même que celui de Phiby et des assistants), avec le texte complet de chaque devoir en UN appel.
/// Aucun nouvel endpoint : le serveur lit EcoleDirecte avec les identifiants de l'élève, Jacob ne les voit jamais.
/// </summary>
public sealed class McpHomeworkSource(IToolSource tools) : IHomeworkSource
{
    public async Task<string> ReadHomeworkAsync(CancellationToken ct)
    {
        var outcome = await tools.CallAsync("list_homework", "{\"includeDetails\":true}", ct).ConfigureAwait(false);
        if (outcome.IsError) throw new HomeworkReadException(outcome.Text);
        return outcome.Text;
    }
}

/// <summary>La lecture a répondu par une erreur (EcoleDirecte non connecté côté Nemo…) : le message est celui du serveur, lisible.</summary>
public sealed class HomeworkReadException(string message) : Exception(message);

/// <summary>Un contrôle à venir (déclaré ou détecté par Nemo) : de quoi dire « contrôle dans 3 jours » sur un devoir de la même matière.</summary>
public sealed record ExamHint(string Subject, DateOnly Date, string Label);

/// <summary>La liste lue (ou la dernière gardée) : <see cref="Offline"/> = la lecture a échoué, on montre la dernière liste étiquetée de son heure.</summary>
public sealed record HomeworkSnapshot(IReadOnlyList<HomeworkItem> Items, DateTimeOffset? ReadAt, bool Offline, string? Error);

/// <summary>
/// La lecture des devoirs avec un cache : pas plus d'une lecture toutes les <see cref="MinInterval"/> (le serveur lit déjà EcoleDirecte : on ne multiplie pas ses appels), pas plus d'une
/// lecture FORCÉE toutes les <see cref="ForceInterval"/>, un seul appel à la fois (les demandes concurrentes partagent le même), et la dernière liste en repli quand la lecture échoue.
/// </summary>
public sealed class HomeworkService(IHomeworkSource source, HomeworkStore store, Func<DateTimeOffset>? now = null)
{
    public static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ForceInterval = TimeSpan.FromSeconds(30);

    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.Now);
    private readonly object _gate = new();
    private Task<HomeworkSnapshot>? _inflight;
    private DateTimeOffset? _lastAttempt;
    private HomeworkSnapshot? _last;
    private int _reads;

    /// <summary>Combien de fois le serveur a vraiment été interrogé (tests, journal).</summary>
    public int Reads => _reads;

    /// <summary>La dernière liste gardée, sans réseau (affichage immédiat à l'ouverture) ; vide s'il n'y en a pas.</summary>
    public HomeworkSnapshot Cached()
    {
        var cache = store.Cache;
        return cache is null ? new HomeworkSnapshot([], null, false, null) : new HomeworkSnapshot(cache.Items, cache.ReadAt, false, null);
    }

    public Task<HomeworkSnapshot> GetAsync(bool force, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_inflight is { IsCompleted: false }) return _inflight;
            var now = _now();
            var cache = store.Cache;
            if (!force && cache is not null && now - cache.ReadAt < MinInterval) return Task.FromResult(Cached());
            // Même forcée, une lecture ne suit pas une autre de moins de 30 s : on rend la dernière réponse (jamais de rafale vers EcoleDirecte).
            if (_lastAttempt is { } last && now - last < ForceInterval && _last is not null) return Task.FromResult(_last);
            _lastAttempt = now;
            return _inflight = ReadAsync(ct);
        }
    }

    private async Task<HomeworkSnapshot> ReadAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _reads);
        try
        {
            var text = await source.ReadHomeworkAsync(ct).ConfigureAwait(false);
            var parsed = HomeworkParser.Parse(text);
            if (!parsed.Valid) throw new HomeworkReadException(text.Length > 0 && text.Length < 200 ? text : "Le serveur Nemo a répondu autre chose qu'une liste de devoirs.");
            var at = _now();
            store.SaveCache(parsed.Items, at);
            return _last = new HomeworkSnapshot(parsed.Items, at, false, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var cache = store.Cache;
            var message = ex is LlmException or HomeworkReadException ? ex.Message : "Lecture impossible : " + ex.Message;
            return _last = cache is null ? new HomeworkSnapshot([], null, true, message) : new HomeworkSnapshot(cache.Items, cache.ReadAt, true, message);
        }
    }
}

/// <summary>Une ligne de la liste, prête à afficher : le devoir, son état local, son groupe, sa durée estimée et le contrôle associé.</summary>
public sealed record HomeworkEntry(HomeworkItem Item, TaskState State, HomeworkStatus Status, HomeworkGroup Group, int Minutes, string MinutesSource, string? ExamLabel);

/// <summary>La liste complète, rangée par groupe, avec « Ce soir : n devoirs, durée » et l'avancée.</summary>
public sealed record HomeworkView(IReadOnlyList<HomeworkEntry> Entries, int TonightCount, int TonightMinutes, int WeekCount, int DoneCount, DateTimeOffset? ReadAt, bool Offline, string? Error)
{
    public int Total => Entries.Count;
}

/// <summary>
/// La durée d'un devoir (plan §4) : l'estimation de l'IA (somme des étapes de son plan) sinon une estimation simple d'après la consigne, corrigée par la durée RÉELLEMENT passée sur
/// les derniers devoirs de la matière (moitié-moitié dès deux mesures). Arrondie à 5 minutes, jamais présentée comme exacte (l'écran écrit « ≈ »).
/// </summary>
public static class DurationEstimator
{
    public const int Min = 5, Max = 180;

    /// <summary>Estimation de départ, d'après la longueur de la consigne, les pièces jointes et le mot « apprendre / réviser ».</summary>
    public static int Heuristic(HomeworkItem item)
    {
        var len = item.Text.Length;
        var minutes = len < 60 ? 15 : len < 160 ? 25 : len < 400 ? 40 : 60;
        minutes += Math.Min(3, item.Attachments.Count) * 5;
        var lowered = item.Text.ToLowerInvariant();
        if (item.IsTest || lowered.Contains("apprendre") || lowered.Contains("réviser") || lowered.Contains("reviser") || lowered.Contains("vocabulaire")) minutes = Math.Max(minutes, 20);
        return minutes;
    }

    public static (int Minutes, string Source) Estimate(HomeworkItem item, TaskState? state, IReadOnlyList<int> realDurations)
    {
        var (baseMinutes, source) = state?.EstimateMinutes is { } ai and > 0 ? (ai, "plan de Jacob") : (Heuristic(item), "estimation");
        if (realDurations.Count >= 2)
        {
            var sorted = realDurations.OrderBy(m => m).ToList();
            var median = sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2.0;
            baseMinutes = (int)Math.Round((baseMinutes + median) / 2.0);
            source += ", corrigée par tes derniers devoirs";
        }
        return (Math.Clamp((int)Math.Round(baseMinutes / 5.0) * 5, Min, Max), source);
    }

    /// <summary>« 1 h 35 », « 45 min ».</summary>
    public static string Format(int minutes) => minutes >= 60 ? $"{minutes / 60} h {minutes % 60:00}" : $"{minutes} min";
}

public static class HomeworkViews
{
    /// <summary>
    /// Assemble la liste affichée. « Ce soir » = les devoirs à rendre demain (ou en retard) qui ne sont ni faits ni reportés ; l'ordre suit l'échéance, puis le contrôle, puis la durée.
    /// <paramref name="exams"/> : contrôles à venir connus de Nemo (la matière et la date) ; un devoir de la même matière dans les 14 jours porte « contrôle dans N jours ».
    /// </summary>
    public static HomeworkView Build(HomeworkSnapshot snapshot, HomeworkStore store, DateOnly today, IReadOnlyList<ExamHint>? exams = null)
    {
        var entries = new List<HomeworkEntry>();
        foreach (var item in snapshot.Items)
        {
            var state = store.Find(item.Id);
            var status = HomeworkGroups.Effective(item, state, today);
            var (minutes, source) = DurationEstimator.Estimate(item, state, store.RealDurations(item.Subject));
            entries.Add(new HomeworkEntry(item, state ?? new TaskState(), status, HomeworkGroups.Of(item, status, today), minutes, source, ExamLabel(item, exams, today)));
        }
        var ordered = entries
            .OrderBy(e => (int)e.Group)
            .ThenBy(e => e, Comparer<HomeworkEntry>.Create((a, b) => HomeworkGroups.Compare(a.Item, b.Item, a.State, b.State, a.Minutes, b.Minutes, a.ExamLabel is not null, b.ExamLabel is not null)))
            .ToList();
        var tonight = ordered.Where(e => e.Group == HomeworkGroup.Tomorrow).ToList();
        return new HomeworkView(ordered, tonight.Count, tonight.Sum(e => e.Minutes), ordered.Count(e => e.Group == HomeworkGroup.Week), ordered.Count(e => e.Status == HomeworkStatus.Done),
            snapshot.ReadAt, snapshot.Offline, snapshot.Error);
    }

    private static string? ExamLabel(HomeworkItem item, IReadOnlyList<ExamHint>? exams, DateOnly today)
    {
        var key = HomeworkParser.Fold(item.Subject);
        if (exams is not null && key.Length > 0)
            foreach (var exam in exams.Where(e => HomeworkParser.Fold(e.Subject) == key).OrderBy(e => e.Date))
            {
                var days = exam.Date.DayNumber - today.DayNumber;
                if (days < 0 || days > 14) continue;
                return days == 0 ? "contrôle aujourd'hui" : days == 1 ? "contrôle demain" : $"contrôle dans {days} jours";
            }
        return item.IsTest ? "contrôle annoncé" : null;
    }

    /// <summary>Le jour de la semaine et la date, pour la page (« vendredi 28 novembre »).</summary>
    public static string DueText(DateOnly? due, DateOnly today)
    {
        if (due is not { } d) return "sans date";
        var days = d.DayNumber - today.DayNumber;
        if (days < 0) return "en retard (" + d.ToString("d MMMM", CultureInfo.GetCultureInfo("fr-FR")) + ")";
        if (days == 0) return "aujourd'hui";
        if (days == 1) return "demain";
        return days < 7 ? d.ToString("dddd", CultureInfo.GetCultureInfo("fr-FR")) : d.ToString("d MMMM", CultureInfo.GetCultureInfo("fr-FR"));
    }
}
