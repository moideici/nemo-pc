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

    /// <summary>Windows accepterait-il ce raccourci ? Essai éphémère (enregistré puis aussitôt relâché) ; le raccourci déjà actif de Phiby doit être mis de côté avant.</summary>
    public static bool Probe(Hotkey hotkey)
    {
        using var probe = new GlobalHotkey();
        return probe.Register(hotkey);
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

    /// <summary>Où est la dernière capture sur le bureau : les coordonnées que Phiby lit sur l'image s'y convertissent.</summary>
    public CaptureGeometry? LastCapture { get; private set; }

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

    private static readonly string[] OpenableExtensions = [".docx", ".pptx", ".xlsx", ".pdf", ".txt", ".md", ".csv", ".png", ".jpg", ".jpeg"];

    /// <summary>
    /// Le fichier ouvert dans la fenêtre que l'élève utilisait (Word, Excel, PowerPoint, un lecteur de PDF) : le TITRE de la fenêtre donne le nom, et la liste des
    /// fichiers récents de Windows (les raccourcis « Récents ») donne l'emplacement. Aucune automatisation de Word, rien n'est écrit, aucun autre programme n'est
    /// touché. Un fichier jamais enregistré, ou absent des récents, n'est pas détecté (null) : Phiby ne devine jamais un chemin.
    /// </summary>
    public OpenDocument? OpenDocument()
    {
        try
        {
            if (Target == IntPtr.Zero) return null;
            NativeMethods.GetWindowThreadProcessId(Target, out var pid);
            string? process;
            try { process = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; }
            catch (ArgumentException) { return null; }
            if (OpenDocumentTitle.Parse(NativeMethods.WindowTitle(Target), process) is not var (name, app)) return null;
            var path = FindInRecent(name);
            return path is null ? null : new OpenDocument(Path.GetFileName(path), path, app);
        }
        catch (Exception ex)
        {
            Log.Warn("Phiby : fichier ouvert non détecté : " + ex.Message);
            return null;
        }
    }

    private static string? FindInRecent(string name)
    {
        var recent = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        if (!Directory.Exists(recent)) return null;
        var stem = Path.GetFileNameWithoutExtension(name);
        // Les raccourcis sont nommés « Devoir.docx.lnk » : on ne résout que ceux qui portent ce nom, du plus récent au plus ancien.
        var candidates = new DirectoryInfo(recent).EnumerateFiles("*.lnk")
            .Where(f => f.Name.StartsWith(stem, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Take(20);
        var targets = new List<string>();
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null) return null;
        dynamic? shell = Activator.CreateInstance(shellType);
        try
        {
            foreach (var link in candidates)
            {
                string? target;
                try { target = (string?)shell!.CreateShortcut(link.FullName).TargetPath; }
                catch (COMException) { continue; }
                if (!string.IsNullOrWhiteSpace(target) && File.Exists(target) && OpenableExtensions.Contains(Path.GetExtension(target), StringComparer.OrdinalIgnoreCase))
                    targets.Add(target);
            }
        }
        finally
        {
            if (shell is not null) Marshal.FinalReleaseComObject(shell);
        }
        return OpenDocumentTitle.Match(name, targets);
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
            LastCapture = new CaptureGeometry(bounds.Left, bounds.Top, bounds.Width, bounds.Height, scale);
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
