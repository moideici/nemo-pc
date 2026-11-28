using System.Text.Json;
using NemoPc.Core.Ai;

namespace NemoPc.Core.Homework.Bridge;

// Le pont MCP vers les sites de Claude et de ChatGPT (plan, §7) : l'app ouvre une connexion SORTANTE (WebSocket) vers le serveur Nemo ; les outils MCP
// pc_* du serveur lui transmettent les demandes ; l'app vérifie les droits, exécute localement et répond. Contrat VERSIONNÉ et FILTRÉ, le même que
// côté serveur (nemo-https, src/pcBridge.js). Une écriture texte bornée exige le droit et une confirmation locale ; le contrôle du PC reste absent.

/// <summary>Une demande du serveur : l'outil (liste blanche), ses arguments, et l'assistant qui appelle (« claude », « chatgpt » ou inconnu).</summary>
public sealed record BridgeCall(string Id, string Tool, JsonElement Args, string? Assistant);

/// <summary>La réponse de l'app : un texte (ou la raison du refus), et une image réduite pour la capture d'écran.</summary>
public sealed record BridgeResult(bool Ok, string Text, ImagePart? Image = null)
{
    public static BridgeResult Refuse(string why) => new(false, why);
}

public static class PcBridgeProtocol
{
    public const int Version = 1;
    public const int MaxIncomingChars = 600_000;
    /// <summary>Les bornes du serveur (pcBridge.js MAX_TEXT_CHARS, MAX_IMAGE_CHARS).</summary>
    public const int MaxTextChars = 60_000;
    public const int MaxImageChars = 900_000;

    public static readonly IReadOnlySet<string> Tools = new HashSet<string>(
        ["etat", "voir_ecran", "fenetre_active", "presse_papiers", "dossier", "fichier_ouvert", "modifier_fichier", "relecture_publier", "plan_publier"]);

    /// <summary>Les outils MCP du pont : réservés aux sites de Claude et de ChatGPT, jamais donnés à un modèle appelé par l'app (il a les outils locaux directs).</summary>
    public static bool IsBridgeMcpTool(string name) => name.StartsWith("pc_", StringComparison.Ordinal) || name is "devoirs_relecture_publier" or "devoirs_plan_publier";

    /// <summary>Lit un message du serveur. Null = ignoré (illisible, version autre que 1, type ou outil inconnu).</summary>
    public static BridgeCall? Parse(string? raw)
    {
        if (string.IsNullOrEmpty(raw) || raw.Length > MaxIncomingChars) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != Version) return null;
            if (Str(root, "type") != "call") return null;
            if (Str(root, "id") is not { Length: > 0 and <= 64 } id) return null;
            if (Str(root, "tool") is not { } tool || !Tools.Contains(tool)) return null;
            var args = root.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Object ? a.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
            var assistant = Str(root, "assistant") is "claude" or "chatgpt" ? Str(root, "assistant") : null;
            return new BridgeCall(id, tool, args, assistant);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Hello(JacobRights rights, bool locked) => JsonSerializer.Serialize(new
    {
        v = Version,
        type = "hello",
        rights = new { screen = rights.Screen, clipboard = rights.Clipboard, folder = rights.Folder, openFile = rights.OpenFile, courses = rights.Courses, edit = rights.Edit },
        locked
    });

    public static string Reply(string id, BridgeResult result)
    {
        var text = result.Text.Length <= MaxTextChars ? result.Text : result.Text[..(MaxTextChars - 12)] + "\n[… coupé]";
        var image = result.Ok && result.Image is { } i && i.Base64.Length <= MaxImageChars ? new { mime = i.MimeType, data = i.Base64 } : null;
        return image is null
            ? JsonSerializer.Serialize(new { v = Version, type = "reply", id, ok = result.Ok, text })
            : JsonSerializer.Serialize(new { v = Version, type = "reply", id, ok = result.Ok, text, image });
    }

    /// <summary>L'adresse du pont à partir de celle du serveur : https devient wss (http devient ws pour le serveur local de développement).</summary>
    public static Uri BridgeUri(string serverUrl)
    {
        var uri = new UriBuilder(serverUrl.TrimEnd('/') + "/api/pc/bridge");
        var secure = uri.Scheme == Uri.UriSchemeHttps;
        var port = uri.Uri.IsDefaultPort ? -1 : uri.Port;
        uri.Scheme = secure ? "wss" : "ws";
        uri.Port = port;
        return uri.Uri;
    }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
