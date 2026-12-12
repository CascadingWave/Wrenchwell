namespace Wrenchwell.Modules.Scheduling.Contracts;

// Run 4 R4 (PMS-20, PMS-04, PMS-05, PMS-17, PMS-18; R3 leftovers K47-K56; forks in dev_scratch\briefs\r4_forks.md K57-K61).

/// <summary>A part line of a PM definition (pm_part_line; copied onto the generated order only at generation; PMS-17, K60). Id null = new line; omitted line = retired.</summary>
public sealed record PmPartLineInput(Guid? Id, string? ItemCode, string? Description, decimal? Quantity, string? Unit, Guid? PartId = null); // Run 5 R2: picked from the catalogue (PMS-17)

public sealed record PmPartLineView(Guid Id, int LineNo, string? ItemCode, string Description, decimal Quantity, string Unit, Guid? PartId = null);

/// <summary>Values of pm_schedule.exclusion_roll (PLN-08, K52).</summary>
public static class PmExclusionRolls
{
    public const string Forward = "forward";
    public const string Back = "back";
    public const string None = "none";
    public static readonly string[] All = [Forward, Back, None];
}

/// <summary>pm_cycle.cancel_cause values (K48, K53; order_declined since M058).</summary>
public static class PmCancelCauses
{
    public const string OrderCancelled = "order_cancelled";

    /// <summary>Review fix round 1 (F2, M058): the generated order was declined (pending_approval -> declined) through the same cancel path.</summary>
    public const string OrderDeclined = "order_declined";
    public const string RetiredCancelled = "retired_cancelled";
    public const string RetiredConverted = "retired_converted";
    public const string SkippedGroup = "skipped_group";
}

/// <summary>
/// The Run 5 parts seam (spec 12, Addendum D12/D22, K51): Scheduling calls it at generation (part lines), suspend, retire, reschedule and release.
/// Hosting registers <c>NoPmPartsEvents</c> (does nothing) until Run 5; tests swap in a recording adapter. Not audit events, not notifications.
/// </summary>
public interface IPmPartsEvents
{
    Task PartsPlannedAsync(PartsPlanned e, CancellationToken ct = default);
    Task PmSuspendedAsync(PmInstancesChanged e, CancellationToken ct = default);
    Task PmRetiredAsync(PmInstancesChanged e, CancellationToken ct = default);
    Task PmRescheduledAsync(PmRescheduled e, CancellationToken ct = default);
    Task OrderReleasedAsync(PmOrderReleased e, CancellationToken ct = default);
}

public sealed record PartsPlannedLine(string? ItemCode, string Description, decimal Quantity, string Unit);

/// <summary>wo.parts_planned: the generated order and the part lines copied onto it.</summary>
public sealed record PartsPlanned(Guid OrgId, Guid PmScheduleId, Guid InstanceId, Guid CycleId, Guid WorkOrderId, DateOnly DueLocalDate, IReadOnlyList<PartsPlannedLine> Lines);

/// <summary>pm.suspended / pm.retired: the PM and the affected instances; Cause = manual | asset_status | retire.</summary>
public sealed record PmInstancesChanged(Guid OrgId, Guid PmScheduleId, IReadOnlyList<Guid> InstanceIds, string Cause);

/// <summary>pm.rescheduled: an instance's next due moved (resume, exclusion roll, corrected completion, zone change); Cause names which.</summary>
public sealed record PmRescheduled(Guid OrgId, Guid PmScheduleId, Guid InstanceId, DateOnly? OldDue, DateOnly? NewDue, string Cause);

/// <summary>wo.skipped / wo.cancelled: the order's planned parts are released; Cause = skipped | cancelled.</summary>
public sealed record PmOrderReleased(Guid OrgId, Guid PmScheduleId, Guid InstanceId, Guid CycleId, Guid WorkOrderId, string Cause);

/// <summary>
/// The condition-trigger seam (PMS-05 AC5, PMS-06 recorded here, Addendum D8): no implementation in Run 4 (a structural test asserts none exists).
/// </summary>
public interface IPmConditionTrigger
{
    string Code { get; }
    Task<bool> IsMetAsync(Guid instanceId, CancellationToken ct = default);
}

/// <summary>One meter trigger's forecast panel row (spec 7.11, K58). Forecast is labelled and never the due test.</summary>
public sealed record PmMeterForecast(Guid TriggerId, Guid MeterId, string MeterName, string Unit, Guid InstanceId, string? AssetLabel, decimal? LastCompletionValue,
    decimal Interval, decimal NextDueValue, decimal? CurrentValue, DateTimeOffset? CurrentAt, decimal? RatePerDay, DateOnly? ForecastDate, string SiteTzId,
    bool EnoughData, int FlaggedReadings, int EpochNo, Guid? AssetId = null);

/// <summary>One parts demand row over the look-ahead (spec 7.10, K60). Stock is "not_tracked" until Run 5.</summary>
public sealed record PmPartsForecastItem(string? ItemCode, string Description, string Unit, decimal Quantity, int Cycles, DateOnly FirstDue,
    string? SiteTzId = null, // R4c: the zone of FirstDue when every cycle of the item shares one zone, else null
    // Run 5 R3 (PMS-17, INV-19, D15): the stock side for a catalogue part - available now and on order at the cycles' sites, the shortage,
    // and the state enough | covered_by_order | short | unknown (a text line is unknown: not checked)
    Guid? PartId = null, decimal? Available = null, decimal? OnOrder = null, decimal? Shortage = null, string State = "unknown");

public sealed record PmPartsForecast(IReadOnlyList<PmPartsForecastItem> Items, string Stock, int Days);

/// <summary>An import row error (line is the 1-based CSV line including the header line).</summary>
public sealed record PmImportError(int Line, string? Field, string Reason);

/// <summary>Dry-run report (preview writes nothing but the batch row) and the commit result (K61).</summary>
public sealed record PmImportReport(Guid BatchId, string State, int Rows, int Creates, int Updates, int Unchanged, int Proposals, IReadOnlyList<PmImportError> Errors,
    IReadOnlyList<string>? PendingApproval = null);

/// <summary>
/// The fixed allow-list of event codes a PM event trigger may listen to (PMS-05, Addendum D8, K59), each mapped to an EXISTING audit event name.
/// One registry shared later with the rule engine. Admin-defined free events are not allowed (contradiction C6).
/// Omitted because no audit event exists today: meter reading threshold crossed (listed for Owner). Inspection failed added in R5 (K84).
/// </summary>
public static class PmEventCodes
{
    public const string AssetStatusChanged = "asset_status_changed";
    public const string WorkOrderCompleted = "work_order_completed";
    public const string ChecklistStepFailed = "checklist_step_failed";
    public const string RequestConverted = "request_converted";
    public const string InspectionFailed = "inspection_failed"; // R5 (K84)
    public const string AssetCheckedOut = "asset_checked_out"; // Run 9 R1b (PEN-11): "on next use"
    public const string CalculationEvent = "calculation_event"; // Run 9 R1b (AM-03): a calculation crossed a declared event (params eventName narrows it)
    public const string DocumentRevisionApproved = "document_revision_approved"; // Run 12 R3 (F509): a procedure revision approved
    public const string LockoutRecordOpened = "lockout_record_opened"; // Run 12 R3 (F509): a lockout record opened (the pack record created)
    public const string WorkOrderPinned = "work_order_pinned"; // Run 12 R3 (F509): a procedure pinned to a work order at acknowledgment
    public const string AssetCreated = "asset_created"; // Run 12 R4 (SAF-59-AC3, spec 2): a new asset (the legacy asset.created)
    public const string AssetAltered = "asset_altered"; // Run 12 R4 (SAF-59-AC3): a person recorded that the asset was altered
    public const string PackRecordCreated = "pack_record_created"; // Run 12 R4 (SAF-36-AC4): a pack record created (templates filter by record type)
    public const string PackRecordSigned = "pack_record_signed"; // Run 13 R3 (FLT-35, spec 4, PEN07): a pack record's final signature (completion_sources)
    public const string CalibrationApproved = "calibration_approved"; // Run 15 R7 (FDA-36, O4, RC17): a calibration record approved (PEN07)

    /// <summary>
    /// Event code to the existing audit event name it listens to. Run 9 R1b: the codes shared with ClockEventCodes (Work.Contracts) map to the
    /// same audit action (one owner per fact; the structural allow-list test PEN07 fails the build when they disagree).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> AuditEventOf = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [AssetStatusChanged] = "asset.status_changed",
        [WorkOrderCompleted] = "workorders.workorder.completed",
        [ChecklistStepFailed] = "checklists.step.failed",
        [RequestConverted] = "requests.request.converted",
        [InspectionFailed] = SchedulingEvents.InspectionFailed, // R5 (K84): inspections exist now (the registry literal lives only in SchedulingEvents)
        [AssetCheckedOut] = "assets.custody.checked_out", // Run 9 R1b (PEN-11, SAF-K1-29)
        [CalculationEvent] = "calculations.event.emitted", // Run 9 R1b (AM-03)
        [DocumentRevisionApproved] = "assets.documentrevision.approved", // Run 12 R3 (F509, SAF-25)
        [LockoutRecordOpened] = "records.packrecord.created", // Run 12 R3 (F509, SAF-26)
        [WorkOrderPinned] = "assets.documentpin.moved", // Run 12 R3 (F509, SAF-26)
        [AssetCreated] = "asset.created", // Run 12 R4 (SAF-59-AC3; V1)
        [AssetAltered] = "assets.asset.altered_recorded", // Run 12 R4 (SAF-59-AC3; V1)
        [PackRecordCreated] = "records.packrecord.created", // Run 12 R4 (SAF-36-AC4; V1)
        [PackRecordSigned] = "records.packsignature.signed", // Run 13 R3 (FLT-35, PEN07)
        [CalibrationApproved] = Wrenchwell.Modules.Inventory.Contracts.InventoryEvents.CalibrationApproved, // Run 15 R7 (O4, PEN07): the one literal lives in InventoryEvents
    };

    public static bool IsAllowed(string? code) => code is not null && AuditEventOf.ContainsKey(code);
}

// ---------------------------------------------------------------------------- R4 builder additions (reported at Gate 4)

/// <summary>Meter trigger params (camelCase JSON keys of PmTriggerInput.Params, K63) and the count-from values (spec 5.2).</summary>
public static class PmMeterParams
{
    public const string MeterId = "meterId";
    public const string IntervalValue = "intervalValue";
    public const string CountFrom = "countFrom";
    public const string LeadValue = "leadValue";
    public const string SuppressWhileOpen = "suppressWhileOpen";
    public const string CountFromActualReading = "actual_reading";
    public const string CountFromDueValue = "due_value";
    public static readonly string[] Keys = [MeterId, IntervalValue, CountFrom, LeadValue, SuppressWhileOpen];
    public static readonly string[] CountFromValues = [CountFromActualReading, CountFromDueValue];
}

/// <summary>Event trigger params (K63).</summary>
public static class PmEventParams
{
    public const string EventCode = "eventCode";

    /// <summary>Run 9 R1b (AM-03): with calculation_event only, the calculation event name the trigger listens to (absent = every calculation event).</summary>
    public const string EventName = "eventName";

    public static readonly string[] Keys = [EventCode, EventName];
}

/// <summary>A server-written CSV file (PM export and the import template, K61; Run 6 R3a CO-R6-6: streamed by CsvStreamWriter, the rows read lazily).</summary>
public sealed record PmCsvFile(Wrenchwell.SharedKernel.CsvStream File, int Rows);

/// <summary>Meter forecast, parts forecast and the skipped task group (K53, K58, K60): scheduling.view / scheduling.edit, site scope (404 outside).</summary>
public interface IPmPlanning
{
    Task<IReadOnlyList<PmMeterForecast>> MeterForecastAsync(Guid pmScheduleId, CancellationToken ct = default);

    Task<PmPartsForecast> PartsForecastAsync(int days, CancellationToken ct = default);

    Task<PmScheduleView> SkipGroupAsync(Guid cycleId, SkipPmCycle request, CancellationToken ct = default);
}

/// <summary>PM CSV export, template, import preview (dry run: only the batch row is written) and all-or-nothing commit (K61).</summary>
public interface IPmImportExport
{
    /// <summary>
    /// The CSV of the PMs the list's filters select: q, state and regulated as on the list; with no state the list screen's default
    /// (<see cref="PmStates.ListDefault"/>: draft, active, suspended; retired left out); state=all (<see cref="PmStates.AnyState"/>) exports every state.
    /// </summary>
    Task<PmCsvFile> ExportAsync(string? state, string? q, bool? regulated = null, CancellationToken ct = default);

    PmCsvFile Template();

    Task<PmImportReport> PreviewAsync(string? fileName, byte[] content, CancellationToken ct = default);

    Task<PmImportReport> CommitAsync(Guid batchId, CancellationToken ct = default);

    /// <summary>
    /// Run 7 ONB-R7-7 (RB-18): the failed rows of the caller's own preview as CSV (the file's own headers plus row_number and error, BOM, CRLF,
    /// every cell neutralised), kept with the batch. Another person's batch, a batch with no failed row and another organization's id: 404.
    /// </summary>
    Task<PmImportErrorFile> ErrorFileAsync(Guid batchId, CancellationToken ct = default);
}

/// <summary>Run 7 ONB-R7-7: the stored PM import error file.</summary>
public sealed record PmImportErrorFile(byte[] Content, string FileName);
