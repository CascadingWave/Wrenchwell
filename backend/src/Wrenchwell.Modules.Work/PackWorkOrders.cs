using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 14 R4 (REF-41; spec 4.9; RR15, D5): <see cref="IPackWorkOrders"/> over the one creation routine. The template is the organization's
/// ACTIVE work order template carrying the pack code and item code (M241, stamped by <see cref="PackWorkOrderTemplateProvisioner"/>); its type,
/// title, description, checklist and planned flag prefill the order (Start from template, source template); the priority is the first of the
/// list (the defect order precedent); the location is the asset's. A person only; work_orders.create at the asset's site (403); unassigned.
/// </summary>
public sealed partial class WorkOrderService : IPackWorkOrders
{
    public async Task<PackWorkOrder> CreateFromTemplateAsync(string packCode, string templateItemCode, Guid assetId, DateOnly? dueOn, Guid id, CancellationToken ct = default)
    {
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source))
            throw new CodedException(403, RegulatedActorGuard.Code, "Only a person can create a work order on a regulated pack record.");
        var template = await db.Set<WorkOrderTemplate>().AsNoTracking()
                           .Where(t => t.PackCode == packCode && t.PackItemCode == templateItemCode && t.Status == ChecklistValues.Active).FirstOrDefaultAsync(ct)
                       ?? throw new CodedException(422, PackWorkOrderCodes.TemplateUnknown, $"The work order template {templateItemCode} is not in the pack.",
                           new Dictionary<string, object?> { ["field"] = "templateCode" });
        var asset = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => new { a.Id, a.LocationId }).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Asset");
        var site = await db.Database.SqlQuery<Guid>($"""
            SELECT r.id AS "Value" FROM app.location_closure c JOIN app.location_node r ON r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root
            WHERE c.descendant_id = {asset.LocationId}
            """).Select(g => (Guid?)g).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("Asset");
        if (!await access.HasForSiteAsync(Areas.WorkOrders, Actions.Create, site, ct)) throw new ForbiddenException("You need work_orders.create at this site.");
        // Run 14 R4 review fix R4-1: a supplied id naming an EXISTING order is the replay answer only when that order is on this asset at this
        // site (the template, asset, site and work_orders.create checks above ran first); any other existing id answers like an unknown order
        // (404, no existence or site oracle). The caller decides whether the order is already linked to its record.
        if (await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == id).Select(w => new { w.Id, w.Number, w.Status, w.WorkOrderTemplateId, w.TypeId, w.SiteId })
                .SingleOrDefaultAsync(ct) is { } existing)
        {
            // fix delta nit: and only for the template it was made from (an id of another template is not usable for this one)
            if (existing.SiteId != site || existing.WorkOrderTemplateId != template.Id || !await db.Set<WorkOrderAsset>().AsNoTracking().AnyAsync(l => l.WorkOrderId == existing.Id && l.AssetId == asset.Id, ct))
                throw new NotFoundException("Work order");
            return new PackWorkOrder(existing.Id, existing.Number, existing.Status, existing.WorkOrderTemplateId, existing.TypeId, true);
        }

        if (template.TypeId is not { } type) throw new CodedException(422, PackWorkOrderCodes.TemplateUnknown, $"The work order template {templateItemCode} has no type.");
        var priority = template.PriorityId ?? await FirstPriorityAsync(ct);
        var create = new CreateWorkOrder(id, template.Title, template.Description, type, priority, asset.LocationId, [asset.Id], dueOn, template.EstimatedHours, null, null,
            template.PlannedWork, null, null, WorkOrderTemplateId: template.Id);
        var (view, replayed) = await CreateFromAsync(create, WorkOrderOrigin.Manual, ct);
        return new PackWorkOrder(view.Id, view.Number, view.Status, template.Id, type, replayed);
    }

    public Task<bool> TemplateExistsAsync(string packCode, string templateItemCode, CancellationToken ct = default) =>
        db.Set<WorkOrderTemplate>().AsNoTracking().AnyAsync(t => t.PackCode == packCode && t.PackItemCode == templateItemCode && t.Status == ChecklistValues.Active, ct);
}
