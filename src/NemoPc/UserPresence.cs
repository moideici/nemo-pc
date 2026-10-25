using System.Runtime.InteropServices;

namespace NemoPc;

/// <summary>
/// L'élève est-il devant ce PC ? (dernière action au clavier ou à la souris, GetLastInputInfo) : envoyé au sync pour « Mes appareils »
/// et pour que la notification « Ta session est prête » parte de l'appareil où il est (voir nemo-https devices.js). Illisible = non.
/// </summary>
internal static class UserPresence
{
    public static readonly TimeSpan ActiveWindow = TimeSpan.FromMinutes(2);

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    public static bool ActiveWithin(TimeSpan window)
    {
        try
        {
            var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
            if (!GetLastInputInfo(ref info)) return false;
            var idleMs = unchecked((uint)Environment.TickCount - info.Time);
            return idleMs < window.TotalMilliseconds;
        }
        catch
        {
            return false;
        }
    }
}
