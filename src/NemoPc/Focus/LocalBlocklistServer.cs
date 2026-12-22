using System.Net;
using System.Text;
using System.Text.Json;
using NemoPc.Core.Focus;

namespace NemoPc.Focus;

/// <summary>
/// Petit serveur HTTP en boucle locale (jamais exposé hors machine) qui donne à l'extension navigateur
/// Zen la liste de domaines à bloquer EN CE MOMENT — voir <c>zen-extension/</c>. Complète le blocage par
/// fichier hosts (<see cref="HostsBlocker"/>), qui ne suffit pas pour Zen (DNS sécurisé propre à Gecko,
/// non touché par la désactivation du DoH Chrome/Edge).
/// </summary>
internal sealed class LocalBlocklistServer
{
    // Port fixe choisi arbitrairement, documenté ici et côté extension (zen-extension/background.js).
    public const int DefaultPort = 58734;

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;

    /// <param name="onOpen">appelé (sur n'importe quel thread) quand une page du site Nemo demande « Ouvrir l'app » ou suit un lien : reçoit la cible déjà validée
    /// (voir LocalOpenRequest), lance l'action sur le thread de l'interface et renvoie ce qui a été lancé (ou le refus)</param>
    /// <param name="serverUrl">adresse du serveur Nemo configuré : seule son origine peut demander l'ouverture (voir LocalOpenPolicy)</param>
    /// <param name="port">un autre port que <see cref="DefaultPort"/> : essais seulement</param>
    public void Start(Func<IReadOnlyList<string>> getCurrentDomains, Func<OpenTarget, OpenOutcome>? onOpen = null, string? serverUrl = null, int port = DefaultPort)
    {
        try
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            listener.Start();
            _listener = listener;
            _cts = new CancellationTokenSource();
            _ = Task.Run(() => BlocklistJson([])); // le sérialiseur est chauffé avant la première requête de l'extension
            _ = ServeLoopAsync(listener, port, getCurrentDomains, onOpen, serverUrl, _cts.Token);
        }
        catch (Exception ex)
        {
            // Fonctionnalité complémentaire (extension Zen) : jamais bloquant pour le cœur de l'app si le
            // port est pris ou le bind échoue.
            Log.Warn("Serveur local de blocage (extension Zen) non démarré : " + ex.Message);
        }
    }

    public void Stop()
    {
        _cts?.Cancel();
        _listener?.Stop();
        _listener?.Close();
        _listener = null;
    }

    private static async Task ServeLoopAsync(HttpListener listener, int port, Func<IReadOnlyList<string>> getCurrentDomains, Func<OpenTarget, OpenOutcome>? onOpen, string? serverUrl, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().WaitAsync(ct);
            }
            catch (Exception) when (ct.IsCancellationRequested || !listener.IsListening)
            {
                return; // arret normal (Stop() appele)
            }
            catch (Exception ex)
            {
                Log.Warn("Serveur local de blocage (extension Zen) : requête ignorée : " + ex.Message);
                continue;
            }

            // Une requête par tâche : un /open lent ne retient plus /blocklist ni /ping derrière lui (la boucle ne fait qu'accepter).
            _ = Task.Run(() =>
            {
                try
                {
                    HandleRequest(context, port, getCurrentDomains, onOpen, serverUrl);
                }
                catch (Exception ex)
                {
                    Log.Warn("Serveur local de blocage (extension Zen) : réponse impossible : " + ex.Message);
                    try { context.Response.Abort(); } catch (Exception) { /* connexion déjà fermée */ }
                }
            });
        }
    }

    /// <summary>Le corps de /blocklist : {"domains":[…]} (la liste est lue à chaque requête, jamais gardée).</summary>
    private static string BlocklistJson(IReadOnlyList<string> domains) => "{\"domains\":" + JsonSerializer.Serialize(domains) + "}";

    private static void HandleRequest(HttpListenerContext context, int port, Func<IReadOnlyList<string>> getCurrentDomains, Func<OpenTarget, OpenOutcome>? onOpen, string? serverUrl)
    {
        // Plus de « * » : seuls le site Nemo configuré, l'extension et les programmes locaux lisent ce serveur (voir LocalServerAccess).
        var origin = context.Request.Headers["Origin"];
        var path = context.Request.Url?.AbsolutePath;
        context.Response.AddHeader("Vary", "Origin");
        if (LocalServerAccess.CorsOrigin(origin, serverUrl) is { } allowedOrigin)
        {
            context.Response.AddHeader("Access-Control-Allow-Origin", allowedOrigin);
            // Chrome (acces reseau local) : une page https qui sonde 127.0.0.1 envoie un preflight qui doit l'autoriser.
            context.Response.AddHeader("Access-Control-Allow-Private-Network", "true");
        }

        if (!LocalServerAccess.IsLocalHost(context.Request.Headers["Host"], port) || !LocalServerAccess.MayRead(path, origin, serverUrl))
        {
            context.Response.StatusCode = path is "/blocklist" or "/ping" or "/open" ? 403 : 404;
        }
        else if (context.Request.HttpMethod == "OPTIONS")
        {
            context.Response.AddHeader("Access-Control-Allow-Methods", "GET, POST");
            context.Response.AddHeader("Access-Control-Allow-Headers", "Content-Type");
            context.Response.StatusCode = 204;
        }
        else if (context.Request.HttpMethod == "GET" && context.Request.Url?.AbsolutePath == "/ping")
        {
            // Sonde de presence : le site Nemo n'affiche certains boutons (ex. « QCM sur cette fiche ») que si l'app PC tourne.
            // open:true = cette version sait ouvrir sa fenêtre à la demande du site (bouton « Ouvrir l'app ») ;
            // openPath:true = elle comprend aussi le corps {"path":"/exercise/…"} et lance ce que le lien demande.
            var bytes = Encoding.UTF8.GetBytes("{\"app\":\"nemo-pc\",\"open\":true,\"openPath\":true}");
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = bytes.Length;
            context.Response.OutputStream.Write(bytes, 0, bytes.Length);
        }
        else if (context.Request.HttpMethod == "POST" && context.Request.Url?.AbsolutePath == "/open")
        {
            // Bouton « Ouvrir l'app » du site Nemo : seulement depuis une page du site configuré (jamais un site quelconque).
            if (onOpen is null || !LocalOpenPolicy.IsAllowed(context.Request.Headers["Origin"], serverUrl))
            {
                context.Response.StatusCode = 403;
            }
            else if (LocalOpenRequest.ParseBody(ReadBody(context.Request)) is not { } target)
            {
                // Chemin hors liste blanche (ou corps illisible) : jamais interprété.
                WriteJson(context.Response, 400, OpenOutcome.Refused("bad-path").ToJson());
            }
            else
            {
                var outcome = onOpen(target);
                WriteJson(context.Response, outcome.Ok ? 200 : 409, outcome.ToJson());
            }
        }
        else if (context.Request.HttpMethod == "GET" && context.Request.Url?.AbsolutePath == "/blocklist")
        {
            var bytes = Encoding.UTF8.GetBytes(BlocklistJson(getCurrentDomains()));
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = bytes.Length;
            context.Response.OutputStream.Write(bytes, 0, bytes.Length);
        }
        else
        {
            context.Response.StatusCode = 404;
        }

        context.Response.OutputStream.Close();
    }

    /// <summary>Corps de la requête, borné (un chemin tient en quelques dizaines d'octets) : plus gros = ignoré (donc refusé plus loin).</summary>
    private static string ReadBody(HttpListenerRequest request)
    {
        if (!request.HasEntityBody || request.ContentLength64 > 2048) return request.HasEntityBody ? "{\"path\":\"\"}" : "";
        using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static void WriteJson(HttpListenerResponse response, int status, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        response.StatusCode = status;
        response.ContentType = "application/json";
        response.ContentLength64 = bytes.Length;
        response.OutputStream.Write(bytes, 0, bytes.Length);
    }
}
