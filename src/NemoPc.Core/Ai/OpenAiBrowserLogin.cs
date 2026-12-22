using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace NemoPc.Core.Ai;

/// <summary>
/// « Se connecter avec ChatGPT » dans le navigateur : le flux du CLI Codex (openai/codex, codex-rs/login/src/server.rs), PKCE S256 :
///  1. écoute locale sur 127.0.0.1:1455 (repli 1457, les deux seuls ports enregistrés chez OpenAI), chemin /auth/callback ;
///  2. adresse https://auth.openai.com/oauth/authorize (client Codex, scopes, state aléatoire) ouverte dans le navigateur ;
///  3. à la redirection : état vérifié, code échangé contre les jetons (<see cref="OpenAiDeviceAuth.ExchangeCodeAsync"/>).
/// Le mot de passe ne passe jamais par Nemo. Une écoute ne sert qu'une seule connexion : pour réessayer, on en démarre une nouvelle.
/// </summary>
public sealed class OpenAiBrowserLogin : IDisposable
{
    public const int DefaultPort = 1455;
    public const int FallbackPort = 1457;
    public const string Scope = "openid profile email offline_access api.connectors.read api.connectors.invoke";
    public const string Originator = "codex_cli_rs";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

    private readonly TcpListener _listener;
    private readonly OpenAiDeviceAuth _auth;
    private readonly string _state;
    private readonly string _verifier;
    private readonly Func<DateTimeOffset> _clock;
    private int _disposed;

    /// <summary>L'adresse à ouvrir dans le navigateur.</summary>
    public string AuthorizeUrl { get; }
    public string RedirectUri { get; }
    public int Port { get; }

    private OpenAiBrowserLogin(TcpListener listener, OpenAiDeviceAuth auth, string issuer, string clientId, Func<DateTimeOffset> clock)
    {
        _listener = listener;
        _auth = auth;
        _clock = clock;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        RedirectUri = $"http://127.0.0.1:{Port}/auth/callback";
        _state = Base64Url(RandomNumberGenerator.GetBytes(32));
        _verifier = Base64Url(RandomNumberGenerator.GetBytes(64));
        AuthorizeUrl = BuildAuthorizeUrl(issuer, clientId, RedirectUri, Challenge(_verifier), _state);
    }

    /// <summary>
    /// Ouvre l'écoute (premier port libre de <paramref name="ports"/>, par défaut 1455 puis 1457) et prépare l'adresse.
    /// Aucun port libre → <see cref="AuthFailure.PortBusy"/>.
    /// </summary>
    public static OpenAiBrowserLogin Start(OpenAiDeviceAuth auth, string issuer = OpenAiDeviceAuth.Issuer, string clientId = OpenAiDeviceAuth.ClientId,
        int[]? ports = null, Func<DateTimeOffset>? clock = null)
    {
        foreach (var port in ports ?? [DefaultPort, FallbackPort])
        {
            var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            try
            {
                listener.Start(4);
                return new OpenAiBrowserLogin(listener, auth, issuer.TrimEnd('/'), clientId, clock ?? (() => DateTimeOffset.Now));
            }
            catch (SocketException)
            {
                listener.Stop();
            }
        }
        throw new AiAuthException("Les ports 1455 et 1457 sont pris par un autre programme (un autre Codex ouvert ?). Ferme-le puis réessaie, ou utilise le code.", kind: AuthFailure.PortBusy);
    }

    public static string BuildAuthorizeUrl(string issuer, string clientId, string redirectUri, string challenge, string state)
    {
        var query = new (string Key, string Value)[]
        {
            ("response_type", "code"),
            ("client_id", clientId),
            ("redirect_uri", redirectUri),
            ("scope", Scope),
            ("code_challenge", challenge),
            ("code_challenge_method", "S256"),
            ("id_token_add_organizations", "true"),
            ("codex_cli_simplified_flow", "true"),
            ("state", state),
            ("originator", Originator)
        };
        return $"{issuer.TrimEnd('/')}/oauth/authorize?" + string.Join("&", query.Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value)}"));
    }

    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Attend la redirection du navigateur puis échange le code. Libère toujours le port à la fin.</summary>
    public async Task<OpenAiTokens> WaitAsync(TimeSpan? timeout = null, CancellationToken ct = default)
    {
        using var overall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overall.CancelAfter(timeout ?? DefaultTimeout);
        try
        {
            while (true)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(overall.Token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is ObjectDisposedException or SocketException && ct.IsCancellationRequested)
                {
                    throw new OperationCanceledException(ct);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new AiAuthException("Pas de réponse du navigateur (10 minutes). Recommence la connexion.", kind: AuthFailure.Timeout);
                }
                using (client)
                {
                    var tokens = await HandleAsync(client, ct, overall.Token).ConfigureAwait(false);
                    if (tokens is not null) return tokens;
                }
            }
        }
        finally
        {
            Dispose();
        }
    }

    private async Task<OpenAiTokens?> HandleAsync(TcpClient client, CancellationToken userCt, CancellationToken ct)
    {
        var stream = client.GetStream();
        string head;
        try
        {
            using var read = CancellationTokenSource.CreateLinkedTokenSource(ct);
            read.CancelAfter(TimeSpan.FromSeconds(5)); // un navigateur qui se connecte à l'avance sans rien envoyer ne bloque pas l'attente
            head = await ReadHeadAsync(stream, read.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException)
        {
            userCt.ThrowIfCancellationRequested();
            return null;
        }

        var lines = head.Split("\r\n");
        var request = lines[0].Split(' ');
        if (request.Length < 2 || request[0] != "GET") { await RespondAsync(stream, 400, "Requête incorrecte.", ct); return null; }
        var host = lines.Skip(1).Select(l => l.Split(':', 2)).FirstOrDefault(p => p.Length == 2 && p[0].Trim().Equals("Host", StringComparison.OrdinalIgnoreCase))?[1].Trim();
        if (host is not null && host != $"127.0.0.1:{Port}" && host != $"localhost:{Port}") { await RespondAsync(stream, 400, "Hôte inattendu.", ct); return null; }

        var target = request[1];
        var question = target.IndexOf('?');
        var path = question < 0 ? target : target[..question];
        if (path != "/auth/callback") { await RespondAsync(stream, 404, "Introuvable.", ct); return null; }
        var query = System.Web.HttpUtility.ParseQueryString(question < 0 ? "" : target[(question + 1)..]);

        if (!string.Equals(query["state"], _state, StringComparison.Ordinal))
        {
            await RespondAsync(stream, 400, "Cette connexion ne vient pas de Nemo. Ferme cet onglet et recommence depuis Nemo.", ct);
            throw new AiAuthException("La réponse d'OpenAI ne correspond pas à ta demande (état invalide). Recommence la connexion.", kind: AuthFailure.StateMismatch);
        }
        if (query["error"] is { Length: > 0 } error)
        {
            var description = query["error_description"] ?? "";
            var message = error == "access_denied" && description.Contains("missing_codex_entitlement", StringComparison.OrdinalIgnoreCase)
                ? "Ce compte ChatGPT n'a pas accès à Codex. Essaie un autre compte ou un autre forfait."
                : error == "access_denied" ? "Connexion refusée sur la page d'OpenAI. Recommence si c'était une erreur."
                : "OpenAI a refusé la connexion (" + new string(error.Where(c => char.IsLetterOrDigit(c) || c == '_').Take(40).ToArray()) + ").";
            await RespondAsync(stream, 200, message, ct);
            throw new AiAuthException(message, kind: AuthFailure.Denied);
        }
        if (query["code"] is not { Length: > 0 } code)
        {
            await RespondAsync(stream, 400, "Code d'autorisation absent.", ct);
            throw new AiAuthException("OpenAI n'a pas envoyé de code d'autorisation. Recommence la connexion.");
        }

        try
        {
            var tokens = await _auth.ExchangeCodeAsync(code, _verifier, RedirectUri, _clock(), ct).ConfigureAwait(false);
            await RespondAsync(stream, 200, "Connecté. Tu peux fermer cet onglet et revenir à Nemo.", ct);
            return tokens;
        }
        catch (AiAuthException ex)
        {
            await RespondAsync(stream, 200, ex.Message, CancellationToken.None);
            throw;
        }
    }

    private static async Task<string> ReadHeadAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[8192];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), ct).ConfigureAwait(false);
            if (read == 0) break;
            length += read;
            var text = Encoding.ASCII.GetString(buffer, 0, length);
            var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end >= 0) return text[..end];
        }
        return Encoding.ASCII.GetString(buffer, 0, length);
    }

    private static async Task RespondAsync(NetworkStream stream, int status, string text, CancellationToken ct)
    {
        var html = $"<!doctype html><html lang=\"fr\"><meta charset=\"utf-8\"><title>Nemo</title><body style=\"font-family:system-ui;margin:3rem\"><p>{text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")}</p></body></html>";
        var body = Encoding.UTF8.GetBytes(html);
        var reason = status switch { 200 => "OK", 400 => "Bad Request", _ => "Not Found" };
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {reason}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
        try
        {
            await stream.WriteAsync(head, ct).ConfigureAwait(false);
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { }
    }

    /// <summary>Ferme l'écoute et libère le port (appelé aussi à la fin de <see cref="WaitAsync"/>).</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0) _listener.Stop();
    }
}
