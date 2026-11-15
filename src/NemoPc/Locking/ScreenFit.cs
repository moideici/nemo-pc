using Forms = System.Windows.Forms;

namespace NemoPc.Locking;

/// <summary>
/// Cale une fenêtre du verrou sur un écran, au pixel près. Deux pièges évités ici :
/// - un <c>Forms.Screen</c> est un INSTANTANÉ : après un changement de résolution ou de disposition, ses bornes sont périmées.
///   On retrouve donc l'écran par son nom à chaque fois ;
/// - une fenêtre WPF qui change d'écran à DPI différent est redimensionnée par Windows (WM_DPICHANGED) APRÈS notre
///   SetWindowPos : les fenêtres rappellent <see cref="Apply"/> sur <c>OnDpiChanged</c>.
/// On ne rappelle SetWindowPos que si la position/taille diffère (le minuteur de premier plan passe toutes les 500 ms).
/// </summary>
internal static class ScreenFit
{
    public static Forms.Screen? Find(string deviceName) => Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == deviceName);

    /// <summary>Vrai si la fenêtre est (ou vient d'être mise) sur l'écran ; faux si l'écran n'existe plus. <paramref name="topmost"/> :
    /// au-dessus de tout (verrou) ; sinon fenêtre ordinaire (double écran hors verrou).</summary>
    public static bool Apply(IntPtr hwnd, string deviceName, bool topmost = true)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (Find(deviceName) is not { } screen) return false;
        var b = screen.Bounds;
        var same = NativeMethods.GetWindowRect(hwnd, out var r) && r.Left == b.X && r.Top == b.Y && r.Right - r.Left == b.Width && r.Bottom - r.Top == b.Height;
        NativeMethods.SetWindowPos(hwnd, topmost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST, b.X, b.Y, b.Width, b.Height,
            NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOACTIVATE | (same ? NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE : 0));
        return true;
    }

    /// <summary>
    /// Pour le journal : l'écran (bornes physiques), le rectangle réel de la fenêtre et son échelle. « calée » si les deux coïncident.
    /// Note : une capture Windows de TOUS les écrans montre en noir la zone hors écran ; un 2e écran moins haut (1360×768 à côté d'un
    /// 1920×1080) y paraît donc entouré de bandes noires alors que la fenêtre le couvre exactement (constaté le 15/11/2026).
    /// </summary>
    public static string Describe(IntPtr hwnd, string deviceName, double dpi)
    {
        var screen = Find(deviceName);
        var s = screen is null ? "absent" : $"{screen.Bounds.Width}×{screen.Bounds.Height} en ({screen.Bounds.X},{screen.Bounds.Y})";
        if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var r)) return $"écran {deviceName} {s}, fenêtre pas encore créée";
        var w = $"{r.Right - r.Left}×{r.Bottom - r.Top} en ({r.Left},{r.Top})";
        var fit = screen is not null && r.Left == screen.Bounds.X && r.Top == screen.Bounds.Y && r.Right - r.Left == screen.Bounds.Width && r.Bottom - r.Top == screen.Bounds.Height;
        return $"écran {deviceName} {s}, fenêtre {w}, {dpi:0} DPI ({dpi / 96:P0}) — {(fit ? "calée" : "DÉCALÉE")}";
    }
}
