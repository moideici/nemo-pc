using NemoPc.Core.Models;
using NemoPc.Core.Storage;

namespace NemoPc.Core.Scheduling;

/// <summary>
/// La séance du PROCHAIN créneau est préparée dès que possible (après le créneau précédent, au lancement, au réveil), pas cinq minutes avant :
/// au plus une d'avance, avec des essais de plus en plus espacés en cas d'échec.
/// </summary>
public static class PreparePolicy
{
    /// <summary>Jusqu'où on prépare. Le serveur accepte une publication 36 h avant le créneau (slotRule.js).</summary>
    public static readonly TimeSpan Horizon = TimeSpan.FromHours(36);
    /// <summary>Attente avant un nouvel essai, après le 1er, 2e, 3e échec… Après le dernier, plus rien avant le préavis.</summary>
    private static readonly TimeSpan[] Delays = [TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(20), TimeSpan.FromHours(1), TimeSpan.FromHours(3)];
    /// <summary>Un autre appareil s'en occupe, ou le serveur ne répond pas : on redemande, sans compter d'échec.</summary>
    public static readonly TimeSpan Later = TimeSpan.FromMinutes(5);

    /// <summary>Le seul créneau à préparer maintenant : le prochain pas encore traité. Null pendant un créneau, en pause, ou sans planning sûr.</summary>
    public static PlanSession? Target(Plan? plan, DateTimeOffset planObtainedAt, DateTimeOffset now, IReadOnlySet<string> handled, SchedulerOptions options)
    {
        if (plan is null || !plan.Reliable || now - planObtainedAt > options.MaxPlanAge || options.IsPaused(now)) return null;
        var next = plan.AllSessions.FirstOrDefault(s => s.EndsAt > now && !handled.Contains(s.Id));
        return next is not null && next.StartsAt > now && next.StartsAt - now <= Horizon ? next : null;
    }

    /// <summary>Faut-il lancer une préparation ? Non si elle est prête, ou si le prochain essai n'est pas encore venu.</summary>
    public static bool ShouldPrepare(PlanSession target, PreparedSession? current, DateTimeOffset now) =>
        current is null || current.SessionId != target.Id || (current.Url is null && current.Failures <= Delays.Length && now >= current.RetryAt);

    public static PreparedSession Failed(string sessionId, PreparedSession? current, DateTimeOffset now)
    {
        var failures = (current?.SessionId == sessionId ? current.Failures : 0) + 1;
        return new PreparedSession(sessionId, null, failures, now + Delays[Math.Min(failures, Delays.Length) - 1]);
    }

    public static PreparedSession Deferred(string sessionId, PreparedSession? current, DateTimeOffset now) =>
        new(sessionId, null, current?.SessionId == sessionId ? current.Failures : 0, now + Later);

    public static string? ReadyUrl(PreparedSession? current, string sessionId) => current?.SessionId == sessionId ? current.Url : null;
}
