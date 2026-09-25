using NemoPc.Core.Models;

namespace NemoPc.Core.Locking;

public enum LockEnd { None, Completed, SlotEnded, Failed }

/// <summary>
/// La machine d'état d'UN verrouillage (sans aucune interface : testable seule).
/// Deux façons d'en sortir, celles choisies pour l'app : la session est TERMINÉE, ou l'heure de fin du créneau est
/// atteinte. Aucune autre porte, mais cette dernière est un plafond DUR (garde-fou anti-enfermement) :
/// le verrou ne dépasse jamais l'heure de fin, quoi qu'il arrive dans l'interface. Seule exception : la page de
/// révision est inaccessible (<see cref="Abort"/>) — on ne punit pas l'élève d'une panne du serveur.
/// </summary>
public sealed class LockSession
{
    /// <summary>Plafond absolu par défaut, même si le serveur annonçait un créneau plus long — repli si le
    /// planning (settings.lockMaxDurationMinutes, voir <c>NemoApiClient.GetPlanConfigAsync</c>) est indisponible.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(95);

    /// <param name="maxDuration">Plafond effectif pour CETTE session (repli sur <see cref="MaxDuration"/> si absent) —
    /// jamais plus que la borne de sécurité serveur (voir <c>normalizeSettings</c> côté nemo-https, [30, 180] min).</param>
    public LockSession(PlanSession session, DateTimeOffset startedAt, TimeSpan? maxDuration = null)
    {
        Session = session;
        StartedAt = startedAt;
        EndsAt = Min(session.EndsAt, startedAt + (maxDuration ?? MaxDuration));
    }

    public PlanSession Session { get; }
    public DateTimeOffset StartedAt { get; }
    public DateTimeOffset EndsAt { get; }
    public LockEnd Ended { get; private set; } = LockEnd.None;

    /// <summary>Nombre de fois où l'élève a arrêté une série AVANT la fin (le PC reste verrouillé).</summary>
    public int EarlyStops { get; private set; }

    public TimeSpan Remaining(DateTimeOffset now) => now >= EndsAt ? TimeSpan.Zero : EndsAt - now;

    /// <summary>À appeler régulièrement : l'heure de fin déverrouille toujours.</summary>
    public LockEnd Tick(DateTimeOffset now)
    {
        if (Ended == LockEnd.None && now >= EndsAt) Ended = LockEnd.SlotEnded;
        return Ended;
    }

    /// <summary>
    /// Un résultat vient d'être posté par la page. <paramref name="completed"/> : false = arrêt volontaire avant la fin
    /// (« Terminer maintenant », « Terminer la session ici ») → on reste verrouillé, sinon il suffirait de
    /// cliquer « terminer » pour s'échapper. null/true = la session est finie.
    /// </summary>
    public LockEnd OnResultPosted(bool? completed)
    {
        if (Ended != LockEnd.None) return Ended;
        if (completed == false)
        {
            EarlyStops++;
            return LockEnd.None;
        }
        Ended = LockEnd.Completed;
        return Ended;
    }

    /// <summary>La page de révision est inaccessible (serveur en panne, hors ligne) : on libère le PC.</summary>
    public LockEnd Abort()
    {
        if (Ended == LockEnd.None) Ended = LockEnd.Failed;
        return Ended;
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a <= b ? a : b;
}
