using System.Text.Json;
using NemoPc.Core.Api;
using NemoPc.Core.Models;
using Xunit;
using static NemoPc.Tests.TestData;

namespace NemoPc.Tests;

/// <summary>Fin de séance confirmée par le serveur (GET /api/session/:id/status, nemo-https docs/verrou-fin-confirmee.md).</summary>
public class SessionStatusTests
{
    private const string Id = "0123456789abcdef";
    private static SessionStatus Ok(string? slot = "s1", DateTimeOffset? created = null) =>
        new(1, Id, true, true, true, null, 60_000, slot, created ?? Now);

    [Fact]
    public void Seul_un_statut_confirme_du_contrat_1_pour_l_exercice_affiche_libere()
    {
        Assert.True(SessionStatusPolicy.Releases(Ok(), Id, "s1", Now));
        Assert.False(SessionStatusPolicy.Releases(null, Id, "s1", Now), "serveur injoignable ou route absente : jamais fini");
        Assert.False(SessionStatusPolicy.Releases(Ok() with { Contract = null }, Id, "s1", Now), "réponse sans contrat (vieux serveur)");
        Assert.False(SessionStatusPolicy.Releases(Ok() with { Confirmed = null }, Id, "s1", Now), "champ absent : pas fini (completed:null ne vaut plus « fini »)");
        Assert.False(SessionStatusPolicy.Releases(Ok() with { Confirmed = false, Reason = "trop-rapide" }, Id, "s1", Now), "rafale forgée");
        Assert.False(SessionStatusPolicy.Releases(Ok(), "fedcba9876543210", "s1", Now), "le résultat rejoué d'un AUTRE exercice ne libère rien");
    }

    [Fact]
    public void Une_seance_qui_n_est_pas_celle_du_verrou_ne_libere_pas()
    {
        // lien d'un vieil exercice ouvert pendant la construction : ni rattaché au créneau, ni publié pendant le verrou
        Assert.False(SessionStatusPolicy.Releases(Ok(slot: null, created: Now.AddHours(-3)), Id, "s1", Now));
        Assert.True(SessionStatusPolicy.Releases(Ok(slot: null, created: Now.AddMinutes(-5)), Id, "s1", Now), "pré-construite 5 min avant");
        Assert.True(SessionStatusPolicy.Releases(Ok(slot: "s1", created: Now.AddHours(-3)), Id, "s1", Now), "rattachée au créneau");
        Assert.False(SessionStatusPolicy.Releases(Ok(slot: "autre", created: Now.AddHours(-3)), Id, "s1", Now));
    }

    [Fact]
    public void Raisons_definitives_et_fin_ramenee_a_l_horloge_locale()
    {
        Assert.True(SessionStatusPolicy.Definitive(Ok() with { Reason = "arretee" }));
        Assert.True(SessionStatusPolicy.Definitive(Ok() with { Reason = "reponses-manquantes" }));
        Assert.False(SessionStatusPolicy.Definitive(Ok() with { Reason = "en-cours" }));
        Assert.Equal(Now.AddMinutes(-1), SessionStatusPolicy.FinishedAt(Now, 60_000));
        Assert.Equal(Now, SessionStatusPolicy.FinishedAt(Now, -5));
    }

    [Fact]
    public void Identifiant_d_exercice_d_une_adresse()
    {
        Assert.Equal(Id, SessionStatusPolicy.ExerciseIdOf($"https://nemo.test/exercise/{Id}?step=2"));
        Assert.Null(SessionStatusPolicy.ExerciseIdOf("https://claude.ai/new"));
        Assert.Null(SessionStatusPolicy.ExerciseIdOf("https://nemo.test/exercise/XYZ"));
        Assert.Null(SessionStatusPolicy.ExerciseIdOf(null));
    }

    [Fact]
    public void Reponse_du_serveur_lue_telle_quelle()
    {
        var json = """{"contract":1,"exerciseId":"0123456789abcdef","kind":"chain","confirmed":true,"completed":true,"finished":true,"reason":null,"sinceCompletedMs":1234,"slot":"s1","createdAt":"2026-09-28T15:00:00.000Z","rule":{"windowMs":1800000,"delayMs":300000}}""";
        var s = JsonSerializer.Deserialize<SessionStatus>(json, Plan.Json)!;
        Assert.True(SessionStatusPolicy.Releases(s, Id, "s1", Now));
        Assert.Equal(1234, s.SinceCompletedMs);
        var slot = JsonSerializer.Deserialize<SlotResponse>("""{"sessionId":"s1","role":"done","done":true,"confirmed":true,"sinceConfirmedMs":5000}""", Plan.Json)!;
        Assert.True(Slots.ConfirmedDone(slot));
        var old = JsonSerializer.Deserialize<SlotResponse>("""{"sessionId":"s1","role":"done","done":true}""", Plan.Json)!;
        Assert.False(Slots.ConfirmedDone(old), "créneau fait sans confirmation (vieille app, vieux serveur) : le PC reste verrouillé");
    }
    [Fact]
    public void La_reserve_hors_ligne_libere_si_finie_pendant_le_verrou()
    {
        var now = DateTimeOffset.Parse("2026-12-23T17:20:00+01:00");
        var start = now.AddMinutes(-20);
        const string id = "0123456789abcdef";
        var status = new SessionStatus(1, id, true, true, true, null, 60_000, null, start.AddDays(-3));
        Assert.False(SessionStatusPolicy.Releases(status, id, "s1", start)); // ni créneau ni publication récente
        Assert.True(SessionStatusPolicy.ReleasesReserve(status, id, id, start, now));
        Assert.False(SessionStatusPolicy.ReleasesReserve(status, id, null, start, now));
        Assert.False(SessionStatusPolicy.ReleasesReserve(status with { Confirmed = false }, id, id, start, now));
        Assert.False(SessionStatusPolicy.ReleasesReserve(status with { SinceCompletedMs = 86_400_000 }, id, id, start, now)); // finie hier
    }
}
