using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 4 R6b My day (PLN-07; Functional Spec Planning v1 section 7.9, D18; forks K122, K127, K128 (4), (5)): the caller's own orders only
/// (assigned to the person, or to a crew the person is on): those scheduled on the site-local day, the overdue ones (scheduled or due before
/// today, back to overdue_lookback_days) and PM orders only inside their lead window (due within lookahead_days_pm). Ordered by scheduled start
/// (time) or building then floor (location); an explicit order is remembered in the person's preference store (scheduling.myday.order) and a
/// later call without it uses the stored choice. Orders reassigned away from the caller today are listed apart (the notice). Another person's
/// order, or another organization's, answers 404 (GET /scheduling/my-day/{id}). Online only: nothing is cached here.
/// </summary>
public sealed partial class PlanningService
{
    private const string OrderTime = "time";
    private const string OrderLocation = "location";
    private const string PreferenceEntity = "person_preference";
    private const string PreferenceChanged = "preference.changed"; // the preference store's own event (UX1), no new name

    private static readonly string[] MyDayStatuses =
        [WorkOrderStatuses.Approved, WorkOrderStatuses.Planned, WorkOrderStatuses.Scheduled, WorkOrderStatuses.InProgress, WorkOrderStatuses.OnHold];

    public async Task<MyDayView> MyDayAsync(string? order, CancellationToken ct = default)
    {
        var me = Person();
        var asked = Clean(order)?.ToLowerInvariant();
        if (asked is not (null or OrderTime or OrderLocation)) throw new ValidationException("order", "Choose time or location order.");
        var stored = await StoredOrderAsync(me, ct);
        if (asked is not null && asked != stored.Value) await StoreOrderAsync(me, asked, stored.Row, ct);
        var chosen = asked ?? stored.Value ?? OrderTime;

        var orders = await MyOrdersAsync(me, ct);
        var lookback = await rules.IntAsync(PlanningRuleKeys.MyDay, PlanningRuleKeys.OverdueLookbackDays, ct);
        var lookahead = await rules.IntAsync(PlanningRuleKeys.MyDay, PlanningRuleKeys.LookaheadDaysPm, ct);
        var cycleDue = await CycleDueAsync(orders, ct);
        var listed = new List<(WorkOrder Order, bool Overdue)>();
        foreach (var w in orders)
        {
            var zone = await ZoneOfAsync(w.SiteId, ct);
            var today = SiteDateMath.Today(clock, zone);
            var due = w.DueDate ?? cycleDue.GetValueOrDefault(w.Id);
            if (w.ScheduledStart is { } s)
            {
                var day = SiteDateMath.ToSiteLocalDate(s, zone);
                if (day == today) listed.Add((w, false));
                else if (day < today && day >= today.AddDays(-lookback)) listed.Add((w, true));
                continue;
            }

            if (due is not { } d) continue;
            if (d < today)
            {
                if (d >= today.AddDays(-lookback)) listed.Add((w, true));
            }
            else if (d == today)
            {
                listed.Add((w, false)); // Run 8 W5a (K8-89, K8-101 (3); spec 7.9 "today's orders"): due today on the site-local day
            }
            else if (w.PmScheduleId is not null && d <= today.AddDays(lookahead))
            {
                listed.Add((w, false)); // a PM order inside its lead window (spec 7.9)
            }
        }

        var items = await ItemsAsync(listed, cycleDue, ct);
        items = chosen == OrderLocation
            ? [.. items.OrderBy(i => i.Building ?? "￿", StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Floor ?? "￿", StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.ScheduledStart ?? DateTimeOffset.MaxValue).ThenBy(i => i.Number, StringComparer.Ordinal)]
            : [.. items.OrderBy(i => i.ScheduledStart ?? DateTimeOffset.MaxValue).ThenBy(i => i.DueLocalDate ?? DateOnly.MaxValue).ThenBy(i => i.Number, StringComparer.Ordinal)];
        var zoneOf = items.FirstOrDefault()?.SiteTzId ?? await DefaultZoneAsync(ct);
        return new MyDayView(zoneOf, SiteDateMath.Today(clock, zoneOf), chosen, items, await ReassignedAwayAsync(me, ct));
    }

    public async Task<MyDayItem> MyDayItemAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var me = Person();
        var w = (await MyOrdersAsync(me, ct, workOrderId)).FirstOrDefault() ?? throw new NotFoundException(OrderEntity);
        var cycleDue = await CycleDueAsync([w], ct);
        var zone = await ZoneOfAsync(w.SiteId, ct);
        var today = SiteDateMath.Today(clock, zone);
        var due = w.DueDate ?? cycleDue.GetValueOrDefault(w.Id);
        var overdue = w.ScheduledStart is { } s ? SiteDateMath.ToSiteLocalDate(s, zone) < today : due is { } d && d < today;
        return (await ItemsAsync([(w, overdue)], cycleDue, ct))[0];
    }

    // ================================================================================================ helpers

    private Guid Person() => IsPerson ? actor.ActorId : throw new ForbiddenException("My day belongs to a signed-in person.");

    /// <summary>The open orders the person is live on (a person row, or a crew row of a crew the person is on today).</summary>
    private async Task<List<WorkOrder>> MyOrdersAsync(Guid me, CancellationToken ct, Guid? only = null)
    {
        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var teams = await db.Set<TeamMember>().AsNoTracking().Where(m => m.UserId == me && (m.LeftOn == null || m.LeftOn > today))
            .Select(m => m.TeamId).Distinct().ToListAsync(ct);
        var q = from w in db.Set<WorkOrder>().AsNoTracking()
                where MyDayStatuses.Contains(w.Status)
                      && db.Set<WorkOrderAssignment>().Any(a => a.WorkOrderId == w.Id && a.State == WorkOrderAssignmentStates.Active
                                                                 && (a.AssigneeUserId == me || (a.AssigneeTeamId != null && teams.Contains(a.AssigneeTeamId.Value))))
                select w;
        if (only is { } id) q = q.Where(w => w.Id == id);
        return await q.ToListAsync(ct);
    }

    private async Task<Dictionary<Guid, DateOnly?>> CycleDueAsync(IReadOnlyList<WorkOrder> orders, CancellationToken ct)
    {
        var cycleIds = orders.Where(o => o.PmCycleId != null).Select(o => o.PmCycleId!.Value).Distinct().ToList();
        var due = await db.Set<PmCycle>().AsNoTracking().Where(c => cycleIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.DueLocalDate, ct);
        return orders.Where(o => o.PmCycleId != null).ToDictionary(o => o.Id, o => due.TryGetValue(o.PmCycleId!.Value, out var d) ? d : (DateOnly?)null);
    }

    private async Task<List<MyDayItem>> ItemsAsync(IReadOnlyList<(WorkOrder Order, bool Overdue)> listed, Dictionary<Guid, DateOnly?> cycleDue, CancellationToken ct)
    {
        var orders = listed.Select(x => x.Order).ToList();
        var facts = await OrderFactsAsync(orders, ct);
        var places = await BuildingsAsync(orders.Select(o => o.LocationId).Distinct().ToList(), ct);
        var result = new List<MyDayItem>();
        foreach (var (w, overdue) in listed)
        {
            var zone = await ZoneOfAsync(w.SiteId, ct);
            var asset = facts.FirstAsset.TryGetValue(w.Id, out var a) ? a : ((string Tag, string Name)?)null;
            var place = places.GetValueOrDefault(w.LocationId);
            result.Add(new MyDayItem(w.Id, w.Id, w.Number, w.Title, asset?.Tag, asset?.Name, facts.Locations.GetValueOrDefault(w.LocationId), place.Building, place.Floor,
                w.ScheduledStart, w.ScheduledEnd, zone, w.DueDate ?? cycleDue.GetValueOrDefault(w.Id), facts.Labels.GetValueOrDefault(w.PriorityId), w.SafetyFlag, w.Status,
                StatusLabel(w.Status), w.Status == WorkOrderStatuses.OnHold, overdue, w.Source, facts.PmNumbers.GetValueOrDefault(w.Id), w.RowVersion));
        }

        return result;
    }

    /// <summary>The building (the node under the site) and the floor (the node under the building) of each location.</summary>
    private async Task<Dictionary<Guid, (string? Building, string? Floor)>> BuildingsAsync(List<Guid> locations, CancellationToken ct)
    {
        var closure = await db.Set<LocationClosure>().AsNoTracking().Where(c => locations.Contains(c.DescendantId)).ToListAsync(ct);
        var nodeIds = closure.Select(c => c.AncestorId).Distinct().ToList();
        var names = await db.Set<LocationNode>().AsNoTracking().Where(n => nodeIds.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        var result = new Dictionary<Guid, (string?, string?)>();
        foreach (var g in closure.GroupBy(c => c.DescendantId))
        {
            var path = g.OrderByDescending(c => c.Depth).Select(c => names.GetValueOrDefault(c.AncestorId)).ToList(); // the site first, the location last
            result[g.Key] = (path.Count > 1 ? path[1] : null, path.Count > 2 ? path[2] : null);
        }

        return result;
    }

    private static string StatusLabel(string status) => status.Length == 0 ? status : char.ToUpperInvariant(status[0]) + status[1..].Replace('_', ' ');

    private async Task<IReadOnlyList<MyDayGone>> ReassignedAwayAsync(Guid me, CancellationToken ct)
    {
        var since = clock.UtcNow.AddDays(-1);
        var gone = await (from a in db.Set<WorkOrderAssignment>().AsNoTracking()
                          join w in db.Set<WorkOrder>().AsNoTracking() on a.WorkOrderId equals w.Id
                          where a.AssigneeUserId == me && a.State == WorkOrderAssignmentStates.Superseded && a.SupersededAt >= since
                                && !db.Set<WorkOrderAssignment>().Any(x => x.WorkOrderId == w.Id && x.State == WorkOrderAssignmentStates.Active && x.AssigneeUserId == me)
                          select new { w.Id, w.Number, w.Title }).Distinct().ToListAsync(ct);
        return [.. gone.OrderBy(g => g.Number, StringComparer.Ordinal).Select(g => new MyDayGone(g.Id, g.Number, g.Title))];
    }

    /// <summary>The zone of an empty day: the first site of the organization by name (every site has a zone, PLN-09).</summary>
    private async Task<string> DefaultZoneAsync(CancellationToken ct)
    {
        var site = await (from s in db.Set<Site>().AsNoTracking() join n in db.Set<LocationNode>().AsNoTracking() on s.Id equals n.Id orderby n.Name select s.Id).FirstOrDefaultAsync(ct);
        return site == Guid.Empty ? TimeZoneInfo.Utc.Id : await ZoneOfAsync(site, ct);
    }

    private async Task<(PersonPreference? Row, string? Value)> StoredOrderAsync(Guid me, CancellationToken ct)
    {
        var row = await db.Set<PersonPreference>().SingleOrDefaultAsync(p => p.UserId == me && p.PrefKey == PlanningPreferenceKeys.MyDayOrder, ct);
        if (row is null) return (null, null);
        try
        {
            var v = JsonSerializer.Deserialize<string>(row.Value);
            return (row, v is OrderTime or OrderLocation ? v : null);
        }
        catch (JsonException)
        {
            return (row, null);
        }
    }

    /// <summary>K122 / K128 (5): the explicit order is remembered per person (the preference store's row and its preference.changed event, key only).</summary>
    private async Task StoreOrderAsync(Guid me, string order, PersonPreference? row, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(order);
        if (row is null)
        {
            row = new PersonPreference { OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = Ids.New(), UserId = me, PrefKey = PlanningPreferenceKeys.MyDayOrder, Value = json };
            db.Add(row);
        }
        else
        {
            row.Value = json;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PreferenceChanged, PreferenceEntity, row.Id, null, null, FieldName: PlanningPreferenceKeys.MyDayOrder), ct);
        log.LogInformation("My day order remembered for user {UserId}", me);
    }
}
