using NemoPc.Core.Locking;
using NemoPc.Core.Models;
using NemoPc.Core.Remote;

namespace NemoPc.Tests;

public class RemoteStartPolicyTests
{
    private static RemoteStartRequest Request(bool lockScreen = true, int minutes = 40, string? subject = null, string id = "abcdef0123456789") => new()
    {
        Id = id,
        Minutes = minutes,
        Subject = subject,
        Lock = lockScreen,
        RequestedAt = TestData.Now
    };

    private static DateTimeOffset LocalNoon() => new(new DateTime(2026, 9, 28, 12, 0, 0, DateTimeKind.Local));

    [Fact]
    public void Un_pc_libre_accepte_avec_verrou_si_la_page_le_demande()
    {
        var decision = RemoteStartPolicy.Decide(PcState.Idle, Request(lockScreen: true, minutes: 45, subject: "Maths"), true);
        Assert.Equal(RemoteStartKind.StartLocked, decision.Kind);
        Assert.Equal(30, decision.Minutes);
        Assert.Equal("Maths", decision.Subject);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void Un_verrou_distant_sans_consentement_local_demarre_sans_verrou()
    {
        Assert.Equal(RemoteStartKind.StartFree, RemoteStartPolicy.Decide(PcState.Idle, Request()).Kind);
        Assert.Equal(RemoteStartKind.StartLocked, RemoteStartPolicy.Decide(PcState.Idle, Request(), true).Kind);
        Assert.Equal(RemoteStartKind.StartFree, RemoteStartPolicy.Decide(PcState.Idle, Request(lockScreen: false)).Kind);
    }

    [Fact]
    public void Un_pc_libre_accepte_sans_verrou_si_la_page_le_demande()
    {
        var decision = RemoteStartPolicy.Decide(PcState.Idle, Request(lockScreen: false, minutes: 25));
        Assert.Equal(RemoteStartKind.StartFree, decision.Kind);
        Assert.Equal(25, decision.Minutes);
        Assert.Null(decision.Subject);
    }

    [Theory]
    [InlineData(PcState.Locked, true)]
    [InlineData(PcState.Locked, false)]
    [InlineData(PcState.Starting, true)]
    [InlineData(PcState.Starting, false)]
    [InlineData(PcState.Free, true)]
    [InlineData(PcState.Free, false)]
    public void Un_pc_deja_occupe_refuse_busy_que_la_demande_soit_avec_ou_sans_verrou(PcState state, bool lockScreen)
    {
        var decision = RemoteStartPolicy.Decide(state, Request(lockScreen));
        Assert.Equal(RemoteStartKind.Refuse, decision.Kind);
        Assert.Equal(RemoteAck.Busy, decision.Reason);
        Assert.Equal("busy", decision.Reason);
    }

    [Theory]
    [InlineData(-3, 5)]
    [InlineData(0, 5)]
    [InlineData(4, 5)]
    [InlineData(5, 5)]
    [InlineData(30, 30)]
    [InlineData(45, 30)]
    [InlineData(90, 30)]
    [InlineData(91, 30)]
    [InlineData(500, 30)]
    public void Les_minutes_sont_bornees_entre_5_et_30(int asked, int expected)
    {
        Assert.Equal(expected, RemoteStartPolicy.Decide(PcState.Idle, Request(minutes: asked), true).Minutes);
        Assert.Equal(expected, RemoteStartPolicy.Decide(PcState.Idle, Request(lockScreen: false, minutes: asked)).Minutes);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   \n\t ", null)]
    [InlineData("Maths", "Maths")]
    [InlineData("  Physique-Chimie  ", "Physique-Chimie")]
    [InlineData("Histoire\nchapitre   3\r\n(guerre froide)", "Histoire chapitre 3 (guerre froide)")]
    public void La_matiere_est_nettoyee_sur_une_ligne_ou_absente(string? raw, string? expected)
    {
        Assert.Equal(expected, RemoteStartPolicy.NormalizeSubject(raw));
        Assert.Equal(expected, RemoteStartPolicy.Decide(PcState.Idle, Request(subject: raw), true).Subject);
    }

    [Fact]
    public void Une_matiere_trop_longue_est_tronquee_sans_espace_final()
    {
        var subject = RemoteStartPolicy.NormalizeSubject(new string('a', 70) + " " + new string('b', 40))!;
        Assert.Equal(RemoteStartPolicy.MaxSubjectLength, subject.Length);
        Assert.StartsWith(new string('a', 70) + " b", subject);

        // la coupure tombe pile sur l'espace : il ne reste pas en fin de matière
        Assert.Equal(new string('a', 79), RemoteStartPolicy.NormalizeSubject(new string('a', 79) + " " + new string('b', 40)));
    }

    [Fact]
    public void La_session_a_la_demande_a_un_id_now_qui_ne_collisionne_pas_avec_le_planning()
    {
        var session = RemoteStartPolicy.BuildSession(Request(id: "abcdef0123456789"), LocalNoon());
        Assert.Equal("now-abcdef01", session.Id);
        // les ids du planning sont « date + heure » (voir TestData.PlanJson) : ils commencent par un chiffre, pas par « now- »
        Assert.DoesNotMatch(@"^\d{4}-\d{2}-\d{2}", session.Id);
    }

    [Fact]
    public void Un_id_court_ou_vide_donne_quand_meme_un_id_utilisable()
    {
        Assert.Equal("now-xyz", RemoteStartPolicy.BuildSession(Request(id: "xyz"), LocalNoon()).Id);
        var generated = RemoteStartPolicy.BuildSession(Request(id: ""), LocalNoon()).Id;
        Assert.StartsWith("now-", generated);
        Assert.Equal("now-".Length + 8, generated.Length);
    }

    [Fact]
    public void La_session_a_la_demande_porte_des_bornes_locales_et_la_duree_bornee()
    {
        var now = LocalNoon();
        var session = RemoteStartPolicy.BuildSession(Request(minutes: 40), now);
        Assert.Equal("2026-09-28", session.Date);
        Assert.Equal("12:00", session.Start);
        Assert.Equal("12:30", session.End);
        Assert.Equal(30, session.Minutes);
        Assert.Equal(now, session.StartsAt);
        Assert.Equal(now.AddMinutes(30), session.EndsAt);

        var capped = RemoteStartPolicy.BuildSession(Request(minutes: 500), now);
        Assert.Equal(30, capped.Minutes);
        Assert.Equal(now.AddMinutes(30), capped.EndsAt);
        Assert.Equal(5, RemoteStartPolicy.BuildSession(Request(minutes: 1), now).Minutes);
    }

    [Fact]
    public void Le_verrou_d_une_session_a_la_demande_ne_depasse_jamais_30_minutes_ni_le_plafond_serveur()
    {
        var now = LocalNoon();
        var huge = RemoteStartPolicy.BuildSession(Request(minutes: 5000), now);

        // même une demande très longue est bornée à 30 minutes
        Assert.Equal(now.AddMinutes(30), new LockSession(huge, now).EndsAt);
        // plafond réglé plus bas sur /planning : le plus court des deux l'emporte, comme pour un créneau programmé
        Assert.Equal(now.AddMinutes(30), new LockSession(huge, now, TimeSpan.FromMinutes(30)).EndsAt);
    }

    [Theory]
    [InlineData(true, true, true, PcState.Locked)]
    [InlineData(true, false, false, PcState.Locked)]
    [InlineData(false, true, true, PcState.Starting)]
    [InlineData(false, true, false, PcState.Starting)]
    [InlineData(false, false, true, PcState.Free)]
    [InlineData(false, false, false, PcState.Idle)]
    public void L_etat_du_pc_va_du_plus_occupe_au_moins_occupe(bool locked, bool starting, bool free, PcState expected)
    {
        Assert.Equal(expected, RemoteStartPolicy.StateOf(locked, starting, free));
    }

    [Theory]
    [InlineData(PcState.Idle, "idle")]
    [InlineData(PcState.Starting, "starting")]
    [InlineData(PcState.Locked, "locked")]
    [InlineData(PcState.Free, "free")]
    public void Les_etats_sont_envoyes_au_serveur_avec_les_mots_du_contrat(PcState state, string wire)
    {
        Assert.Equal(wire, state.ToWire());
    }

    [Fact]
    public void Les_mots_de_l_accuse_de_reception_sont_ceux_du_contrat()
    {
        Assert.Equal("started", RemoteAck.Started);
        Assert.Equal("refused", RemoteAck.Refused);
        Assert.Equal("busy", RemoteAck.Busy);
        Assert.Equal("error", RemoteAck.Error);
    }
}
