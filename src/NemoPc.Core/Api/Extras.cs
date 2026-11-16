using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using NemoPc.Core.Models;
using NemoPc.Core.Storage;

namespace NemoPc.Core.Api;

// Les ajouts du 14/10/2026 qui parlent au serveur (nemo-https) : préférences communes (confort, heures calmes), versions des apps, code de
// liaison. Du texte pur et des appels HTTP injectables : testable sans fenêtre.

/// <summary>Le mode confort commun à tous les appareils (src/prefs.js du serveur). Une valeur inconnue = la valeur par défaut.</summary>
public sealed record Comfort(string Text = "normal", string Spacing = "normal", string Contrast = "normal", string Motion = "normal", string Theme = "auto")
{
    /// <summary>true = sombre forcé, false = clair forcé, null = suivre Windows.</summary>
    public bool? ForcedDark => Theme switch { "dark" => true, "light" => false, _ => null };
}

/// <summary>Les heures calmes : pas de notification d'annonce dans cette plage (heure locale du PC, comme le planning).</summary>
public sealed record QuietHours(bool Enabled = false, string From = "22:00", string To = "07:00")
{
    private static readonly Regex Hhmm = new(@"^([01]\d|2[0-3]):([0-5]\d)$");
    private static int? Minutes(string text) => Hhmm.Match(text ?? "") is { Success: true } m ? int.Parse(m.Groups[1].Value) * 60 + int.Parse(m.Groups[2].Value) : null;

    /// <summary>Vrai si <paramref name="minutes"/> (depuis minuit) tombe dans la plage, qui peut passer minuit (22:00 → 07:00).</summary>
    public bool IsQuietAt(int minutes)
    {
        if (!Enabled || Minutes(From) is not { } a || Minutes(To) is not { } b || a == b) return false;
        return a < b ? minutes >= a && minutes < b : minutes >= a || minutes < b;
    }

    public bool IsQuietAt(DateTimeOffset now) => IsQuietAt(now.LocalDateTime.Hour * 60 + now.LocalDateTime.Minute);
}

public sealed record SharedPrefs(Comfort Comfort, QuietHours Quiet)
{
    public static SharedPrefs Default { get; } = new(new Comfort(), new QuietHours());

    private static readonly string[] Texts = { "normal", "large", "xlarge" };
    private static readonly string[] Themes = { "auto", "light", "dark" };

    private static string Pick(JsonElement obj, string key, string[] allowed, string fallback) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && allowed.Contains(v.GetString()) ? v.GetString()! : fallback;

    /// <summary>Lit la réponse de GET /api/me/prefs (ou son contenu seul). Illisible = les réglages par défaut, jamais une exception.</summary>
    public static SharedPrefs Parse(string? json)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("prefs", out var inner)) root = inner;
            var comfort = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("comfort", out var c) ? c : default;
            var quiet = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("quiet", out var q) ? q : default;
            return new SharedPrefs(
                new Comfort(
                    Pick(comfort, "text", Texts, "normal"), Pick(comfort, "spacing", new[] { "normal", "wide" }, "normal"),
                    Pick(comfort, "contrast", new[] { "normal", "high" }, "normal"), Pick(comfort, "motion", new[] { "normal", "reduced" }, "normal"),
                    Pick(comfort, "theme", Themes, "auto")),
                new QuietHours(
                    quiet.ValueKind == JsonValueKind.Object && quiet.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True,
                    quiet.ValueKind == JsonValueKind.Object && quiet.TryGetProperty("from", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString()! : "22:00",
                    quiet.ValueKind == JsonValueKind.Object && quiet.TryGetProperty("to", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "07:00"));
        }
        catch (JsonException)
        {
            return Default;
        }
    }
}

public enum UpdateStatus { Ok, Update, Required }

/// <summary>Compare la version installée (« 0.1.4 » ou le contenu de version.txt « 0.1.4 ff54395… ») à ce que le serveur publie (GET /api/version).</summary>
public static class VersionCheck
{
    public static int Compare(string? a, string? b)
    {
        static int[] Parts(string? v) => (v ?? "").Split('.', ' ', '-').Take(4).Select(x => int.TryParse(x, out var n) ? n : 0).ToArray();
        var pa = Parts(a);
        var pb = Parts(b);
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var d = (i < pa.Length ? pa[i] : 0) - (i < pb.Length ? pb[i] : 0);
            if (d != 0) return d < 0 ? -1 : 1;
        }
        return 0;
    }

    public static UpdateStatus Status(string? installed, string? versionsJson)
    {
        if (string.IsNullOrWhiteSpace(installed) || string.IsNullOrWhiteSpace(versionsJson)) return UpdateStatus.Ok;
        try
        {
            using var doc = JsonDocument.Parse(versionsJson);
            if (!doc.RootElement.TryGetProperty("versions", out var versions) || !versions.TryGetProperty("pc", out var pc)) return UpdateStatus.Ok;
            var minimum = pc.TryGetProperty("minimum", out var m) ? m.GetString() : null;
            var latest = pc.TryGetProperty("latest", out var l) ? l.GetString() : null;
            if (!string.IsNullOrEmpty(minimum) && Compare(installed, minimum) < 0) return UpdateStatus.Required;
            if (!string.IsNullOrEmpty(latest) && Compare(installed, latest) < 0) return UpdateStatus.Update;
            return UpdateStatus.Ok;
        }
        catch (JsonException)
        {
            return UpdateStatus.Ok;
        }
    }

    /// <summary>La version installée : « 0.1.4 » lue dans version.txt (« 0.1.4 ff54395… »), ou null (build local sans version.txt).</summary>
    public static string? InstalledFrom(string? versionTxt)
    {
        var first = (versionTxt ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first is not null && Regex.IsMatch(first, @"^\d+(\.\d+){1,3}$") ? first : null;
    }
}

/// <summary>Le code de liaison (src/linkCode.js du serveur) : 8 caractères d'un alphabet sans ambiguïté ; tolère minuscules, tirets, espaces et une adresse /lier/&lt;code&gt;.</summary>
public static class LinkCode
{
    private const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    public static string? Normalize(string? input)
    {
        var text = (input ?? "").Trim();
        var m = Regex.Match(text, @"/lier/([A-Za-z0-9-]+)");
        if (m.Success) text = m.Groups[1].Value;
        text = Regex.Replace(text.ToUpperInvariant(), @"[\s-]", "");
        return text.Length == 8 && text.All(Alphabet.Contains) ? text : null;
    }

    /// <summary>Échange le code (usage unique, 5 min) contre le jeton du profil. Renvoie (adresse du serveur, jeton) ; lève NemoApiException avec le message du serveur.</summary>
    public static async Task<(string ServerUrl, string Token)> RedeemAsync(HttpClient http, string serverUrl, string code, CancellationToken ct = default)
    {
        var baseUrl = serverUrl.TrimEnd('/');
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsJsonAsync($"{baseUrl}/api/link/redeem", new { code }, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new NemoApiException(0, "Serveur injoignable : " + ex.Message);
        }
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        if (!response.IsSuccessStatusCode)
        {
            var message = doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() : null;
            throw new NemoApiException((int)response.StatusCode, string.IsNullOrEmpty(message) ? $"Erreur {(int)response.StatusCode}." : message);
        }
        var token = doc.RootElement.TryGetProperty("token", out var t) ? t.GetString() : null;
        if (string.IsNullOrWhiteSpace(token)) throw new NemoApiException(-1, "Réponse sans jeton.");
        var server = doc.RootElement.TryGetProperty("server", out var s) ? AppConfig.NormalizeServerUrl(s.GetString(), allowHttp: baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) : null;
        return (server ?? baseUrl, token);
    }

    /// <summary>Les versions publiées (GET /api/version, public : aucun jeton). Texte JSON brut, ou null si le serveur ne répond pas.</summary>
    public static async Task<string?> GetVersionsJsonAsync(HttpClient http, string serverUrl, CancellationToken ct = default)
    {
        try
        {
            return await http.GetStringAsync($"{serverUrl.TrimEnd('/')}/api/version", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }
}
