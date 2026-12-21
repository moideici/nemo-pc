using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using NemoPc.Core.EcoleDirecte;
using NemoPc.Core.Storage;

namespace NemoPc.Tests;

/// <summary>EcoleDirecte lu par le PC, contre un FAUX service (aucun identifiant réel, aucun réseau) : identité honnête, garde-fous, lecture et envoi.</summary>
public class EcoleDirectePcTests
{
    private const string Password = "mot-de-passe-d-essai-é";

    internal sealed class FakeEd : HttpMessageHandler
    {
        public readonly List<(string Method, string Path, Dictionary<string, string> Headers, JsonObject? Payload)> Requests = [];
        public int GtkStatus = 200;
        public int? LoginCode;
        public bool AskQuestion;
        public string? RefuseTrust;
        public string? FailPath;
        private int _gtk;

        public int Logins => Requests.Count(r => r.Method == "POST" && r.Path.Contains("/login.awp"));
        public int Answers => Requests.Count(r => r.Path.Contains("doubleauth.awp?verbe=post"));

        private static HttpResponseMessage Json(JsonObject body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };

        private static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.PathAndQuery;
            var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(" ", h.Value), StringComparer.OrdinalIgnoreCase);
            JsonObject? payload = null;
            if (request.Content is not null)
            {
                var form = await request.Content.ReadAsStringAsync(ct);
                payload = JsonNode.Parse(Uri.UnescapeDataString(form["data=".Length..])) as JsonObject;
            }
            Requests.Add((request.Method.Method, path, headers, payload));

            if (path.Contains("login.awp?gtk=1"))
            {
                if (GtkStatus != 200) return new HttpResponseMessage((HttpStatusCode)GtkStatus) { Content = new StringContent("") };
                var gtk = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") };
                gtk.Headers.TryAddWithoutValidation("Set-Cookie", $"GTK=gtk-{++_gtk}; secure; path=/");
                return gtk;
            }
            if (path.Contains("/login.awp"))
            {
                if (LoginCode is { } forced) return Json(new JsonObject { ["code"] = forced });
                var factor = payload?["fa"] is JsonArray { Count: > 0 } fa ? fa[0]?["cv"]?.ToString() : null;
                if (RefuseTrust is not null && factor == RefuseTrust) return Json(new JsonObject { ["code"] = 505 });
                if (AskQuestion && factor != "CV")
                {
                    var asked = Json(new JsonObject { ["code"] = 250, ["token"] = "" });
                    asked.Headers.TryAddWithoutValidation("X-Token", "jeton-question");
                    asked.Headers.TryAddWithoutValidation("2FA-Token", "jeton-2fa");
                    return asked;
                }
                return Json(new JsonObject { ["code"] = 200, ["token"] = "jeton-session", ["data"] = new JsonObject { ["accounts"] = new JsonArray(new JsonObject { ["id"] = 4242 }) } });
            }
            if (path.Contains("doubleauth.awp?verbe=get"))
                return Json(new JsonObject { ["code"] = 200, ["data"] = new JsonObject { ["question"] = B64("Quelle est votre classe ?"), ["propositions"] = new JsonArray(B64("Première"), B64("Terminale")) } });
            if (path.Contains("doubleauth.awp?verbe=post"))
                return Json(new JsonObject { ["code"] = 200, ["data"] = new JsonObject { ["cn"] = "CN", ["cv"] = "CV" } });

            if (FailPath is not null && path.Contains(FailPath)) return Json(new JsonObject { ["code"] = 500 });
            if (path.Contains("emploidutemps.awp"))
                return Json(new JsonObject { ["code"] = 200, ["data"] = new JsonArray(
                    new JsonObject { ["start_date"] = "2026-11-24 08:00", ["end_date"] = "2026-11-24 09:00", ["matiere"] = "MATHEMATIQUES" },
                    new JsonObject { ["start_date"] = "2026-11-30 10:00", ["end_date"] = "2026-11-30 11:00", ["matiere"] = "ANGLAIS" }) });
            if (path.Contains("cahierdetexte.awp"))
                return Json(new JsonObject { ["code"] = 200, ["data"] = new JsonObject { ["2026-11-27"] = new JsonArray(new JsonObject { ["matiere"] = "MATHS", ["idDevoir"] = 7, ["effectue"] = false }) } });
            if (path.Contains("cahierdetexte/"))
            {
                var date = path.Split("cahierdetexte/")[1][..10];
                return Json(new JsonObject { ["code"] = 200, ["data"] = new JsonObject { ["date"] = date, ["matieres"] = new JsonArray(new JsonObject { ["matiere"] = "MATHS", ["aFaire"] = new JsonObject { ["contenu"] = B64("<p>Exercice 12</p>") } }) } });
            }
            if (path.Contains("notes.awp"))
                return Json(new JsonObject { ["code"] = 200, ["data"] = new JsonObject { ["notes"] = new JsonArray(new JsonObject { ["id"] = 1, ["libelleMatiere"] = "MATHS", ["valeur"] = "14,5", ["noteSur"] = "20" }) } });
            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"code\":404}") };
        }
    }

    private sealed class Reverse : ISecretProtector
    {
        public byte[] Protect(byte[] plain) => plain.Reverse().ToArray();
        public byte[] Unprotect(byte[] data) => data.Reverse().ToArray();
    }

    private sealed class Rig : IDisposable
    {
        public readonly FakeEd Ed = new();
        public readonly TempFile Temp = new();
        public readonly string Path;
        public readonly EdAccountStore Store;
        public DateTimeOffset Now = new(2026, 11, 26, 18, 0, 0, TimeSpan.FromHours(1));
        public readonly List<string> Pushed = [];
        public EdPushResult PushAnswer = new(true);
        public int ServerForgets;
        public int Pauses;
        public readonly EdService Service;

        public Rig()
        {
            Path = Temp.Path_();
            Store = new EdAccountStore(Path, new Reverse());
            Service = new EdService(() => new EdClient(Ed, "https://faux.test/v3"), Store, (json, _) => { Pushed.Add(json); return Task.FromResult(PushAnswer); },
                _ => { ServerForgets++; return Task.FromResult(new EdPushResult(true)); }, () => Now, (_, _) => { Pauses++; return Task.CompletedTask; });
        }

        public void Dispose() => Temp.Dispose();
    }

    [Fact]
    public async Task Nemo_se_presente_sous_son_nom_sans_faux_navigateur_et_chaque_connexion_prend_un_jeton_neuf()
    {
        using var rig = new Rig();
        var message = await rig.Service.ConnectAsync(" eleve ", Password, CancellationToken.None);
        Assert.Contains("Envoyé à ton serveur Nemo", message);
        Assert.All(rig.Ed.Requests, r =>
        {
            Assert.Equal("NemoRevision/1.0", r.Headers["User-Agent"]);
            Assert.False(r.Headers.ContainsKey("Origin"));
            Assert.False(r.Headers.ContainsKey("Referer"));
        });
        Assert.DoesNotContain(rig.Ed.Requests, r => r.Path.Contains("renewtoken"));
        var login = rig.Ed.Requests.Single(r => r.Method == "POST" && r.Path.Contains("/login.awp"));
        Assert.Equal("gtk-1", login.Headers["X-GTK"]);
        Assert.Equal("eleve", login.Payload!["identifiant"]!.ToString());
        Assert.Equal(Password, login.Payload["motdepasse"]!.ToString());
    }

    [Fact]
    public void Le_code_ne_contient_aucun_deguisement_et_l_adresse_ne_vient_d_aucun_reglage()
    {
        var source = File.ReadAllText(System.IO.Path.Combine(TestPaths.RepoRoot(), "src", "NemoPc.Core", "EcoleDirecte", "EdClient.cs"));
        foreach (var banned in new[] { "Mozilla", "Chrome", "\"Origin\"", "\"Referer\"", "renewtoken", "Environment.GetEnvironmentVariable", "DevEnvironment" })
            Assert.DoesNotContain(banned, source);
        Assert.Contains("AllowAutoRedirect = false", source); // les identifiants ne suivent aucune redirection
        var runtime = File.ReadAllText(System.IO.Path.Combine(TestPaths.RepoRoot(), "src", "NemoPc", "EcoleDirecte", "EdRuntime.cs"));
        Assert.Contains("new EdClient()", runtime);
    }

    [Fact]
    public async Task La_lecture_part_un_appel_a_la_fois_et_l_envoi_suit_le_contrat_du_serveur()
    {
        using var rig = new Rig();
        await rig.Service.ConnectAsync("eleve", Password, CancellationToken.None);
        var reads = rig.Ed.Requests.Count(r => r.Path.Contains("emploidutemps") || r.Path.Contains("cahierdetexte") || r.Path.Contains("notes.awp"));
        Assert.Equal(reads - 1, rig.Pauses); // une pause entre chaque appel
        var push = JsonNode.Parse(Assert.Single(rig.Pushed))!;
        Assert.Equal(1, (int)push["v"]!);
        Assert.Equal("2026-11-17", push["timetable"]!["from"]!.ToString());
        Assert.Equal("2026-12-17", push["timetable"]!["to"]!.ToString());
        Assert.Equal(200, (int)push["timetable"]!["body"]!["code"]!);
        Assert.Equal("2026-11-26T17:00:00Z", push["grades"]!["readAt"]!.ToString());
        var days = ((JsonObject)push["homework"]!["days"]!).Select(d => d.Key).ToList();
        Assert.Equal(["2026-11-27", "2026-11-26", "2026-11-24"], days); // le jour du devoir, aujourd'hui, le jour de cours récent
        var all = rig.Pushed[0];
        Assert.DoesNotContain(Password, all);
        Assert.DoesNotContain("jeton-session", all);
    }

    [Fact]
    public async Task Le_mot_de_passe_n_est_jamais_ecrit_en_clair_et_n_est_garde_qu_apres_une_connexion_reussie()
    {
        using var rig = new Rig();
        rig.Ed.LoginCode = 505;
        Assert.Contains("refuse cet identifiant", await rig.Service.ConnectAsync("eleve", Password, CancellationToken.None));
        Assert.Null(rig.Store.Account());

        rig.Ed.LoginCode = null;
        rig.Now += TimeSpan.FromMinutes(1);
        await rig.Service.ConnectAsync("eleve", Password, CancellationToken.None);
        var file = File.ReadAllText(rig.Path);
        Assert.DoesNotContain(Password, file);
        Assert.DoesNotContain("eleve", file);
        Assert.Equal(Password, rig.Store.Account()!.Password);
        Assert.DoesNotContain(Password, rig.Store.Account()!.ToString());
    }

    [Fact]
    public async Task Au_demarrage_et_a_la_sortie_de_veille_on_relit_apres_trois_heures_pas_avant()
    {
        using var rig = new Rig();
        await rig.Service.ConnectAsync("eleve", Password, CancellationToken.None);
        rig.Now += TimeSpan.FromHours(2.5);
        Assert.False(await rig.Service.TickAsync(CancellationToken.None, startOrWake: true));
        rig.Now += TimeSpan.FromHours(1); // 3 h 30 depuis la dernière lecture réussie
        Assert.False(await rig.Service.TickAsync(CancellationToken.None)); // un tour ordinaire attend toujours six heures
        Assert.True(await rig.Service.TickAsync(CancellationToken.None, startOrWake: true));
        Assert.Equal(2, rig.Pushed.Count);
    }

    [Fact]
    public async Task Apres_un_403_la_sortie_de_veille_respecte_la_pause_et_ne_relit_pas()
    {
        using var rig = new Rig();
        rig.Store.SaveAccount(new EdAccount("eleve", Password, null));
        rig.Ed.GtkStatus = 403;
        Assert.True(await rig.Service.TickAsync(CancellationToken.None, startOrWake: true));
        rig.Now += TimeSpan.FromHours(4);
        Assert.False(await rig.Service.TickAsync(CancellationToken.None, startOrWake: true));
        Assert.Single(rig.Ed.Requests);
        Assert.False(EdSyncPolicy.AutoDue(rig.Store.State, rig.Now, startOrWake: true));
    }

    [Fact]
    public void Le_demarrage_et_la_veille_sont_branches_sur_la_lecture()
    {
        var runtime = File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "src", "NemoPc", "EcoleDirecte", "EdRuntime.cs")));
        Assert.Contains("PowerModes.Resume", runtime);
        Assert.Contains("_startOrWake = true", runtime);
        Assert.Contains("TickAsync(CancellationToken.None, startOrWake)", runtime);
    }

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string here = "") => here;

    [Fact]
    public async Task Un_refus_403_arrete_tout_sans_insister_ni_meme_envoyer_l_identifiant()
    {
        using var rig = new Rig();
        rig.Store.SaveAccount(new EdAccount("eleve", Password, null));
        rig.Ed.GtkStatus = 403;
        Assert.True(await rig.Service.TickAsync(CancellationToken.None));
        Assert.Single(rig.Ed.Requests);
        Assert.Equal(0, rig.Ed.Logins);
        Assert.Contains("403", rig.Store.State.Message);
        Assert.Equal(rig.Now + EdSyncPolicy.AfterRefusal, rig.Store.State.NextAllowed);
        rig.Now += TimeSpan.FromHours(11);
        Assert.False(await rig.Service.TickAsync(CancellationToken.None));
        Assert.Contains("nouvel essai possible", await rig.Service.ReadNowAsync(CancellationToken.None));
        Assert.Single(rig.Ed.Requests);
    }

    [Fact]
    public async Task Un_mot_de_passe_refuse_stoppe_les_lectures_jusqu_a_une_nouvelle_connexion()
    {
        using var rig = new Rig();
        rig.Store.SaveAccount(new EdAccount("eleve", Password, null));
        rig.Ed.LoginCode = 505;
        await rig.Service.TickAsync(CancellationToken.None);
        Assert.Equal(1, rig.Ed.Logins);
        Assert.Equal(EdFailureKind.BadCredentials, rig.Store.State.Halt);
        rig.Now += TimeSpan.FromDays(3);
        Assert.False(await rig.Service.TickAsync(CancellationToken.None));
        await rig.Service.ReadNowAsync(CancellationToken.None);
        Assert.Equal(1, rig.Ed.Logins);
        rig.Ed.LoginCode = null;
        await rig.Service.ConnectAsync("eleve", "nouveau", CancellationToken.None);
        Assert.Null(rig.Store.State.Halt);
    }

    [Fact]
    public async Task Un_couple_de_confiance_perime_donne_un_seul_essai_sans_lui()
    {
        using var rig = new Rig();
        rig.Store.SaveAccount(new EdAccount("eleve", Password, new EdTrust("vieux", "VIEUX")));
        rig.Ed.RefuseTrust = "VIEUX";
        await rig.Service.TickAsync(CancellationToken.None);
        Assert.Equal(2, rig.Ed.Logins);
        Assert.Null(rig.Store.Account()!.Trust);
        Assert.NotNull(rig.Store.State.LastSuccess);
    }

    [Fact]
    public async Task La_question_de_securite_n_est_jamais_devinee_et_la_reponse_choisie_part_une_fois()
    {
        using var rig = new Rig();
        rig.Ed.AskQuestion = true;
        rig.Store.SaveAccount(new EdAccount("eleve", Password, null));
        await rig.Service.TickAsync(CancellationToken.None);
        Assert.Equal(EdFailureKind.SecurityQuestion, rig.Store.State.Halt);
        Assert.Equal(0, rig.Ed.Answers);
        Assert.DoesNotContain(rig.Ed.Requests, r => r.Path.Contains("doubleauth")); // en arrière-plan, la question n'est même pas demandée

        rig.Now += TimeSpan.FromMinutes(5);
        Assert.Null(await rig.Service.ConnectAsync("eleve", Password, CancellationToken.None));
        var question = rig.Service.View().Question!;
        Assert.Equal("Quelle est votre classe ?", question.Question);
        Assert.Equal(["Première", "Terminale"], question.Choices);
        Assert.Equal(0, rig.Ed.Answers);

        var message = await rig.Service.AnswerAsync(1, CancellationToken.None);
        Assert.Contains("Envoyé", message);
        Assert.Equal(1, rig.Ed.Answers);
        var answer = rig.Ed.Requests.Single(r => r.Path.Contains("doubleauth.awp?verbe=post"));
        Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("Terminale")), answer.Payload!["choix"]!.ToString());
        Assert.Equal("jeton-2fa", answer.Headers["2FA-Token"]);
        var last = rig.Ed.Requests.Last(r => r.Method == "POST" && r.Path.Contains("/login.awp"));
        Assert.Equal("CN", last.Payload!["cn"]!.ToString()); // à la racine ET dans « fa » juste après la réponse
        Assert.Equal("CV", last.Payload["fa"]![0]!["cv"]!.ToString());
        Assert.Equal("jeton-2fa", last.Headers["2FA-Token"]);
        Assert.Equal(new EdTrust("CN", "CV"), rig.Store.Account()!.Trust);
        Assert.Contains("pas de question", await rig.Service.AnswerAsync(0, CancellationToken.None));
    }

    [Fact]
    public async Task Une_partie_illisible_est_signalee_et_n_efface_rien()
    {
        using var rig = new Rig();
        rig.Ed.FailPath = "notes.awp";
        var message = await rig.Service.ConnectAsync("eleve", Password, CancellationToken.None);
        Assert.Contains("sauf : notes", message);
        var push = (JsonObject)JsonNode.Parse(rig.Pushed[0])!;
        Assert.False(push.ContainsKey("grades"));
        Assert.True(push.ContainsKey("timetable"));
    }

    [Fact]
    public async Task Un_envoi_en_echec_est_reessaye_sans_relire_EcoleDirecte()
    {
        using var rig = new Rig();
        rig.PushAnswer = new EdPushResult(false, "ton serveur Nemo n'a pas encore cette fonction (mise à jour du serveur en attente).");
        Assert.Contains("pas encore cette fonction", await rig.Service.ConnectAsync("eleve", Password, CancellationToken.None));
        var calls = rig.Ed.Requests.Count;
        rig.Now += TimeSpan.FromMinutes(5);
        await rig.Service.TickAsync(CancellationToken.None);
        Assert.Equal(2, rig.Pushed.Count);
        Assert.Equal(calls, rig.Ed.Requests.Count);
        rig.PushAnswer = new EdPushResult(true);
        rig.Now += TimeSpan.FromMinutes(5);
        await rig.Service.TickAsync(CancellationToken.None);
        Assert.Null(rig.Service.View().PushProblem);
        rig.Now += TimeSpan.FromMinutes(5);
        await rig.Service.TickAsync(CancellationToken.None);
        Assert.Equal(3, rig.Pushed.Count);
    }

    [Fact]
    public async Task La_lecture_automatique_attend_six_heures_et_un_tour_a_vide_ne_reveille_pas_l_ecran()
    {
        using var rig = new Rig();
        await rig.Service.ConnectAsync("eleve", Password, CancellationToken.None);
        var events = 0;
        rig.Service.Changed += () => events++;
        rig.Now += TimeSpan.FromHours(5);
        Assert.False(await rig.Service.TickAsync(CancellationToken.None));
        Assert.Equal(0, events);
        rig.Now += TimeSpan.FromHours(1.1);
        Assert.True(await rig.Service.TickAsync(CancellationToken.None));
        Assert.Equal(2, rig.Pushed.Count);
    }

    [Fact]
    public async Task Oublier_supprime_le_fichier_et_efface_les_donnees_du_serveur()
    {
        using var rig = new Rig();
        await rig.Service.ConnectAsync("eleve", Password, CancellationToken.None);
        await rig.Service.ForgetAsync(CancellationToken.None);
        Assert.False(File.Exists(rig.Path));
        Assert.Equal(1, rig.ServerForgets);
        Assert.False(rig.Service.View().HasAccount);
    }

    [Fact]
    public void Un_reseau_coupe_se_retente_au_bout_de_dix_minutes_les_autres_pauses_ne_changent_pas()
    {
        var now = new DateTimeOffset(2026, 11, 26, 8, 0, 0, TimeSpan.Zero);
        TimeSpan Pause(EdFailureKind kind) => EdSyncPolicy.Failed(new EdState(), now, new EdException(kind, "x")).NextAllowed!.Value - now;
        Assert.Equal(TimeSpan.FromMinutes(10), Pause(EdFailureKind.Network));
        Assert.Equal(TimeSpan.FromHours(3), Pause(EdFailureKind.Protocol));
        Assert.Equal(TimeSpan.FromHours(12), Pause(EdFailureKind.Refused));
    }

    [Fact]
    public async Task Sans_connexion_de_l_eleve_rien_n_est_jamais_lu()
    {
        using var rig = new Rig();
        Assert.False(await rig.Service.TickAsync(CancellationToken.None));
        await rig.Service.ReadNowAsync(CancellationToken.None);
        Assert.Empty(rig.Ed.Requests);
    }
}
