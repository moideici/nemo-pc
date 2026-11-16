using System.Text.Json;

namespace NemoPc.Core.Storage;

/// <summary>Chiffrement du jeton sur le disque (DPAPI côté Windows, identité dans les tests).</summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] plain);
    byte[] Unprotect(byte[] protectedData);
}

/// <param name="Assistant">L'assistant piloté pour construire les sessions (« claude » ou « chatgpt », voir AssistantSite) ; null = Claude.</param>
public sealed record AppConfig(string ServerUrl, string Token, string? Assistant = null)
{
    public const string DefaultServerUrl = "https://nemo.moideici.tech";

    /// <summary>URL absolue sans « / » final, ou null si inutilisable. <c>https://</c> seulement, sauf <paramref name="allowHttp"/> (build Debug :
    /// serveur local de développement). Revue sécurité tour 3 (C3/M3) : en Release, un serveur en <c>http://</c> laisserait n'importe qui sur le
    /// réseau répondre « séance confirmée » ou servir une fausse mise à jour.</summary>
    public static string? NormalizeServerUrl(string? input, bool allowHttp = false)
    {
        var text = (input ?? "").Trim();
        if (text.Length == 0) return null;
        if (!text.Contains("://")) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps && !(allowHttp && uri.Scheme == Uri.UriSchemeHttp)) return null;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return null;
        return uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath.TrimEnd('/');
    }

    /// <summary>
    /// Le serveur d'un verrou repris après un redémarrage de l'app (revue sécurité tour 3, C3) : celui qui était configuré quand le verrou a
    /// commencé (<see cref="ResumableSession.ServerUrl"/>), pas celui écrit depuis dans config.json — sinon tuer l'app pendant le verrou, changer
    /// de serveur et la relancer ferait confirmer la fin par un serveur choisi par l'élève. Null = rien à épingler (garder la configuration).
    /// </summary>
    public static string? PinnedServerForResume(string configured, ResumableSession? resumable, DateTimeOffset now)
    {
        if (resumable?.ServerUrl is not { Length: > 0 } pinned) return null;
        if (now - resumable.SavedAt > TimeSpan.FromHours(4) || now >= resumable.Session.EndsAt) return null; // verrou fini
        return string.Equals(pinned, configured, StringComparison.OrdinalIgnoreCase) ? null : pinned;
    }

    /// <summary>Accepte un jeton nu, un lien « …/?key=nm_… » ou « Bearer nm_… » (comme la page d'accueil de nemo).</summary>
    public static string ExtractToken(string? input)
    {
        var text = (input ?? "").Trim();
        var key = text.IndexOf("key=", StringComparison.Ordinal);
        if (key >= 0) text = text[(key + 4)..].Split('&')[0];
        if (text.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) text = text[7..];
        return text.Trim();
    }
}

/// <summary>Adresse du serveur + jeton, le jeton étant chiffré sur le disque.</summary>
public sealed class ConfigStore
{
    private readonly string _path;
    private readonly ISecretProtector _protector;
    private readonly bool _allowHttp;

    /// <param name="allowHttp">Build Debug seulement : accepte une adresse <c>http://</c> enregistrée (serveur local). En Release, une telle
    /// configuration est ignorée (la fenêtre de réglages revient).</param>
    public ConfigStore(string path, ISecretProtector protector, bool allowHttp = false)
    {
        _path = path;
        _protector = protector;
        _allowHttp = allowHttp;
    }

    public AppConfig? Load()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            var file = JsonSerializer.Deserialize<ConfigFile>(File.ReadAllText(_path));
            if (file is null || string.IsNullOrWhiteSpace(file.ServerUrl) || string.IsNullOrWhiteSpace(file.TokenProtected)) return null;
            if (AppConfig.NormalizeServerUrl(file.ServerUrl, _allowHttp) is not { } server) return null; // http:// en Release : refusé
            var token = System.Text.Encoding.UTF8.GetString(_protector.Unprotect(Convert.FromBase64String(file.TokenProtected)));
            return new AppConfig(server, token, file.Assistant);
        }
        catch (Exception ex) when (ex is JsonException or IOException or FormatException or System.Security.Cryptography.CryptographicException)
        {
            return null; // illisible (autre compte Windows, fichier abîmé) : on redemande la configuration
        }
    }

    public void Save(AppConfig config)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var protectedToken = Convert.ToBase64String(_protector.Protect(System.Text.Encoding.UTF8.GetBytes(config.Token)));
        File.WriteAllText(_path, JsonSerializer.Serialize(new ConfigFile { ServerUrl = config.ServerUrl, TokenProtected = protectedToken, Assistant = config.Assistant }));
    }

    /// <summary>Ne change que l'assistant : conserve aussi les réglages enregistrés en attente d'un redémarrage.</summary>
    public void SaveAssistant(string assistant, AppConfig fallback) =>
        Save((Load() ?? fallback) with { Assistant = assistant });

    private sealed class ConfigFile
    {
        public string ServerUrl { get; set; } = "";
        public string TokenProtected { get; set; } = "";
        public string? Assistant { get; set; }
    }
}
