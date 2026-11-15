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
}
