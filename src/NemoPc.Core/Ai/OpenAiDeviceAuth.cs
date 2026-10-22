using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace NemoPc.Core.Ai;

public sealed class AiAuthException : Exception
{
    public AiAuthException(string message, bool notEnabled = false) : base(message) => NotEnabled = notEnabled;

    /// <summary>La connexion par code n'est pas activée sur le compte (à activer dans les réglages de sécurité de ChatGPT).</summary>
    public bool NotEnabled { get; }
}

/// <summary>Le code que l'élève doit saisir sur <see cref="VerificationUrl"/>.</summary>
public sealed record DeviceCode(string DeviceAuthId, string UserCode, string VerificationUrl, TimeSpan Interval, DateTimeOffset ExpiresAt);

public sealed record OpenAiTokens(string AccessToken, string RefreshToken, string? IdToken, string? AccountId, DateTimeOffset ExpiresAt)
{
    public bool NeedsRefresh(DateTimeOffset now) => now >= ExpiresAt - TimeSpan.FromMinutes(2);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public string Serialize() => JsonSerializer.Serialize(this, Json);
    public static OpenAiTokens? Parse(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<OpenAiTokens>(json, Json); }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// La connexion à l'abonnement ChatGPT par « code d'appareil » : le même flux que le CLI Codex d'OpenAI (issuer auth.openai.com).
///  1. POST /api/accounts/deviceauth/usercode {client_id} → code à saisir sur /codex/device ;
///  2. POST /api/accounts/deviceauth/token {device_auth_id, user_code}, répété (403/404 = pas encore) → authorization_code + code_verifier ;
///  3. POST /oauth/token (formulaire, grant_type=authorization_code) → id_token, access_token, refresh_token ;
///  4. le renouvellement : POST /oauth/token (JSON, grant_type=refresh_token).
/// L'identifiant de compte (en-tête <c>chatgpt-account-id</c>) est dans le jeton d'identité, revendication « https://api.openai.com/auth ».
/// Le <c>client_id</c> est celui du CLI Codex officiel. À activer d'abord côté compte : ChatGPT → Sécurité → authentification par code d'appareil pour Codex.
/// </summary>
public sealed class OpenAiDeviceAuth
{
    public const string Issuer = "https://auth.openai.com";
    public const string ClientId = "app_EMoamEEZ73f0CkXaXp7hrann";
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(15);

    private readonly HttpClient _http;
    private readonly string _issuer;
    private readonly string _clientId;

    public OpenAiDeviceAuth(HttpClient http, string issuer = Issuer, string clientId = ClientId)
    {
        _http = http;
        _issuer = issuer.TrimEnd('/');
        _clientId = clientId;
    }

    public async Task<DeviceCode> RequestCodeAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        using var response = await _http.PostAsJsonAsync($"{_issuer}/api/accounts/deviceauth/usercode", new { client_id = _clientId }, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new AiAuthException("La connexion par code n'est pas activée sur ce compte ChatGPT (Réglages ChatGPT → Sécurité → authentification par code d'appareil pour Codex).", notEnabled: true);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new AiAuthException($"OpenAI a refusé la demande de code (HTTP {(int)response.StatusCode}).");
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var id = Str(root, "device_auth_id");
        var user = Str(root, "user_code") ?? Str(root, "usercode");
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(user)) throw new AiAuthException("Réponse d'OpenAI illisible (pas de code).");
        // « interval » est un entier, souvent donné en texte ; absent = 0, qu'on relève à 3 s pour ne pas marteler le serveur.
        var seconds = root.TryGetProperty("interval", out var iv)
            ? iv.ValueKind == JsonValueKind.Number ? iv.GetInt32() : int.TryParse(iv.GetString()?.Trim(), out var parsed) ? parsed : 0
            : 0;
        return new DeviceCode(id, user, $"{_issuer}/codex/device", TimeSpan.FromSeconds(Math.Max(3, seconds)), now + Timeout);
    }

    /// <summary>Attend que l'élève ait saisi le code, puis échange l'autorisation contre les jetons. <paramref name="delay"/> remplace Task.Delay dans les tests.</summary>
    public async Task<OpenAiTokens> WaitForTokensAsync(DeviceCode code, Func<DateTimeOffset> clock, Func<TimeSpan, CancellationToken, Task>? delay = null, CancellationToken ct = default)
    {
        delay ??= (span, token) => Task.Delay(span, token);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (clock() >= code.ExpiresAt) throw new AiAuthException("Le code a expiré (15 minutes). Recommence la connexion.");
            using var response = await _http.PostAsJsonAsync($"{_issuer}/api/accounts/deviceauth/token",
                new { device_auth_id = code.DeviceAuthId, user_code = code.UserCode }, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                var authorization = Str(doc.RootElement, "authorization_code");
                var verifier = Str(doc.RootElement, "code_verifier");
                if (string.IsNullOrEmpty(authorization) || string.IsNullOrEmpty(verifier)) throw new AiAuthException("Réponse d'OpenAI illisible (autorisation incomplète).");
                return await ExchangeAsync(authorization, verifier, clock(), ct).ConfigureAwait(false);
            }
            if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.NotFound))
                throw new AiAuthException($"La connexion a échoué (HTTP {(int)response.StatusCode}).");
            await delay(code.Interval, ct).ConfigureAwait(false);
        }
    }

    private async Task<OpenAiTokens> ExchangeAsync(string authorizationCode, string verifier, DateTimeOffset now, CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = _clientId,
            ["code"] = authorizationCode,
            ["redirect_uri"] = $"{_issuer}/deviceauth/callback",
            ["code_verifier"] = verifier
        });
        using var response = await _http.PostAsync($"{_issuer}/oauth/token", content, ct).ConfigureAwait(false);
        return await ReadTokensAsync(response, null, now, ct).ConfigureAwait(false);
    }

    public async Task<OpenAiTokens> RefreshAsync(OpenAiTokens current, DateTimeOffset now, CancellationToken ct = default)
    {
        using var response = await _http.PostAsJsonAsync($"{_issuer}/oauth/token",
            new { grant_type = "refresh_token", client_id = _clientId, refresh_token = current.RefreshToken }, ct).ConfigureAwait(false);
        return await ReadTokensAsync(response, current, now, ct).ConfigureAwait(false);
    }

    private static async Task<OpenAiTokens> ReadTokensAsync(HttpResponseMessage response, OpenAiTokens? previous, DateTimeOffset now, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new AiAuthException($"OpenAI a refusé la connexion (HTTP {(int)response.StatusCode}). Reconnecte-toi.");
        using var doc = JsonDocument.Parse(body);
        var access = Str(doc.RootElement, "access_token");
        if (string.IsNullOrEmpty(access)) throw new AiAuthException("Réponse d'OpenAI illisible (pas de jeton).");
        var refresh = Str(doc.RootElement, "refresh_token") ?? previous?.RefreshToken ?? "";
        var idToken = Str(doc.RootElement, "id_token") ?? previous?.IdToken;
        var account = AccountIdFrom(idToken) ?? AccountIdFrom(access) ?? previous?.AccountId;
        var expires = ExpiryOf(access) ?? now + TimeSpan.FromHours(1);
        return new OpenAiTokens(access, refresh, idToken, account, expires);
    }

    private static string? Str(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static JsonElement? Claims(string? jwt)
    {
        var parts = (jwt ?? "").Split('.');
        if (parts.Length < 2) return null;
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            return JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload))).RootElement.Clone();
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    /// <summary>L'identifiant de compte ChatGPT (revendication « https://api.openai.com/auth » → chatgpt_account_id), ou null.</summary>
    public static string? AccountIdFrom(string? jwt) =>
        Claims(jwt) is { } c && c.TryGetProperty("https://api.openai.com/auth", out var auth) ? Str(auth, "chatgpt_account_id") : null;

    private static DateTimeOffset? ExpiryOf(string jwt) =>
        Claims(jwt) is { } c && c.TryGetProperty("exp", out var exp) && exp.ValueKind == JsonValueKind.Number ? DateTimeOffset.FromUnixTimeSeconds(exp.GetInt64()) : null;
}
