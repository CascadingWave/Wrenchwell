using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using A = Wrenchwell.Modules.Work.Contracts.WorkOrderAssignmentStates;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The technician's My work list (Run 3 R4b: WOM-16, MOB-26; WorkOrders spec 9.1 scr-wom-my-work; contract F66; route
/// GET /work/my?tab=, the QA pick D11). Three tabs, each inside the caller's work_orders.view sites (another site's order and
/// another organization's are never listed): Assigned to me (the open orders the caller holds, personally or through a team),
/// Unassigned for me (queue orders with no live assignee at the sites where the caller may pick or assign) and Recently done
/// (completed or closed orders the caller held or completed). Rows carry no cost, rate or total.
/// </summary>
public sealed partial class WorkOrderService
{
    private const int MyWorkPageSize = 50;

    private static readonly string[] OpenStatuses = [S.Approved, S.Planned, S.Scheduled, S.InProgress, S.OnHold];
    private static readonly string[] DoneStatuses = [S.Completed, S.Closed];

    public async Task<MyWorkPage> MyWorkAsync(string? tab, CancellationToken ct = default)
    {
        var t = string.IsNullOrWhiteSpace(tab) ? MyWorkTabs.Assigned : tab.Trim().ToLowerInvariant();
        if (!MyWorkTabs.All.Contains(t)) throw new ValidationException("tab", "Choose assigned, unassigned or recent.");
        if (!IsPerson) return new MyWorkPage(t, [], 0);
        var me = actor.ActorId;
        var sites = await access.SitesAsync(Areas.WorkOrders, Actions.View, ct);
        var rows = db.Set<WorkOrder>().AsNoTracking();
        if (sites is not null) rows = rows.Where(w => sites.Contains(w.SiteId));
        var myTeams = db.Set<TeamMember>().Where(m => m.UserId == me && m.LeftOn == null).Select(m => m.TeamId);
        var held = db.Set<WorkOrderAssignment>().Where(a => a.State == A.Active && a.AssigneeInactiveAt == null
                                                           && (a.AssigneeUserId == me || (a.AssigneeTeamId != null && myTeams.Contains(a.AssigneeTeamId.Value))))
            .Select(a => a.WorkOrderId);

        IQueryable<WorkOrder> filtered;
        switch (t)
        {
            case MyWorkTabs.Assigned:
                filtered = rows.Where(w => OpenStatuses.Contains(w.Status) && held.Contains(w.Id))
                    .OrderBy(w => w.Status == S.InProgress ? 0 : 1).ThenBy(w => w.DueDate == null).ThenBy(w => w.DueDate).ThenByDescending(w => w.CreatedAt).ThenBy(w => w.Id);
                break;
            case MyWorkTabs.Unassigned:
                var pick = await access.SitesAsync(Areas.WorkOrders, Actions.Pick, ct);
                var assign = await access.SitesAsync(Areas.WorkOrders, Actions.Assign, ct);
                if (pick is { Count: 0 } && assign is { Count: 0 }) return new MyWorkPage(t, [], 0);
                var mine = UnassignedOnly(rows);
                if (pick is not null && assign is not null)
                {
                    var allowed = pick.Concat(assign).Distinct().ToList();
                    mine = mine.Where(w => allowed.Contains(w.SiteId));
                }

                filtered = mine.OrderBy(w => w.DueDate == null).ThenBy(w => w.DueDate).ThenByDescending(w => w.CreatedAt).ThenBy(w => w.Id);
                break;
            default:
                var completedByMe = db.Set<WorkOrderStatusEvent>().Where(e => e.Transition == WorkOrderTransitions.Complete && e.ActorUserId == me).Select(e => e.WorkOrderId);
                var everHeld = db.Set<WorkOrderAssignment>().Where(a => a.AssigneeUserId == me).Select(a => a.WorkOrderId);
                filtered = rows.Where(w => DoneStatuses.Contains(w.Status) && (completedByMe.Contains(w.Id) || everHeld.Contains(w.Id) || held.Contains(w.Id)))
                    .OrderByDescending(w => w.LastCompletedAt).ThenByDescending(w => w.Id);
                break;
        }

        var total = await filtered.CountAsync(ct);
        var list = await filtered.Take(MyWorkPageSize).ToListAsync(ct);
        return new MyWorkPage(t, await MyWorkItemsAsync(list, ct), total);
    }

    private async Task<IReadOnlyList<MyWorkItem>> MyWorkItemsAsync(IReadOnlyList<WorkOrder> list, CancellationToken ct)
    {
        if (list.Count == 0) return [];
        var ids = list.Select(w => w.Id).ToList();
        var priorityIds = list.Select(w => w.PriorityId).Distinct().ToList();
        var labels = await LabelsAsync(priorityIds, ct);
        var emergency = await db.Set<WorkOrderPrioritySetting>().AsNoTracking().Where(p => priorityIds.Contains(p.PriorityValueId) && p.Emergency)
            .Select(p => p.PriorityValueId).ToListAsync(ct);
        var nodeIds = list.Select(w => w.SiteId).Concat(list.Select(w => w.LocationId)).Distinct().ToList();
        var nodes = await db.Set<LocationNode>().AsNoTracking().Where(n => nodeIds.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        var assets = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                            join a in db.Set<Asset>().AsNoTracking() on l.AssetId equals a.Id
                            where ids.Contains(l.WorkOrderId) && l.RemovedAt == null
                            select new { l.WorkOrderId, l.Sequence, a.Name }).ToListAsync(ct);
        var statusLabels = await StatusLabelsAsync(ct);
        return [.. list.Select(w => new MyWorkItem(w.Id, w.Number, w.Title, w.Status, statusLabels.GetValueOrDefault(w.Status, w.Status), w.PriorityId,
            labels.GetValueOrDefault(w.PriorityId, string.Empty), emergency.Contains(w.PriorityId), w.SiteId, nodes.GetValueOrDefault(w.SiteId, string.Empty),
            nodes.GetValueOrDefault(w.LocationId, string.Empty), assets.Where(a => a.WorkOrderId == w.Id).OrderBy(a => a.Sequence).Select(a => a.Name).FirstOrDefault(),
            w.DueDate, w.ScheduledStart, w.SafetyFlag, w.LastCompletedAt, w.RowVersion))];
    }
}
