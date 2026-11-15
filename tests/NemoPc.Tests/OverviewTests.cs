using System.Net;
using System.Text;
using NemoPc.Core.Api;
using NemoPc.Core.Storage;

namespace NemoPc.Tests;

public class OverviewTests
{
    private const string Full = """
    {
      "name": "Léa",
      "week": { "exercises": 4, "answered": 19, "rate": 0.74, "previousRate": 0.6, "grade20": 15, "activeDays": 3, "best": "Maths", "fragile": "SVT", "improved": null },
      "streakDays": 3,
      "activity": [ { "date": "2026-10-14", "count": 2 }, { "date": "2026-10-15", "count": 0 } ],
      "subjects": [
        { "subject": "Maths", "accent": 4, "latest": 0.8, "trend": "up", "points": [0.4, 0.6, 0.8], "sessions": 3, "lastAt": "2026-10-15T08:00:00.000Z" },
        { "subject": "Anglais", "accent": 9, "latest": null, "trend": "none", "points": [], "sessions": 0, "lastAt": null },
        { "accent": 1 }
      ],
      "due": 5,
      "nextSession": { "startsAt": "2026-10-15T15:00:00Z", "endsAt": "2026-10-15T15:25:00Z", "start": "17:00", "end": "17:25", "minutes": 25, "label": "Maths", "inProgress": false },
      "nextExam": { "subject": "SVT", "date": "2026-10-22", "daysLeft": 7, "label": "dans 7 jours", "todaySession": true },
      "recent": [ { "id": "abc", "title": "QCM", "subject": "Maths", "type": "qcm", "createdAt": "2026-10-15T08:00:00.000Z", "score": 4, "total": 5 } ]
    }
    """;

    [Fact]
    public void Lit_la_reponse_complete_du_serveur()
    {
        var o = Overview.Parse(Full);
        Assert.Equal("Léa", o.Name);
        Assert.Equal(4, o.Week.Exercises);
        Assert.Equal(15, o.Week.Grade20);
        Assert.Equal("SVT", o.Week.Fragile);
        Assert.Null(o.Week.Improved);
        Assert.Equal(3, o.StreakDays);
        Assert.Equal(2, o.Activity.Count);
        Assert.Equal(5, o.Due);
        Assert.Equal("17:00", o.NextSession!.Start);
        Assert.Equal(25, o.NextSession.Minutes);
        Assert.Equal(7, o.NextExam!.DaysLeft);
        Assert.True(o.NextExam.TodaySession);
        Assert.Equal(4, o.Recent[0].Score);
    }

    [Fact]
    public void La_serie_est_celle_du_jeu_avec_ses_repos_et_repli_sur_l_ancien_champ()
    {
        // Le serveur donne `streak` (série du jeu) ; `streakDays` n'est que son ancien nom. Un serveur plus ancien n'a que `streakDays`.
        var o = Overview.Parse("""{ "streak": 8, "streakDays": 3, "rest": 1 }""");
        Assert.Equal(8, o.StreakDays);
        Assert.Equal(1, o.Rest);
        Assert.Equal(3, Overview.Parse("""{ "streakDays": 3 }""").StreakDays);
        Assert.Equal(0, Overview.Parse("""{ "streak": -2 }""").StreakDays);
        Assert.NotEqual(Overview.Parse("""{ "streak": 8, "rest": 0 }""").Signature, Overview.Parse("""{ "streak": 8, "rest": 1 }""").Signature);
    }

    [Fact]
    public void Les_matieres_sans_nom_sont_ecartees_et_la_couleur_reste_dans_la_palette()
    {
        var o = Overview.Parse(Full);
        Assert.Equal(["Maths", "Anglais"], o.Subjects.Select(s => s.Subject));
        Assert.Equal(4, o.Subjects[0].Accent);
        Assert.Equal(4, o.Subjects[1].Accent); // 9 ramené à 4 : jamais hors des cinq couleurs
        Assert.Null(o.Subjects[1].Latest);
        Assert.Equal("none", o.Subjects[1].Trend);
        Assert.Equal([0.4, 0.6, 0.8], o.Subjects[0].Points);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("pas du json")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void Une_reponse_vide_ou_illisible_donne_un_accueil_vide_sans_exception(string? json)
    {
        var o = Overview.Parse(json);
        Assert.Equal(0, o.Week.Exercises);
        Assert.Empty(o.Subjects);
        Assert.Null(o.NextSession);
        Assert.Null(o.NextExam);
    }

    [Fact]
    public void Une_seance_sans_dates_valides_est_ignoree()
    {
        var o = Overview.Parse("""{ "nextSession": { "startsAt": "hier", "endsAt": 3 }, "nextExam": { "daysLeft": 2 } }""");
        Assert.Null(o.NextSession);
        Assert.Null(o.NextExam);
    }

    [Fact]
    public void La_signature_change_quand_les_chiffres_changent_seulement()
    {
        var a = Overview.Parse(Full);
        Assert.Equal(a.Signature, Overview.Parse(Full).Signature);
        Assert.NotEqual(a.Signature, Overview.Parse(Full.Replace("\"due\": 5", "\"due\": 6")).Signature);
        Assert.Equal(a.Signature, Overview.Parse(Full.Replace("\"name\": \"Léa\"", "\"name\": \"Zoé\"")).Signature);
    }

    [Theory]
    [InlineData(9, "Bonjour")]
    [InlineData(17, "Bonjour")]
    [InlineData(18, "Bonsoir")]
    [InlineData(2, "Bonsoir")]
    [InlineData(5, "Bonjour")]
    public void La_salutation_suit_l_heure(int hour, string expected) => Assert.Equal(expected, Overview.Greeting(hour));

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { Last = request; return Task.FromResult(respond(request)); }
    }

    [Fact]
    public async Task Le_client_lit_GET_api_me_overview_avec_le_jeton()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Full, Encoding.UTF8, "application/json") });
        var api = new NemoApiClient(new HttpClient(handler), new AppConfig("https://nemo.test", "tok"));
        var o = await api.GetOverviewAsync();
        Assert.Equal("https://nemo.test/api/me/overview", handler.Last!.RequestUri!.ToString());
        Assert.Equal("tok", handler.Last.Headers.Authorization!.Parameter);
        Assert.Equal(5, o.Due);
    }

    [Fact]
    public async Task Un_serveur_ancien_404_ou_un_refus_remontent_en_NemoApiException()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"error\":\"introuvable\"}", Encoding.UTF8, "application/json") });
        var api = new NemoApiClient(new HttpClient(handler), new AppConfig("https://nemo.test", "tok"));
        var ex = await Assert.ThrowsAsync<NemoApiException>(() => api.GetOverviewAsync());
        Assert.Equal(404, ex.Status);
    }

    [Fact]
    public void Le_cahier_de_texte_est_lu_sans_exception_et_les_lignes_vides_sont_ecartees()
    {
        var items = TaughtItem.ParseAll("""{ "today": "2026-10-15", "available": true, "items": [ { "subject": "Maths", "date": "2026-10-15", "today": true, "text": "Le discriminant" }, { "subject": "SVT", "date": "2026-10-14", "today": false, "text": "Les enzymes" }, { "subject": "", "text": "x" }, { "subject": "Anglais", "text": "" }, 42 ] }""");
        Assert.Equal(["Maths", "SVT"], items.Select(i => i.Subject));
        Assert.True(items[0].Today);
        Assert.False(items[1].Today);
        foreach (var bad in new[] { null, "", "pas du json", "[]", "{}", "{\"items\":3}" }) Assert.Empty(TaughtItem.ParseAll(bad));
    }

    [Fact]
    public void Le_prerempli_prend_le_contenu_d_aujourd_hui_sinon_les_derniers_jours_et_borne_chaque_matiere()
    {
        TaughtItem Item(string s, bool today, string text = "texte") => new(s, "2026-10-15", today, text);
        Assert.Equal("Maths : texte; SVT : texte", TaughtItem.Prefill([Item("Maths", true), Item("SVT", true), Item("Anglais", false)]));
        Assert.Equal("Anglais : texte; Maths : texte", TaughtItem.Prefill([Item("Anglais", false), Item("Maths", false)]));  // rien aujourd'hui : les derniers jours
        Assert.Equal("Maths : ".Length + 110, TaughtItem.Prefill([Item("Maths", true, new string('x', 300))]).Length);  // 110 caractères par matière
        Assert.Equal("", TaughtItem.Prefill([]));
        Assert.Equal(5, TaughtItem.Prefill(Enumerable.Range(0, 9).Select(i => Item("M" + i, true)).ToList()).Split("; ").Length);
    }

    [Fact]
    public async Task Le_client_lit_GET_api_me_taught_avec_le_jeton()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{ "items": [ { "subject": "Maths", "date": "2026-10-15", "today": true, "text": "Le discriminant" } ] }""", Encoding.UTF8, "application/json") });
        var api = new NemoApiClient(new HttpClient(handler), new AppConfig("https://nemo.test", "tok"));
        var items = await api.GetTaughtAsync();
        Assert.Equal("https://nemo.test/api/me/taught", handler.Last!.RequestUri!.ToString());
        Assert.Equal("tok", handler.Last.Headers.Authorization!.Parameter);
        Assert.Single(items);
    }
}
