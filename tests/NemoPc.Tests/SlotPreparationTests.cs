using NemoPc.Core.Api;
using Xunit;

namespace NemoPc.Tests;

public class SlotPreparationTests
{
    private static SlotPreparation Server(string state, string? reason = null, bool? enabled = true) =>
        new("2026-12-25T17:00", state, state == "ready", null, reason, enabled);

    [Theory]
    [InlineData("preparing", null)]
    [InlineData("ready", null)]
    [InlineData("none", null)]
    [InlineData("failed", "wait")]
    [InlineData("none", "busy")]
    public void Le_serveur_ecrit_tant_qu_il_le_peut(string state, string? reason) =>
        Assert.True(SlotPolicy.ServerWrites(Server(state, reason), started: false));

    [Theory]
    [InlineData("failed", "ai_key")]
    [InlineData("failed", "quota")]
    [InlineData("failed", "slot_cap")]
    [InlineData("failed", "day_cap")]
    [InlineData("none", "subject")]
    public void Refus_du_serveur_ce_pc_genere(string state, string reason) =>
        Assert.False(SlotPolicy.ServerWrites(Server(state, reason), started: false));

    [Fact]
    public void Serveur_muet_eteint_ou_en_retard_ce_pc_genere()
    {
        Assert.False(SlotPolicy.ServerWrites(null, started: false));
        Assert.False(SlotPolicy.ServerWrites(Server("none", enabled: false), started: false));
        Assert.False(SlotPolicy.ServerWrites(Server("failed", "wait"), started: true));
        Assert.True(SlotPolicy.ServerWrites(Server("preparing"), started: true));
    }
}
