// Run 3 R5a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R5A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
//   public static class TimeEntryRules
//   {
//       public const string TimerRunning = "timer_running";
//       public const string NotInProgress = "wo_not_in_progress";
//       public const string UseAddendum = "use_addendum";
//       public const string ReasonRequired = "reason_required";
//       // TE1: null = the timer may start; NotInProgress unless the order status is in_progress; TimerRunning when the person already has one
//       public static string? StartRefusal(string orderStatus, bool personHasRunningTimer);
//       // TE2/TE3: a duration counts only when strictly positive
//       public static bool DurationValid(TimeSpan duration);
//       // late entry (spec 2 / WOM-42): occurredAt earlier than now by MORE than the margin (minutes from rule data)
//       public static bool IsLate(DateTimeOffset occurredAt, DateTimeOffset now, decimal lateMarginMinutes);
//       // F68 timer limit: a running timer started more than timerMaxHours ago (rule data workorders.time) is over the limit
//       public static bool OverLimit(DateTimeOffset startedAt, DateTimeOffset now, decimal timerMaxHours);
//       // F68: the rate snapshot is the rate in force, or null when there is none - never 0
//       public static decimal? RateSnapshot(decimal? ratePerHourUsd);
//       // spec 7.5: labor cost = hours x snapshot; null when the snapshot is null ("Rate missing"), never 0
//       public static decimal? LaborCost(decimal hours, decimal? rateSnapshotUsd);
//       // TE5: null = the correction may be filed; UseAddendum on a Closed order; ReasonRequired with a blank reason
//       public static string? CorrectionRefusal(string orderStatus, string? reason);
//       // spec 6.4: actual minus estimate; null when there is no estimate
//       public static decimal? Variance(decimal? estimateHours, decimal actualHours);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R5a: the time entry rules as pure functions (WorkOrders spec 6.4 TE1-TE5; WOM-17; MOB-09; contract F68). TimeEntryTests
/// (integration) proves the HTTP side. Thresholds are passed in (rule data), never literal in the rules.
/// </summary>
public sealed class TimeEntryRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 3, 14, 0, 0, TimeSpan.Zero);

    [Fact] // TE1: only an In progress order; one running timer per person
    public void WOM17_GivenOrderStatusAndRunningTimer_WhenStarting_ThenGuarded()
    {
        Assert.Null(TimeEntryRules.StartRefusal("in_progress", false));
        Assert.Equal(TimeEntryRules.TimerRunning, TimeEntryRules.StartRefusal("in_progress", true));
        foreach (var s in new[] { "draft", "approved", "scheduled", "on_hold", "completed", "closed", "cancelled" })
        {
            Assert.Equal(TimeEntryRules.NotInProgress, TimeEntryRules.StartRefusal(s, false));
        }
    }

    [Theory] // TE2/TE3 boundaries: zero and negative durations are invalid; one second is valid
    [InlineData(0, false)]
    [InlineData(-60, false)]
    [InlineData(1, true)]
    [InlineData(6 * 3600, true)]
    public void WOM17_GivenDuration_WhenValidated_ThenOnlyPositive(int seconds, bool valid) =>
        Assert.Equal(valid, TimeEntryRules.DurationValid(TimeSpan.FromSeconds(seconds)));

    [Fact] // late entry: exactly at the margin is not late; one second beyond is; the future is not late
    public void WOM17_GivenOccurredAt_WhenComparedToMargin_ThenLateOnlyBeyond()
    {
        Assert.False(TimeEntryRules.IsLate(Now.AddMinutes(-15), Now, 15m));
        Assert.True(TimeEntryRules.IsLate(Now.AddMinutes(-15).AddSeconds(-1), Now, 15m));
        Assert.True(TimeEntryRules.IsLate(Now.AddDays(-2), Now, 15m));
        Assert.False(TimeEntryRules.IsLate(Now.AddMinutes(5), Now, 15m));
    }

    [Fact] // WOM-17-AC4 / F68: over the limit only beyond it (the limit comes from rule data; 12 h is the platform default)
    public void WOM17_AC4_GivenRunningTimer_WhenPastLimit_ThenOverLimit()
    {
        Assert.False(TimeEntryRules.OverLimit(Now.AddHours(-12), Now, 12m));
        Assert.True(TimeEntryRules.OverLimit(Now.AddHours(-12).AddMinutes(-1), Now, 12m));
        Assert.False(TimeEntryRules.OverLimit(Now.AddHours(-3), Now, 4m));
        Assert.True(TimeEntryRules.OverLimit(Now.AddHours(-5), Now, 4m));
    }

    [Fact] // F68 / spec 7.5: no rate -> null snapshot and null cost ("Rate missing"), never 0; a rate gives hours x rate
    public void WOM17_GivenNoRate_WhenSnapshotTaken_ThenNullNeverZero()
    {
        Assert.Null(TimeEntryRules.RateSnapshot(null));
        Assert.Equal(48.5m, TimeEntryRules.RateSnapshot(48.5m));
        Assert.Null(TimeEntryRules.LaborCost(6m, null));
        Assert.Equal(291m, TimeEntryRules.LaborCost(6m, 48.5m));
        Assert.Equal(0m, TimeEntryRules.LaborCost(0m, 48.5m));
    }

    [Fact] // TE5 / MOB-09-AC3/AC4: a reason is required (blank and whitespace are no reason); a Closed order needs an addendum
    public void MOB09_GivenCorrection_WhenReasonOrStatusWrong_ThenRefused()
    {
        Assert.Null(TimeEntryRules.CorrectionRefusal("in_progress", "Travel time included"));
        Assert.Null(TimeEntryRules.CorrectionRefusal("completed", "Travel time included"));
        Assert.Equal(TimeEntryRules.ReasonRequired, TimeEntryRules.CorrectionRefusal("in_progress", null));
        Assert.Equal(TimeEntryRules.ReasonRequired, TimeEntryRules.CorrectionRefusal("in_progress", "   "));
        Assert.Equal(TimeEntryRules.UseAddendum, TimeEntryRules.CorrectionRefusal("closed", "Travel time included"));
    }

    [Fact] // WOM-17-AC2: estimate 4, actual 6 -> +2; under the estimate negative; no estimate -> null
    public void WOM17_AC2_GivenEstimateAndActual_WhenVarianceComputed_ThenActualMinusEstimate()
    {
        Assert.Equal(2m, TimeEntryRules.Variance(4m, 6m));
        Assert.Equal(-1.5m, TimeEntryRules.Variance(4m, 2.5m));
        Assert.Equal(0m, TimeEntryRules.Variance(4m, 4m));
        Assert.Null(TimeEntryRules.Variance(null, 6m));
    }
}
