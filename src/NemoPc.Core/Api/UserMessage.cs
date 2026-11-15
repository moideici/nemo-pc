using System.Net.Http;
using System.Net.Sockets;

namespace NemoPc.Core.Api;

/// <summary>
/// Ce qu'on dit à l'élève quand quelque chose échoue (revue du tour 2, M3) : une phrase en français et ce qu'il peut faire, jamais le
/// message brut d'une exception .NET (souvent technique ou en anglais : « The operation has timed out ») ni un code HTTP (« (401) »).
/// Le détail technique reste dans le journal (« Copier le bilan »). Pur et testé.
/// </summary>
public static class UserMessage
{
    public const string Offline = "Pas de connexion au serveur Nemo. Vérifie Internet, puis réessaie.";
    public const string Unlinked = "Ce PC n'est plus relié à ton compte Nemo. Relie-le à nouveau dans les Réglages avec le code du site.";
    public const string ServerDown = "Le serveur Nemo a un souci en ce moment. Réessaie dans quelques minutes.";
    public const string Denied = "Windows a refusé l'accès. Redémarre Nemo ; si ça continue, demande de l'aide à ton parent.";
    public const string FileProblem = "Un fichier n'a pas pu être lu ou enregistré. Réessaie dans un instant.";
    public const string Unknown = "Quelque chose n'a pas marché. Réessaie ; si ça continue, « Copier le bilan » dans les Réglages aide à comprendre.";

    /// <summary>La phrase à montrer pour cette erreur.</summary>
    public static string From(Exception ex) => ex switch
    {
        NemoApiException { Status: 401 or 403 } => Unlinked,
        NemoApiException { Status: 0 } => Offline,
        NemoApiException { Status: >= 500 } => ServerDown,
        // Un 4xx du serveur porte en général une phrase écrite pour l'élève (« Code inconnu ou expiré. ») : on la garde si elle en a l'air.
        NemoApiException api when IsStudentSentence(api.Message) => api.Message,
        NemoApiException => Unknown,
        HttpRequestException or SocketException or TimeoutException or TaskCanceledException => Offline,
        UnauthorizedAccessException => Denied,
        IOException => FileProblem,
        _ when ex.InnerException is { } inner => From(inner),
        _ => Unknown
    };

    /// <summary>« Impossible de préparer la révision. Pas de connexion au serveur Nemo… » : ce qui a échoué, puis la phrase.</summary>
    public static string Sentence(string what, Exception ex) => what.TrimEnd(' ', '.', ':') + ". " + From(ex);

    /// <summary>Une phrase française écrite pour un humain : majuscule, pas de jargon (code HTTP, « Exception », URL, pile).</summary>
    public static bool IsStudentSentence(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 200 || !char.IsUpper(text[0])) return false;
        string[] jargon = ["Exception", "http", "HTTP", "Erreur ", "Réponse illisible", "injoignable", "status", "null", "{", "allowed"];
        return !jargon.Any(text.Contains) && !System.Text.RegularExpressions.Regex.IsMatch(text, @"\b[1-5]\d\d\b");
    }
}
