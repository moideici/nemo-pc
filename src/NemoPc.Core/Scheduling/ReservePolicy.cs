using NemoPc.Core.Storage;

namespace NemoPc.Core.Scheduling;

public enum ReserveStep
{
    /// <summary>La réserve est là, récente et en cache : rien à faire.</summary>
    Keep,
    /// <summary>La séance est connue mais sa page n'a jamais chargé : seulement la remettre en cache.</summary>
    Recache,
    /// <summary>Elle manque, date de plus d'un jour ou a été jouée : en redemander une.</summary>
    Fetch
}

/// <summary>
/// Quand la réserve hors ligne a le droit de faire écrire une séance par l'IA (le chemin sans IA, les notions dues, est essayé avant à chaque fois) :
/// seulement si elle manque ou va périmer (elle sert 7 jours), et une tentative par jour au plus, réussie ou non.
/// </summary>
public static class ReservePolicy
{
    public static readonly TimeSpan AiWhenOlderThan = TimeSpan.FromDays(6);
    public static readonly TimeSpan AiEvery = TimeSpan.FromDays(1);

    public static readonly TimeSpan RefreshEvery = TimeSpan.FromDays(1);

    public static ReserveStep Next(ReserveExercise? reserve, bool played, DateTimeOffset now) =>
        reserve is null || played || now - reserve.CachedAt >= RefreshEvery ? ReserveStep.Fetch
        : reserve.Cached ? ReserveStep.Keep : ReserveStep.Recache;

    public static bool MayUseAi(DateTimeOffset? cachedAt, DateTimeOffset? lastAiAttempt, DateTimeOffset now) =>
        (cachedAt is not { } cached || now - cached >= AiWhenOlderThan) && (lastAiAttempt is not { } tried || now - tried >= AiEvery);
}
