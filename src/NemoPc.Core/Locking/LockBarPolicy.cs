namespace NemoPc.Core.Locking;

/// <summary>
/// Ce que la barre native du verrou affiche, selon ce que la page affiche déjà. Le lecteur de séance de nemo-https montre lui-même
/// le temps restant et un bandeau « Verrouillé · libéré à … » dès que l'app lui donne <c>window.NEMO_LOCK</c> (voir
/// <see cref="PageLockContract"/>) : la pastille de compte à rebours native ferait alors double emploi, et la barre se réduit à
/// ce que la page ne sait pas faire (pause, avis, boutons du verrou).
/// </summary>
public static class LockBarPolicy
{
    /// <summary>
    /// Le texte de la pastille : « Fin à 22:13 · encore 22 min ». Une durée ne s'écrit jamais comme une heure (« reste 22:22 » se lisait
    /// 22 h 22 juste à côté de l'heure de fin) : minutes arrondies au-dessus, secondes seulement sous 2 minutes, heures au-delà d'une heure.
    /// </summary>
    public static string CountdownText(TimeSpan remaining, DateTimeOffset endsAt)
    {
        var end = $"Fin à {endsAt.ToLocalTime():HH:mm}";
        if (remaining <= TimeSpan.Zero) return end;
        if (remaining < TimeSpan.FromMinutes(2))
        {
            var s = (int)Math.Ceiling(remaining.TotalSeconds);
            return s < 60 ? $"{end} · encore {s} s" : $"{end} · encore {s / 60} min {s % 60:00} s";
        }
        var minutes = (int)Math.Ceiling(remaining.TotalMinutes);
        return minutes < 60 ? $"{end} · encore {minutes} min"
            : minutes % 60 == 0 ? $"{end} · encore {minutes / 60} h" : $"{end} · encore {minutes / 60} h {minutes % 60:00}";
    }

    /// <summary>
    /// Le compte à rebours change chaque seconde : il n'est jamais annoncé tout seul (LiveSetting Off), SAUF aux paliers 10 min, 5 min
    /// et 1 min, une fois chacun (WCAG 4.1.3 / 2.2.1 : dire le temps restant sans bavarder). Renvoie la phrase à dire, ou null.
    /// </summary>
    public static string? CountdownAnnouncement(TimeSpan previous, TimeSpan remaining)
    {
        foreach (var minutes in new[] { 10, 5, 1 })
        {
            var mark = TimeSpan.FromMinutes(minutes);
            if (previous > mark && remaining <= mark && remaining > TimeSpan.Zero)
                return minutes == 1 ? "Il reste une minute de séance." : $"Il reste {minutes} minutes de séance.";
        }
        return null;
    }

    /// <summary>La pastille « Fin à HH:mm · encore N min » n'est montrée que sous verrou, et si la page n'affiche pas déjà le temps restant.</summary>
    public static bool ShowCountdown(bool locked, bool pageShowsLock) => locked && !pageShowsLock;

    /// <summary>Le bouton de pause n'existe que pendant un verrou en cours (ni fenêtre libre, ni page de résultats).</summary>
    public static bool ShowPause(bool locked, bool released, bool pauseWired) => locked && !released && pauseWired;

    /// <summary>
    /// Hauteur de la barre native pendant un verrou (demande du 15/11/2026 : en double écran, la moitié de la hauteur de l'écran 1 partait
    /// dans l'habillage, dont ~72 px de barre native « nemo · Session de révision · jusqu'à … · reste … »).
    /// - <see cref="LockBarMode.Full"/> : hors verrou, verrou libéré (résultats), page qui n'a PAS signé le contrat de verrou (elle ne montre
    ///   pas le temps restant : page qui ne charge pas, hors ligne, erreur, construction sur claude.ai, problème sans jauge…), ou un avis
    ///   à lire (connexion perdue, série pas finie, « Nouvelle série ») : barre complète, temps restant compris.
    /// - <see cref="LockBarMode.Compact"/> : la page montre le temps et la sortie ; il ne reste que la pause d'urgence, en petit.
    /// - <see cref="LockBarMode.Hidden"/> : la page montre tout et il n'y a rien d'autre à offrir : pas de barre du tout.
    /// </summary>
    public static LockBarMode Mode(bool locked, bool released, bool pageShowsLock, bool noticeShown, bool pauseShown)
    {
        if (!locked || released || !pageShowsLock || noticeShown) return LockBarMode.Full;
        return pauseShown ? LockBarMode.Compact : LockBarMode.Hidden;
    }
}

public enum LockBarMode
{
    Full,
    Compact,
    Hidden
}
