using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using R = Wrenchwell.Modules.Work.Contracts.AddendumRules;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Addenda of a sealed work order (Run 3 R6b: WOM-30 AC1-AC5, WOM-23 AC3, PEN-13 AC2, WOM-64 AC4; Functional Spec Closeout v1 sections 4,
/// 6.3 SL2 and 9.2 rules 1-4; contract F105, F106). A Closed order is never edited: a correction is a dated addendum with a reason,
/// recorded by a holder of work_orders.correct at the order's site. The old value is READ FROM THE RECORD (never from the client); the
/// frozen cost is never changed (cost_impact_note is informational); a signature only when one is given (the default signature policy
/// asks none). Addenda are append-only (M042 trigger). WRITE ORDER (M042): the addendum (with its signature id already set), its
/// signature, then the correction request it files. The order row is never written, so its row version and seal stay as they were.
/// </summary>
public sealed class AddendumService(
    AppDbContext db,
    IAuditWriter audit,
    WorkOrderService orders,
    SignatureService signatures,
    TimeEntryService time,
    IClock clock,
    IEnumerable<IWorkOrderTransitionListener> listeners,
    ILogger<AddendumService> log)
{
    private const string AddendumEntity = "Addendum";
    private const string MeaningAcknowledged = "acknowledged";

    private WorkAccess Access => orders.Access;

    // ------------------------------------------------------------------------------------------------ read

    /// <summary>GET /work-orders/{id}/addenda: in seq order, each labelled "Addendum"; cost values only for view_costs holders.</summary>
    public async Task<IReadOnlyList<AddendumView>> ListAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var rows = await db.Set<WorkOrderAddendum>().AsNoTracking().Where(a => a.WorkOrderId == w.Id).OrderBy(a => a.Seq).ToListAsync(ct);
        return await ViewsAsync(w, rows, ct);
    }

    private async Task<List<AddendumView>> ViewsAsync(WorkOrder w, IReadOnlyList<WorkOrderAddendum> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var costs = await Access.HasForSiteAsync(Areas.WorkOrders, Actions.ViewCosts, w.SiteId, ct);
        var ids = rows.Select(r => r.Id).ToList();
        var links = await db.Set<WorkOrderAttachment>().AsNoTracking().Where(a => a.WorkOrderId == w.Id && a.AddendumId != null && ids.Contains(a.AddendumId.Value))
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).ToListAsync(ct);
        var fileIds = links.Select(l => l.FileId).Distinct().ToList();
        var files = fileIds.Count == 0 ? new Dictionary<Guid, FileObject>()
            : await db.Set<FileObject>().AsNoTracking().Where(f => fileIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, ct);
        var names = await orders.NamesAsync(rows.Select(r => r.CreatedBy), ct);
        return [.. rows.Select(r =>
        {
            // the cost a correction talks about is shown only to view_costs holders (spec 12; WOM-18 AC4)
            // CSE-11 (F153): a cost field (estimatedCost) is a cost too; the server decides and says so in valuesHidden
            var hide = !costs && (r.TargetKind == R.TargetCost || (r.TargetKind == R.TargetField && IsCostField(r.FieldName)));
            var attachments = links.Where(l => l.AddendumId == r.Id).Select(l =>
            {
                var f = files.GetValueOrDefault(l.FileId);
                var type = f?.ContentType ?? string.Empty;
                return new AddendumAttachmentView(l.Id, l.FileId, f?.OriginalName ?? string.Empty, type, f?.SizeBytes ?? 0L, l.Label, type is "image/jpeg" or "image/png");
            }).ToList();
            return new AddendumView(r.Id, r.WorkOrderId, r.Seq, R.Label, r.Reason, r.TargetKind, r.TargetId, r.FieldName, hide ? null : r.OldValue, hide ? null : r.NewValue,
                r.Body, costs ? r.CostImpactNote : null, r.CorrectionRequestId, r.CreatedBy, names.GetValueOrDefault(r.CreatedBy), r.OccurredAt, r.RecordedAt, r.SignatureId,
                attachments, hide);
        })];
    }

    // ------------------------------------------------------------------------------------------------ SL2 add

    /// <summary>
    /// POST /work-orders/{id}/addenda (SL2): work_orders.correct at the site (403); only a Closed order (409 wo_not_sealed); the fields
    /// (422); the old value read from the record; with correctionRequestId, the request of this order still requested is filed by it
    /// (SL4, same unit of work).
    /// </summary>
    public async Task<AddendumView> AddAsync(Guid workOrderId, AddAddendumRequest req, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        await Access.EnsureAsync(Areas.WorkOrders, Actions.Correct, w.SiteId, "You cannot record addenda at this site.", ct);
        if (!R.Allowed(w.Status))
        {
            throw new CodedException(409, AddendumCodes.NotSealed, "Addenda are for closed work orders. This order is not closed: change it directly.");
        }

        var kind = req.TargetKind?.Trim();
        if (kind == ChecklistEntityTypes.Step) kind = R.TargetStep; // Run 9 R6 (PEN-45-AC6, T6): the step's table name is accepted for a step target
        // WOM-23 AC3 (Developer fork): an "attachment" addendum without a target adds a NEW file after close; its target is the order itself
        var targetId = kind == R.TargetAttachment && req.TargetId is null ? w.Id : req.TargetId;
        var field = WorkOrderService.Clean(req.FieldName);
        if (kind == R.TargetTimeEntry && field is null) field = TimeFields.Hours;
        var errors = R.Errors(new AddendumInput(req.Reason, kind, targetId, field, req.NewValue, req.Body, req.CostImpactNote, false));
        if (errors.Count > 0) throw new ValidationException(errors.ToDictionary(e => e.Key, e => new[] { e.Value }));

        var oldValue = await OldValueAsync(w, kind!, targetId, field, ct);
        if (kind == R.TargetStep && field == InstrumentField) await EnsureInstrumentAsync(req.NewValue, ct); // Run 9 R6 (PEN-45-AC6)
        // Run 4 R4 (PMS-12 AC6, K50): a corrected completion instant is an ISO 8601 instant, not in the future and not after the close
        DateTimeOffset? correctedCompletion = null;
        if (kind == R.TargetField && field == CompletedAtField)
        {
            // review fix round 1 (F5): only an ISO 8601 instant with an explicit offset or Z (never read in the server's zone)
            var text = req.NewValue?.Trim();
            if (text is null || !ExplicitInstant.IsMatch(text)
                || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var corrected))
            {
                throw new ValidationException("newValue", "Enter the corrected completion time as an ISO 8601 instant with its offset.");
            }

            if (corrected > clock.UtcNow.AddMinutes(FutureToleranceMinutes) || (w.LastClosedAt ?? w.FirstClosedAt) is { } closed && corrected > closed)
            {
                throw new ValidationException("newValue", "The corrected completion time cannot be after the close or in the future.");
            }

            // review fix round 2 (G1): the only lower bound is the first START event; without one, the first status event of any kind (import,
            // create, ...). Never CreatedAt: an imported or late-entered order records work done before the row existed.
            var events = db.Set<WorkOrderStatusEvent>().AsNoTracking().Where(x => x.WorkOrderId == w.Id);
            var firstStart = await events.Where(x => x.Transition == WorkOrderTransitions.Start).MinAsync(x => (DateTimeOffset?)x.OccurredAt, ct);
            var floor = firstStart ?? await events.MinAsync(x => (DateTimeOffset?)x.OccurredAt, ct);
            // Developer ruling RS-1 (K175): an imported order has one status event at its historical close and no start; its recorded historical
            // completion (first_completed_at) is the floor when earlier, so the order's own completion stays correctable
            if (firstStart is null && w.Imported && w.FirstCompletedAt is { } recorded && (floor is null || recorded < floor)) floor = recorded;
            // review fix round 3 (H3): no status history at all leaves nothing to anchor a corrected completion to: refused, never unbounded
            if (floor is null) throw new ValidationException("newValue", "This work order has no status history to anchor the correction.");
            if (floor is { } earliest && corrected < earliest)
            {
                throw new ValidationException("newValue", firstStart is not null
                    ? "The corrected completion time cannot be before the work was first started."
                    : "The corrected completion time cannot be before the first recorded status of the work order.");
            }

            correctedCompletion = corrected.ToUniversalTime();
        }

        WorkOrderCorrectionRequest? request = null;
        if (req.CorrectionRequestId is { } rid)
        {
            request = await db.Set<WorkOrderCorrectionRequest>().SingleOrDefaultAsync(r => r.Id == rid && r.WorkOrderId == w.Id, ct)
                      ?? throw new ValidationException("correctionRequestId", "Choose a correction request of this work order.");
            if (!CorrectionRequestStates.CanDecide(request.Status))
            {
                throw new CodedException(409, AddendumCodes.RequestDecided, $"This correction request is already {request.Status}.");
            }
        }

        var now = clock.UtcNow;
        var occurred = req.OccurredAt?.ToUniversalTime() ?? now;
        if (occurred > now.AddMinutes(FutureToleranceMinutes)) throw new ValidationException("occurredAt", "The time cannot be in the future.");
        // CSE-10 (F152): an addendum happens after the order's last close; it is never dated before the sign-off it corrects
        if ((w.LastClosedAt ?? w.FirstClosedAt) is { } closedAt && occurred < closedAt)
        {
            throw new ValidationException("occurredAt", "An addendum is recorded after the close.");
        }

        // Gate 4 CR-1 (F156): the acknowledger's factors are checked BEFORE this unit locks or writes anything; signed below from this result
        var addendumId = Ids.New();
        var verified = req.Signature is { } given
            ? await signatures.PreVerifyAsync(w, AddendaValues.SignatureSubjectType, addendumId, SignatureValues.RoleAcknowledger, MeaningAcknowledged, given, ct)
            : null;

        // seq per order (max + 1): the order row is locked for the insert, so two addenda at the same moment never take the same number
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM app.work_order WHERE id = {w.Id} FOR UPDATE", ct);
        var seqs = await db.Set<WorkOrderAddendum>().AsNoTracking().Where(a => a.WorkOrderId == w.Id).Select(a => a.Seq).ToListAsync(ct);
        var addendum = new WorkOrderAddendum
        {
            Id = addendumId, WorkOrderId = w.Id, Seq = R.NextSeq(seqs), Reason = req.Reason!.Trim(), TargetKind = kind!, TargetId = targetId, FieldName = field,
            OldValue = oldValue, NewValue = req.NewValue, Body = WorkOrderService.Clean(req.Body), CostImpactNote = WorkOrderService.Clean(req.CostImpactNote),
            CorrectionRequestId = request?.Id, OccurredAt = occurred, RecordedAt = now, SignatureId = req.Signature is null ? null : Ids.New(),
        };
        db.Add(addendum);
        await db.SaveChangesAsync(ct);

        if (verified is not null)
        {
            await signatures.SignForCloseoutAsync(w, verified, Content(w, addendum), ct, addendum.SignatureId);
        }

        await audit.WriteAsync(new AuditEntry(AddendumEvents.Added, AddendumEntityTypes.Addendum, addendum.Id,
            new Dictionary<string, object?> { ["old_value"] = addendum.OldValue },
            new Dictionary<string, object?>
            {
                ["work_order_id"] = w.Id, ["number"] = w.Number, ["seq"] = addendum.Seq, ["target_kind"] = addendum.TargetKind, ["target_id"] = addendum.TargetId,
                ["field_name"] = addendum.FieldName, ["new_value"] = addendum.NewValue, ["body"] = addendum.Body, ["cost_impact_note"] = addendum.CostImpactNote,
                ["correction_request_id"] = addendum.CorrectionRequestId, ["occurred_at"] = addendum.OccurredAt, ["signature_id"] = addendum.SignatureId,
                ["source"] = "addendum",
            }, addendum.Reason, w.SiteId, addendum.FieldName), ct);

        if (request is not null)
        {
            request.Status = CorrectionRequestStates.Filed;
            request.AddendumId = addendum.Id;
            request.DecidedBy = orders.Me;
            request.DecidedAt = now;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(AddendumEvents.CorrectionFiled, AddendumEntityTypes.CorrectionRequest, request.Id,
                new { status = CorrectionRequestStates.Requested },
                new { work_order_id = w.Id, number = w.Number, status = request.Status, addendum_id = addendum.Id, decided_by = request.DecidedBy }, addendum.Reason, w.SiteId), ct);
        }

        if (correctedCompletion is { } at && w.PmCycleId is not null)
        {
            // K50: the modules following the order (PM completion) hear the corrected completion in this transaction; the order row is not written
            var e = new WorkOrderTransitionEvent(w.Id, w.Number, w.SiteId, w.PmScheduleId, w.PmCycleId, WorkOrderCompletionCorrection.Transition, w.Status, w.Status, at, null,
                addendum.Reason);
            foreach (var listener in listeners) await listener.OnTransitionAsync(e, ct);
        }

        log.LogInformation("Addendum {Seq} recorded on work order {WorkOrderId} (target {TargetKind})", addendum.Seq, w.Id, addendum.TargetKind);
        return (await ViewsAsync(w, [addendum], ct))[0];
    }

    private const int FutureToleranceMinutes = 2;

    /// <summary>F5: an ISO 8601 date and time with an explicit offset or Z (a value without one is refused, never read in the server's zone).</summary>
    private static readonly System.Text.RegularExpressions.Regex ExplicitInstant = new(
        @"^\d{4}-\d{2}-\d{2}[Tt ]\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?([Zz]|[+-]\d{2}(:?\d{2})?)$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static JsonObject Content(WorkOrder w, WorkOrderAddendum a) => new()
    {
        ["workOrderId"] = w.Id.ToString(), ["number"] = w.Number, ["addendumId"] = a.Id.ToString(), ["seq"] = a.Seq, ["reason"] = a.Reason, ["targetKind"] = a.TargetKind,
        ["targetId"] = a.TargetId?.ToString(), ["fieldName"] = a.FieldName, ["oldValue"] = a.OldValue, ["newValue"] = a.NewValue, ["body"] = a.Body,
        ["occurredAt"] = a.OccurredAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
    };

    /// <summary>The addendum of the order (404 otherwise) - the parent of an addendum attachment.</summary>
    internal async Task<WorkOrderAddendum> OfOrderAsync(WorkOrder w, Guid addendumId, CancellationToken ct) =>
        await db.Set<WorkOrderAddendum>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == addendumId && a.WorkOrderId == w.Id, ct) ?? throw new NotFoundException(AddendumEntity);

    // ------------------------------------------------------------------------------------------------ the old value, read from the record (F105, F115)

    /// <summary>CSE-11 (F153): the order fields that hold a cost (shown only to work_orders.view_costs holders, like target kind cost).</summary>
    private static readonly string[] CostFieldNames = ["estimatedCost"];

    internal static bool IsCostField(string? field) => field is not null && CostFieldNames.Contains(field, StringComparer.Ordinal);

    /// <summary>The order fields an addendum may correct, by their view (JSON) names.</summary>
    private static readonly string[] OrderFields =
        ["title", "description", "priorityId", "typeId", "closeoutLevel", "locationId", "dueDate", "estimatedHours", "estimatedCost", "contactUserId", "plannedWork", "safetyFlag",
         CompletedAtField];

    /// <summary>Run 4 R4 (K50): the completion instant of the order (the PM completion listener recomputes the next due from a correction).</summary>
    private const string CompletedAtField = "completedAt";

    private static class TimeFields
    {
        public const string Hours = "hours";
        public const string OccurredAt = "occurredAt";
        public const string Note = "note";
    }

    private static readonly string[] StepFields = ["result", "valueText", "valueNumber", "choiceValue", "unit", "note", InstrumentField];

    /// <summary>Run 9 R6 (PEN-45-AC6, SAF-45c): the instrument of a closed order's reading is corrected by an addendum naming the right instrument.</summary>
    internal const string InstrumentField = "instrument_asset_id";

    private static readonly string[] CostFields = ["laborCost", "partsCost", "otherCost", "totalCost"];

    private static string Text(decimal d) => d.ToString(CultureInfo.InvariantCulture);

    /// <summary>Run 9 R6 (PEN-45-AC6): the corrected instrument is a measuring instrument the caller can see (unknown or hidden: the unknown-asset 404).</summary>
    private async Task EnsureInstrumentAsync(string? value, CancellationToken ct)
    {
        if (!Guid.TryParse(value?.Trim(), out var id)) throw new ValidationException("newValue", "Name the instrument by its asset id.");
        var asset = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == id).Select(a => new { a.LocationId, a.MeasuringInstrument }).SingleOrDefaultAsync(ct)
                    ?? throw new NotFoundException("Asset");
        var site = await R5Reads.SiteOfLocationAsync(db, asset.LocationId, ct) ?? throw new NotFoundException("Asset");
        if (!await Access.HasForSiteAsync(Areas.Assets, Actions.View, site, ct)) throw new NotFoundException("Asset");
        if (!asset.MeasuringInstrument) throw new CodedException(422, WorkR6Codes.NotAnInstrument, WorkR6Codes.NotAnInstrumentText);
    }

    /// <summary>
    /// The current value of the target, read from the record: a field of the order (by its view name), a time entry's hours, time or note
    /// (after its filed corrections), a step's result or value, an attachment's label and file, the order's frozen cost; null for other.
    /// A target that is not of this order is a field error on targetId; an unknown field a field error on fieldName.
    /// </summary>
    internal async Task<string?> OldValueAsync(WorkOrder w, string kind, Guid? targetId, string? field, CancellationToken ct)
    {
        switch (kind)
        {
            case R.TargetField:
                if (targetId is { } t && t != w.Id) throw new ValidationException("targetId", "A field correction names a field of this work order.");
                return await OrderFieldAsync(w, field!, ct);
            case R.TargetTimeEntry:
            {
                var v = await time.EffectiveOfAsync(w.Id, targetId!.Value, ct) ?? throw new ValidationException("targetId", "Choose a time entry of this work order.");
                return field switch
                {
                    TimeFields.Hours => v.Hours is { } h ? Text(h) : null,
                    TimeFields.OccurredAt => v.OccurredAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                    TimeFields.Note => v.Note,
                    _ => throw new ValidationException("fieldName", "Choose hours, occurredAt or note of the time entry."),
                };
            }

            case R.TargetStep:
            {
                var s = await db.Set<WorkOrderStep>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == targetId && x.WorkOrderId == w.Id, ct)
                        ?? throw new ValidationException("targetId", "Choose a step of this work order.");
                return (field ?? StepFields[0]) switch
                {
                    "result" => s.Result,
                    "valueText" => s.ValueText,
                    "valueNumber" => s.ValueNumber is { } n ? Text(n) : null,
                    "choiceValue" => s.ChoiceValue,
                    "unit" => s.Unit,
                    "note" => s.Note,
                    InstrumentField => s.InstrumentAssetId?.ToString("D"),
                    _ => throw new ValidationException("fieldName", "Choose " + string.Join(", ", StepFields) + " of the step."),
                };
            }

            case R.TargetAttachment:
            {
                if (targetId == w.Id) return null; // a new file after close: nothing was there before
                var a = await db.Set<WorkOrderAttachment>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == targetId && x.WorkOrderId == w.Id, ct)
                        ?? throw new ValidationException("targetId", "Choose an attachment of this work order.");
                var name = await db.Set<FileObject>().AsNoTracking().Where(f => f.Id == a.FileId).Select(f => f.OriginalName).SingleOrDefaultAsync(ct);
                return $"{name} ({a.Label})";
            }

            case R.TargetCost:
            {
                await Access.EnsureAsync(Areas.WorkOrders, Actions.ViewCosts, w.SiteId, "You cannot see work order costs at this site.", ct);
                if (targetId is { } costTarget && costTarget != w.Id) throw new ValidationException("targetId", "A cost correction names this work order.");
                decimal? value = (field ?? "totalCost") switch
                {
                    "laborCost" => w.LaborCost,
                    "partsCost" => w.PartsCost,
                    "otherCost" => w.OtherCost,
                    "totalCost" => w.TotalCost,
                    _ => throw new ValidationException("fieldName", "Choose " + string.Join(", ", CostFields) + "."),
                };
                return value is { } d ? Text(d) : null;
            }

            default:
                return null;
        }
    }

    private async Task<string?> OrderFieldAsync(WorkOrder w, string field, CancellationToken ct)
    {
        async Task<string?> Label(Guid id) => await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.Id == id).Select(v => v.Label).SingleOrDefaultAsync(ct);
        switch (field)
        {
            case "title": return w.Title;
            case "description": return w.Description;
            // the view's id names and their label names (priority, type, location, contact) read the same field
            case "priorityId" or "priority" or "priorityLabel": return await Label(w.PriorityId);
            case "typeId" or "type" or "typeLabel": return await Label(w.TypeId);
            case "closeoutLevel": return w.CloseoutLevel;
            case "locationId" or "location" or "locationName":
                return await db.Set<LocationNode>().AsNoTracking().Where(n => n.Id == w.LocationId).Select(n => n.Name).SingleOrDefaultAsync(ct);
            case "dueDate": return w.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            case "estimatedHours": return w.EstimatedHours is { } h ? Text(h) : null;
            case "estimatedCost":
                await Access.EnsureAsync(Areas.WorkOrders, Actions.ViewCosts, w.SiteId, "You cannot see work order costs at this site.", ct);
                return w.EstimatedCost is { } c ? Text(c) : null;
            case "contactUserId" or "contact" or "contactUserName": return w.ContactUserId is { } u ? (await orders.NamesAsync([u], ct)).GetValueOrDefault(u) : null;
            case "plannedWork": return w.PlannedWork ? "true" : "false";
            case "safetyFlag": return w.SafetyFlag ? "true" : "false";
            case CompletedAtField: return (w.LastCompletedAt ?? w.FirstCompletedAt)?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
            default: throw new ValidationException("fieldName", "Choose a field of the work order: " + string.Join(", ", OrderFields) + ".");
        }
    }
}
