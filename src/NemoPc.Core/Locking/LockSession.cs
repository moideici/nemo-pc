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

    /// <summary>Combien de temps la fin d'une session enregistrée SEULEMENT en local (résultat en file d'envoi dans la
    /// page, pas encore reçu par le serveur) attend sa confirmation avant que le PC soit libéré quand même. Assez pour
    /// un réseau lent ou qui revient à l'instant ; jamais plus : l'élève a fini, on ne le garde pas enfermé pour ça.
    /// Le résultat, lui, reste dans la file de la page et part à sa prochaine ouverture.</summary>
    public static readonly TimeSpan LocalCompletionGrace = TimeSpan.FromSeconds(45);

    /// <summary>Combien de temps une page injoignable est retentée avant de libérer le PC, quand le parcours N'a PAS pu
    /// être pré-chargé (voir <see cref="OfflineReady"/>). Sans pré-chargement, une coupure en pleine session la rend
    /// vraiment irrécupérable : on laisse une vraie chance au réseau de revenir avant de renoncer.</summary>
    public static readonly TimeSpan UnreachableGrace = TimeSpan.FromMinutes(3);

    /// <summary>Libération anticipée : toutes les questions faites, le PC ne se libère que s'il reste au plus ce temps avant
    /// la fin du créneau (règle du propriétaire, 13/11/2026). Au-delà, l'élève enchaîne une nouvelle série et le PC se libère
    /// dès que ce seuil est franchi.</summary>
    public static readonly TimeSpan EarlyReleaseWindow = TimeSpan.FromMinutes(30);

    private DateTimeOffset? _localCompletionAt;
    private DateTimeOffset? _finishedAt;
    private DateTimeOffset? _unreachableSince;

    public PlanSession Session { get; }
    public DateTimeOffset StartedAt { get; }
    public DateTimeOffset EndsAt { get; }
    public LockEnd Ended { get; private set; } = LockEnd.None;

    /// <summary>Vrai quand tout est fait mais qu'il reste plus de <see cref="EarlyReleaseWindow"/> : le PC reste verrouillé.</summary>
    public bool FinishedTooEarly => Ended == LockEnd.None && _finishedAt is not null;

    /// <summary>Nombre de fois où l'élève a arrêté une série AVANT la fin (le PC reste verrouillé).</summary>
    public int EarlyStops { get; private set; }

    /// <summary>Vrai quand la page a confirmé que TOUT le parcours affiché est en mémoire (service worker) : une
    /// coupure réseau ne peut alors plus le casser, et ne libère donc jamais le PC (voir
    /// <see cref="ShouldAbortOnUnreachable"/>). À remettre à faux quand un AUTRE exercice est affiché.</summary>
    public bool OfflineReady { get; set; }

    /// <summary>Heure à laquelle la page a annoncé la fin de session en local, si la confirmation du serveur est attendue.</summary>
    public DateTimeOffset? LocalCompletionAt => Ended == LockEnd.None ? _localCompletionAt : null;

    /// <summary>La session est finie côté élève mais le serveur ne l'a pas encore confirmé (réseau coupé ou lent).</summary>
    public bool AwaitingConfirmation => LocalCompletionAt is not null;

    public TimeSpan Remaining(DateTimeOffset now) => now >= EndsAt ? TimeSpan.Zero : EndsAt - now;

    /// <summary>À appeler régulièrement : l'heure de fin déverrouille toujours — et une fin de session enregistrée en
    /// local libère le PC dès la fin du délai de grâce (<see cref="LocalCompletionGrace"/>) si le serveur ne l'a pas
    /// confirmée entre-temps.</summary>
    public LockEnd Tick(DateTimeOffset now)
    {
        if (Ended == LockEnd.None && now >= EndsAt) Ended = LockEnd.SlotEnded;
        else if (Ended == LockEnd.None && _finishedAt is not null && Remaining(now) <= EarlyReleaseWindow) Ended = LockEnd.Completed;
        else if (Ended == LockEnd.None && _localCompletionAt is { } at && now - at >= LocalCompletionGrace) Ended = LockEnd.Completed;
        return Ended;
    }

    /// <summary>
    /// La page annonce la fin de la session LOCALEMENT — son résultat est enregistré dans sa file d'envoi, mais peut-être
    /// pas encore reçu par le serveur (réseau coupé au dernier écran). Même règle que <see cref="OnResultPosted"/> :
    /// <paramref name="completed"/> == false (arrêt volontaire) ne change RIEN — on reste verrouillé ; sinon on attend
    /// la confirmation du serveur au plus <see cref="LocalCompletionGrace"/>, puis on libère (voir <see cref="Tick"/>).
    /// </summary>
    public void OnLocalResult(bool? completed, DateTimeOffset now)
    {
        if (Ended != LockEnd.None || completed == false) return;
        if (Remaining(now) > EarlyReleaseWindow) { _finishedAt ??= now; return; }
        _localCompletionAt ??= now;
    }

    /// <summary>
    /// La page d'exercice est injoignable après les essais de la fenêtre. Vrai = libérer le PC (<see cref="Abort"/>) ;
    /// faux = continuer d'essayer (l'heure de fin libère de toute façon). Jamais de libération tant que le parcours est
    /// entièrement en mémoire (<see cref="OfflineReady"/>) : la coupure ne doit jamais coûter la session ; sinon, un délai
    /// de grâce (<see cref="UnreachableGrace"/>) avant de renoncer comme avant.
    /// </summary>
    public bool ShouldAbortOnUnreachable(DateTimeOffset now)
    {
        _unreachableSince ??= now;
        if (OfflineReady) return false;
        return now - _unreachableSince.Value >= UnreachableGrace;
    }

    /// <summary>La page s'est de nouveau chargée : le compte à rebours de la grâce repart de zéro à la prochaine coupure.</summary>
    public void OnPageReachable() => _unreachableSince = null;

    /// <summary>
    /// Un résultat vient d'être posté par la page. <paramref name="completed"/> : false = arrêt volontaire avant la fin
    /// (« Terminer maintenant », « Terminer la session ici ») → on reste verrouillé, sinon il suffirait de
    /// cliquer « terminer » pour s'échapper. null/true = la session est finie : libération si au plus 30 minutes restent, sinon le PC reste verrouillé.
    /// </summary>
    public LockEnd OnResultPosted(bool? completed, DateTimeOffset now)
    {
        if (Ended != LockEnd.None) return Ended;
        if (completed == false)
        {
            EarlyStops++;
            return LockEnd.None;
        }
        // Tout est fait, mais il reste plus de 30 min : on ne libère pas (voir EarlyReleaseWindow) ; Tick libère au seuil.
        if (Remaining(now) > EarlyReleaseWindow)
        {
            _finishedAt ??= now;
            return LockEnd.None;
        }
        Ended = LockEnd.Completed;
        return Ended;
    }

    /// <summary>La session a été faite sur un AUTRE appareil (créneau partagé) : même règle que sur ce PC — libération s'il reste au plus
    /// <see cref="EarlyReleaseWindow"/>, sinon le PC reste verrouillé et <see cref="Tick"/> le libère au seuil (tout l'élève est bloqué partout jusque-là).</summary>
    public LockEnd ReleaseFromElsewhere(DateTimeOffset now)
    {
        if (Ended != LockEnd.None) return Ended;
        if (Remaining(now) > EarlyReleaseWindow)
        {
            _finishedAt ??= now;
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
