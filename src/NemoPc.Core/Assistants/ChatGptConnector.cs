using System.Text.Encodings.Web;
using System.Text.Json;
using NemoPc.Core.Storage;

namespace NemoPc.Core.Assistants;

/// <summary>
/// « Ajouter Nemo à ChatGPT » : la fenêtre ouvre chatgpt.com/plugins, puis exécute le script du serveur
/// (nemo-https, public/static/chatgpt-connecteur.js) qui remplit seul le formulaire « Ajouter un serveur MCP
/// personnalisé » (disponible même sur un compte gratuit). Ici : l'adresse du connecteur, le préambule qui donne au
/// script sa configuration et son canal de retour, et quoi faire à chaque page chargée. Même logique que l'app Android
/// (core/ChatGptConnector.kt).
/// </summary>
public static class ChatGptConnector
{
    public const string PluginsUrl = "https://chatgpt.com/plugins";
    public const string ConnectorName = "Nemo";
    public const string Description = "Révisions : cours de la classe, exercices et progression.";

    /// <summary>Le nombre de fois où l'on renvoie vers la page des plugins (après une connexion, ChatGPT ramène à l'accueil).</summary>
    public const int MaxRedirects = 3;

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.Default };

    /// <summary>L'adresse que ChatGPT appellera : le MCP du serveur avec le jeton de CE profil.</summary>
    public static string McpUrl(AppConfig config) => $"{config.ServerUrl}/mcp?key={Uri.EscapeDataString(config.Token)}";

    /// <summary>Le script partagé, servi par le serveur (corrigé là-bas quand ChatGPT change sa page).</summary>
    public static string ScriptUrl(AppConfig config) => $"{config.ServerUrl}/static/chatgpt-connecteur.js";

    /// <summary>
    /// Ce qui précède le script : sa configuration (valeurs échappées en JSON, jamais collées telles quelles dans du
    /// JavaScript) et <c>__nemoGptReport</c>, qui relaie ses messages à l'app via <paramref name="postMessageJs"/>
    /// (WebView2 : <c>window.chrome.webview.postMessage</c>).
    /// </summary>
    public static string Prelude(AppConfig config, string postMessageJs = "window.chrome.webview.postMessage")
    {
        var setup = JsonSerializer.Serialize(new { mcpUrl = McpUrl(config), name = ConnectorName, description = Description }, Json);
        return $"window.__nemoGptSetup = {setup};\nwindow.__nemoGptReport = function (json) {{ try {{ {postMessageJs}(json); }} catch (e) {{}} }};\n";
    }

    public enum PageAction
    {
        /// <summary>Page des plugins : lancer le script.</summary>
        RunScript,
        /// <summary>Ailleurs sur chatgpt.com (accueil après connexion) : revenir aux plugins.</summary>
        GoToPlugins,
        /// <summary>Page de connexion (ChatGPT, Google, Microsoft…) : laisser l'élève se connecter.</summary>
        Wait
    }

    /// <summary>Quoi faire quand une page a fini de charger dans la fenêtre d'ajout.</summary>
    public static PageAction OnPageLoaded(string? url, int redirectsSoFar)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !AssistantSite.ChatGpt.Owns(uri)) return PageAction.Wait;
        if (!string.Equals(uri.Host, AssistantSite.ChatGpt.Host, StringComparison.OrdinalIgnoreCase)) return PageAction.Wait; // auth.chatgpt.com…
        var path = uri.AbsolutePath;
        if (path.StartsWith("/plugins", StringComparison.OrdinalIgnoreCase)) return PageAction.RunScript;
        if (path.StartsWith("/auth", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/log", StringComparison.OrdinalIgnoreCase)) return PageAction.Wait;
        return redirectsSoFar < MaxRedirects ? PageAction.GoToPlugins : PageAction.Wait;
    }

    /// <summary>Un message du script (<c>{"type":"gptSetup","state":…,"message":…}</c>), ou null s'il n'en est pas un.</summary>
    public static (string State, string Message)? ParseReport(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type) || type.GetString() != "gptSetup") return null;
            var state = root.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "";
            var message = root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "";
            if (message.Length > 200) message = message[..200] + "…";
            return (state, message);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
