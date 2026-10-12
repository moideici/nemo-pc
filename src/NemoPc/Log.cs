namespace NemoPc;

/// <summary>Journal minimal dans un fichier (l'app n'a pas de console) — la seule façon de comprendre après coup ce qui s'est passé pendant un créneau.</summary>
internal static class Log
{
    private static readonly object Gate = new();
    private const long MaxBytes = 1_000_000;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) => Write("ERR ", ex is null ? message : $"{message} : {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                var file = new FileInfo(AppPaths.LogFile);
                if (file.Exists && file.Length > MaxBytes) file.MoveTo(AppPaths.LogFile + ".old", overwrite: true);
                File.AppendAllText(AppPaths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message}{Environment.NewLine}");
            }
        }
        catch (Exception ex)
        {
            // Un journal qui échoue ne doit jamais faire tomber l'app (ni la laisser verrouillée) — mais il ne doit plus se
            // taire non plus : repli dans %TEMP%, avec la raison de l'échec.
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "nemo-pc-secours.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message} [journal principal illisible : {ex.GetType().Name} {ex.Message}]{Environment.NewLine}");
            }
            catch { /* plus rien à faire */ }
        }
    }
}
