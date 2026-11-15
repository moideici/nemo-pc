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

    /// <summary>Vrai si la fenêtre est (ou vient d'être mise) sur l'écran ; faux si l'écran n'existe plus.</summary>
    public static bool Apply(IntPtr hwnd, string deviceName)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (Find(deviceName) is not { } screen) return false;
        var b = screen.Bounds;
        var same = NativeMethods.GetWindowRect(hwnd, out var r) && r.Left == b.X && r.Top == b.Y && r.Right - r.Left == b.Width && r.Bottom - r.Top == b.Height;
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, b.X, b.Y, b.Width, b.Height,
            NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOACTIVATE | (same ? NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE : 0));
        return true;
    }
}
