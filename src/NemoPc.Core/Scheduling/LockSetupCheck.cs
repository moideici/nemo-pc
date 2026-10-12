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

/// <summary>Le blocage n'est pas configuré : la phrase à montrer et où le corriger.</summary>
public sealed record LockSetupProblem(string Message, LockSetupFix Fix);

/// <summary>
/// « Blocage pas configuré » : y a-t-il une raison DURABLE pour que le PC ne se verrouille jamais pendant une session ? Pur, testé ;
/// l'app en fait une notification (voir SessionRunner.CheckLockSetup). Une pause (« aujourd'hui », « jusqu'au… ») n'en est pas une :
/// elle a une fin et l'élève l'a voulue — le menu l'affiche déjà.
/// </summary>
public static class LockSetupCheck
{
    public const string Title = "Blocage pas configuré";

    /// <param name="planFetchFailed">Le dernier essai de lecture du planning a échoué (serveur injoignable, jeton refusé).</param>
    /// <param name="autostartOff">Nemo ne démarre pas avec Windows : après un redémarrage, rien ne verrouillera.</param>
    public static LockSetupProblem? Problem(Plan? plan, DateTimeOffset planObtainedAt, DateTimeOffset now, SchedulerOptions options, bool planFetchFailed, bool autostartOff)
    {
        if (plan is null)
            return planFetchFailed
                ? new("Nemo n'a jamais pu lire ton planning (serveur injoignable ou jeton refusé) : le PC ne se bloquera pas. Vérifie l'adresse et le jeton.", LockSetupFix.Settings)
                : null; // premier chargement en cours : rien à dire encore
        if (autostartOff)
            return new("Nemo ne démarre pas avec Windows : après un redémarrage, le PC ne se bloquera plus. Clique ici pour le réactiver.", LockSetupFix.Autostart);
        if (!options.LockEnabled)
            return new("Le verrouillage est désactivé : le PC ne se bloquera pas pendant tes sessions. Réactive-le sur ta page Planning.", LockSetupFix.Planning);
        if (options.IsPaused(now)) return null;
        if (PlanReliability.Message(plan) is { } unreliable) return new(unreliable, LockSetupFix.Planning);
        var age = now - planObtainedAt;
        if (age > options.MaxPlanAge)
            return new($"Ton planning n'a pas été mis à jour depuis {age.TotalHours:0} h (serveur injoignable) : pas de blocage tant que ce n'est pas rétabli.", LockSetupFix.Settings);
        if (!plan.AllSessions.Any(s => s.EndsAt > now))
            return new("Aucune session de révision prévue ces prochains jours : le PC ne se bloquera pas. Règle tes créneaux sur ta page Planning.", LockSetupFix.Planning);
        return null;
    }

    /// <summary>Re-notifier le même problème au plus une fois par jour ; un problème différent est signalé tout de suite.</summary>
    public static readonly TimeSpan RepeatEvery = TimeSpan.FromHours(24);

    public static bool ShouldNotify(LockSetupProblem? problem, string? lastMessage, DateTimeOffset? lastAt, DateTimeOffset now) =>
        problem is not null && (problem.Message != lastMessage || lastAt is null || now - lastAt.Value >= RepeatEvery);
}
