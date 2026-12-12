using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Wrenchwell.Modules.Scheduling.Contracts;

// Run 4 R6a (Functional Spec Planning v1 sections 4.1-4.3, 6, 7.4-7.7, 7.11, 8, 10, 11; forks K100-K110): the schedule command, its preview
// and history, the board read model, availability and capacity, the frozen week and break-ins. Area scheduling, site-scoped (404 outside).

/// <summary>Codes of the planning answers (K102-K105).</summary>
public static class PlanningCodes
{
    public const string NotSchedulable = "wo_not_schedulable";
    public const string HardMaxBlocked = "schedule_hard_max_blocked";
    public const string ConfirmRequired = "schedule_confirm_required";
    public const string RowVersionStale = "row_version_stale";
    public const string AvailabilityOverlap = "availability_overlap";
    public const string AvailabilityRemoved = "availability_removed";
    public const string FreezeNoRule = "freeze_no_rule";
    public const string FreezeInvalidTransition = "freeze_invalid_transition";
    public const string FreezeWeekStarted = "freeze_week_started";
}

/// <summary>Audit entity types of the planning aggregates (spec 10; the audit screen's entity filter gains the same three).</summary>
public static class PlanningEntityTypes
{
    public const string ScheduleChange = "schedulechange";
    public const string ScheduleFreeze = "schedulefreeze";
    public const string Availability = "availability";
}

/// <summary>Rule data of planning (spec 5, K100; values "orchestrator default 2026-11-06, to confirm" in system-seed.json).</summary>
public static class PlanningRuleKeys
{
    public const string Board = "scheduling.board";
    public const string DefaultBlockHoursNoEstimate = "default_block_hours_no_estimate";
    public const string MaxRows = "max_rows";
    public const string WeekStartDay = "week_start_day";
    public const string Freeze = "scheduling.freeze";
    public const string FreezeWeekday = "freeze_weekday";
    public const string FreezeLocalTime = "freeze_local_time";
    public const string FreezeLeadWeeks = "freeze_lead_weeks";
    public const string BreakInReasonRequired = "breakin_reason_required";
    public const string Capacity = "scheduling.capacity";
    public const string WarnThresholdPercent = "warn_threshold_percent";
    public const string UnestimatedCountsAsHours = "unestimated_counts_as_hours";
    public const string Reschedule = "scheduling.reschedule";
    public const string HardMaxModeDefault = "hard_max_mode_default";

    // R6b (K119): scheduling.board v2 and scheduling.capacity v2 keys, and the new sets
    public const string DefaultDropLocalTime = "default_drop_local_time";
    public const string MultiDaySpread = "multi_day_spread";
    public const string SpreadEvenWorkingDays = "even_working_days";
    public const string Backlog = "scheduling.backlog";
    public const string AgingBucketsDays = "aging_buckets_days";
    public const string RegulatedPinDaysBeforeMax = "regulated_pin_days_before_max";
    public const string MyDay = "scheduling.myday";
    public const string LookaheadDaysPm = "lookahead_days_pm";
    public const string OverdueLookbackDays = "overdue_lookback_days";
    public const string Export = "scheduling.export";
    public const string CsvMaxRows = "csv_max_rows";
    public const string CsvStreamOverRows = "csv_stream_over_rows";
    public const string Digest = "scheduling.digest";
    public const string DigestSendLocalTime = "digest_send_local_time";
    public const string DigestMaxItems = "digest_max_items";
    public const string Readiness = "scheduling.readiness";
    public const string ReadinessComponents = "components";
}

/// <summary>Notification types of planning (spec 11; rows of system-seed.json).</summary>
public static class PlanningNotices
{
    public const string Changed = "schedule_changed";
    public const string BreakIn = "schedule_break_in";
    public const string LeaveOverlap = "schedule_leave_overlap";
    public const string DigestPlanner = "schedule_digest_planner";
    public const string DigestTechnician = "schedule_digest_technician";
    public const string NotReady = "schedule_not_ready"; // R6b (K119): seeded; the not-ready line rides the planner digest (K124)
}

/// <summary>R6b readiness words (K121, spec 7.8).</summary>
public static class ReadinessValues
{
    public const string Ready = "ready";
    public const string NotReady = "not_ready";
    public const string Unknown = "unknown";
    public const string Ok = "ok";
    public const string NotOk = "not_ok";
    public const string NotApplicable = "not_applicable";
    public const string Asset = "asset";
    public const string Qualification = "qualification";
    public const string Permit = "permit";
    public const string Checklist = "checklist";
    public const string Access = "access";
    public const string Parts = "parts";
    public const string PartsNotChecked = "Parts not checked";

    /// <summary>The preview guard of a missing or lapsed required qualification (K125; warning only, never blocking, not stored in schedule_change.guards).</summary>
    public const string GuardQualificationWarned = "qualification_warned";
}

/// <summary>The person preference keys planning writes (M054 widened the pref_key CHECK; K120, K122, K128).</summary>
public static class PlanningPreferenceKeys
{
    public const string BacklogViews = "scheduling.backlog.views";
    public const string MyDayOrder = "scheduling.myday.order";
}

// ---------------------------------------------------------------------------------------------------- schedule command (K102)

/// <summary>
/// POST /scheduling/work-orders/{id}/schedule. <see cref="ClientOperationId"/> (UUIDv7) makes the command idempotent (same id and payload
/// answers the original result); <see cref="Confirm"/> lists the guard names the person confirmed; <see cref="ReasonCode"/> is a code of the
/// config list Reschedule reason. <see cref="MoveKind"/> drag | dialog | bulk for a person (default dialog); rule | import | system for
/// a non-person actor (SC10).
/// </summary>
public sealed record ScheduleCommand(
    Guid? ClientOperationId, Guid? AssigneeUserId, Guid? AssigneeTeamId, DateTimeOffset? Start, decimal? DurationHours, string? ReasonCode, string? ReasonText,
    IReadOnlyList<string>? Confirm, bool? NotifyAssignee, int? RowVersion, string? MoveKind);

/// <summary>POST /scheduling/work-orders/{id}/unschedule (the order goes back to the tray; Run 3 WO8).</summary>
public sealed record UnscheduleCommand(Guid? ClientOperationId, string? ReasonCode, string? ReasonText, int? RowVersion);

/// <summary>A refusal that is RECORDED (SC1, SC2: a refused schedule_change row and its audit commit with the answer).</summary>
public sealed record ScheduleRefusal(int Status, string Code, string Message, IReadOnlyDictionary<string, object?>? Extensions);

/// <summary>The result of a schedule or unschedule command (moved, or refused with <see cref="Refusal"/>).</summary>
public sealed record ScheduleResult(
    Guid WorkOrderId, Guid? ScheduleChangeId, string Outcome, DateTimeOffset? Start, DateTimeOffset? End, Guid? AssigneeUserId, Guid? AssigneeTeamId,
    IReadOnlyList<string> Guards, bool BreakIn, bool Override, bool LaterThanOriginal, string SiteTzId, int RowVersion, string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ScheduleRefusal? Refusal = null);

/// <summary>One live guard of the preview (K108): blocking (SC1, SC2), needs a confirm (SC3, SC4, SC6), needs a reason (SC3, SC4, SC7).</summary>
public sealed record PreviewGuard(string Name, bool Blocking, bool RequiresConfirm, bool RequiresReason, string Message);

public sealed record PreviewHardMax(DateOnly LocalDate, string Mode, string PmName, string PmNumber, string? Citation, string SiteTzId);

public sealed record PreviewFreeze(string State, DateOnly WeekStart);

public sealed record PreviewCapacity(decimal ScheduledHours, decimal AvailableHours, bool CapacityNotSet, int Unestimated);

public sealed record PreviewLeave(string PersonName, DateOnly LocalDate, string? LeaveType);

/// <summary>R6b (K125, K127): the qualification warning of the previewed person (warning only); <see cref="Missing"/> names the types.</summary>
public sealed record PreviewQualification(bool Warned, IReadOnlyList<string> Missing, IReadOnlyList<string> Messages);

/// <summary>
/// GET /scheduling/work-orders/{id}/schedule-preview: the guards of a move, nothing written (K102, K108). R6b: <see cref="Readiness"/> is the
/// evaluated overall readiness for the previewed start (K121) with its components in <see cref="ReadinessDetail"/>; <see cref="Qualification"/>
/// and <see cref="QualificationWarnings"/> carry the qualification_warned guard's types (K125); a crew preview (team=) answers the crew's
/// capacity (sum of the members, K125).
/// </summary>
public sealed record SchedulePreview(
    Guid WorkOrderId, string SiteTzId, DateTimeOffset Start, DateTimeOffset End, IReadOnlyList<PreviewGuard> Guards, bool LaterThanOriginal, DateTimeOffset? OriginalStart,
    PreviewHardMax? HardMax, PreviewFreeze? Freeze, PreviewCapacity? Capacity, PreviewLeave? Leave, string Readiness, bool Blocked,
    ReadinessView? ReadinessDetail = null, PreviewQualification? Qualification = null, IReadOnlyList<string>? QualificationWarnings = null);

/// <summary>One schedule_change row of an order (K108 history panel). ActorKind is "user" for a person (the audit vocabulary), else system | rule | import.</summary>
public sealed record ScheduleHistoryItem(
    Guid Id, string Outcome, bool Unschedule, DateTimeOffset? FromStart, DateTimeOffset? ToStart, DateTimeOffset? FromEnd, DateTimeOffset? ToEnd,
    Guid? FromAssigneeUserId, string? FromAssigneeName, Guid? ToAssigneeUserId, string? ToAssigneeName, Guid? FromAssigneeTeamId, Guid? ToAssigneeTeamId,
    string? ReasonCode, string? ReasonText, Guid? ActorId, string? ActorName, string ActorKind, string MoveKind, IReadOnlyList<string> Guards, string GuardResult,
    bool LaterThanOriginal, bool BreakIn, bool Override, DateOnly? HardMaxLocal, string SiteTzId, DateTimeOffset CreatedAt);

// ---------------------------------------------------------------------------------------------------- board (K103)

/// <summary>One capacity cell of a row, aligned with the board's columns (K108): hours of the column.</summary>
public sealed record BoardCapacity(string Column, decimal AvailableHours, decimal ScheduledHours, int Unestimated, bool CapacityNotSet);

/// <summary>A board row: a person (key = user id), a crew (team id) or a location (location id).</summary>
public sealed record BoardRow(string Key, string Label, string Kind, IReadOnlyList<BoardCapacity> Capacity, IReadOnlyList<string> Qualifications);

/// <summary>A card of the grid or of the unscheduled tray (K103, K108). Priority is the display label; LeaveOverlap flags leave over the booked job (K104).</summary>
public sealed record BoardCard(
    Guid WorkOrderId, string Number, string Title, string? Priority, string? PriorityLabel, bool Safety, string Readiness, bool BreakIn, DateOnly? HardMaxLocalDate,
    string? HardMaxSource, bool NoEstimate, DateTimeOffset? Start, DateTimeOffset? End, string? RowKey, bool Draggable, int RowVersion, string Status,
    decimal? EstimatedHours, bool LeaveOverlap, bool Frozen);

/// <summary>R6b (K126, K128 (3)): capacity of one craft (a qualification type), each person counted once under the primary craft.</summary>
public sealed record BoardCraftCapacity(string Craft, Guid? QualificationTypeId, int People, IReadOnlyList<BoardCapacity> Capacity);

/// <summary>
/// GET /scheduling/board: columns are local hours (day) or local dates (week, month) of the site zone. R6b: card readiness is the evaluated
/// overall readiness (K121); <see cref="DefaultDropLocalTime"/> is rule data scheduling.board default_drop_local_time (K125);
/// <see cref="CapacityByCraft"/> is the people rows' capacity by primary craft (K126).
/// </summary>
public sealed record BoardView(
    Guid SiteId, string SiteTzId, string View, DateOnly Date, string RowMode, IReadOnlyList<string> Columns, IReadOnlyList<BoardRow> Rows, IReadOnlyList<BoardCard> Cards,
    IReadOnlyList<BoardCard> Tray, int MaxRows, bool RowsCapped, string DefaultDropLocalTime = "", IReadOnlyList<BoardCraftCapacity>? CapacityByCraft = null);

// ---------------------------------------------------------------------------------------------------- availability (K104)

/// <summary>
/// POST /scheduling/availability and PUT /scheduling/availability/{id}. Kind working_hours: <see cref="EffectiveFrom"/>, <see cref="EffectiveTo"/>
/// (null = open) and <see cref="WeeklyPattern"/> ({ monday: [{ start, end }], ... }, HH:mm site-local). Kind leave: <see cref="LeaveType"/> (a code of
/// config list Leave type), <see cref="StartsLocal"/> / <see cref="EndsLocal"/> (local date-times, no zone). <see cref="ReasonText"/> is private.
/// </summary>
public sealed record SaveAvailability(
    Guid? UserId, string? Kind, Guid? SiteId, DateOnly? EffectiveFrom, DateOnly? EffectiveTo, JsonObject? WeeklyPattern, string? LeaveType, string? StartsLocal,
    string? EndsLocal, string? ReasonText, int? RowVersion);

public sealed record RemoveAvailability(string? Reason);

/// <summary>An availability entry (spec 4.3). <see cref="ReasonText"/> is only ever answered to a scheduling.availability holder (R-P5).</summary>
public sealed record AvailabilityEntry(
    Guid Id, Guid UserId, string? UserName, string Kind, Guid? SiteId, DateOnly? EffectiveFrom, DateOnly? EffectiveTo, JsonObject? WeeklyPattern, string? LeaveType,
    DateTime? StartsLocal, DateTime? EndsLocal, string? ReasonText, string State, string? RemovedReason, DateTimeOffset? RemovedAt, int RowVersion, DateTimeOffset CreatedAt);

// ---------------------------------------------------------------------------------------------------- freeze (K105)

public sealed record FreezeRuleView(bool Enabled, string FreezeWeekday, string FreezeLocalTime, int LeadWeeks, string WeekStartDay, DateOnly EffectiveFrom);

public sealed record FreezeWeekView(
    Guid Id, DateOnly WeekStart, string State, DateTimeOffset FreezeAt, DateTimeOffset? FrozenAt, string? FrozenByKind, string? FrozenByName, DateTimeOffset? ThawedAt,
    string? ThawReason, int SnapshotCount, int BreakInCount, int RowVersion, string SiteTzId);

public sealed record BreakInView(Guid WorkOrderId, string WorkOrderNumber, string Title, DateOnly WeekStart, DateTimeOffset At, string? ReasonCode, string? ReasonText,
    string? ActorName, bool Reactive);

/// <summary>GET /scheduling/freeze?siteId=: the site's rule (null = no freeze configured), the next freeze moment, the weeks and the break-ins.</summary>
public sealed record FreezeView(Guid SiteId, string SiteTzId, FreezeRuleView? Rule, DateTimeOffset? NextFreezeAt, IReadOnlyList<FreezeWeekView> Weeks, IReadOnlyList<BreakInView> BreakIns);

public sealed record FreezeNowRequest(Guid? ClientOperationId);

public sealed record ThawRequest(string? Reason, int? RowVersion, Guid? ClientOperationId);

// ---------------------------------------------------------------------------------------------------- R6b readiness (K121, spec 7.8)

/// <summary>One readiness component: key asset | qualification | permit | checklist | access | parts; state ok | not_ok | unknown | not_applicable.</summary>
public sealed record ReadinessComponent(string Key, string State, string Reason);

/// <summary>
/// GET /scheduling/work-orders/{id}/readiness: the one evaluator's answer. <see cref="Overall"/> ready | not_ready | unknown: ready when every
/// component is ok or not applicable, or when forced (<see cref="Forced"/>) and the permit component is not not_ok (a not_ok permit is never
/// overridden, K121); parts is unknown until Run 5, so an unforced order is never ready. <see cref="Reasons"/> are the reasons of the
/// components that are not ok (and the force reason when forced).
/// </summary>
public sealed record ReadinessView(
    Guid WorkOrderId, string Overall, bool Forced, string? ForcedReason, DateTimeOffset? ForcedAt, string? ForcedByName, IReadOnlyList<ReadinessComponent> Components,
    IReadOnlyList<string> Reasons, DateOnly? EvaluatedFor, string SiteTzId, int RowVersion);

/// <summary>POST /scheduling/work-orders/{id}/readiness/force (scheduling.edit): the reason is required (1 to 500 characters).</summary>
public sealed record ForceReadyRequest(string? Reason);

// ---------------------------------------------------------------------------------------------------- R6b backlog (K120, spec 7.3)

/// <summary>The readiness of a backlog row: overall and the reasons (K120).</summary>
public sealed record BacklogReadiness(string Overall, bool Forced, IReadOnlyList<string> Reasons);

/// <summary>The hard-maximum chip of a backlog row (K127): the PM's latest allowed date (site-local) and the PM.</summary>
public sealed record BacklogHardMax(DateOnly LocalDate, string PmNumber, string PmName, bool Pinned, string SiteTzId);

/// <summary>One backlog row (K120, K127): type and priority are display labels; agingBucket is the rule bucket's label ("8-14 days", interim v1).</summary>
public sealed record BacklogItem(
    Guid WorkOrderId, string Number, string Title, string? AssetLabel, string? LocationName, string? Type, string? TypeLabel, string? Priority, string? PriorityLabel,
    DateOnly? DueLocalDate, string SiteTzId, DateOnly? PlannedLocalDate, int AgeDays, string AgingBucket, BacklogReadiness Readiness, BacklogHardMax? HardMaxWarning,
    DateOnly? HardMaxLocalDate, bool Pinned, string? AssigneeName, Guid? AssigneeUserId, string Status, string Source, bool Regulated, decimal? EstimatedHours, int RowVersion);

public sealed record BacklogCounts(int Ready, int Planned, int OnHold);

/// <summary>GET /scheduling/backlog: one server page of a tab, the tab's total and the three tab counts (all under the caller's site scope).</summary>
public sealed record BacklogPage(IReadOnlyList<BacklogItem> Items, int Total, int Page, int PageSize, BacklogCounts Counts, string Tab, string FormulaLabel);

/// <summary>The filters of the backlog and of the print CSV (K120, K123).</summary>
public sealed record BacklogQuery(
    string? Tab, Guid? Site, Guid? Type, Guid? Priority, Guid? Assignee, Guid? Team, Guid? AssetClass, string? Source, bool? Regulated, bool? Ready, int? Page, int? PageSize,
    string? Sort);

// ---------------------------------------------------------------------------------------------------- R6b My day (K122, spec 7.9)

public sealed record MyDayItem(
    Guid WorkOrderId, Guid Id, string Number, string Title, string? AssetTag, string? AssetName, string? LocationName, string? Building, string? Floor,
    DateTimeOffset? ScheduledStart, DateTimeOffset? ScheduledEnd, string SiteTzId, DateOnly? DueLocalDate, string? PriorityLabel, bool Safety, string Status, string StatusLabel,
    bool OnHold, bool Overdue, string Source, string? PmScheduleNumber, int RowVersion);

public sealed record MyDayGone(Guid WorkOrderId, string Number, string Title);

/// <summary>GET /scheduling/my-day: the caller's orders of the site-local day (order time | location, remembered), and the ones reassigned away today.</summary>
public sealed record MyDayView(string SiteTzId, DateOnly LocalDate, string Order, IReadOnlyList<MyDayItem> Items, IReadOnlyList<MyDayGone> ReassignedAway);

// ---------------------------------------------------------------------------------------------------- R6b print CSV (K123, spec 7.10)

/// <summary>The schedule CSV: the file, its rows, the visible total and whether csv_max_rows capped it (the notice header).</summary>
public sealed record SchedulePrintFile(Wrenchwell.SharedKernel.CsvStream File, int Rows, int Total, bool Capped, int MaxRows);

// ---------------------------------------------------------------------------------------------------- R6b crafts (K126, K127, K128 (2))

/// <summary>One craft of a person: an existing qualification (ruling R-P4); retired = its qualification type is no longer active.</summary>
public sealed record PersonCraft(
    Guid QualificationId, Guid QualificationTypeId, string TypeName, string Name, bool Primary, bool IsPrimary, bool Retired, string Status, DateOnly? ExpiresOn);

/// <summary>GET/PUT /scheduling/availability/people/{userId}/crafts.</summary>
public sealed record PersonCrafts(Guid UserId, string? Name, IReadOnlyList<PersonCraft> Items);

/// <summary>PUT body: the qualification to mark as the person's primary craft (null clears it).</summary>
public sealed record SetPrimaryCraft(Guid? PrimaryQualificationId);

public sealed record CraftPerson(Guid UserId, string Name, string UserName, IReadOnlyList<PersonCraft> Crafts);

public sealed record CraftCapacityLine(string Craft, Guid? QualificationTypeId, int People, decimal Hours, decimal AvailableHours, decimal ScheduledHours);

/// <summary>GET /scheduling/availability/crafts?from=, to=, siteId=: every person's crafts (primary marked) and the capacity by craft of the span.</summary>
public sealed record CraftsView(Guid SiteId, string SiteTzId, DateOnly From, DateOnly To, IReadOnlyList<CraftPerson> People, IReadOnlyList<CraftCapacityLine> CapacityByCraft);

/// <summary>The planning routes' service (Modules.Scheduling implements it).</summary>
public interface IPlanningService
{
    Task<ScheduleResult> ScheduleAsync(Guid workOrderId, ScheduleCommand command, CancellationToken ct = default);

    Task<ScheduleResult> UnscheduleAsync(Guid workOrderId, UnscheduleCommand command, CancellationToken ct = default);

    Task<SchedulePreview> PreviewAsync(Guid workOrderId, DateTimeOffset? start, Guid? assignee, decimal? duration, CancellationToken ct = default);

    /// <summary>R6b (K125): the preview of a crew order (<paramref name="team"/>: the crew's capacity is the sum of its members).</summary>
    Task<SchedulePreview> PreviewAsync(Guid workOrderId, DateTimeOffset? start, Guid? assignee, decimal? duration, Guid? team, CancellationToken ct = default);

    Task<IReadOnlyList<ScheduleHistoryItem>> HistoryAsync(Guid workOrderId, CancellationToken ct = default);

    Task<BoardView> BoardAsync(string? view, DateOnly? date, string? rows, Guid? siteId, CancellationToken ct = default);

    Task<IReadOnlyList<AvailabilityEntry>> AvailabilityAsync(Guid? userId, DateOnly? from, DateOnly? to, bool includeRemoved, CancellationToken ct = default);

    Task<AvailabilityEntry> AddAvailabilityAsync(SaveAvailability request, CancellationToken ct = default);

    Task<AvailabilityEntry> EditAvailabilityAsync(Guid id, SaveAvailability request, CancellationToken ct = default);

    Task<AvailabilityEntry> RemoveAvailabilityAsync(Guid id, RemoveAvailability request, CancellationToken ct = default);

    Task<FreezeView> FreezeAsync(Guid? siteId, CancellationToken ct = default);

    Task<FreezeView> FreezeNowAsync(Guid siteId, DateOnly weekStart, FreezeNowRequest request, CancellationToken ct = default);

    Task<FreezeView> ThawAsync(Guid siteId, DateOnly weekStart, ThawRequest request, CancellationToken ct = default);

    Task<PmCsvFile> BreakInsCsvAsync(Guid? siteId, CancellationToken ct = default);

    /// <summary>The freeze job (FZ1, FZ2, FZ5) for the organization in scope: creates Open weeks, freezes them at their moment, elapses ended weeks.</summary>
    Task<int> RunFreezeCycleAsync(CancellationToken ct = default);

    // ---------------------------------------------------------------- R6b (K120-K128)

    Task<ReadinessView> ReadinessAsync(Guid workOrderId, CancellationToken ct = default);

    Task<ReadinessView> ForceReadyAsync(Guid workOrderId, ForceReadyRequest request, CancellationToken ct = default);

    Task<BacklogPage> BacklogAsync(BacklogQuery query, CancellationToken ct = default);

    Task<MyDayView> MyDayAsync(string? order, CancellationToken ct = default);

    Task<MyDayItem> MyDayItemAsync(Guid workOrderId, CancellationToken ct = default);

    Task<SchedulePrintFile> PrintCsvAsync(string? view, DateOnly? date, string? rows, Guid? siteId, BacklogQuery filters, bool includeCosts, CancellationToken ct = default);

    Task<PersonCrafts> PersonCraftsAsync(Guid userId, CancellationToken ct = default);

    Task<PersonCrafts> SetPrimaryCraftAsync(Guid userId, SetPrimaryCraft request, CancellationToken ct = default);

    Task<CraftsView> CraftsAsync(Guid? siteId, DateOnly? from, DateOnly? to, CancellationToken ct = default);

    /// <summary>K124: the planner and technician digests of the organization in scope (run by the reminder job); the number of digests sent.</summary>
    Task<int> RunDigestsAsync(CancellationToken ct = default);
}
