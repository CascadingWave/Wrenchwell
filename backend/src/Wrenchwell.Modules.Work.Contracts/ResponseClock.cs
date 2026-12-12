using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work.Contracts;

/// <summary>Response clock states (spec 6.5). "none" is the view's word for "no clock, or not started yet".</summary>
public static class ResponseClockStates
{
    public const string None = "none";
    public const string NotStarted = "not_started";
    public const string Running = "running";
    public const string Paused = "paused";
    public const string Stopped = "stopped";
    public const string Breached = "breached";
}

/// <summary>How a response clock counts time: wall minutes or minutes inside the site's business calendar.</summary>
public static class ClockBases
{
    public const string Wall = "wall";
    public const string Business = "business";

    public static readonly string[] All = [Wall, Business];
}

/// <summary>What happens at a breach (admin-set per priority, spec 6.5).</summary>
public static class BreachActions
{
    public const string NotifySupervisor = "notify_supervisor";
    public const string Escalate = "escalate";

    public static readonly string[] All = [NotifySupervisor, Escalate];
}

/// <summary>
/// One clock's state (mirrors app.work_order_clock: <see cref="CountedMinutes"/> is the time counted up to the last pause
/// or stop; <see cref="RunningSince"/> is the start or last resume, null while paused or stopped).
/// </summary>
public sealed record ResponseClockState(
    string State,
    DateTimeOffset StartedAt,
    int TargetMinutes,
    string Basis,
    decimal CountedMinutes,
    DateTimeOffset? RunningSince,
    DateTimeOffset? PausedAt,
    DateTimeOffset? StoppedAt,
    DateTimeOffset? BreachedAt);

/// <summary>
/// The response clock as pure, deterministic functions (WOM-06; WorkOrders spec 6.5 CL1 to CL5; D13; domain rule 8). The
/// target is never a literal here: it is the priority setting's response_target_minutes, snapshotted at start. The
/// counter is wall minutes by default; the business basis passes the site calendar's counter
/// (<c>BusinessClock.WorkingMinutes</c> through IBusinessClock). A breached clock keeps counting until the first In
/// progress, which freezes it (StoppedAt) without leaving the breached state.
/// </summary>
public static class ResponseClock
{
    /// <summary>CL1: create starts it when no approval applies; approve starts it when approval applies; nothing else.</summary>
    public static bool StartsOn(string transition, bool approvalApplies) => transition switch
    {
        WorkOrderTransitions.Create => !approvalApplies,
        WorkOrderTransitions.Approve => approvalApplies,
        _ => false,
    };

    /// <summary>
    /// R7a F126b: whether a transition starts the clock now. Create starts it when no approval applies (as <see cref="StartsOn"/>);
    /// approve starts it whenever the order has no clock yet, whatever the type's approval setting says now (a setting changed
    /// between create and approve never leaves an order with no clock); a clock is never started twice.
    /// </summary>
    public static bool StartsNow(string transition, bool approvalApplies, bool hasClock) => transition switch
    {
        WorkOrderTransitions.Create => !hasClock && !approvalApplies,
        WorkOrderTransitions.Approve => !hasClock,
        _ => false,
    };

    /// <summary>
    /// R7a F126a (spec 6.5 "a priority change by the planner recalculates the target from the elapsed counted time"): a running or
    /// paused clock takes the new priority's target and keeps its counted time, so the remaining time is the new target minus the
    /// elapsed time (never below 0; due at once when elapsed already reached it). A stopped or breached clock, or a new priority with
    /// no target, returns the clock unchanged.
    /// </summary>
    public static ResponseClockState Retarget(ResponseClockState c, int? newTargetMinutes)
    {
        if (newTargetMinutes is not { } target) return c;
        if (target < 1) throw new ArgumentOutOfRangeException(nameof(newTargetMinutes), newTargetMinutes, "A response target is at least one minute.");
        if (c.State is not (ResponseClockStates.Running or ResponseClockStates.Paused)) return c;
        return c with { TargetMinutes = target };
    }

    /// <summary>CL1: a running clock with the target snapshot; null when the priority has no target.</summary>
    public static ResponseClockState? Start(DateTimeOffset at, int? targetMinutes, string basis)
    {
        if (!ClockBases.All.Contains(basis, StringComparer.Ordinal)) throw new ArgumentException($"Unknown clock basis '{basis}'.", nameof(basis));
        if (targetMinutes is not { } target) return null;
        if (target < 1) throw new ArgumentOutOfRangeException(nameof(targetMinutes), targetMinutes, "A response target is at least one minute.");
        return new ResponseClockState(ResponseClockStates.Running, at, target, basis, 0m, at, null, null, null);
    }

    /// <summary>CL2 running -> paused (counts the running span); any other state is returned unchanged.</summary>
    public static ResponseClockState Pause(ResponseClockState c, DateTimeOffset at, Func<DateTimeOffset, DateTimeOffset, decimal>? count = null)
    {
        if (c.State != ResponseClockStates.Running) return c;
        return c with
        {
            State = ResponseClockStates.Paused, CountedMinutes = c.CountedMinutes + Span(c.RunningSince, at, count), RunningSince = null, PausedAt = at,
        };
    }

    /// <summary>CL3 paused -> running (the remaining time is kept); any other state is returned unchanged.</summary>
    public static ResponseClockState Resume(ResponseClockState c, DateTimeOffset at)
    {
        if (c.State != ResponseClockStates.Paused) return c;
        return c with { State = ResponseClockStates.Running, RunningSince = at, PausedAt = null };
    }

    /// <summary>
    /// CL4 running or paused -> stopped; stopped is returned unchanged. A breached clock is frozen at the first In progress
    /// (StoppedAt set, counted time kept) and stays breached.
    /// </summary>
    public static ResponseClockState Stop(ResponseClockState c, DateTimeOffset at, Func<DateTimeOffset, DateTimeOffset, decimal>? count = null)
    {
        switch (c.State)
        {
            case ResponseClockStates.Running:
                return c with { State = ResponseClockStates.Stopped, CountedMinutes = c.CountedMinutes + Span(c.RunningSince, at, count), RunningSince = null, StoppedAt = at };
            case ResponseClockStates.Paused:
                return c with { State = ResponseClockStates.Stopped, RunningSince = null, StoppedAt = at };
            case ResponseClockStates.Breached when c.StoppedAt is null:
                return c with { CountedMinutes = c.CountedMinutes + Span(c.RunningSince, at, count), RunningSince = null, StoppedAt = at };
            default:
                return c;
        }
    }

    /// <summary>Counted minutes at <paramref name="now"/> (frozen while paused or stopped). A null counter means wall minutes.</summary>
    public static decimal ElapsedMinutes(ResponseClockState c, DateTimeOffset now, Func<DateTimeOffset, DateTimeOffset, decimal>? count = null) =>
        c.CountedMinutes + (c.StoppedAt is null ? Span(c.RunningSince, now, count) : 0m);

    /// <summary>Target minus elapsed, never below zero.</summary>
    public static decimal RemainingMinutes(ResponseClockState c, DateTimeOffset now, Func<DateTimeOffset, DateTimeOffset, decimal>? count = null) =>
        Math.Max(0m, c.TargetMinutes - ElapsedMinutes(c, now, count));

    /// <summary>CL5 guard: running, never breached, elapsed at or past the target.</summary>
    [RuleGoverned]
    public static bool IsDue(ResponseClockState c, DateTimeOffset now, Func<DateTimeOffset, DateTimeOffset, decimal>? count = null) =>
        c.State == ResponseClockStates.Running && c.BreachedAt is null && ElapsedMinutes(c, now, count) >= c.TargetMinutes;

    /// <summary>CL5: running -> breached (BreachedAt = at); any other state, including breached, is returned unchanged.</summary>
    public static ResponseClockState Breach(ResponseClockState c, DateTimeOffset at) =>
        c.State == ResponseClockStates.Running ? c with { State = ResponseClockStates.Breached, BreachedAt = at } : c;

    /// <summary>Wall minutes between two instants (fractional; 0 when to &lt;= from).</summary>
    public static decimal WallMinutes(DateTimeOffset from, DateTimeOffset to) => to <= from ? 0m : (decimal)(to - from).Ticks / TimeSpan.TicksPerMinute;

    private static decimal Span(DateTimeOffset? from, DateTimeOffset to, Func<DateTimeOffset, DateTimeOffset, decimal>? count)
    {
        if (from is not { } f || to <= f) return 0m;
        return Math.Max(0m, (count ?? WallMinutes)(f, to));
    }
}
