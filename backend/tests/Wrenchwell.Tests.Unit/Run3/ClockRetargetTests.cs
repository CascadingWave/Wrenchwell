// Run 3 R7a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R7A (or removes the guard).
// Expected contract additions (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, class ResponseClock, pure; Developer rules at
// Gate 3). The existing members and the existing StartsOn rule are UNCHANGED (ResponseClockTests keeps its rows, incl. approve/false/false).
//   public static class ResponseClock
//   {
//       // F126a (spec 6.5 "a priority change by the planner recalculates the target from the elapsed counted time"): a running or paused
//       // clock takes the new priority's target; the counted time is kept, so remaining = new target - elapsed (never below 0) and IsDue is
//       // true at once when elapsed >= new target (the next job run breaches it). A stopped or breached clock is returned unchanged (a
//       // breached clock stays breached). A new priority with no target (null) leaves the clock unchanged (QA proposal; Gate 3 ruling).
//       public static ResponseClockState Retarget(ResponseClockState c, int? newTargetMinutes);
//       // F126b: whether a transition starts the clock now. create -> !approvalApplies (as StartsOn); approve -> no clock yet (whatever the
//       // type's approval setting says now: the setting changed between create and approve never leaves an order with no clock); any
//       // other transition -> false.
//       public static bool StartsNow(string transition, bool approvalApplies, bool hasClock);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R7a: response clock hardening (WOM-06 hardening a and b; spec 6.5; F126). ClockHardeningTests (integration) proves the PATCH,
/// bulk reprioritize and approve paths; the existing ResponseClockTests stay as they are.
/// </summary>
public sealed class ClockRetargetTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 4, 8, 0, 0, TimeSpan.Zero);

    private static ResponseClockState Running(int target) => ResponseClock.Start(T0, target, "wall")!;

    [Fact] // F126a: Routine (2880) running for 30 min, changed to Emergency (60): target 60, 30 counted, 30 remaining, not due
    public void WOM06_H_A_GivenRunningClock_WhenRetargetedLower_ThenNewTargetAndCountedTimeKept()
    {
        var c = Running(2880);
        var now = T0.AddMinutes(30);

        var r = ResponseClock.Retarget(c, 60);

        Assert.Equal("running", r.State);
        Assert.Equal(60, r.TargetMinutes);
        Assert.Equal(T0, r.StartedAt);
        Assert.Equal(30m, ResponseClock.ElapsedMinutes(r, now));
        Assert.Equal(30m, ResponseClock.RemainingMinutes(r, now));
        Assert.False(ResponseClock.IsDue(r, now));
    }

    [Fact] // F126a boundary: elapsed already past the new target -> remaining 0 and due now (the job breaches it); never negative
    public void WOM06_H_A_GivenElapsedBeyondNewTarget_WhenRetargeted_ThenDueAndRemainingZero()
    {
        var c = Running(2880);
        var now = T0.AddMinutes(90);

        var r = ResponseClock.Retarget(c, 60);

        Assert.Equal(0m, ResponseClock.RemainingMinutes(r, now));
        Assert.True(ResponseClock.IsDue(r, now));
        Assert.True(ResponseClock.IsDue(r, T0.AddMinutes(60))); // exactly at the target is due (CL5 >=)
    }

    [Fact] // F126a: a raise (Emergency 60 -> Urgent 240) after 50 min leaves 190
    public void WOM06_H_A_GivenRunningClock_WhenRetargetedHigher_ThenMoreTimeLeft()
    {
        var r = ResponseClock.Retarget(Running(60), 240);
        Assert.Equal(190m, ResponseClock.RemainingMinutes(r, T0.AddMinutes(50)));
    }

    [Fact] // F126a: a paused clock (on hold) keeps its counted minutes and pause, and takes the new target
    public void WOM06_H_A_GivenPausedClock_WhenRetargeted_ThenStillPausedWithNewTarget()
    {
        var paused = ResponseClock.Pause(Running(2880), T0.AddMinutes(20));

        var r = ResponseClock.Retarget(paused, 60);

        Assert.Equal("paused", r.State);
        Assert.Equal(60, r.TargetMinutes);
        Assert.Equal(20m, r.CountedMinutes);
        Assert.Equal(40m, ResponseClock.RemainingMinutes(r, T0.AddHours(5))); // frozen while paused
    }

    [Fact] // F126a "a breached clock stays breached": unchanged, whatever the new target
    public void WOM06_H_A_GivenBreachedClock_WhenRetargeted_ThenUnchanged()
    {
        var breached = ResponseClock.Breach(Running(60), T0.AddMinutes(61));
        Assert.Same(breached, ResponseClock.Retarget(breached, 2880));
        Assert.Equal("breached", ResponseClock.Retarget(breached, 2880).State);
    }

    [Fact] // a stopped clock (response met) is history: unchanged
    public void WOM06_H_A_GivenStoppedClock_WhenRetargeted_ThenUnchanged()
    {
        var stopped = ResponseClock.Stop(Running(60), T0.AddMinutes(10));
        Assert.Same(stopped, ResponseClock.Retarget(stopped, 30));
    }

    [Fact] // QA proposal (Gate 3): a new priority without a target (Low) leaves the running clock as it is
    public void WOM06_H_A_GivenNoNewTarget_WhenRetargeted_ThenUnchanged()
    {
        var c = Running(240);
        Assert.Same(c, ResponseClock.Retarget(c, null));
    }

    [Fact] // negative: a target below one minute is refused like Start refuses it
    public void WOM06_H_A_GivenTargetBelowOne_WhenRetargeted_ThenRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ResponseClock.Retarget(Running(60), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ResponseClock.Retarget(Running(60), -5));
    }

    [Fact] // F126a with the business counter: the counted time is whatever the counter counted (only the target changes)
    public void WOM06_H_A_GivenBusinessCounter_WhenRetargeted_ThenRemainingUsesTheCounter()
    {
        static decimal Half(DateTimeOffset a, DateTimeOffset b) => ResponseClock.WallMinutes(a, b) / 2m; // a stand-in calendar counting half the wall time
        var c = ResponseClock.Start(T0, 2880, "business")!;
        var r = ResponseClock.Retarget(c, 120);
        Assert.Equal(70m, ResponseClock.RemainingMinutes(r, T0.AddMinutes(100), Half));
    }

    // ============================================================================ F126b

    [Theory] // F126b: approve starts the clock whenever there is none (the setting changed between create and approve); never a second start
    [InlineData("create", false, false, true)]
    [InlineData("create", true, false, false)]
    [InlineData("approve", true, false, true)]
    [InlineData("approve", false, false, true)] // created while approval applied (no clock), setting turned off before approve
    [InlineData("approve", true, true, false)]
    [InlineData("approve", false, true, false)] // started at create: never restarted
    [InlineData("submit", true, false, false)]
    [InlineData("start", false, false, false)]
    [InlineData("release", false, false, false)]
    public void WOM06_H_B_GivenTransitionSettingAndClock_WhenAsked_ThenStartsOnlyWhenNoneExists(string transition, bool approvalApplies, bool hasClock, bool starts)
    {
        Assert.Equal(starts, ResponseClock.StartsNow(transition, approvalApplies, hasClock));
    }

    [Fact] // regression: the existing CL1 rule is unchanged (ResponseClockTests rows still hold)
    public void WOM06_GivenExistingStartsOn_WhenAsked_ThenUnchanged()
    {
        Assert.True(ResponseClock.StartsOn("create", false));
        Assert.False(ResponseClock.StartsOn("approve", false));
        Assert.True(ResponseClock.StartsOn("approve", true));
    }
}
