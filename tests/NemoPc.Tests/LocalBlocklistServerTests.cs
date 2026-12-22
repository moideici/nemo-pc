using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using NemoPc.Core.Focus;
using NemoPc.Focus;

namespace NemoPc.Tests;

/// <summary>
/// Le serveur local de l'extension Zen répond tout de suite (mesuré à 7 s sur /blocklist, contre /ping immédiat) : une requête lente
/// (ex. /open qui attend la fenêtre) ne retient pas les autres, et la liste est lue à chaque requête.
/// </summary>
public class LocalBlocklistServerTests
{
    private const string Site = "https://nemo.example";

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static HttpClient Client(int port) => new() { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(20) };

    [Fact]
    public async Task Blocklist_et_ping_repondent_vite_avec_la_liste_du_moment()
    {
        var port = FreePort();
        var domains = new List<string> { "youtube.com", "www.youtube.com" };
        var server = new LocalBlocklistServer();
        server.Start(() => domains.ToList(), serverUrl: Site, port: port);
        try
        {
            using var http = Client(port);
            var clock = Stopwatch.StartNew();
            var first = await http.GetStringAsync("/blocklist");
            Assert.Equal("{\"domains\":[\"youtube.com\",\"www.youtube.com\"]}", first);
            Assert.Contains("\"app\":\"nemo-pc\"", await http.GetStringAsync("/ping"));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"réponses en {clock.ElapsedMilliseconds} ms");

            domains.Clear();
            Assert.Equal("{\"domains\":[]}", await http.GetStringAsync("/blocklist"));
        }
        finally { server.Stop(); }
    }

    [Fact]
    public async Task Une_ouverture_lente_ne_retient_pas_la_liste_de_blocage()
    {
        var port = FreePort();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource();
        var server = new LocalBlocklistServer();
        server.Start(() => ["a.com"], target =>
        {
            entered.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(15)); // la fenêtre met du temps à répondre
            return new OpenOutcome("window");
        }, Site, port);
        try
        {
            using var http = Client(port);
            var open = new HttpRequestMessage(HttpMethod.Post, "/open") { Content = new StringContent("") };
            open.Headers.Add("Origin", Site);
            var opening = http.SendAsync(open);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var clock = Stopwatch.StartNew();
            Assert.Equal("{\"domains\":[\"a.com\"]}", await http.GetStringAsync("/blocklist"));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"/blocklist a attendu {clock.ElapsedMilliseconds} ms");

            release.Set();
            Assert.Equal(HttpStatusCode.OK, (await opening).StatusCode);
        }
        finally { release.Set(); server.Stop(); }
    }

    [Fact]
    public async Task Une_page_quelconque_reste_refusee()
    {
        var port = FreePort();
        var server = new LocalBlocklistServer();
        server.Start(() => ["a.com"], serverUrl: Site, port: port);
        try
        {
            using var http = Client(port);
            var request = new HttpRequestMessage(HttpMethod.Get, "/blocklist");
            request.Headers.Add("Origin", "https://autre.example");
            Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(request)).StatusCode);
        }
        finally { server.Stop(); }
    }
}
