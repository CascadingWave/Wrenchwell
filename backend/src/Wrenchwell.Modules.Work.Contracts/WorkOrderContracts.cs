using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Wrenchwell.Modules.Work.Contracts;

// ---------- work order (Functional Spec Work Orders v1 sections 4.1 and 6.1; R1a contract section 4) ----------

/// <summary>POST /work-orders. <see cref="Id"/> is an optional client UUIDv7 (spec 2.5); site is derived from the location.</summary>
public sealed record CreateWorkOrder(
    Guid? Id,
    string? Title,
    string? Description,
    Guid? TypeId,
    Guid? PriorityId,
    Guid? LocationId,
    IReadOnlyList<Guid>? AssetIds,
    DateOnly? DueDate,
    decimal? EstimatedHours,
    decimal? EstimatedCost,
    Guid? ContactUserId,
    bool? PlannedWork,
    DateTimeOffset? OccurredAt,
    string? LateReason,
    JsonObject? CustomValues = null,
    IReadOnlyList<Guid>? ChecklistTemplateIds = null, // R4a (spec 6): the explicit checklist choice (picker)
    Guid? WorkOrderTemplateId = null, // R4a F60: "Start from template" (source template)
    Guid? ProjectId = null); // Run 4 Gate 4 cheap gap: create straight into a project (the MB1 link rules of M056 apply; a refusal creates nothing)

/// <summary>
/// An asset line of the order. R5a (F72, WOM-12): the per-asset outcome, failure time (or the unknown flag, never blank), notes
/// and the line's own row version (the outcome write's concurrency token). A removed line (WOM-08 AC3) is not listed.
/// </summary>
public sealed record WorkOrderAssetLine(Guid LineId, Guid AssetId, string Name, string Tag, string ShortCode, bool SafetyCritical, string? Outcome = null,
    DateTimeOffset? FailureOccurredAt = null, bool FailureTimeUnknown = false, string? Notes = null, int RowVersion = 1,
    string? SkipReason = null) // Run 4 R5 (K82, K88): the reason a route stop was skipped (outcome not_applicable)
{
    /// <summary>Run 15 R5 (FDA-05, spec 4.2): the asset's live pack flags in words (code and label), read-only; empty when none.</summary>
    public IReadOnlyList<WorkOrderAssetPackFlag> PackFlags { get; init; } = [];
}

/// <summary>
/// The work order as the caller may see it. <see cref="EstimatedCost"/> is omitted for a caller without
/// work_orders.view_costs at the order's site (spec 8: omitted from the response, not only hidden). <see cref="AllowedTransitions"/>
/// are the transition codes the caller may take now.
/// </summary>
public sealed record WorkOrderView(
    Guid Id,
    string Number,
    string Title,
    string? Description,
    string Status,
    string StatusLabel,
    string? PriorStatus,
    Guid TypeId,
    string TypeLabel,
    string CloseoutLevel,
    Guid PriorityId,
    string PriorityLabel,
    Guid SiteId,
    string SiteName,
    string SiteTimeZone,
    Guid LocationId,
    string LocationName,
    string LocationPath,
    IReadOnlyList<WorkOrderAssetLine> Assets,
    bool SafetyFlag,
    bool SafetyFlagOverridden,
    string? SafetyFlagOverrideReason,
    bool PlannedWork,
    string Source,
    Guid? RequestId,
    Guid? PmScheduleId,
    bool Generated,
    bool Imported,
    bool KpiExcluded,
    DateOnly? DueDate,
    DateTimeOffset? ScheduledStart,
    DateTimeOffset? ScheduledEnd,
    decimal? EstimatedHours,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? EstimatedCost,
    Guid? ContactUserId,
    string? ContactUserName,
    Guid? RequesterUserId,
    string QrCode,
    DateTimeOffset CreatedAt,
    Guid CreatedBy,
    string CreatedByName,
    int RowVersion,
    IReadOnlyList<string> AllowedTransitions,
    WorkOrderClockView Clock,
    IReadOnlyList<WorkOrderCustomValue>? CustomFields = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RequestReference = null,
    IReadOnlyList<WorkOrderAssigneeView>? Assignees = null, // R3b F51 / B12: the active assignees (the detail's assignee panel)
    WorkOrderApprovalView? Approval = null, // R3b F49: the newest approval round (null when the order never needed one)
    WorkOrderSafetyView? Safety = null, // R4b F65 (D6): the safety panel, acknowledgement, permits and the start gate
    Guid? ParentWorkOrderId = null, // R6b F109 (spec 10.2): the parent of a follow-up (the link is stored on the child)
    int ReopenCount = 0, // R6b WOM-31: reopens so far (KPIs keep the first completion)
    DateTimeOffset? FirstClosedAt = null,
    DateTimeOffset? LastClosedAt = null,
    bool? SealedRegulated = null, // R6a F91 snapshot: a sealed regulated record takes addenda only
    ReopenStateView? Reopen = null, // R6b F108: on a Closed order, whether it may be reopened, why not, and the days left
    bool? BrokeIntoSchedule = null, // R7a F128 (WOM-07): null = "Not evaluated" (no freeze point until Module B)
    string? ProvisionalAlias = null, // R7a WOM-02 AC4: the provisional id kept as a searchable alias (null in this release)
    string? BrokeInOverrideReason = null, // R7a F128: why the broke-in value was overridden
    Guid? BrokeInOverriddenBy = null,
    string? BrokeInOverriddenByName = null,
    DateTimeOffset? BrokeInOverriddenAt = null,
    string? LegacyNumber = null, // R7a F130 (WOM-44): the historical import's reference
    string? PmScheduleNumber = null, // Run 4 R2 (PMS-01, scr-wom-detail PM origin chip): the generating PM's number and name and the cycle due date // and the cycle's due date (generation is R3; null for manual orders)
    string? PmScheduleName = null,
    DateOnly? PmCycleDueDate = null,
    string? PmScheduleKind = null, // Run 4 R5 (K88): the generating PM's kind (route: the order lists stops)
    int SkippedStopCount = 0, // Run 4 R5 (K82, K88): "n stops skipped"
    Guid? CreatedByRuleRunId = null, // Run 4 R7 (PLT-60 AC3, spec 6.6): a rule-made order names its run; the header reads "Created by rule R-0007 <name>"
    Guid? CreatedByRuleId = null,
    string? CreatedByRuleCode = null,
    string? CreatedByRuleName = null,
    Guid? ProjectId = null, // Run 4 R8 (WOM-61-AC1, spec 7.1): the project the order belongs to; the name shows to anyone who sees the order (R-J5), the link needs projects.view
    string? ProjectCode = null,
    string? ProjectName = null,
    Guid? PmCycleId = null,
    bool CanRequestPacket = false, // Run 6 R4b K330 (comment below)
    // Run 12 R1d (SAF-35-AC2, S15, F540): the authorized-employee warnings of a start (never a block); absent on every other read
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorkOrderProcedureWarning>? Warnings = null,
    // Run 13b R2 (HR13, HCF-26): the non-blocking prompts of a start (open an impairment record?); absent on every other read
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<Wrenchwell.SharedKernel.ShutdownPromptView>? Prompts = null) // Run 6 R4b K330: "Request audit packet" (records.export on all sites + reports.export). G4 self-review (CR-6): the PM cycle of the order; the client keys "schedule through planning" on it, as the server does (G4-C1)
{
    /// <summary>
    /// Run 16 R5 (FX16-45, spec R5 4.14): the calibration this order does: its PM's completes_calibration_kind, the PM's procedure revision text
    /// and the order's measuring instruments; null when the order has no PM, the PM has no kind, no asset of the order is an instrument, or the
    /// reader lacks inventory.view at the order's site.
    /// </summary>
    public WorkOrderCalibrationJob? CalibrationJob { get; init; }
}

/// <summary>Run 16 R5 (FX16-45): the calibration job of a work order (the view's calibrationJob).</summary>
public sealed record WorkOrderCalibrationJob(string Kind, string? ProcedureText, IReadOnlyList<WorkOrderCalibrationInstrument> Instruments);

/// <summary>Run 16 R5 (FX16-45): one measuring instrument of the order.</summary>
public sealed record WorkOrderCalibrationInstrument(Guid AssetId, string? Tag);

/// <summary>
/// R2b WOM-40: a stored custom field value of a work order. <see cref="Value"/> is a string (text, choice, date yyyy-MM-dd),
/// a number or a boolean. A choice retired after the value was stored still shows (pick-list history).
/// </summary>
public sealed record WorkOrderCustomValue(Guid DefinitionId, string Label, string DataKind, bool FieldActive, object? Value);

/// <summary>
/// The response clock of an order as the view shows it (R1b contract section 1; spec 6.5). State none = no clock (the
/// priority has no target) or not started yet (approval pending). Remaining minutes never go below 0; a breached clock
/// shows 0. CalendarFallback: business basis but the site has no calendar, so wall time is counted (the screen says so).
/// </summary>
public sealed record WorkOrderClockView(
    string State, DateTimeOffset? StartedAt, int? TargetMinutes, decimal? RemainingMinutes, DateTimeOffset? BreachedAt, string? Basis, bool CalendarFallback,
    DateTimeOffset? ResponseMetAt)
{
    public static readonly WorkOrderClockView None = new(ResponseClockStates.None, null, null, null, null, null, false, null);
}

/// <summary>
/// A row of the work order list. R7a (F122, WOM-40 leftovers): the type, the planning flags, the alias, updated time and, when the
/// query names custom field columns, <see cref="CustomValues"/> keyed by definition id (text, number, boolean or yyyy-MM-dd).
/// <see cref="EstimatedCost"/> only for holders of work_orders.view_costs at the order's site (omitted otherwise).
/// </summary>
public sealed record WorkOrderListItem(
    Guid Id, string Number, string Title, string Status, string StatusLabel, Guid PriorityId, string PriorityLabel, Guid SiteId, string SiteName, string? AssetName,
    DateOnly? DueDate, bool SafetyFlag, DateTimeOffset CreatedAt,
    Guid TypeId = default, string TypeLabel = "", string LocationName = "", bool PlannedWork = false, bool Generated = false, bool Imported = false,
    string? ProvisionalAlias = null, bool? BrokeIntoSchedule = null, DateTimeOffset? UpdatedAt = null, int PriorityRank = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? EstimatedCost = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, object?>? CustomValues = null);

public sealed record WorkOrderPage(IReadOnlyList<WorkOrderListItem> Items, int Total, int Page, int PageSize);

/// <summary><see cref="Unassigned"/> (R3b, spec 6.2): only queue statuses (approved, planned, scheduled) with no live assignee.</summary>
public sealed record WorkOrderQuery(string? Status, Guid? SiteId, string? Q, int? Page, int? PageSize, bool? Unassigned = null, string? View = null)
{
    // R7a F122 (spec 7.9; WOM-40 leftovers): filters, sort and custom field columns (assumption H1)
    public Guid? TypeId { get; init; }
    public Guid? PriorityId { get; init; }
    public Guid? LocationId { get; init; }
    public Guid? AssetId { get; init; }
    public Guid? AssigneeId { get; init; }
    public Guid? TeamId { get; init; }
    public bool? Safety { get; init; }
    public bool? Planned { get; init; }
    public bool? Generated { get; init; }
    public bool? Imported { get; init; }
    public Guid? ProjectId { get; init; } // Run 4 Gate 4 cheap gap: the project's member orders only (M056 work_order.project_id)
    public string? DueFrom { get; init; }
    public string? DueTo { get; init; }
    public string? CreatedFrom { get; init; }
    public string? CreatedTo { get; init; }
    public Guid? CustomFieldId { get; init; }
    public string? CustomValue { get; init; }
    public string? CustomMin { get; init; }
    public string? CustomMax { get; init; }
    public string? CustomFrom { get; init; }
    public string? CustomTo { get; init; }
    public string? Columns { get; init; }
    public string? Sort { get; init; }
    public string? Dir { get; init; }

    /// <summary>The query as text pairs (the export audit's filter summary, F124).</summary>
    public IReadOnlyDictionary<string, string?> AsPairs() => new Dictionary<string, string?>
    {
        ["status"] = Status, ["siteId"] = SiteId?.ToString(), ["q"] = Q, ["unassigned"] = Unassigned?.ToString(), ["view"] = View,
        ["typeId"] = TypeId?.ToString(), ["priorityId"] = PriorityId?.ToString(), ["locationId"] = LocationId?.ToString(), ["assetId"] = AssetId?.ToString(),
        ["assigneeId"] = AssigneeId?.ToString(), ["teamId"] = TeamId?.ToString(), ["safety"] = Safety?.ToString(), ["planned"] = Planned?.ToString(),
        ["generated"] = Generated?.ToString(), ["imported"] = Imported?.ToString(), ["projectId"] = ProjectId?.ToString(), ["dueFrom"] = DueFrom, ["dueTo"] = DueTo, ["createdFrom"] = CreatedFrom,
        ["createdTo"] = CreatedTo, ["customFieldId"] = CustomFieldId?.ToString(), ["customValue"] = CustomValue, ["customMin"] = CustomMin, ["customMax"] = CustomMax,
        ["customFrom"] = CustomFrom, ["customTo"] = CustomTo, ["columns"] = Columns, ["sort"] = Sort, ["dir"] = Dir,
    };
}

/// <summary>POST /work-orders/bulk (F123, spec 7.9, 10.2; assumption H6). <see cref="Params"/> carries the operation's inputs.</summary>
public sealed record BulkRequest(string? Operation, IReadOnlyList<Guid>? Ids, JsonObject? Params, string? ClientId);

/// <summary>One order's outcome: applied, or refused with a code and the reason shown on scr-wom-bulk.</summary>
public sealed record BulkResult(Guid Id, string Outcome, string? Code, string? Reason, string? Number = null);

public sealed record BulkResponse(Guid BulkOperationId, string Operation, IReadOnlyList<BulkResult> Results);

public static class BulkOutcomes
{
    public const string Applied = "applied";
    public const string Refused = "refused";
}

/// <summary>GET /work-orders/by-code/{code} (F127): the order the QR code names, status first (9.2 rule 8).</summary>
public sealed record WorkOrderByCode(Guid Id, string Number, string Status, string StatusLabel, bool Closed);

/// <summary>POST /work-orders/{id}/broke-in (F128): the override value (true or false; never back to unknown) and its reason.</summary>
public sealed record BrokeInOverrideRequest(bool? Value, string? Reason, int? RowVersion);

/// <summary>R6a F100: the named views of the work order list.</summary>
public static class WorkOrderListViews
{
    public const string AwaitingVerification = "awaiting_verification";
}

/// <summary>POST /work-orders/{id}/transitions. A recordedAt in the body is ignored (the server clock records it).</summary>
public sealed record TransitionRequest(
    string? Transition,
    int? RowVersion,
    Guid? ReasonId,
    string? ReasonText,
    DateTimeOffset? OccurredAt,
    string? LateReason,
    DateTimeOffset? ScheduledStart,
    string? GateReason = null, // R4b F65: the reason for starting past a soft (internal) safety check; never overrides a hard one
    // Run 12 R2c (QA skeleton, SAF-52, F534): a start the device judged on its cached permit list carries the cache time; the server writes
    // workorders.permit.started_on_cache per permit of the order's closure, and offline_start_flagged when a permit was cancelled or expired after
    // that time or the cache was older than the version's staleness; OfflineReason is the reason typed for an internal (warn) permit offline
    DateTimeOffset? PermitCachedAt = null,
    string? OfflineReason = null);

public sealed record WorkOrderHistoryEntry(
    Guid Id, string Transition, string? FromStatus, string ToStatus, DateTimeOffset OccurredAt, DateTimeOffset RecordedAt, bool LateEntry, string? LateReason,
    Guid? ActorId, string? ActorName, Guid? ReasonId, string? ReasonCode, string? ReasonLabel, string? ReasonText);

public sealed record SafetyFlagRequest(bool? Flag, string? Reason, int? RowVersion);

// ---------- settings (spec 5 and 9.4; R1a contract section 4 "Settings") ----------

public sealed record WorkOrderTypeView(
    Guid ValueId, string Code, string Label, bool Active, string? CloseoutLevel, bool VerificationRequired, bool ApprovalRequired, bool PlannedDefault, bool Regulated,
    bool InUse, int RowVersion, IReadOnlyList<Guid>? RequiredQualificationTypeIds = null);

/// <summary><see cref="RequiredQualificationTypeIds"/> (R3b F48): null keeps the stored list; an empty list clears it.</summary>
public sealed record SaveWorkOrderType(
    string? Label, string? CloseoutLevel, bool? VerificationRequired, bool? ApprovalRequired, bool? PlannedDefault, bool? Regulated, bool? Active, int? RowVersion,
    IReadOnlyList<Guid>? RequiredQualificationTypeIds = null);

/// <summary>A status with its label and visibility; <see cref="NeededBy"/> is the reason it cannot be hidden now (null when it can).</summary>
public sealed record WorkOrderStatusView(string Status, string Label, bool Hidden, string? NeededBy, int RowVersion);

public sealed record SaveWorkOrderStatus(string? Label, bool? Hidden, int? RowVersion);

/// <summary>A priority level with its response-clock settings (scr-wom-priority-list; R1b contract section 1).</summary>
public sealed record WorkOrderPriorityView(
    Guid ValueId, string Code, string Label, bool Active, int Rank, bool Emergency, int? ResponseTargetMinutes, string ClockBasis, string BreachAction, bool InUse,
    int RowVersion);

/// <summary>PUT /work-orders/settings/priorities/{valueId}: every editable field; ResponseTargetMinutes null = no target (no clock).</summary>
public sealed record SaveWorkOrderPriority(
    string? Label, bool? Active, int? Rank, bool? Emergency, int? ResponseTargetMinutes, string? ClockBasis, string? BreachAction, int? RowVersion);

// ---------- add-form lookups (R1b contract section 9) ----------

public sealed record LookupType(Guid ValueId, string Code, string Label, string? CloseoutLevel);

public sealed record LookupPriority(Guid ValueId, string Code, string Label, int Rank, bool Emergency);

public sealed record LookupValue(Guid ValueId, string Code, string Label);

public sealed record LookupSite(Guid Id, string Name);

public sealed record LookupLocation(Guid Id, Guid SiteId, string Name, string Path);

/// <summary>GET /work-orders/lookups: active values and the caller's sites only (no configuration.view or assets.view needed).</summary>
public sealed record WorkOrderLookups(
    IReadOnlyList<LookupType> Types,
    IReadOnlyList<LookupPriority> Priorities,
    IReadOnlyList<LookupValue> HoldReasons,
    IReadOnlyList<LookupValue> CancelReasons,
    IReadOnlyList<LookupValue> DeclineReasons,
    IReadOnlyList<LookupSite> Sites,
    IReadOnlyList<LookupLocation> Locations,
    IReadOnlyList<LookupCustomField>? CustomFields = null,
    IReadOnlyList<WorkOrderTemplateView>? WorkOrderTemplates = null, // R4a F60: active work order templates ("Start from template")
    IReadOnlyList<ChecklistCandidate>? ChecklistCandidates = null, // R4a spec 6: checklists offered for the chosen type and assets
    IReadOnlyList<LookupValue>? OutOfServiceReasons = null, // R5a WOM-19 F69: the assets "Out-of-service reason" list, so a technician without assets.view can record downtime
    IReadOnlyList<LookupValue>? OtherCostCategories = null, // R5a F70: the "Other cost category" list
    IReadOnlyList<LookupListValue>? RemoteVerificationMethods = null); // R6a F95: the "Remote verification method" list (active and retired)

/// <summary>R6a: a list value with its active flag (retired values stay readable on old records).</summary>
public sealed record LookupListValue(Guid ValueId, string Code, string Label, bool Active);

/// <summary>
/// R2b WOM-40: an active work order custom field for the add and detail forms; <see cref="RequiredAt"/> is the point the
/// chosen type requires it (create, start or closeout), null when the type does not require it or no type was given.
/// </summary>
public sealed record LookupCustomField(Guid Id, string Label, string DataKind, IReadOnlyList<string>? Choices, string? HelpText, int SortOrder, string? RequiredAt);

// ---------- custom field requirements per type (R2b WOM-40; F38; spec 7.6) ----------

public sealed record CustomFieldRequirementView(Guid Id, Guid DefinitionId, string Label, string DataKind, Guid TypeId, string TypeLabel, string RequiredAt, int RowVersion);

public sealed record CustomFieldRequirementInput(Guid? DefinitionId, Guid? TypeId, string? RequiredAt);

/// <summary>PUT /work-orders/settings/custom-field-requirements: the full list (rows not listed are deactivated).</summary>
public sealed record SaveCustomFieldRequirements(IReadOnlyList<CustomFieldRequirementInput>? Requirements);

/// <summary>The points at which a work order type may require a custom field (spec 7.6; default closeout).</summary>
public static class CustomFieldRequiredAt
{
    public const string Create = "create";
    public const string Start = "start";
    public const string Closeout = "closeout";

    public static readonly string[] All = [Create, Start, Closeout];
}

/// <summary>F37: where a work order came from (work_order.source); set by the creation routine only, never by the client, and immutable.</summary>
public static class WorkOrderSources
{
    public const string Manual = "manual";
    public const string Request = "request";
    public const string Template = "template";
    public const string FailedStep = "failed_step";
    public const string Pm = "pm";
    public const string FollowUp = "follow_up";
    public const string Import = "import";

    /// <summary>Run 4 R7 (K132, K135; M055): an order made by an automation rule's create_work_order action (created_by_rule_run_id names the run).</summary>
    public const string Rule = "rule";

    /// <summary>Run 5 R4 (K229; M066): the one corrective order of an out-of-tolerance calibration approval.</summary>
    public const string Calibration = "calibration";

    public static readonly string[] All = [Request, Manual, Template, FailedStep, Pm, FollowUp, Import, Rule, Calibration];
}

/// <summary>GET /work-orders/asset-search: a live asset of the caller's work_orders.create sites (typed asset code entry, MOB-02-AC4).</summary>
public sealed record AssetSearchItem(Guid Id, string Name, string Tag, string ShortCode, bool SafetyCritical);

public sealed record WorkOrderReasonView(Guid ValueId, string Kind, string Code, string Label, bool Active, bool SystemDefined);

public sealed record AddWorkOrderReason(string? Kind, string? Label);

/// <summary>The three reason lists of spec 5, by the kind name the API uses.</summary>
public static class WorkOrderReasonKinds
{
    public const string Hold = "hold";
    public const string Cancel = "cancel";
    public const string Decline = "decline";

    public static readonly string[] All = [Hold, Cancel, Decline];
}

/// <summary>Run 12 R1d (SAF-35): one warning shown at a start or an assignment: the code, the procedure (when named) and the sentence.</summary>
public sealed record WorkOrderProcedureWarning(string Code, Guid UserId, Guid? DocumentId, string? Identifier, string Message);
