using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Wrenchwell.Modules.Scheduling.Contracts;

// Run 4 R2 (PM core: PMS-01, 02, 03, 07, 09, 13, 14, 15; Functional Spec Preventive Maintenance v1 sections 4 to 7; Addendum D1, D3, D5,
// D6, D9, D10, D11, D12). Generation (PMS-10, the worker) is R3; meter and event triggers are R4. All date arithmetic is server-side
// (SiteDateMath); due dates are site-local dates.

public static class PmStates
{
    public const string Draft = "draft";
    public const string Active = "active";
    public const string Suspended = "suspended";
    public const string Retired = "retired";
    public static readonly string[] All = [Draft, Active, Suspended, Retired];

    /// <summary>The PM list screen's default selection (no state chosen): retired PMs are left out. The export uses it when no state is given.</summary>
    public static readonly string[] ListDefault = [Draft, Active, Suspended];

    /// <summary>The export's explicit "every state" filter value (state=all), retired included.</summary>
    public const string AnyState = "all";
}

public static class PmKinds
{
    public const string Maintenance = "maintenance";
    public const string InspectionPeriodic = "inspection_periodic";
    public const string InspectionPreuse = "inspection_preuse";
    public const string Route = "route";
    public static readonly string[] All = [Maintenance, InspectionPeriodic, InspectionPreuse, Route];
}

public static class PmTargetTypes
{
    public const string Asset = "asset";
    public const string AssetClass = "asset_class";
    public const string Location = "location";

    /// <summary>Run 13 R3 (FLT-20, M218): the live assets that carry a pack flag (pm_target.pack_flag_code) at the target's site.</summary>
    public const string PackFlag = "pack_flag";
    public static readonly string[] All = [Asset, AssetClass, Location, PackFlag];
}

public static class PmTriggerKinds
{
    public const string Calendar = "calendar";
    public const string Meter = "meter";
    public const string Event = "event";
    public static readonly string[] All = [Calendar, Meter, Event];
}

public static class PmIntervalUnits
{
    public const string Days = "days";
    public const string Weeks = "weeks";
    public const string Months = "months";
    public const string Years = "years";
    public static readonly string[] All = [Days, Weeks, Months, Years];
}

public static class PmCalendarModes
{
    public const string Fixed = "fixed";
    public const string Floating = "floating";
}

public static class PmOpenOrderPolicies
{
    public const string CreateNew = "create_new";
    public const string Consolidate = "consolidate";
}

public static class PmEarlyCompletionRules
{
    public const string FromPreviousDue = "from_previous_due";
    public const string ResetFromCompletion = "reset_from_completion";
}

public static class PmAutoApprove
{
    public const string FollowType = "follow_type";
    public const string Approve = "approve";
}

public static class PmHardMaxActions
{
    public const string Block = "block";
    public const string Warn = "warn";
}

public static class PmSuspendCauses
{
    public const string Manual = "manual";
    public const string AssetOutOfService = "asset_out_of_service";
    public const string AssetRetired = "asset_retired";
    public const string AssetTransferred = "asset_transferred";
}

public static class PmInstanceStates
{
    public const string Waiting = "waiting";
    public const string DueSoon = "due_soon";
    public const string Generated = "generated";
    public const string Overdue = "overdue";
    public const string Suspended = "suspended";
    public const string Retired = "retired";
}

public static class PmCycleOutcomes
{
    public const string Open = "open";
    public const string Completed = "completed";
    public const string Skipped = "skipped";
    public const string Cancelled = "cancelled";
    public const string Consolidated = "consolidated";
    public const string Suppressed = "suppressed";
    public const string Missed = "missed";
    public const string SuspendedExcluded = "suspended_excluded";
}

public static class PmProposalStates
{
    public const string Proposed = "proposed";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Withdrawn = "withdrawn";
}

/// <summary>Retire decisions per open order or open clock of the PM (PMS-14 AC4).</summary>
public static class PmRetireDecisions
{
    public const string Cancel = "cancel";
    public const string Keep = "keep";
    public const string Convert = "convert";
}

/// <summary>The ONE constants class of the scheduling audit names (fork K14; stage3 registry, module.entity.transition).</summary>
public static class SchedulingEvents
{
    public const string PmCreated = "scheduling.pmschedule.created";
    public const string PmEdited = "scheduling.pmschedule.edited";
    public const string PmActivated = "scheduling.pmschedule.activated";
    public const string PmSuspended = "scheduling.pmschedule.suspended";
    public const string PmResumed = "scheduling.pmschedule.resumed";
    public const string PmRetired = "scheduling.pmschedule.retired";
    public const string PmVersionProposed = "scheduling.pmschedule.version_proposed";
    public const string PmVersionApproved = "scheduling.pmschedule.version_approved";
    public const string PmVersionRejected = "scheduling.pmschedule.version_rejected";
    public const string TriggerAdded = "scheduling.pmtrigger.added";
    public const string TriggerEdited = "scheduling.pmtrigger.edited";
    public const string TriggerRemoved = "scheduling.pmtrigger.removed";
    public const string InstanceCreated = "scheduling.pminstance.created";
    public const string InstanceRebased = "scheduling.pminstance.rebased";
    public const string InstanceSkipped = "scheduling.pminstance.skipped";
    public const string InstanceCompleted = "scheduling.pminstance.completed";
    public const string InstanceMissed = "scheduling.pminstance.missed";
    // Run 7 CO-R7-16 (RC, CR-3; Run 4 ruling B4): an audit meaning gets its own name; rows written before keep rebased / skipped (append-only)
    public const string InstanceRetireConverted = "scheduling.pminstance.retire_converted";
    public const string InstanceSkipRequested = "scheduling.pminstance.skip_requested";
    public const string InstanceSkipRejected = "scheduling.pminstance.skip_rejected";
    public const string CycleGenerated = "scheduling.pmcycle.generated";
    public const string CycleConsolidated = "scheduling.pmcycle.consolidated";
    public const string CycleSuppressed = "scheduling.pmcycle.suppressed";
    public const string CycleMissed = "scheduling.pmcycle.missed";
    // R5 (Inspections spec 8, K80)
    public const string InspectionDue = "scheduling.inspection.due";
    public const string InspectionScheduled = "scheduling.inspection.scheduled";
    public const string InspectionPerformed = "scheduling.inspection.performed";
    public const string InspectionPassed = "scheduling.inspection.passed";
    public const string InspectionFailed = "scheduling.inspection.failed";
    public const string InspectionSealed = "scheduling.inspection.sealed";
    public const string InspectionReminded = "scheduling.inspection.reminded";
    public const string InspectionExpired = "scheduling.inspection.expired";
    // R6a (Planning spec 10, K101)
    public const string ScheduleChangeMoved = "scheduling.schedulechange.moved";
    public const string ScheduleChangeRefused = "scheduling.schedulechange.refused";
    public const string ScheduleFreezeFrozen = "scheduling.schedulefreeze.frozen";
    public const string ScheduleFreezeThawed = "scheduling.schedulefreeze.thawed";
    public const string ScheduleFreezeBreakIn = "scheduling.schedulefreeze.breakin";
    public const string ScheduleFreezeElapsed = "scheduling.schedulefreeze.elapsed"; // Run 7 CO-R7-16 (A15): one row per week the freeze job elapses
    public const string AvailabilityCreated = "scheduling.availability.created";
    public const string AvailabilityEdited = "scheduling.availability.edited";
    public const string AvailabilityRemoved = "scheduling.availability.removed";
    public const string ExportCreated = "scheduling.export.created"; // R4 (PMS-18, spec 8, Addendum A2): CSV export with filter and row count
    public const string ReminderSent = "scheduling.reminder.sent"; // Addendum A7: one event per digest with the item count; addresses never logged

    public static readonly string[] All =
    [
        PmCreated, PmEdited, PmActivated, PmSuspended, PmResumed, PmRetired, PmVersionProposed, PmVersionApproved, PmVersionRejected,
        TriggerAdded, TriggerEdited, TriggerRemoved, InstanceCreated, InstanceRebased, InstanceSkipped, InstanceCompleted, InstanceMissed,
        CycleGenerated, CycleConsolidated, CycleSuppressed, CycleMissed, ReminderSent, ExportCreated,
        InspectionDue, InspectionScheduled, InspectionPerformed, InspectionPassed, InspectionFailed, InspectionSealed, InspectionReminded, InspectionExpired,
        ScheduleChangeMoved, ScheduleChangeRefused, ScheduleFreezeFrozen, ScheduleFreezeThawed, ScheduleFreezeBreakIn, AvailabilityCreated, AvailabilityEdited, AvailabilityRemoved,
        InstanceRetireConverted, InstanceSkipRequested, InstanceSkipRejected, ScheduleFreezeElapsed, // Run 7 CO-R7-16
    ];
}

public static class SchedulingEntityTypes
{
    public const string PmSchedule = "pmschedule";
    public const string PmTrigger = "pmtrigger";
    public const string PmInstance = "pminstance";
    public const string PmCycle = "pmcycle";

    /// <summary>The audit entity type of an inspection instance and of a pre-use submission (R5 K80; Gate 4 G4-B10: public so the automation subject mapping reads it).</summary>
    public const string Inspection = "inspection";
    public const string PmProposal = "pmproposal";
}

public static class SchedulingCodes
{
    public const string InvalidTransition = "pm_invalid_transition";
    public const string NameTaken = "pm_name_taken";
    public const string ProposalRequired = "pm_proposal_required";
    public const string SeparationOfDuties = "pm_separation_of_duties";
    public const string DecisionsRequired = "pm_retire_decisions_required";
    public const string ProposalOpen = "pm_proposal_open";
    public const string FindingRequired = "pm_finding_required";
    public const string SkipPending = "pm_skip_pending";

    /// <summary>Review fix round 1 F9: the decider lacks scheduling.approve at one of the sites of the proposal (current or proposed), 403.</summary>
    public const string ApproveSiteScope = "pm_approve_site_scope";

    /// <summary>Run 7 CO-R7-16 (A10, RS): the PM moved since the proposal (its version, or an attribute the proposal also changes), 409; reject still works.</summary>
    public const string ProposalStale = "proposal_stale";
}

/// <summary>Rule data of the PM engine (rule set scheduling.pm; values "orchestrator default, to confirm").</summary>
public static class PmRuleKeys
{
    public const string RuleSet = "scheduling.pm";
    public const string LeadTimeDefaultDays = "lead_time_default_days";
    public const string RegulatedFloatingAllowed = "regulated_floating_allowed";
    public const string MaxIntervalCount = "max_interval_count";
    public const string SweepMinutes = "sweep_minutes";
    public const string HeartbeatStaleMinutes = "heartbeat_stale_minutes";
    public const string GenerationCapPerCycle = "generation_cap_per_cycle";
    public const string MaxOpenPerInstance = "max_open_per_instance";
    public const string GraceDaysRegulated = "grace_days_regulated";
    public const string GraceDaysNonRegulated = "grace_days_nonregulated";
    public const string HardMaxWarnDays = "hard_max_warn_days";
    public const string DueReminderDays = "due_reminder_days";
    // R4 rule set version 3 (K49, K58, K61)
    public const string ReminderMaxAttempts = "reminder_max_attempts";
    public const string EscalationRepeatHours = "escalation_repeat_hours";
    public const string DigestHourLocal = "digest_hour_local";
    public const string UsageRateReadings = "usage_rate_readings";
    public const string ImportMaxRows = "import_max_rows";
}

// ---------------------------------------------------------------------------- calendar trigger (spec 5.1)

/// <summary>
/// The parameters of a calendar trigger. Fixed: due k = anchor + k x interval, computed from the anchor (never from the previous
/// result); <see cref="AnchorDayOfMonth"/> keeps month-end clamps returning to the anchor day. Floating: next due = completion +
/// interval, kept inside [completion + WindowMinDays, completion + WindowMaxDays] when a window is given. <see cref="Weekdays"/>
/// (weekly pattern, 0 = Sunday .. 6 = Saturday) or <see cref="NthWeekday"/>/<see cref="NthWeekdayDay"/> (monthly: the nth weekday,
/// n 1..4 or -1 = last) refine a fixed weekly or monthly rule.
/// </summary>
public sealed record CalendarTrigger(
    int IntervalN, string IntervalUnit, string Mode, DateOnly? AnchorDate, int? AnchorDayOfMonth = null, IReadOnlyList<int>? Weekdays = null,
    int? NthWeekday = null, int? NthWeekdayDay = null, int? WindowMinDays = null, int? WindowMaxDays = null);

/// <summary>The hard maximum of a regulated PM: due can never exceed last compliant completion (or the activation date) + value x unit.</summary>
public sealed record HardMaximum(int Value, string Unit);

/// <summary>The due-date rules of one instance, for <see cref="PmCalendar"/> (pure, server-side).</summary>
public sealed record PmDueRule(IReadOnlyList<CalendarTrigger> Triggers, HardMaximum? HardMax, IReadOnlyList<int>? SeasonMonths);

/// <summary>One computed due: the target date, the latest allowed date (hard maximum), the effective due (the earlier), which triggers fired, and whether the season deferred it.</summary>
public sealed record PmDue(DateOnly TargetDue, DateOnly? LatestAllowed, DateOnly EffectiveDue, IReadOnlyList<int> FiredBy, bool HardMaxWon, bool SeasonDeferred);

/// <summary>Thrown by <see cref="PmCalendar"/> for an impossible rule (field and message).</summary>
public sealed class PmRuleException(string field, string message) : Exception(message)
{
    public string Field { get; } = field;
}

// ---------------------------------------------------------------------------- input and views

public sealed record PmTargetInput(string TargetType, Guid? AssetId, Guid? AssetClassId, Guid? LocationId, Guid? SiteId, string? PackFlagCode = null); // Run 13 R3 (FLT-20): the flag of a pack_flag target

/// <summary>A trigger: kind calendar with <see cref="Calendar"/>; meter and event (R4) carry <see cref="Params"/>.</summary>
public sealed record PmTriggerInput(Guid? Id, string Kind, CalendarTrigger? Calendar, JsonObject? Params, bool? Active);

public sealed record PmScheduleInput(
    string? Name, string? Description, string? Kind, Guid? WorkOrderTypeId, Guid? PriorityId, Guid? ChecklistTemplateId, Guid? WorkOrderTemplateId,
    string? ProcedureRevision, decimal? EstimatedHours, Guid? AssigneeTeamId, int? LeadTimeDays, string? AutoApprove, string? OpenOrderPolicy,
    IReadOnlyList<int>? SeasonMonths, DateOnly? ActiveFrom, DateOnly? ActiveTo,
    bool? Regulated, int? HardMaxValue, string? HardMaxUnit, int? EarliestAllowedValue, string? EarliestAllowedUnit, string? SourceCitation,
    DateOnly? IntervalEffectiveDate, string? HardMaxAction, string? EarlyCompletionRule,
    IReadOnlyList<PmTargetInput>? Targets, IReadOnlyList<PmTriggerInput>? Triggers,
    Guid? ParentPmScheduleId = null, string? ExclusionRoll = null, IReadOnlyList<PmPartLineInput>? PartLines = null,
    IReadOnlyList<PmRouteStopInput>? Stops = null, bool? CertificateRequired = null,
    bool? Regulatory = null, string? Authority = null, string? RequirementText = null, // R5 (K79, K82, K89: protected attributes) // R4 (K52, K60)
    bool? KeepRunningWhenOutOfService = null) // Run 9 R1b (PEN-12): non-regulated only; null keeps the stored value
{
    // Run 12 R4 (SAF-05): the inspection basis and its note (stored and in the version snapshot).
    // Run 12 R4b (F808): init properties, not constructor parameters, so a body that leaves a key OUT is told apart from one that sends null:
    // System.Text.Json calls the init accessor only for a key present in the body. An absent key keeps the stored value (an edit or a proposal);
    // an explicit null clears it (422 basis_required where the basis is required). The presence flags are never serialized.
    private readonly string? basisKind;
    private readonly string? basisNote;

    public string? BasisKind
    {
        get => basisKind;
        init
        {
            basisKind = value;
            BasisKindSent = true;
        }
    }

    public string? BasisNote
    {
        get => basisNote;
        init
        {
            basisNote = value;
            BasisNoteSent = true;
        }
    }

    /// <summary>
    /// Run 13 R3 (FL15, FLT-20, FLT-35, M218): the completion sources of a PM a pack provisions (JSON array text). Protected pack data: never read
    /// from a request body (JsonIgnore); set only by the pack's PM provisioner. A PM with sources needs no job plan pin (the signed record is it).
    /// </summary>
    [JsonIgnore]
    public string? CompletionSources { get; init; }

    /// <summary>Run 12 R4b (F808): true when the body carried the basisKind key (null included).</summary>
    [JsonIgnore]
    public bool BasisKindSent { get; private init; }

    /// <summary>Run 12 R4b (F808): true when the body carried the basisNote key (null included).</summary>
    [JsonIgnore]
    public bool BasisNoteSent { get; private init; }

    private readonly string? completesCalibrationKind;

    /// <summary>
    /// Run 15 R6 (FDA-25; spec Pack D R6 3.6; R6-RC3; M278): calibration or accuracy_check: the PM completes from the approved calibration record
    /// of that kind (null: completes as today). A tenant field (never set by a pack PM definition); protected on a regulated PM. An init property
    /// (F808 pattern): a body that leaves the key out keeps the stored value; an explicit null clears it.
    /// </summary>
    public string? CompletesCalibrationKind
    {
        get => completesCalibrationKind;
        init
        {
            completesCalibrationKind = value;
            CompletesCalibrationKindSent = true;
        }
    }

    /// <summary>Run 15 R6: true when the body carried the completesCalibrationKind key (null included).</summary>
    [JsonIgnore]
    public bool CompletesCalibrationKindSent { get; private init; }
}

public sealed record CreatePmSchedule(Guid Id, PmScheduleInput Schedule);

/// <summary>Edit (PM2): non-protected changes apply directly; a change to a protected attribute of a regulated PM answers 409 pm_proposal_required.</summary>
public sealed record UpdatePmSchedule(PmScheduleInput Schedule, int RowVersion, string? Reason);

public sealed record ActivatePmSchedule(int RowVersion);

/// <summary>PM4 / CP1: a protected change; <see cref="Schedule"/> is the full proposed definition; the version in force stays until approval.</summary>
public sealed record ProposePmChange(PmScheduleInput Schedule, string? Reason, DateOnly? EffectiveDate, int RowVersion);

public sealed record DecidePmChange(bool? Approve, string? Reason);

public sealed record SuspendPmSchedule(string? Reason, DateOnly? Until, int RowVersion);

public sealed record ResumePmSchedule(string? Reason, int RowVersion);

public sealed record PmRetireDecision(string ItemType, Guid ItemId, string Decision);

public sealed record RetirePmSchedule(string? Reason, IReadOnlyList<PmRetireDecision>? Decisions, int RowVersion);

/// <summary>"Next 6 due dates" for a trigger set at a site (scr-pm-form live preview; server-computed in the site zone).</summary>
public sealed record PmPreviewRequest(Guid SiteId, IReadOnlyList<PmTriggerInput>? Triggers, int? HardMaxValue, string? HardMaxUnit, IReadOnlyList<int>? SeasonMonths, DateOnly? From, int? Count);

public sealed record PmPreviewResult(string SiteTimeZone, IReadOnlyList<PmDue> Dues);

public sealed record PmTargetView(Guid Id, string TargetType, Guid? AssetId, string? AssetLabel, Guid? AssetClassId, string? AssetClassName, Guid? LocationId, string? LocationName,
    Guid SiteId, string? SiteName);

public sealed record PmTriggerView(Guid Id, string Kind, int Sequence, CalendarTrigger? Calendar, JsonObject? Params, bool Active);

public sealed record PmInstanceView(Guid Id, Guid AssetId, string? AssetLabel, Guid SiteId, string SiteTzId, string State, DateOnly? NextDueLocalDate, DateOnly? HardMaxDueLocalDate,
    DateOnly? EffectiveDueLocalDate, DateOnly? LastCompletionLocalDate, int CycleCounter, int OpenOrderCount,
    string? OpenSkipState = null); // R3: skip_state of the instance's open cycle (requested, rejected) or null; the screens disable "Approve skip" for the requester

public sealed record PmVersionView(Guid Id, int Version, DateOnly EffectiveDate, Guid ProposedBy, string? ProposedByName, Guid? ApprovedBy, string? ApprovedByName, DateTimeOffset? ApprovedAt,
    string? Reason, JsonObject Snapshot);

public sealed record PmProposalView(Guid Id, Guid PmScheduleId, string PmNumber, string PmName, string State, int BaseVersion, Guid ProposedBy, string? ProposedByName,
    DateTimeOffset ProposedAt, string Reason, DateOnly? EffectiveDate, JsonObject Current, JsonObject Proposed, IReadOnlyList<string> ChangedAttributes,
    Guid? DecidedBy, string? DecidedByName, DateTimeOffset? DecidedAt, string? DecisionReason, int AffectedOpenOrders, int RowVersion);

public sealed record PmScheduleView(
    Guid Id, string Number, string Name, string? Description, string State, string Kind, Guid WorkOrderTypeId, Guid PriorityId, Guid? ChecklistTemplateId,
    int? ChecklistTemplateVersion, Guid? WorkOrderTemplateId, string? ProcedureRevision, decimal? EstimatedHours, Guid? AssigneeTeamId, int LeadTimeDays, string AutoApprove,
    string OpenOrderPolicy, IReadOnlyList<int>? SeasonMonths, DateOnly? ActiveFrom, DateOnly? ActiveTo, bool Regulated, int? HardMaxValue, string? HardMaxUnit,
    int? EarliestAllowedValue, string? EarliestAllowedUnit, string? SourceCitation, DateOnly? IntervalEffectiveDate, string HardMaxAction, string EarlyCompletionRule,
    bool ModeFloating, string? SuspendCause, string? SuspendReasonText, DateOnly? SuspendUntil, int Version, Guid CreatedBy, int RowVersion,
    IReadOnlyList<PmTargetView> Targets, IReadOnlyList<PmTriggerView> Triggers, IReadOnlyList<PmInstanceView> Instances, IReadOnlyList<PmVersionView> Versions,
    IReadOnlyList<PmProposalView> Proposals, IReadOnlyList<string> AllowedTransitions,
    Guid? ParentPmScheduleId = null, string? ParentPmNumber = null, string ExclusionRoll = "forward", IReadOnlyList<PmPartLineView>? PartLines = null, Guid? ImportBatchId = null,
    IReadOnlyList<PmRouteStopView>? Stops = null, bool CertificateRequired = false,
    bool Regulatory = false, string? Authority = null, string? RequirementText = null,
    bool CanRequestPacket = false, bool KeepRunningWhenOutOfService = false,
    string? BasisKind = null, string? BasisNote = null, // Run 12 R4b (F808)
    string? CompletesCalibrationKind = null); // Run 15 R6 (FDA-25, M278): calibration | accuracy_check | null: the stored inspection basis (the form prefills it). Run 9 R1b (PEN-12). Run 6 R4b K330: "Request audit packet". R5 (K79, K82, K89) // R4 (K52, K60, K61)

public sealed record PmScheduleSummary(Guid Id, string Number, string Name, string State, string Kind, bool Regulated, int TargetCount, string TriggerSummary,
    DateOnly? NextDue, DateOnly? LatestAllowed, string? NextDueTimeZone, int OpenOrders);

/// <summary>The open orders and open deadline clocks a retire must decide (PMS-14 AC4).</summary>
public sealed record PmRetireItem(string ItemType, Guid ItemId, string Label, string Status)
{
    /// <summary>R1X_B: the item state under the name the retire-check readers use (the same value as <see cref="Status"/>; additive).</summary>
    public string State => Status;
}

public sealed record PmRetireCheck(IReadOnlyList<PmRetireItem> Items, bool NeedsApprovedProposal);

/// <summary>The PM instances of one asset (asset detail "PM" tab).</summary>
public sealed record AssetPmItem(Guid PmScheduleId, string Number, string Name, string State, bool Regulated, Guid InstanceId, string InstanceState, DateOnly? NextDue,
    DateOnly? LatestAllowed, string SiteTzId);

public interface IPmScheduleService
{
    /// <summary>The PM list; <paramref name="regulated"/> (query regulated) keeps only regulated (true) or non-regulated (false) PMs when given.</summary>
    Task<IReadOnlyList<PmScheduleSummary>> ListAsync(string? state, string? q, bool? regulated = null, CancellationToken ct = default);

    Task<PmScheduleView> GetAsync(Guid id, CancellationToken ct = default);

    Task<PmScheduleView> CreateAsync(CreatePmSchedule request, CancellationToken ct = default);

    Task<PmScheduleView> UpdateAsync(Guid id, UpdatePmSchedule request, CancellationToken ct = default);

    Task<PmScheduleView> ActivateAsync(Guid id, ActivatePmSchedule request, CancellationToken ct = default);

    Task<PmProposalView> ProposeAsync(Guid id, ProposePmChange request, CancellationToken ct = default);

    Task<IReadOnlyList<PmProposalView>> ProposalsAsync(string? state, CancellationToken ct = default);

    Task<PmProposalView> ProposalAsync(Guid proposalId, CancellationToken ct = default);

    Task<PmProposalView> DecideAsync(Guid proposalId, DecidePmChange request, CancellationToken ct = default);

    Task<PmProposalView> WithdrawAsync(Guid proposalId, CancellationToken ct = default);

    Task<PmScheduleView> SuspendAsync(Guid id, SuspendPmSchedule request, CancellationToken ct = default);

    Task<PmScheduleView> ResumeAsync(Guid id, ResumePmSchedule request, CancellationToken ct = default);

    /// <summary>
    /// Gate 4 G4-A2: the PM sweep (system actor) resumes a manually suspended PM whose SuspendUntil is on or before
    /// <paramref name="today"/> through the same path as <see cref="ResumeAsync"/> (scheduling.pmschedule.resumed, rebase with the resume flag).
    /// Returns false (nothing written) when the PM is not Suspended or its end date has not been reached.
    /// </summary>
    Task<bool> ResumeElapsedSuspensionAsync(Guid id, DateOnly today, CancellationToken ct = default);

    Task<PmRetireCheck> RetireCheckAsync(Guid id, CancellationToken ct = default);

    Task<PmScheduleView> RetireAsync(Guid id, RetirePmSchedule request, CancellationToken ct = default);

    Task<PmPreviewResult> PreviewAsync(PmPreviewRequest request, CancellationToken ct = default);

    Task<IReadOnlyList<AssetPmItem>> ForAssetAsync(Guid assetId, CancellationToken ct = default);
}

/// <summary>
/// The PM module's port into work orders (implemented in Modules.Work; the module-reference rule allows only .Contracts): the open orders
/// linked to a PM and their open deadline clocks (retire check, PMS-14 AC4), the open order count, and applying one retire decision
/// (cancel the order or close the clock with the retire reason; keep; convert = the order stays open as ordinary work, fork K34).
/// </summary>
public interface IPmOrderPort
{
    Task<IReadOnlyList<PmRetireItem>> OpenItemsAsync(Guid pmScheduleId, CancellationToken ct = default);

    Task<int> OpenOrderCountAsync(Guid pmScheduleId, CancellationToken ct = default);

    Task ApplyRetireDecisionAsync(Guid pmScheduleId, PmRetireDecision decision, string reason, CancellationToken ct = default);

    /// <summary>R3 (PMS-12 AC4/AC5, IN6): cancels the open order of a skipped cycle through the order's own cancel path with the reason "PM skipped: ...".</summary>
    Task CancelForSkipAsync(Guid pmScheduleId, Guid workOrderId, string reason, CancellationToken ct = default);
}

public static class PmRetireItemTypes
{
    public const string WorkOrder = "work_order";
    public const string Clock = "clock";
}
