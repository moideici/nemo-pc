using NemoPc.Core.Models;

namespace NemoPc.Core.Scheduling;

/// <summary>
/// Quand proposer la révision du jour (notions dues, voir <c>GET /api/review/today</c>) : UNE fois par jour, et à un
/// moment où l'élève est libre — après son dernier cours + le trajet (le début de la fenêtre du planning) un jour de
/// cours, dès <see cref="FreeDayStart"/> sinon — jamais trop tard le soir, jamais pendant un verrou.
/// Pure : aucune I/O, l'heure est celle de la machine (heure locale), comme le reste du planificateur.
/// </summary>
public static class ReviewNotificationPolicy
{
    public static readonly TimeSpan FreeDayStart = TimeSpan.FromHours(9);
    public static readonly TimeSpan LatestToday = new(21, 30, 0);

    public static bool ShouldNotify(ReviewSummary? summary, Plan? plan, DateTimeOffset now, string? lastNotifiedDay, bool busy)
    {
        if (summary is not { Due: > 0 } || summary.Lists.Count == 0 || busy) return false;
        var local = now.ToLocalTime();
        if (lastNotifiedDay == local.ToString("yyyy-MM-dd")) return false;

        var earliest = FreeDayStart;
        var today = plan?.Days.FirstOrDefault(d => d.Date == local.ToString("yyyy-MM-dd"));
        // Jour de cours : pas avant la fin des cours (+ trajet). En vacances, ni SchoolDay ni la fenêtre ne comptent (les sessions sont celles des vacances) : comme un jour libre.
        if (today is { SchoolDay: true, IsHoliday: false, Window: { } window } && TimeSpan.TryParse(window.Start, out var start))
            earliest = start;

        return local.TimeOfDay >= earliest && local.TimeOfDay <= LatestToday;
    }
}
