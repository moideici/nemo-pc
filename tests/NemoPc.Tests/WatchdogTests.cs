using NemoPc.Core.Api;
using NemoPc.Core.Startup;
using NemoPc.Core.Storage;
using System.Net;
using System.Text;
using static NemoPc.Tests.TestData;

namespace NemoPc.Tests;

/// <summary>Revue sécurité tour 3 (M5) : la garde relance l'app tuée pendant un créneau, et l'app signale sa présence au serveur pendant le verrou.</summary>
public class WatchdogTests
{
    [Fact]
    public void La_garde_relance_seulement_pendant_un_creneau_ou_un_verrou_interrompu()
    {
        var slot = Session("s1", Now.AddMinutes(30));
        var plan = PlanOf(true, slot);
        Assert.False(Watchdog.ShouldRelaunch(plan, null, Now)); // 30 min avant : « Quitter » respecté
        Assert.True(Watchdog.ShouldRelaunch(plan, null, Now.AddMinutes(21))); // 9 min avant : relance (préparation)
        Assert.True(Watchdog.ShouldRelaunch(plan, null, Now.AddMinutes(45))); // pendant
        Assert.False(Watchdog.ShouldRelaunch(plan, null, Now.AddMinutes(71))); // après
        Assert.False(Watchdog.ShouldRelaunch(null, null, Now));
        // Planning peu fiable ou ancien : on relance quand même (mieux vaut relancer pour rien que laisser un créneau sans surveillance).
        Assert.True(Watchdog.ShouldRelaunch(PlanOf(false, slot), null, Now.AddMinutes(45)));
        var running = Session("s0", Now.AddMinutes(-10));
        var resumable = new ResumableSession(running, "https://nemo.moideici.tech/exercise/0123456789abcdef", Now.AddMinutes(-1), "https://nemo.moideici.tech");
        Assert.True(Watchdog.ShouldRelaunch(null, resumable, Now));
        Assert.False(Watchdog.ShouldRelaunch(null, resumable, Now.AddHours(1))); // créneau fini
    }

    [Fact]
    public void La_tache_de_garde_se_repete_sans_fin_et_n_est_jamais_arretee_au_bout_de_72_h()
    {
        var xml = Watchdog.TaskXml(@"C:\Apps\Nemo & Co\NemoPc.exe", @"PC\gabor");
        Assert.Contains("<Interval>PT2M</Interval>", xml);
        Assert.Contains("<MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>", xml);
        Assert.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", xml);
        Assert.Contains("<Arguments>--watchdog</Arguments>", xml);
        Assert.Contains("<RunLevel>LeastPrivilege</RunLevel>", xml);
        Assert.Contains("Nemo &amp; Co", xml);
        Assert.Equal(1, xml.Split(@"<UserId>PC\gabor</UserId>").Length - 1);
        System.Xml.Linq.XDocument.Parse(xml.Replace("encoding=\"UTF-16\"", "encoding=\"utf-8\""));
    }

    [Fact]
    public void La_garde_n_est_pas_une_option_de_developpement()
    {
        // Elle doit survivre au filtre du build Release (DevFlags.Filter), sinon la tâche lancerait une app ordinaire.
        Assert.Contains("--watchdog", DevFlags.Filter(["--watchdog"], allowed: false));
    }

    private sealed class Recorder(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public List<(string Url, string Body)> Calls { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add((request.RequestUri!.ToString(), request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task Le_signe_de_vie_part_pendant_le_verrou_et_s_arrete_avec_lui()
    {
        var handler = new Recorder(HttpStatusCode.OK, """{"ok":true}""");
        var api = new NemoApiClient(new HttpClient(handler), new AppConfig("https://nemo.test", "nm_tok"));
        Assert.True(await LockHeartbeat.SendAsync(api, "2026-11-16T17:30", "pc-1"));
        Assert.Equal("https://nemo.test/api/lock/heartbeat", handler.Calls[0].Url);
        Assert.Contains("\"sessionId\":\"2026-11-16T17:30\"", handler.Calls[0].Body);
        Assert.Contains("\"deviceId\":\"pc-1\"", handler.Calls[0].Body);
        Assert.Contains("\"device\":\"pc\"", handler.Calls[0].Body);

        using var cts = new CancellationTokenSource();
        var loop = LockHeartbeat.RunAsync(api, "s1", "pc-1", cts.Token, TimeSpan.FromMilliseconds(30));
        await Task.Delay(200);
        cts.Cancel();
        await loop; // se termine proprement
        var sent = handler.Calls.Count;
        Assert.True(sent >= 3, $"au moins 3 envois attendus, {sent}");
        await Task.Delay(100);
        Assert.Equal(sent, handler.Calls.Count);
        Assert.Equal(60, LockHeartbeat.Interval.TotalSeconds);
    }

    [Fact]
    public async Task Un_vieux_serveur_sans_la_route_ne_derange_rien()
    {
        var api = new NemoApiClient(new HttpClient(new Recorder(HttpStatusCode.NotFound, """{"error":"Not found"}""")), new AppConfig("https://nemo.test", "nm_tok"));
        Assert.False(await LockHeartbeat.SendAsync(api, "s1", "pc-1"));
    }
}
