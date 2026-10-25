using NemoPc.Core.Storage;

namespace NemoPc.Core.Api;

public sealed record LeaseHolder(string Device, string DeviceId);
/// <summary><c>Done</c> : la session de ce créneau est déjà faite sur un appareil du profil (voir <see cref="SlotPolicy"/>) — pas de verrou.</summary>
public sealed record LeaseResponse(bool? Granted, LeaseHolder? Holder, DateTimeOffset? Until, bool? Done = null);
public sealed record ReleaseResponse(bool Released);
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
    public string DeniedMessage => Done ? "Ta session de ce créneau est déjà faite : pas de verrou"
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
            return response.Granted == true
                ? new LeaseResult(LeaseOutcome.Granted)
                : new LeaseResult(LeaseOutcome.Denied, response.Holder?.Device, Done: response.Done == true);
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
