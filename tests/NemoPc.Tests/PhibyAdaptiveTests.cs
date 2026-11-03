using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public class PhibyAdaptiveTests
{
    private static TestQuestion Q(string prompt) => new("qcm", prompt, [], ["a", "b"], 0, 0, "", [], 0, 0, "", "");

    [Fact]
    public void Le_lot_suivant_part_a_la_moitie_du_lot_en_cours()
    {
        var batches = TestSpec.Batches(30); // 8, 8, 8, 6
        Assert.Equal(0, TestSpec.AdaptiveGate(batches, 0));
        Assert.Equal(4, TestSpec.AdaptiveGate(batches, 1));
        Assert.Equal(12, TestSpec.AdaptiveGate(batches, 2));
        Assert.Equal(20, TestSpec.AdaptiveGate(batches, 3)); // 16 réponses (2 lots) + la moitié du 3e lot
    }

    [Fact]
    public void Le_taux_decide_de_la_tendance()
    {
        Assert.Equal("up", new TestPerformance(5, 4, []).Trend);
        Assert.Equal("down", new TestPerformance(5, 2, ["x"]).Trend);
        Assert.Equal("same", new TestPerformance(5, 3, []).Trend);
        Assert.Equal("same", new TestPerformance(2, 0, []).Trend); // trop peu de réponses pour conclure
    }

    [Fact]
    public void La_performance_est_calculee_depuis_les_verdicts()
    {
        var questions = new[] { Q("zéro"), Q("un"), Q("deux") };
        var perf = TestPerformance.From(new Dictionary<int, bool> { [0] = true, [1] = false, [2] = false, [99] = false }, questions);
        Assert.Equal(4, perf.Answered);
        Assert.Equal(1, perf.Correct);
        Assert.Equal(["un", "deux"], perf.MissedPrompts);
    }

    [Fact]
    public void Le_premier_lot_n_a_pas_de_consigne_d_adaptation()
    {
        var spec = new TestSpec(Questions: 20);
        Assert.DoesNotContain("ADAPTE LA DIFFICULTÉ", PhibyTestPrompt.Build(spec, "Maths", false, 8, null, null));
        Assert.DoesNotContain("ADAPTE LA DIFFICULTÉ", PhibyTestPrompt.Build(spec, "Maths", false, 8, ["a"], new TestPerformance(0, 0, [])));
    }

    [Fact]
    public void Le_lot_suivant_recoit_taux_et_notions_ratees()
    {
        var spec = new TestSpec(Questions: 20);
        var prompt = PhibyTestPrompt.Build(spec, "Maths", false, 8, ["Q1", "Q2"], new TestPerformance(4, 1, ["Dérive $f(x)=x^2$"]));
        Assert.Contains("1 question sur 4 (25 %)", prompt);
        Assert.Contains("redescends d'un cran", prompt);
        Assert.Contains("NOTIONS RATÉES", prompt);
        Assert.Contains("Dérive", prompt);
        var up = PhibyTestPrompt.Build(spec, "Maths", false, 8, ["Q1"], new TestPerformance(6, 6, []));
        Assert.Contains("monte d'un cran", up);
        Assert.DoesNotContain("NOTIONS RATÉES", up);
    }
}
