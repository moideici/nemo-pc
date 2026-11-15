namespace NemoPc.Core;

/// <summary>
/// Cadence du fond en caractères natif (CharField : accueil et fenêtres de couverture du verrou, une par écran, parfois des heures).
/// Revue perf du 15/11/2026 : 7 images par seconde en continu, même sur batterie. Désormais :
/// <list type="bullet">
/// <item>repos : 4 images par seconde (le motif est lent : vagues de 9 à 15 s, glyphes changés toutes les 1,7 s) ;</item>
/// <item>vague de réponse (<c>Pulse</c>, 1,6 s) : 7 images par seconde, comme avant, pour qu'elle reste fluide ;</item>
/// <item>sur batterie : fond FIGÉ (une seule image) hors vague ; la vague anime encore, puis tout s'arrête ;</item>
/// <item>animations réduites (<c>Motion.Enabled</c> faux) : figé, comme avant.</item>
/// </list>
/// Pure : aucune I/O.
/// </summary>
public static class CharFieldCadence
{
    public static readonly TimeSpan Idle = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan Pulse = TimeSpan.FromMilliseconds(140);
    public static readonly TimeSpan PulseLength = TimeSpan.FromSeconds(1.6);

    /// <summary>Délai avant la prochaine image, ou null : rien ne bouge, le minuteur s'arrête (l'image affichée reste).</summary>
    public static TimeSpan? Next(bool motionEnabled, bool onBattery, bool pulsing)
    {
        if (!motionEnabled) return null;
        if (pulsing) return Pulse;
        return onBattery ? null : Idle;
    }
}
