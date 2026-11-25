using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NemoPc.Core.EcoleDirecte;

// EcoleDirecte lu DEPUIS LE PC de l'élève, avec son propre compte. Nemo se présente SOUS SON NOM (<see cref="EdClient.UserAgent"/>) : ni faux navigateur,
// ni fausse origine. Si le service refuse ce PC, Nemo s'arrête là : il ne cherche pas à passer le filtre (voir EdSyncPolicy). L'API n'est pas officielle :
// elle peut changer sans prévenir, et chaque échec doit rester lisible.

public enum EdFailureKind
{
    /// <summary>Le pare-feu du service a répondu 403 : on n'insiste pas.</summary>
    Refused,
    BadCredentials,
    Blocked,
    /// <summary>Le numéro de version de l'API n'est plus accepté (code 517).</summary>
    StaleVersion,
    SessionExpired,
    /// <summary>Une question de sécurité est demandée : seul l'élève y répond.</summary>
    SecurityQuestion,
    Network,
    Protocol
}

public sealed class EdException(EdFailureKind kind, string message) : Exception(message)
{
    public EdFailureKind Kind { get; } = kind;
}

/// <summary>Le couple de confiance rendu par une question de sécurité réussie (réutilisable à la connexion suivante).</summary>
public sealed record EdTrust(string Cn, string Cv);

/// <summary>La question de sécurité et ses propositions, en clair. Nemo ne devine jamais la réponse.</summary>
public sealed record EdQuestion(string Question, IReadOnlyList<string> Choices);

public sealed class EdClient : IDisposable
{
    public const string DefaultApiBase = "https://api.ecoledirecte.com/v3";
    public const string ApiVersion = "4.101.4";
    public const string UserAgent = "NemoRevision/1.0";
    private const int MaxResponseBytes = 8 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly string _apiBase;
    private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);
    private string? _token;
    private string? _twoFactorToken;

    /// <param name="apiBase">L'adresse du service ; seuls les tests en donnent une autre (jamais un réglage ni une variable d'environnement : les identifiants partiraient ailleurs).</param>
    public EdClient(HttpMessageHandler? handler = null, string apiBase = DefaultApiBase)
    {
        _http = new HttpClient(handler ?? new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
        _apiBase = apiBase.TrimEnd('/');
    }

    public void Dispose() => _http.Dispose();

    private sealed record Reply(int Status, JsonObject? Body, string? Gtk);

    private async Task<Reply> SendAsync(HttpMethod method, string url, JsonNode? payload, string? gtk, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (_token is not null) request.Headers.TryAddWithoutValidation("X-Token", _token);
        if (_twoFactorToken is not null) request.Headers.TryAddWithoutValidation("2FA-Token", _twoFactorToken);
        if (gtk is not null) request.Headers.TryAddWithoutValidation("X-GTK", gtk);
        if (_cookies.Count > 0) request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", _cookies.Select(c => c.Key + "=" + c.Value)));
        if (payload is not null)
            request.Content = new StringContent("data=" + Uri.EscapeDataString(payload.ToJsonString()), Encoding.UTF8, "application/x-www-form-urlencoded");

        HttpResponseMessage response;
        string raw;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength > MaxResponseBytes) throw new EdException(EdFailureKind.Protocol, "EcoleDirecte a répondu quelque chose de trop volumineux.");
            await response.Content.LoadIntoBufferAsync(MaxResponseBytes).ConfigureAwait(false);
            raw = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new EdException(EdFailureKind.Network, "EcoleDirecte est injoignable depuis ce PC (réseau coupé ou service arrêté).");
        }
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Forbidden)
                throw new EdException(EdFailureKind.Refused, "EcoleDirecte refuse les requêtes de Nemo depuis ce PC (HTTP 403). Nemo ne cherche pas à passer ce filtre.");
            if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
                foreach (var cookie in cookies) AbsorbCookie(cookie);
            _token = Header(response, "x-token") ?? _token;
            _twoFactorToken = Header(response, "2fa-token") ?? _twoFactorToken;
            JsonObject? body = null;
            if (raw.Length > 0)
            {
                try { body = JsonNode.Parse(raw) as JsonObject; }
                catch (JsonException) { }
            }
            if (Text(body, "token") is { Length: > 0 } fresh) _token = fresh;
            return new Reply((int)response.StatusCode, body, Header(response, "x-gtk"));
        }
    }

    private void AbsorbCookie(string raw)
    {
        var pair = raw.Split(';', 2)[0];
        var eq = pair.IndexOf('=');
        if (eq <= 0) return;
        _cookies[pair[..eq].Trim()] = pair[(eq + 1)..].Trim();
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) && values.FirstOrDefault() is { Length: > 0 } value ? value : null;

    private static string? Text(JsonObject? o, string name) => o?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static int Code(Reply reply) => reply.Body?["code"] is JsonValue v && v.TryGetValue<int>(out var code) ? code
        : throw new EdException(EdFailureKind.Protocol, $"EcoleDirecte a répondu quelque chose d'inattendu (HTTP {reply.Status}).");

    /// <summary>Le champ « code » du corps fait foi : un HTTP 200 ne dit rien de la réussite.</summary>
    private static EdException Failure(int code) => code switch
    {
        505 => new EdException(EdFailureKind.BadCredentials, "EcoleDirecte refuse cet identifiant ou ce mot de passe."),
        516 or 535 => new EdException(EdFailureKind.Blocked, "EcoleDirecte dit que ce compte est bloqué, ou l'établissement indisponible."),
        517 => new EdException(EdFailureKind.StaleVersion, "EcoleDirecte n'accepte plus la version d'API de Nemo : une mise à jour de Nemo est nécessaire."),
        520 or 525 or 526 => new EdException(EdFailureKind.SessionExpired, "La session EcoleDirecte a expiré."),
        _ => new EdException(EdFailureKind.Protocol, $"EcoleDirecte a répondu le code {code}.")
    };

    /// <summary>Le jeton anti-CSRF, à usage unique : redemandé avant chaque connexion. Aucun identifiant n'est envoyé ici.</summary>
    public async Task<string> GtkAsync(CancellationToken ct)
    {
        _cookies.Remove("GTK");
        var reply = await SendAsync(HttpMethod.Get, $"{_apiBase}/login.awp?gtk=1&v={ApiVersion}", null, null, ct).ConfigureAwait(false);
        var gtk = reply.Gtk ?? (_cookies.TryGetValue("GTK", out var cookie) ? cookie : Text(reply.Body, "token"));
        if (!string.IsNullOrEmpty(gtk)) return gtk;
        if (reply.Body?["code"] is not null && Code(reply) is var code && code != 200) throw Failure(code);
        throw new EdException(EdFailureKind.Protocol, $"EcoleDirecte n'a pas donné de jeton de connexion (HTTP {reply.Status}).");
    }

    /// <summary>
    /// La connexion. Rend l'identifiant de l'élève, ou lève <see cref="EdFailureKind.SecurityQuestion"/> si une question de sécurité est demandée.
    /// <paramref name="justAnswered"/> : juste après la réponse, le couple de confiance part à la racine ET dans « fa » (avec « fa » seul, une réponse juste est refusée).
    /// </summary>
    public async Task<string> LoginAsync(string identifier, string password, EdTrust? trust, bool justAnswered, CancellationToken ct)
    {
        if (!justAnswered)
        {
            _token = null;
            _twoFactorToken = null;
        }
        var gtk = await GtkAsync(ct).ConfigureAwait(false);
        var payload = new JsonObject { ["identifiant"] = identifier, ["motdepasse"] = password, ["isReLogin"] = false };
        if (trust is not null && justAnswered)
        {
            payload["cn"] = trust.Cn;
            payload["cv"] = trust.Cv;
        }
        payload["uuid"] = "";
        var factors = new JsonArray();
        if (trust is not null) factors.Add(new JsonObject { ["cn"] = trust.Cn, ["cv"] = trust.Cv, ["uniq"] = false });
        payload["fa"] = factors;
        var reply = await SendAsync(HttpMethod.Post, $"{_apiBase}/login.awp?v={ApiVersion}", payload, gtk, ct).ConfigureAwait(false);
        var code = Code(reply);
        if (code == 250) throw new EdException(EdFailureKind.SecurityQuestion, "EcoleDirecte demande une question de sécurité : réponds-y dans Réglages → EcoleDirecte.");
        if (code != 200) throw Failure(code);
        return StudentId(reply.Body!) ?? throw new EdException(EdFailureKind.Protocol, "EcoleDirecte n'a pas dit quel est le compte élève.");
    }

    /// <summary>Compte élève : l'id du compte. Compte famille : l'id du premier enfant.</summary>
    private static string? StudentId(JsonObject body)
    {
        if (body["data"]?["accounts"] is not JsonArray { Count: > 0 } accounts) return null;
        var account = accounts[0] as JsonObject;
        var child = account?["profile"]?["eleves"] is JsonArray { Count: > 0 } children ? children[0]?["id"] : null;
        var id = (child ?? account?["id"])?.ToString();
        return id is { Length: > 0 and <= 20 } && id.All(char.IsAsciiDigit) ? id : null;
    }

    public async Task<EdQuestion> QuestionAsync(CancellationToken ct)
    {
        var data = await DataAsync("/connexion/doubleauth.awp?verbe=get", new JsonObject(), ct).ConfigureAwait(false) as JsonObject;
        var question = Decode(Text(data, "question"));
        var choices = (data?["propositions"] as JsonArray)?.Select(p => Decode(p?.ToString())).Where(c => c.Length > 0).ToList() ?? [];
        if (question.Length == 0 || choices.Count == 0) throw new EdException(EdFailureKind.Protocol, "La question de sécurité d'EcoleDirecte est illisible.");
        return new EdQuestion(question, choices);
    }

    /// <summary>La réponse choisie par l'élève, parmi les propositions du service, à l'identique. Un seul essai.</summary>
    public async Task<EdTrust> AnswerAsync(string choice, CancellationToken ct)
    {
        var payload = new JsonObject { ["choix"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(choice)) };
        var data = await DataAsync("/connexion/doubleauth.awp?verbe=post", payload, ct).ConfigureAwait(false) as JsonObject;
        return Text(data, "cn") is { Length: > 0 } cn && Text(data, "cv") is { Length: > 0 } cv
            ? new EdTrust(cn, cv)
            : throw new EdException(EdFailureKind.Protocol, "EcoleDirecte n'a pas validé la réponse à la question de sécurité.");
    }

    private static string Decode(string? base64)
    {
        if (string.IsNullOrEmpty(base64)) return "";
        var clean = new string(base64.Where(c => !char.IsWhiteSpace(c)).ToArray());
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(clean.PadRight((clean.Length + 3) / 4 * 4, '='))); }
        catch (FormatException) { return base64; }
    }

    /// <summary>Un appel de lecture (le chemin porte déjà « ?verbe=get ») : le « data » de la réponse réussie.</summary>
    public async Task<JsonNode> DataAsync(string pathAndVerb, JsonObject payload, CancellationToken ct)
    {
        var reply = await SendAsync(HttpMethod.Post, $"{_apiBase}{pathAndVerb}&v={ApiVersion}", payload, null, ct).ConfigureAwait(false);
        var code = Code(reply);
        if (code != 200) throw Failure(code);
        return reply.Body!["data"]?.DeepClone() ?? throw new EdException(EdFailureKind.Protocol, "EcoleDirecte a répondu sans données.");
    }
}
