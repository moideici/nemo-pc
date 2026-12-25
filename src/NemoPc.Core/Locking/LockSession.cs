using NemoPc.Core.Models;

namespace NemoPc.Core.Locking;

public enum LockEnd { None, Completed, SlotEnded, Failed, AuthorityLost }

/// <summary>
/// La machine d'état d'UN verrouillage (sans aucune interface : testable seule).
/// Deux façons d'en sortir : la séance est finie ET confirmée par le serveur (règle <see cref="ReleaseRule"/> : tout de suite dans les
/// 30 dernières minutes, sinon 5 min après), ou l'heure de fin du créneau est atteinte — plafond DUR (garde-fou anti-enfermement) :
/// le verrou ne dépasse jamais l'heure de fin. La page ne libère jamais rien par elle-même : ses annonces (<see cref="OnPageFinished"/>)
/// déclenchent seulement une vérification du serveur (contrat : nemo-https docs/verrou-fin-confirmee.md). Une coupure réseau ne libère
/// plus le PC (rapport M12) : seule une page impossible à AFFICHER (WebView2 en panne, <see cref="Abort"/>) le fait.
/// Le temps est celui d'une <see cref="LockClock"/> (monotone) : changer l'heure de Windows ne raccourcit pas le verrou.
/// </summary>
public sealed class LockSession
{
    /// <summary>Plafond absolu local, même si le serveur annonce un créneau ou un plafond plus long.</summary>
    public static readonly TimeSpan MaxDuration = Scheduling.SessionDuration.Maximum;

    /// <summary>Ancienne règle (libération seulement dans les 30 dernières minutes) : désormais la fenêtre de <see cref="ReleaseRule"/>.</summary>
    public static TimeSpan EarlyReleaseWindow => ReleaseRule.Window;

    /// <param name="maxDuration">Plafond effectif pour CETTE session (repli sur <see cref="MaxDuration"/> si absent) —
    /// jamais plus de 30 minutes même si le serveur demande davantage.</param>
    public LockSession(PlanSession session, DateTimeOffset startedAt, TimeSpan? maxDuration = null)
    {
        Session = session;
        StartedAt = startedAt;
        var limit = maxDuration is { } requested && requested < MaxDuration ? requested : MaxDuration;
        EndsAt = Min(session.EndsAt, startedAt + (limit < TimeSpan.Zero ? TimeSpan.Zero : limit));
    }

    private DateTimeOffset? _finishedAt;
    private DateTimeOffset? _pageFinishedAt;
    private bool _refused;

    public PlanSession Session { get; }
    public DateTimeOffset StartedAt { get; }
    public DateTimeOffset EndsAt { get; private set; }

    /// <summary>L'échéance du serveur ne peut que raccourcir le verrou, y compris après une reprise.</summary>
    public bool ApplyLease(DateTimeOffset? until, DateTimeOffset now)
    {
        if (until is null || until <= now || EndsAt <= now) return false;
        EndsAt = Min(EndsAt, until.Value);
        return true;
    }

    public LockEnd Ended { get; private set; } = LockEnd.None;

    /// <summary>Fin CONFIRMÉE par le serveur (heure locale de la fin), ou null.</summary>
    public DateTimeOffset? FinishedAt => _finishedAt;

    /// <summary>Fin confirmée, sortie pas encore atteinte (délai de 5 min en cours).</summary>
    public bool WaitingRelease => Ended == LockEnd.None && _finishedAt is not null;

    /// <summary>La page dit la séance finie ici, le serveur ne l'a pas (encore) confirmée : le verrou tient.</summary>
    public bool AwaitingConfirmation => Ended == LockEnd.None && _pageFinishedAt is not null && _finishedAt is null && !_refused;

    /// <summary>Le serveur a dit NON à la dernière fin annoncée (séance arrêtée, trop rapide, réponses manquantes, pas celle de ce verrou) :
    /// plus d'« en attente » (essai réel du 16/11/2026 : la phrase « confirmation du serveur en attente… » restait jusqu'à la fin du créneau,
    /// et « Retour » la ré-affichait par-dessus l'avis de refus) ; le verrou tient jusqu'à l'heure de fin. Une nouvelle fin annoncée repart à zéro.</summary>
    public bool Refused => Ended == LockEnd.None && _refused && _finishedAt is null;

    /// <summary>La séance a été finie SUR CE PC (annonce de la page) : à la fin du créneau, elle compte comme faite (rapport M4).</summary>
    public bool FinishedHere => _pageFinishedAt is not null;

    /// <summary>Confirmée par un AUTRE appareil (créneau partagé) : pas de page de résultats ici.</summary>
    public bool FinishedElsewhere { get; private set; }

    /// <summary>Nombre de fois où l'élève a arrêté une série AVANT la fin (le PC reste verrouillé).</summary>
    public int EarlyStops { get; private set; }

    /// <summary>Vrai quand la page a confirmé que TOUT le parcours affiché est en mémoire (service worker).</summary>
    public bool OfflineReady { get; set; }

    /// <summary>L'heure de sortie selon la règle commune.</summary>
    public DateTimeOffset ReleaseAt => ReleaseRule.ReleaseAt(EndsAt, _finishedAt);

    public TimeSpan Remaining(DateTimeOffset now) => now >= EndsAt ? TimeSpan.Zero : EndsAt - now;

    /// <summary>La phrase de sortie à afficher (mêmes mots que la page et Android).</summary>
    public string ExitLabel(DateTimeOffset now) => ReleaseRule.Label(now, EndsAt, _finishedAt, AwaitingConfirmation);

    /// <summary>À appeler régulièrement : l'heure de fin déverrouille toujours ; une fin confirmée, à son heure de sortie.
    /// À la fin du créneau, une séance finie sur ce PC compte comme faite (<see cref="LockEnd.Completed"/>), sauf si le serveur l'a refusée.</summary>
    public LockEnd Tick(DateTimeOffset now)
    {
        if (Ended != LockEnd.None) return Ended;
        if (now >= EndsAt) Ended = _finishedAt is not null || (_pageFinishedAt is not null && !_refused) ? LockEnd.Completed : LockEnd.SlotEnded;
        else if (_finishedAt is not null && now >= ReleaseAt) Ended = LockEnd.Completed;
        return Ended;
    }

    /// <summary>
    /// La page annonce une fin (résultat posté ou enregistré localement). <paramref name="completed"/> == false (« Terminer maintenant »,
    /// « Arrêter ici ») : rien ne change, on reste verrouillé. Sinon (true, ou null d'une vieille page) : la fin est notée, mais rien
    /// n'est libéré tant que le serveur ne l'a pas confirmée (<see cref="OnServerConfirmed"/>). Renvoie vrai s'il faut demander au serveur.
    /// </summary>
    public bool OnPageFinished(bool? completed, DateTimeOffset now)
    {
        if (Ended != LockEnd.None) return false;
        if (completed == false) { EarlyStops++; return false; }
        _pageFinishedAt ??= now;
        _refused = false; // une nouvelle fin (autre série) : nouvelle vérification
        return true;
    }

    /// <summary>Le serveur refuse la fin annoncée (voir <see cref="Refused"/>) : le verrou tient jusqu'à l'heure de fin, qui ne compte pas
    /// alors comme une séance faite (pas de « bravo », pas de « fait partout »).</summary>
    public void OnServerRefused()
    {
        if (Ended == LockEnd.None && _finishedAt is null && _pageFinishedAt is not null) _refused = true;
    }

    /// <summary>Une AUTRE séance s'ouvre (« Autre série ») : le refus de la précédente ne la concerne pas.</summary>
    public void OnAnotherExercise()
    {
        if (!Refused) return;
        _refused = false;
        _pageFinishedAt = null;
    }

    /// <summary>Le serveur confirme la fin à <paramref name="finishedAt"/> (heure locale, voir SessionStatusPolicy.FinishedAt).</summary>
    public LockEnd OnServerConfirmed(DateTimeOffset finishedAt, DateTimeOffset now)
    {
        if (Ended != LockEnd.None) return Ended;
        var at = finishedAt > now ? now : finishedAt;
        _finishedAt = _finishedAt is { } prev && prev <= at ? prev : at;
        return Tick(now);
    }

    /// <summary>La séance a été faite (et CONFIRMÉE par le serveur) sur un AUTRE appareil : même règle que sur ce PC.</summary>
    public LockEnd ReleaseFromElsewhere(DateTimeOffset finishedAt, DateTimeOffset now)
    {
        if (Ended != LockEnd.None) return Ended;
        if (_finishedAt is null) FinishedElsewhere = true;
        return OnServerConfirmed(finishedAt, now);
    }

    /// <summary>Une page injoignable ne libère plus jamais le PC (rapport M12) : on réessaie, l'heure de fin libère de toute façon.</summary>
    public bool ShouldAbortOnUnreachable(DateTimeOffset now) => false;

    /// <summary>La page d'exercice s'est de nouveau chargée (sans effet : gardé pour l'appelant).</summary>
    public void OnPageReachable() { }

    /// <summary>Le consentement ou le contact avec le serveur est perdu : libérer sans marquer la séance finie.</summary>
    public LockEnd ReleaseAuthority()
    {
        if (Ended == LockEnd.None) Ended = LockEnd.AuthorityLost;
        return Ended;
    }

    /// <summary>La page de révision ne PEUT PAS s'afficher (WebView2 en panne) : on libère le PC — jamais un écran noir verrouillé.</summary>
    public LockEnd Abort()
    {
        if (Ended == LockEnd.None) Ended = LockEnd.Failed;
        return Ended;
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a <= b ? a : b;
}
