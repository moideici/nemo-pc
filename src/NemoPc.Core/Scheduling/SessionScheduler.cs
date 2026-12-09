using System.Globalization;
using NemoPc.Core.Models;
using NemoPc.Core.Storage;

namespace NemoPc.Core.Scheduling;

public enum ActionKind
{
    None,
    Warn,
    /// <summary>Verrouille tout de suite : un créneau est en cours, qu'il ait été averti (PC resté allumé) ou non (PC
    /// allumé, réveillé, ou app lancée en plein créneau).</summary>
    Start,
    /// <summary>
    /// Un créneau est actif mais le planificateur ne doit pas verrouiller de lui-même (interrupteur « Verrouiller le PC »
    /// coupé) : juste proposer (notification), la session se lance alors sans verrou. Un créneau jamais averti (PC éteint
    /// ou en veille pendant le préavis, app lancée en plein dedans) n'en fait PLUS partie : allumer le PC en pleine
    /// session le verrouille (choix de l'élève, 12/10/2026).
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

    /// <summary>
    /// Interrupteur « Verrouiller le PC pendant les sessions » (/planning). Faux : le planificateur ne verrouille
    /// JAMAIS tout seul — une session commencée est seulement proposée (<see cref="ActionKind.OfferStart"/>, l'app la
    /// lance alors sans verrou) — mais le préavis et la pré-construction restent actifs.
    /// </summary>
    public bool LockEnabled { get; init; } = true;

    /// <summary>Consentement local explicite, absent des anciens états et révocable.</summary>
    public bool LocalLockOptIn { get; init; }

    /// <summary>
    /// Verrouillage suspendu jusqu'à cet instant (« aujourd'hui », « jusqu'à une date » sur /planning) : tant qu'il est
    /// dans le futur, le planificateur ne fait RIEN — ni préavis, ni pré-construction, ni verrou.
    /// </summary>
    public DateTimeOffset? PausedUntil { get; init; }

    /// <summary>Le verrouillage est suspendu à l'instant <paramref name="now"/> (à la seconde exacte de la reprise, il ne l'est plus).</summary>
    public bool IsPaused(DateTimeOffset now) => PausedUntil is { } until && now < until;

    /// <summary>Le planificateur (ou une reprise) peut-il verrouiller le PC MAINTENANT ? Faux si l'interrupteur est
    /// coupé ou si le verrouillage est suspendu. Une demande explicite « Commencer sur le PC » n'en dépend pas.</summary>
    public bool CanLock(DateTimeOffset now) => LocalLockOptIn && LockEnabled && !IsPaused(now);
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
        if (options.IsPaused(now)) return SchedulerAction.Nothing;

        var pending = plan.AllSessions.Where(s => !handled.Contains(s.Id)).ToList();

        var active = pending.FirstOrDefault(s => s.StartsAt <= now && now < s.EndsAt - options.MinRemainingToStart);
        if (active is not null)
        {
            // Averti ou non (PC allumé / réveillé en plein créneau) : on verrouille. Verrou désactivé : jamais tout seul, on propose.
            return new SchedulerAction(options.CanLock(now) ? ActionKind.Start : ActionKind.OfferStart, active);
        }

        var upcoming = pending.FirstOrDefault(s => s.StartsAt > now && s.StartsAt - now <= options.WarnLead && !warned.Contains(s.Id));
        return upcoming is not null ? new SchedulerAction(ActionKind.Warn, upcoming) : SchedulerAction.Nothing;
    }

    /// <summary>
    /// Pourquoi un créneau ACTIF ne sera pas verrouillé automatiquement (null : rien d'anormal — pas de créneau actif, ou le
    /// verrou va se faire). Pur diagnostic pour le journal : ne change aucune décision de <see cref="Decide"/>.
    /// </summary>
    public static string? ExplainNoLock(Plan? plan, DateTimeOffset planObtainedAt, DateTimeOffset now, IReadOnlySet<string> handled, SchedulerOptions? options = null)
    {
        options ??= new SchedulerOptions();
        if (plan is null) return "aucun planning connu (serveur jamais joint, cache absent).";
        var active = plan.AllSessions.FirstOrDefault(s => !handled.Contains(s.Id) && s.StartsAt <= now && now < s.EndsAt - options.MinRemainingToStart);
        if (active is null) return null;
        if (!plan.Reliable) return $"créneau {active.Id} actif mais planning NON FIABLE (emploi du temps du lycée indisponible ou trop ancien côté serveur).";
        var age = now - planObtainedAt;
        if (age > options.MaxPlanAge) return $"créneau {active.Id} actif mais planning vieux de {age.TotalHours:0.#} h (plafond {options.MaxPlanAge.TotalHours:0.#} h) : serveur injoignable depuis trop longtemps.";
        if (options.IsPaused(now)) return $"créneau {active.Id} actif mais verrouillage suspendu jusqu'à {options.PausedUntil!.Value.ToLocalTime():dd/MM HH:mm}.";
        if (!options.LocalLockOptIn || !options.LockEnabled) return $"créneau {active.Id} actif mais verrouillage désactivé (choix local ou /planning).";
        return null;
    }

    /// <summary>
    /// La prochaine session pas encore traitée (pour le menu de la barre des tâches). Avec <paramref name="options"/>,
    /// saute celles que la pause en cours empêche de jamais démarrer (finies, ou presque, avant la reprise — voir
    /// <see cref="SchedulerOptions.MinRemainingToStart"/>) : le menu ne promet pas une session qui n'aura pas lieu.
    /// Verrou désactivé : la session compte toujours, elle sera proposée.
    /// </summary>
    public static PlanSession? Next(Plan? plan, DateTimeOffset now, IReadOnlySet<string> handled, SchedulerOptions? options = null)
    {
        var pausedUntil = options is not null && options.IsPaused(now) ? options.PausedUntil : null;
        var minRemaining = options?.MinRemainingToStart ?? TimeSpan.Zero;
        return plan?.AllSessions.FirstOrDefault(s =>
            !handled.Contains(s.Id) && s.EndsAt > now && (pausedUntil is null || s.EndsAt - minRemaining > pausedUntil));
    }

    /// <summary>
    /// La ligne d'état du menu quand le verrouillage ne se fera pas de lui-même : suspendu (« jusqu'à HH:mm »,
    /// « jusqu'à HH:mm le jj/MM » un autre jour) ou désactivé ; null sinon. La pause passe avant l'interrupteur (elle a
    /// une fin, c'est ce que l'utilisateur veut savoir).
    /// </summary>
    public static string? DescribeLockStatus(SchedulerOptions options, DateTimeOffset now)
    {
        if (options.IsPaused(now))
        {
            var until = options.PausedUntil!.Value.ToLocalTime();
            var invariant = CultureInfo.InvariantCulture;
            var clock = until.ToString("HH:mm", invariant);
            return until.Date == now.ToLocalTime().Date
                ? $"Verrouillage suspendu jusqu'à {clock}"
                : $"Verrouillage suspendu jusqu'à {clock} le {until.ToString("dd/MM", invariant)}";
        }
        return options.LocalLockOptIn && options.LockEnabled ? null : "Verrouillage désactivé";
    }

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
    /// <summary>
    /// Durée restante d'une reprise : la limite de 30 minutes s'applique à la séance entière, pas à chaque reprise.
    /// SavedAt est rafraîchi chaque minute ; arrondir le temps fait vers le haut ne rallonge pas une séance fractionnée.
    /// Zéro signifie qu'il ne reste rien à reprendre sous verrou.
    /// </summary>
    public static int ResumeMinutes(ResumableSession resumable)
    {
        var bounded = SessionDuration.Bounded(resumable.Session);
        var planned = Math.Clamp((int)Math.Floor((bounded.EndsAt - bounded.StartsAt).TotalMinutes), 0, SessionDuration.MaxMinutes);
        // Le dernier enregistrement peut dater d'une minute : la compter évite de rallonger après un crash.
        var elapsed = Math.Max(0, (resumable.SavedAt - bounded.StartsAt).TotalMinutes) + 1;
        return Math.Max(0, planned - (int)Math.Min(planned, Math.Ceiling(elapsed)));
    }

    /// <summary>La reprise ne peut pas prolonger l'échéance initiale, même si le dernier pointage est ancien.</summary>
    public static int ResumeMinutes(ResumableSession resumable, DateTimeOffset now)
    {
        var remaining = (SessionDuration.Bounded(resumable.Session).EndsAt - now).TotalMinutes;
        return Math.Min(ResumeMinutes(resumable), (int)Math.Clamp(Math.Floor(remaining), 0, SessionDuration.MaxMinutes));
    }

    public static ResumeDecision DecideResume(ResumableSession resumable, Plan? plan, DateTimeOffset now, SchedulerOptions? options = null)
    {
        options ??= new SchedulerOptions();
        var original = SessionDuration.Bounded(resumable.Session);
        if (now >= original.StartsAt && now < original.EndsAt - options.MinRemainingToStart) return ResumeDecision.SameSlot;
        if (plan is not null && plan.Reliable && plan.AllSessions.Any(s => s.Id != original.Id && s.StartsAt <= now && now < s.EndsAt))
            return ResumeDecision.Stale;
        return now.ToLocalTime().Date == resumable.SavedAt.ToLocalTime().Date ? ResumeDecision.Neutral : ResumeDecision.Stale;
    }
}
