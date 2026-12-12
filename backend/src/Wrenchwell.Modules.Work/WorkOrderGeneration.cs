using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using T = Wrenchwell.Modules.Work.Contracts.WorkOrderTransitions;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 4 R3 (PMS-10, PMS-01 AC5; Addendum D2, D3; spec 7.2 item 3): <see cref="IWorkOrderGenerator"/> over the ONE creation routine
/// (<see cref="CreateFromAsync"/>). The order's id is the cycle id, so a retry or a second worker replays it (Replayed). It is created as the
/// system actor (source pm, generated, planned, pm_schedule_id and the immutable pm_cycle_id), starts Draft, and is approved by the system
/// transition only when the PM asks for it AND the type needs no approval (the system never approves an order that needs approval). A PM
/// assignee team is assigned through the ordinary assignment path (AS1) as the system actor.
/// </summary>
public sealed partial class WorkOrderService : IWorkOrderGenerator, IInspectionOrderPort
{
    private const int GeneratedTitleMax = 200;

    public async Task<GeneratedWorkOrder> GenerateAsync(GenerateWorkOrder request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == request.Id).Select(w => new { w.Id, w.Number, w.Status }).SingleOrDefaultAsync(ct) is { } existing)
        {
            return new GeneratedWorkOrder(existing.Id, existing.Number, existing.Status, true);
        }

        return await AsSystemAsync(async () =>
        {
            var title = request.Title.Length > GeneratedTitleMax ? request.Title[..GeneratedTitleMax] : request.Title;
            var create = new CreateWorkOrder(request.Id, title, request.Description, request.TypeId, request.PriorityId, request.LocationId, request.AssetIds, request.DueDate,
                request.EstimatedHours, null, null, true, null, null, null, request.ChecklistTemplateIds, request.WorkOrderTemplateId);
            var (view, replayed) = await CreateFromAsync(create,
                new WorkOrderOrigin(request.Source, PmScheduleId: request.PmScheduleId, Generated: true, PmCycleId: request.PmCycleId), ct);
            if (replayed) return new GeneratedWorkOrder(view.Id, view.Number, view.Status, true);

            var w = await db.Set<WorkOrder>().SingleAsync(x => x.Id == view.Id, ct);
            await CopyPmPartLinesAsync(w, request.PartLines ?? [], ct); // Run 4 R4 (PMS-17, K60): only at generation, never early
            await CopyStopChecklistsAsync(w, request.StopLines ?? [], ct); // Run 4 R5 (K82): each route stop's checklist on its own asset line
            if (request.AutoApprove && !(await RulesOfAsync(w, ct)).ApprovalApplies)
            {
                await TransitionAsync(w.Id, new TransitionRequest(T.Approve, w.RowVersion, null, null, null, null, null), ct);
            }

            if (request.AssigneeTeamId is { } team)
            {
                var assigned = await AssignAsync(w.Id, new AssignRequest(null, team, null, null), ct);
                if (assigned.Refused.Count > 0) log.LogWarning("Generated work order {WorkOrderId}: the PM team was not assigned ({Code})", w.Id, assigned.Refused[0].Code);
            }

            log.LogInformation("Work order {WorkOrderId} generated for PM cycle {CycleId}", w.Id, request.PmCycleId);
            return new GeneratedWorkOrder(w.Id, w.Number, w.Status, false);
        });
    }

    /// <summary>
    /// Run 4 R4 (PMS-17 AC4, K60): the PM's part lines become planned part lines of the generated order through the part line insert path's
    /// shape (source pm, pm_part_line_id, entered by the system actor; no stock reservation until Run 5), each audited like an added line.
    /// </summary>
    private async Task CopyPmPartLinesAsync(WorkOrder w, IReadOnlyList<GeneratedPartLine> lines, CancellationToken ct)
    {
        foreach (var l in lines)
        {
            // Run 5 R2 (PMS-17, D18): a PM line picked from the catalogue gives the order line its part (the inventory adapter reserves it at wo.parts_planned)
            var pm = await db.Set<PmPartLine>().Where(p => p.Id == l.PmPartLineId).Select(p => new { p.PartId, p.UnitId }).SingleOrDefaultAsync(ct);
            var line = new WorkOrderPartLine
            {
                Id = Ids.New(), WorkOrderId = w.Id, ItemRef = l.ItemCode, Description = l.Description, Quantity = l.Quantity, Unit = l.Unit, NonCatalogue = false,
                ReviewFlag = PartLineRules.ReviewFlag(false), State = ExecutionDataValues.PartPlanned, Source = Run4PmR4Values.PartSourcePm, PmPartLineId = l.PmPartLineId,
                EnteredBy = SystemActor.Id, PartId = pm?.PartId, UnitId = pm?.UnitId,
            };
            db.Add(line);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(ExecutionEvents.PartLineAdded, ExecutionEntityTypes.PartLine, line.Id, null,
                new
                {
                    work_order_id = w.Id, number = w.Number, item_ref = line.ItemRef, description = line.Description, quantity = line.Quantity, unit = line.Unit,
                    source = line.Source, pm_part_line_id = l.PmPartLineId,
                }, null, SiteId: w.SiteId), ct);
        }
    }

    /// <summary>
    /// Run 4 R5 (PMS-24, K82): the existing per-asset steps of a route order: each stop's checklist (its published version in force) is copied
    /// onto that stop's asset line only and audited like any attached template (checklists.template.attached). A stop whose checklist was
    /// withdrawn or never published is left without steps (logged with ids only); the route form refuses such a stop when it is saved.
    /// </summary>
    private async Task CopyStopChecklistsAsync(WorkOrder w, IReadOnlyList<GeneratedStopLine> stops, CancellationToken ct)
    {
        if (stops.Count == 0) return;
        var catalog = await ChecklistCatalogAsync(ct);
        var lines = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.WorkOrderId == w.Id && l.RemovedAt == null).ToListAsync(ct);
        foreach (var stop in stops)
        {
            if (stop.ChecklistTemplateId is not { } templateId || lines.FirstOrDefault(l => l.AssetId == stop.AssetId) is not { } line) continue;
            var hit = catalog.FirstOrDefault(c => c.Candidate.TemplateId == templateId);
            if (hit is null || ChecklistResolver.ExplicitRefusal(hit.Candidate) is not null)
            {
                log.LogWarning("Route order {WorkOrderId}: the checklist {TemplateId} of a stop is not published; the stop has no steps", w.Id, templateId);
                continue;
            }

            await CopyChecklistsAsync(w, [new ChecklistCopy(templateId, hit.Candidate.PublishedVersionId!.Value)], [line.Id], ct, onLine: line.Id);
            await audit.WriteAsync(new AuditEntry(ChecklistEvents.TemplateAttached, WorkEntityTypes.WorkOrder, w.Id, null,
                new { template_id = templateId, version_id = hit.Candidate.PublishedVersionId, work_order_number = w.Number, work_order_asset_id = line.Id, asset_id = line.AssetId },
                SiteId: w.SiteId), ct);
        }
    }

    /// <summary>
    /// Run 4 R5 (IS7 / K79, K81): the corrective order of a failed inspection or a pre-use defect, through the one creation routine as the
    /// system actor (the recorder may hold no work order verb). Type Corrective, never planned, Draft; a replay of the same id answers the first.
    /// </summary>
    public async Task<GeneratedWorkOrder> CreateCorrectiveAsync(InspectionOrderRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == request.Id).Select(w => new { w.Id, w.Number, w.Status }).SingleOrDefaultAsync(ct) is { } existing)
        {
            return new GeneratedWorkOrder(existing.Id, existing.Number, existing.Status, true);
        }

        var type = await CorrectiveTypeIdAsync(ct);
        return await AsSystemAsync(async () =>
        {
            var title = request.Title.Length > GeneratedTitleMax ? request.Title[..GeneratedTitleMax] : request.Title;
            var description = request.Description is { Length: > DescriptionMax } d ? d[..DescriptionMax] : request.Description;
            var create = new CreateWorkOrder(request.Id, title, description, type, request.PriorityId, request.LocationId, request.AssetIds, null, null, null, null, false, null, null);
            var (view, replayed) = await CreateFromAsync(create, new WorkOrderOrigin(request.Source, ParentWorkOrderId: request.ParentWorkOrderId,
                FailureOriginKind: request.FailureOriginKind, FailureOriginId: request.FailureOriginId), ct); // Run 15 F1701
            log.LogInformation("Corrective work order {WorkOrderId} created from an inspection ({Source})", view.Id, request.Source);
            return new GeneratedWorkOrder(view.Id, view.Number, view.Status, replayed);
        });
    }

    /// <summary>The organization's active Corrective type (spec 7.4: a follow-up is Corrective).</summary>
    private async Task<Guid> CorrectiveTypeIdAsync(CancellationToken ct)
    {
        var list = WorkOrderLists.Type.ToLowerInvariant();
        return await (from v in db.Set<ConfigListValue>().AsNoTracking()
                      join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                      where l.NameNormalized == list && l.OwningArea == WorkOrderLists.Area && v.Code == CorrectiveTypeCode && v.Active
                      select (Guid?)v.Id).FirstOrDefaultAsync(ct)
               ?? throw new ValidationException("typeId", "The Corrective work order type is missing. An administrator restores it under work order types.");
    }

    private const string CorrectiveTypeCode = "corrective";

    /// <summary>Runs <paramref name="work"/> as the system job actor of this unit of work, then restores the caller (generated orders and PM follow-ups, D2).</summary>
    internal async Task<TResult> AsSystemAsync<TResult>(Func<Task<TResult>> work)
    {
        // Run 4 R7 (K137): a rule's action already runs as the system actor (kind rule, named "Rule R-0007 <name>", the run id as provenance); keep it
        if (actor is not ActorContext ctx || ctx.ActorKind is ActorKind.SystemJob or ActorKind.Rule) return await work();
        var (id, kind, name, source) = (ctx.ActorId, ctx.ActorKind, ctx.ActorName, ctx.Source);
        ctx.ActorId = SystemActor.Id;
        ctx.ActorKind = ActorKind.SystemJob;
        ctx.ActorName = $"{SystemActor.Name} {PmWorkActor.Suffix}";
        try
        {
            return await work();
        }
        finally
        {
            ctx.ActorId = id;
            ctx.ActorKind = kind;
            ctx.ActorName = name;
            ctx.Source = source;
        }
    }
}
