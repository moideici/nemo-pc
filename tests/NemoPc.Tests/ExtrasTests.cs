using System.Net;
using System.Text;
using NemoPc.Core.Api;

namespace NemoPc.Tests;

public class ExtrasTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Last = request;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return respond(request);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public void Les_preferences_inconnues_ou_illisibles_donnent_les_reglages_par_defaut()
    {
        Assert.Equal(SharedPrefs.Default, SharedPrefs.Parse(null));
        Assert.Equal(SharedPrefs.Default, SharedPrefs.Parse("pas du json"));
        var prefs = SharedPrefs.Parse("""{"prefs":{"comfort":{"text":"large","theme":"dark","motion":"bizarre"},"quiet":{"enabled":true,"from":"21:30","to":"06:45"}}}""");
        Assert.Equal("large", prefs.Comfort.Text);
        Assert.Equal("normal", prefs.Comfort.Motion);
        Assert.Equal(true, prefs.Comfort.ForcedDark);
        Assert.Equal(new QuietHours(true, "21:30", "06:45"), prefs.Quiet);
        Assert.Null(new Comfort().ForcedDark);
        Assert.Equal(false, new Comfort(Theme: "light").ForcedDark);
    }

    [Fact]
    public void Les_heures_calmes_passent_minuit_et_se_desactivent()
    {
        var night = new QuietHours(true, "22:00", "07:00");
        Assert.True(night.IsQuietAt(23 * 60));
        Assert.True(night.IsQuietAt(3 * 60));
        Assert.False(night.IsQuietAt(7 * 60));
        Assert.False(night.IsQuietAt(12 * 60));
        Assert.True(new QuietHours(true, "12:00", "14:00").IsQuietAt(13 * 60));
        Assert.False((night with { Enabled = false }).IsQuietAt(23 * 60));
        Assert.False(new QuietHours(true, "08:00", "08:00").IsQuietAt(8 * 60));
        Assert.False(new QuietHours(true, "pas une heure", "07:00").IsQuietAt(2 * 60));
    }

    [Fact]
    public void Les_versions_se_comparent_en_nombres_pas_en_texte()
    {
        Assert.Equal(-1, VersionCheck.Compare("0.1.9", "0.1.10"));
        Assert.Equal(0, VersionCheck.Compare("0.1.4 ff54395abc", "0.1.4"));
        Assert.Equal(1, VersionCheck.Compare("1.0", "0.99.99"));
        Assert.Equal("0.1.4", VersionCheck.InstalledFrom("0.1.4 ff543952fd7242482945357f3e05c0dd2816008d\n"));
        Assert.Null(VersionCheck.InstalledFrom(null));
        Assert.Null(VersionCheck.InstalledFrom("pas une version"));
        const string versions = """{"versions":{"pc":{"latest":"0.1.6","minimum":"0.1.4"}}}""";
        Assert.Equal(UpdateStatus.Required, VersionCheck.Status("0.1.2", versions));
        Assert.Equal(UpdateStatus.Update, VersionCheck.Status("0.1.4", versions));
        Assert.Equal(UpdateStatus.Ok, VersionCheck.Status("0.1.9", versions));
        Assert.Equal(UpdateStatus.Ok, VersionCheck.Status(null, versions));
        Assert.Equal(UpdateStatus.Ok, VersionCheck.Status("0.1.1", "{}"));
        Assert.Equal(UpdateStatus.Ok, VersionCheck.Status("0.1.1", "pas du json"));
    }

    [Theory]
    [InlineData("abcd-efgh", "ABCDEFGH")]
    [InlineData("  ABCD EFGH ", "ABCDEFGH")]
    [InlineData("https://nemo.moideici.tech/lier/ABCD-EFGH", "ABCDEFGH")]
    public void Le_code_de_liaison_tolere_tirets_espaces_minuscules_et_adresse(string input, string expected) => Assert.Equal(expected, LinkCode.Normalize(input));

    [Theory]
    [InlineData("ABCDEFG")]
    [InlineData("ABCDEFG0")]
    [InlineData(null)]
    [InlineData("")]
    public void Un_code_invalide_est_refuse(string? input) => Assert.Null(LinkCode.Normalize(input));

    [Fact]
    public async Task L_echange_du_code_rend_le_jeton_et_le_serveur()
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.OK, """{"token":"nm_secret","server":"https://nemo.moideici.tech"}"""));
        using var http = new HttpClient(handler);
        var (server, token) = await LinkCode.RedeemAsync(http, "https://nemo.moideici.tech/", "ABCDEFGH");
        Assert.Equal("https://nemo.moideici.tech/api/link/redeem", handler.Last!.RequestUri!.ToString());
        Assert.Contains("ABCDEFGH", handler.LastBody);
        Assert.Null(handler.Last.Headers.Authorization);
        Assert.Equal("https://nemo.moideici.tech", server);
        Assert.Equal("nm_secret", token);
    }

    [Fact]
    public async Task L_echange_d_un_mauvais_code_remonte_le_message_du_serveur()
    {
        using var http = new HttpClient(new FakeHandler(_ => Json(HttpStatusCode.BadRequest, """{"error":"Code invalide ou expiré."}""")));
        var ex = await Assert.ThrowsAsync<NemoApiException>(() => LinkCode.RedeemAsync(http, "https://x.test", "ABCDEFGH"));
        Assert.Equal(400, ex.Status);
        Assert.Equal("Code invalide ou expiré.", ex.Message);
        using var noToken = new HttpClient(new FakeHandler(_ => Json(HttpStatusCode.OK, """{"server":"https://x.test"}""")));
        var missing = await Assert.ThrowsAsync<NemoApiException>(() => LinkCode.RedeemAsync(noToken, "https://x.test", "ABCDEFGH"));
        Assert.Equal(-1, missing.Status);
    }

    [Fact]
    public async Task Les_versions_publiees_sont_lues_sans_jeton_et_un_serveur_muet_donne_null()
    {
        var handler = new FakeHandler(_ => Json(HttpStatusCode.OK, """{"versions":{}}"""));
        using var http = new HttpClient(handler);
        Assert.Equal("""{"versions":{}}""", await LinkCode.GetVersionsJsonAsync(http, "https://x.test/"));
        Assert.Null(handler.Last!.Headers.Authorization);
        using var down = new HttpClient(new FakeHandler(_ => throw new HttpRequestException("réseau")));
        Assert.Null(await LinkCode.GetVersionsJsonAsync(down, "https://x.test"));
    }

    [Fact]
    public async Task Le_preavis_dedoublonne_et_les_preferences_passent_par_le_client()
    {
        var handler = new FakeHandler(r => r.RequestUri!.AbsolutePath.EndsWith("/api/me/prefs")
            ? Json(HttpStatusCode.OK, """{"prefs":{"comfort":{"theme":"dark"},"quiet":{"enabled":true}}}""")
            : Json(HttpStatusCode.OK, """{"claimed":false}"""));
        using var http = new HttpClient(handler);
        var client = new NemoApiClient(http, new NemoPc.Core.Storage.AppConfig("https://x.test", "nm_t"));
        Assert.False(await client.ClaimWarnNoticeAsync("pc-1", "session-9"));
        Assert.Contains("\"kind\":\"warn\"", handler.LastBody);
        Assert.Contains("\"sessionId\":\"session-9\"", handler.LastBody);
        var prefs = await client.GetPrefsAsync();
        Assert.Equal(true, prefs.Comfort.ForcedDark);
        Assert.True(prefs.Quiet.Enabled);
        Assert.Equal("Bearer", handler.Last!.Headers.Authorization!.Scheme);
    }
}
