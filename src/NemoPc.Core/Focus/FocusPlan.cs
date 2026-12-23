namespace NemoPc.Core.Focus;

/// <summary>
/// Le mode concentration actif à un instant donné — port exact de la logique pure de nemo-https
/// (voir focusPlan.js:activeFocusMode) : classe entièrement testable, sans aucun accès système.
/// </summary>
public static class FocusPlan
{
    /// <summary>
    /// Lit <paramref name="now"/> comme une heure « murale » directe (Hour/Minute/DayOfWeek), SANS
    /// conversion de fuseau — l'appelant doit passer <c>DateTimeOffset.Now</c> (déjà local), jamais
    /// <c>UtcNow</c> ; c'est ce qui rend cette méthode testable avec n'importe quel décalage arbitraire
    /// dans les tests (voir FocusPlanTests, même convention que TestData.Now).
    /// </summary>
    /// <returns>"inclusion", "exclusion", ou null si aucun créneau actif.</returns>
    public static string? ActiveMode(IReadOnlyList<FocusZone> zones, DateTimeOffset now)
    {
        var date = now.ToString("yyyy-MM-dd");
        var weekday = IsoWeekday(now.DayOfWeek);
        var minutes = now.Hour * 60 + now.Minute;

        var active = zones.Where(z =>
        {
            var sameDay = z.Date is not null ? z.Date == date : z.Days is not null && z.Days.Contains(weekday);
            if (!sameDay) return false;
            var start = ParseHHMM(z.Start);
            var end = ParseHHMM(z.End);
            return start is not null && end is not null && start <= minutes && minutes < end;
        });

        // Deux creneaux de modes differents qui se chevauchent : inclusion l'emporte (la contrainte
        // la plus stricte — un navigateur deja bloque rend une regle d'exclusion sans objet).
        var hasInclusion = false;
        var hasExclusion = false;
        foreach (var z in active)
        {
            if (z.Mode == "inclusion") hasInclusion = true;
            else if (z.Mode == "exclusion") hasExclusion = true;
        }
        return hasInclusion ? "inclusion" : hasExclusion ? "exclusion" : null;
    }

    /// <summary>Le mode à APPLIQUER : celui déjà annoncé, seulement s'il est encore actif à <paramref name="now"/>. Un mode gardé
    /// pendant un verrou de révision a pu se terminer entre-temps : plus rien n'est fermé ni bloqué en son nom.</summary>
    public static string? StillActive(string? announced, IReadOnlyList<FocusZone> zones, DateTimeOffset now) =>
        announced is not null && ActiveMode(zones, now) == announced ? announced : null;

    private static int IsoWeekday(DayOfWeek day) => day == DayOfWeek.Sunday ? 7 : (int)day;

    private static int? ParseHHMM(string value)
    {
        var parts = value.Split(':');
        return parts.Length == 2 && int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var m) ? h * 60 + m : null;
    }
}
