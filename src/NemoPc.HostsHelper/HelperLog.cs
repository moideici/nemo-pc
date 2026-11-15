using NemoPc.Core.Security;

namespace NemoPc.HostsHelper;

/// <summary>
/// Journal du surveillant, dans <c>%ProgramFiles%\NemoPc\logs</c> : lisible par tous (parents, élève, diagnostic), modifiable
/// par les seuls administrateurs. JAMAIS dans un dossier de l'élève : un processus élevé qui écrit ou renomme un fichier là où
/// l'élève peut poser un lien symbolique ou une jonction écrirait n'importe où avec les droits administrateur.
/// </summary>
internal static class HelperLog
{
    private const long MaxBytes = 1_000_000;
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) => Write("ERR ", ex is null ? message : $"{message} : {ex.GetType().Name} {ex.Message}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                var dir = HelperLocation.LogDir(programFiles);
                var root = HelperLocation.Root(programFiles);
                if (!Directory.Exists(root) || IsReparsePoint(root)) return; // pas installé (ou dossier suspect) : on n'écrit nulle part
                Directory.CreateDirectory(dir);
                if (IsReparsePoint(dir)) return;
                var file = Path.Combine(dir, "hosts-helper.log");
                var info = new FileInfo(file);
                if (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0) return;
                if (info.Exists && info.Length > MaxBytes) info.MoveTo(file + ".old", overwrite: true);
                var line = message.Replace('\r', ' ').Replace('\n', ' ');
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {line}{Environment.NewLine}");
            }
        }
        catch
        {
            // Un journal en échec ne doit jamais arrêter le blocage.
        }
    }

    public static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (IOException) { return false; }
    }
}
