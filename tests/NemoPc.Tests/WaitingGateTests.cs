using NemoPc.Core.Ai;

namespace NemoPc.Tests;

public class WaitingGateTests
{
    [Fact]
    public void A_line_arriving_after_success_does_not_reopen_the_screen()
    {
        var gate = new WaitingGate();
        var ticket = gate.Begin();
        Assert.True(gate.Accepts(ticket));
        gate.Close();
        Assert.False(gate.Accepts(ticket));
    }

    [Fact]
    public void A_line_of_a_replaced_generation_is_ignored()
    {
        var gate = new WaitingGate();
        var old = gate.Begin();
        var next = gate.Begin();
        Assert.False(gate.Accepts(old));
        Assert.True(gate.Accepts(next));
    }

    [Theory]
    [InlineData("https://nemo.test/exercise/0123456789abcdef?step=2", true)]
    [InlineData("https://nemo.test/fiche/0123456789abcdef", true)]
    [InlineData("https://claude.ai/new", false)]
    [InlineData("https://nemo.test/", false)]
    [InlineData(null, false)]
    public void Only_a_session_page_means_success(string? url, bool expected) => Assert.Equal(expected, WaitingGate.IsExercisePage(url));
}
