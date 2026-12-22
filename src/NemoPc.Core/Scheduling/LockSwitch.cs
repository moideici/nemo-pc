namespace NemoPc.Core.Scheduling;

/// <summary>
/// L'interrupteur « Bloquer le PC pendant mes séances » n'a qu'UNE source : le serveur (<c>settings.lockEnabled</c>, le même que sur le site).
/// Le choix local suit ce réglage : avant, deux interrupteurs indépendants (serveur et PC) pouvaient se contredire sans que l'élève le voie.
/// Les autres règles de sécurité (planning fiable, 30 minutes au plus, suspension) ne changent pas.
/// </summary>
public static class LockSwitch
{
    public static SchedulerOptions Follow(SchedulerOptions options, bool serverLockEnabled, DateTimeOffset? pausedUntil) =>
        options with { LockEnabled = serverLockEnabled, LocalLockOptIn = serverLockEnabled, PausedUntil = pausedUntil };

    /// <summary>Vrai si le réglage ici (état local retenu et planificateur) diffère de celui du serveur : il faut alors le suivre.</summary>
    public static bool Differs(SchedulerOptions options, bool storedOptIn, bool serverLockEnabled, DateTimeOffset? pausedUntil) =>
        storedOptIn != serverLockEnabled || options.LockEnabled != serverLockEnabled || options.LocalLockOptIn != serverLockEnabled || options.PausedUntil != pausedUntil;
}
