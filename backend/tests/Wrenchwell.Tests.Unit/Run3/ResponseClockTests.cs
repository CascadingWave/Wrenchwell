using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R1b, WOM-06 response clock as pure functions (WorkOrders spec 6.5 CL1 to CL5; D13; R1b contract section 1 and 8).
/// Guarded by RUN3_R1B so the unit project compiles before the types exist; the builder removes the guard.
///
/// CONTRACT these tests are written against (QA Engineer statement; names are binding unless the Developer rules otherwise):
/// <code>
/// namespace Wrenchwell.Modules.Work.Contracts;
///
/// // One clock's state (mirrors app.work_order_clock: counted_minutes is the time counted up to the last pause or stop).
/// public sealed record ResponseClockState(
///     string State,                // "running" | "paused" | "stopped" | "breached"   (no clock at all = Start returns null; the view says "none")
///     DateTimeOffset StartedAt,
///     int TargetMinutes,           // snapshot taken at start (a later priority change never alters it)
///     string Basis,                // "wall" | "business"
///     decimal CountedMinutes,      // minutes counted before RunningSince
///     DateTimeOffset? RunningSince,// start or last resume; null while paused or stopped
///     DateTimeOffset? PausedAt,
///     DateTimeOffset? StoppedAt,
///     DateTimeOffset? BreachedAt);
///
/// public static class ResponseClock
/// {
///     // CL1: create starts it when no approval applies; approve starts it when approval applies; nothing else starts it.
///     public static bool StartsOn(string transition, bool approvalApplies);
///     // null when the priority has no target; ArgumentOutOfRangeException for a target below 1; ArgumentException for an unknown basis.
///     public static ResponseClockState? Start(DateTimeOffset at, int? targetMinutes, string basis);
///     // CL2 running -> paused (counts the running span); any other state is returned unchanged.
///     public static ResponseClockState Pause(ResponseClockState c, DateTimeOffset at, Func&lt;DateTimeOffset, DateTimeOffset, decimal&gt;? count = null);
///     // CL3 paused -> running; any other state is returned unchanged.
///     public static ResponseClockState Resume(ResponseClockState c, DateTimeOffset at);
///     // CL4 running or paused -> stopped; stopped is returned unchanged.
///     public static ResponseClockState Stop(ResponseClockState c, DateTimeOffset at, Func&lt;DateTimeOffset, DateTimeOffset, decimal&gt;? count = null);
///     // counted minutes at now (frozen while paused or stopped). count null = wall minutes.
///     public static decimal ElapsedMinutes(ResponseClockState c, DateTimeOffset now, Func&lt;DateTimeOffset, DateTimeOffset, decimal&gt;? count = null);
///     // TargetMinutes - elapsed, never below 0.
///     public static decimal RemainingMinutes(ResponseClockState c, DateTimeOffset now, Func&lt;DateTimeOffset, DateTimeOffset, decimal&gt;? count = null);
///     // CL5 guard: state running, never breached, elapsed &gt;= target.
///     public static bool IsDue(ResponseClockState c, DateTimeOffset now, Func&lt;DateTimeOffset, DateTimeOffset, decimal&gt;? count = null);
///     // CL5: running -> breached (BreachedAt = at); an already breached clock is returned unchanged (no second breach).
///     public static ResponseClockState Breach(ResponseClockState c, DateTimeOffset at);
///     // wall minutes between two instants (fractional; 0 when to &lt;= from).
///     public static decimal WallMinutes(DateTimeOffset from, DateTimeOffset to);
/// }
/// </code>
/// The business counter is <see cref="BusinessClock.WorkingMinutes"/> (BusinessClockTests states its contract).
/// Assumptions encoded: a breached clock is not stopped or paused by these functions (not asserted either way);
/// remaining time never goes negative; the comparison at the target is "&gt;=" (the minute the target is reached is a breach).
/// </summary>
public sealed class ResponseClockTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 3, 15, 0, 0, TimeSpan.Zero); // a Tuesday

    private static DateTimeOffset At(int minutes) => T0.AddMinutes(minutes);

    private static ResponseClockState Running(int target = 60, string basis = "wall") => ResponseClock.Start(T0, target, basis)!;

    // ============================================================================ CL1 start rule

    [Theory] // WOM-06-AC1 / spec 6.5 CL1: starts at creation when no approval applies, at Approved when approval applies, never on other steps
    [InlineData("create", false, true)]
    [InlineData("create", true, false)]
    [InlineData("approve", true, true)]
    [InlineData("approve", false, false)] // already started at creation
    [InlineData("submit", true, false)]
    [InlineData("start", false, false)]
    [InlineData("plan", false, false)]
    [InlineData("schedule", true, false)]
    [InlineData("release", false, false)]
    [InlineData("", false, false)]
    public void WOM06_AC1_GivenTransitionAndApprovalRule_WhenAskedWhetherTheClockStarts_ThenOnlyCreateOrApproveAsTheRuleSays(string transition, bool approvalApplies, bool starts)
    {
        Assert.Equal(starts, ResponseClock.StartsOn(transition, approvalApplies));
    }

    [Fact] // WOM-06-AC1: a priority with a target starts a running clock with the target snapshot, nothing counted yet
    public void WOM06_AC1_GivenTarget_WhenStarted_ThenRunningWithSnapshotAndZeroCounted()
    {
        var c = ResponseClock.Start(T0, 60, "wall");

        Assert.NotNull(c);
        Assert.Equal("running", c!.State);
        Assert.Equal(T0, c.StartedAt);
        Assert.Equal(60, c.TargetMinutes);
        Assert.Equal("wall", c.Basis);
        Assert.Equal(0m, c.CountedMinutes);
        Assert.Equal(T0, c.RunningSince);
        Assert.Null(c.PausedAt);
        Assert.Null(c.StoppedAt);
        Assert.Null(c.BreachedAt);
        Assert.Equal(0m, ResponseClock.ElapsedMinutes(c, T0));
        Assert.Equal(60m, ResponseClock.RemainingMinutes(c, T0));
    }

    [Fact] // spec 6.5: no clock when the priority has no target (Low in the seed)
    public void WOM06_GivenNoTarget_WhenStarted_ThenNoClock()
    {
        Assert.Null(ResponseClock.Start(T0, null, "wall"));
    }

    [Theory] // boundary: a target below 1 minute is refused (DB CHECK response_target_minutes >= 1); an unknown basis is refused
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void WOM06_GivenTargetBelowOne_WhenStarted_ThenArgumentOutOfRange(int target)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ResponseClock.Start(T0, target, "wall"));
    }

    [Theory]
    [InlineData("fortnight")]
    [InlineData("")]
    [InlineData("WALL")]
    public void WOM06_GivenUnknownBasis_WhenStarted_ThenArgumentException(string basis)
    {
        Assert.ThrowsAny<ArgumentException>(() => ResponseClock.Start(T0, 60, basis));
    }

    [Fact] // boundary: the largest target is accepted and counted without overflow
    public void WOM06_GivenMaxTarget_WhenStarted_ThenRemainingIsTheTarget()
    {
        var c = ResponseClock.Start(T0, int.MaxValue, "wall")!;
        Assert.Equal(int.MaxValue, c.TargetMinutes);
        Assert.Equal((decimal)int.MaxValue - 30m, ResponseClock.RemainingMinutes(c, At(30)));
    }

    // ============================================================================ wall elapsed

    [Theory] // WOM-06 test notes "table of start dates to expected due times": wall elapsed and remaining at points after the start
    [InlineData(0, 0, 60)]
    [InlineData(1, 1, 59)]
    [InlineData(25, 25, 35)]
    [InlineData(59, 59, 1)]
    [InlineData(60, 60, 0)]
    [InlineData(500, 500, 0)] // remaining never below zero
    public void WOM06_GivenRunningWallClock_WhenRead_ThenElapsedAndRemainingFollowWallMinutes(int after, int elapsed, int remaining)
    {
        var c = Running();
        Assert.Equal((decimal)elapsed, ResponseClock.ElapsedMinutes(c, At(after)));
        Assert.Equal((decimal)remaining, ResponseClock.RemainingMinutes(c, At(after)));
    }

    [Fact] // wall minutes are fractional; a reversed span counts zero
    public void WOM06_GivenSpans_WhenWallMinutesCounted_ThenFractionalAndNeverNegative()
    {
        Assert.Equal(1.5m, ResponseClock.WallMinutes(T0, T0.AddSeconds(90)));
        Assert.Equal(0m, ResponseClock.WallMinutes(T0, T0));
        Assert.Equal(0m, ResponseClock.WallMinutes(T0, T0.AddMinutes(-5)));
        Assert.Equal(1440m, ResponseClock.WallMinutes(T0, T0.AddDays(1)));
    }

    [Fact] // instants in different offsets are the same instant (site time zone is a display matter for wall time)
    public void WOM06_GivenStartInAnotherOffset_WhenRead_ThenElapsedIsInstantBased()
    {
        var chicagoStart = new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.FromHours(-6)); // = T0
        var c = ResponseClock.Start(chicagoStart, 60, "wall")!;
        Assert.Equal(10m, ResponseClock.ElapsedMinutes(c, At(10)));
    }

    // ============================================================================ CL2 / CL3 pause and resume

    [Fact] // WOM-06-AC2: paused minutes are not counted and the remaining target resumes
    public void WOM06_AC2_GivenRunningClock_WhenHeldAndReleased_ThenPausedMinutesNotCounted()
    {
        var c = Running();
        var paused = ResponseClock.Pause(c, At(10));

        Assert.Equal("paused", paused.State);
        Assert.Equal(At(10), paused.PausedAt);
        Assert.Equal(10m, paused.CountedMinutes);
        Assert.Null(paused.RunningSince);
        Assert.Equal(10m, ResponseClock.ElapsedMinutes(paused, At(30))); // frozen while paused
        Assert.Equal(50m, ResponseClock.RemainingMinutes(paused, At(30)));

        var resumed = ResponseClock.Resume(paused, At(40));
        Assert.Equal("running", resumed.State);
        Assert.Equal(At(40), resumed.RunningSince);
        Assert.Equal(20m, ResponseClock.ElapsedMinutes(resumed, At(50))); // 10 before the hold + 10 after
        Assert.Equal(40m, ResponseClock.RemainingMinutes(resumed, At(50)));
        Assert.Equal(T0, resumed.StartedAt);
        Assert.Equal(60, resumed.TargetMinutes);
    }

    [Fact] // WOM-06-AC2: several holds accumulate correctly
    public void WOM06_AC2_GivenTwoHolds_WhenRead_ThenOnlyRunningSpansCount()
    {
        var c = Running();
        c = ResponseClock.Pause(c, At(5));
        c = ResponseClock.Resume(c, At(100));
        c = ResponseClock.Pause(c, At(110));
        c = ResponseClock.Resume(c, At(200));
        Assert.Equal(15m + 5m, ResponseClock.ElapsedMinutes(c, At(205)));
    }

    [Fact] // WOM-06-AC2 negative: a paused clock is never due however long it waits
    public void WOM06_AC2_GivenPausedClock_WhenLongPastTheTarget_ThenNotDue()
    {
        var paused = ResponseClock.Pause(Running(), At(59));
        Assert.False(ResponseClock.IsDue(paused, At(10_000)));
    }

    [Fact] // CL2/CL3 guards: pausing a non-running clock and resuming a non-paused clock change nothing
    public void WOM06_GivenWrongState_WhenPausedOrResumed_ThenUnchanged()
    {
        var running = Running();
        Assert.Equal(running, ResponseClock.Resume(running, At(5)));

        var paused = ResponseClock.Pause(running, At(5));
        Assert.Equal(paused, ResponseClock.Pause(paused, At(9)));

        var stopped = ResponseClock.Stop(running, At(20));
        Assert.Equal(stopped, ResponseClock.Pause(stopped, At(25)));
        Assert.Equal(stopped, ResponseClock.Resume(stopped, At(25))); // release after the work started never restarts the clock
    }

    // ============================================================================ CL4 stop

    [Fact] // WOM-06-AC1: the first In progress stops the clock; elapsed is frozen; a stopped clock is never due
    public void WOM06_AC1_GivenRunningClock_WhenStopped_ThenFrozenAndNeverDue()
    {
        var stopped = ResponseClock.Stop(Running(), At(30));

        Assert.Equal("stopped", stopped.State);
        Assert.Equal(At(30), stopped.StoppedAt);
        Assert.Equal(30m, ResponseClock.ElapsedMinutes(stopped, At(500)));
        Assert.Equal(30m, ResponseClock.RemainingMinutes(stopped, At(500)));
        Assert.False(ResponseClock.IsDue(stopped, At(500)));
        Assert.Equal(stopped, ResponseClock.Stop(stopped, At(45))); // a second stop changes nothing (stops at the FIRST In progress)
    }

    [Fact] // CL4 from paused (cancel while on hold): the paused minutes are not counted
    public void WOM06_GivenPausedClock_WhenStopped_ThenStoppedWithCountedBeforeThePause()
    {
        var stopped = ResponseClock.Stop(ResponseClock.Pause(Running(), At(10)), At(25));
        Assert.Equal("stopped", stopped.State);
        Assert.Equal(10m, ResponseClock.ElapsedMinutes(stopped, At(90)));
    }

    // ============================================================================ CL5 breach

    [Theory] // WOM-06-AC3: due at the target (>=), not one minute before
    [InlineData(59, false)]
    [InlineData(60, true)]
    [InlineData(61, true)]
    public void WOM06_AC3_GivenRunningClock_WhenCheckedAroundTheTarget_ThenDueFromTheTarget(int after, bool due)
    {
        Assert.Equal(due, ResponseClock.IsDue(Running(), At(after)));
    }

    [Fact] // WOM-06-AC3: breaching records the time once; the breached clock is not due again (the job's re-run is a no-op)
    public void WOM06_AC3_GivenDueClock_WhenBreachedTwice_ThenBreachedOnceAndNotDueAgain()
    {
        var breached = ResponseClock.Breach(Running(), At(61));

        Assert.Equal("breached", breached.State);
        Assert.Equal(At(61), breached.BreachedAt);
        Assert.False(ResponseClock.IsDue(breached, At(62)));
        Assert.False(ResponseClock.IsDue(breached, At(10_000)));

        var again = ResponseClock.Breach(breached, At(90));
        Assert.Equal(At(61), again.BreachedAt);
        Assert.Equal("breached", again.State);
    }

    [Fact] // WOM-06-AC2 + AC3: a hold pushes the due time out by exactly the paused minutes
    public void WOM06_AC2_AC3_GivenHoldOfThirtyMinutes_WhenChecked_ThenDueThirtyMinutesLater()
    {
        var c = ResponseClock.Resume(ResponseClock.Pause(Running(), At(10)), At(40));
        Assert.False(ResponseClock.IsDue(c, At(89)));
        Assert.True(ResponseClock.IsDue(c, At(90)));
    }

    [Fact] // spec 6.5: the target is the snapshot taken at start - the clock keeps it through pause and resume
    public void WOM06_GivenRunningClock_WhenPausedAndResumed_ThenTargetSnapshotKept()
    {
        var c = ResponseClock.Start(T0, 240, "wall")!;
        c = ResponseClock.Resume(ResponseClock.Pause(c, At(1)), At(2));
        Assert.Equal(240, c.TargetMinutes);
    }

    // ============================================================================ business basis (with the calendar counter)

    private static CalendarView WeekdayCalendar() => new(Guid.CreateVersion7(), "UTC", Guid.CreateVersion7(), new DateOnly(2026, 1, 1),
        [.. Enumerable.Range(1, 5).Select(d => new WorkingPeriod(d, "08:00", "17:00"))], []);

    [Fact] // WOM-06 business basis: only minutes inside working hours count (Tue 16:30 start, Wed 08:45 = 30 + 45 = 75 minutes)
    public void WOM06_GivenBusinessClockOvernight_WhenRead_ThenOnlyWorkingMinutesCount()
    {
        var cal = WeekdayCalendar();
        decimal Count(DateTimeOffset a, DateTimeOffset b) => BusinessClock.WorkingMinutes(cal, a, b) ?? ResponseClock.WallMinutes(a, b);
        var start = new DateTimeOffset(2026, 11, 3, 16, 30, 0, TimeSpan.Zero);
        var c = ResponseClock.Start(start, 60, "business")!;

        var wed0815 = new DateTimeOffset(2026, 11, 4, 8, 15, 0, TimeSpan.Zero);
        var wed0845 = new DateTimeOffset(2026, 11, 4, 8, 45, 0, TimeSpan.Zero);
        Assert.Equal(45m, ResponseClock.ElapsedMinutes(c, wed0815, Count));
        Assert.Equal(15m, ResponseClock.RemainingMinutes(c, wed0815, Count));
        Assert.False(ResponseClock.IsDue(c, wed0815, Count));
        Assert.Equal(75m, ResponseClock.ElapsedMinutes(c, wed0845, Count));
        Assert.True(ResponseClock.IsDue(c, wed0845, Count));
        // control: the same span on wall time is far beyond the target
        Assert.True(ResponseClock.ElapsedMinutes(c, wed0815) > 900m);
    }

    [Fact] // WOM-06 business basis + hold: a pause across the night counts only the working minutes before and after
    public void WOM06_GivenBusinessClockWithHold_WhenRead_ThenPausedAndClosedMinutesNotCounted()
    {
        var cal = WeekdayCalendar();
        decimal Count(DateTimeOffset a, DateTimeOffset b) => BusinessClock.WorkingMinutes(cal, a, b) ?? ResponseClock.WallMinutes(a, b);
        var tue1600 = new DateTimeOffset(2026, 11, 3, 16, 0, 0, TimeSpan.Zero);
        var c = ResponseClock.Start(tue1600, 120, "business")!;
        c = ResponseClock.Pause(c, tue1600.AddMinutes(30), Count); // 30 counted
        Assert.Equal(30m, c.CountedMinutes);
        c = ResponseClock.Resume(c, new DateTimeOffset(2026, 11, 4, 9, 0, 0, TimeSpan.Zero)); // released Wed 09:00
        Assert.Equal(40m, ResponseClock.ElapsedMinutes(c, new DateTimeOffset(2026, 11, 4, 9, 10, 0, TimeSpan.Zero), Count));
    }

    [Fact] // the counter is used when stopping too (the stop freezes counted working minutes, not wall minutes)
    public void WOM06_GivenBusinessClock_WhenStoppedNextMorning_ThenCountedWorkingMinutesFrozen()
    {
        var cal = WeekdayCalendar();
        decimal Count(DateTimeOffset a, DateTimeOffset b) => BusinessClock.WorkingMinutes(cal, a, b) ?? ResponseClock.WallMinutes(a, b);
        var c = ResponseClock.Start(new DateTimeOffset(2026, 11, 6, 16, 50, 0, TimeSpan.Zero), 60, "business")!; // Friday 16:50
        var stopped = ResponseClock.Stop(c, new DateTimeOffset(2026, 11, 9, 8, 5, 0, TimeSpan.Zero), Count); // Monday 08:05
        Assert.Equal(15m, ResponseClock.ElapsedMinutes(stopped, new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero), Count));
    }
}
