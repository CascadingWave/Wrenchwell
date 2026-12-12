using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using RV = Wrenchwell.Modules.Scheduling.Contracts.ReadinessValues;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 4 R6b backlog (PLN-05; Functional Spec Planning v1 section 7.3; forks K120, K127, K128 (7)): approved, planned and scheduled orders not yet
/// started, split by the ONE readiness evaluator into Ready (ready) and Planned (not yet ready), and On hold separately. Server-paged; the
/// caller's scheduling.view sites filter the rows AND the counts; a site filter outside them (or of another organization) answers 404.
/// Regulated PM orders within regulated_pin_days_before_max of their hard maximum are pinned to the top with the maximum shown. Aging is
/// rule data (aging_buckets_days, site-local days from the planned date, else from the day the order was created); the formulas are
/// "interim v1" until reports (S5). A reader only: no audit event.
/// </summary>
public sealed partial class PlanningService
{
    private const string TabReady = "ready";
    private const string TabPlanned = "planned";
    private const string TabOnHold = "on_hold";
    private const string FormulaInterim = "interim v1";
    private const int DefaultPageSize = 50;
    private const int PageSizeLimit = 200;

    private static readonly string[] BacklogOpen = [WorkOrderStatuses.Approved, WorkOrderStatuses.Planned, WorkOrderStatuses.Scheduled];

    private sealed record OrderFacts(
        Dictionary<Guid, string> Labels, Dictionary<Guid, (string Tag, string Name)> FirstAsset, Dictionary<Guid, Guid> AssetClass, Dictionary<Guid, string> Locations,
        Dictionary<Guid, (Guid? User, Guid? Team, string? Name)> Assignees, Dictionary<Guid, (DateOnly Max, string Number, string Name, bool Regulated)> HardMax,
        Dictionary<Guid, string> PmNumbers);

    public async Task<BacklogPage> BacklogAsync(BacklogQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        await EnsureBoardReaderAsync(ct);
        var tab = Clean(query.Tab)?.ToLowerInvariant();
        if (tab is not (TabReady or TabPlanned or TabOnHold)) throw new ValidationException("tab", "Choose the Ready, Planned or On hold tab.");
        var page = Math.Max(query.Page ?? 1, 1);
        var size = Math.Clamp(query.PageSize ?? DefaultPageSize, 1, PageSizeLimit);
        var rows = await BacklogRowsAsync(query, ct);
        var counts = new BacklogCounts(rows.Count(r => r.Item.Status != WorkOrderStatuses.OnHold && r.Item.Readiness.Overall == RV.Ready),
            rows.Count(r => r.Item.Status != WorkOrderStatuses.OnHold && r.Item.Readiness.Overall != RV.Ready), rows.Count(r => r.Item.Status == WorkOrderStatuses.OnHold));
        var inTab = rows.Where(r => tab switch
        {
            TabOnHold => r.Item.Status == WorkOrderStatuses.OnHold,
            TabReady => r.Item.Status != WorkOrderStatuses.OnHold && r.Item.Readiness.Overall == RV.Ready,
            _ => r.Item.Status != WorkOrderStatuses.OnHold && r.Item.Readiness.Overall != RV.Ready,
        }).ToList();
        var sorted = Sort(inTab, query.Sort);
        var items = sorted.Skip((page - 1) * size).Take(size).Select(r => r.Item).ToList();
        return new BacklogPage(items, inTab.Count, page, size, counts, tab, FormulaInterim);
    }

    private sealed record BacklogRow(BacklogItem Item, DateTimeOffset CreatedAt, int PrioritySort);

    /// <summary>Every backlog row in the caller's scope under the filters (all tabs), readiness evaluated.</summary>
    private async Task<List<BacklogRow>> BacklogRowsAsync(BacklogQuery query, CancellationToken ct)
    {
        if (query.Site is { } siteFilter) await VisibleSiteAsync(siteFilter, ct);
        var sites = await SitesAsync(Actions.View, ct);
        var statuses = BacklogOpen.Append(WorkOrderStatuses.OnHold).ToArray();
        var q = db.Set<WorkOrder>().AsNoTracking().Where(w => statuses.Contains(w.Status));
        if (sites is { AllSites: false }) q = q.Where(w => sites.SiteIds.Contains(w.SiteId));
        if (query.Site is { } s) q = q.Where(w => w.SiteId == s);
        if (query.Type is { } t) q = q.Where(w => w.TypeId == t);
        if (query.Priority is { } p) q = q.Where(w => w.PriorityId == p);
        if (Clean(query.Source) is { } source) q = q.Where(w => w.Source == source);
        if (query.Assignee is { } a)
        {
            q = q.Where(w => db.Set<WorkOrderAssignment>().Any(x => x.WorkOrderId == w.Id && x.State == WorkOrderAssignmentStates.Active && x.AssigneeUserId == a));
        }

        if (query.Team is { } team)
        {
            q = q.Where(w => db.Set<WorkOrderAssignment>().Any(x => x.WorkOrderId == w.Id && x.State == WorkOrderAssignmentStates.Active && x.AssigneeTeamId == team));
        }

        if (query.AssetClass is { } cls)
        {
            q = q.Where(w => (from wa in db.Set<WorkOrderAsset>() join x in db.Set<Asset>() on wa.AssetId equals x.Id where wa.WorkOrderId == w.Id && x.AssetClassId == cls select wa.Id).Any());
        }

        var orders = await q.OrderBy(w => w.Number).ToListAsync(ct);
        var facts = await OrderFactsAsync(orders, ct);
        var readiness = await EvaluateReadinessAsync(orders, null, ct);
        var buckets = await AgingBucketsAsync(ct);
        var pinDays = await rules.IntAsync(PlanningRuleKeys.Backlog, PlanningRuleKeys.RegulatedPinDaysBeforeMax, ct);
        var prioritySort = await PrioritySortAsync(orders, ct);
        var result = new List<BacklogRow>();
        foreach (var w in orders)
        {
            var zone = await ZoneOfAsync(w.SiteId, ct);
            var today = SiteDateMath.Today(clock, zone);
            var r = readiness[w.Id];
            DateOnly? planned = w.ScheduledStart is { } st ? SiteDateMath.ToSiteLocalDate(st, zone) : null;
            var from = planned ?? SiteDateMath.ToSiteLocalDate(w.CreatedAt, zone);
            var age = Math.Max(0, today.DayNumber - from.DayNumber);
            var hm = facts.HardMax.TryGetValue(w.Id, out var h) ? h : ((DateOnly Max, string Number, string Name, bool Regulated)?)null;
            var regulated = hm?.Regulated ?? false;
            var pinned = hm is { Regulated: true } x && today.AddDays(pinDays) >= x.Max;
            BacklogHardMax? warning = hm is { } m && (pinned || (planned is { } pd && pd > m.Max)) ? new BacklogHardMax(m.Max, m.Number, m.Name, pinned, zone) : null;
            var who = facts.Assignees.GetValueOrDefault(w.Id);
            var asset = facts.FirstAsset.TryGetValue(w.Id, out var fa) ? $"{fa.Tag} {fa.Name}" : null;
            var typeLabel = facts.Labels.GetValueOrDefault(w.TypeId);
            var priorityLabel = facts.Labels.GetValueOrDefault(w.PriorityId);
            var item = new BacklogItem(w.Id, w.Number, w.Title, asset, facts.Locations.GetValueOrDefault(w.LocationId), typeLabel, typeLabel, priorityLabel, priorityLabel,
                w.DueDate, zone, planned, age, BucketLabel(age, buckets), new BacklogReadiness(r.Overall, r.Forced, r.Reasons), warning, hm?.Max, pinned, who.Name, who.User,
                w.Status, w.Source, regulated, w.EstimatedHours, w.RowVersion);
            if (query.Regulated is { } reg && reg != regulated) continue;
            if (query.Ready is { } ready && ready != (r.Overall == RV.Ready)) continue;
            result.Add(new BacklogRow(item, w.CreatedAt, prioritySort.GetValueOrDefault(w.PriorityId)));
        }

        return result;
    }

    /// <summary>Pinned rows first (nearest maximum first), then the asked sort (planned | due | priority | number | aging, "-" for descending), default planned date then due date.</summary>
    private static List<BacklogRow> Sort(List<BacklogRow> rows, string? sort)
    {
        var key = Clean(sort)?.ToLowerInvariant() ?? "planned";
        var desc = key.StartsWith('-');
        key = key.TrimStart('-');
        var pinned = rows.Where(r => r.Item.Pinned).OrderBy(r => r.Item.HardMaxLocalDate).ThenBy(r => r.Item.Number, StringComparer.Ordinal);
        var rest = rows.Where(r => !r.Item.Pinned);
        IOrderedEnumerable<BacklogRow> ordered = key switch
        {
            "due" => desc ? rest.OrderByDescending(r => r.Item.DueLocalDate ?? DateOnly.MinValue) : rest.OrderBy(r => r.Item.DueLocalDate ?? DateOnly.MaxValue),
            "priority" => desc ? rest.OrderByDescending(r => r.PrioritySort) : rest.OrderBy(r => r.PrioritySort),
            "number" => desc ? rest.OrderByDescending(r => r.Item.Number, StringComparer.Ordinal) : rest.OrderBy(r => r.Item.Number, StringComparer.Ordinal),
            "aging" => desc ? rest.OrderBy(r => r.Item.AgeDays) : rest.OrderByDescending(r => r.Item.AgeDays),
            _ => desc ? rest.OrderByDescending(r => r.Item.PlannedLocalDate ?? DateOnly.MinValue)
                : rest.OrderBy(r => r.Item.PlannedLocalDate ?? DateOnly.MaxValue).ThenBy(r => r.Item.DueLocalDate ?? DateOnly.MaxValue),
        };
        return [.. pinned, .. ordered.ThenByDescending(r => r.CreatedAt).ThenBy(r => r.Item.Number, StringComparer.Ordinal)];
    }

    /// <summary>The aging buckets (rule data scheduling.backlog aging_buckets_days, ascending upper bounds in days).</summary>
    private async Task<int[]> AgingBucketsAsync(CancellationToken ct)
    {
        var v = await rules.GetAsync(PlanningRuleKeys.Backlog, PlanningRuleKeys.AgingBucketsDays, null, ct);
        var list = v.Json is { } json ? JsonSerializer.Deserialize<int[]>(json) ?? [] : [];
        if (list.Length == 0) throw new InvalidOperationException($"Rule {PlanningRuleKeys.Backlog}/{PlanningRuleKeys.AgingBucketsDays} has no buckets.");
        return [.. list.Distinct().Order()];
    }

    /// <summary>"0-7 days", "8-14 days", ..., "over 30 days" for the rule bounds.</summary>
    private static string BucketLabel(int age, int[] bounds)
    {
        var low = 0;
        foreach (var b in bounds)
        {
            if (age <= b) return $"{low.ToString(CultureInfo.InvariantCulture)}-{b.ToString(CultureInfo.InvariantCulture)} days";
            low = b + 1;
        }

        return $"over {bounds[^1].ToString(CultureInfo.InvariantCulture)} days";
    }

    private async Task<Dictionary<Guid, int>> PrioritySortAsync(IReadOnlyList<WorkOrder> orders, CancellationToken ct)
    {
        var ids = orders.Select(o => o.PriorityId).Distinct().ToList();
        return await db.Set<ConfigListValue>().AsNoTracking().Where(v => ids.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.SortOrder, ct);
    }

    /// <summary>Labels, first asset, location, live assignee and the PM hard maximum of a set of orders (a few queries for any number).</summary>
    private async Task<OrderFacts> OrderFactsAsync(IReadOnlyList<WorkOrder> orders, CancellationToken ct)
    {
        var ids = orders.Select(o => o.Id).ToList();
        var valueIds = orders.SelectMany(o => new[] { o.TypeId, o.PriorityId }).Distinct().ToList();
        var labels = await db.Set<ConfigListValue>().AsNoTracking().Where(v => valueIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
        var assetRows = await (from wa in db.Set<WorkOrderAsset>().AsNoTracking()
                               join a in db.Set<Asset>().AsNoTracking() on wa.AssetId equals a.Id
                               where ids.Contains(wa.WorkOrderId)
                               orderby wa.Sequence
                               select new { wa.WorkOrderId, a.Tag, a.Name, a.AssetClassId }).ToListAsync(ct);
        var first = assetRows.GroupBy(a => a.WorkOrderId).ToDictionary(g => g.Key, g => (g.First().Tag, g.First().Name));
        var classes = assetRows.GroupBy(a => a.WorkOrderId).ToDictionary(g => g.Key, g => g.First().AssetClassId);
        var locIds = orders.Select(o => o.LocationId).Distinct().ToList();
        var locations = await db.Set<LocationNode>().AsNoTracking().Where(n => locIds.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        var assignments = (await db.Set<WorkOrderAssignment>().AsNoTracking()
                .Where(a => ids.Contains(a.WorkOrderId) && a.State == WorkOrderAssignmentStates.Active && a.AssigneeInactiveAt == null)
                .OrderBy(a => a.AssignedAt).ThenBy(a => a.Id).Select(a => new { a.WorkOrderId, a.AssigneeUserId, a.AssigneeTeamId }).ToListAsync(ct))
            .GroupBy(a => a.WorkOrderId).ToDictionary(g => g.Key, g => (User: g.Select(x => x.AssigneeUserId).FirstOrDefault(x => x is not null),
                Team: g.Select(x => x.AssigneeTeamId).FirstOrDefault(x => x is not null)));
        var userIds = assignments.Values.Where(x => x.User is not null).Select(x => x.User!.Value).Distinct().ToList();
        var teamIds = assignments.Values.Where(x => x.Team is not null).Select(x => x.Team!.Value).Distinct().ToList();
        var userNames = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var teamNames = await db.Set<Team>().AsNoTracking().Where(t => teamIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var assignees = assignments.ToDictionary(kv => kv.Key, kv => (kv.Value.User, kv.Value.Team,
            kv.Value.User is { } u ? userNames.GetValueOrDefault(u) : kv.Value.Team is { } t ? teamNames.GetValueOrDefault(t) : null));
        var cycleIds = orders.Where(o => o.PmCycleId != null).Select(o => o.PmCycleId!.Value).Distinct().ToList();
        var cycles = await (from c in db.Set<PmCycle>().AsNoTracking()
                            join i in db.Set<PmInstance>().AsNoTracking() on c.InstanceId equals i.Id
                            join p in db.Set<PmSchedule>().AsNoTracking() on c.PmScheduleId equals p.Id
                            where cycleIds.Contains(c.Id)
                            select new { c.Id, Max = c.HardMaxLocalDate ?? i.HardMaxDueLocalDate, p.Number, p.Name, Regulated = c.Regulated || p.Regulated }).ToListAsync(ct);
        var hardMax = new Dictionary<Guid, (DateOnly, string, string, bool)>();
        var pmNumbers = new Dictionary<Guid, string>();
        foreach (var w in orders.Where(o => o.PmCycleId != null))
        {
            var c = cycles.FirstOrDefault(x => x.Id == w.PmCycleId);
            if (c is null) continue;
            pmNumbers[w.Id] = c.Number;
            if (c.Max is { } m) hardMax[w.Id] = (m, c.Number, c.Name, c.Regulated);
        }

        return new OrderFacts(labels, first, classes, locations, assignees, hardMax, pmNumbers);
    }
}
