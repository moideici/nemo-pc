using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using NemoPc.Core.Ai;
using Forms = System.Windows.Forms;

namespace NemoPc;

/// <summary>
/// Le raccourci clavier GLOBAL (marche même quand Nemo n'est pas la fenêtre active) : une fenêtre invisible reçoit WM_HOTKEY de Windows.
/// L'enregistrement peut échouer si une autre application a déjà pris ce raccourci : l'appelant le dit à l'élève au lieu de rester muet.
/// </summary>
internal sealed class GlobalHotkey : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int ModNoRepeat = 0x4000;
    private const int HotkeyId = 0x4E50; // « NP »

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, int modifiers, int vk);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly HwndSource _source;
    private bool _registered;

    public event Action? Pressed;

    public GlobalHotkey()
    {
        // Fenêtre « message seulement » (parent HWND_MESSAGE = -3) : jamais affichée, ne prend pas le focus.
        _source = new HwndSource(new HwndSourceParameters("NemoPhibyHotkey") { ParentWindow = new IntPtr(-3), Width = 0, Height = 0 });
        _source.AddHook(Hook);
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            Pressed?.Invoke();
        }
        return IntPtr.Zero;
    }

    /// <summary>Remplace le raccourci enregistré. Faux = refusé par Windows (déjà pris ailleurs) ; aucun raccourci n'est alors actif.</summary>
    public bool Register(Hotkey hotkey)
    {
        Unregister();
        _registered = RegisterHotKey(_source.Handle, HotkeyId, hotkey.Modifiers | ModNoRepeat, hotkey.VirtualKey);
        return _registered;
    }

    public void Unregister()
    {
        if (!_registered) return;
        UnregisterHotKey(_source.Handle, HotkeyId);
        _registered = false;
    }

    public void Dispose()
    {
        Unregister();
        _source.RemoveHook(Hook);
        _source.Dispose();
    }
}

/// <summary>
/// Ce que Phiby peut faire sur le PC, côté Windows : capturer l'écran, lire le presse-papiers, connaître la fenêtre active. Tout est en lecture.
/// <see cref="Target"/> est la fenêtre que l'élève utilisait AVANT d'ouvrir Phiby (mémorisée à l'appui sur le raccourci) : c'est elle qu'on regarde,
/// pas Phiby lui-même. Le panneau est exclu des captures par Windows (affinité d'affichage), il n'apparaît donc jamais sur l'image.
/// </summary>
internal sealed class PhibyEnvironment : IPhibyEnvironment
{
    private const int MaxEdge = 1568; // au-delà, les modèles réduisent eux-mêmes : on économise l'envoi

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    public IntPtr Target { get; set; }

    public string? ActiveWindowTitle() => Target == IntPtr.Zero ? null : NativeMethods.WindowTitle(Target) is { Length: > 0 } title ? title : null;

    public string? ClipboardText()
    {
        try
        {
            return Application.Current.Dispatcher.Invoke(() => Clipboard.ContainsText() ? Clipboard.GetText() : null);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            return null; // le presse-papiers est tenu par une autre application
        }
    }

    public Task<ImagePart?> CaptureScreenAsync(CancellationToken ct) => Task.Run<ImagePart?>(() =>
    {
        try
        {
            var screen = Target != IntPtr.Zero ? Forms.Screen.FromHandle(Target) : Forms.Screen.FromPoint(Forms.Cursor.Position);
            var bounds = screen.Bounds;
            using var full = new System.Drawing.Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(full)) g.CopyFromScreen(bounds.Location, System.Drawing.Point.Empty, bounds.Size);
            var scale = Math.Min(1.0, (double)MaxEdge / Math.Max(bounds.Width, bounds.Height));
            using var scaled = scale < 1.0 ? new System.Drawing.Bitmap(full, (int)(bounds.Width * scale), (int)(bounds.Height * scale)) : null;
            using var stream = new MemoryStream();
            (scaled ?? full).Save(stream, System.Drawing.Imaging.ImageFormat.Png);
            return new ImagePart("image/png", Convert.ToBase64String(stream.ToArray()));
        }
        catch (Exception ex)
        {
            Log.Warn("Phiby : capture d'écran impossible : " + ex.Message);
            return null;
        }
    }, ct);
}
