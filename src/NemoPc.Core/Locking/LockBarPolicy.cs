namespace NemoPc.Core.Locking;

/// <summary>
/// Ce que la barre native du verrou affiche, selon ce que la page affiche déjà. Le lecteur de séance de nemo-https montre lui-même
/// le temps restant et un bandeau « Verrouillé · libéré à … » dès que l'app lui donne <c>window.NEMO_LOCK</c> (voir
/// <see cref="PageLockContract"/>) : la pastille de compte à rebours native ferait alors double emploi, et la barre se réduit à
/// ce que la page ne sait pas faire (pause, avis, boutons du verrou).
/// </summary>
public static class LockBarPolicy
{
    /// <summary>La pastille « jusqu'à HH:mm · reste mm:ss » n'est montrée que sous verrou, et si la page n'affiche pas déjà le temps restant.</summary>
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
