using System.Globalization;
using NemoPc.Core.Models;

namespace NemoPc.Core.Remote;

/// <summary>Ce que fait ce PC à l'instant T, tel que le serveur l'affiche (« PC connecté ») et tel que la décision
/// d'une demande de démarrage le prend en compte.</summary>
public enum PcState
{
    /// <summary>Rien en cours : une demande de démarrage peut être acceptée.</summary>
    Idle,
    /// <summary>Un verrou est en train de démarrer (avant que la fenêtre plein écran soit là).</summary>
    Starting,
    /// <summary>Verrou plein écran actif.</summary>
    Locked,
    /// <summary>Une fenêtre de révision libre (sans verrou) est ouverte.</summary>
    Free
}

public static class PcStateExtensions
{
    /// <summary>Le mot envoyé à POST /api/pc/sync : <c>idle</c>, <c>starting</c>, <c>locked</c> ou <c>free</c>.</summary>
    public static string ToWire(this PcState state) => state switch
    {
        PcState.Idle => "idle",
        PcState.Starting => "starting",
        PcState.Locked => "locked",
        PcState.Free => "free",
        _ => throw new ArgumentOutOfRangeException(nameof(state))
    };
}

/// <summary>Les mots de POST /api/pc/ack (contrat de nemo-https).</summary>
public static class RemoteAck
{
    public const string Started = "started";
    public const string Refused = "refused";

    /// <summary>Refus : le PC est déjà verrouillé, en démarrage, ou dans une session libre.</summary>
    public const string Busy = "busy";
    /// <summary>Refus : le démarrage a échoué (WebView2, serveur… — le détail est joint).</summary>
    public const string Error = "error";
}

public enum RemoteStartKind
{
    /// <summary>Refuser (voir <see cref="RemoteStartDecision.Reason"/>).</summary>
    Refuse,
    /// <summary>Démarrer une session avec verrou plein écran.</summary>
    StartLocked,
    /// <summary>Démarrer une session libre (fenêtre ordinaire, sans verrou).</summary>
    StartFree
}

/// <summary>La décision prise pour une demande : quoi faire, pour combien de minutes (déjà bornées) et sur quelle
/// matière (déjà nettoyée).</summary>
public sealed record RemoteStartDecision(RemoteStartKind Kind, int Minutes = 0, string? Subject = null, string? Reason = null)
{
    public static RemoteStartDecision Refuse(string reason) => new(RemoteStartKind.Refuse, Reason: reason);
}

/// <summary>
/// La règle d'acceptation d'une demande « Commencer sur le PC » (sans aucune interface : testable seule).
/// Une demande explicite de l'utilisateur ignore la pause et l'interrupteur du planificateur AUTOMATIQUE
/// (<c>SchedulerOptions.LockEnabled/PausedUntil</c>) : c'est lui qui choisit « avec verrou » ou « sans verrou » sur la
/// page. Un verrou exige le consentement local explicite ; sans lui la séance démarre sans verrou. Un PC occupé est refusé.
/// </summary>
public static class RemoteStartPolicy
{
    public const int MinMinutes = 5;
    public const int MaxMinutes = Scheduling.SessionDuration.MaxMinutes;

    /// <summary>Longueur maximale de la matière : elle finit dans un prompt, une matière n'a pas besoin de plus.</summary>
    public const int MaxSubjectLength = 80;

    /// <summary>
    /// L'état du PC, du plus « occupé » au moins : verrou actif, démarrage en cours (verrou qui se prépare, ou une
    /// fenêtre de choix « reprendre ? » ouverte), session libre ouverte, sinon libre.
    /// </summary>
    public static PcState StateOf(bool locked, bool starting, bool freeWindowOpen) =>
        locked ? PcState.Locked : starting ? PcState.Starting : freeWindowOpen ? PcState.Free : PcState.Idle;

    public static RemoteStartDecision Decide(PcState state, RemoteStartRequest request, bool localLockOptIn = false)
    {
        if (state != PcState.Idle) return RemoteStartDecision.Refuse(RemoteAck.Busy);
        // Verrou demandé mais éteint sur ce PC : la séance part quand même, sans verrou.
        return new RemoteStartDecision(
            request.Lock && localLockOptIn ? RemoteStartKind.StartLocked : RemoteStartKind.StartFree,
            ClampMinutes(request.Minutes),
            NormalizeSubject(request.Subject));
    }

    /// <summary>Le PC borne localement à 5..30, même si le serveur accepte davantage.</summary>
    public static int ClampMinutes(int minutes) => Math.Clamp(minutes, MinMinutes, MaxMinutes);

    /// <summary>Matière sur une seule ligne, espaces normalisés, tronquée ; null si vide.</summary>
    public static string? NormalizeSubject(string? subject)
    {
        if (string.IsNullOrWhiteSpace(subject)) return null;
        var oneLine = string.Join(' ', subject.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return oneLine.Length <= MaxSubjectLength ? oneLine : oneLine[..MaxSubjectLength].TrimEnd();
    }

    /// <summary>
    /// La session « à la demande » qui porte le verrou : un identifiant <c>now-…</c> qui ne collisionne jamais avec
    /// ceux du planning (<c>date+heure</c>), des bornes locales de <paramref name="now"/> à <paramref name="now"/> +
    /// durée. Elle n'apparaît pas dans le planning ; comme les autres, elle est marquée traitée à sa fin.
    /// </summary>
    public static PlanSession BuildSession(RemoteStartRequest request, DateTimeOffset now)
    {
        var minutes = ClampMinutes(request.Minutes);
        var start = now.ToLocalTime();
        var end = start.AddMinutes(minutes);
        var suffix = request.Id.Length >= 8 ? request.Id[..8] : request.Id.Length > 0 ? request.Id : Guid.NewGuid().ToString("N")[..8];
        var invariant = CultureInfo.InvariantCulture;
        return new PlanSession
        {
            Id = "now-" + suffix,
            Date = start.ToString("yyyy-MM-dd", invariant),
            Start = start.ToString("HH:mm", invariant),
            End = end.ToString("HH:mm", invariant),
            Minutes = minutes,
            StartsAt = now,
            EndsAt = now.AddMinutes(minutes)
        };
    }
}
