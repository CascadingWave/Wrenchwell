using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Wrenchwell.Modules.Work.Contracts;

// ---------- time entries and corrections (Run 3 R5a: WOM-17, MOB-09; Functional Spec Work Orders v1 sections 6.4 and 11; contract F68, F74) ----------

/// <summary>
/// The time entry rules as pure functions (spec 6.4 TE1-TE5). Every threshold is passed in from rule data (the late margin of
/// workorders.timestamps, the timer limit of workorders.time); none is written here (PLT-37).
/// </summary>
public static class TimeEntryRules
{
    public const string TimerRunning = "timer_running";
    public const string NotInProgress = "wo_not_in_progress";
    public const string UseAddendum = "use_addendum";
    public const string ReasonRequired = "reason_required";
    public const string EntryRunning = "time_entry_running";
    public const string EntryNotRunning = "time_entry_not_running";

    /// <summary>The rule set of the timer limit (seeded by SystemSeeder; platform default, organization-overridable).</summary>
    public const string RuleSet = "workorders.time";

    /// <summary>Key of <see cref="RuleSet"/>: hours after which a running timer is flagged and its owner told once.</summary>
    public const string TimerMaxHoursKey = "workorders.timer_max_hours";

    /// <summary>TE1: null = the timer may start; <see cref="NotInProgress"/> unless the order is In progress; <see cref="TimerRunning"/> when the person already has one.</summary>
    public static string? StartRefusal(string orderStatus, bool personHasRunningTimer) =>
        orderStatus != WorkOrderStatuses.InProgress ? NotInProgress : personHasRunningTimer ? TimerRunning : null;

    /// <summary>TE2/TE3: a duration counts only when strictly positive.</summary>
    public static bool DurationValid(TimeSpan duration) => duration > TimeSpan.Zero;

    /// <summary>Spec 2.4: an occurred-at earlier than now by more than the margin (minutes, rule data) is a late entry.</summary>
    public static bool IsLate(DateTimeOffset occurredAt, DateTimeOffset now, decimal lateMarginMinutes) =>
        occurredAt < now.AddTicks(-(long)(lateMarginMinutes * TimeSpan.TicksPerMinute));

    /// <summary>F68: a running timer started more than <paramref name="timerMaxHours"/> ago (rule data) is over the limit.</summary>
    public static bool OverLimit(DateTimeOffset startedAt, DateTimeOffset now, decimal timerMaxHours) =>
        now - startedAt > TimeSpan.FromTicks((long)(timerMaxHours * TimeSpan.TicksPerHour));

    /// <summary>F68: the rate snapshot is the rate in force, or null when there is none ("Rate missing"); never 0.</summary>
    public static decimal? RateSnapshot(decimal? ratePerHourUsd) => ratePerHourUsd;

    /// <summary>Spec 7.5: labor cost = hours x snapshot; null when the snapshot is null ("Rate missing"), never 0.</summary>
    public static decimal? LaborCost(decimal hours, decimal? rateSnapshotUsd) => rateSnapshotUsd is { } r ? hours * r : null;

    /// <summary>TE5: null = the correction may be filed; <see cref="UseAddendum"/> on a Closed order; <see cref="ReasonRequired"/> with a blank reason.</summary>
    public static string? CorrectionRefusal(string orderStatus, string? reason) =>
        orderStatus == WorkOrderStatuses.Closed ? UseAddendum : string.IsNullOrWhiteSpace(reason) ? ReasonRequired : null;

    /// <summary>Spec 6.4: actual minus estimate; null when there is no estimate.</summary>
    public static decimal? Variance(decimal? estimateHours, decimal actualHours) => estimateHours is { } e ? actualHours - e : null;

    /// <summary>Hours of a duration in whole minutes, two decimals.</summary>
    public static decimal HoursOf(int minutes) => decimal.Round(minutes / 60m, 2, MidpointRounding.AwayFromZero);

    /// <summary>Whole minutes of a span, at least one for any positive span (the stored duration is whole minutes above zero).</summary>
    public static int MinutesOf(TimeSpan span) => Math.Max(1, (int)Math.Round(span.TotalMinutes, MidpointRounding.AwayFromZero));
}

/// <summary>POST /work-orders/{id}/time/{entryId}/stop. <see cref="EndedAt"/> null = now; earlier than the late margin needs <see cref="LateReason"/>.</summary>
public sealed record StopTimerRequest(DateTimeOffset? EndedAt, string? LateReason);

/// <summary>POST /work-orders/{id}/time/start (Run 8 MR8-10): optional body carrying the client UUIDv7 id of the timer entry.</summary>
public sealed record StartTimerRequest(Guid? Id = null);

/// <summary>POST /work-orders/{id}/time (TE3). <see cref="UserId"/> null = the caller's own time; another person's needs work_orders.edit.
/// Run 8 MR8-10 (D10): an optional client UUIDv7 <see cref="Id"/> makes the call idempotent; omitted behaves as before.</summary>
public sealed record AddTimeRequest(Guid? UserId, DateTimeOffset? OccurredAt, decimal? Hours, string? Note, string? LateReason, Guid? Id = null);

/// <summary>POST /work-orders/{id}/time/{entryId}/ask-fix (TE4): the owner's reason.</summary>
public sealed record AskFixRequest(string? Reason, string? RequestedValue = null); // R6b F107/F115: on a Closed order the request carries the value asked for

/// <summary>The values a correction may change (only those given change).</summary>
public sealed record TimeCorrectionValues(decimal? Hours, DateTimeOffset? OccurredAt, string? Note);

/// <summary>POST /work-orders/{id}/time/{entryId}/correct (TE5).</summary>
public sealed record CorrectTimeRequest(TimeCorrectionValues? NewValues, string? Reason);

/// <summary>A filed correction shown beside the original (MOB-09: both values visible).</summary>
public sealed record TimeCorrectionView(Guid Id, JsonNode? OriginalValues, JsonNode? NewValues, string Reason, Guid ActorId, string? ActorName, DateTimeOffset CreatedAt);

/// <summary>An "Ask for a fix" request of the owner (TE4).</summary>
public sealed record TimeFixRequestView(Guid Id, string Reason, Guid ActorId, string? ActorName, DateTimeOffset CreatedAt);

/// <summary>
/// One time entry. <see cref="Hours"/> is the entry as recorded (never changed after stop); <see cref="CorrectedHours"/> the value
/// after the latest correction (null when none). <see cref="DisplayState"/>: running, stopped, correction_requested, corrected.
/// The rate and cost members are omitted for a caller without work_orders.view_costs (spec 8) and when there is no rate
/// (shown "Rate missing", never 0).
/// </summary>
public sealed record TimeEntryView(
    Guid Id,
    Guid WorkOrderId,
    Guid UserId,
    string UserName,
    string EntryKind,
    string State,
    string DisplayState,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    DateTimeOffset OccurredAt,
    DateTimeOffset RecordedAt,
    decimal? Hours,
    decimal? CorrectedHours,
    bool LateEntry,
    string? LateReason,
    string? Note,
    string? CorrectedNote,
    DateTimeOffset? CorrectedOccurredAt,
    bool OverLimit,
    Guid EnteredBy,
    IReadOnlyList<TimeCorrectionView> Corrections,
    IReadOnlyList<TimeFixRequestView> FixRequests,
    int RowVersion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? RateSnapshotUsd = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? LaborCostUsd = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? RateMissing = null);

/// <summary>
/// GET /work-orders/{id}/time: the entries (corrections side by side), estimate versus actual (corrected values count; a running
/// timer does not) and the variance. The labor cost members are omitted without work_orders.view_costs.
/// </summary>
public sealed record TimeSheetView(
    Guid WorkOrderId,
    IReadOnlyList<TimeEntryView> Entries,
    decimal? EstimateHours,
    decimal ActualHours,
    decimal? VarianceHours,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? LaborCostUsd = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RateMissingCount = null);

/// <summary>
/// Run 8 R5b (MOB-10-AC4): one entry of an order as GET /work-orders/{id}/time shows it (<see cref="Entry"/>), with the display name
/// of the person who TYPED it (time_entry.entered_by), which may differ from the person the time is for. Read by the mobile feed.
/// </summary>
public sealed record TimeEntryFeedLine(TimeEntryView Entry, string EnteredByName);
