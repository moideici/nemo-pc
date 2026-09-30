using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace NemoPc.Locking;

/// <summary>Recouvre les écrans SECONDAIRES pendant un verrou : sinon il suffirait de travailler sur l'autre écran.</summary>
internal sealed class CoverWindow : Window
{
    private readonly Forms.Screen _screen;

    public CoverWindow(Forms.Screen screen)
    {
        _screen = screen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = new SolidColorBrush(Color.FromRgb(0x0F, 0x14, 0x19));
        Content = new TextBlock
        {
            Text = "Session de révision en cours",
            Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x99, 0xA8)),
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 28,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Closing += (_, e) =>
        {
            if (!AllowClose) e.Cancel = true;
        };
    }

    public bool AllowClose { get; set; }

    /// <summary>Identifie l'écran recouvert (voir LockController.RefreshCovers, qui compare cette valeur à
    /// Forms.Screen.AllScreens pour ajouter/retirer des CoverWindow quand un écran est branché/débranché).</summary>
    public string DeviceName => _screen.DeviceName;

    public void ApplyBounds()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var b = _screen.Bounds;
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, b.X, b.Y, b.Width, b.Height, NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_NOACTIVATE);
    }
}
