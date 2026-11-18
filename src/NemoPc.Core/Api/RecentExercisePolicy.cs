using NemoPc.Core.Models;

namespace NemoPc.Core.Api;

/// <summary>
/// Quelles publications comptent pour « la session que je viens de demander ». Le PC date sa demande avec SON horloge, le serveur date les
/// publications avec la sienne : sans conversion, un PC en avance ne voyait jamais la session et un PC en retard prenait une session plus
/// ancienne (un autre créneau, un autre appareil).
/// </summary>
public static class RecentExercisePolicy
{
    /// <summary>Un instant de l'horloge de ce PC, exprimé sur l'horloge du serveur (<paramref name="serverOffset"/> = serveur − PC).</summary>
    public static DateTimeOffset ToServerTime(DateTimeOffset local, TimeSpan serverOffset) => local + serverOffset;

    /// <summary>Les publications faites à partir de <paramref name="serverSince"/> (heure serveur), la plus récente d'abord.</summary>
    public static IReadOnlyList<RecentExercise> PublishedSince(IEnumerable<RecentExercise> recent, DateTimeOffset serverSince) =>
        recent.Where(e => e.CreatedAt >= serverSince).OrderByDescending(e => e.CreatedAt).ToList();
}
