using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Wrenchwell.Modules.Reporting.Contracts;

/// <summary>
/// Audit action names of the reporting module (Run 6; digest list (a), A2 + C-03): every name has three segments
/// (reporting.entity.transition) and is listed in docs/audit/event-catalog.md. Round R1 writes the KPI version, target and snapshot
/// events; the others are registered here for the later rounds (R2 to R4) so the registry is complete.
/// </summary>
public static class ReportingEvents
{
    /// <summary>Run 13 R4 (FLT-50-AC3, FL22): a record packet quoted the latest administrator-run audit chain result (never runs the check).</summary>
    public const string TamperResultIncluded = "reporting.packet.tamper_result_included";

    public const string KpiVersionDrafted = "reporting.kpi.version_drafted";
    /// <summary>Run 17 R2 (FX17-14, OR56): a release upgrade corrected the mutable source note of a platform KPI that still held the old text.</summary>
    public const string KpiDefinitionNoteCorrected = "reporting.kpi.definition_note_corrected";
    public const string KpiVersionApproved = "reporting.kpi.version_approved";
    public const string KpiVersionSuperseded = "reporting.kpi.version_superseded";
    public const string KpiTargetSet = "reporting.kpi.target_set";
    public const string AlertSaved = "reporting.alert.saved";
    public const string AlertRetired = "reporting.alert.retired";
    public const string AlertFired = "reporting.alert.fired";
    public const string BudgetSet = "reporting.budget.set";
    public const string BudgetRetired = "reporting.budget.retired";
    public const string SnapshotRecomputed = "reporting.snapshot.recomputed";
    public const string ReportSaved = "reporting.report.saved";
    public const string ReportShared = "reporting.report.shared";
    public const string ReportRetired = "reporting.report.retired";
    public const string DashboardSaved = "reporting.dashboard.saved";
    public const string DashboardRetired = "reporting.dashboard.retired";
    public const string ScheduleCreated = "reporting.schedule.created";
    public const string SchedulePaused = "reporting.schedule.paused";
    public const string ScheduleResumed = "reporting.schedule.resumed";
    public const string ScheduleRetired = "reporting.schedule.retired";
    public const string DeliveryRecorded = "reporting.delivery.recorded";
    public const string ExportCreated = "reporting.export.created";
    public const string PacketCreated = "reporting.packet.created";
    public const string PacketDownloaded = "reporting.packet.downloaded";
    public const string PacketFailed = "reporting.packet.failed";
    public const string PacketCancelled = "reporting.packet.cancelled";

    /// <summary>Run 15 R3 (REC-37): a stored packet re-hashed against its file hash and its manifest (POST /packets/{id}/verify; one row per run).</summary>
    public const string PacketHashesVerified = "reporting.packet.hashes_verified";
    // Run 12 R6 (Developer ruling F991): the assembly trace of the Safety packet kinds (file count and packet hash); reporting.packet.created stays at request (F916)
    public const string PacketAssembled = "reporting.packet.assembled";

    // Run 12 R6 (SAF-70, K-RPT9, D12): a pack switched on registers its dashboard tiles and report definitions once per code, organization and
    // content version, in the switch's transaction (a refused row fails the switch)
    public const string DashboardTileRegistered = "reporting.dashboardtile.registered";
    public const string ReportDefinitionRegistered = "reporting.reportdefinition.registered";

    // Run 7 ONB-R7-8 (RB-16): queued report exports above queue_rows; reporting.export.created is written once, when the job makes the file
    public const string ExportQueued = "reporting.export.queued";
    public const string ExportFailed = "reporting.export.failed";
    public const string ExportCancelled = "reporting.export.cancelled";
    public const string ExportDownloaded = "reporting.export.downloaded";
    public const string ExportExpired = "reporting.export.expired";

    /// <summary>Run 7 fix round 3 FR-R7-1: one per sweep that cleared the stored content of expired exports (counts only, never content).</summary>
    public const string ExportContentCleared = "reporting.export.content_cleared";
    public const string WebhookSubscribed = "reporting.webhook.subscribed";
    public const string WebhookRevoked = "reporting.webhook.revoked";
    public const string WebhookPaused = "reporting.webhook.paused";
    public const string WebhookResumed = "reporting.webhook.resumed";
    public const string WebhookRotated = "reporting.webhook.rotated";
    public const string WebhookRequeued = "reporting.webhook.requeued";
    public const string WebhookEdited = "reporting.webhook.edited";
    public const string WebhookEventDead = "reporting.webhook.event_dead";
    public const string SandboxCreated = "reporting.sandbox.created";
    public const string SandboxReset = "reporting.sandbox.reset";
}

/// <summary>Audit entity types of the reporting module (contract section 1; the audit entity filter list gains them, R 18).</summary>
public static class ReportingEntityTypes
{
    public const string KpiDefinition = "kpi_definition";
    public const string KpiDefinitionVersion = "kpi_definition_version";
    public const string KpiTarget = "kpi_target";
    public const string KpiSnapshot = "kpi_snapshot";
    public const string KpiAlertRule = "kpi_alert_rule";
    public const string ReportBudget = "report_budget";
    public const string SavedReport = "saved_report";
    public const string Dashboard = "dashboard";
    public const string ReportSchedule = "report_schedule";
    public const string Export = "export";
}

/// <summary>The stable problem codes of the reporting routes (contract section 9, plus the R1 clarifications).</summary>
public static class ReportingErrors
{
    public const string ReportSourceForbidden = "report_source_forbidden";
    public const string KpiParameterInvalid = "kpi_parameter_invalid";
    public const string KpiDraftExists = "kpi_draft_exists";
    public const string KpiEffectiveDatePast = "kpi_effective_date_past";
    public const string KpiEffectiveDatePassed = "kpi_effective_date_passed";
    public const string KpiChangeReasonRequired = "kpi_change_reason_required";
    public const string KpiNoChange = "kpi_no_change";
    public const string KpiSelfApproval = "kpi_self_approval";
    public const string KpiVersionNotDraft = "kpi_version_not_draft";
    public const string KpiNoDirection = "kpi_no_direction";
    public const string KpiNotComputed = "kpi_not_computed";
    public const string KpiLiveOnly = "kpi_live_only"; // R2_01: a live-only KPI has no snapshot to recompute
    public const string ScopeNotSupported = "scope_not_supported";
    public const string TargetValueInvalid = "target_value_invalid";
    public const string TargetEffectiveDatePast = "target_effective_date_past";
    public const string SnapshotPeriodOpen = "snapshot_period_open";
    public const string TrendPeriodsInvalid = "trend_periods_invalid";
    public const string ReasonRequired = "reason_required";

    // Run 6 R2a (contract 6): budgets (RPT-27) and catalog reports (RPT-15)
    public const string BudgetAmountInvalid = "budget_amount_invalid";
    public const string BudgetPeriodInvalid = "budget_period_invalid";
    public const string BudgetCategoryInvalid = "budget_category_invalid";
    public const string ReportNotAvailable = "report_not_available";

    // Run 6 R3a builder B3 (contract 0 and 3; orchestrator codes, R3Q4): the catalog, the allow-listed builder and saved reports (RPT-01, RPT-02, RPT-23)
    public const string ColumnUnknown = "column_unknown";
    public const string ColumnCostForbidden = "column_cost_forbidden";
    public const string OperatorInvalid = "operator_invalid";
    public const string FilterValueInvalid = "filter_value_invalid";
    public const string QueryTimeout = "query_timeout";
    public const string DatasetUnknown = "dataset_unknown";
    public const string SpecInvalid = "spec_invalid";
    public const string SpecTooLarge = "spec_too_many_columns";
    public const string SpecGroupInvalid = "spec_group_invalid";
    public const string ReportNameTaken = "report_name_taken";
    public const string ShareTargetInvalid = "share_target_invalid";
    public const string ExportTooLarge = "export_too_large";
    public const string ExportQueueRequired = "export_queue_required";

    // Run 7 ONB-R7-8 (spec section 10): the queued report export
    public const string ExportNotReady = "export_not_ready";
    public const string ExportExpired = "export_expired";
    public const string ExportNotCancellable = "export_not_cancellable";
    public const string ExportRequestInvalid = "export_request_invalid";

    /// <summary>Review fix round 2 (29): an API key (service account) cannot queue an export.</summary>
    public const string ExportQueuePersonOnly = "export_queue_person_only";
}

/// <summary>
/// Run 7 ONB-R7-8: the queued report export (app.report_export_request, spec 3.5 and state table 4.4). The statuses, kinds, job kind
/// and record type are Wrenchwell.Data.Entities.Run7OnboardingValues (M080); these are the service's own names.
/// </summary>
public static class ReportExportValues
{
    /// <summary>file_object.attached_to_type of the stored CSV.</summary>
    public const string AttachedType = "report_export_request";

    /// <summary>Rule reporting.export: the days a ready file is kept (seed data).</summary>
    public const string RetentionDays = "export_retention_days";

    /// <summary>Run 7 fix round 3 FR-R7-1: days after expires_at before the content of an expired export is cleared (rule reporting.export, default 0).</summary>
    public const string ContentClearDays = "content_clear_days";

    // failure_code values (spec 4.4: a needed right lost, the cap changed, the source gone, anything else)
    public const string AccessChanged = "access_changed";
    public const string TooLarge = "export_too_large";
    public const string SourceUnavailable = "source_unavailable";
    public const string ExportFailed = "export_failed";
}

/// <summary>POST /reports/exports (E-12): a saved report or a catalog report code, and the filter as the viewer's query values.</summary>
public sealed record ReportExportRequestBody(Guid? SavedReportId, string? ReportCode, Guid? SiteId, JsonObject? Filter);

/// <summary>A queued report export as its requester sees it (E-13, E-14).</summary>
public sealed record ReportExportView(
    Guid Id, string State, string ReportKind, string? ReportCode, Guid? SavedReportId, string Title, int? RowCount, DateTimeOffset RequestedAt, DateTimeOffset? FinishedAt,
    DateTimeOffset? ExpiresAt, string? FailureCode, string? Message, string? FileLink);

/// <summary>Notification types of the reporting module (platform.notification_type, seeded from system-seed.json).</summary>
public static class ReportingNotificationTypes
{
    /// <summary>A KPI definition draft waits for a different person's approval (in-app and enqueued email to reports.approve holders, never the drafter).</summary>
    public const string KpiDraftPending = "kpi_draft_pending";
}

/// <summary>Rule data of the reporting module (system-seed.json rule_sets; every value an orchestrator default, to confirm).</summary>
public static class ReportingRules
{
    public const string RagSet = "reporting.rag";
    public const string AmberBandPct = "amber_band_pct";
    public const string SnapshotSet = "reporting.snapshot";
    public const string SnapshotHour = "hour";
    public const string CatchupDays = "catchup_days";
    public const string RepairDays = "repair_days";
    public const string TrendSet = "reporting.trend";
    public const string TrendPeriods = "periods";
    public const string TrendMaxPeriods = "max_periods";
    public const string ParameterSet = "reporting.kpi_parameters";
}

/// <summary>The data source a report or KPI declares: the area and verb a caller must hold at a site to see its rows there (D3).</summary>
public sealed record ReportSource(string Area, string Verb, bool NeedsCost = false, bool NeedsPrices = false);

/// <summary>An explicit principal for the gate (a schedule recipient, R4); null means the caller of the request.</summary>
public sealed record ReportPrincipal(Guid UserId);

/// <summary>
/// The answer of the one gate: <see cref="Sites"/> null = every site; cost columns only when <see cref="CostAllowed"/> (work_orders.view_costs
/// at every site in scope, never a service account); purchasing prices only when <see cref="PricesAllowed"/> (K250).
/// </summary>
public sealed record DatasetScope(IReadOnlySet<Guid>? Sites, bool CostAllowed, bool PricesAllowed, bool IsServiceAccount, bool AllSitesVisible)
{
    public bool Covers(Guid siteId) => Sites is null || Sites.Contains(siteId);
}

/// <summary>The server's access decision for the caller (GET /api/v1/reports/access; the client never re-derives it).</summary>
/// <remarks><see cref="Recompute"/> = reports.administer (snapshot recompute); <see cref="ExportCsv"/> = reports.export (the CSV routes arrive in R3).</remarks>
/// <remarks>Run 6 R2 (K309): <see cref="Budgets"/> = reports.administer AND work_orders.view_costs at one site or more (never a service account).</remarks>
/// <remarks>Run 6 R3a (K320, menu): <see cref="Operations"/> = the operations-page rule (K317); <see cref="Create"/> = reports.create (builder, custom dashboards); <see cref="Alerts"/> = reports.edit.</remarks>
public sealed record ReportAccessView(bool Dashboards, bool Catalog, bool DraftKpi, bool ApproveKpi, bool EditTargets, bool Export, string ViewCosts, bool Recompute, bool ExportCsv,
    bool Budgets = false, bool Operations = false, bool Create = false, bool Alerts = false);

/// <summary>
/// The one reporting gate (Addendum D3, RPT-05): every dataset, KPI value, trend and target read goes through it. Requires reports.view plus
/// the source verb; a source verb held at no site is 403 report_source_forbidden.
/// </summary>
public interface IReportAccess
{
    Task<DatasetScope> ScopeAsync(ReportSource source, ReportPrincipal? principal, CancellationToken ct = default);

    Task<ReportAccessView> DecisionAsync(CancellationToken ct = default);
}

/// <summary>The version of a KPI definition in force on a date (K282) for later rounds (tiles, alerts, schedules).</summary>
public sealed record KpiVersionInForce(string Code, int VersionNo, DateOnly EffectiveFrom, DateOnly? EffectiveTo, string FormulaText, string InclusionRules, string TimeBasis,
    JsonObject Parameters);

/// <summary>Read access to the KPI library for the later rounds (R2 to R4).</summary>
public interface IKpiLibrary
{
    Task<KpiVersionInForce?> InForceAsync(string code, DateOnly date, CancellationToken ct = default);
}

// ------------------------------------------------------------------------------------------------ request bodies

public sealed record KpiPreviewBody(JsonObject? Parameters);

public sealed record KpiDraftBody(JsonObject? Parameters, DateOnly? EffectiveFrom, string? ChangeReason, string? Citation);

public sealed record KpiApproveBody(int? RowVersion);

public sealed record KpiReasonBody(string? Reason);

public sealed record KpiTargetBody(string? KpiCode, Guid? SiteId, Guid? AssetClassId, decimal? Value, DateOnly? EffectiveFrom, string? Note);

public sealed record KpiRecomputeBody(Guid? SiteId, string? PeriodKind, DateOnly? PeriodStart, string? Reason);

// ------------------------------------------------------------------------------------------------ views (camelCase JSON)

public sealed record KpiTextView(string FormulaText, string InclusionRules, string TimeBasis);

public sealed record KpiCurrentView(int VersionNo, DateOnly EffectiveFrom, string FormulaText, string InclusionRules, string TimeBasis, string? Citation);

public sealed record KpiPendingView(int VersionNo, Guid CreatedBy, string? CreatedByName, DateTimeOffset CreatedAt, DateOnly EffectiveFrom);

/// <summary>A target summary; <see cref="Rag"/> on | near | off, or null when there is no value to judge.</summary>
public sealed record KpiTargetSummary(decimal Value, string Direction, Guid? SiteId, string? Rag, string? RagText);

/// <summary>
/// One declared parameter of a KPI as the draft and settings forms render it (the server's decision; the client never re-derives bounds):
/// <see cref="Kind"/> int | decimal | bool | choice | int_list | text_list; <see cref="Min"/>/<see cref="Max"/> the structural floor and the
/// rule-data bounds (reporting.kpi_parameters; for a list they bound each item); <see cref="MaxItems"/> the list length bound;
/// <see cref="DefaultValue"/> the value of the version in force (null when none); <see cref="NeedsCost"/> a cost figure (shown and drafted only
/// with the cost right).
/// </summary>
public sealed record KpiParamSchemaView(string Name, string Kind, decimal? Min, decimal? Max, IReadOnlyList<string>? Choices, JsonNode? DefaultValue, bool NeedsCost,
    bool Nullable, decimal? MaxItems);

/// <summary>
/// The latest current DAY snapshot of the caller's scope (the tenant roll-up row only when the caller sees every site, else the sum of the
/// visible site rows, as the trend). <see cref="Value"/> is ABSENT when null (no figure, or a cost KPI without the cost right: reasonCode restricted).
/// </summary>
public sealed record KpiLatestView(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Value,
    string? ReasonCode,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    DateTimeOffset AsOf,
    int VersionNo,
    string ScopeLabel,
    // Run 6 R2a (RPT-08 AC6, AC4): the excluded counts by reason, the server-built line and the mixed-rules marker of a roll-up across versions
    JsonObject? Excluded = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExcludedText = null,
    bool MixedRules = false);

public sealed record KpiListItem(string Code, string Name, string Family, string Unit, string Direction, string Grain, bool NeedsCost, bool Computed, KpiCurrentView? Current,
    KpiPendingView? PendingDraft, KpiTargetSummary? Target, IReadOnlyList<KpiParamSchemaView> ParameterSchema, KpiLatestView? Latest);

public sealed record KpiVersionView(int VersionNo, string Status, JsonObject Parameters, string FormulaText, string InclusionRules, string TimeBasis, DateOnly EffectiveFrom,
    DateOnly? EffectiveTo, string? ChangeReason, string? Citation, Guid CreatedBy, string? CreatedByName, DateTimeOffset CreatedAt, Guid? ApprovedBy, string? ApprovedByName,
    DateTimeOffset? ApprovedAt, string? SupersededReason, string? SupersededNote, int RowVersion, IReadOnlyList<string> Actions, string? DisabledReason);

public sealed record KpiDefinitionView(string Code, string Name, string Family, string Unit, string Direction, string Grain, bool NeedsCost, bool Computed, string? SourceNote,
    string SourceArea, string SourceVerb, KpiCurrentView? Current, IReadOnlyList<KpiVersionView> Versions, IReadOnlyList<KpiParamSchemaView> ParameterSchema);

public sealed record KpiSettingVersionView(int VersionNo, JsonObject Parameters, DateOnly EffectiveFrom, string Text, Guid? CreatedBy = null, string? CreatedByName = null,
    DateTimeOffset? CreatedAt = null);

/// <summary>A setting (RPT-13). Settings are live definitions, not a snapshot: <see cref="Live"/> is always true and there is no as-of. Cost parameters are absent without the cost right.</summary>
public sealed record KpiSettingView(string Key, string KpiCode, KpiSettingVersionView? InForce, KpiSettingVersionView? Pending, bool Live = true);

public sealed record KpiTargetView(Guid Id, string KpiCode, string KpiName, Guid? SiteId, string? SiteName, decimal Value, string Direction, DateOnly EffectiveFrom,
    DateOnly? EffectiveTo, string? Note, Guid SetBy, string? SetByName, DateTimeOffset SetAt, int RowVersion, string? Rag, string? RagText);

/// <summary>
/// One trend period. <see cref="Value"/>, <see cref="Numerator"/> and <see cref="Denominator"/> are ABSENT from the JSON when null (a cost
/// KPI the caller may not see carries reasonCode restricted and no figure, never 0).
/// </summary>
public sealed record KpiTrendPoint(
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Value,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Numerator,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Denominator,
    string? ReasonCode,
    int? VersionNo,
    DateTimeOffset? ComputedAt,
    JsonObject? Excluded,
    string? Rag,
    string? RagText,
    // G4 (CSE-R6-02): the displayed definition of the period when it differs by period (pm.compliance: the PM KPI definition versions applied)
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DefinitionText = null);

public sealed record KpiTrendTarget(decimal Value, Guid? SiteId, DateOnly EffectiveFrom, DateOnly? EffectiveTo);

public sealed record KpiDefinitionMarker(int VersionNo, DateOnly From, string Label);

public sealed record KpiTrendView(string Code, string PeriodKind, Guid? SiteId, DateTimeOffset? AsOf, IReadOnlyList<KpiTrendPoint> Points, IReadOnlyList<KpiTrendTarget> Target,
    IReadOnlyList<KpiDefinitionMarker> DefinitionMarkers, string ScopeLabel, bool Restricted,
    bool MixedRules = false); // Run 6 R2a (RPT-08 AC4, C-04): true when the window's points carry more than one definition version

/// <summary>A live value (the open period, "Live", no as-of). Figures absent when restricted.</summary>
public sealed record KpiLiveView(
    string Code,
    Guid? SiteId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Value,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Numerator,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Denominator,
    string? ReasonCode,
    int VersionNo,
    JsonObject Excluded,
    string ScopeLabel,
    bool Live,
    DateTimeOffset ComputedAt,
    // Run 6 R2a: the server-built excluded line, the breakdown (per bucket, kind or group), a live list (bad actors; never a cost field) and the
    // MTBF failure count; figures, breakdown and list are absent when restricted
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExcludedText = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonObject? Breakdown = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonArray? Items = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? FailureCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DefinitionText = null); // G4 (CSE-R6-02), as KpiTrendPoint

public sealed record KpiSnapshotView(
    Guid Id,
    string Code,
    string ScopeKind,
    Guid? SiteId,
    string PeriodKind,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Value,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Numerator,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Denominator,
    string? ReasonCode,
    int VersionNo,
    DateTimeOffset ComputedAt,
    string? ComputeReason,
    Guid? SupersedesId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DefinitionText = null); // G4 (CSE-R6-02), as KpiTrendPoint

/// <summary>The result of one snapshot job run for an organization.</summary>
public sealed record KpiSnapshotRunResult(bool LockTaken, int Written, int Repaired);

/// <summary>Run 15 R3 (REC-37, spec 4.5): the answer of POST /packets/{id}/verify (as the export verify, PLT24-AC5): a failed entry is named in mismatches.</summary>
public sealed record PacketHashCheck(bool Passed, int FilesChecked, IReadOnlyList<string> Mismatches);
