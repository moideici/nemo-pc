namespace NemoPc.Core.Api;

/// <summary>Qui génère la session du créneau, côté serveur (voir nemo-https slotClaim.js).</summary>
public sealed record SlotBuilding(string? Device, bool Mine);

/// <summary>Réponse de /api/slot (claim, get, publish, done) : le rôle de CET appareil et l'état partagé du créneau.</summary>
/// <c>Confirmed</c> / <c>SinceConfirmedMs</c> : la fin est vérifiée par le serveur (séance du profil rattachée au créneau, statut confirmé) —
/// seule une fin confirmée libère un PC verrouillé « depuis ailleurs » ; absent (vieux serveur) = non confirmé.
public sealed record SlotResponse(string? SessionId, string? Role, string? ExerciseUrl, bool Done, string? DoneBy, SlotBuilding? Building,
    bool? Confirmed = null, long? SinceConfirmedMs = null);

public enum SlotActionKind
{
    /// <summary>Générer ici (ce PC est le « builder », ou le serveur ne répond pas : comme avant).</summary>
    Build,
    /// <summary>Un autre appareil génère : attendre son lien.</summary>
    Wait,
    /// <summary>La session du créneau est prête : l'ouvrir / la garder.</summary>
    Open,
    /// <summary>Déjà faite (ici ou ailleurs) ET fin confirmée par le serveur : ne rien générer, ne pas verrouiller.</summary>
    Skip
}

public sealed record SlotAction(SlotActionKind Kind, string? Url = null, string? Device = null, string? DoneBy = null);

/// <summary>
/// Le créneau PARTAGÉ entre tous les appareils du profil (téléphone ET PC) : UN seul génère la session d'un créneau du planning, les
/// autres ouvrent son lien ; faite sur un appareil = faite partout (demande du 25/10/2026 : « quand plusieurs appareils sont connectés,
/// on a plusieurs générations »). Généralise le verrou partagé entre PC (activeLock) au téléphone, et dès la pré-construction.
/// </summary>
public static class SlotPolicy
{
    /// <summary>Le builder re-réclame ce délai (signe de vie : le serveur le détrône après 150 s de silence).</summary>
    public static readonly TimeSpan BeatInterval = TimeSpan.FromSeconds(45);
    /// <summary>Un appareil qui attend le lien d'un autre re-réclame ce délai (promu builder si l'autre a disparu).</summary>
    public static readonly TimeSpan WaitPoll = TimeSpan.FromSeconds(10);
    /// <summary>Au-delà, on n'attend plus l'autre appareil : on génère ici (jamais sans session au créneau).</summary>
    public static readonly TimeSpan WaitMax = TimeSpan.FromMinutes(20);
    /// <summary>Signe de vie du PC qui écrit la séance sous verrou, au plus ce temps : coincé, il laisse ensuite la main à l'autre appareil.</summary>
    public static readonly TimeSpan LockBeatMax = TimeSpan.FromMinutes(6);
    /// <summary>Le PC verrouillé vérifie ce délai si la session de son créneau a été faite ailleurs.</summary>
    public static readonly TimeSpan DoneCheck = TimeSpan.FromSeconds(30);

    public static SlotAction Decide(SlotResponse? state)
    {
        if (state is null) return new SlotAction(SlotActionKind.Build);
        // Revue sécurité tour 3 (C1) : seule une fin CONFIRMÉE par le serveur évite le verrou. Un créneau seulement annoncé « fait »
        // (rôle done sans confirmation) se traite comme un créneau ordinaire : on ouvre son lien s'il en a un, sinon on génère ici.
        if (Slots.ConfirmedDone(state)) return new SlotAction(SlotActionKind.Skip, DoneBy: state.DoneBy);
        if (!string.IsNullOrEmpty(state.ExerciseUrl)) return new SlotAction(SlotActionKind.Open, state.ExerciseUrl);
        if (state.Role == "waiter" && !state.Done) return new SlotAction(SlotActionKind.Wait, Device: state.Building?.Device);
        return new SlotAction(SlotActionKind.Build);
    }

    /// <summary>La règle d'AVANT (rejouée par les tests) : chaque appareil générait la sienne, quoi qu'il arrive ailleurs.</summary>
    public static SlotAction DecideBefore(SlotResponse? _) => new(SlotActionKind.Build);

    /// <summary>
    /// Ce que le PC ouvre sous verrou, après avoir réclamé le créneau : la séance du créneau d'abord (le téléphone, bloqué en même temps,
    /// ouvre la même) ; sinon attendre l'appareil qui l'écrit, sauf si ce PC a déjà la sienne. Un lien demandé explicitement reste.
    /// </summary>
    public static (string? Url, bool Wait) ForLock(SlotResponse? state, string? explicitUrl, string? localUrl, bool building)
    {
        if (explicitUrl is not null) return (explicitUrl, false);
        var action = Decide(state);
        if (action.Kind == SlotActionKind.Open) return (action.Url, false);
        return (localUrl, action.Kind == SlotActionKind.Wait && localUrl is null && !building);
    }

    public static bool WaitedTooLong(DateTimeOffset startedAt, DateTimeOffset now) => now - startedAt >= WaitMax;

    /// <summary>« le téléphone », « un autre PC », « un autre appareil ».</summary>
    public static string DeviceLabel(string? device) => device switch
    {
        "phone" => "le téléphone",
        "pc" => "un autre PC",
        _ => "un autre appareil"
    };
}

/// <summary>
/// Les appels au créneau partagé, gardés comme le bail (<see cref="LockLease"/>) : jamais d'exception, jamais plus de 4 s ; null = serveur
/// absent ou pas encore à jour (404) — l'appelant fait alors comme avant.
/// </summary>
public static class Slots
{
    public static Task<SlotResponse?> ClaimAsync(NemoApiClient api, string sessionId, string deviceId, DateTimeOffset? endsAt = null) => Guarded(ct => api.ClaimSlotAsync(sessionId, deviceId, ct, endsAt));
    public static Task<SlotResponse?> GetAsync(NemoApiClient api, string sessionId, string deviceId) => Guarded(ct => api.GetSlotAsync(sessionId, deviceId, ct));
    public static Task<SlotResponse?> PublishAsync(NemoApiClient api, string sessionId, string deviceId, string exerciseUrl) => Guarded(ct => api.PublishSlotAsync(sessionId, deviceId, exerciseUrl, ct));
    public static Task<SlotResponse?> DoneAsync(NemoApiClient api, string sessionId, string deviceId, string? exerciseId = null) => Guarded(ct => api.DoneSlotAsync(sessionId, deviceId, ct, exerciseId));

    /// <summary>« Faite ailleurs » ne libère que sur une fin CONFIRMÉE par le serveur (jamais sur un simple <c>done</c>).</summary>
    public static bool ConfirmedDone(SlotResponse? slot) => slot is { Done: true, Confirmed: true, SinceConfirmedMs: not null };

    public static async Task ReleaseAsync(NemoApiClient api, string sessionId, string deviceId) =>
        await Guarded<object>(async ct => { await api.ReleaseSlotAsync(sessionId, deviceId, ct).ConfigureAwait(false); return new object(); }).ConfigureAwait(false);

    private static async Task<T?> Guarded<T>(Func<CancellationToken, Task<T>> call) where T : class
    {
        try
        {
            using var cts = new CancellationTokenSource(LockLease.Timeout);
            return await call(cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NemoApiException or OperationCanceledException or HttpRequestException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
