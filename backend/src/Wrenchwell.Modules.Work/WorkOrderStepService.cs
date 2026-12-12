using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Meters.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The steps of a work order (Run 3 R4a: WOM-13, WOM-14; Functional Spec Checklists v1 sections 5, 5.1 ST1-ST6, 5.2, 7;
/// contract F55, F56, F57). Each result is its own call (progress survives a reload), idempotent by the client operation id
/// (the pipeline replays the stored answer). Recording needs work_orders.execute and either holding the order or
/// work_orders.assign at its site (a supervisor); a signature step answers 409 signature_required here and is signed through
/// POST /signatures (R4b SignatureService, which records the step in the same transaction); after Completed no step changes (409 step_locked) and after Closed the database seals the rows. A failed step
/// notifies the people the template names (spec 7.5) and offers a follow-up order through the one creation routine (7.4).
/// </summary>
public sealed class WorkOrderStepService(
    AppDbContext db,
    IAuditWriter audit,
    WorkAccess access,
    IActorContext actor,
    IClock clock,
    WorkOrderService orders,
    WorkOrderNotices notices,
    IStepMeterReadings meters,
    IImageCleaner images,
    IFileService files,
    INotifier notifier,
    ILogger<WorkOrderStepService> log,
    ICalculationRunner calculations,
    Wrenchwell.Modules.Inventory.Contracts.IInstrumentCalibration calibration, // Run 9 R6 (PEN-45): the calibration status of a named instrument
    Wrenchwell.Modules.Assets.Contracts.IOutOfServiceService outOfService, // Run 12 R4 (F528): out of service by a failed item or a step limit
    IRefusalAudit refusals, // Run 12 R4 (S27): the person-only refusal row in its own unit
    Wrenchwell.Modules.Notifications.Contracts.IAudienceNotifier audience, // Run 15 R5 (FDA-07, FDA-11; F1625): the skip notice to its type's audience
    WorkFailureObservers observers, // Run 15 R7 (FDA-33, FDA-35; RC8): the failure and instrument observers, each in a savepoint
    Wrenchwell.Modules.Config.Contracts.IPackSwitches packs) // Run 15 R7 (FDA-41): an offer's record type whose pack is off at the site is left out
{
    public const string StepFailedNotice = "checklist_step_failed";
    public const string FollowUpNotice = "work_order_follow_up_created";
    private const string StepEntity = "Step";
    private const string PhotoAttachmentType = "work_order_step";
    private const int NoteMax = 2000;
    private const int LateReasonMax = 500;
    private const int FollowUpTitleMax = 200;
    private const int FollowUpDescriptionMax = 4000;
    private const int Conflict = 409;
    private const int Unprocessable = 422;

    // ------------------------------------------------------------------------------------------------ read (C5)

    public async Task<WorkOrderStepsView> StepsAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var steps = await db.Set<WorkOrderStep>().AsNoTracking().Where(s => s.WorkOrderId == w.Id).OrderBy(s => s.Sequence).ToListAsync(ct);
        var views = await ViewsAsync(steps, ct);
        var lines = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                           join a in db.Set<Asset>().AsNoTracking() on l.AssetId equals a.Id
                           where l.WorkOrderId == w.Id && l.RemovedAt == null // R5a F72: a removed line (never with steps) is not grouped
                           orderby l.Sequence
                           select new { l.Id, l.AssetId, a.Name, a.Tag }).ToListAsync(ct);
        var groups = new List<WorkOrderStepGroup>();
        var orderLevel = views.Where(v => v.WorkOrderAssetId is null).ToList();
        if (orderLevel.Count > 0) groups.Add(new WorkOrderStepGroup(null, null, null, null, Progress(orderLevel), orderLevel));
        foreach (var line in lines)
        {
            var mine = views.Where(v => v.WorkOrderAssetId == line.Id).ToList();
            if (mine.Count > 0) groups.Add(new WorkOrderStepGroup(line.Id, line.AssetId, line.Name, line.Tag, Progress(mine), mine));
        }

        return new WorkOrderStepsView(w.Id, Progress(views), groups);
    }

    private static StepProgress Progress(IReadOnlyCollection<WorkOrderStepView> steps) => new(steps.Count(s => s.Result != StepResults.Pending), steps.Count);

    // ------------------------------------------------------------------------------------------------ record (ST1, ST2, ST3, ST5)

    public async Task<WorkOrderStepView> RecordAsync(Guid workOrderId, Guid stepId, RecordStepRequest req, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var step = await db.Set<WorkOrderStep>().SingleOrDefaultAsync(s => s.Id == stepId && s.WorkOrderId == w.Id, ct) ?? throw new NotFoundException(StepEntity);
        await EnsurePersonForOutOfServiceAsync(w, step, ct);
        await EnsureMayRecordAsync(w, ct);
        if (step.StepType == ChecklistStepTypes.Calculated)
        {
            // Run 9 R1b (PEN-07-AC4): the value of a calculated step is the stored calculation run's result, never typed
            throw new CodedException(Unprocessable, ChecklistCodes.StepValueReadOnly, "This step is calculated from other steps; enter those readings instead.");
        }

        var result = req.Result?.Trim();
        if (string.IsNullOrEmpty(result) || !StepResults.Recordable.Contains(result)) throw new ValidationException("result", "Choose the result.");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != step.RowVersion) throw new ConcurrencyException((await ViewsAsync([step], ct))[0]);
        // review fix cluster E (fixitems_r4 4): a step of a pack template whose pack step says skippable false is never skipped
        if (result == StepResults.Skipped && await PackStepNotSkippableAsync(step, ct))
        {
            throw new CodedException(Unprocessable, ChecklistCodes.StepNotSkippable, "This step cannot be skipped. Record it as passed or failed.");
        }

        // Run 15 R5 (FDA-11, spec Pack D R5 3.5): a signature step of a pack template whose pack step says skippable true may be skipped with a
        // reason here (the signature itself stays the person's act through POST /signatures); every other signature step answers signature_required
        var rulesType = step.StepType == ChecklistStepTypes.Signature && result == StepResults.Skipped && await PackStepSkippableAsync(step, ct)
            ? ChecklistStepTypes.Check : step.StepType;
        if (StepResultRules.RecordRefusal(w.Status, step.BeforeStart, rulesType) is { } refusal)
        {
            // Run 9 R6 (PEN-45-AC6): a closed order's step is corrected only by an addendum (the refusal says so)
            if (refusal == ChecklistCodes.StepLocked && w.Status == WorkOrderStatuses.Closed) throw new CodedException(Conflict, refusal, WorkR6Codes.ClosedStepText);
            // R6a F99 (spec 11): the first result on a ready order with nothing to acknowledge performs the start implicitly
            if (refusal != ChecklistCodes.NotInProgress || !await orders.TryImplicitStartAsync(w.Id, ct)) throw Refused(refusal);
        }

        if (step.Result != StepResults.Pending && step.CompletedBy != access.ActorId && !access.IsSystem
            && !await access.HasForSiteAsync(Areas.WorkOrders, Actions.Assign, w.SiteId, ct))
        {
            throw new CodedException(StatusCodesForbidden, ChecklistCodes.NotYourStep, "Only the person who recorded this step, or a supervisor, can change it.");
        }

        var photoIds = (req.PhotoIds ?? []).Distinct().ToList();
        var photos = photoIds.Count == 0 ? 0 : await db.Set<WorkOrderAttachment>().CountAsync(a => a.StepId == step.Id && photoIds.Contains(a.Id), ct);
        if (photos != photoIds.Count) throw new ValidationException("photoIds", "A photo was not found on this step. Add it again.");
        var outcome = StepResultRules.Evaluate(WorkOrderService.Snapshot(step), new StepInput(result, req.Value, req.ChoiceValue, photos, req.SkipReason));
        if (outcome.Errors.Count > 0) throw new ValidationException(new Dictionary<string, string[]>(outcome.Errors));
        var note = WorkOrderService.Clean(req.Note);
        if (note is { Length: > NoteMax }) throw new ValidationException("note", $"Keep the note to {NoteMax} characters.");
        // Run 13b R3 (HR20, HCF-44-AC1): a reading outside its limit on a step that asks for a note needs one; nothing is stored without it
        if (step.StepType == ChecklistStepTypes.Number && outcome.OutOfTolerance
            && ChecklistReadingRules.NoteMissing(await db.Set<ChecklistTemplateStep>().AsNoTracking().Where(t => t.Id == step.SourceStepId).Select(t => t.NoteRequiredOnRange).SingleOrDefaultAsync(ct),
                true, note))
        {
            throw new CodedException(Unprocessable, ChecklistReadingRules.NoteRequiredOnRange, "The reading is outside your range: add a note saying why.",
                new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["note"] = ["The reading is outside your range: add a note saying why."] } });
        }
        if (WorkOrderService.Clean(req.LateReason) is { Length: > LateReasonMax }) throw new ValidationException("lateReason", $"Keep the reason to {LateReasonMax} characters.");
        var timing = await orders.StepTimingAsync(req.OccurredAt, req.LateReason, ct);
        var instrument = await InstrumentAsync(step, req, ct); // Run 9 R6 (PEN-45-AC2): validated before anything is stored
        var readingUnit = ReadingUnit(step, req.Unit, outcome.Result); // Run 15 R6 (Developer F1690): before anything is stored

        var old = new
        {
            result = step.Result, value_text = step.ValueText, value_number = step.ValueNumber, choice_value = step.ChoiceValue, out_of_tolerance = step.OutOfTolerance,
            note = step.Note, skip_reason = step.SkipReason, completed_by = step.CompletedBy, occurred_at = step.OccurredAt, unit = step.Unit,
        };
        var unitCorrected = readingUnit is not null && step.Unit is not null && !string.Equals(readingUnit, step.Unit, StringComparison.Ordinal); // FX16-31
        var wasPending = step.Result == StepResults.Pending;
        var wasFailed = step.Result == StepResults.Failed;
        var pick = step.StepType == ChecklistStepTypes.PickList;
        step.Result = outcome.Result;
        step.ValueText = pick ? null : outcome.ValueText;
        step.ChoiceValue = pick ? outcome.ValueText : null;
        step.ValueNumber = outcome.ValueNumber;
        step.OutOfTolerance = outcome.OutOfTolerance;
        step.Note = note;
        step.SkipReason = outcome.Result == StepResults.Skipped ? req.SkipReason!.Trim() : null;
        step.CompletedBy = Me;
        step.OccurredAt = timing.Occurred;
        step.RecordedAt = clock.UtcNow;
        step.LateEntry = timing.Late;
        step.LateReason = timing.LateReason;
        if (readingUnit is not null) step.Unit = readingUnit; // Run 15 R6 (Developer F1690): stored only on a number step that had none
        var wasOutOfTolerance = old.out_of_tolerance;
        var instrumentChanged = instrument is not null && (instrument.Value.Id != step.InstrumentAssetId || instrument.Value.Reason != step.InstrumentReason);
        if (instrument is { } named)
        {
            step.InstrumentAssetId = named.Id;
            step.InstrumentReason = named.Reason;
        }

        await db.SaveChangesAsync(ct);

        var action = !wasPending ? ChecklistEvents.StepRevised
            : outcome.Result switch
            {
                StepResults.Failed => ChecklistEvents.StepFailed,
                StepResults.Skipped => ChecklistEvents.StepSkipped,
                _ => ChecklistEvents.StepRecorded,
            };
        await audit.WriteAsync(new AuditEntry(action, ChecklistEntityTypes.Step, step.Id, wasPending ? null : old,
            new
            {
                work_order_id = w.Id, number = w.Number, label = step.Label, step_type = step.StepType, result = step.Result, value_text = step.ValueText,
                value_number = step.ValueNumber, unit = step.Unit, choice_value = step.ChoiceValue, out_of_tolerance = step.OutOfTolerance, note = step.Note,
                photo_ids = photoIds, occurred_at = step.OccurredAt, late_entry = step.LateEntry, unit_corrected = unitCorrected ? true : (bool?)null,
            }, step.SkipReason ?? step.LateReason, SiteId: w.SiteId), ct);

        // F55: a number step linked to a meter of the line's asset writes one reading (source_ref = the step id; a retry or revision writes none)
        if (step.StepType == ChecklistStepTypes.Number && step.ValueNumber is { } reading && step.MeterId is { } meterId && step.WorkOrderAssetId is { } lineId)
        {
            var assetId = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.Id == lineId).Select(l => l.AssetId).SingleAsync(ct);
            await meters.RecordFromStepAsync(meterId, assetId, reading, timing.Occurred, step.Id.ToString(), ct);
        }

        // Run 9 R6 (PEN-45-AC1, AC5): the instrument of the reading, audited in the same transaction
        if (instrumentChanged && instrument is { } inst)
        {
            await audit.WriteAsync(new AuditEntry(WorkR6Events.InstrumentNamed, ChecklistEntityTypes.Step, step.Id, null, new
            {
                work_order_id = w.Id, number = w.Number, label = step.Label, instrument_asset_id = inst.Id, instrument_tag = inst.Tag, calibration_status = inst.Status,
                instrument_reason = inst.Reason, value_number = step.ValueNumber, unit = step.Unit, occurred_at = step.OccurredAt,
            }, inst.Reason, SiteId: w.SiteId), ct);
            // Run 15 R7 (FDA-33; spec 4.3): the observers are told of the instrument named (never the reason typed); a failure never blocks the reading
            await observers.InstrumentNamedAsync(new StepInstrumentNamed(w.Id, w.Number, w.SiteId, step.Id, step.Label, inst.Id, inst.Tag, inst.Status,
                await db.Set<Asset>().AsNoTracking().Where(a => a.Id == inst.Id).Select(a => a.Status).SingleAsync(ct) == Wrenchwell.Modules.Assets.Contracts.AssetStatuses.OutOfService), ct);
        }

        // spec 7.5: a step newly failed tells the people the template names (in-app and email), once
        if (step.Result == StepResults.Failed && !wasFailed && ChecklistOnFail.Notifies(step.OnFail)) await NotifyFailedAsync(w, step, ct);
        // Run 15 R7 (FDA-35; spec 4.5 (b), RC8): a step newly failed is a failure on its asset (the line's, else the order's only live line); the
        // observers run in a savepoint each and never block the step
        if (step.Result == StepResults.Failed && !wasFailed && await StepAssetAsync(w, step, ct) is { } failedAsset)
            await observers.FailureAsync(new WorkOrderFailureEvent(failedAsset, w.SiteId, WorkOrderFailureSources.Step, step.Id, step.Label), ct);
        // Run 15 R5 (FDA-07-AC1, FDA-11-AC3; D7, F1625): a step newly skipped whose snapshot says notify_on_skip raises the skip notice once
        if (step.Result == StepResults.Skipped && old.result != StepResults.Skipped && step.NotifyOnSkip) await NotifySkippedAsync(w, step, ct);
        // Run 12 R4 (F528, SAF-61-AC1): a newly failed item whose template says out_of_service makes the follow-up order and sets the asset out of
        // service in this transaction (source inspection, the follow-up as the episode's order)
        if (step.Result == StepResults.Failed && !wasFailed && step.OnFail == ChecklistOnFail.OutOfService)
        {
            var followUpId = await AutoFollowUpAsync(w, step, ct);
            await OutOfServiceByStepAsync(w, step, Wrenchwell.Modules.Assets.Contracts.OutOfServiceSources.Inspection,
                Wrenchwell.Modules.Assets.Contracts.OutOfServiceReasons.Inspection(step.Label), followUpId, ct);
        }

        // Run 9 R6 (PEN-44-AC1, AC2, AC5): a number reading newly out of range does what the step says (notify, follow-up or both), once
        if (step.StepType == ChecklistStepTypes.Number && step.OutOfTolerance && !wasOutOfTolerance && step.OnOutOfRange != R6Values.RangeNone)
            await RangeActionAsync(w, step, ct);
        log.LogInformation("Work order {WorkOrderId} step {StepId} recorded {Result}", w.Id, step.Id, step.Result);
        await CalculateDependentsAsync(w, step, ct); // Run 9 R1b (PEN-07-AC4)
        return (await ViewsAsync([step], ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ instruments and ranges (Run 9 R6)

    /// <summary>
    /// PEN-45-AC2 (SAF-45a): the instrument named on a reading. An unknown asset, or one at a site the caller cannot view (or another
    /// organization's), is the unknown-asset 404; an asset not marked as a measuring instrument 422 not_a_measuring_instrument; only a number
    /// step names one (422 step_not_a_reading); an instrument overdue for calibration (or never calibrated, or with a failed latest calibration)
    /// or out of service needs a reason of 3 characters or more (422 instrument_reason_required). Null when no instrument is named.
    /// </summary>
    private async Task<(Guid Id, string Tag, string? Reason, string Status)?> InstrumentAsync(WorkOrderStep step, RecordStepRequest req, CancellationToken ct)
    {
        if (req.InstrumentAssetId is not { } id) return null;
        var asset = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == id).Select(a => new { a.Id, a.Tag, a.Status, a.LocationId, a.MeasuringInstrument }).SingleOrDefaultAsync(ct)
                    ?? throw new NotFoundException("Asset");
        var site = await R5Reads.SiteOfLocationAsync(db, asset.LocationId, ct) ?? throw new NotFoundException("Asset");
        if (!access.IsSystem && !await access.HasForSiteAsync(Areas.Assets, Actions.View, site, ct)) throw new NotFoundException("Asset");
        if (!asset.MeasuringInstrument) throw new CodedException(Unprocessable, WorkR6Codes.NotAnInstrument, WorkR6Codes.NotAnInstrumentText);
        if (step.StepType != ChecklistStepTypes.Number) throw new CodedException(Unprocessable, WorkR6Codes.NotAReading, WorkR6Codes.NotAReadingText);
        var status = (await calibration.StatusAsync([asset.Id], ct)).GetValueOrDefault(asset.Id, Wrenchwell.Modules.Inventory.Contracts.CalibrationStatuses.Never);
        var reason = WorkOrderService.Clean(req.InstrumentReason);
        if (reason is { Length: > InstrumentReasonMax }) throw new ValidationException("instrumentReason", $"Keep the reason to {InstrumentReasonMax} characters.");
        var needsReason = status is Wrenchwell.Modules.Inventory.Contracts.CalibrationStatuses.Overdue or Wrenchwell.Modules.Inventory.Contracts.CalibrationStatuses.Never
                          || asset.Status == Wrenchwell.Modules.Assets.Contracts.AssetStatuses.OutOfService;
        if (needsReason && (reason is null || reason.Length < InstrumentReasonMin))
            throw new CodedException(Unprocessable, WorkR6Codes.InstrumentReasonRequired, WorkR6Codes.InstrumentReasonText);
        return (asset.Id, asset.Tag, reason, status);
    }

    private const int InstrumentReasonMin = 3;
    private const int InstrumentReasonMax = 1000;
    private const int ReadingUnitMax = 20;

    /// <summary>The unit shown on a limit step that has none (WorkOrderChecklists, F1558); not a reading unit.</summary>
    internal const string UnitNotSetPlaceholder = "unit not set";

    /// <summary>
    /// Run 15 R6 (Developer F1690; F1687): a number step may have no unit (an empty_allowed starter shell, e.g. the food sanitation record). The
    /// person recording the reading then supplies the unit (1 to 20 characters, trimmed), stored on this work order step only; a done reading
    /// with neither the step's unit nor one in the request is 422 number_unit_required (never the database check). A step that has a unit keeps
    /// it: a request unit that differs is 422 number_unit_mismatch, an equal one is accepted. Null when nothing is to be stored.
    /// </summary>
    private static string? ReadingUnit(WorkOrderStep step, string? requested, string result)
    {
        if (step.StepType != ChecklistStepTypes.Number) return null;
        var unit = string.IsNullOrWhiteSpace(requested) ? null : requested.Trim();
        if (unit is { Length: > ReadingUnitMax }) throw new ValidationException("unit", $"Keep the unit to {ReadingUnitMax} characters.");
        // OR44: the placeholder text is never a unit a person enters, so a stored "unit not set" is always the placeholder (never corrected as a reading unit)
        if (unit is not null && string.Equals(unit, UnitNotSetPlaceholder, StringComparison.OrdinalIgnoreCase))
            throw new ValidationException("unit", "Enter the unit the reading was taken in.");
        // Run 16 R5 (FX16-31, F1691, RS-R5-1): a step with no unit of its own (UnitId null: the unit came from a person's reading) may have that
        // unit corrected by a revision (the existing revise path; a closed order is refused by its lock); a revision without a unit keeps it
        // OR28: the placeholder "unit not set" (a limit step without a unit, F1558) is no person's unit and is never corrected here; a unit change
        // sent with a result that is not done is refused (422), never silently dropped
        if (step.Unit is not null && step.Unit != UnitNotSetPlaceholder && step.UnitId is null && step.Result != StepResults.Pending)
        {
            if (unit is null || string.Equals(unit, step.Unit, StringComparison.Ordinal)) return null;
            if (result != StepResults.Done)
                throw new CodedException(Unprocessable, ChecklistCodes.NumberUnitMismatch, "A unit is corrected only together with a done reading; record the reading to change its unit.",
                    new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["unit"] = ["A unit is corrected only together with a done reading."] } });
            return unit;
        }
        if (step.Unit is not null)
        {
            if (unit is not null && !string.Equals(unit, step.Unit, StringComparison.Ordinal))
                throw new CodedException(Unprocessable, ChecklistCodes.NumberUnitMismatch, $"This step records in {step.Unit}; enter the reading in that unit.",
                    new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["unit"] = [$"This step records in {step.Unit}."] } });
            return null;
        }

        if (unit is null && result == StepResults.Done)
            throw new CodedException(Unprocessable, ChecklistCodes.NumberUnitRequired, ChecklistCodes.NumberUnitRequiredMessage,
                new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["unit"] = [ChecklistCodes.NumberUnitRequiredMessage] } });
        return result == StepResults.Done ? unit : null;
    }

    /// <summary>
    /// PEN-44 (T5): an out-of-range number reading keeps its result (done, out_of_tolerance true) and does what the step's on_out_of_range says:
    /// notify sends the existing checklist_step_failed notice to the people the step names; follow_up makes the existing follow-up order (an
    /// open follow-up of the same step definition and asset is reused, never duplicated). Audited workorders.step.range_actioned (the reading,
    /// the bound it crossed, the follow-up) in the same transaction.
    /// </summary>
    private async Task RangeActionAsync(WorkOrder w, WorkOrderStep step, CancellationToken ct)
    {
        var notify = step.OnOutOfRange is R6Values.RangeNotify or R6Values.RangeFollowUpAndNotify;
        var outOfService = step.OnOutOfRange == R6Values.RangeOutOfService; // Run 12 R4 (SAF-05-AC3): the follow-up and the asset out of service
        var followUp = step.OnOutOfRange is R6Values.RangeFollowUp or R6Values.RangeFollowUpAndNotify || outOfService;
        Guid? followUpId = followUp ? await AutoFollowUpAsync(w, step, ct) : null;
        if (notify) await NotifyFailedAsync(w, step, ct);
        if (outOfService && step.ValueNumber is { } reading)
        {
            await OutOfServiceByStepAsync(w, step, Wrenchwell.Modules.Assets.Contracts.OutOfServiceSources.StepLimit,
                Wrenchwell.Modules.Assets.Contracts.OutOfServiceReasons.StepLimit(reading, step.Unit, step.MinValue, step.MaxValue), followUpId, ct);
        }

        var value = step.ValueNumber;
        var limit = value is { } v && step.MaxValue is { } hi && v > hi ? hi : step.MinValue;
        await audit.WriteAsync(new AuditEntry(WorkR6Events.RangeActioned, ChecklistEntityTypes.Step, step.Id, null, new
        {
            work_order_id = w.Id, number = w.Number, label = step.Label, value_number = value, unit = step.Unit, min_value = step.MinValue, max_value = step.MaxValue, limit,
            limit_key = step.LimitKey, on_out_of_range = step.OnOutOfRange, follow_up_work_order_id = followUpId, notified = notify,
        }, SiteId: w.SiteId), ct);
        log.LogInformation("Work order {WorkOrderId} step {StepId} out of range: {Action}", w.Id, step.Id, step.OnOutOfRange);
    }

    /// <summary>The follow-up order of a failed or out-of-range step (an open follow-up of the same step definition is reused); null when the recorder cannot create orders (K711).</summary>
    private async Task<Guid?> AutoFollowUpAsync(WorkOrder w, WorkOrderStep step, CancellationToken ct)
    {
        try
        {
            return (await FollowUpAsync(w.Id, step.Id, new FollowUpRequest(null, null), ct)).View.Id;
        }
        catch (CodedException ex) when (ex.Code == ChecklistCodes.FollowUpExists && ex.Extensions?.GetValueOrDefault("existingWorkOrderId") is Guid existing)
        {
            return existing; // an open follow-up already covers this step definition on this asset
        }
        catch (ForbiddenException)
        {
            // K711: the recorder may not create work orders at the site; the reading is still recorded and the range event says no follow-up
            log.LogWarning("Work order {WorkOrderId} step {StepId}: no follow-up (the recorder cannot create work orders here)", w.Id, step.Id);
            return null;
        }
    }

    /// <summary>Run 12 R4 (F528): the asset of the step (its line, else the order's only live line) set out of service through the internal path.</summary>
    private async Task OutOfServiceByStepAsync(WorkOrder w, WorkOrderStep step, string source, string reason, Guid? followUpId, CancellationToken ct)
    {
        Guid? assetId = step.WorkOrderAssetId is { } line
            ? await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.Id == line).Select(l => (Guid?)l.AssetId).SingleOrDefaultAsync(ct)
            : null;
        if (assetId is null)
        {
            var lines = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.WorkOrderId == w.Id && l.RemovedAt == null).Select(l => l.AssetId).Distinct().ToListAsync(ct);
            if (lines.Count == 1) assetId = lines[0];
        }

        if (assetId is not { } asset)
        {
            log.LogWarning("Work order {WorkOrderId} step {StepId}: out of service asked but the step names no single asset", w.Id, step.Id);
            return;
        }

        await outOfService.SetByCheckAsync(new Wrenchwell.Modules.Assets.Contracts.OutOfServiceByCheck(asset, source, followUpId, reason, step.Label), ct);
    }

    /// <summary>Run 12 R4 (S27, F502, SAF-61-AC4): a step on an order of an out-of-service asset (its repair) is recorded by a person only.</summary>
    private async Task EnsurePersonForOutOfServiceAsync(WorkOrder w, WorkOrderStep step, CancellationToken ct)
    {
        if (RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        var assets = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.WorkOrderId == w.Id && l.RemovedAt == null).Select(l => l.AssetId).ToListAsync(ct);
        if (!await db.Set<Asset>().AsNoTracking().AnyAsync(a => assets.Contains(a.Id) && a.Status == Wrenchwell.Modules.Assets.Contracts.AssetStatuses.OutOfService, ct)) return;
        await refusals.WriteAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, ChecklistEntityTypes.Step, step.Id, null,
            new
            {
                actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action = "record_repair", subject_kind = "work_order_step", work_order_id = w.Id,
                reason = "human_only", code = RegulatedActorGuard.Code,
            }, SiteId: w.SiteId), ct);
        RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
    }

    // ------------------------------------------------------------------------------------------------ calculated steps (Run 9 R1b, PEN-07-AC4)

    /// <summary>
    /// The calculated steps of the same order, asset line and checklist version that read <paramref name="source"/> are calculated once every
    /// step they map has a value: one run through <see cref="ICalculationRunner"/> (Calculations.Contracts only) as the person who entered the
    /// last value, at that value's time; the result goes to the step's value, out_of_tolerance and result follow the pass result, and the step
    /// names the run. checklists.step.recorded (or .failed, or .revised for a later re-calculation) is written in the same transaction. No
    /// approved parameter set in force: no run, the step stays pending (the limits are the set's, never a literal fallback, D2).
    /// </summary>
    private async Task CalculateDependentsAsync(WorkOrder w, WorkOrderStep source, CancellationToken ct)
    {
        if (source.StepType == ChecklistStepTypes.Calculated) return;
        var dependents = await db.Set<WorkOrderStep>().Where(s => s.WorkOrderId == w.Id && s.WorkOrderAssetId == source.WorkOrderAssetId
            && s.SourceVersionId == source.SourceVersionId && s.StepType == ChecklistStepTypes.Calculated).OrderBy(s => s.Sequence).ToListAsync(ct);
        if (dependents.Count == 0) return;
        var definitions = await db.Set<ChecklistTemplateStep>().AsNoTracking().Where(d => d.VersionId == source.SourceVersionId && d.RemovedAt == null).ToListAsync(ct);
        var bySequence = definitions.ToDictionary(d => d.Sequence);
        var siblings = await db.Set<WorkOrderStep>().AsNoTracking().Where(s => s.WorkOrderId == w.Id && s.WorkOrderAssetId == source.WorkOrderAssetId
            && s.SourceVersionId == source.SourceVersionId).ToListAsync(ct);
        foreach (var calc in dependents)
        {
            var def = definitions.FirstOrDefault(d => d.Id == calc.SourceStepId);
            if (def?.CalculationName is not { } name || def.ParameterSetCode is not { } setCode || def.ResultName is not { } resultName) continue;
            var map = ChecklistTemplateService.InputMapOf(def.InputMap) ?? new Dictionary<string, string>();
            var inputs = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal);
            var readsSource = false;
            var complete = true;
            foreach (var (input, value) in map)
            {
                if (!value.StartsWith(CalculatedStepInputs.StepPrefix, StringComparison.Ordinal))
                {
                    inputs[input] = System.Text.Json.JsonSerializer.SerializeToElement(value); // a constant of the template
                    continue;
                }

                var seq = int.Parse(value[CalculatedStepInputs.StepPrefix.Length..], System.Globalization.CultureInfo.InvariantCulture);
                var mapped = bySequence.TryGetValue(seq, out var d) ? siblings.FirstOrDefault(s => s.SourceStepId == d.Id) : null;
                if (mapped is null || mapped.Id == calc.Id) { complete = false; break; }
                if (mapped.Id == source.Id) readsSource = true;
                var text = mapped.Id == source.Id ? source.ValueText : mapped.ValueText;
                var res = mapped.Id == source.Id ? source.Result : mapped.Result;
                if (res is not (StepResults.Done or StepResults.Failed) || string.IsNullOrEmpty(text))
                {
                    complete = false;
                    break;
                }

                inputs[input] = System.Text.Json.JsonSerializer.SerializeToElement(text);
            }

            if (!readsSource) continue;
            if (!complete)
            {
                await ResetCalculatedAsync(w, calc, ResetSourceWithoutReading, ct); // R1-FIX CR7
                continue;
            }

            CalcRunView run;
            var occurredAt = source.OccurredAt ?? clock.UtcNow;
            try
            {
                // R1-FIX CR6: a step that already names a run supersedes it (one current run, one root); a first calculation is a new run.
                // R-FIX2 CR-a: the head of the run's supersession chain is superseded (the run may have been corrected since, through the API or a
                // recompute); CR-b: the new run takes the source's event time (its as-of date and the parameter set in force on it)
                run = calc.CalculationRunId is { } current
                    ? await calculations.SupersedeAsync(await ChainHeadAsync(current, ct), new CalcSupersedeRequest(inputs, SourceRevisedReason, occurredAt), ct)
                    : await calculations.RunAsync(new CalcRunRequest(name, def.CalculationVersion, inputs, occurredAt, w.SiteId,
                        WorkEntityTypes.WorkOrder, w.Id, null, setCode), ct); // the run names the order it was taken on
            }
            catch (CodedException ex) when (ex.Code == CalculationCodes.NoParameterSet)
            {
                log.LogWarning("Calculated step {StepId} of work order {WorkOrderId} stays pending: no approved parameter set in force", calc.Id, w.Id);
                await ResetCalculatedAsync(w, calc, ResetRecalculationRefused, ct); // R-FIX2 SEC-1: no stale result stays
                continue;
            }
            catch (Exception ex) when (ex is ForbiddenException or NotFoundException or ValidationException)
            {
                // R1-FIX CR1: the person may record the source but not run calculations, or a mapped value cannot be read: the source is still
                // recorded; R-FIX2 SEC-1: a calculated step that was already calculated returns to pending (no stale pass); no personal data is logged
                log.LogWarning("Calculated step {StepId} of work order {WorkOrderId} not calculated: {Refusal}", calc.Id, w.Id, ex.GetType().Name);
                await ResetCalculatedAsync(w, calc, ResetRecalculationRefused, ct);
                continue;
            }

            if (!run.Results.TryGetValue(resultName, out var value2)) continue;
            var pass = def.PassResultName is not { } passName || (run.Results.TryGetValue(passName, out var p) && p == "true");
            var wasPending = calc.Result == StepResults.Pending;
            var old = new { result = calc.Result, value_text = calc.ValueText, value_number = calc.ValueNumber, out_of_tolerance = calc.OutOfTolerance, calculation_run_id = calc.CalculationRunId };
            calc.Result = pass ? StepResults.Done : StepResults.Failed;
            calc.ValueText = value2;
            calc.ValueNumber = decimal.TryParse(value2, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : null;
            calc.OutOfTolerance = !pass;
            calc.CalculationRunId = run.Id;
            calc.CompletedBy = Me;
            calc.OccurredAt = source.OccurredAt;
            calc.RecordedAt = clock.UtcNow;
            calc.LateEntry = source.LateEntry;
            calc.LateReason = source.LateReason;
            await db.SaveChangesAsync(ct);
            var action = !wasPending ? ChecklistEvents.StepRevised : pass ? ChecklistEvents.StepRecorded : ChecklistEvents.StepFailed;
            await audit.WriteAsync(new AuditEntry(action, ChecklistEntityTypes.Step, calc.Id, wasPending ? null : old,
                new
                {
                    work_order_id = w.Id, number = w.Number, label = calc.Label, step_type = calc.StepType, result = calc.Result, value_text = calc.ValueText, value_number = calc.ValueNumber,
                    unit = calc.Unit, out_of_tolerance = calc.OutOfTolerance, calculation_run_id = run.Id, calculation = run.Calculation, calculation_version = run.Version,
                    parameter_set_code = run.ParameterSetCode, parameter_set_version = run.ParameterSetVersion, occurred_at = calc.OccurredAt, late_entry = calc.LateEntry,
                }, calc.LateReason, SiteId: w.SiteId), ct);
            if (!pass && wasPending && ChecklistOnFail.Notifies(calc.OnFail)) await NotifyFailedAsync(w, calc, ct);
            log.LogInformation("Work order {WorkOrderId} calculated step {StepId} recorded {Result} from run {RunId}", w.Id, calc.Id, calc.Result, run.Id);
        }
    }

    private const string SourceRevisedReason = "Source step revised";
    private const string ResetSourceWithoutReading = "source_without_reading";
    private const string ResetRecalculationRefused = "recalculation_refused";
    private const int ChainGuard = 1000;

    /// <summary>R-FIX2 CR-a: the current run of the supersession chain the step's run belongs to (the run itself when never superseded).</summary>
    private async Task<Guid> ChainHeadAsync(Guid runId, CancellationToken ct)
    {
        var head = runId;
        for (var i = 0; i < ChainGuard && (await calculations.GetAsync(head, ct)).SupersededByRunId is { } next; i++) head = next;
        return head;
    }

    /// <summary>
    /// R1-FIX CR7: a source step revised to a result without a reading (skipped, or another non-recordable value) returns its calculated step
    /// to pending: value, out_of_tolerance and run id cleared (the stored run is kept, never edited), audited checklists.step.revised with the
    /// old values (M088 lets only a calculated step return to pending). R-FIX2 SEC-1: also when the recalculation after a source revision is
    /// refused (no calculation rights, no parameter set in force); <paramref name="resetCode"/> names why.
    /// </summary>
    private async Task ResetCalculatedAsync(WorkOrder w, WorkOrderStep calc, string resetCode, CancellationToken ct)
    {
        if (calc.Result == StepResults.Pending && calc.CalculationRunId is null) return;
        var old = new { result = calc.Result, value_text = calc.ValueText, value_number = calc.ValueNumber, out_of_tolerance = calc.OutOfTolerance, calculation_run_id = calc.CalculationRunId };
        calc.Result = StepResults.Pending;
        calc.ValueText = null;
        calc.ValueNumber = null;
        calc.OutOfTolerance = false;
        calc.CalculationRunId = null;
        calc.CompletedBy = null;
        calc.OccurredAt = null;
        calc.RecordedAt = null;
        calc.LateEntry = false;
        calc.LateReason = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.StepRevised, ChecklistEntityTypes.Step, calc.Id, old,
            new
            {
                work_order_id = w.Id, number = w.Number, label = calc.Label, step_type = calc.StepType, result = calc.Result, value_text = (string?)null, value_number = (decimal?)null,
                out_of_tolerance = false, calculation_run_id = (Guid?)null, reset = resetCode,
            }, null, SiteId: w.SiteId), ct);
        log.LogInformation("Work order {WorkOrderId} calculated step {StepId} returned to pending ({Reset})", w.Id, calc.Id, resetCode);
    }

    /// <summary>Run 9 R1b (PEN-07-AC4): a calculated step reads "pass" or "fail" (its stored result is done or failed, like a number step).</summary>
    private static string ViewResult(WorkOrderStep s) =>
        s.StepType != ChecklistStepTypes.Calculated ? s.Result : s.Result switch
        {
            StepResults.Done => CalculatedStepResults.Pass,
            StepResults.Failed => CalculatedStepResults.Fail,
            _ => s.Result,
        };

    private const int StatusCodesForbidden = 403;

    // ------------------------------------------------------------------------------------------------ photos (F55, D6)

    /// <summary>A staff photo for a photo step: JPEG or PNG by content sniffing only, metadata stripped (the R2a cleaner), size from the upload rules.</summary>
    public async Task<StepPhotoView> AddPhotoAsync(Guid workOrderId, Guid stepId, FileUpload upload, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var step = await db.Set<WorkOrderStep>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == stepId && s.WorkOrderId == w.Id, ct) ?? throw new NotFoundException(StepEntity);
        await EnsureMayRecordAsync(w, ct);
        if (step.StepType != ChecklistStepTypes.Photo) throw new ValidationException("file", "This step takes no photos.");
        if (StepResultRules.RecordRefusal(w.Status, step.BeforeStart, step.StepType) is { } refusal) throw Refused(refusal);
        var rules = await files.UploadRulesAsync(ct);
        var bytes = await ReadAtMostAsync(upload.Content, rules.MaxBytes, ct) ?? throw new ValidationException("file", "This photo is too large.");
        var cleaned = bytes.Length == 0 ? null : images.Clean(bytes);
        if (cleaned is null) throw new CodedException(Unprocessable, ChecklistCodes.PhotoTypeRefused, ChecklistCodes.PhotoTypeMessage);
        var name = cleaned.ContentType == "image/png" ? "photo.png" : "photo.jpg"; // the sender's file name is never kept
        var stored = await files.StoreAsync(name, cleaned.ContentType, cleaned.Content, PhotoAttachmentType, step.Id, ct);
        var link = new WorkOrderAttachment { Id = Ids.New(), WorkOrderId = w.Id, FileId = stored.Id, StepId = step.Id };
        db.Add(link);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.StepPhotoAdded, ChecklistEntityTypes.Step, step.Id, null,
            new { work_order_id = w.Id, attachment_id = link.Id, file_id = stored.Id, sniffed_type = cleaned.ContentType, size_bytes = stored.SizeBytes, exif_stripped = true },
            SiteId: w.SiteId), ct);
        return new StepPhotoView(link.Id, stored.Id, step.Id, cleaned.ContentType, stored.SizeBytes);
    }

    private static async Task<byte[]?> ReadAtMostAsync(Stream s, long max, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[ushort.MaxValue];
        int read;
        while ((read = await s.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > max) return null;
        }

        return buffer.ToArray();
    }

    // ------------------------------------------------------------------------------------------------ nothing found (ST4)

    public async Task<NothingFoundResult> NothingFoundAsync(Guid workOrderId, NothingFoundRequest req, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        await EnsureMayRecordAsync(w, ct);
        var refusal = StepResultRules.RecordRefusal(w.Status, false, ChecklistStepTypes.Check);
        if (refusal is not null && refusal != ChecklistCodes.NotInProgress) throw Refused(refusal);
        if (req.WorkOrderAssetId is { } line && !await db.Set<WorkOrderAsset>().AnyAsync(l => l.Id == line && l.WorkOrderId == w.Id, ct)) throw new NotFoundException("Asset line");
        var all = await db.Set<WorkOrderStep>().Where(s => s.WorkOrderId == w.Id).OrderBy(s => s.Sequence).ToListAsync(ct);
        var scope = req.WorkOrderAssetId is { } l2 ? all.Where(s => s.WorkOrderAssetId == l2).ToList() : all;
        var snapshots = scope.Select(WorkOrderService.Snapshot).ToList();
        var missing = StepResultRules.NothingFoundMissing(snapshots);
        if (missing.Count > 0)
        {
            throw new CodedException(Conflict, ChecklistCodes.NothingFoundBlocked, "Record these first: " + string.Join(", ", missing.Select(m => m.Label).Distinct()) + ".",
                new Dictionary<string, object?> { ["missing"] = missing.Select(m => new { id = m.Id, label = m.Label, workOrderAssetId = m.WorkOrderAssetId }).ToArray() });
        }

        if (WorkOrderService.Clean(req.LateReason) is { Length: > LateReasonMax }) throw new ValidationException("lateReason", $"Keep the reason to {LateReasonMax} characters.");
        // R6a F99 (spec 11, tap 1 of MOB-24): "Nothing found" on a ready order with nothing to acknowledge performs the start implicitly
        if (refusal is not null && !await orders.TryImplicitStartAsync(w.Id, ct)) throw Refused(refusal);
        var timing = await orders.StepTimingAsync(req.OccurredAt, req.LateReason, ct);
        var targets = StepResultRules.NothingFoundTargets(snapshots).ToHashSet();
        var now = clock.UtcNow;
        foreach (var s in scope.Where(s => targets.Contains(s.Id)))
        {
            s.Result = StepResults.NothingFound;
            s.CompletedBy = Me;
            s.OccurredAt = timing.Occurred;
            s.RecordedAt = now;
            s.LateEntry = timing.Late;
            s.LateReason = timing.LateReason;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ChecklistEvents.StepNothingFound, WorkEntityTypes.WorkOrder, w.Id, null,
            new { number = w.Number, work_order_asset_id = req.WorkOrderAssetId, steps = targets.Count, step_ids = targets.ToArray(), occurred_at = timing.Occurred },
            timing.LateReason, SiteId: w.SiteId), ct);
        return new NothingFoundResult(targets.Count, new StepProgress(all.Count(s => s.Result != StepResults.Pending), all.Count));
    }

    // ------------------------------------------------------------------------------------------------ follow-up (ST6, 7.4, F57)

    /// <summary>
    /// Creates one follow-up order from a failed (or out-of-tolerance) step and any other failed steps of the same order through
    /// the shared creation routine (source failed_step). Idempotent per step: a step that already has a follow-up answers that
    /// order (Created false). An open follow-up for the same asset and source step definition is offered instead (409
    /// follow_up_exists) unless <see cref="FollowUpRequest.CreateNew"/>. A sealed parent is never modified.
    /// </summary>
    public async Task<(WorkOrderView View, bool Created)> FollowUpAsync(Guid workOrderId, Guid stepId, FollowUpRequest req, CancellationToken ct = default)
    {
        var parent = await orders.VisibleOrderAsync(workOrderId, ct);
        var step = await db.Set<WorkOrderStep>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == stepId && s.WorkOrderId == parent.Id, ct) ?? throw new NotFoundException(StepEntity);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Create, parent.SiteId, "You cannot create work orders at this site.", ct);

        if (await db.Set<WorkOrderOriginStep>().AsNoTracking().Where(o => o.ParentStepId == step.Id).Select(o => (Guid?)o.WorkOrderId).FirstOrDefaultAsync(ct) is { } existingChild)
        {
            return (await orders.GetAsync(existingChild, ct), false);
        }

        if (StepResultRules.FollowUpRefusal(step.Result) is { } refusal && !step.OutOfTolerance)
        {
            throw new CodedException(Conflict, refusal, "A follow-up work order is made from a failed step.");
        }

        var otherIds = (req.OtherStepIds ?? []).Where(id => id != step.Id).Distinct().ToList();
        var others = await db.Set<WorkOrderStep>().AsNoTracking().Where(s => otherIds.Contains(s.Id) && s.WorkOrderId == parent.Id).ToListAsync(ct);
        if (others.Count != otherIds.Count) throw new NotFoundException(StepEntity);
        if (others.Any(o => StepResultRules.FollowUpRefusal(o.Result) is not null && !o.OutOfTolerance))
        {
            throw new CodedException(Conflict, ChecklistCodes.StepNotFailed, "Only failed steps can be added to a follow-up work order.");
        }

        if (await db.Set<WorkOrderOriginStep>().AnyAsync(o => otherIds.Contains(o.ParentStepId), ct))
        {
            throw new CodedException(Conflict, ChecklistCodes.FollowUpExists, "One of the other steps already has a follow-up work order.");
        }

        var selected = new List<WorkOrderStep> { step };
        selected.AddRange(others.OrderBy(o => o.Sequence));
        var lines = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.WorkOrderId == parent.Id).OrderBy(l => l.Sequence).ToListAsync(ct);
        var assetIds = selected.SelectMany(s => s.WorkOrderAssetId is { } line ? lines.Where(l => l.Id == line) : lines).Select(l => l.AssetId).Distinct().ToList();

        if (req.CreateNew != true && await OpenFollowUpAsync(selected, assetIds, ct) is { } open)
        {
            throw new CodedException(Conflict, ChecklistCodes.FollowUpExists, "An open follow-up work order already covers this step on this asset. Use it, or create a new one.",
                new Dictionary<string, object?> { ["existingWorkOrderId"] = open });
        }

        var typeId = step.FollowUpTypeId ?? await CorrectiveTypeAsync(ct);
        var title = $"Follow-up: {step.Label}";
        if (title.Length > FollowUpTitleMax) title = title[..FollowUpTitleMax];
        var description = string.Join("\n", selected.Select(s => Describe(parent, s)));
        if (description.Length > FollowUpDescriptionMax) description = description[..FollowUpDescriptionMax];
        var create = new CreateWorkOrder(null, title, description, typeId, parent.PriorityId, parent.LocationId, assetIds, null, null, null, null, false, null, null);
        var (view, _) = await orders.CreateFromAsync(create, new WorkOrderOrigin(WorkOrderSources.FailedStep, ParentWorkOrderId: parent.Id, ParentStepId: step.Id), ct);

        foreach (var s in selected) db.Add(new WorkOrderOriginStep { Id = Ids.New(), WorkOrderId = view.Id, ParentWorkOrderId = parent.Id, ParentStepId = s.Id });
        await db.SaveChangesAsync(ct);
        if (!WorkOrderStatuses.IsSealed(parent.Status))
        {
            var ids = selected.Select(s => s.Id).ToList();
            foreach (var row in await db.Set<WorkOrderStep>().Where(s => ids.Contains(s.Id) && s.FollowUpWorkOrderId == null).ToListAsync(ct)) row.FollowUpWorkOrderId = view.Id;
            await db.SaveChangesAsync(ct);
        }

        foreach (var s in selected)
        {
            await audit.WriteAsync(new AuditEntry(ChecklistEvents.StepFollowUpCreated, ChecklistEntityTypes.Step, s.Id, null,
                new { work_order_id = parent.Id, number = parent.Number, label = s.Label, follow_up_work_order_id = view.Id, follow_up_number = view.Number }, SiteId: parent.SiteId), ct);
        }

        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.FollowUpCreated, WorkEntityTypes.WorkOrder, view.Id, null,
            new { number = view.Number, parent_work_order_id = parent.Id, parent_number = parent.Number, parent_step_ids = selected.Select(s => s.Id).ToArray(), source = view.Source },
            SiteId: view.SiteId), ct);
        await NotifyFollowUpAsync(parent, step, view, ct);
        log.LogInformation("Follow-up work order {ChildId} created from step {StepId} of work order {ParentId}", view.Id, step.Id, parent.Id);
        return (view, true);
    }

    /// <summary>WOM-14-AC3: an open follow-up order made from the same source step definition that covers one of the assets (or neither has any).</summary>
    private async Task<Guid?> OpenFollowUpAsync(IReadOnlyList<WorkOrderStep> selected, IReadOnlyList<Guid> assetIds, CancellationToken ct)
    {
        var definitions = selected.Select(s => s.SourceStepId).Distinct().ToList();
        string[] closed = [WorkOrderStatuses.Completed, WorkOrderStatuses.Closed, WorkOrderStatuses.Cancelled, WorkOrderStatuses.Declined];
        var children = await (from o in db.Set<WorkOrderOriginStep>().AsNoTracking()
                              join p in db.Set<WorkOrderStep>().AsNoTracking() on o.ParentStepId equals p.Id
                              join c in db.Set<WorkOrder>().AsNoTracking() on o.WorkOrderId equals c.Id
                              where definitions.Contains(p.SourceStepId) && !closed.Contains(c.Status)
                              select c.Id).Distinct().ToListAsync(ct);
        foreach (var child in children)
        {
            var childAssets = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.WorkOrderId == child).Select(l => l.AssetId).ToListAsync(ct);
            if ((childAssets.Count == 0 && assetIds.Count == 0) || childAssets.Intersect(assetIds).Any()) return child;
        }

        return null;
    }

    private static string Describe(WorkOrder parent, WorkOrderStep s)
    {
        var text = $"Failed step on work order {parent.Number}: {s.Label}";
        if (s.ValueText is { } v) text += $" - value {v}{(s.Unit is { } u ? " " + u : string.Empty)}{(s.OutOfTolerance ? " (" + ChecklistCodes.OutsideRange.ToLowerInvariant() + ")" : string.Empty)}";
        if (s.ChoiceValue is { } c) text += $" - {c}";
        if (s.Note is { } n) text += $" - note: {n}";
        return text;
    }

    private async Task<Guid> CorrectiveTypeAsync(CancellationToken ct)
    {
        var list = WorkOrderLists.Type.ToLowerInvariant();
        return await (from v in db.Set<ConfigListValue>().AsNoTracking()
                      join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                      where l.NameNormalized == list && l.OwningArea == WorkOrderLists.Area && v.Code == FollowUpTypeCode
                      select (Guid?)v.Id).SingleOrDefaultAsync(ct)
               ?? throw new ValidationException("typeId", "The Corrective work order type is missing. An administrator restores it under work order types.");
    }

    /// <summary>Spec 7.4: a follow-up is a Corrective order unless the step names another type.</summary>
    private const string FollowUpTypeCode = "corrective";

    // ------------------------------------------------------------------------------------------------ notices (7.5, F57)

    private async Task NotifyFailedAsync(WorkOrder w, WorkOrderStep step, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var roleUsers = step.NotifyRoleIds.Length == 0 ? [] : await (from ra in db.Set<RoleAssignment>().AsNoTracking()
                                                                     where step.NotifyRoleIds.Contains(ra.RoleId) && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now)
                                                                     select ra.UserId).Distinct().ToListAsync(ct);
        var candidates = roleUsers.Concat(step.NotifyUserIds).Distinct().Where(u => u != Me && u != SystemActor.Id).ToList();
        var active = await db.Set<AppUser>().AsNoTracking().Where(u => candidates.Contains(u.Id) && u.Status == "active").Select(u => u.Id).ToListAsync(ct);
        var to = new List<Guid>();
        foreach (var user in active)
        {
            if ((await access.OfUserAsync(user, ct)).HasForSite(Areas.WorkOrders, Actions.View, w.SiteId)) to.Add(user);
        }

        if (to.Count == 0) return;
        var data = await DataAsync(w, ct);
        data["step"] = step.Label;
        await notifier.NotifyAsync(new NotifyRequest(StepFailedNotice, to, data, WorkEntityTypes.WorkOrder, w.Id, $"{StepFailedNotice}:{step.Id:N}"), ct);
    }

    private async Task NotifyFollowUpAsync(WorkOrder parent, WorkOrderStep step, WorkOrderView child, CancellationToken ct)
    {
        // F57: the parent order's planner (its creator) and the site's supervisors
        var to = new[] { parent.CreatedBy }.Concat(await notices.SupervisorsAsync(parent.SiteId, ct)).Where(u => u != SystemActor.Id).Distinct().ToList();
        if (to.Count == 0) return;
        var data = new Dictionary<string, string>
        {
            ["number"] = child.Number, ["title"] = child.Title, ["site"] = child.SiteName, ["parent"] = parent.Number, ["step"] = step.Label, ["link"] = $"/work-orders/{child.Id}",
        };
        await notifier.NotifyAsync(new NotifyRequest(FollowUpNotice, to, data, WorkEntityTypes.WorkOrder, child.Id, $"{FollowUpNotice}:{child.Id:N}"), ct);
    }

    private async Task<Dictionary<string, string>> DataAsync(WorkOrder w, CancellationToken ct) => new()
    {
        ["number"] = w.Number, ["title"] = w.Title,
        ["site"] = await db.Set<LocationNode>().AsNoTracking().Where(n => n.Id == w.SiteId).Select(n => n.Name).SingleOrDefaultAsync(ct) ?? string.Empty,
        ["link"] = $"/work-orders/{w.Id}",
    };

    // ------------------------------------------------------------------------------------------------ helpers

    /// <summary>ST1 "who may do it": a holder of the order (live assignee) or a holder of work_orders.assign at its site (a supervisor).</summary>
    private async Task EnsureMayRecordAsync(WorkOrder w, CancellationToken ct)
    {
        if (access.IsSystem) return;
        if (await access.HasForSiteAsync(Areas.WorkOrders, Actions.Assign, w.SiteId, ct)) return;
        // CSE-5 (F147): a holder records only with work_orders.execute AT the order's site (the route's check is satisfied at any site)
        if (await access.HasForSiteAsync(Areas.WorkOrders, Actions.Execute, w.SiteId, ct) && (await notices.HoldersAsync(w.Id, ct)).Contains(access.ActorId)) return;
        throw new ForbiddenException("Only the people working on this order, or a supervisor, can record its steps.");
    }

    private static CodedException Refused(string code) => code switch
    {
        ChecklistCodes.SignatureRequired => new CodedException(Conflict, code, "A signature step is signed in the signature dialog."),
        ChecklistCodes.StepLocked => new CodedException(Conflict, code, "The work is completed; steps can no longer change. The verifier returns the order to change them."),
        _ => new CodedException(Conflict, code, "Start the work order before recording its steps."),
    };

    private Guid Me => actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;

    private async Task<List<WorkOrderStepView>> ViewsAsync(IReadOnlyList<WorkOrderStep> steps, CancellationToken ct)
    {
        var templateIds = steps.Select(s => s.SourceTemplateId).Distinct().ToList();
        var names = await db.Set<ChecklistTemplate>().AsNoTracking().Where(t => templateIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var versionIds = steps.Select(s => s.SourceVersionId).Distinct().ToList();
        var numbers = await db.Set<ChecklistTemplateVersion>().AsNoTracking().Where(v => versionIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.VersionNo, ct);
        var userIds = steps.Where(s => s.CompletedBy != null).Select(s => s.CompletedBy!.Value).Distinct().ToList();
        var users = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var stepIds = steps.Select(s => s.Id).ToList();
        var photos = await db.Set<WorkOrderAttachment>().AsNoTracking().Where(a => a.StepId != null && stepIds.Contains(a.StepId.Value)).Select(a => new { a.Id, a.StepId }).ToListAsync(ct);
        var meaningIds = steps.Where(s => s.MeaningId != null).Select(s => s.MeaningId!.Value).Distinct().ToList();
        var meanings = await db.Set<ConfigListValue>().AsNoTracking().Where(v => meaningIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
        var offers = await OffersAsync(steps, ct); // Run 15 R7 (FDA-41, spec 3.6)
        return [.. steps.Select(s => new WorkOrderStepView(s.Id, s.WorkOrderId, s.WorkOrderAssetId, s.Sequence, s.SourceTemplateId, names.GetValueOrDefault(s.SourceTemplateId, string.Empty),
            s.SourceVersionId, numbers.GetValueOrDefault(s.SourceVersionId), s.SourceStepId, s.StepType, s.Label, s.HelpText, s.Required, s.BeforeStart, s.BlockMode, s.Unit,
            s.MinValue, s.MaxValue, s.MaxLength, s.MinCount, s.AllowBeforeAfter, ChecklistTemplateService.Choices(s.Choices), s.OnFail, s.OfferOutOfService, ViewResult(s), s.ValueText,
            s.ValueNumber, s.OutOfTolerance, s.OutOfTolerance ? ChecklistCodes.OutsideRange : null, s.ChoiceValue, s.Note, s.SkipReason, s.CompletedBy,
            s.CompletedBy is { } c ? users.GetValueOrDefault(c) : null, s.OccurredAt, s.RecordedAt, s.LateEntry, s.FollowUpWorkOrderId,
            [.. photos.Where(p => p.StepId == s.Id).Select(p => p.Id)], s.RowVersion, s.SignatureId, s.MeaningId is { } m ? meanings.GetValueOrDefault(m) : null,
            s.CalculationRunId)
        {
            LimitKey = s.LimitKey, OnOutOfRange = s.OnOutOfRange, InstrumentAssetId = s.InstrumentAssetId, InstrumentReason = s.InstrumentReason, // Run 9 R6
            Offers = offers.GetValueOrDefault(s.Id) ?? [], // Run 15 R7 (FDA-41)
        })];
    }

    /// <summary>The route a person confirms an offer through (spec 4.7).</summary>
    public const string DraftFromUrl = "/api/v1/pack-records/draft-from";

    /// <summary>
    /// Run 15 R7 (FDA-41; spec 3.6, 4.7; RC14): the offers of each failed or skipped step: the record types its pack step lists in
    /// on_fail_record_types (read through the step's pack step code, as skippable is; a licensee step or a step with no list offers nothing),
    /// each a registered record type whose pack is on at the order's site, with its name and the draft-from route. Read only: nothing is created.
    /// </summary>
    private async Task<Dictionary<Guid, IReadOnlyList<StepOfferView>>> OffersAsync(IReadOnlyList<WorkOrderStep> steps, CancellationToken ct)
    {
        var result = new Dictionary<Guid, IReadOnlyList<StepOfferView>>();
        foreach (var s in steps.Where(x => x.Result is StepResults.Failed or StepResults.Skipped))
        {
            var codes = (await PackStepItems.OffersAsync(db, s, ct)).ToList();
            if (codes.Count == 0) continue;
            var site = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == s.WorkOrderId).Select(w => w.SiteId).SingleAsync(ct);
            var types = await db.Set<RecordType>().AsNoTracking().Where(t => codes.Contains(t.Code)).Select(t => new { t.Code, t.Name, t.PackCode }).ToListAsync(ct);
            var list = new List<StepOfferView>();
            foreach (var code in codes)
            {
                if (types.FirstOrDefault(t => t.Code == code) is not { } t) continue;
                if (t.PackCode is { } pack && !await packs.IsActiveAsync(pack, site, ct)) continue;
                list.Add(new StepOfferView(t.Code, t.Name, DraftFromUrl));
            }

            if (list.Count > 0) result[s.Id] = list;
        }

        return result;
    }

    /// <summary>Run 15 R7 (FDA-35): the asset of a step (its line's, else the order's only live line), or null.</summary>
    private async Task<Guid?> StepAssetAsync(WorkOrder w, WorkOrderStep step, CancellationToken ct)
    {
        if (step.WorkOrderAssetId is { } line)
            return await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.Id == line).Select(l => (Guid?)l.AssetId).SingleOrDefaultAsync(ct);
        var lines = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.WorkOrderId == w.Id && l.RemovedAt == null).Select(l => l.AssetId).Distinct().ToListAsync(ct);
        return lines.Count == 1 ? lines[0] : null;
    }

    /// <summary>
    /// Review fix cluster E (fixitems_r4 4, M127): the pack step flag skippable of the step's source template: the checklist_templates item the
    /// template was materialized from (its pack item code; a template without a code, materialized before M127, by its name while no template
    /// carries that item's code). True only when that pack step says skippable false. Run 12 R6 cluster H (fixitems_r4b cluster-F 3, M128,
    /// F888): the pack step is found by the stable code the order's step carries (copied from the template step at materialization), so a
    /// renamed pack step keeps its flag and a licensee step that reuses a pack step's label has none. The label match remains only for steps
    /// materialized before M128: a step without a code whose order carries no coded step of the same template version (a version materialized
    /// after M128 codes its pack steps). Run 12 review fix K4 (fixitems_r5c 4): the two stacked summaries merged into this one.
    /// </summary>
    private async Task<bool> PackStepNotSkippableAsync(WorkOrderStep step, CancellationToken ct)
    {
        var packStep = await PackStepAsync(step, ct);
        return packStep?["skippable"] is JsonValue flag && flag.TryGetValue<bool>(out var skippable) && !skippable;
    }

    /// <summary>Run 15 R5 (FDA-11): true only when the step's pack step says skippable true (a licensee step or an unmarked pack step: false).</summary>
    private async Task<bool> PackStepSkippableAsync(WorkOrderStep step, CancellationToken ct)
    {
        var packStep = await PackStepAsync(step, ct);
        return packStep?["skippable"] is JsonValue flag && flag.TryGetValue<bool>(out var skippable) && skippable;
    }

    /// <summary>The pack step item a step was materialized from (by its stable code, else by label before M128), or null for a licensee step.</summary>
    private async Task<JsonObject?> PackStepAsync(WorkOrderStep step, CancellationToken ct)
    {
        if (step.PackStepCode is null
            && await db.Set<WorkOrderStep>().AsNoTracking().AnyAsync(s => s.WorkOrderId == step.WorkOrderId && s.SourceVersionId == step.SourceVersionId && s.PackStepCode != null, ct))
            return null; // a licensee step of a coded (post-M128) version
        var item = await PackItems.TemplateItemAsync(db, step.SourceTemplateId, ct);
        var steps = (item?["steps"] as JsonArray ?? []).OfType<JsonObject>();
        return step.PackStepCode is { } code
            ? steps.FirstOrDefault(s => string.Equals(Wrenchwell.Data.JsonText.StringOrNull(s, "code"), code, StringComparison.Ordinal)) // OR29: a malformed sibling never throws
            : steps.FirstOrDefault(s => string.Equals(Wrenchwell.Data.JsonText.StringOrNull(s, "label"), step.Label, StringComparison.Ordinal));
    }

    /// <summary>
    /// Run 15 R5 (FDA-07-AC1, FDA-11-AC3; spec Pack D R5 4.3; D7, F1625): the skip notice of a step whose snapshot says notify_on_skip. The
    /// notification type is the pack step item's own data (its notify_on_skip names it; no type is named in this module); the audience is the
    /// type's audience role at the order's site, else the site's Administrators (IAudienceNotifier), once per step (dedupe key the step id), in
    /// this transaction, audited workorders.checklist.skip_noticed. A step with no named type (or a type with nobody to tell) sends nothing.
    /// The notice states the fact only ("skipped step recorded").
    /// </summary>
    private async Task NotifySkippedAsync(WorkOrder w, WorkOrderStep step, CancellationToken ct)
    {
        var packStep = await PackStepAsync(step, ct);
        if (packStep?["notify_on_skip"] is not JsonValue v || !v.TryGetValue<string>(out var type) || string.IsNullOrWhiteSpace(type)) return;
        var data = await DataAsync(w, ct);
        data["step"] = step.Label;
        data["reason"] = step.SkipReason ?? string.Empty;
        var sent = await audience.SendAsync(type.Trim(), w.SiteId, data, WorkEntityTypes.WorkOrder, w.Id, $"skip:{step.Id:N}", null, ct);
        if (sent.Count == 0) return;
        await audit.WriteAsync(new AuditEntry(WorkR15Events.SkipNoticed, ChecklistEntityTypes.Step, step.Id, null,
            new { work_order_id = w.Id, number = w.Number, step_id = step.Id, label = step.Label, notice_type = type.Trim(), audience_count = sent.Count, fallback = sent.Fallback },
            step.SkipReason, SiteId: w.SiteId), ct);
    }
}
