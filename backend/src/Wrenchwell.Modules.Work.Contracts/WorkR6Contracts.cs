namespace Wrenchwell.Modules.Work.Contracts;

// ---------- Run 9 R6 (PEN-43 to PEN-45, PEN-47, AM-24; D18, D28 to D30; forks K709 to K716; M100) ----------

/// <summary>The R6 audit events of checklists, readings and timed entries (three segments; docs/audit/event-catalog.md).</summary>
public static class WorkR6Events
{
    public const string AttachedByFlag = "workorders.checklist.attached_by_flag";
    public const string LimitSetCreated = "checklists.limitset.created";
    public const string LimitSetUpdated = "checklists.limitset.updated";
    public const string LimitSetRetired = "checklists.limitset.retired";
    public const string RangeActioned = "workorders.step.range_actioned";
    public const string InstrumentNamed = "workorders.reading.instrument_named";
    public const string PlanStarted = "records.timedentryplan.started";
    public const string EntryRecorded = "records.timedentry.recorded";
    public const string EntryAddended = "records.timedentry.addended";
    public const string EntryMissed = "records.timedentry.missed";
    public const string PlanEnded = "records.timedentryplan.ended";
}

/// <summary>Entity types of the R6 work audit events.</summary>
public static class WorkR6EntityTypes
{
    public const string LimitSet = "checklist_limit_set";
    public const string TimedEntryPlan = "timed_entry_plan";
    public const string TimedEntry = "record_timed_entry";
}

/// <summary>The R6 refusal codes and texts (R6Support T4 to T6, T8).</summary>
public static class WorkR6Codes
{
    public const string FlagDefinitionNotFound = "flag_definition_not_found";
    public const string FlagDefinitionNotFoundText = "That asset flag does not exist.";
    public const string LimitRangeInvalid = "limit_range_invalid";
    public const string LimitUnitMismatch = "limit_unit_mismatch";
    public const string LimitSetNotFound = "limit_set_not_found";
    public const string LimitRangeText = "Give a minimum, a maximum, or both; the minimum cannot be above the maximum.";
    public const string LimitUnitText = "The unit does not match the step's unit.";
    public const string LimitChangeNote = "A change applies to work orders created after the change.";

    /// <summary>Run 9 R6-FIX (R6-5, F5): a timed entry's occurredAt ahead of the server clock (beyond a small skew) or before its plan started.</summary>
    public const string OccurredOutOfRange = "timed_entry_time_invalid";
    public const string OccurredFutureText = "The time cannot be in the future.";
    public const string OccurredBeforeStartText = "The time cannot be before the plan started.";

    /// <summary>Run 9 R6-FIX (R6-1, F1): an update cannot take effect after today (the live set would retire before its replacement applies).</summary>
    public const string LimitEffectiveFuture = "limit_effective_future";
    public const string LimitEffectiveFutureText = "An update applies from today or an earlier date. To change the limits later, update the set on that date.";
    public const string NotAnInstrument = "not_a_measuring_instrument";
    public const string InstrumentReasonRequired = "instrument_reason_required";
    public const string NotAReading = "step_not_a_reading";
    public const string NotAnInstrumentText = "This asset is not marked as a measuring instrument.";
    public const string InstrumentReasonText = "This instrument is overdue for calibration or out of service. Give a reason to use it.";
    public const string NotAReadingText = "Only reading steps can name an instrument.";
    public const string RangeTooLong = "range_too_long";
    public const string RangeInvalid = "range_invalid";
    public const string ClosedStepText = "This work order is closed; its steps do not change. Record an addendum with a reason to correct it.";
    public const string PlanRunning = "timed_plan_running";
    public const string SlotTaken = "timed_entry_slot_taken";
    public const string ClosedAddendumOnly = "record_closed_addendum_only";
    public const string AddendumReasonRequired = "addendum_reason_required";
    public const string OpenNoAddendum = "record_open_no_addendum";
    public const string PlanNotFound = "timed_plan_not_found";
    public const string PlanNotRunning = "timed_plan_not_running";
    public const string NoOpenSlot = "timed_entry_no_open_slot";
    public const string ClosedText = "This record is closed. Add an addendum with a reason.";
    public const string AddendumReasonText = "Give a reason of at least 3 characters.";
    public const string OpenNoAddendumText = "This record is still open: record the entry instead of an addendum.";
    public const string PlanRunningText = "A plan with this key is already running on this record. End it first.";
    public const string SlotTakenText = "This slot already has an entry.";
}

/// <summary>The notices of the R6 work features.</summary>
public static class WorkR6NoticeTypes
{
    public const string TimedEntryMissed = "timed_entry_missed";
}

/// <summary>The parent kinds of a timed entry plan (T8).</summary>
public static class TimedEntryParents
{
    public const string WorkOrder = "work_order";
    public const string PackRecord = "pack_record";
    public static readonly string[] All = [WorkOrder, PackRecord];
}

// ---------- limit sets (T5) ----------

public sealed record SaveLimitSet(string? SourceKind, Guid? AssetClassId, string? PackCode, string? LimitKey, decimal? MinValue, decimal? MaxValue, Guid? UnitValueId,
    DateOnly? EffectiveFrom, string? Citation);

public sealed record UpdateLimitSet(decimal? MinValue, decimal? MaxValue, Guid? UnitValueId, DateOnly? EffectiveFrom, string? Citation, int? RowVersion);

public sealed record RetireLimitSet(string? Reason);

public sealed record LimitSetView(Guid Id, string SourceKind, Guid? AssetClassId, string? AssetClassName, string? PackCode, string LimitKey, decimal? MinValue, decimal? MaxValue,
    Guid? UnitValueId, string? UnitLabel, DateOnly EffectiveFrom, DateTimeOffset? RetiredAt, string? Citation, Guid? ReplacesId, int RowVersion);

public sealed record LimitSetList(IReadOnlyList<LimitSetView> Items, string Note);

// ---------- instruments (T6) ----------

public sealed record InstrumentReadingView(Guid ReadingId, string Source, Guid WorkOrderId, string WorkOrderNumber, string StepName, string? Value, string? Unit,
    string OccurredAtLocal, bool? InTolerance, string? PerformerName, string? InstrumentReason, bool Amended);

public sealed record InstrumentReadingList(Guid InstrumentAssetId, IReadOnlyList<InstrumentReadingView> Items, int Page, bool HasMore);

// ---------- timed entries (T8) ----------

public sealed record StartTimedPlan(string? PlanKey, DateTimeOffset? StartedAt, int? IntervalMinutes, int? SlotCount, int? GraceMinutes, Guid? RemindUserId);

/// <remarks>Run 13b R2 (HCF-23, M259, additive): Area, the part of the building the entry covers (at most 120 characters).</remarks>
public sealed record RecordTimedEntryRequest(int? SlotNo, DateTimeOffset? OccurredAt, string? Note, string? Area = null);

public sealed record AddTimedAddendum(int? SlotNo, DateTimeOffset? OccurredAt, string? Note, string? Reason);

public sealed record EndTimedPlan(string? Reason);

public sealed record TimedSlotView(int SlotNo, DateTimeOffset DueAt, string DueLocal, string Status);

public sealed record TimedEntryView(Guid Id, Guid PlanId, int? SlotNo, DateTimeOffset? DueAt, DateTimeOffset OccurredAt, DateTimeOffset RecordedAt, string Timeliness,
    bool IsAddendum, string? AddendumReason, string? Note, Guid RecordedBy, string? RecordedByName);

public sealed record TimedPlanView(Guid Id, string ParentKind, Guid ParentId, string PlanKey, string State, DateTimeOffset StartedAt, int IntervalMinutes, int SlotCount,
    int GraceMinutes, Guid? RemindUserId, DateTimeOffset? EndedAt, string? EndReason, IReadOnlyList<TimedSlotView> Slots, IReadOnlyList<TimedEntryView> Entries, int RowVersion);

public sealed record TimedEntriesView(string ParentKind, Guid ParentId, bool ParentClosed, IReadOnlyList<TimedPlanView> Plans);

/// <summary>
/// Run 13b R2 (HCF-23, HR11; F1511): the timed entry plans of a record as a port for a pack module's facade (the fire watch log): the same
/// service, rules, audit and site checks as the R6 routes (TimedEntryService); a module never forks the plan logic.
/// </summary>
public interface ITimedEntryPlans
{
    Task<TimedEntriesView> EntriesAsync(string kind, Guid parentId, CancellationToken ct = default);

    Task<TimedPlanView> StartAsync(string kind, Guid parentId, StartTimedPlan req, CancellationToken ct = default);

    Task<TimedPlanView> EndAsync(string kind, Guid parentId, Guid planId, EndTimedPlan req, CancellationToken ct = default);

    Task<TimedEntryView> RecordAsync(string kind, Guid parentId, Guid planId, RecordTimedEntryRequest req, CancellationToken ct = default);

    Task<TimedEntryView> AddendumAsync(string kind, Guid parentId, Guid planId, AddTimedAddendum req, CancellationToken ct = default);

    /// <summary>
    /// Run 13b R2 (HCF-23-AC2, additive): the addendum of an entry while the parent is still open, for a parent whose record layout declares
    /// addenda_while_open (the caller reads its own layout; the port never decides it). Every other rule of <see cref="AddendumAsync"/> holds.
    /// </summary>
    Task<TimedEntryView> AddendumWhileOpenAsync(string kind, Guid parentId, Guid planId, AddTimedAddendum req, CancellationToken ct = default);
}

/// <summary>Run 13b R2: the bounds of a timed entry plan (M100 CHECKs: interval 1 to 1440 minutes, 1 to 500 slots), shared with a pack facade.</summary>
public static class TimedEntryPlanLimits
{
    public const int IntervalMin = 1;
    public const int IntervalMax = 1440;
    public const int SlotsMax = 500;
}
