using NemoPc.Core.Models;
using NemoPc.Core.Storage;

namespace NemoPc.Core.Scheduling;

public enum ActionKind
{
    None,
    Warn,
    /// <summary>Verrouille tout de suite : le préavis a eu lieu (PC resté allumé), comportement inchangé.</summary>
    Start,
    /// <summary>
    /// Un créneau est actif mais n'a JAMAIS été averti (le PC dormait pendant le préavis, ou l'app vient de
    /// démarrer en plein dedans) : ne pas verrouiller directement, juste proposer (notification) — sinon rouvrir
    /// l'écran pourrait déclencher un verrou surprise.
    /// </summary>
    OfferStart
}

/// <summary>Ce que l'app doit faire MAINTENANT : rien, prévenir, ou démarrer (et verrouiller) une session.</summary>
public sealed record SchedulerAction(ActionKind Kind, PlanSession? Session = null)
{
    public static readonly SchedulerAction Nothing = new(ActionKind.None);
}

public sealed record SchedulerOptions
{
    /// <summary>Préviens ce délai avant le début d'une session — déclenche aussi la pré-construction en
    /// arrière-plan (voir SessionRunner) : assez de marge pour qu'elle ait des chances d'être finie à l'heure.</summary>
    public TimeSpan WarnLead { get; init; } = TimeSpan.FromMinutes(5);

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
        if (active is not null) return new SchedulerAction(warned.Contains(active.Id) ? ActionKind.Start : ActionKind.OfferStart, active);

        var upcoming = pending.FirstOrDefault(s => s.StartsAt > now && s.StartsAt - now <= options.WarnLead && !warned.Contains(s.Id));
        return upcoming is not null ? new SchedulerAction(ActionKind.Warn, upcoming) : SchedulerAction.Nothing;
    }

    /// <summary>La prochaine session pas encore traitée (pour le menu de la barre des tâches).</summary>
    public static PlanSession? Next(Plan? plan, DateTimeOffset now, IReadOnlySet<string> handled) =>
        plan?.AllSessions.FirstOrDefault(s => !handled.Contains(s.Id) && s.EndsAt > now);

    public enum ResumeDecision
    {
        /// <summary>Encore dans le créneau d'origine : proposer de reprendre (notification), pas de fenêtre.</summary>
        SameSlot,
        /// <summary>Ni dans le créneau d'origine, ni dans un autre, même jour : proposer un vrai choix (fenêtre).</summary>
        Neutral,
        /// <summary>Créneau d'origine fini, OU un autre créneau est actif, OU jour différent : abandonner sans rien demander.</summary>
        Stale
    }

    /// <summary>Que faire d'une session interrompue (PC endormi/app fermée en plein dedans) au réveil.</summary>
    public static ResumeDecision DecideResume(ResumableSession resumable, Plan? plan, DateTimeOffset now, SchedulerOptions? options = null)
    {
        options ??= new SchedulerOptions();
        var original = resumable.Session;
        if (now >= original.StartsAt && now < original.EndsAt - options.MinRemainingToStart) return ResumeDecision.SameSlot;
        if (plan is not null && plan.Reliable && plan.AllSessions.Any(s => s.Id != original.Id && s.StartsAt <= now && now < s.EndsAt))
            return ResumeDecision.Stale;
        return now.ToLocalTime().Date == resumable.SavedAt.ToLocalTime().Date ? ResumeDecision.Neutral : ResumeDecision.Stale;
    }
}
