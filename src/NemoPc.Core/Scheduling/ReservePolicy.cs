namespace NemoPc.Core.Scheduling;

/// <summary>
/// Quand la réserve hors ligne a le droit de faire écrire une séance par l'IA (le chemin sans IA, les notions dues, est essayé avant à chaque fois) :
/// seulement si elle manque ou va périmer (elle sert 7 jours), et une tentative par jour au plus, réussie ou non.
/// </summary>
public static class ReservePolicy
{
    public static readonly TimeSpan AiWhenOlderThan = TimeSpan.FromDays(6);
    public static readonly TimeSpan AiEvery = TimeSpan.FromDays(1);

    public static bool MayUseAi(DateTimeOffset? cachedAt, DateTimeOffset? lastAiAttempt, DateTimeOffset now) =>
        (cachedAt is not { } cached || now - cached >= AiWhenOlderThan) && (lastAiAttempt is not { } tried || now - tried >= AiEvery);
}
