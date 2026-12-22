namespace NemoPc.Core.Locking;

/// <summary>Ce qui se passe quand une séance finit (décision du 22/12/2026) : le PC se débloque, la page de fin reste affichée telle quelle.
/// Rien ne ferme la fenêtre, rien ne ramène à l'accueil, rien n'ouvre Claude ou ChatGPT tout seul.</summary>
public static class EndOfSessionPolicy
{
    /// <summary>Une page de séance est affichée : elle reste ouverte jusqu'à ce que l'élève la ferme (finie ici, finie sur un autre appareil, créneau terminé).</summary>
    public static bool KeepPage(bool pageShown) => pageShown;

    /// <summary>Fenêtre libre : à la fin du temps, on ne la ferme pas si la séance est déjà finie (bilan à lire).</summary>
    public static bool CloseFreeWindowOnExpiry(bool finished) => !finished;
}
