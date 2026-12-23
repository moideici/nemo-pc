using NemoPc.Core.Models;
using NemoPc.Core.Scheduling;
using NemoPc.Core.Storage;

namespace NemoPc.Tests;

public class PreparePolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 16, 18, 5, 0, TimeSpan.FromHours(1));

    private static PlanSession Slot(string id, double hours) => new() { Id = id, StartsAt = Now.AddHours(hours), EndsAt = Now.AddHours(hours + 0.5), Minutes = 30 };

    private static Plan Of(params PlanSession[] sessions) => new() { Reliable = true, Days = [new PlanDay { Sessions = [.. sessions] }] };

    private static PlanSession? Target(Plan plan, params string[] handled) => PreparePolicy.Target(plan, Now, Now, handled.ToHashSet(), new SchedulerOptions());

    [Fact]
    public void Only_the_next_slot_is_prepared_as_soon_as_the_previous_one_is_over() =>
        Assert.Equal("demain", Target(Of(Slot("fini", -1), Slot("demain", 23.5), Slot("apres", 30)))?.Id);

    [Fact]
    public void Nothing_during_a_slot_or_too_far_ahead()
    {
        Assert.Null(Target(Of(Slot("en-cours", -0.25), Slot("demain", 20))));
        Assert.Equal("demain", Target(Of(Slot("en-cours", -0.25), Slot("demain", 20)), "en-cours")?.Id);
        Assert.Null(Target(Of(Slot("lundi", 70))));
    }

    [Fact]
    public void A_ready_session_is_not_prepared_again()
    {
        var target = Slot("demain", 20);
        Assert.False(PreparePolicy.ShouldPrepare(target, new PreparedSession("demain", "https://nemo.test/exercise/1"), Now.AddDays(1)));
        Assert.True(PreparePolicy.ShouldPrepare(target, new PreparedSession("hier", "https://nemo.test/exercise/1"), Now));
    }

    [Fact]
    public void Failures_wait_longer_and_longer_then_stop()
    {
        var target = Slot("demain", 20);
        PreparedSession? state = null;
        var previous = TimeSpan.Zero;
        for (var i = 0; i < 4; i++)
        {
            state = PreparePolicy.Failed("demain", state, Now);
            var wait = state.RetryAt - Now;
            Assert.True(wait > previous);
            Assert.False(PreparePolicy.ShouldPrepare(target, state, Now + wait - TimeSpan.FromSeconds(1)));
            Assert.True(PreparePolicy.ShouldPrepare(target, state, state.RetryAt));
            previous = wait;
        }
        Assert.False(PreparePolicy.ShouldPrepare(target, PreparePolicy.Failed("demain", state, Now), Now.AddDays(1)));
    }

    [Fact]
    public void Another_device_preparing_is_not_a_failure()
    {
        var state = PreparePolicy.Deferred("demain", null, Now);
        Assert.Equal(0, state.Failures);
        Assert.Equal(Now + PreparePolicy.Later, state.RetryAt);
    }
}
