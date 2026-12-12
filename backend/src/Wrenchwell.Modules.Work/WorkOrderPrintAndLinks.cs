using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 3 R7a: the print event (F125, WOM-38; the R6 gap), the QR deep link resolve (F127, WOM-39; spec 7.10) and the
/// broke-into-schedule override (F128, WOM-07 AC4; spec 7.4). Site scope: an order outside the caller's work_orders.view sites
/// answers like another organization's (404); the QR resolve answers one generic 404 for every miss (no existence oracle).
/// </summary>
public sealed partial class WorkOrderService
{
    private const int BrokeInReasonMax = 1000;

    /// <summary>
    /// POST /work-orders/{id}/printed (F125): the print view was opened. Audit only (the order, even a sealed one, is untouched):
    /// one workorders.workorder.printed per call, naming the person.
    /// </summary>
    public async Task PrintedAsync(Guid id, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.Printed, WorkEntityTypes.WorkOrder, w.Id, null,
            new { number = w.Number, status = w.Status, working_copy = w.Status != S.Closed }, SiteId: w.SiteId), ct);
        log.LogInformation("Work order {WorkOrderId} printed", w.Id);
    }

    /// <summary>The outcome of a QR resolve: the order, or a refusal (signed in without work_orders.view anywhere: 403, audited).</summary>
    public sealed record ByCodeResult(WorkOrderByCode? Order, bool Refused);

    /// <summary>
    /// GET /work-orders/by-code/{code} (F127; WOM-39 AC1, AC3, AC5): the order the opaque code names within the caller's organization
    /// and work_orders.view sites. A caller who holds work_orders.view nowhere is refused whatever the code (403 with no content,
    /// audited workorders.workorder.access_refused, the order's id when the code names one); every other miss (malformed, unknown,
    /// another organization's, another site's) is the same 404 qr_not_found. The answer carries the status first (9.2 rule 8).
    /// </summary>
    public async Task<ByCodeResult> ByCodeAsync(string? code, CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Areas.WorkOrders, Actions.View, ct);
        var trimmed = code?.Trim();
        var valid = WorkOrderLinks.IsQrCode(trimmed);
        if (sites is { Count: 0 })
        {
            var hitId = valid ? await db.Set<WorkOrder>().AsNoTracking().Where(w => w.QrCode == trimmed).Select(w => (Guid?)w.Id).SingleOrDefaultAsync(ct) : null;
            await audit.WriteAsync(new AuditEntry(WorkOrderEvents.AccessRefused, WorkEntityTypes.WorkOrder, hitId ?? Guid.Empty, null,
                new { via = "qr_link", found = hitId is not null }, "No permission to view work orders"), ct);
            log.LogInformation("QR link refused: the caller holds no work order view permission");
            return new ByCodeResult(null, true);
        }

        if (!valid) throw QrNotFound();
        var hit = await db.Set<WorkOrder>().AsNoTracking().SingleOrDefaultAsync(w => w.QrCode == trimmed, ct);
        if (hit is null || !await access.HasForSiteAsync(Areas.WorkOrders, Actions.View, hit.SiteId, ct)) throw QrNotFound();
        var labels = await StatusLabelsAsync(ct);
        return new ByCodeResult(new WorkOrderByCode(hit.Id, hit.Number, hit.Status, labels.GetValueOrDefault(hit.Status, hit.Status), S.IsSealed(hit.Status)), false);
    }

    private static CodedException QrNotFound() => new(404, WorkOrderLinks.NotFoundCode, "Work order not found or no access.");

    /// <summary>
    /// POST /work-orders/{id}/broke-in (F128; WOM-07 AC4; spec 7.4): a planner override of broke_into_schedule with a reason
    /// (work_orders.override at the order's site; the entry's work_orders.edit is overruled by the contract). The value becomes true or
    /// false (an override never sets it back to unknown) and is sticky; who, when and why are stored on the order (M043); audited
    /// workorders.workorder.broke_in_overridden with old, new, reason and user. Order of checks: 404, 403, 412, 409 (sealed), 422.
    /// </summary>
    public async Task<WorkOrderView> OverrideBrokeInAsync(Guid id, BrokeInOverrideRequest req, CancellationToken ct = default)
    {
        var w = await VisibleAsync(id, ct, track: true);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Override, w.SiteId, "You cannot override the broke-in value at this site.", ct);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != w.RowVersion) throw new ConcurrencyException(await ViewAsync(w, ct));
        if (S.IsSealed(w.Status)) throw SealedRefusal(w, "This work order is closed, cancelled or declined and cannot be changed.");
        var errors = new Dictionary<string, string[]>();
        var reason = Clean(req.Reason);
        if (reason is null) errors["reason"] = ["Give the reason for the override."];
        else if (reason.Length > BrokeInReasonMax) errors["reason"] = [$"Keep the reason to {BrokeInReasonMax} characters."];
        if (req.Value is null) errors["value"] = ["Say whether the order broke into the schedule."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var old = w.BrokeIntoSchedule;
        var by = actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;
        w.BrokeIntoSchedule = req.Value;
        w.BrokeInOverrideReason = reason;
        w.BrokeInOverriddenBy = by;
        w.BrokeInOverriddenAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.BrokeInOverridden, WorkEntityTypes.WorkOrder, w.Id,
            new { broke_into_schedule = old }, new { number = w.Number, broke_into_schedule = w.BrokeIntoSchedule, overridden_by = by, reason }, reason,
            SiteId: w.SiteId, FieldName: "broke_into_schedule"), ct);
        log.LogInformation("Work order {WorkOrderId} broke-in overridden ({Old} -> {New})", w.Id, old, w.BrokeIntoSchedule);
        return await ViewAsync(w, ct);
    }
}
