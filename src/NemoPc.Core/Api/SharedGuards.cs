using NemoPc.Core.Storage;

namespace NemoPc.Core.Api;

public sealed record LeaseHolder(string Device, string DeviceId);
/// <summary><c>Done</c> + <c>Confirmed</c> : la session de ce créneau est déjà faite sur un appareil du profil ET sa fin est vérifiée par le serveur
/// (voir <see cref="SlotPolicy"/>) — pas de verrou. Un <c>Done</c> sans <c>Confirmed</c> (fin seulement annoncée) ne compte pas : on verrouille.</summary>
public sealed record LeaseResponse(bool? Granted, LeaseHolder? Holder, DateTimeOffset? Until, bool? Done = null, bool? Confirmed = null);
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
    /// <summary>Serveur injoignable, lent, en erreur ou route absente : on verrouille comme avant (jamais d'enfermement
    /// ni de blocage faute de bail).</summary>
    Fallback
}

public sealed record LeaseResult(LeaseOutcome Outcome, string? HolderDevice = null, string? Detail = null, bool Done = false)
{
    public bool ShouldLock => Outcome != LeaseOutcome.Denied;

    /// <summary>« Le verrou est déjà actif sur le PC / le téléphone » (message à l'élève quand le bail est refusé), ou « déjà faite ».</summary>
    public string DeniedMessage => Done ? "Ta séance de ce créneau est déjà faite : pas de verrou"
        : HolderDevice == "phone" ? "Le verrou est déjà actif sur le téléphone"
        : HolderDevice == "pc" ? "Le verrou est déjà actif sur le PC" : "Le verrou est déjà actif sur un autre appareil";
}

/// <summary>
/// Verrou UNIQUE entre téléphone et PC (POST /api/lock/lease|release). Règle absolue du projet : ne jamais enfermer
/// l'élève — toute panne, tout délai (> <see cref="Timeout"/>), toute erreur ou route inexistante (404/405) laisse
/// l'appareil faire comme avant (il verrouille). Seul un « granted:false » explicite empêche le verrou.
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
            // Seul un « granted:false » EXPLICITE refuse ; une réponse sans le champ (serveur inattendu) = repli.
            if (response.Granted is null) return new LeaseResult(LeaseOutcome.Fallback, Detail: "réponse sans « granted »");
            if (response.Granted == true) return new LeaseResult(LeaseOutcome.Granted);
            // Revue sécurité tour 3 (C1) : « déjà faite » n'empêche le verrou que si la fin est CONFIRMÉE par le serveur. Un créneau annoncé
            // « fait » sans confirmation (POST /api/slot/done de l'élève, vieux serveur) : on verrouille quand même, sans bail.
            if (response.Done == true && response.Confirmed != true)
                return new LeaseResult(LeaseOutcome.Fallback, Detail: "créneau annoncé fait sans confirmation du serveur");
            return new LeaseResult(LeaseOutcome.Denied, response.Holder?.Device, Done: response.Done == true);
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
/// toutes les <see cref="Interval"/> tant que le verrou tient. Le serveur note dans le journal du créneau un silence de plus de 3 min (app tuée,
/// réseau coupé, binaire remplacé) : c'est le seul contrôle que l'élève ne peut pas supprimer de son PC. Sans effet visible : jamais d'exception,
/// jamais plus de <see cref="LockLease.Timeout"/> par envoi, erreurs ignorées (vieux serveur sans la route compris).
/// </summary>
public static class LockHeartbeat
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    /// <summary>Un envoi ; vrai si le serveur l'a accepté.</summary>
    public static async Task<bool> SendAsync(NemoApiClient api, string sessionId, string deviceId)
    {
        try
        {
            using var cts = new CancellationTokenSource(LockLease.Timeout);
            return (await api.LockHeartbeatAsync(sessionId, deviceId, cts.Token).ConfigureAwait(false)).Ok;
        }
        catch (Exception ex) when (ex is NemoApiException or OperationCanceledException or HttpRequestException or System.Text.Json.JsonException)
        {
            return false;
        }
    }

    /// <summary>Envoie tout de suite, puis toutes les <paramref name="interval"/> (60 s par défaut) jusqu'à l'annulation de <paramref name="ct"/>.</summary>
    public static async Task RunAsync(NemoApiClient api, string sessionId, string deviceId, CancellationToken ct, TimeSpan? interval = null)
    {
        while (!ct.IsCancellationRequested)
        {
            await SendAsync(api, sessionId, deviceId).ConfigureAwait(false);
            try { await Task.Delay(interval ?? Interval, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }
}
