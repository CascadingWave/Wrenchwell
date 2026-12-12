using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using E = Wrenchwell.Modules.Work.Contracts.ProjectEvents;
using PC = Wrenchwell.Modules.Work.Contracts.ProjectCodes;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;
using V = Wrenchwell.Data.Entities.Run4ProjectsValues;
using X = Wrenchwell.Data.Entities.ExecutionDataValues;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Projects (Run 4 R8; WOM-61 entity, lifecycle and membership; WOM-62 minimal read-time roll-ups; WOM-63 minimal progress and the closing
/// rule; Functional Spec Projects v1 sections 3, 5, 6.1, 7.1-7.4, 8, 9, 13; forks K147-K155). A project is a grouping of work orders, never a
/// scheduler: closing it closes NO work order and overrides no sign-off or approval (WOM-63-AC3), and nothing about roll-ups is stored (D23).
/// Site scope (spec 3.1): a project is visible with projects.view at ANY of its sites (404 otherwise, never 403); its member orders count only
/// at the sites where the caller may view work orders, and a project with members elsewhere says partialView WITHOUT any count (K154, R-J3).
/// Permissions (spec 8, K155 (2)): create projects.create, edit / activate / link / unlink projects.edit, hold / resume / close / cancel
/// projects.administer (checked here, 403). Every change writes its spec 9 event in the request's transaction (a failed audit write rolls the
/// change back). Membership is refused at the database floor too (M056 tg_work_order_project; the labelled refusals are mapped here: K155 (1)
/// maps ck_work_order_project_state to 422 on a link, K147 maps ck_work_order_project_parent to 422 cross_project_parent).
/// </summary>
public sealed class ProjectService(
    AppDbContext db,
    IAuditWriter audit,
    WorkAccess access,
    INumberingService numbering,
    TimeEntryService time,
    WorkOrderNotices notices,
    IClock clock,
    ILogger<ProjectService> log,
    RuleLookup rules)
{
    private const string Entity = "Project";
    private const string OrderEntity = "Work order";
    private const string Formula = "Progress = (Completed + Closed) / all member orders except Cancelled and Declined, over the work orders you can see (interim v1).";
    private const string CloseNote = "Closing the project does not close any work order.";

    /// <summary>Open member orders: not yet completed, closed, cancelled or declined.</summary>
    private static readonly string[] OpenStatuses = [S.Draft, S.PendingApproval, S.Approved, S.Planned, S.Scheduled, S.InProgress, S.OnHold];

    private static bool IsOpen(string status) => OpenStatuses.Contains(status);

    // ================================================================================================ reads

    public async Task<ProjectList> ListAsync(string? state, Guid? ownerUserId, Guid? siteId, string? q, CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Areas.Projects, Actions.View, ct);
        var all = await db.Set<Project>().AsNoTracking().OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id).ToListAsync(ct);
        var needle = q?.Trim().ToLowerInvariant();
        var visible = all.Where(p => Covers(sites, p.SiteIds)
                && (string.IsNullOrWhiteSpace(state) || p.State == state)
                && (ownerUserId is null || p.OwnerUserId == ownerUserId)
                && (siteId is null || p.SiteIds.Contains(siteId.Value))
                && (string.IsNullOrEmpty(needle) || p.Code.ToLowerInvariant().Contains(needle) || p.Name.ToLowerInvariant().Contains(needle)))
            .ToList();
        var ctx = await ContextAsync(ct);
        var ids = visible.Select(p => p.Id).ToList();
        var members = ids.Count == 0
            ? []
            : await db.Set<WorkOrder>().AsNoTracking().Where(w => w.ProjectId != null && ids.Contains(w.ProjectId.Value))
                .Select(w => new MemberRow(w.Id, w.ProjectId!.Value, w.SiteId, w.Status)).ToListAsync(ct);
        var names = await UserNamesAsync(visible.Select(p => p.OwnerUserId).Concat(visible.Where(p => p.ClosedBy != null).Select(p => p.ClosedBy!.Value)), ct);
        var siteNames = await SiteNamesAsync(visible.SelectMany(p => p.SiteIds), ct);
        var items = visible.Select(p =>
        {
            var mine = members.Where(m => m.ProjectId == p.Id).ToList();
            var seen = mine.Where(m => Covers(ctx.OrderSites, [m.SiteId])).ToList();
            return Build(p, ctx, names, siteNames, seen.Select(m => m.Status).ToList(), seen.Select(m => m.SiteId), seen.Count < mine.Count, null);
        }).ToList();
        return new ProjectList(items, items.Count);
    }

    public async Task<ProjectView> GetAsync(Guid id, CancellationToken ct = default) => await ViewAsync(await VisibleAsync(id, null, ct), ct);

    public async Task<ProjectRollupView> RollupAsync(Guid id, CancellationToken ct = default)
    {
        var p = await VisibleAsync(id, null, ct);
        var ctx = await ContextAsync(ct);
        var (seen, partial) = await MembersAsync(p, ctx, ct);
        var costs = CostsVisible(p, ctx, seen.Select(w => w.SiteId));
        var ids = seen.Select(w => w.Id).ToList();
        var siteNames = await SiteNamesAsync(seen.Select(w => w.SiteId), ct);

        var other = ids.Count == 0
            ? []
            : await db.Set<WorkOrderOtherCost>().AsNoTracking().Where(o => ids.Contains(o.WorkOrderId)).Select(o => new { o.WorkOrderId, o.AmountUsd }).ToListAsync(ct);
        var parts = ids.Count == 0
            ? []
            : await db.Set<WorkOrderPartLine>().AsNoTracking().Where(l => ids.Contains(l.WorkOrderId) && l.State != X.PartNotUsed)
                .Select(l => new { l.WorkOrderId, l.Quantity }).ToListAsync(ct);
        var closedIds = seen.Where(w => w.Status == S.Closed).Select(w => w.Id).ToList();
        var frozen = closedIds.Count == 0
            ? []
            : (await db.Set<WorkOrderCloseout>().AsNoTracking().Where(c => closedIds.Contains(c.WorkOrderId) && c.CostFrozenAt != null).ToListAsync(ct))
                .GroupBy(c => c.WorkOrderId).Select(g => g.OrderByDescending(c => c.RoundNo).First()).ToList();
        var downtime = await DowntimeAsync(ids, ct);

        // Run 5 R3 (WOM-62, D6, RS11): parts cost per order - open orders to date (used, issued, returned lines that all carry a cost),
        // closed orders their frozen close-time parts cost (Run 3/4 orders froze NULL: Not available)
        var usedParts = ids.Count == 0
            ? []
            : await db.Set<WorkOrderPartLine>().AsNoTracking().Where(l => ids.Contains(l.WorkOrderId) && (l.State == "used" || l.State == "issued" || l.State == "returned"))
                .Select(l => new { l.WorkOrderId, l.PartId, l.Source, l.LineCostUsd, l.Quantity, l.UnitCostUsd, l.IssuedQuantity, l.ReturnedQuantity }).ToListAsync(ct);
        decimal partsKnown = 0m;
        var partsMissing = 0;
        // Gate 4 review R4: live (not frozen) parts cost counts only under the same cutover rule as the order cost view (CloseoutService)
        var partsEligible = await PartsCostCutover.EligibleAsync(rules, clock, ct);
        var lines = new List<ProjectRollupLine>();
        decimal laborHours = 0m, laborCost = 0m, otherCost = 0m;
        var priced = false;
        var rateMissing = false;
        foreach (var w in seen)
        {
            var labor = await time.LaborLinesAsync(w.Id, ct);
            var hours = labor.Sum(l => l.Line.Hours);
            var live = CostRollup.Compute(labor.Select(l => l.Line), [], other.Where(o => o.WorkOrderId == w.Id).Select(o => o.AmountUsd));
            var f = frozen.FirstOrDefault(c => c.WorkOrderId == w.Id);
            var isFrozen = f is { LaborCost: not null, OtherCost: not null };
            var lCost = isFrozen ? f!.LaborCost!.Value : live.LaborUsd;
            var oCost = isFrozen ? f!.OtherCost!.Value : live.OtherUsd;
            var missing = isFrozen ? (f!.RateMissingCount ?? 0) > 0 : live.EntriesWithoutRate > 0;
            var hasPriced = isFrozen || labor.Any(l => l.Line.RateSnapshotUsd is not null);
            laborHours += hours;
            laborCost += lCost;
            otherCost += oCost;
            priced |= hasPriced;
            rateMissing |= missing;
            var lineLabor = missing && !hasPriced ? (decimal?)null : lCost;
            var mine = usedParts.Where(l => l.WorkOrderId == w.Id && (l.PartId == null || l.IssuedQuantity > l.ReturnedQuantity || l.Source == "direct")).ToList();
            decimal? pCost = null;
            var pMissing = false;
            if (isFrozen) { pCost = f!.PartsCost; pMissing = pCost is null && mine.Count > 0; }
            else if (mine.Count > 0 && !partsEligible) pMissing = true; // before the cutover: Not available, exactly as on the order
            else if (mine.Count > 0)
            {
                var c = mine.Select(l => l.PartId != null || l.Source == "direct" ? l.LineCostUsd : PartLineRules.LineCost(l.Quantity, l.UnitCostUsd)).ToList();
                if (c.Any(x => x is null)) pMissing = true; else pCost = decimal.Round(c.Sum(x => x!.Value), 2, MidpointRounding.AwayFromZero);
            }

            if (pCost is { } pc) partsKnown += pc;
            if (pMissing) partsMissing++;
            lines.Add(new ProjectRollupLine(w.Id, w.Number, w.Title, w.Status, w.SiteId, siteNames.GetValueOrDefault(w.SiteId, string.Empty), Round(hours),
                costs ? lineLabor : null, costs ? oCost : null, costs && lineLabor is { } ll ? ll + oCost + (pMissing ? 0m : pCost ?? 0m) : null,
                parts.Count(l => l.WorkOrderId == w.Id), downtime.PerOrder.GetValueOrDefault(w.Id), missing, isFrozen, costs ? pCost : null, pMissing));
        }

        // E20: a missing rate is never shown as 0 money (no priced line at all leaves the labour cost absent)
        decimal? labourTotal = rateMissing && !priced ? null : laborCost;
        // WOM-62-R5: the parts figure is the sum of the known ones; the total includes parts only when every visible order's parts are known
        var partsNote = partsMissing == 0 ? (usedParts.Count == 0 ? CostRollup.PartsNotIncluded : "Parts included")
            : partsMissing == 1 ? "Parts not available for 1 order" : $"Parts not available for {partsMissing} orders";
        var partsInTotal = partsMissing == 0 ? partsKnown : 0m;
        return new ProjectRollupView(p.Id, costs, CostRollup.Usd, costs ? labourTotal : null, Round(laborHours), costs ? otherCost : null,
            costs && labourTotal is { } lt ? lt + otherCost + partsInTotal : null, parts.Count, parts.Sum(l => l.Quantity), partsNote, downtime.Total,
            costs ? p.PlannedBudgetCost : null, p.PlannedHours, rateMissing, partial, seen.Count, clock.UtcNow, lines, costs && usedParts.Count > 0 ? partsKnown : null, partsMissing);
    }

    public async Task<ProjectProgressView> ProgressAsync(Guid id, CancellationToken ct = default)
    {
        var p = await VisibleAsync(id, null, ct);
        var ctx = await ContextAsync(ct);
        var (seen, partial) = await MembersAsync(p, ctx, ct);
        var overdue = await OverdueAsync(seen, ct);
        var labels = await StatusLabelsAsync(ct);
        int Count(string s) => seen.Count(w => w.Status == s);
        var completed = Count(S.Completed);
        var closed = Count(S.Closed);
        var cancelled = Count(S.Cancelled);
        var declined = Count(S.Declined);
        var byStatus = S.All.Select(s => new ProjectStatusCount(s, labels.GetValueOrDefault(s, s), Count(s))).Where(x => x.Count > 0).ToList();
        return new ProjectProgressView(p.Id, seen.Count, seen.Count(w => IsOpen(w.Status)), completed, closed, cancelled, declined, overdue.Count,
            Percent(seen.Select(w => w.Status).ToList()), Formula, partial, byStatus);
    }

    // ================================================================================================ PJ1 create

    /// <summary>PJ1: a Draft with a PRJ- code and one projects.project.created row; the same client id again answers the existing project (spec 3.6).</summary>
    public async Task<(ProjectView View, bool Created)> CreateAsync(ProjectBody body, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (body.Id is { } clientId && !Ids.IsVersion7(clientId)) throw new ValidationException("id", "The id must be a UUID version 7.");
        if (body.Id is { } existingId && await db.Set<Project>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == existingId, ct) is { } existing)
        {
            var sites = await access.SitesAsync(Areas.Projects, Actions.View, ct);
            if (!Covers(sites, existing.SiteIds)) throw new CodedException(422, PC.ClientIdConflict, "This id is already used by another project.");
            return (await ViewAsync(existing, ct), false);
        }

        var ctx = await ContextAsync(ct);
        var input = Validate(body);
        await EnsureSitesAsync(input.SiteIds, Actions.Create, "You cannot create projects at one of these sites.", ct);
        await EnsureOwnerAsync(input.OwnerUserId, input.SiteIds, ct);
        await EnsureNameFreeAsync(input.Name, null, ct);
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var p = new Project
        {
            OrgId = org, Id = body.Id ?? Ids.New(), Code = await numbering.NextAsync(V.NumberingAppliesTo, null, ct), Name = input.Name, Description = input.Description,
            OwnerUserId = input.OwnerUserId, SiteIds = input.SiteIds, PlannedStart = input.PlannedStart, PlannedEnd = input.PlannedEnd,
            PlannedBudgetCost = CostsAtAny(ctx, input.SiteIds) ? input.PlannedBudgetCost : null, PlannedHours = input.PlannedHours, BudgetRef = input.BudgetRef,
            State = V.Draft,
        };
        db.Add(p);
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(E.Created, ProjectEntityTypes.Project, p.Id, null, Snapshot(p), null, SiteId: p.SiteIds[0]), ct);
        log.LogInformation("Project {ProjectId} created ({Code})", p.Id, p.Code);
        return (await ViewAsync(p, ct), true);
    }

    // ================================================================================================ PJ2 edit

    public async Task<ProjectView> EditAsync(Guid id, ProjectBody body, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        var p = await VisibleAsync(id, Actions.Edit, ct, track: true);
        if (body.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != p.RowVersion) throw new ConcurrencyException(await ViewAsync(p, ct));
        if (p.State is V.Closed or V.Cancelled) throw new CodedException(409, PC.ReadOnly, "A closed or cancelled project is read-only. Create a new project instead.");
        var ctx = await ContextAsync(ct);
        var input = Validate(body);
        var added = input.SiteIds.Where(s => !p.SiteIds.Contains(s)).ToArray();
        if (added.Length > 0) await EnsureSitesAsync(added, Actions.Edit, "You cannot add projects to one of these sites.", ct);
        var removed = p.SiteIds.Where(s => !input.SiteIds.Contains(s)).ToArray();
        if (removed.Length > 0)
        {
            // Gate 4 G4-C4: removing a site needs projects.edit AT that site (403), checked before the members
            await EnsureSitesAsync(removed, Actions.Edit, "You cannot remove a site you cannot edit projects at.", ct);
            var blocking = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.ProjectId == p.Id && removed.Contains(w.SiteId))
                .OrderBy(w => w.Number).Select(w => new { w.Number, w.SiteId }).ToListAsync(ct);
            if (blocking.Count > 0)
            {
                // Gate 4 G4-C4: the order numbers are listed only when the caller can view every blocking order (never a hidden number)
                var allSeen = blocking.All(b => Covers(ctx.OrderSites, [b.SiteId]));
                throw new CodedException(409, PC.SiteHasMembers, allSeen
                        ? "A site cannot leave the project while member work orders sit there. Remove those orders first."
                        : "A site cannot leave the project while member work orders sit there, including orders you cannot see. Ask someone who can see them to remove them first.",
                    allSeen ? new Dictionary<string, object?> { ["workOrders"] = blocking.Select(b => b.Number).ToList() } : null);
            }
        }

        if (input.OwnerUserId != p.OwnerUserId) await EnsureOwnerAsync(input.OwnerUserId, input.SiteIds, ct);
        await EnsureNameFreeAsync(input.Name, p.Id, ct);
        // money needs view_costs (spec 3.7): a caller who cannot see the planned budget keeps it as it is (Gate 4 G4-C8: the one
        // CostsVisible rule of the list and the detail, decided on the project as the caller saw it before this edit)
        var (seenBefore, _) = await MembersAsync(p, ctx, ct);
        var budgetVisible = CostsVisible(p, ctx, seenBefore.Select(w => w.SiteId));
        var before = Snapshot(p);
        p.Name = input.Name;
        p.Description = input.Description;
        p.OwnerUserId = input.OwnerUserId;
        p.SiteIds = input.SiteIds;
        p.PlannedStart = input.PlannedStart;
        p.PlannedEnd = input.PlannedEnd;
        if (budgetVisible) p.PlannedBudgetCost = input.PlannedBudgetCost;
        p.PlannedHours = input.PlannedHours;
        p.BudgetRef = input.BudgetRef;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(E.Edited, ProjectEntityTypes.Project, p.Id, before, Snapshot(p), null, SiteId: p.SiteIds[0]), ct);
        log.LogInformation("Project {ProjectId} edited", p.Id);
        return await ViewAsync(p, ct);
    }

    // ================================================================================================ PJ3-PJ7 transitions

    public async Task<ProjectTransitionResult> TransitionAsync(Guid id, ProjectTransitionRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var p = await VisibleAsync(id, Actions.Edit, ct, track: true);
        var to = req.To?.Trim().ToLowerInvariant();
        if (to is null || !V.States.Contains(to) || to == V.Draft) throw new ValidationException("to", "Choose active, on_hold, closed or cancelled.");
        if (req.RowVersion is { } rv && rv != p.RowVersion) throw new ConcurrencyException(await ViewAsync(p, ct));
        var from = p.State;
        var step = (from, to) switch
        {
            (V.Draft, V.Active) => "activate",
            (V.OnHold, V.Active) => "resume",
            (V.Active, V.OnHold) => "hold",
            (V.Active or V.OnHold, V.Closed) => "close",
            (V.Draft or V.Active or V.OnHold, V.Cancelled) => "cancel",
            _ => null,
        };
        if (step is null)
        {
            throw new CodedException(409, PC.InvalidTransition, from is V.Closed or V.Cancelled
                ? "A closed or cancelled project cannot change. Create a new project instead."
                : $"A project that is {Word(from)} cannot become {Word(to)}.");
        }

        // spec 6.1 PJ4-PJ7 / K155 (2): hold, resume, close and cancel need projects.administer at one of the project's sites
        if (step != "activate" && !await AnyAsync(Actions.Administer, p.SiteIds, ct))
        {
            throw new ForbiddenException("Holding, resuming, closing and cancelling a project needs the permission projects.administer (Supervisor or Administrator).");
        }

        var reason = WorkOrderService.Clean(req.Reason);
        if (reason is { Length: > V.ReasonMax }) throw new ValidationException("reason", $"Keep the reason to {V.ReasonMax} characters.");
        if (step is "hold" or "cancel" && reason is null)
        {
            throw new ValidationException("reason", step == "hold" ? "Give the reason for putting the project on hold." : "Give the reason for cancelling the project.");
        }

        var now = clock.UtcNow;
        var ctx = await ContextAsync(ct);
        IReadOnlyList<ProjectMemberView> open = [];
        string? note = null;
        switch (step)
        {
            case "activate":
                p.State = V.Active;
                p.ActivatedAt = now;
                break;
            case "resume":
                p.State = V.Active;
                break;
            case "hold":
                p.State = V.OnHold;
                p.HoldReason = reason;
                break;
            case "cancel":
                p.State = V.Cancelled;
                p.CancelReason = reason;
                break;
            case "close":
                // WOM-61-AC3 / WOM-63-AC3: the open members are listed and counted; none of them is touched
                var all = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.ProjectId == p.Id).ToListAsync(ct);
                p.State = V.Closed;
                p.ClosedAt = now;
                p.ClosedBy = access.IsSystem ? null : access.ActorId;
                p.OpenOrdersAtClose = all.Count(w => IsOpen(w.Status));
                p.ClosedBy ??= p.OwnerUserId;
                open = (await MemberViewsAsync(all.Where(w => IsOpen(w.Status) && Covers(ctx.OrderSites, [w.SiteId])).ToList(), ct));
                note = CloseNote;
                break;
        }

        await SaveAsync(ct);
        object oldValue = new { state = from };
        string action;
        object newValue;
        switch (step)
        {
            case "activate" or "resume":
                action = E.Activated;
                newValue = new { state = p.State, activated_at = p.ActivatedAt };
                break;
            case "hold":
                action = E.Held;
                newValue = new { state = p.State, hold_reason = p.HoldReason };
                break;
            case "cancel":
                action = E.Cancelled;
                newValue = new { state = p.State, cancel_reason = p.CancelReason };
                break;
            default:
                action = E.Closed;
                newValue = new { state = p.State, open_orders_at_close = p.OpenOrdersAtClose, closed_at = p.ClosedAt, closed_by = p.ClosedBy };
                break;
        }

        await audit.WriteAsync(new AuditEntry(action, ProjectEntityTypes.Project, p.Id, oldValue, newValue, reason, SiteId: p.SiteIds[0]), ct);
        log.LogInformation("Project {ProjectId} {Step} ({From} to {To})", p.Id, step, from, p.State);
        return new ProjectTransitionResult(await ViewAsync(p, ct), open, note);
    }

    // ================================================================================================ MB1 link, MB2 unlink

    public async Task<ProjectOrdersResult> LinkAsync(Guid id, ProjectOrdersRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var p = await VisibleAsync(id, Actions.Edit, ct);
        var ids = (req.WorkOrderIds ?? []).Distinct().ToList();
        if (ids.Count == 0) throw new ValidationException("workOrderIds", "Choose at least one work order.");
        // MB1 / K155 (1): only a Draft or Active project takes new members (WOM-63-AC4: a Closed project answers 422)
        if (p.State is not (V.Draft or V.Active))
        {
            throw new CodedException(422, PC.NotOpenForMembers, $"A project that is {Word(p.State)} takes no new work orders.");
        }

        var ctx = await ContextAsync(ct);
        var orders = await db.Set<WorkOrder>().Where(w => ids.Contains(w.Id)).ToListAsync(ct);
        var refused = new List<ProjectOrderRefusal>();
        var accepted = new List<WorkOrder>();
        foreach (var wid in ids)
        {
            var w = orders.FirstOrDefault(x => x.Id == wid);
            if (w is null || !Covers(ctx.OrderSites, [w.SiteId]))
            {
                refused.Add(new ProjectOrderRefusal(wid, null, PC.NotFound, "The work order was not found."));
                continue;
            }

            if (w.ProjectId == p.Id) continue; // already a member: nothing to do
            if (await LinkRefusalAsync(p, w, ctx, ct) is { } r)
            {
                refused.Add(r);
                continue;
            }

            accepted.Add(w);
        }

        if (ids.Count == 1 && refused.Count == 1) throw Refusal(refused[0]);
        foreach (var w in accepted) w.ProjectId = p.Id;
        await SaveMembershipAsync(true, ct);
        foreach (var w in accepted)
        {
            await audit.WriteAsync(new AuditEntry(E.MemberAdded, ProjectEntityTypes.Project, p.Id, null,
                new { work_order_id = w.Id, number = w.Number, project_code = p.Code }, null, SiteId: w.SiteId), ct);
        }

        if (accepted.Count > 0) log.LogInformation("Project {ProjectId}: {Count} work order(s) linked", p.Id, accepted.Count);
        return new ProjectOrdersResult([.. accepted.Select(w => w.Id)], [], refused, await ViewAsync(p, ct));
    }

    public async Task<ProjectOrdersResult> UnlinkAsync(Guid id, ProjectOrdersRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var p = await VisibleAsync(id, Actions.Edit, ct);
        var ids = (req.WorkOrderIds ?? []).Distinct().ToList();
        if (ids.Count == 0) throw new ValidationException("workOrderIds", "Choose at least one work order.");
        var reason = WorkOrderService.Clean(req.Reason);
        if (reason is { Length: > V.ReasonMax }) throw new ValidationException("reason", $"Keep the reason to {V.ReasonMax} characters.");
        // MB2 / E11: a Closed or Cancelled project's members cannot change
        if (p.State is V.Closed or V.Cancelled)
        {
            throw new CodedException(409, PC.MembersSealed, $"The project is {Word(p.State)}: its work orders can no longer be added or removed.");
        }

        var ctx = await ContextAsync(ct);
        var orders = await db.Set<WorkOrder>().Where(w => ids.Contains(w.Id)).ToListAsync(ct);
        var refused = new List<ProjectOrderRefusal>();
        var accepted = new List<WorkOrder>();
        foreach (var wid in ids)
        {
            var w = orders.FirstOrDefault(x => x.Id == wid);
            if (w is null || !Covers(ctx.OrderSites, [w.SiteId])) refused.Add(new ProjectOrderRefusal(wid, null, PC.NotFound, "The work order was not found."));
            else if (w.ProjectId != p.Id) refused.Add(new ProjectOrderRefusal(w.Id, w.Number, PC.NotMember, $"{w.Number} is not a work order of this project."));
            else if (S.IsSealed(w.Status) || w.Imported)
                refused.Add(new ProjectOrderRefusal(w.Id, w.Number, PC.OrderSealed, $"{w.Number} is closed, cancelled, declined or imported and stays in the project."));
            else accepted.Add(w);
        }

        if (accepted.Any(w => w.Status == S.InProgress) && reason is null)
        {
            throw new ValidationException("reason", "Give the reason for removing a work order that is in progress.");
        }

        if (ids.Count == 1 && refused.Count == 1) throw Refusal(refused[0]);
        foreach (var w in accepted) w.ProjectId = null;
        await SaveMembershipAsync(false, ct);
        foreach (var w in accepted)
        {
            await audit.WriteAsync(new AuditEntry(E.MemberRemoved, ProjectEntityTypes.Project, p.Id, new { work_order_id = w.Id, number = w.Number, project_code = p.Code },
                null, reason, SiteId: w.SiteId), ct);
        }

        if (accepted.Count > 0) log.LogInformation("Project {ProjectId}: {Count} work order(s) removed", p.Id, accepted.Count);
        return new ProjectOrdersResult([], [.. accepted.Select(w => w.Id)], refused, await ViewAsync(p, ct));
    }

    /// <summary>MB1 guards of one order (spec 6.1, 13 E5-E8; K147): one project per order, a live order, a site of the project, no cross-project parent.</summary>
    private async Task<ProjectOrderRefusal?> LinkRefusalAsync(Project p, WorkOrder w, Ctx ctx, CancellationToken ct)
    {
        if (w.ProjectId is { } other)
        {
            // E5: the other project is named only when the caller can see it
            var o = await db.Set<Project>().AsNoTracking().Where(x => x.Id == other).Select(x => new { x.Code, x.Name, x.SiteIds }).SingleOrDefaultAsync(ct);
            var named = o is not null && Covers(ctx.ProjectSites, o.SiteIds) ? $" ({o.Code} {o.Name})" : string.Empty;
            return new ProjectOrderRefusal(w.Id, w.Number, PC.InOtherProject, $"{w.Number} is already in another project{named}. Remove it there first.");
        }

        if (S.IsSealed(w.Status) || w.Imported)
        {
            return new ProjectOrderRefusal(w.Id, w.Number, PC.OrderSealed, $"{w.Number} is closed, cancelled, declined or imported and cannot join a project.");
        }

        if (!p.SiteIds.Contains(w.SiteId))
        {
            return new ProjectOrderRefusal(w.Id, w.Number, PC.SiteNotInProject, $"{w.Number} is at a site that is not one of the project's sites.");
        }

        if (w.ParentWorkOrderId is { } parent
            && await db.Set<WorkOrder>().AsNoTracking().Where(x => x.Id == parent).Select(x => x.ProjectId).SingleOrDefaultAsync(ct) is { } pp && pp != p.Id)
        {
            return new ProjectOrderRefusal(w.Id, w.Number, PC.CrossProjectParent, $"{w.Number}: its parent work order is in another project.");
        }

        if (await db.Set<WorkOrder>().AsNoTracking().AnyAsync(x => x.ParentWorkOrderId == w.Id && x.ProjectId != null && x.ProjectId != p.Id, ct))
        {
            return new ProjectOrderRefusal(w.Id, w.Number, PC.CrossProjectParent, $"{w.Number}: one of its follow-up work orders is in another project.");
        }

        return null;
    }

    /// <summary>A single-order refusal as the route answers it: 404 for an order the caller cannot see; 422 for the parent rule (K147); 409 otherwise.</summary>
    private static DomainException Refusal(ProjectOrderRefusal r) => r.Code switch
    {
        PC.NotFound => new NotFoundException(OrderEntity),
        PC.CrossProjectParent => new CodedException(422, r.Code, r.Message, Extra(r)),
        _ => new CodedException(409, r.Code, r.Message, Extra(r)),
    };

    private static Dictionary<string, object?> Extra(ProjectOrderRefusal r) => new() { ["workOrderId"] = r.WorkOrderId, ["number"] = r.Number };

    // ================================================================================================ views

    private sealed record MemberRow(Guid Id, Guid ProjectId, Guid SiteId, string Status);

    /// <summary>The caller's sites: projects.view, work_orders.view and work_orders.view_costs (null = every site).</summary>
    private sealed record Ctx(IReadOnlyCollection<Guid>? ProjectSites, IReadOnlyCollection<Guid>? OrderSites, IReadOnlyCollection<Guid>? CostSites);

    private async Task<Ctx> ContextAsync(CancellationToken ct) => new(
        await access.SitesAsync(Areas.Projects, Actions.View, ct),
        await access.SitesAsync(Areas.WorkOrders, Actions.View, ct),
        await access.SitesAsync(Areas.WorkOrders, Actions.ViewCosts, ct));

    /// <summary>True when <paramref name="sites"/> (null = all) holds ANY of <paramref name="ids"/>.</summary>
    private static bool Covers(IReadOnlyCollection<Guid>? sites, IEnumerable<Guid> ids) => sites is null || ids.Any(sites.Contains);

    private static bool CostsAtAny(Ctx ctx, IEnumerable<Guid> projectSites) => Covers(ctx.CostSites, projectSites);

    /// <summary>Money shows only with work_orders.view_costs at a project site and at every visible member order's site.</summary>
    private static bool CostsVisible(Project p, Ctx ctx, IEnumerable<Guid> orderSites) =>
        ctx.CostSites is null || (CostsAtAny(ctx, p.SiteIds) && orderSites.All(ctx.CostSites.Contains));

    private async Task<bool> AnyAsync(string action, IEnumerable<Guid> projectSites, CancellationToken ct) =>
        Covers(await access.SitesAsync(Areas.Projects, action, ct), projectSites);

    /// <summary>The project when the caller may see it (404 otherwise, never a hint it exists) and, for a change, holds the verb at one of its sites (403).</summary>
    private async Task<Project> VisibleAsync(Guid id, string? action, CancellationToken ct, bool track = false)
    {
        var q = track ? db.Set<Project>().AsQueryable() : db.Set<Project>().AsNoTracking();
        var p = await q.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (!await AnyAsync(Actions.View, p.SiteIds, ct)) throw new NotFoundException(Entity);
        if (action is not null && !await AnyAsync(action, p.SiteIds, ct)) throw new ForbiddenException("You cannot change projects at these sites.");
        return p;
    }

    /// <summary>The member orders the caller can see (work_orders.view at their sites) and whether some are elsewhere (no count, K154).</summary>
    private async Task<(List<WorkOrder> Seen, bool Partial)> MembersAsync(Project p, Ctx ctx, CancellationToken ct)
    {
        var all = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.ProjectId == p.Id).OrderBy(w => w.Number).ToListAsync(ct);
        var seen = all.Where(w => Covers(ctx.OrderSites, [w.SiteId])).ToList();
        return (seen, seen.Count < all.Count);
    }

    private async Task<ProjectView> ViewAsync(Project p, CancellationToken ct)
    {
        var ctx = await ContextAsync(ct);
        var (seen, partial) = await MembersAsync(p, ctx, ct);
        var userIds = new List<Guid> { p.OwnerUserId };
        if (p.ClosedBy is { } closer) userIds.Add(closer);
        var names = await UserNamesAsync(userIds, ct);
        var siteNames = await SiteNamesAsync(p.SiteIds, ct);
        var members = await MemberViewsAsync(seen, ct);
        return Build(p, ctx, names, siteNames, seen.Select(w => w.Status).ToList(), seen.Select(w => w.SiteId), partial, members);
    }

    private static ProjectView Build(Project p, Ctx ctx, IReadOnlyDictionary<Guid, (string Name, bool Active)> users, IReadOnlyDictionary<Guid, string> siteNames,
        IReadOnlyList<string> statuses, IEnumerable<Guid> seenOrderSites, bool partial, IReadOnlyList<ProjectMemberView>? orders)
    {
        (string Name, bool Active) owner = users.TryGetValue(p.OwnerUserId, out var o) ? o : ("Former user", false);
        var costs = CostsVisible(p, ctx, seenOrderSites); // Gate 4 G4-C8: one rule for the list, the detail and the edit
        return new ProjectView(p.Id, p.Code, p.Name, p.Description, p.State, p.OwnerUserId, owner.Name, owner.Active, p.SiteIds,
            [.. p.SiteIds.Select(s => siteNames.GetValueOrDefault(s, string.Empty))], p.PlannedStart, p.PlannedEnd, costs ? p.PlannedBudgetCost : null, p.PlannedHours,
            p.BudgetRef, p.HoldReason, p.CancelReason, p.ActivatedAt, p.ClosedAt, p.ClosedBy is { } cb && users.TryGetValue(cb, out var c) ? c.Name : null,
            partial ? null : p.OpenOrdersAtClose, statuses.Count, statuses.Count(IsOpen), Percent(statuses), partial, costs, p.CreatedAt, p.RowVersion, orders);
    }

    /// <summary>(completed + closed) / (all except cancelled and declined), a whole number; null without such an order (E22).</summary>
    private static int? Percent(IReadOnlyList<string> statuses)
    {
        var denominator = statuses.Count(s => s is not (S.Cancelled or S.Declined));
        if (denominator == 0) return null;
        var done = statuses.Count(s => s is S.Completed or S.Closed);
        return (int)Math.Round(100m * done / denominator, 0, MidpointRounding.AwayFromZero);
    }

    private async Task<List<ProjectMemberView>> MemberViewsAsync(List<WorkOrder> orders, CancellationToken ct)
    {
        if (orders.Count == 0) return [];
        var ids = orders.Select(w => w.Id).ToList();
        var assets = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                            join a in db.Set<Asset>().AsNoTracking() on l.AssetId equals a.Id
                            where ids.Contains(l.WorkOrderId) && l.RemovedAt == null
                            orderby l.Sequence
                            select new { l.WorkOrderId, a.Name }).ToListAsync(ct);
        var labels = await StatusLabelsAsync(ct);
        var siteNames = await SiteNamesAsync(orders.Select(w => w.SiteId), ct);
        var overdue = await OverdueAsync(orders, ct);
        return [.. orders.OrderBy(w => w.Number, StringComparer.Ordinal).Select(w => new ProjectMemberView(w.Id, w.Number, w.Title, w.Status,
            labels.GetValueOrDefault(w.Status, w.Status), w.SiteId, siteNames.GetValueOrDefault(w.SiteId, string.Empty),
            assets.FirstOrDefault(a => a.WorkOrderId == w.Id)?.Name, w.DueDate, overdue.Contains(w.Id), w.ParentWorkOrderId))];
    }

    /// <summary>Open orders whose due date passed in the order's site zone (spec 7.4).</summary>
    private async Task<HashSet<Guid>> OverdueAsync(IEnumerable<WorkOrder> orders, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var dates = new Dictionary<Guid, DateOnly>();
        var result = new HashSet<Guid>();
        foreach (var w in orders.Where(w => IsOpen(w.Status) && w.DueDate is not null))
        {
            if (!dates.TryGetValue(w.SiteId, out var today)) dates[w.SiteId] = today = await notices.SiteDateAsync(w.SiteId, now, ct);
            if (w.DueDate < today) result.Add(w.Id);
        }

        return result;
    }

    private sealed record Downtime(decimal Total, Dictionary<Guid, decimal> PerOrder);

    /// <summary>
    /// Spec 7.3 downtime (the single source, Run 3 spec 7.5 / D14): the out-of-service intervals of the member orders' assets derived from all
    /// their status events, kept when one of the interval's events was written by a member order, merged per asset (an hour on one asset counts
    /// once even when two member orders touched it). Per order: the intervals that order touched, merged the same way.
    /// </summary>
    private async Task<Downtime> DowntimeAsync(IReadOnlyList<Guid> orderIds, CancellationToken ct)
    {
        if (orderIds.Count == 0) return new Downtime(0m, []);
        var assetIds = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => orderIds.Contains(l.WorkOrderId) && l.RemovedAt == null)
            .Select(l => l.AssetId).Distinct().ToListAsync(ct);
        if (assetIds.Count == 0) return new Downtime(0m, []);
        var events = await db.Set<AssetStatusEvent>().AsNoTracking().Where(e => assetIds.Contains(e.AssetId))
            .OrderBy(e => e.EffectiveAt).ThenBy(e => e.Id)
            .Select(e => new { e.AssetId, e.FromStatus, e.ToStatus, e.EffectiveAt, e.WorkOrderId }).ToListAsync(ct);
        var now = clock.UtcNow;
        var all = new List<(Guid Asset, DowntimeSpan Span, HashSet<Guid> Orders)>();
        foreach (var group in events.GroupBy(e => e.AssetId))
        {
            DateTimeOffset? start = null;
            var touched = new HashSet<Guid>();
            foreach (var e in group)
            {
                if (e.ToStatus == AssetStatuses.OutOfService && e.FromStatus != AssetStatuses.OutOfService)
                {
                    start = e.EffectiveAt;
                    touched = [];
                    if (e.WorkOrderId is { } w0 && orderIds.Contains(w0)) touched.Add(w0);
                }
                else if (start is { } s && e.FromStatus == AssetStatuses.OutOfService)
                {
                    if (e.WorkOrderId is { } w1 && orderIds.Contains(w1)) touched.Add(w1);
                    if (e.ToStatus == AssetStatuses.OutOfService) continue;
                    if (touched.Count > 0) all.Add((group.Key, new DowntimeSpan(s, e.EffectiveAt, "work_order"), touched));
                    start = null;
                }
            }

            if (start is { } open && touched.Count > 0) all.Add((group.Key, new DowntimeSpan(open, null, "work_order"), touched));
        }

        decimal Hours(IEnumerable<(Guid Asset, DowntimeSpan Span, HashSet<Guid> Orders)> spans) =>
            spans.GroupBy(x => x.Asset).Sum(g => DowntimeMerge.Hours(DowntimeMerge.Merge(g.Select(x => x.Span)), now));

        var per = orderIds.ToDictionary(o => o, o => Round(Hours(all.Where(x => x.Orders.Contains(o)))));
        return new Downtime(Round(Hours(all)), per);
    }

    private static decimal Round(decimal v) => decimal.Round(v, 2, MidpointRounding.AwayFromZero);

    private async Task<Dictionary<string, string>> StatusLabelsAsync(CancellationToken ct) =>
        await db.Set<WorkOrderStatusSetting>().AsNoTracking().ToDictionaryAsync(s => s.Status, s => s.Label, ct);

    private async Task<Dictionary<Guid, (string Name, bool Active)>> UserNamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        if (list.Count == 0) return [];
        return await db.Set<AppUser>().AsNoTracking().Where(u => list.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => (u.Status == "deactivated" ? "Former user" : u.FullName, u.Status == "active"), ct);
    }

    private async Task<Dictionary<Guid, string>> SiteNamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        if (list.Count == 0) return [];
        return await db.Set<LocationNode>().AsNoTracking().Where(n => list.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
    }

    private static string Word(string state) => state switch
    {
        V.Draft => "Draft",
        V.Active => "Active",
        V.OnHold => "On hold",
        V.Closed => "Closed",
        V.Cancelled => "Cancelled",
        _ => state,
    };

    private static object Snapshot(Project p) => new
    {
        code = p.Code, name = p.Name, description = p.Description, owner_user_id = p.OwnerUserId, site_ids = p.SiteIds, planned_start = p.PlannedStart,
        planned_end = p.PlannedEnd, planned_budget_cost = p.PlannedBudgetCost, planned_hours = p.PlannedHours, budget_ref = p.BudgetRef, state = p.State,
    };

    // ================================================================================================ validation and saving

    private sealed record Input(string Name, string? Description, Guid OwnerUserId, Guid[] SiteIds, DateOnly? PlannedStart, DateOnly? PlannedEnd,
        decimal? PlannedBudgetCost, decimal? PlannedHours, string? BudgetRef);

    /// <summary>Spec 5.1 field rules; every failing field is named (422).</summary>
    private static Input Validate(ProjectBody b)
    {
        var errors = new Dictionary<string, string[]>();
        var name = WorkOrderService.Clean(b.Name);
        if (name is null) errors["name"] = ["Enter a name."];
        else if (name.Length < V.NameMin || name.Length > V.NameMax) errors["name"] = [$"The name is {V.NameMin} to {V.NameMax} characters."];
        var description = WorkOrderService.Clean(b.Description);
        if (description is { Length: > V.DescriptionMax }) errors["description"] = [$"Keep the description to {V.DescriptionMax} characters."];
        if (b.OwnerUserId is null || b.OwnerUserId == Guid.Empty) errors["ownerUserId"] = ["Choose the owner."];
        var sites = (b.SiteIds ?? []).Distinct().ToArray();
        if (sites.Length == 0 || sites.Contains(Guid.Empty)) errors["siteIds"] = ["Choose at least one site."];
        if (b.PlannedStart is { } s && b.PlannedEnd is { } e && e < s) errors["plannedEnd"] = ["The planned end cannot be before the planned start."];
        if (b.PlannedBudgetCost is < 0) errors["plannedBudgetCost"] = ["The planned budget cannot be negative."];
        if (b.PlannedBudgetCost is > 999_999_999_999.99m) errors["plannedBudgetCost"] = ["The planned budget is too large."];
        if (b.PlannedHours is < 0) errors["plannedHours"] = ["The planned hours cannot be negative."];
        if (b.PlannedHours is > 99_999_999.99m) errors["plannedHours"] = ["The planned hours are too large."];
        var budgetRef = WorkOrderService.Clean(b.BudgetRef);
        if (budgetRef is { Length: > V.BudgetRefMax }) errors["budgetRef"] = [$"Keep the reference to {V.BudgetRefMax} characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        return new Input(name!, description, b.OwnerUserId!.Value, sites, b.PlannedStart, b.PlannedEnd, b.PlannedBudgetCost, b.PlannedHours, budgetRef);
    }

    /// <summary>Every site is a site of the organization (422 siteIds) and the caller holds the verb at each new one (403).</summary>
    private async Task EnsureSitesAsync(Guid[] siteIds, string action, string message, CancellationToken ct)
    {
        if (siteIds.Length == 0) return;
        var known = await db.Set<Site>().AsNoTracking().Where(s => siteIds.Contains(s.Id)).Select(s => s.Id).ToListAsync(ct);
        if (known.Count != siteIds.Length) throw new ValidationException("siteIds", "One of the sites is not a site of your organization.");
        var mine = await access.SitesAsync(Areas.Projects, action, ct);
        if (mine is not null && !siteIds.All(mine.Contains)) throw new ForbiddenException(message);
    }

    /// <summary>Spec 5.1: the owner is an active user holding projects.view at one of the project's sites.</summary>
    private async Task EnsureOwnerAsync(Guid ownerId, Guid[] siteIds, CancellationToken ct)
    {
        var active = ownerId != SystemActor.Id && await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == ownerId && u.Status == "active", ct);
        if (!active) throw new ValidationException("ownerUserId", "Choose an active user as the owner.");
        var their = await access.OfUserAsync(ownerId, ct);
        if (!siteIds.Any(s => their.HasForSite(Areas.Projects, Actions.View, s)))
        {
            throw new ValidationException("ownerUserId", "The owner needs the permission projects.view at one of the project's sites.");
        }
    }

    private async Task EnsureNameFreeAsync(string name, Guid? except, CancellationToken ct)
    {
        var normalized = name.Trim().ToLower();
        var taken = await db.Set<Project>().AsNoTracking()
            .AnyAsync(p => p.State != V.Cancelled && p.Name.Trim().ToLower() == normalized && (except == null || p.Id != except), ct);
        if (taken) throw new ValidationException("name", "A project with this name already exists. Choose another name.");
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException pg)
        {
            throw pg.ConstraintName switch
            {
                V.NameUnique => new ValidationException("name", "A project with this name already exists. Choose another name."),
                V.SitesKey or V.SitesCheck => new ValidationException("siteIds", "Choose each site once, from your organization's sites."),
                V.PlannedDates => new ValidationException("plannedEnd", "The planned end cannot be before the planned start."),
                V.SitesMembers => new CodedException(409, PC.SiteHasMembers, "A site cannot leave the project while member work orders sit there."),
                _ when pg.SqlState == "WW001" => new CodedException(409, PC.InvalidTransition, "The project cannot change this way."),
                _ => ex,
            };
        }
    }

    /// <summary>The database floor of MB1 / MB2 (M056 tg_work_order_project, tg_work_order_closed_freeze) as coded refusals (K147, K155 (1)).</summary>
    private async Task SaveMembershipAsync(bool link, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException pg)
        {
            throw pg.ConstraintName switch
            {
                V.WorkOrderParent => new CodedException(422, PC.CrossProjectParent, "A work order and its parent cannot be in different projects."),
                V.WorkOrderProjectState => link
                    ? new CodedException(422, PC.NotOpenForMembers, "The project takes no new work orders.")
                    : new CodedException(409, PC.MembersSealed, "The project's work orders can no longer be removed."),
                V.WorkOrderSite => new CodedException(409, PC.SiteNotInProject, "A work order is at a site that is not one of the project's sites."),
                V.WorkOrderOrderState => new CodedException(409, PC.OrderSealed, "A closed, cancelled, declined or imported work order cannot join or leave a project."),
                V.WorkOrderProjectKey => new NotFoundException(Entity),
                _ when pg.SqlState is "WW001" or "WW003" => new CodedException(409, PC.OrderSealed, "A sealed work order cannot join or leave a project."),
                _ => ex,
            };
        }
    }
}
