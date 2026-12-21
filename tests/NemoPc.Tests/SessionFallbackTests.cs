using NemoPc.Core.Scheduling;
using NemoPc.Core.Storage;

namespace NemoPc.Tests;

/// <summary>Le verrou échoue : la séance s'ouvre tout de suite sans verrou (contenu connu, sinon réserve, sinon proposition honnête).</summary>
public class SessionFallbackTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Week = TimeSpan.FromDays(7);
    private static readonly TimeSpan Left = TimeSpan.FromMinutes(20);

    [Fact]
    public void Contenu_connu_il_s_ouvre_meme_si_une_reserve_existe()
    {
        var plan = SessionFallback.Decide("https://nemo.test/exercise/a", new ReserveExercise("https://nemo.test/exercise/r", Now), Now, Left, Week);
        Assert.Equal(new FallbackPlan(FallbackKind.OpenKnown, "https://nemo.test/exercise/a"), plan);
    }

    [Fact]
    public void Sans_contenu_la_reserve_recente_sert_la_vieille_non()
    {
        Assert.Equal(FallbackKind.OpenReserve, SessionFallback.Decide(null, new ReserveExercise("u", Now.AddDays(-2)), Now, Left, Week).Kind);
        Assert.Equal(FallbackKind.OfferRetry, SessionFallback.Decide(null, new ReserveExercise("u", Now.AddDays(-8)), Now, Left, Week).Kind);
        Assert.Equal(FallbackKind.OpenReserve, SessionFallback.Decide("  ", new ReserveExercise("u", Now), Now, Left, Week).Kind);
    }

    [Fact]
    public void Ni_contenu_ni_reserve_on_propose_de_reessayer_jamais_une_annulation_muette()
        => Assert.Equal(FallbackKind.OfferRetry, SessionFallback.Decide(null, null, Now, Left, Week).Kind);

    [Fact]
    public void Plus_de_temps_rien_a_ouvrir()
    {
        Assert.Equal(FallbackKind.Ended, SessionFallback.Decide("u", null, Now, TimeSpan.Zero, Week).Kind);
        Assert.Equal(FallbackKind.Ended, SessionFallback.Decide(null, null, Now, TimeSpan.FromMinutes(-3), Week).Kind);
    }

    [Fact]
    public void Plus_de_nouvel_essai_sous_verrou_ni_annulation_muette()
    {
        var src = File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, "..", "..", "src", "NemoPc", "SessionRunner.cs")));
        Assert.DoesNotContain("Séance de révision annulée", src);
        Assert.DoesNotContain("MaxStartAttempts", src);
        Assert.Contains("OpenFallbackAsync", src);
    }

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string here = "") => here;
}
