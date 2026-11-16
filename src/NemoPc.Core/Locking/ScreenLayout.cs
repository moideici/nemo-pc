using NemoPc.Core.Ai;

namespace NemoPc.Core.Locking;

/// <summary>
/// Quel écran porte quoi, pendant un verrou, quand les écrans bougent (branchés, débranchés, écran principal changé).
/// Logique pure : les fenêtres, elles, restent dans l'app. Règles :
/// - la fenêtre principale garde son écran tant qu'il existe ; s'il disparaît, elle passe sur l'écran principal du système
///   (sinon, à défaut, le premier écran) — JAMAIS d'élève devant une couverture sans exercice ;
/// - tout autre écran est couvert, sauf celui de la fenêtre des documents une fois celle-ci vraiment prête
///   (tant qu'elle charge, la couverture reste : l'écran n'est jamais libre un instant).
/// </summary>
public static class ScreenLayout
{
    /// <summary>L'écran de la fenêtre principale après un changement d'écrans ; null seulement s'il n'y a aucun écran.</summary>
    public static string? ResolveMain(IReadOnlyList<ScreenInfo> screens, string? currentMain)
    {
        if (screens.Count == 0) return null;
        if (currentMain is not null && screens.Any(s => s.Name == currentMain)) return currentMain;
        return (screens.FirstOrDefault(s => s.Primary).Name is { Length: > 0 } primary ? primary : screens[0].Name);
    }

    /// <summary>Les écrans à couvrir : tous sauf celui de la fenêtre principale et, si <paramref name="docsLive"/>, celui des documents.</summary>
    public static IReadOnlyList<string> CoverNames(IReadOnlyList<ScreenInfo> screens, string? main, string? docsScreen, bool docsLive) =>
        screens.Where(s => s.Name != main && !(docsLive && docsScreen is not null && s.Name == docsScreen)).Select(s => s.Name).ToList();

    /// <summary>
    /// Une fenêtre ordinaire (révision hors verrou, planning…) ramenée dans la zone utile de son écran, en pixels physiques : jamais plus
    /// grande que la zone, jamais au-dessus ni à côté. Constaté le 16/11/2026 sur un écran 1920×1080 à 150 % (1280×688 unités utiles) :
    /// la fenêtre de 1100×820 centrée commençait à −111 px, barre de titre (fermer, réduire) et barre native (Accueil, « 2 écrans ») hors
    /// de l'écran. Renvoie le rectangle inchangé s'il tient déjà.
    /// </summary>
    public static PixelRect FitInside(PixelRect window, PixelRect work)
    {
        if (work.Width <= 0 || work.Height <= 0) return window;
        var width = Math.Min(window.Width, work.Width);
        var height = Math.Min(window.Height, work.Height);
        var x = Math.Clamp(window.X, work.X, work.Right - width);
        var y = Math.Clamp(window.Y, work.Y, work.Bottom - height);
        return new PixelRect(x, y, width, height);
    }
}