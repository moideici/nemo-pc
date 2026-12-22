using System.Text.RegularExpressions;

namespace NemoPc;

/// <summary>Journal minimal dans un fichier (l'app n'a pas de console) — la seule façon de comprendre après coup ce qui s'est passé pendant un créneau.</summary>
internal static class Log
{
    private static readonly object Gate = new();
    private const long MaxBytes = 1_000_000;

    /// <summary>Les dernières erreurs et avertissements (en mémoire, 40 au plus) : la page Diagnostic des réglages les montre sans ouvrir le fichier.</summary>
    private static readonly Queue<string> RecentLines = new();
    private static bool ExistingLogsSanitized;

    public static IReadOnlyList<string> Recent { get { lock (Gate) return RecentLines.ToList(); } }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) => Write("ERR ", ex is null ? message : $"{message} : {ex}");

    private static void Write(string level, string message)
    {
        message = RedactSecrets(message);
        try
        {
            lock (Gate)
            {
                if (!ExistingLogsSanitized)
                {
                    ExistingLogsSanitized = true;
                    // Le nettoyage de l'ancien journal (jusqu'à 2 Mo relus) se fait après le démarrage, pas dans la première ligne écrite.
                    _ = Task.Run(() => { lock (Gate) SanitizeExistingLogs(); });
                }
                if (level != "INFO")
                {
                    var first = message.Split('\n')[0];
                    RecentLines.Enqueue($"{DateTime.Now:dd/MM HH:mm:ss} {level.Trim()} {(first.Length > 300 ? first[..300] : first)}");
                    while (RecentLines.Count > 40) RecentLines.Dequeue();
                }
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

    private static readonly Regex QuerySecret = new(
        "(?i)([?&](?:key|token|api[_-]?key|access[_-]?token|refresh[_-]?token|client[_-]?secret|secret|auth|authorization)=)[^&#\\s]+",
        RegexOptions.None);
    private static readonly Regex BearerSecret = new(
        "(?i)\\bBearer\\s+[A-Za-z0-9._~+/-]+=*",
        RegexOptions.None);
    private static readonly Regex NamedSecret = new(
        "(?i)\\b(?:token|api[_-]?key|access[_-]?token|refresh[_-]?token|client[_-]?secret|secret)\\s*[:=]\\s*['\"]?[^&\\s,;'\"<>]+",
        RegexOptions.None);

    internal static string RedactSecrets(string message)
    {
        var redacted = QuerySecret.Replace(message, "$1[redacted]");
        redacted = BearerSecret.Replace(redacted, "Bearer [redacted]");
        return NamedSecret.Replace(redacted, "token=[redacted]");
    }

    private static void SanitizeExistingLogs()
    {
        foreach (var path in new[] { AppPaths.LogFile, AppPaths.LogFile + ".old", Path.Combine(Path.GetTempPath(), "nemo-pc-secours.log") })
        {
            try
            {
                if (!File.Exists(path)) continue;
                var content = File.ReadAllText(path);
                var sanitized = RedactSecrets(content);
                if (!string.Equals(content, sanitized, StringComparison.Ordinal)) File.WriteAllText(path, sanitized);
            }
            catch { /* Le nettoyage de l'historique ne doit pas empêcher le journal courant de fonctionner. */ }
        }
    }
}
