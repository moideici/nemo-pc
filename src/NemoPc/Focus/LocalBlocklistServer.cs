using System.Net;
using System.Text;
using System.Text.Json;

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
    private const int Port = 58734;

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;

    public void Start(Func<IReadOnlyList<string>> getCurrentDomains)
    {
        try
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            listener.Start();
            _listener = listener;
            _cts = new CancellationTokenSource();
            _ = ServeLoopAsync(listener, getCurrentDomains, _cts.Token);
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

    private static async Task ServeLoopAsync(HttpListener listener, Func<IReadOnlyList<string>> getCurrentDomains, CancellationToken ct)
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

            try
            {
                HandleRequest(context, getCurrentDomains());
            }
            catch (Exception ex)
            {
                Log.Warn("Serveur local de blocage (extension Zen) : réponse impossible : " + ex.Message);
            }
        }
    }

    private static void HandleRequest(HttpListenerContext context, IReadOnlyList<string> domains)
    {
        context.Response.AddHeader("Access-Control-Allow-Origin", "*");
        // Chrome (acces reseau local) : une page https qui sonde 127.0.0.1 envoie un preflight qui doit l'autoriser.
        context.Response.AddHeader("Access-Control-Allow-Private-Network", "true");

        if (context.Request.HttpMethod == "OPTIONS")
        {
            context.Response.AddHeader("Access-Control-Allow-Methods", "GET");
            context.Response.AddHeader("Access-Control-Allow-Headers", "*");
            context.Response.StatusCode = 204;
        }
        else if (context.Request.HttpMethod == "GET" && context.Request.Url?.AbsolutePath == "/ping")
        {
            // Sonde de presence : le site Nemo n'affiche certains boutons (ex. « QCM sur cette fiche ») que si l'app PC tourne.
            var bytes = Encoding.UTF8.GetBytes("{\"app\":\"nemo-pc\"}");
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = bytes.Length;
            context.Response.OutputStream.Write(bytes, 0, bytes.Length);
        }
        else if (context.Request.HttpMethod == "GET" && context.Request.Url?.AbsolutePath == "/blocklist")
        {
            var json = JsonSerializer.Serialize(new { domains });
            var bytes = Encoding.UTF8.GetBytes(json);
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
}
