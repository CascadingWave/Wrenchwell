using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 13 R2 (FLT-27 AC1 to AC3, AC6; FL12): <see cref="IDefectWorkOrders"/>: the corrective order of reported defects through the one creation
/// routine as the system actor (the inspection corrective precedent, K81): the type and priority by their list codes (pack data; the first
/// priority by sort order when the code is not in the list), source failed_step, Draft, the asset's line and its safety flag; then one step per
/// defect copied from the check template step of the defect's group (pack_step_code) with the defect as its label. A failure rolls back with the
/// caller's unit of work (the report and its holds go with it).
/// </summary>
public sealed partial class WorkOrderService : IDefectWorkOrders
{
    private const int StepLabelMax = 200;

    /// <summary>A defect step records the repair done (a text step; the check step of the template is its source), never a pass or fail.</summary>
    private const string RepairStepType = "text";

    private const string RepairHelp = "Record the repair of this defect.";

    public async Task<GeneratedWorkOrder> CreateFromDefectsAsync(DefectWorkOrderRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == request.Id).Select(w => new { w.Id, w.Number, w.Status }).SingleOrDefaultAsync(ct) is { } existing)
            return new GeneratedWorkOrder(existing.Id, existing.Number, existing.Status, true);
        var type = await ListValueIdAsync(WorkOrderLists.Type, request.TypeCode, ct) ?? await CorrectiveTypeIdAsync(ct);
        var priority = (request.PriorityCode is { } pc ? await ListValueIdAsync(WorkOrderLists.Priority, pc, ct) : null) ?? await FirstPriorityAsync(ct);
        var location = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == request.AssetId).Select(a => (Guid?)a.LocationId).SingleOrDefaultAsync(ct)
                       ?? throw new NotFoundException("Asset");
        return await AsSystemAsync(async () =>
        {
            var title = request.Title.Length > GeneratedTitleMax ? request.Title[..GeneratedTitleMax] : request.Title;
            var description = request.Description is { Length: > DescriptionMax } d ? d[..DescriptionMax] : request.Description;
            var create = new CreateWorkOrder(request.Id, title, description, type, priority, location, [request.AssetId], null, null, null, null, false, null, null);
            var (view, replayed) = await CreateFromAsync(create, new WorkOrderOrigin(WorkOrderSources.FailedStep), ct);
            if (!replayed) await AddDefectStepsAsync(view.Id, request, ct);
            log.LogInformation("Corrective work order {WorkOrderId} created from {Count} reported defect(s)", view.Id, request.Steps.Count);
            return new GeneratedWorkOrder(view.Id, view.Number, view.Status, replayed);
        });
    }

    public async Task<IReadOnlyList<(Guid Id, string Number, string Status)>> StatesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        var list = ids.Distinct().ToList();
        return [.. (await db.Set<WorkOrder>().AsNoTracking().Where(w => list.Contains(w.Id)).Select(w => new { w.Id, w.Number, w.Status }).ToListAsync(ct))
            .Select(w => (w.Id, w.Number, w.Status))];
    }

    public async Task<IReadOnlySet<Guid>> DoersAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        var list = ids.Distinct().ToList();
        return (await db.Set<WorkOrderStep>().AsNoTracking().Where(s => list.Contains(s.WorkOrderId) && s.CompletedBy != null).Select(s => s.CompletedBy!.Value).Distinct()
            .ToListAsync(ct)).ToHashSet();
    }

    /// <summary>One step per defect, copied from the check template's step of its group (the step's snapshot, the defect as its label), after the order's steps.</summary>
    private async Task AddDefectStepsAsync(Guid workOrderId, DefectWorkOrderRequest request, CancellationToken ct)
    {
        if (request.ChecklistTemplateCode is not { } code || request.Steps.Count == 0) return;
        var template = await db.Set<ChecklistTemplate>().AsNoTracking().Where(t => t.PackItemCode == code && t.CurrentVersionId != null)
            .Select(t => new { t.Id, t.CurrentVersionId }).FirstOrDefaultAsync(ct);
        if (template is null) return;
        var steps = await db.Set<ChecklistTemplateStep>().AsNoTracking().Where(s => s.VersionId == template.CurrentVersionId && s.RemovedAt == null && s.PackStepCode != null)
            .ToListAsync(ct);
        var line = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.WorkOrderId == workOrderId && l.AssetId == request.AssetId).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
        var sequence = await db.Set<WorkOrderStep>().Where(s => s.WorkOrderId == workOrderId).MaxAsync(s => (int?)s.Sequence, ct) ?? 0;
        foreach (var d in request.Steps)
        {
            var s = steps.FirstOrDefault(x => x.PackStepCode == d.StepCode);
            if (s is null) continue;
            var label = d.Label.Trim();
            db.Add(new WorkOrderStep
            {
                Id = Ids.New(), WorkOrderId = workOrderId, WorkOrderAssetId = line, Sequence = ++sequence, SourceTemplateId = template.Id, SourceVersionId = template.CurrentVersionId!.Value,
                SourceStepId = s.Id, StepType = RepairStepType, Label = label.Length > StepLabelMax ? label[..StepLabelMax] : label, HelpText = RepairHelp, Required = true,
                BeforeStart = false, BlockMode = null, Choices = "[]", OnFail = s.OnFail, NotifyRoleIds = s.NotifyRoleIds, NotifyUserIds = s.NotifyUserIds,
                FollowUpTypeId = s.FollowUpTypeId, Result = StepResults.Pending, PackStepCode = s.PackStepCode,
            });
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task<Guid?> ListValueIdAsync(string listName, string code, CancellationToken ct)
    {
        var list = listName.ToLowerInvariant();
        return await (from v in db.Set<ConfigListValue>().AsNoTracking()
                      join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                      where l.NameNormalized == list && l.OwningArea == WorkOrderLists.Area && v.Code == code && v.Active
                      select (Guid?)v.Id).FirstOrDefaultAsync(ct);
    }

    private async Task<Guid> FirstPriorityAsync(CancellationToken ct)
    {
        var list = WorkOrderLists.Priority.ToLowerInvariant();
        return await (from v in db.Set<ConfigListValue>().AsNoTracking()
                      join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                      where l.NameNormalized == list && l.OwningArea == WorkOrderLists.Area && v.Active
                      orderby v.SortOrder
                      select v.Id).FirstAsync(ct);
    }
}
