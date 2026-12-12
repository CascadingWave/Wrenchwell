namespace Wrenchwell.Modules.Refrigerant.Contracts;

/// <summary>
/// Run 14 R5 (Functional Spec Refrigerant R5 section 7; REF-48 to REF-58): the events of the round written by the refrigerant module. The
/// generic glue events (records.packeffect.applied, assets.retire.blocked) are the core's (PackRecordR5Events, Assets). Three segments; rows in
/// docs/audit/event-catalog.md "Run 14 R5".
/// </summary>
public static class RefrigerantR5Events
{
    /// <summary>A start record signed: the schedule runs from the follow-up test date (payload appliance, band, follow_up_test_date, activated_on, late).</summary>
    public const string ScheduleStarted = "records.inspectionschedule.started";

    /// <summary>A release record signed (payload start record, band, window, the frozen evidence hash when present).</summary>
    public const string ScheduleReleased = "records.inspectionschedule.released";

    /// <summary>An ALD alert resolved by a person (close reason, run id, repair work order, clock).</summary>
    public const string AlertResolved = "records.aldalert.resolved";

    /// <summary>An EPA submission recorded and signed by the recorder (notice kind, submitted_on, channel, within_request_clock). Never a filing.</summary>
    public const string SubmissionRecorded = "records.epasubmission.recorded";

    /// <summary>A person ran the chronic-leaker batch (site, year, mode, counts, run ids).</summary>
    public const string ChronicBatchRun = "calculations.chronicleaker.batch_run";

    public static readonly string[] All = [ScheduleStarted, ScheduleReleased, AlertResolved, SubmissionRecorded, ChronicBatchRun];
}

/// <summary>Run 14 R5 (spec 2.3, 2.4): the content codes the module names (record types, entry kinds, clock templates, lists, notices).</summary>
public static class RefrigerantR5Values
{
    public const string StartType = "inspection_schedule_start";
    public const string ReleaseType = "inspection_schedule_release";
    public const string InspectionType = "leak_inspection";
    public const string AldAuditType = "ald_audit_record";
    public const string AldCalibrationType = "ald_calibration_record";
    public const string AlertType = "ald_alert";
    public const string PlanType = "retrofit_retirement_plan";
    public const string ReliefType = "plan_relief_request";
    public const string ScheduleExtType = "schedule_extension_request";
    public const string StatementType = "chronic_leaker_report_statement";
    public const string SubmissionType = "epa_submission";
    public const string RetirementType = "appliance_retirement_disposal";

    public static readonly string[] Types =
        [StartType, ReleaseType, InspectionType, AldAuditType, AldCalibrationType, AlertType, PlanType, ReliefType, ScheduleExtType, StatementType, SubmissionType, RetirementType];

    public const string Final = "final";
    public const string Draft = "draft";
    public const string AlertOpen = "open";
    public const string AlertResolved = "resolved";

    public const string KindPlanTrigger = "plan_trigger";
    public const string KindCompletion = "completion";
    public const string KindMethod = "method";
    public const string KindPartNotInspected = "part_not_inspected";
    public const string KindRemoval = "removal";
    public const string KindResolution = "resolution";
    public const string KindEpaResponse = "epa_response";
    public const string KindProcedureStep = "procedure_step";

    public const string Quarterly = "quarterly";
    public const string Annual = "annual";

    public const string ClockPlan = "ref84.plan";
    public const string ClockReliefRequest = "ref84.relief_request";
    public const string ClockScheduleExtension = "ref84.schedule_extension_request";
    public const string ClockSecondRequest = "ref84.second_industrial_request";
    public const string ClockAldCalculation = "ref84.ald_calculation";
    public const string ClockExtensionRequest = "ref84.extension_request";

    public const string MethodsList = "ref_inspection_methods";
    public const string PartsList = "ref_parts_not_inspected_categories";
    public const string TriggerKindsList = "ref_plan_trigger_kinds";
    public const string CloseReasonsList = "ref_alert_close_reasons";
    public const string TriggerRepairNotVerified = "continues_to_leak";
    public const string AldClassItem = "refrigerant_ald";

    public const string ChronicCalculation = "chronic_leaker_annual";
    public const string ChronicShadow = "chronic_leaker_annual_shadow";
    public const string ChronicSetSuffix = "chronic_leaker";
    public const string ChronicFlaggedEvent = "chronic_leaker_flagged";
    public const string ChronicReportClock = "chronic_report";

    public const string CloseCalculated = "calculated";
    public const string CloseRepairedThenCalculated = "repaired_then_calculated";

    public const string NoEpaNotice = "no EPA notice recorded";
    public const string UploadedCopy = "uploaded copy: the official's slot signature attests the copy";
    public const string NotTheRecord = "preview, not the record";
    public const string ModeRecord = "record";
    public const string ModeShadow = "shadow";
}

/// <summary>Run 14 R5 (spec 5): the refusal codes of the round.</summary>
public static class RefrigerantR5Codes
{
    public const string NoPassingFollowup = "no_passing_followup_test";
    public const string ScheduleActive = "schedule_already_active";
    public const string NotAnAld = "not_an_ald";
    public const string AldNotCoupled = "ald_not_coupled";
    public const string RunNotForAppliance = "run_not_for_appliance";
    public const string RunBeforeAlert = "run_before_alert";
    public const string NoteRequired = "note_required";
    public const string AlreadyResolved = "already_resolved";
    public const string YearNotClosed = "year_not_closed";
    public const string RequestExists = "request_exists";
    public const string RequestNumberInvalid = "request_number_invalid";
    public const string LateReasonRequired = "late_reason_required";
    public const string NoRemovalReason = "no_removal_reason";
    public const string TransactionNotForAppliance = "transaction_not_for_appliance";
    public const string TransactionReversed = "transaction_reversed";
    public const string TransactionWrongType = "transaction_wrong_type";
    public const string CategoryNotInList = "category_not_in_list";
    public const string SourceNotFinal = "source_record_not_final";
    public const string ReasonLength = "release_reason_length";
}

// ---------------------------------------------------------------------------------------------------- requests and views

/// <summary>POST /ald-alerts/{recordId}/resolve (spec 5).</summary>
public sealed record ResolveAldAlert(string? CloseReason, Guid? CalcRunId, Guid? RepairWorkOrderId, string? Note);

public sealed record AldAlertResolvedView(Guid AlertId, string Status, string CloseReason, Guid? CalcRunId, Guid? ClockId, string? ClockStatus, Guid? LinkedExceedanceId);

/// <summary>GET /assets/{id}/inspection-schedule (spec 5).</summary>
public sealed record InspectionScheduleView(string State, string? Band, string? SuggestedBand, Guid? StartRecordId, string? FollowUpTestDate, Guid? InstanceId, string? NextDue,
    bool Overdue, string? LastInspection, bool Mothballed, string Text, InspectionWindowView? Window, IReadOnlyList<ReleaseBlockerView> ReleaseBlockers, string? DueState);

public sealed record InspectionWindowView(string Start, string End, IReadOnlyList<InspectionPeriodView> Periods);

public sealed record InspectionPeriodView(string From, string To, int ResultCount, IReadOnlyList<string> States, string Text);

public sealed record ReleaseBlockerView(string Code, IReadOnlyList<Guid> RunIds, string Text);

/// <summary>POST /refrigerant/chronic-leakers/runs (spec 5).</summary>
public sealed record ChronicRunRequest(Guid? SiteId, int? Year, string? Mode);

public sealed record ChronicRunView(Guid SiteId, int Year, string Mode, int Appliances, int Flagged, int NotFlagged, int NotRequired, int Unknown, IReadOnlyList<Guid> RunIds,
    IReadOnlyList<Guid> StatementIds, string Text);

public sealed record ChronicRowView(Guid ApplianceId, string? ApplianceName, string State, string? StateReason, string? AddedLb, string? FullChargeLb, string? Percent, bool Flagged,
    string? ClockDue, Guid? StatementRecordId, bool IsShadow, Guid? RunId);
