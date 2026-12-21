using NemoPc.Core.Models;

namespace NemoPc.Core.Scheduling;

/// <summary>Bornes locales des séances, indépendantes des anciennes valeurs du serveur.</summary>
public static class SessionDuration
{
    public const int MaxMinutes = 30;
    public static readonly TimeSpan Maximum = TimeSpan.FromMinutes(MaxMinutes);
    public static int Clamp(int minutes) => Math.Clamp(minutes, 5, MaxMinutes);

    /// <summary>Vue bornée sans modifier le planning ou l'historique enregistrés.</summary>
    public static PlanSession Bounded(PlanSession session)
    {
        var minutes = Clamp(session.Minutes);
        var duration = TimeSpan.FromMinutes(minutes);
        var end = session.EndsAt - session.StartsAt > duration ? session.StartsAt + duration : session.EndsAt;
        return session with { Minutes = minutes, EndsAt = end, End = end.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) };
    }
}
