using System.Text;
using System.Text.RegularExpressions;

namespace NemoPc.Core.Startup;

/// <summary>
/// La page « Diagnostic » des réglages : version, dernière synchro, dernières erreurs (Phiby, synchro), à copier pour demander de l'aide. Le texte part chez quelqu'un
/// d'autre : tout ce qui ressemble à un jeton, une clé ou un mot de passe en est retiré (<see cref="Redact"/>). Pure, testable.
/// </summary>
public static partial class DiagnosticReport
{
    [GeneratedRegex(@"(?i)\b(key|token|apikey|api_key|secret|password|pass|code|access_token|refresh_token)=[^&\s""'<>]+")]
    private static partial Regex QueryValue();

    [GeneratedRegex(@"(?i)\b(Bearer|Basic)\s+[A-Za-z0-9._~+/=-]{6,}")]
    private static partial Regex AuthHeader();

    [GeneratedRegex(@"\b(sk-[A-Za-z0-9_-]{8,}|AIza[A-Za-z0-9_-]{20,}|eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{5,}\.?[A-Za-z0-9_-]*)")]
    private static partial Regex KnownSecrets();

    /// <summary>Retire des valeurs sensibles (paramètre key=…, en-tête Bearer, clés d'API et jetons JWT) : « key=abc » devient « key=*** ».</summary>
    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var clean = QueryValue().Replace(text, m => m.Groups[1].Value + "=***");
        clean = AuthHeader().Replace(clean, m => m.Groups[1].Value + " ***");
        return KnownSecrets().Replace(clean, "***");
    }

    /// <summary>Une ligne d'erreur parle-t-elle de Phiby ?</summary>
    public static bool IsPhiby(string line) => line.Contains("Phiby", StringComparison.OrdinalIgnoreCase);

    /// <summary>Une ligne d'erreur parle-t-elle de la synchro avec le serveur (planning, synchro, serveur) ?</summary>
    public static bool IsSync(string line) =>
        line.Contains("lanning", StringComparison.OrdinalIgnoreCase) || line.Contains("synchro", StringComparison.OrdinalIgnoreCase) || line.Contains("serveur", StringComparison.OrdinalIgnoreCase);

    public static string Build(string? version, string? lastSync, string? syncError, IEnumerable<string> recentErrors, DateTimeOffset now, int max = 8)
    {
        var errors = recentErrors.ToList();
        var text = new StringBuilder();
        text.AppendLine("Nemo PC — diagnostic");
        text.AppendLine($"Date : {now:yyyy-MM-dd HH:mm}");
        text.AppendLine($"Version : {(string.IsNullOrWhiteSpace(version) ? "locale (build de développement)" : version)}");
        text.AppendLine($"Dernière synchro du planning : {(string.IsNullOrWhiteSpace(lastSync) ? "jamais" : lastSync)}");
        if (!string.IsNullOrWhiteSpace(syncError)) text.AppendLine($"Erreur de synchro en cours : {Redact(syncError)}");
        void Section(string title, IEnumerable<string> lines)
        {
            var list = lines.TakeLast(max).ToList();
            text.AppendLine().AppendLine(title + " :");
            if (list.Count == 0) text.AppendLine("  aucune");
            foreach (var line in list) text.AppendLine("  " + Redact(line));
        }
        Section("Dernières erreurs de Phiby", errors.Where(IsPhiby));
        Section("Dernières erreurs de synchro", errors.Where(l => !IsPhiby(l) && IsSync(l)));
        Section("Autres erreurs", errors.Where(l => !IsPhiby(l) && !IsSync(l)));
        return text.ToString().TrimEnd();
    }
}
