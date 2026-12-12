using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 4 R7 (PLT-56, PLT-60; Automation spec 6.2, 6.6; forks K135, K137, K138): <see cref="IWorkOrderRulePort"/>, the work order side of the
/// automation actions, over the ordinary paths so every guard and audit event applies: set priority through <see cref="PatchAsync"/> (one
/// workorders.workorder.field_changed), assign a team through <see cref="AssignAsync"/> (AS1, workorders.assignment.assigned) and create from a
/// template through the ONE creation routine <see cref="CreateFromAsync"/> (source rule, created_by_rule_run_id, the origin as parent). The
/// caller's actor is used as it is: the engine runs these as the system actor with ActorKind.Rule (never a person, K137), so the audit rows
/// are actor kind rule and carry the run id. No status, clock or due date is ever changed here.
/// </summary>
public sealed partial class WorkOrderService : IWorkOrderRulePort
{
    public async Task<RulePortResult> SetPriorityAsync(Guid workOrderId, Guid priorityId, CancellationToken ct = default)
    {
        var current = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == workOrderId).Select(w => new { w.RowVersion, w.PriorityId }).SingleOrDefaultAsync(ct);
        if (current is null) return new RulePortResult(false, "target_invalid", null);
        if (current.PriorityId == priorityId) return new RulePortResult(true, null, new { priority_id = priorityId, unchanged = true });
        var body = new JsonObject { ["rowVersion"] = JsonValue.Create(current.RowVersion), ["priorityId"] = JsonValue.Create(priorityId) };
        var view = await PatchAsync(workOrderId, body, ct);
        return new RulePortResult(true, null, new { priority_id = view.PriorityId, number = view.Number });
    }

    public async Task<RulePortResult> AssignTeamAsync(Guid workOrderId, Guid teamId, CancellationToken ct = default)
    {
        var assigned = await AssignAsync(workOrderId, new AssignRequest(null, teamId, null, null), ct);
        if (assigned.Refused.Count > 0) return new RulePortResult(false, assigned.Refused[0].Code, null);
        return new RulePortResult(true, null, new { team_id = teamId, assignments = assigned.Assignments.Count });
    }

    public async Task<GeneratedWorkOrder> CreateFromTemplateAsync(RuleWorkOrderRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == request.Id).Select(w => new { w.Id, w.Number, w.Status }).SingleOrDefaultAsync(ct) is { } existing)
        {
            return new GeneratedWorkOrder(existing.Id, existing.Number, existing.Status, true);
        }

        var template = await db.Set<WorkOrderTemplate>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == request.TemplateId, ct)
            ?? throw new ValidationException("templateId", "The work order template was not found.");
        if (template.Status != ChecklistValues.Active) throw new ValidationException("templateId", "The work order template is retired.");

        Guid? location = null;
        Guid? type = template.TypeId;
        Guid? priority = template.PriorityId;
        var assets = new List<Guid>();
        if (request.OriginWorkOrderId is { } originId)
        {
            var origin = await db.Set<WorkOrder>().AsNoTracking().SingleOrDefaultAsync(w => w.Id == originId, ct) ?? throw new NotFoundException(Entity);
            location = origin.LocationId;
            type ??= origin.TypeId;
            priority ??= origin.PriorityId;
            assets = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.WorkOrderId == origin.Id && l.RemovedAt == null).OrderBy(l => l.Sequence)
                .Select(l => l.AssetId).ToListAsync(ct);
        }
        else if (request.OriginAssetId is { } assetId)
        {
            var asset = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == assetId, ct) ?? throw new NotFoundException("Asset");
            location = asset.LocationId;
            assets.Add(asset.Id);
        }

        var create = new CreateWorkOrder(request.Id, template.Title, template.Description, type, priority, location, assets, null, template.EstimatedHours, null, null,
            template.PlannedWork, null, null, null, null, template.Id);
        var (view, replayed) = await CreateFromAsync(create, new WorkOrderOrigin(WorkOrderSources.Rule, ParentWorkOrderId: request.OriginWorkOrderId, CreatedByRuleRunId: request.RunId), ct);
        return new GeneratedWorkOrder(view.Id, view.Number, view.Status, replayed);
    }
}
