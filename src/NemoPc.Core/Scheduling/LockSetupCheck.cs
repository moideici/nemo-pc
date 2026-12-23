using NemoPc.Core.Models;

namespace NemoPc.Core.Scheduling;

/// <summary>Où l'élève corrige le problème signalé par <see cref="LockSetupCheck"/> (ce qu'ouvre un clic sur la notification).</summary>
public enum LockSetupFix
{
    /// <summary>La page /planning du site (créneaux, interrupteur du verrouillage, emploi du temps).</summary>
    Planning,
    /// <summary>Les paramètres de l'app (adresse du serveur, jeton).</summary>
    Settings,
    /// <summary>Réactiver le démarrage avec Windows (le clic le fait directement).</summary>
    Autostart
}

/// <summary>Le blocage n'est pas configuré : la phrase à montrer et où le corriger. <see cref="Key"/> nomme le problème sans rien de
/// variable (ni âge ni heure) : c'est elle, pas la phrase, qui évite de re-notifier.</summary>
public sealed record LockSetupProblem(string Key, string Message, LockSetupFix Fix);

/// <summary>
/// « Blocage pas configuré » : y a-t-il une raison DURABLE pour que le PC ne se verrouille jamais pendant une session ? Pur, testé ;
/// l'app en fait une notification (voir SessionRunner.CheckLockSetup). Une pause (« aujourd'hui », « jusqu'au… ») n'en est pas une :
/// elle a une fin et l'élève l'a voulue — le menu l'affiche déjà.
/// </summary>
public static class LockSetupCheck
{
    public const string Title = "Blocage inactif";

    /// <param name="planFetchFailed">Le dernier essai de lecture du planning a échoué (serveur injoignable, jeton refusé).</param>
    /// <param name="autostartOff">Nemo ne démarre pas avec Windows : après un redémarrage, rien ne verrouillera.</param>
    public static LockSetupProblem? Problem(Plan? plan, DateTimeOffset planObtainedAt, DateTimeOffset now, SchedulerOptions options, bool planFetchFailed, bool autostartOff)
    {
        if (plan is null)
            return planFetchFailed
                ? new("never-read", "Planning illisible. Vérifie l'adresse et le jeton.", LockSetupFix.Settings)
                : null; // premier chargement en cours : rien à dire encore
        if (autostartOff)
            return new("autostart", "Nemo ne démarre pas avec Windows. Clique pour réactiver.", LockSetupFix.Autostart);
        if (!options.LockEnabled)
            return new("disabled", "Verrouillage désactivé sur ta page Planning.", LockSetupFix.Planning);
        if (options.IsPaused(now)) return null;
        if (!plan.Reliable)
            return new("unreliable:" + plan.ReliableReason,
                plan.ReliableReason == "no-timetable" ? "Aucun emploi du temps connu." : "Emploi du temps pas à jour.", LockSetupFix.Planning);
        if (now - planObtainedAt > options.MaxPlanAge)
            return new("stale", "Planning pas à jour : serveur injoignable.", LockSetupFix.Settings);
        if (!plan.AllSessions.Any(s => s.EndsAt > now))
            return new("no-session", "Aucune séance prévue.", LockSetupFix.Planning);
        return null;
    }

    /// <summary>Un même problème (même <see cref="LockSetupProblem.Key"/>) est rappelé au plus une fois par jour, redémarrages compris.</summary>
    public static readonly TimeSpan RepeatEvery = TimeSpan.FromHours(24);

    /// <param name="lastAt">Dernier rappel de CE problème (voir <c>StateStore.SetupNoticeAt</c>).</param>
    public static bool ShouldNotify(LockSetupProblem? problem, DateTimeOffset? lastAt, DateTimeOffset now) =>
        problem is not null && (lastAt is null || now - lastAt.Value >= RepeatEvery);
}
