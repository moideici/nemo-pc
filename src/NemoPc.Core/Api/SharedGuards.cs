using NemoPc.Core.Storage;

namespace NemoPc.Core.Api;

public sealed record LeaseHolder(string Device, string DeviceId);
/// <summary><c>Done</c> + <c>Confirmed</c> : la session de ce créneau est déjà faite sur un appareil du profil ET sa fin est vérifiée par le serveur
/// (voir <see cref="SlotPolicy"/>) — pas de verrou. Un <c>Done</c> sans <c>Confirmed</c> (fin seulement annoncée) ne compte pas : on verrouille.</summary>
public sealed record LeaseResponse(bool? Granted, LeaseHolder? Holder, DateTimeOffset? Until, bool? Done = null, bool? Confirmed = null, bool? Expired = null);
public sealed record ReleaseResponse(bool Released);
public sealed record HeartbeatResponse(bool Ok);
public sealed record EmergencyStatus(int UsedToday, int Max, int Minutes, int Remaining);
public sealed record EmergencyUseResponse(bool? Allowed, int UsedToday, int Remaining, DateTimeOffset? Until);

public enum LeaseOutcome
{
    /// <summary>Le bail est à nous : on verrouille.</summary>
    Granted,
    /// <summary>Un autre appareil détient déjà le verrou : on NE verrouille PAS.</summary>
    Denied,
    /// <summary>Serveur injoignable ou réponse inexploitable : pas de verrou.</summary>
    Fallback
}

public sealed record LeaseResult(LeaseOutcome Outcome, string? HolderDevice = null, string? Detail = null, bool Done = false,
    DateTimeOffset? Until = null, bool Expired = false, bool Acquired = false)
{
    public bool ShouldLock => Outcome == LeaseOutcome.Granted && Until is not null;

    public string DeniedMessage => Outcome == LeaseOutcome.Fallback ? "Bail du verrou indisponible : la séance reste accessible sans verrou"
        : Expired ? "Le temps du verrou est écoulé"
        : Done ? "Ta séance de ce créneau est déjà faite : pas de verrou"
        : HolderDevice == "phone" ? "Le verrou est déjà actif sur le téléphone"
        : HolderDevice == "pc" ? "Le verrou est déjà actif sur le PC" : "Le serveur a refusé le verrou";
}

/// <summary>
/// Verrou partagé : seul un bail explicitement accordé avec échéance permet de verrouiller.
/// Tout refus, délai ou réponse inexploitable interdit le verrou.
/// </summary>
public static class LockLease
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);

    public static async Task<LeaseResult> AcquireAsync(NemoApiClient api, string sessionId, string deviceId, DateTimeOffset endsAt, TimeSpan? timeout = null, bool manual = false)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeout ?? Timeout);
            var response = await api.RequestLeaseAsync(sessionId, deviceId, endsAt, cts.Token, manual).ConfigureAwait(false);
            if (response.Granted is null) return new LeaseResult(LeaseOutcome.Fallback, Detail: "réponse sans « granted »");
            if (response.Granted == true)
                return response.Until is { } until
                    ? new LeaseResult(LeaseOutcome.Granted, Until: until, Acquired: true)
                    : new LeaseResult(LeaseOutcome.Fallback, Detail: "bail sans échéance", Acquired: true);
            return new LeaseResult(LeaseOutcome.Denied, response.Holder?.Device,
                Done: response.Done == true && response.Confirmed == true, Expired: response.Expired == true);
        }
        catch (Exception ex) when (ex is NemoApiException or OperationCanceledException or HttpRequestException)
        {
            return new LeaseResult(LeaseOutcome.Fallback, Detail: ex is NemoApiException { Status: > 0 } api2 ? $"HTTP {api2.Status}" : ex.Message);
        }
    }

    /// <summary>Libère le bail (fin normale, sortie, abandon). Jamais bloquant ni bruyant : faux si ça n'a pas pu être confirmé
    /// (le bail expire de toute façon à son heure de fin).</summary>
    public static async Task<bool> ReleaseAsync(NemoApiClient api, string sessionId, string deviceId, TimeSpan? timeout = null)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeout ?? Timeout);
            return (await api.ReleaseLeaseAsync(sessionId, deviceId, cts.Token).ConfigureAwait(false)).Released;
        }
        catch (Exception ex) when (ex is NemoApiException or OperationCanceledException or HttpRequestException)
        {
            return false;
        }
    }
}

public enum EmergencyKind
{
    /// <summary>Accordée (serveur) : <see cref="EmergencyOutcome.Minutes"/> minutes.</summary>
    Granted,
    /// <summary>Refusée par le serveur : déjà utilisées sur les appareils du profil.</summary>
    Denied,
    /// <summary>Serveur indisponible : accordée d'après le compteur LOCAL.</summary>
    GrantedLocal,
    /// <summary>Serveur indisponible ET compteur local épuisé.</summary>
    DeniedLocal
}

public sealed record EmergencyOutcome(EmergencyKind Kind, int Minutes, int? Remaining)
{
    public bool Allowed => Kind is EmergencyKind.Granted or EmergencyKind.GrantedLocal;

    public const string DeniedMessage = "Tu as déjà utilisé tes 2 sorties d'urgence aujourd'hui sur tes appareils";
}

/// <summary>Sorties d'urgence PAR PROFIL (POST /api/emergency/use, GET /api/emergency) avec le compteur local en repli.</summary>
public static class EmergencyExits
{
    public const int DefaultMinutes = 5;

    public static async Task<EmergencyOutcome> UseAsync(NemoApiClient api, StateStore local, string deviceId, string? sessionId,
        DateTimeOffset now, TimeSpan? timeout = null)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeout ?? LockLease.Timeout);
            var response = await api.UseEmergencyAsync(deviceId, sessionId, cts.Token).ConfigureAwait(false);
            if (response.Allowed is null) throw new NemoApiException(200, "réponse sans « allowed »");
            if (response.Allowed == false) return new EmergencyOutcome(EmergencyKind.Denied, 0, response.Remaining);
            local.RecordFocusBypass(now); // le compteur local suit : il servira de repli si le serveur tombe ensuite
            return new EmergencyOutcome(EmergencyKind.Granted, DefaultMinutes, response.Remaining);
        }
        catch (Exception ex) when (ex is NemoApiException or OperationCanceledException or HttpRequestException)
        {
            // Jamais piégé : serveur injoignable / route absente => compteur local.
            return local.TryUseFocusBypass(now)
                ? new EmergencyOutcome(EmergencyKind.GrantedLocal, DefaultMinutes, local.FocusBypassRemaining(now))
                : new EmergencyOutcome(EmergencyKind.DeniedLocal, 0, 0);
        }
    }

    /// <summary>Le restant à afficher : serveur si joignable, sinon compteur local.</summary>
    public static async Task<int> RemainingAsync(NemoApiClient api, StateStore local, DateTimeOffset now, TimeSpan? timeout = null)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeout ?? LockLease.Timeout);
            return (await api.GetEmergencyAsync(cts.Token).ConfigureAwait(false)).Remaining;
        }
        catch (Exception ex) when (ex is NemoApiException or OperationCanceledException or HttpRequestException)
        {
            return local.FocusBypassRemaining(now);
        }
    }
}

/// <summary>
/// Signe de vie de l'appareil pendant un verrou (revue sécurité tour 3, M5) : <c>POST /api/lock/heartbeat {sessionId, deviceId, device:"pc"}</c>
/// toutes les <see cref="Interval"/> tant que le verrou tient. Un refus libère le PC tout de suite ; une panne, après <see cref="Retries"/> nouveaux essais ;
/// ce signe de vie ne renouvelle jamais le bail.
/// </summary>
public static class LockHeartbeat
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    /// <summary>Nouveaux essais avant de libérer quand le serveur ne répond pas (micro-coupure, sortie de veille).</summary>
    public const int Retries = 2;
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    /// <summary>Un envoi ; vrai si le serveur l'a accepté.</summary>
    public static async Task<bool> SendAsync(NemoApiClient api, string sessionId, string deviceId) =>
        await TrySendAsync(api, sessionId, deviceId).ConfigureAwait(false) == true;

    /// <summary>Vrai : accepté. Faux : refus explicite. Null : pas de réponse exploitable.</summary>
    private static async Task<bool?> TrySendAsync(NemoApiClient api, string sessionId, string deviceId)
    {
        try
        {
            using var cts = new CancellationTokenSource(LockLease.Timeout);
            return (await api.LockHeartbeatAsync(sessionId, deviceId, cts.Token).ConfigureAwait(false)).Ok;
        }
        catch (NemoApiException ex) when (ex.Status is 401 or 403)
        {
            return false;
        }
        catch (Exception ex) when (ex is NemoApiException or OperationCanceledException or HttpRequestException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>Après un premier signe de vie validé par l'appelant, vérifie périodiquement ; faux sur un refus, ou quand les nouveaux essais échouent aussi.</summary>
    public static async Task<bool> RunAsync(NemoApiClient api, string sessionId, string deviceId, CancellationToken ct, TimeSpan? interval = null,
        TimeSpan? retryDelay = null)
    {
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(failures > 0 ? retryDelay ?? RetryDelay : interval ?? Interval, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return true; }
            if (ct.IsCancellationRequested) return true;
            var ok = await TrySendAsync(api, sessionId, deviceId).ConfigureAwait(false);
            if (ok == true) failures = 0;
            else if (ok == false || ++failures > Retries) return false;
        }
        return true;
    }
}
