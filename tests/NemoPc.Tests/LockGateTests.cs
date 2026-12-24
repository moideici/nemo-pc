using System.Runtime.CompilerServices;
using NemoPc.Core.Ai;
using NemoPc.Core.Scheduling;
using NemoPc.Core.Storage;

namespace NemoPc.Tests;

/// <summary>« Bloqué = travail ; pas bloqué = attendre » : la décision de verrouillage.</summary>
public class LockGateTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 24, 20, 0, 0, TimeSpan.FromHours(1));
    private static readonly DateTimeOffset End = Start.AddMinutes(30);
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

    private static string? Playable(string? resume = null, string? slot = null, string? prepared = null, string? unfinished = null,
        ReserveExercise? reserve = null, bool played = false) =>
        LockGate.Playable(resume, slot, prepared, unfinished, reserve, played, Start, MaxAge);

    [Fact]
    public void A_l_heure_le_verrou_ne_part_que_sur_une_seance_prete()
    {
        Assert.Equal(GateStep.Lock, LockGate.AtSlot(true, TimeSpan.FromMinutes(30)));
        Assert.Equal(GateStep.Lock, LockGate.AtSlot(true, TimeSpan.FromMinutes(8))); // reprise après une relance
        Assert.Equal(GateStep.Hold, LockGate.AtSlot(false, TimeSpan.FromMinutes(30)));
        Assert.Equal(GateStep.GiveUp, LockGate.AtSlot(false, TimeSpan.FromMinutes(10)));
    }

    [Fact]
    public void Arrivee_en_retard_preavis_d_une_minute_puis_verrou()
    {
        var at = Start.AddMinutes(11);
        Assert.Equal(GateStep.Hold, LockGate.Waiting(false, null, at, End));
        Assert.Equal(GateStep.Announce, LockGate.Waiting(true, null, at, End));
        Assert.Equal(GateStep.Hold, LockGate.Waiting(true, at, at.AddSeconds(30), End));
        Assert.Equal(GateStep.Lock, LockGate.Waiting(true, at, at.AddSeconds(75), End));
    }

    [Fact]
    public void Moins_de_dix_minutes_le_creneau_passe()
    {
        Assert.Equal(GateStep.GiveUp, LockGate.Waiting(true, null, Start.AddMinutes(20), End));
        Assert.Equal(GateStep.GiveUp, LockGate.Waiting(false, null, End.AddMinutes(5), End));
        // Préavis donné puis PC en veille : plus assez de temps au réveil.
        Assert.Equal(GateStep.GiveUp, LockGate.Waiting(true, Start.AddMinutes(11), Start.AddMinutes(25), End));
    }

    [Fact]
    public void Sans_rien_de_jouable_pas_de_seance()
    {
        Assert.Null(Playable());
        Assert.Null(Playable(reserve: new ReserveExercise("r", Start, Cached: false)));
        Assert.Null(Playable(reserve: new ReserveExercise("r", Start.AddDays(-8))));
        Assert.Null(Playable(reserve: new ReserveExercise("r", Start), played: true));
    }

    [Fact]
    public void Reprise_puis_serveur_puis_cache_puis_pas_finie_puis_reserve()
    {
        var reserve = new ReserveExercise("r", Start);
        Assert.Equal("resume", Playable("resume", "slot", "prepared", "unfinished", reserve));
        Assert.Equal("slot", Playable(slot: "slot", prepared: "prepared", unfinished: "unfinished", reserve: reserve));
        Assert.Equal("prepared", Playable(prepared: "prepared", unfinished: "unfinished", reserve: reserve));
        Assert.Equal("unfinished", Playable(unfinished: "unfinished", reserve: reserve));
        Assert.Equal("r", Playable(reserve: reserve));
    }

    [Fact]
    public void Le_pc_ne_genere_que_si_le_serveur_n_a_rien_et_assez_tot()
    {
        Assert.Equal(PrepStep.TakeServer, LockGate.Preparation(true, Start, Start.AddHours(-20)));
        Assert.Equal(PrepStep.Defer, LockGate.Preparation(false, Start, Start.AddHours(-20)));
        Assert.Equal(PrepStep.BuildHere, LockGate.Preparation(false, Start, Start.AddHours(-2)));
        Assert.Equal(PrepStep.BuildHere, LockGate.Preparation(false, Start, Start.AddMinutes(10)));
    }

    [Fact]
    public void Un_refus_de_la_verification_passe_au_fournisseur_suivant() =>
        Assert.Equal(RetryAction.NextProvider, BuildRetryPolicy.Decide(new BuildFailure(BuildFailureKind.Refused, ""), 1, false).Action);

    [Fact]
    public void Rien_n_est_genere_sous_verrou()
    {
        var here = Here();
        var lockCode = File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "NemoPc", "Locking", "LockController.cs")));
        foreach (var forbidden in new[] { "NativeBuildRun", "BuildPromptText", "FillComposerScript", "AssistantSite.ChatGpt" })
            Assert.DoesNotContain(forbidden, lockCode);
    }

    private static string Here([CallerFilePath] string here = "") => here;
}
