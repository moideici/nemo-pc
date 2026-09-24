using NemoPc.Core.Models;

namespace NemoPc.Core.Scheduling;

public enum ActionKind { None, Warn, Start }

/// <summary>Ce que l'app doit faire MAINTENANT : rien, prévenir, ou démarrer (et verrouiller) une session.</summary>
public sealed record SchedulerAction(ActionKind Kind, PlanSession? Session = null)
{
    public static readonly SchedulerAction Nothing = new(ActionKind.None);
}

public sealed record SchedulerOptions
{
    /// <summary>Préviens ce délai avant le début d'une session.</summary>
    public TimeSpan WarnLead { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Ne démarre pas une session (rattrapage après un PC éteint/en veille) s'il reste moins que ça avant sa fin :
    /// verrouiller pour trois minutes n'aurait aucun sens.
    /// </summary>
    public TimeSpan MinRemainingToStart { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Un planning plus vieux que ça (serveur injoignable depuis longtemps) n'autorise plus aucun verrou.</summary>
    public TimeSpan MaxPlanAge { get; init; } = TimeSpan.FromHours(24);
}

public static class SessionScheduler
{
    /// <summary>
    /// Règles de sécurité, dans l'ordre : jamais de verrou sans planning valide, fiable et récent ;
    /// jamais une session déjà traitée ; jamais une session presque finie.
    /// </summary>
    /// <param name="planObtainedAt">Quand CE planning a été obtenu (frais ou lu du cache disque).</param>
    public static SchedulerAction Decide(
        Plan? plan,
        DateTimeOffset planObtainedAt,
        DateTimeOffset now,
        IReadOnlySet<string> handled,
        IReadOnlySet<string> warned,
        SchedulerOptions? options = null)
    {
        options ??= new SchedulerOptions();
        if (plan is null || !plan.Reliable) return SchedulerAction.Nothing;
        if (now - planObtainedAt > options.MaxPlanAge) return SchedulerAction.Nothing;

        var pending = plan.AllSessions.Where(s => !handled.Contains(s.Id)).ToList();

        var active = pending.FirstOrDefault(s => s.StartsAt <= now && now < s.EndsAt - options.MinRemainingToStart);
        if (active is not null) return new SchedulerAction(ActionKind.Start, active);

        var upcoming = pending.FirstOrDefault(s => s.StartsAt > now && s.StartsAt - now <= options.WarnLead && !warned.Contains(s.Id));
        return upcoming is not null ? new SchedulerAction(ActionKind.Warn, upcoming) : SchedulerAction.Nothing;
    }

    /// <summary>La prochaine session pas encore traitée (pour le menu de la barre des tâches).</summary>
    public static PlanSession? Next(Plan? plan, DateTimeOffset now, IReadOnlySet<string> handled) =>
        plan?.AllSessions.FirstOrDefault(s => !handled.Contains(s.Id) && s.EndsAt > now);
}
