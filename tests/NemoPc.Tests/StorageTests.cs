using NemoPc.Core.Models;
using NemoPc.Core.Storage;
using static NemoPc.Tests.TestData;

namespace NemoPc.Tests;

public class StateStoreTests
{
    [Fact]
    public void L_etat_survit_a_un_redemarrage()
    {
        using var dir = new TempDir();
        var first = new StateStore(dir.File("state.json"));
        first.MarkHandled("s1", Now);
        first.MarkWarned("s2", Now);

        var second = new StateStore(dir.File("state.json"));
        Assert.Contains("s1", second.Handled);
        Assert.Contains("s2", second.Warned);
        Assert.DoesNotContain("s2", second.Handled);
    }

    [Fact]
    public void Les_vieilles_entrees_sont_purgees_apres_sept_jours()
    {
        using var dir = new TempDir();
        var store = new StateStore(dir.File("state.json"));
        store.MarkHandled("ancienne", Now);
        store.MarkHandled("recente", Now.AddDays(8));
        Assert.DoesNotContain("ancienne", store.Handled);
        Assert.Contains("recente", store.Handled);
    }

    [Fact]
    public void La_pause_et_l_interrupteur_du_verrouillage_survivent_a_un_redemarrage()
    {
        using var dir = new TempDir();
        var until = new DateTimeOffset(2026, 9, 29, 22, 0, 0, TimeSpan.Zero);
        Assert.Null(new StateStore(dir.File("state.json")).LoadLockPrefs()); // rien de connu : les défauts du planificateur s'appliquent

        new StateStore(dir.File("state.json")).SaveLockPrefs(new LockPrefs(false, until));
        var loaded = new StateStore(dir.File("state.json")).LoadLockPrefs();
        Assert.Equal(new LockPrefs(false, until), loaded);

        new StateStore(dir.File("state.json")).SaveLockPrefs(new LockPrefs(true, null));
        Assert.Equal(new LockPrefs(true, null), new StateStore(dir.File("state.json")).LoadLockPrefs());
    }

    [Fact]
    public void DeviceId_stable_genere_une_seule_fois_et_survit_a_un_redemarrage()
    {
        using var dir = new TempDir();
        var first = new StateStore(dir.File("state.json"));
        var id = first.DeviceId;
        Assert.False(string.IsNullOrWhiteSpace(id));
        Assert.Equal(id, first.DeviceId); // deux lectures de la meme instance : le meme id, jamais regenere

        var second = new StateStore(dir.File("state.json"));
        Assert.Equal(id, second.DeviceId); // un redemarrage garde le MEME PC identifiable (verrou partage, voir pcLink.js)
    }

    [Fact]
    public void DeviceId_differe_d_un_dossier_d_etat_a_l_autre()
    {
        using var dirA = new TempDir();
        using var dirB = new TempDir();
        var idA = new StateStore(dirA.File("state.json")).DeviceId;
        var idB = new StateStore(dirB.File("state.json")).DeviceId;
        Assert.NotEqual(idA, idB);
    }

    [Fact]
    public void Un_ancien_fichier_d_etat_sans_reglages_de_verrouillage_se_lit_toujours()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("state.json"), """{"Handled":{"s1":"2026-09-28T15:25:00+00:00"},"Warned":{}}""");
        var store = new StateStore(dir.File("state.json"));
        Assert.Contains("s1", store.Handled);
        Assert.Null(store.LoadLockPrefs());
    }

    [Fact]
    public void Un_fichier_abime_repart_de_zero_sans_planter()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("state.json"), "{ pas du json");
        var store = new StateStore(dir.File("state.json"));
        Assert.Empty(store.Handled);
        store.MarkHandled("s1", Now);
        Assert.Contains("s1", new StateStore(dir.File("state.json")).Handled);
    }
}

public class ConfigStoreTests
{
    [Fact]
    public void Changer_d_assistant_conserve_les_derniers_reglages_enregistres_et_le_jeton_chiffre()
    {
        using var dir = new TempDir();
        var store = new ConfigStore(dir.File("config.json"), new XorProtector());
        var running = new AppConfig("https://ancien.test", "nm_ancien");
        var pending = new AppConfig("https://nouveau.test", "nm_nouveau");
        store.Save(pending);

        store.SaveAssistant("chatgpt", running);
        Assert.Equal(pending with { Assistant = "chatgpt" }, store.Load());
        Assert.DoesNotContain(pending.Token, File.ReadAllText(dir.File("config.json")));
        store.SaveAssistant("claude", running);
        Assert.Equal(pending with { Assistant = "claude" }, store.Load());
    }

    [Fact]
    public void Le_choix_d_assistant_utilise_la_configuration_active_si_aucune_n_est_enregistree()
    {
        using var dir = new TempDir();
        var store = new ConfigStore(dir.File("config.json"), new XorProtector());
        var running = new AppConfig("https://nemo.test", "nm_profil");
        store.SaveAssistant("chatgpt", running);
        Assert.Equal(running with { Assistant = "chatgpt" }, store.Load());
    }

    [Fact]
    public void Le_jeton_n_est_jamais_ecrit_en_clair_et_se_relit()
    {
        using var dir = new TempDir();
        var store = new ConfigStore(dir.File("config.json"), new XorProtector());
        store.Save(new AppConfig("https://nemo.moideici.tech", "nm_secret_token_123"));

        Assert.DoesNotContain("nm_secret_token_123", File.ReadAllText(dir.File("config.json")));
        var loaded = store.Load();
        Assert.Equal("https://nemo.moideici.tech", loaded!.ServerUrl);
        Assert.Equal("nm_secret_token_123", loaded.Token);
    }

    [Fact]
    public void Sans_fichier_ou_fichier_illisible_on_redemande_la_configuration()
    {
        using var dir = new TempDir();
        var store = new ConfigStore(dir.File("config.json"), new XorProtector());
        Assert.Null(store.Load());
        File.WriteAllText(dir.File("config.json"), "n'importe quoi");
        Assert.Null(store.Load());
        File.WriteAllText(dir.File("config.json"), """{"serverUrl":"https://x","tokenProtected":"!!pas-du-base64!!"}""");
        Assert.Null(store.Load());
    }

    [Theory]
    [InlineData("nemo.moideici.tech", "https://nemo.moideici.tech")]
    [InlineData("  https://nemo.moideici.tech/  ", "https://nemo.moideici.tech")]
    [InlineData("https://exemple.fr/nemo/", "https://exemple.fr/nemo")]
    public void L_adresse_du_serveur_est_normalisee(string input, string expected) =>
        Assert.Equal(expected, AppConfig.NormalizeServerUrl(input));

    [Fact]
    public void Http_seulement_en_build_de_developpement()
    {
        // Revue sécurité tour 3 (C3) : en Release, http:// est refusé (n'importe qui sur le réseau pourrait répondre « séance confirmée »).
        Assert.Null(AppConfig.NormalizeServerUrl("http://localhost:8790"));
        Assert.Equal("http://localhost:8790", AppConfig.NormalizeServerUrl("http://localhost:8790", allowHttp: true));
        Assert.Null(AppConfig.NormalizeServerUrl("https://moi:secret@exemple.fr"));
    }

    [Fact]
    public void Une_configuration_http_enregistree_est_ignoree_en_release()
    {
        using var dir = new TempDir();
        new ConfigStore(dir.File("config.json"), new XorProtector(), allowHttp: true).Save(new AppConfig("http://localhost:8790", "nm_x"));
        Assert.Null(new ConfigStore(dir.File("config.json"), new XorProtector()).Load());
        Assert.Equal("http://localhost:8790", new ConfigStore(dir.File("config.json"), new XorProtector(), allowHttp: true).Load()!.ServerUrl);
    }

    [Fact]
    public void Un_verrou_repris_garde_le_serveur_de_son_debut()
    {
        var now = DateTimeOffset.Parse("2026-11-16T17:40:00+01:00");
        var session = new NemoPc.Core.Models.PlanSession { Id = "2026-11-16T17:30", StartsAt = now.AddMinutes(-10), EndsAt = now.AddMinutes(50) };
        var resumable = new ResumableSession(session, "https://nemo.moideici.tech/exercise/0123456789abcdef", now.AddMinutes(-1), "https://nemo.moideici.tech");
        Assert.Equal("https://nemo.moideici.tech", AppConfig.PinnedServerForResume("https://faux.workers.dev", resumable, now));
        Assert.Null(AppConfig.PinnedServerForResume("https://nemo.moideici.tech", resumable, now));
        Assert.Null(AppConfig.PinnedServerForResume("https://faux.workers.dev", resumable with { ServerUrl = null }, now)); // ancien état
        Assert.Null(AppConfig.PinnedServerForResume("https://faux.workers.dev", resumable, now.AddHours(2))); // créneau fini
        Assert.Null(AppConfig.PinnedServerForResume("https://faux.workers.dev", null, now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ftp://exemple.fr")]
    [InlineData(null)]
    public void Une_adresse_inutilisable_est_refusee(string? input) => Assert.Null(AppConfig.NormalizeServerUrl(input));

    [Theory]
    [InlineData("nm_abc123", "nm_abc123")]
    [InlineData("  nm_abc123  ", "nm_abc123")]
    [InlineData("https://nemo.moideici.tech/?key=nm_abc123", "nm_abc123")]
    [InlineData("https://nemo.moideici.tech/?key=nm_abc123&x=1", "nm_abc123")]
    [InlineData("Bearer nm_abc123", "nm_abc123")]
    public void Le_jeton_est_extrait_d_un_lien_ou_d_un_en_tete(string input, string expected) =>
        Assert.Equal(expected, AppConfig.ExtractToken(input));
}

public class PlanCacheTests
{
    [Fact]
    public void Le_planning_se_relit_tel_quel_avec_son_heure_d_obtention()
    {
        using var dir = new TempDir();
        var cache = new PlanCache(dir.File("plan.json"));
        var plan = Plan.Parse(PlanJson);
        cache.Save(plan, Now);

        var loaded = cache.Load()!.Value;
        Assert.Equal(Now, loaded.ObtainedAt);
        Assert.True(loaded.Plan.Reliable);
        Assert.Equal("2026-09-28T16:05", loaded.Plan.AllSessions.Single().Id);
        Assert.Equal(DateTimeOffset.Parse("2026-09-28T14:05:00Z"), loaded.Plan.AllSessions.Single().StartsAt);
    }

    [Fact]
    public void Un_cache_absent_ou_abime_donne_null()
    {
        using var dir = new TempDir();
        var cache = new PlanCache(dir.File("plan.json"));
        Assert.Null(cache.Load());
        File.WriteAllText(dir.File("plan.json"), "{ abime");
        Assert.Null(cache.Load());
    }
}

public class PlanModelsTests
{
    [Fact]
    public void Une_vraie_reponse_du_serveur_est_lue_meme_avec_des_champs_inconnus()
    {
        var plan = Plan.Parse(PlanJson);
        Assert.True(plan.Reliable);
        Assert.True(plan.Timetable.Used);
        Assert.True(plan.Timetable.Available);
        var day = Assert.Single(plan.Days);
        Assert.Equal(1, day.Weekday);
        var session = Assert.Single(day.Sessions);
        Assert.Equal(40, session.Minutes);
        Assert.Equal(session.StartsAt.AddMinutes(40), session.EndsAt);
    }

    [Fact]
    public void Un_planning_sans_fiabilite_precisee_n_est_pas_considere_fiable()
    {
        // Sécurité : si le champ manque (ancien serveur, réponse tronquée), on ne verrouille pas.
        Assert.False(Plan.Parse("""{"days":[]}""").Reliable);
    }

    [Fact]
    public void Le_json_vide_est_une_erreur_explicite()
    {
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => Plan.Parse("null"));
    }
}
