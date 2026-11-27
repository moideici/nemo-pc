using System.Text.RegularExpressions;

namespace NemoPc.Core.Assistants;

/// <summary>
/// L'assistant que Nemo PC pilote dans sa fenêtre pour construire les sessions : Claude (par défaut) ou ChatGPT (paramètres).
/// Les deux font le même travail (connecteur MCP Nemo, session publiée détectée par le serveur) ; seuls changent l'adresse,
/// l'hôte autorisé pendant le verrou, le nom affiché et la façon d'écrire la demande (ChatGPT n'a pas les commandes MCP,
/// voir <see cref="Adapt"/>). Même liste que l'app Android (core/Assistant.kt) et le site (nemo-https, assistants.js).
/// </summary>
public sealed record AssistantSite(string Id, string Label, string Host, string NewChatUrl, string HomeUrl, string ConversationPrefix)
{
    public static readonly AssistantSite Claude = new("claude", "Claude", "claude.ai", "https://claude.ai/new", "https://claude.ai", "/chat/");
    public static readonly AssistantSite ChatGpt = new("chatgpt", "ChatGPT", "chatgpt.com", "https://chatgpt.com/", "https://chatgpt.com/", "/c/");

    /// <summary>L'assistant choisi dans le menu ou les paramètres pour les prochaines sessions ; Claude par défaut.</summary>
    public static AssistantSite Current { get; set; } = Claude;

    /// <summary>L'assistant d'un identifiant enregistré (« chatgpt »), Claude pour tout le reste (vide, inconnu).</summary>
    public static AssistantSite From(string? id) => string.Equals(id, ChatGpt.Id, StringComparison.OrdinalIgnoreCase) ? ChatGpt : Claude;

    /// <summary>Vrai pour une page de cet assistant (hôte exact ou sous-domaine), jamais pour un autre site qui contiendrait son nom.</summary>
    public bool Owns(Uri? uri) =>
        uri is not null && uri.Scheme == Uri.UriSchemeHttps &&
        (string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("." + Host, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Domaines de connexion externes utilisés par ChatGPT. Le WebView reste limité pendant une séance, mais doit pouvoir
    /// suivre la redirection de connexion (et les boutons Google/Microsoft/Apple) avant de revenir à chatgpt.com.
    /// </summary>
    public bool IsAuthenticationHost(string? host) => Id == ChatGpt.Id && host is not null &&
        (string.Equals(host, "auth.openai.com", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(host, "accounts.google.com", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(host, "login.microsoftonline.com", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(host, "login.live.com", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(host, "appleid.apple.com", StringComparison.OrdinalIgnoreCase));

    public bool IsAuthenticationUrl(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps && IsAuthenticationHost(uri.Host);

    public bool IsLoginPage(Uri? uri) => uri is not null &&
        (IsAuthenticationHost(uri.Host) || Owns(uri) &&
            (uri.AbsolutePath.StartsWith("/auth", StringComparison.OrdinalIgnoreCase) ||
             uri.AbsolutePath.StartsWith("/login", StringComparison.OrdinalIgnoreCase) ||
             uri.AbsolutePath.StartsWith("/log-in", StringComparison.OrdinalIgnoreCase)));

    /// <summary>L'adresse de la conversation affichée (« /chat/… » chez Claude, « /c/… » chez ChatGPT), sans requête, ou null.</summary>
    public string? ConversationUrl(string? currentUrl) =>
        Uri.TryCreate(currentUrl, UriKind.Absolute, out var uri) && Owns(uri) && uri.AbsolutePath.StartsWith(ConversationPrefix, StringComparison.Ordinal)
            ? uri.GetLeftPart(UriPartial.Path) : null;

    private static readonly Regex Fallback = new(
        @"^\(Si la commande ci-dessus n'existe pas dans le MCP nemo : appelle (.+?) sur le MCP nemo et suis sa réponse\. (.*?)\)",
        RegexOptions.Singleline);

    /// <summary>
    /// La demande telle que cet assistant doit la recevoir. Claude : inchangée. ChatGPT ne connaît pas les commandes MCP
    /// (« /nemo-prompt-… ») : la ligne de commande disparaît et la ligne de repli devient la consigne principale (même appel
    /// prepare_…, même règle de publication). Un texte qui n'est pas une commande courte passe tel quel.
    /// </summary>
    public string Adapt(string prompt)
    {
        if (Id == Claude.Id || !(prompt.StartsWith("/nemo:nemo-prompt-", StringComparison.Ordinal) || prompt.StartsWith("/nemo-prompt-", StringComparison.Ordinal))) return prompt;
        var cut = prompt.IndexOf("\n\n", StringComparison.Ordinal);
        if (cut < 0) return prompt;
        var body = prompt[(cut + 2)..];
        var m = Fallback.Match(body);
        if (!m.Success) return body;
        return $"Avec le connecteur Nemo : appelle {m.Groups[1].Value} et suis sa réponse. {m.Groups[2].Value}" + body[(m.Index + m.Length)..];
    }
}
