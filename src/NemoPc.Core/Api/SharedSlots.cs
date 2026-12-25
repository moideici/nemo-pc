namespace NemoPc.Core.Api;

/// <summary>Qui génère la session du créneau, côté serveur (voir nemo-https slotClaim.js).</summary>
public sealed record SlotBuilding(string? Device, bool Mine);

/// <summary>Réponse de /api/slot (claim, get, publish, done) : le rôle de CET appareil et l'état partagé du créneau.</summary>
/// <c>Confirmed</c> / <c>SinceConfirmedMs</c> : la fin est vérifiée par le serveur (séance du profil rattachée au créneau, statut confirmé) —
/// seule une fin confirmée libère un PC verrouillé « depuis ailleurs » ; absent (vieux serveur) = non confirmé.
public sealed record SlotResponse(string? SessionId, string? Role, string? ExerciseUrl, bool Done, string? DoneBy, SlotBuilding? Building,
    bool? Confirmed = null, long? SinceConfirmedMs = null);

/// <summary>Réponse de POST /api/slot/prepare (nemo-https docs/seance-toujours-prete.md) : le serveur écrit lui-même la séance du créneau.</summary>
public sealed record SlotPreparation(string? SessionId, string? State, bool Ready, string? ExerciseUrl, string? Reason, bool? Enabled);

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

    /// <summary>Attente entre deux demandes au serveur pendant qu'il prépare.</summary>
    public static readonly TimeSpan PreparePoll = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Le serveur peut-il écrire la séance de ce créneau ? Si oui, ce PC n'en écrit pas. Non : serveur muet ou ancien, préparation
    /// éteinte, refus (clé IA, quota, plafonds, matière…), ou créneau commencé et le serveur n'a ni séance ni préparation en cours.
    /// </summary>
    public static bool ServerWrites(SlotPreparation? server, bool started)
    {
        if (server is not { Enabled: true }) return false;
        if (server.State is "ready" or "preparing") return true;
        if (started || server.State == "done") return false;
        return server.Reason is null or "wait" or "busy" or "app";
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

    /// <summary>« Prépare ce créneau » : null = serveur absent ou pas encore à jour, l'appelant génère comme avant. Plus patient que les
    /// autres appels : le serveur relit parfois le planning avant de répondre.</summary>
    public static Task<SlotPreparation?> PrepareAsync(NemoApiClient api, string sessionId) => Guarded(ct => api.PrepareSlotAsync(sessionId, ct), PrepareTimeout);
    private static readonly TimeSpan PrepareTimeout = TimeSpan.FromSeconds(15);

    /// <summary>« Faite ailleurs » ne libère que sur une fin CONFIRMÉE par le serveur (jamais sur un simple <c>done</c>).</summary>
    public static bool ConfirmedDone(SlotResponse? slot) => slot is { Done: true, Confirmed: true, SinceConfirmedMs: not null };

    public static async Task ReleaseAsync(NemoApiClient api, string sessionId, string deviceId) =>
        await Guarded<object>(async ct => { await api.ReleaseSlotAsync(sessionId, deviceId, ct).ConfigureAwait(false); return new object(); }).ConfigureAwait(false);

    private static async Task<T?> Guarded<T>(Func<CancellationToken, Task<T>> call, TimeSpan? timeout = null) where T : class
    {
        try
        {
            using var cts = new CancellationTokenSource(timeout ?? LockLease.Timeout);
            return await call(cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NemoApiException or OperationCanceledException or HttpRequestException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
