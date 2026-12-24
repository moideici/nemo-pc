using NemoPc.Core.Storage;

namespace NemoPc.Core.Scheduling;

public enum GateStep
{
    /// <summary>Verrouiller maintenant, sur la séance prête.</summary>
    Lock,
    /// <summary>La séance vient d'arriver : préavis d'une minute.</summary>
    Announce,
    /// <summary>PC libre : on attend (la séance, ou la fin du préavis).</summary>
    Hold,
    /// <summary>Plus assez de temps : le créneau passe sans verrou.</summary>
    GiveUp
}

public enum PrepStep
{
    /// <summary>Le serveur a la séance : la prendre et la garder en cache.</summary>
    TakeServer,
    /// <summary>Encore loin : redemander au serveur plus tard.</summary>
    Defer,
    /// <summary>Toujours rien côté serveur à l'approche du créneau : la générer ici.</summary>
    BuildHere
}

/// <summary>
/// « Bloqué = travail » : le verrou ne démarre que si une séance jouable est là. Sinon le PC reste libre pendant que la séance se prépare ;
/// jamais de génération sous verrou. Décisions pures.
/// </summary>
public static class LockGate
{
    public static readonly TimeSpan Notice = TimeSpan.FromMinutes(1);
    /// <summary>Après une attente, il faut encore ce temps au créneau au moment de bloquer.</summary>
    public static readonly TimeSpan MinAfterWait = TimeSpan.FromMinutes(10);
    /// <summary>Le minuteur du préavis n'est pas à la seconde près.</summary>
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(30);
    /// <summary>Le serveur prépare les séances à l'avance : le PC ne génère la sienne qu'à partir de ce délai avant le créneau.</summary>
    public static readonly TimeSpan OwnBuildLead = TimeSpan.FromHours(3);

    /// <summary>À l'heure du créneau (ou au démarrage, au réveil, sur « Commencer »).</summary>
    public static GateStep AtSlot(bool ready, TimeSpan left) =>
        ready ? GateStep.Lock : left >= MinAfterWait + Notice ? GateStep.Hold : GateStep.GiveUp;

    /// <summary>Pendant l'attente, PC libre.</summary>
    /// <param name="noticeAt">Quand le préavis d'une minute a été donné (null : pas encore).</param>
    public static GateStep Waiting(bool ready, DateTimeOffset? noticeAt, DateTimeOffset now, DateTimeOffset endsAt)
    {
        var left = endsAt - now;
        if (noticeAt is not { } at)
            return left < MinAfterWait + Notice ? GateStep.GiveUp : ready ? GateStep.Announce : GateStep.Hold;
        if (left < MinAfterWait - Slack) return GateStep.GiveUp;
        return ready && now - at >= Notice ? GateStep.Lock : GateStep.Hold;
    }

    /// <summary>
    /// La séance jouable à ouvrir sous verrou, dans l'ordre : reprise, créneau du serveur, préparée d'avance, pas finie, réserve en cache.
    /// Null = aucune : pas de verrou. Les liens doivent déjà être vérifiés par l'appelant.
    /// </summary>
    public static string? Playable(string? resume, string? slot, string? prepared, string? unfinished,
        ReserveExercise? reserve, bool reservePlayed, DateTimeOffset now, TimeSpan reserveMaxAge)
    {
        foreach (var url in new[] { resume, slot, prepared, unfinished })
            if (!string.IsNullOrWhiteSpace(url)) return url;
        return reserve is { Cached: true } && !reservePlayed && now - reserve.CachedAt < reserveMaxAge ? reserve.ExerciseUrl : null;
    }

    /// <summary>Avant le créneau : prendre la séance du serveur, attendre, ou la générer ici.</summary>
    public static PrepStep Preparation(bool serverReady, DateTimeOffset startsAt, DateTimeOffset now) =>
        serverReady ? PrepStep.TakeServer : startsAt - now > OwnBuildLead ? PrepStep.Defer : PrepStep.BuildHere;
}
