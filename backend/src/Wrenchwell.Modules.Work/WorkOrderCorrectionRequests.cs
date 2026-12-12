using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using R = Wrenchwell.Modules.Work.Contracts.AddendumRules;
using St = Wrenchwell.Modules.Work.Contracts.CorrectionRequestStates;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// "Ask for a fix" on a sealed work order (Run 3 R6b: WOM-30 AC5; Functional Spec Closeout v1 sections 4 and 6.3 SL3/SL4; contract F107,
/// F115). Any assignee of the order, or a holder of work_orders.execute at its site, asks with a reason (and the value they ask for); the
/// original value is read from the record by the server, so both show side by side. The holders of work_orders.correct at the site are
/// told (work_order_correction_requested). A correct holder files the request (an addendum that names it, in the same unit of work) or
/// declines it with a reason; a decided request is final. The R5a time row "Ask for a fix" is one entry point routed by the order's status
/// (<see cref="CorrectionRouting"/>): an open order keeps the R5a time correction, a Closed order makes a request here.
/// </summary>
public sealed class CorrectionRequestService(
    AppDbContext db,
    IAuditWriter audit,
    WorkOrderService orders,
    AddendumService addenda,
    WorkOrderNotices notices,
    IClock clock,
    ILogger<CorrectionRequestService> log)
{
    private const string RequestEntity = "Correction request";
    private const string TimeEntryEntity = "Time entry";

    private WorkAccess Access => orders.Access;

    public async Task<IReadOnlyList<CorrectionRequestView>> ListAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var rows = await db.Set<WorkOrderCorrectionRequest>().AsNoTracking().Where(r => r.WorkOrderId == w.Id).OrderBy(r => r.RecordedAt).ThenBy(r => r.Id).ToListAsync(ct);
        return await ViewsAsync(w, rows, ct);
    }

    // ------------------------------------------------------------------------------------------------ SL3 request

    /// <summary>POST /work-orders/{id}/correction-requests (SL3).</summary>
    public async Task<CorrectionRequestView> RequestAsync(Guid workOrderId, RequestCorrectionRequest req, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        return await RequestOnAsync(w, req, ct);
    }

    /// <summary>
    /// F107: the time row's "Ask for a fix" on a Closed order becomes a correction request of the time entry (null when the order is not
    /// Closed: the R5a time correction applies).
    /// </summary>
    public async Task<CorrectionRequestView?> AskFixOnClosedAsync(Guid workOrderId, Guid entryId, AskFixRequest req, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        if (CorrectionRouting.For(w.Status) != CorrectionRouting.CorrectionRequest) return null;
        if (!await db.Set<TimeEntry>().AsNoTracking().AnyAsync(e => e.Id == entryId && e.WorkOrderId == w.Id, ct)) throw new NotFoundException(TimeEntryEntity);
        return await RequestOnAsync(w, new RequestCorrectionRequest(R.TargetTimeEntry, entryId, req.Reason, req.RequestedValue, null), ct);
    }

    private async Task<CorrectionRequestView> RequestOnAsync(WorkOrder w, RequestCorrectionRequest req, CancellationToken ct)
    {
        if (!await MayRequestAsync(w, ct)) throw new ForbiddenException("Only the people assigned to this order, or who carry out work at this site, can ask for a fix.");
        if (CorrectionRouting.For(w.Status) != CorrectionRouting.CorrectionRequest)
        {
            throw new CodedException(409, AddendumCodes.NotSealed, "This order is not closed. Ask for a fix on the time entry, or change the order directly.");
        }

        var errors = new Dictionary<string, string[]>();
        var reason = WorkOrderService.Clean(req.Reason);
        if (reason is null) errors["reason"] = ["Say what is wrong and why."];
        else if (reason.Length > R.ReasonMax) errors["reason"] = [$"Keep the reason to {R.ReasonMax} characters."];
        var kind = req.TargetKind?.Trim();
        if (kind is null || !R.TargetKinds.Contains(kind, StringComparer.Ordinal)) errors["targetKind"] = ["Choose what should be corrected."];
        if (R.NeedsTargetId(kind) && req.TargetId is null) errors["targetId"] = ["Choose the record that should be corrected."];
        if (req.RequestedValue is { Length: > R.TextMax }) errors["requestedValue"] = [$"Keep the value to {R.TextMax} characters."];
        if (kind == R.TargetField && WorkOrderService.Clean(req.FieldName) is null) errors["fieldName"] = ["Choose the field that should be corrected."];
        if (errors.Count > 0) throw new ValidationException(errors);

        // F115: the original value is read from the record (a field by its view name; a time entry's hours unless another field is named)
        var field = WorkOrderService.Clean(req.FieldName) ?? (kind == R.TargetTimeEntry ? "hours" : null);
        // CSE-11 (F153): a cost field (estimatedCost) is treated like target kind cost: without view_costs the original is not read
        var cost = kind == R.TargetCost || (kind == R.TargetField && AddendumService.IsCostField(field));
        var original = cost && !await Access.HasForSiteAsync(Areas.WorkOrders, Actions.ViewCosts, w.SiteId, ct)
            ? null
            : await addenda.OldValueAsync(w, kind!, req.TargetId, field, ct);
        var now = clock.UtcNow;
        var row = new WorkOrderCorrectionRequest
        {
            Id = Ids.New(), WorkOrderId = w.Id, TargetKind = kind!, TargetId = req.TargetId, RequestedBy = orders.Me, Reason = reason!, OriginalValue = original,
            RequestedValue = req.RequestedValue, OccurredAt = now, RecordedAt = now, Status = St.Requested,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(AddendumEvents.CorrectionRequested, AddendumEntityTypes.CorrectionRequest, row.Id, null,
            new
            {
                work_order_id = w.Id, number = w.Number, target_kind = row.TargetKind, target_id = row.TargetId, field_name = field, original_value = row.OriginalValue,
                requested_value = row.RequestedValue, requested_by = row.RequestedBy, status = row.Status,
            }, reason, w.SiteId), ct);

        // SL3: the holders of work_orders.correct at the site are told (never the requester)
        var office = await notices.UsersWithAsync(Areas.WorkOrders, Actions.Correct, w.SiteId, ct);
        var person = (await orders.NamesAsync([orders.Me], ct)).GetValueOrDefault(orders.Me, string.Empty);
        await notices.TimeEntryNoticeAsync(w, AddendumNotices.CorrectionRequested, office, $"{row.Id:N}", false, ct, ("person", person));
        log.LogInformation("Correction requested on closed work order {WorkOrderId} (target {TargetKind})", w.Id, row.TargetKind);
        return (await ViewsAsync(w, [row], ct))[0];
    }

    /// <summary>SL3 "who": any assignee of the order (live or earlier), or work_orders.execute at its site.</summary>
    private async Task<bool> MayRequestAsync(WorkOrder w, CancellationToken ct)
    {
        if (Access.IsSystem) return true;
        if (await Access.HasForSiteAsync(Areas.WorkOrders, Actions.Execute, w.SiteId, ct)) return true;
        var me = Access.ActorId;
        return await db.Set<WorkOrderAssignment>().AsNoTracking().AnyAsync(a => a.WorkOrderId == w.Id && a.AssigneeUserId == me, ct);
    }

    // ------------------------------------------------------------------------------------------------ SL4 decide

    /// <summary>POST .../correction-requests/{id}/file: the addendum (H1 fields) that files the request, in the same unit of work.</summary>
    public async Task<CorrectionRequestView> FileAsync(Guid workOrderId, Guid requestId, AddAddendumRequest body, CancellationToken ct = default)
    {
        var (w, _) = await DecidableAsync(workOrderId, requestId, ct);
        await addenda.AddAsync(w.Id, body with { CorrectionRequestId = requestId }, ct);
        var row = await db.Set<WorkOrderCorrectionRequest>().AsNoTracking().SingleAsync(r => r.Id == requestId, ct);
        return (await ViewsAsync(w, [row], ct))[0];
    }

    /// <summary>POST .../correction-requests/{id}/decline: the reason is required; the request is final.</summary>
    public async Task<CorrectionRequestView> DeclineAsync(Guid workOrderId, Guid requestId, DeclineCorrectionRequest body, CancellationToken ct = default)
    {
        var w0 = await orders.VisibleOrderAsync(workOrderId, ct);
        await Access.EnsureAsync(Areas.WorkOrders, Actions.Correct, w0.SiteId, "You cannot decide correction requests at this site.", ct);
        var reason = WorkOrderService.Clean(body.Reason) ?? throw new ValidationException("reason", "Give the reason for declining.");
        if (reason.Length > R.ReasonMax) throw new ValidationException("reason", $"Keep the reason to {R.ReasonMax} characters.");
        var (w, row) = await DecidableAsync(workOrderId, requestId, ct);
        row.Status = St.Declined;
        row.DeclineReason = reason;
        row.DecidedBy = orders.Me;
        row.DecidedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(AddendumEvents.CorrectionDeclined, AddendumEntityTypes.CorrectionRequest, row.Id, new { status = St.Requested },
            new { work_order_id = w.Id, number = w.Number, status = row.Status, decided_by = row.DecidedBy }, reason, w.SiteId), ct);
        log.LogInformation("Correction request {RequestId} declined on work order {WorkOrderId}", row.Id, w.Id);
        return (await ViewsAsync(w, [row], ct))[0];
    }

    /// <summary>The order (404 scope), work_orders.correct (403), the request of the order (404) still requested (409).</summary>
    private async Task<(WorkOrder W, WorkOrderCorrectionRequest Row)> DecidableAsync(Guid workOrderId, Guid requestId, CancellationToken ct)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        await Access.EnsureAsync(Areas.WorkOrders, Actions.Correct, w.SiteId, "You cannot decide correction requests at this site.", ct);
        var row = await db.Set<WorkOrderCorrectionRequest>().SingleOrDefaultAsync(r => r.Id == requestId && r.WorkOrderId == w.Id, ct) ?? throw new NotFoundException(RequestEntity);
        if (!St.CanDecide(row.Status)) throw new CodedException(409, AddendumCodes.RequestDecided, $"This correction request is already {row.Status}.");
        return (w, row);
    }

    private async Task<List<CorrectionRequestView>> ViewsAsync(WorkOrder w, IReadOnlyList<WorkOrderCorrectionRequest> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var costs = await Access.HasForSiteAsync(Areas.WorkOrders, Actions.ViewCosts, w.SiteId, ct);
        var names = await orders.NamesAsync(rows.Select(r => r.RequestedBy).Concat(rows.Where(r => r.DecidedBy != null).Select(r => r.DecidedBy!.Value)), ct);
        HashSet<Guid> costFields = costs ? [] : await CostFieldRequestsAsync(rows, ct);
        return [.. rows.Select(r =>
        {
            // CSE-11 (F153): a request on a cost field (estimatedCost) is a cost too; the server decides and says so in valuesHidden
            var hide = !costs && (r.TargetKind == R.TargetCost || costFields.Contains(r.Id));
            return new CorrectionRequestView(r.Id, r.WorkOrderId, r.Status, r.TargetKind, r.TargetId, r.Reason, hide ? null : r.OriginalValue, hide ? null : r.RequestedValue,
                r.RequestedBy, names.GetValueOrDefault(r.RequestedBy), r.RecordedAt, r.AddendumId, r.DecidedBy, r.DecidedBy is { } d ? names.GetValueOrDefault(d) : null,
                r.DecidedAt, r.DeclineReason, hide);
        })];
    }

    /// <summary>
    /// CSE-11 (F153): the field-target requests whose field is a cost field. The request row keeps no field name (M042); the field is
    /// the one recorded in the request's own workorders.correction.requested audit event (field_name), written in the same unit of
    /// work as the row. A field request whose event cannot be read is treated as a cost (withheld: fail closed).
    /// </summary>
    private async Task<HashSet<Guid>> CostFieldRequestsAsync(IReadOnlyList<WorkOrderCorrectionRequest> rows, CancellationToken ct)
    {
        var ids = rows.Where(r => r.TargetKind == R.TargetField).Select(r => r.Id).ToList();
        if (ids.Count == 0) return [];
        var events = await db.Set<AuditEvent>().AsNoTracking()
            .Where(e => e.Action == AddendumEvents.CorrectionRequested && e.EntityType == AddendumEntityTypes.CorrectionRequest && ids.Contains(e.EntityId))
            .Select(e => new { e.EntityId, e.NewValue }).ToListAsync(ct);
        var fields = new Dictionary<Guid, string?>();
        foreach (var e in events)
        {
            string? field = null;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(e.NewValue ?? "{}");
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty("field_name", out var f)
                    && f.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    field = f.GetString();
                }
            }
            catch (System.Text.Json.JsonException)
            {
                field = null;
            }

            fields[e.EntityId] = field;
        }

        return [.. ids.Where(id => !fields.TryGetValue(id, out var field) || field is null || AddendumService.IsCostField(field))];
    }
}
