using System.Text.Json.Serialization;

namespace NemoPc.Core.Api;

/// <summary>
/// Réponse de <c>GET /api/session/:id/status</c> (nemo-https sessionStatus.js) : la fin de la séance CONFIRMÉE par le serveur, seule à
/// pouvoir avancer la sortie du verrou (contrat : nemo-https docs/verrou-fin-confirmee.md).
/// </summary>
public sealed record SessionStatus(
    [property: JsonPropertyName("contract")] int? Contract,
    [property: JsonPropertyName("exerciseId")] string? ExerciseId,
    [property: JsonPropertyName("confirmed")] bool? Confirmed,
    [property: JsonPropertyName("completed")] bool? Completed,
    [property: JsonPropertyName("finished")] bool? Finished,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("sinceCompletedMs")] long? SinceCompletedMs,
    [property: JsonPropertyName("slot")] string? Slot = null,
    [property: JsonPropertyName("createdAt")] DateTimeOffset? CreatedAt = null);

public static class SessionStatusPolicy
{
    /// <summary>Une séance publiée jusqu'à ce délai AVANT le verrou en fait partie (pré-construction ~5 min avant, personnalisation).</summary>
    public static readonly TimeSpan PrebuildMargin = TimeSpan.FromMinutes(20);

    /// <summary>Raisons définitives : inutile de redemander, le verrou ira à son heure de fin.</summary>
    public static bool Definitive(SessionStatus? s) => s?.Reason is "arretee" or "trop-rapide" or "reponses-manquantes";

    /// <summary>
    /// Ce statut libère-t-il le verrou de <paramref name="lockSessionId"/>, démarré à <paramref name="lockStartedAt"/> ? Contrat v1 et
    /// <c>confirmed == true</c> (jamais un champ absent), pour l'exercice demandé, et une séance DE CE VERROU : rattachée au créneau, ou
    /// publiée pendant le verrou (un lien d'exercice ancien ouvert pendant la construction ne compte pas).
    /// </summary>
    public static bool Releases(SessionStatus? s, string exerciseId, string lockSessionId, DateTimeOffset lockStartedAt)
    {
        if (s is null || s.Contract is not >= 1 || s.Confirmed != true || s.SinceCompletedMs is null) return false;
        if (!string.Equals(s.ExerciseId, exerciseId, StringComparison.Ordinal)) return false;
        if (s.Slot is { Length: > 0 } slot && slot == lockSessionId) return true;
        return s.CreatedAt is { } created && created >= lockStartedAt - PrebuildMargin;
    }

    /// <summary>
    /// La réserve hors ligne ouverte par le verrou n'a ni créneau ni date de publication récente : elle libère si le serveur confirme
    /// une fin faite PENDANT ce verrou (une réserve déjà finie avant ne libère rien).
    /// </summary>
    public static bool ReleasesReserve(SessionStatus? s, string exerciseId, string? reserveId, DateTimeOffset lockStartedAt, DateTimeOffset now) =>
        reserveId is not null && exerciseId == reserveId && s is { Contract: >= 1, Confirmed: true, SinceCompletedMs: not null }
        && s.ExerciseId == exerciseId && FinishedAt(now, s.SinceCompletedMs) >= lockStartedAt;

    /// <summary>Instant de la fin confirmée sur l'horloge locale (jamais dans le futur).</summary>
    public static DateTimeOffset FinishedAt(DateTimeOffset localNow, long? sinceMs) =>
        localNow - TimeSpan.FromMilliseconds(Math.Max(0, sinceMs ?? 0));

    /// <summary>L'identifiant d'exercice (16 hexa) d'une adresse /exercise/&lt;id&gt;, ou null.</summary>
    public static string? ExerciseIdOf(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts[0] is not ("exercise" or "fiche")) return null;
        var id = parts[1];
        return id.Length == 16 && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ? id : null;
    }
}

/// <summary>Appel gardé (4 s, jamais d'exception) : null = serveur injoignable, route absente (vieux serveur), refus — jamais « fini ».</summary>
public static class SessionStatuses
{
    public static async Task<SessionStatus?> GetAsync(NemoApiClient api, string exerciseId)
    {
        try
        {
            using var cts = new CancellationTokenSource(LockLease.Timeout);
            return await api.GetSessionStatusAsync(exerciseId, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NemoApiException or OperationCanceledException or HttpRequestException or System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
