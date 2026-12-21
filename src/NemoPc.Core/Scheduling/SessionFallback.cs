using NemoPc.Core.Storage;

namespace NemoPc.Core.Scheduling;

public enum FallbackKind
{
    /// <summary>Le contenu de la séance est connu : on l'ouvre sans verrou.</summary>
    OpenKnown,
    /// <summary>Aucun contenu, mais l'exercice de réserve hors ligne existe et n'est pas trop vieux.</summary>
    OpenReserve,
    /// <summary>Aucun contenu : dire honnêtement que Nemo ne répond pas, avec « Réessayer ».</summary>
    OfferRetry,
    /// <summary>Le temps de la séance est écoulé : rien à ouvrir.</summary>
    Ended
}

public sealed record FallbackPlan(FallbackKind Kind, string? Url = null);

/// <summary>
/// Que faire quand le verrou échoue (page inaccessible, exception avant ou pendant la pose) : la séance s'ouvre tout de suite sans verrou, sur le temps qui reste.
/// Décision pure : contenu connu, sinon réserve hors ligne récente, sinon une proposition honnête de réessayer — jamais une annulation muette.
/// </summary>
public static class SessionFallback
{
    public static FallbackPlan Decide(string? knownUrl, ReserveExercise? reserve, DateTimeOffset now, TimeSpan left, TimeSpan reserveMaxAge)
    {
        if (left <= TimeSpan.Zero) return new FallbackPlan(FallbackKind.Ended);
        if (!string.IsNullOrWhiteSpace(knownUrl)) return new FallbackPlan(FallbackKind.OpenKnown, knownUrl);
        if (reserve is not null && now - reserve.CachedAt < reserveMaxAge) return new FallbackPlan(FallbackKind.OpenReserve, reserve.ExerciseUrl);
        return new FallbackPlan(FallbackKind.OfferRetry);
    }
}
