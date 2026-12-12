using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// A follow-up work order in one step (Run 3 R6b: WOM-32 AC1-AC5; Functional Spec Closeout v1 section 10.2; contract F109, F116).
/// "Needs more work" on the closeout screen (with the completion, same unit of work) and "Create follow-up" on the detail of a Completed
/// or Closed order create the child through the one creation routine (WorkOrderCreation, source follow_up, parent_work_order_id on the
/// CHILD): the live asset lines, the location and the context carried, the order-level files by reference (the same file objects, new
/// link rows), never planned, type Corrective by default, the safety flag derived afresh, unassigned. The parent row is never written (a
/// sealed parent stays sealed); its side of the link is an audit row (workorders.workorder.follow_up_created on the parent) and the
/// "Follow-ups" list by query. The client id makes the call idempotent: the same id returns the first follow-up.
/// </summary>
public sealed class FollowUpService(AppDbContext db, IAuditWriter audit, WorkOrderService orders, ILogger<FollowUpService> log)
{
    /// <summary>POST /work-orders/{id}/follow-ups (H8).</summary>
    public async Task<(WorkOrderView View, bool Replayed)> CreateAsync(Guid parentId, CreateFollowUpRequest req, CancellationToken ct = default)
    {
        var parent = await orders.VisibleOrderAsync(parentId, ct);
        await orders.Access.EnsureAsync(Areas.WorkOrders, Actions.Create, parent.SiteId, "You cannot create work orders at this site.", ct);
        if (!FollowUpMapping.Allowed(parent.Status))
        {
            throw new CodedException(409, AddendumCodes.FollowUpNotAllowed, "A follow-up is created from a completed or closed work order.");
        }

        var lines = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                           join a in db.Set<Asset>().AsNoTracking() on l.AssetId equals a.Id
                           where l.WorkOrderId == parent.Id && l.RemovedAt == null
                           orderby l.Sequence
                           select new { l.AssetId, a.Status }).ToListAsync(ct);
        // a retired or disposed asset cannot be put on a new order (WorkOrderCreation refuses it), so it is not carried
        var assetIds = lines.Where(l => AssetStatuses.IsLive(l.Status)).Select(l => l.AssetId).Distinct().ToList();
        var files = await db.Set<WorkOrderAttachment>().AsNoTracking().Where(a => a.WorkOrderId == parent.Id && a.StepId == null)
            .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Select(a => new { a.FileId, a.Label }).ToListAsync(ct);
        var round = await db.Set<WorkOrderCloseout>().AsNoTracking().Where(c => c.WorkOrderId == parent.Id).OrderByDescending(c => c.RoundNo).FirstOrDefaultAsync(ct);
        var note = WorkOrderService.Clean(round?.CompletionNote) ?? WorkOrderService.Clean(round?.WhatWasDone);
        var draft = FollowUpMapping.Map(new FollowUpParent(parent.Id, parent.Title, parent.Description, note, parent.Status, parent.PriorityId, parent.LocationId,
            assetIds, parent.PlannedWork, [.. files.Select(f => f.FileId).Distinct()]), req.Title, req.Description, req.PriorityId);
        var typeId = await DefaultTypeAsync(draft.TypeCode, ct) ?? parent.TypeId;

        var create = new CreateWorkOrder(req.ClientId, draft.Title, draft.Description, typeId, draft.PriorityId, draft.LocationId, draft.AssetIds, null, null, null, null,
            draft.PlannedWork, null, null);
        var (view, replayed) = await orders.CreateFromAsync(create, new WorkOrderOrigin(draft.Source, ParentWorkOrderId: parent.Id), ct);
        if (replayed)
        {
            if (view.ParentWorkOrderId != parent.Id) throw new CodedException(422, WorkOrderCodes.ClientIdConflict, "This id is already used by another work order.");
            return (view, true);
        }

        // photos and files by reference: the same file objects, new link rows on the child (never copies, never retyped)
        foreach (var fileId in draft.FileIds)
        {
            db.Add(new WorkOrderAttachment { Id = Ids.New(), WorkOrderId = view.Id, FileId = fileId, Label = files.First(f => f.FileId == fileId).Label });
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.FollowUpCreated, WorkEntityTypes.WorkOrder, parent.Id, null,
            new
            {
                number = parent.Number, follow_up_id = view.Id, follow_up_number = view.Number, parent_status = parent.Status, asset_ids = draft.AssetIds,
                file_ids = draft.FileIds, source = draft.Source,
            }, null, SiteId: parent.SiteId), ct);
        log.LogInformation("Follow-up work order {ChildId} created from work order {ParentId}", view.Id, parent.Id);
        return (await orders.GetAsync(view.Id, ct), false);
    }

    /// <summary>GET /work-orders/{id}/follow-ups: the children the caller may see (the parent's side of the link, by query).</summary>
    public async Task<IReadOnlyList<FollowUpItemView>> ListAsync(Guid parentId, CancellationToken ct = default)
    {
        var parent = await orders.VisibleOrderAsync(parentId, ct);
        var sites = await orders.Access.SitesAsync(Areas.WorkOrders, Actions.View, ct);
        var rows = db.Set<WorkOrder>().AsNoTracking().Where(w => w.ParentWorkOrderId == parent.Id);
        if (sites is not null) rows = rows.Where(w => sites.Contains(w.SiteId));
        var list = await rows.OrderBy(w => w.CreatedAt).ThenBy(w => w.Id).Select(w => new { w.Id, w.Number, w.Title, w.Status, w.CreatedAt }).ToListAsync(ct);
        var labels = await db.Set<WorkOrderStatusSetting>().AsNoTracking().ToDictionaryAsync(s => s.Status, s => s.Label, ct);
        return [.. list.Select(w => new FollowUpItemView(w.Id, w.Number, w.Title, w.Status, labels.GetValueOrDefault(w.Status, w.Status), w.CreatedAt))];
    }

    /// <summary>The active type of the code (with its type setting), or null when the organization has none.</summary>
    private async Task<Guid?> DefaultTypeAsync(string code, CancellationToken ct) =>
        await (from v in db.Set<ConfigListValue>().AsNoTracking()
               join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
               join s in db.Set<WorkOrderTypeSetting>().AsNoTracking() on v.Id equals s.TypeValueId
               where l.OwningArea == WorkOrderLists.Area && l.NameNormalized == WorkOrderTypeListNormalized && v.Code == code && v.Active
               select (Guid?)v.Id).FirstOrDefaultAsync(ct);

    private static readonly string WorkOrderTypeListNormalized = WorkOrderLists.Type.ToLowerInvariant();
}
