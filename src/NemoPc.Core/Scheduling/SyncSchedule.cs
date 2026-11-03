using NemoPc.Core.Models;

namespace NemoPc.Core.Scheduling;

/// <summary>
/// À quelle cadence le PC se signale au serveur (POST /api/pc/sync) : vite (10 s) quand une séance est en cours ou approche (une demande « Commencer sur le PC » doit
/// partir sans attendre), tranquillement (30 s) le reste du temps. Le serveur compte le PC en ligne pendant 40 s (PC_ONLINE_MS dans nemo-https) : 30 s est le
/// maximum qui reste en dessous de ce seuil, il ne faut JAMAIS le dépasser. Pure : aucune I/O.
/// </summary>
public static class SyncSchedule
{
    public static readonly TimeSpan Fast = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan Slow = TimeSpan.FromSeconds(30);
    /// <summary>« À moins de 30 minutes » : au-delà, le planning n'a rien d'imminent.</summary>
    public static readonly TimeSpan Soon = TimeSpan.FromMinutes(30);

    public static TimeSpan Next(DateTimeOffset now, bool sessionRunning, IEnumerable<PlanSession> sessions) =>
        sessionRunning || sessions.Any(s => s.EndsAt > now && s.StartsAt - now <= Soon) ? Fast : Slow;
}
