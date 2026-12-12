using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using PV = Wrenchwell.Data.Entities.Run4PlanningValues;

namespace Wrenchwell.Modules.Scheduling;

public sealed partial class PlanningService
{
    private const string ViewDay = "day";
    private const string ViewWeek = "week";
    private const string ViewMonth = "month";
    private const string RowsPeople = "people";
    private const string RowsCrews = "crews";
    private const string RowsLocations = "locations";

    /// <summary>The scheduling verbs of a planner, supervisor, administrator or auditor: a holder of scheduling.view alone (the Technician's My day grant) has no board (spec 7.4, K109).</summary>
    private static readonly string[] BoardVerbs =
        [Actions.Create, Actions.Edit, Actions.Approve, Actions.Suspend, Actions.Administer, Actions.Move, Actions.Freeze, Actions.Availability, Actions.Generate, Actions.Export];

    private sealed record Column(string Key, DateOnly Date, DateTime From, DateTime To);

    private sealed record CardRow(WorkOrder Order, Guid? User, Guid? Team, DateTime? LocalStart, DateTime? LocalEnd);

    // ================================================================================================ the board (K103, spec 7.4)

    public async Task<BoardView> BoardAsync(string? view, DateOnly? date, string? rows, Guid? siteId, CancellationToken ct = default)
    {
        if (siteId is not { } site) throw new ValidationException("siteId", "Choose the site.");
        await VisibleSiteAsync(site, ct);
        await EnsureBoardReaderAsync(ct);
        var v = (Clean(view) ?? ViewWeek).ToLowerInvariant();
        if (v is not (ViewDay or ViewWeek or ViewMonth)) throw new ValidationException("view", "Choose day, week or month.");
        var r = (Clean(rows) ?? RowsPeople).ToLowerInvariant();
        if (r is not (RowsPeople or RowsCrews or RowsLocations)) throw new ValidationException("rows", "Choose people, crews or locations.");

        var zone = await PmShared.ZoneAsync(db, site, ct);
        var d = date ?? SiteDateMath.Today(clock, zone);
        var columns = await ColumnsAsync(v, d, site, zone, ct);
        var firstDate = columns[0].Date;
        var lastDate = columns[^1].Date;
        var from = SiteDateMath.StartOfLocalDay(firstDate, zone);
        var to = SiteDateMath.StartOfLocalDay(lastDate.AddDays(1), zone);
        var maxRows = await rules.IntAsync(PlanningRuleKeys.Board, PlanningRuleKeys.MaxRows, ct);
        var unestimatedHours = await rules.IntAsync(PlanningRuleKeys.Capacity, PlanningRuleKeys.UnestimatedCountsAsHours, ct);
        var dropTime = await TextRuleAsync(PlanningRuleKeys.Board, PlanningRuleKeys.DefaultDropLocalTime, ct); // K125: scheduling.board v2
        var spread = await TextRuleAsync(PlanningRuleKeys.Capacity, PlanningRuleKeys.MultiDaySpread, ct) == PlanningRuleKeys.SpreadEvenWorkingDays; // K125: capacity v2

        var gridOrders = await db.Set<WorkOrder>().AsNoTracking()
            .Where(w => w.SiteId == site && w.ScheduledStart >= from && w.ScheduledStart < to && w.Status != WorkOrderStatuses.Cancelled && w.Status != WorkOrderStatuses.Declined)
            .OrderBy(w => w.ScheduledStart).ThenBy(w => w.Number).ToListAsync(ct);
        var trayOrders = await db.Set<WorkOrder>().AsNoTracking()
            .Where(w => w.SiteId == site && w.ScheduledStart == null && (w.Status == WorkOrderStatuses.Approved || w.Status == WorkOrderStatuses.Planned))
            .OrderByDescending(w => w.CreatedAt).Take(maxRows).ToListAsync(ct);
        var all = gridOrders.Concat(trayOrders).ToList();
        var ids = all.Select(w => w.Id).ToList();
        var assignments = (await db.Set<WorkOrderAssignment>().AsNoTracking()
                .Where(a => ids.Contains(a.WorkOrderId) && a.State == WorkOrderAssignmentStates.Active && a.AssigneeInactiveAt == null)
                .OrderBy(a => a.AssignedAt).ThenBy(a => a.Id).ToListAsync(ct))
            .GroupBy(a => a.WorkOrderId).ToDictionary(g => g.Key, g => g.ToList());
        CardRow Row(WorkOrder w)
        {
            var rowsOf = assignments.GetValueOrDefault(w.Id) ?? [];
            return new CardRow(w, rowsOf.Select(a => a.AssigneeUserId).FirstOrDefault(x => x is not null), rowsOf.Select(a => a.AssigneeTeamId).FirstOrDefault(x => x is not null),
                w.ScheduledStart is { } s ? Local(s, zone) : null, w.ScheduledEnd is { } e ? Local(e, zone) : w.ScheduledStart is { } s2 ? Local(s2, zone) : null);
        }

        var grid = gridOrders.Select(Row).ToList();
        var tray = trayOrders.Select(Row).ToList();

        // rows: people who work at the site (work_orders.execute there) and every person assigned on the grid; crews of the site; locations of the cards
        var rowItems = new List<(string Key, string Label, string Kind, Guid Id)>();
        var today = SiteDateMath.Today(clock, zone);
        if (r == RowsPeople)
        {
            var people = new HashSet<Guid>(grid.Where(c => c.User is not null).Select(c => c.User!.Value));
            var users = await db.Set<AppUser>().AsNoTracking().Where(u => u.Status == "active" && u.Id != SystemActor.Id).Select(u => new { u.Id, u.FullName }).ToListAsync(ct);
            foreach (var u in users)
            {
                if (people.Contains(u.Id)) continue;
                if ((await access.ForUserAsync(u.Id, null, ct)).HasForSite(Areas.WorkOrders, Actions.Execute, site)) people.Add(u.Id);
            }

            var names = users.ToDictionary(u => u.Id, u => u.FullName);
            rowItems.AddRange(people.Where(names.ContainsKey).Select(p => (p.ToString(), names[p], "person", p)));
        }
        else if (r == RowsCrews)
        {
            var teams = await db.Set<Team>().AsNoTracking().Where(t => t.Status == "active" && (t.SiteId == null || t.SiteId == site)).Select(t => new { t.Id, t.Name }).ToListAsync(ct);
            rowItems.AddRange(teams.Select(t => (t.Id.ToString(), t.Name, "crew", t.Id)));
        }
        else
        {
            var locIds = all.Select(w => w.LocationId).Append(site).Distinct().ToList();
            var locs = await db.Set<LocationNode>().AsNoTracking().Where(n => locIds.Contains(n.Id)).Select(n => new { n.Id, n.Name }).ToListAsync(ct);
            rowItems.AddRange(locs.Select(n => (n.Id.ToString(), n.Name, "location", n.Id)));
        }

        var ordered = rowItems.OrderBy(x => x.Label, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();
        var capped = ordered.Count > maxRows;
        if (capped) ordered = ordered.Take(maxRows).ToList();

        // capacity: the people of the rows (crew members for crews)
        var members = new Dictionary<Guid, List<Guid>>();
        if (r == RowsCrews)
        {
            var teamIds = ordered.Select(x => x.Id).ToList();
            foreach (var g in (await db.Set<TeamMember>().AsNoTracking().Where(m => teamIds.Contains(m.TeamId) && (m.LeftOn == null || m.LeftOn > today)).ToListAsync(ct)).GroupBy(m => m.TeamId))
            {
                members[g.Key] = g.Select(m => m.UserId).Distinct().ToList();
            }
        }

        var capacityUsers = r == RowsPeople ? ordered.Select(x => x.Id).ToList() : members.Values.SelectMany(x => x).Distinct().ToList();
        var cardUsers = grid.Where(c => c.User is not null).Select(c => c.User!.Value);
        var model = await CapacityModel.LoadAsync(db, site, [.. capacityUsers.Concat(cardUsers).Distinct()], firstDate.AddDays(-1), lastDate.AddDays(1), ct);
        var qualifications = r == RowsPeople ? await QualificationsAsync(ordered.Select(x => x.Id).ToList(), today, ct) : [];

        var shares = grid.ToDictionary(c => c.Order.Id, c => Shares(c, model, spread));
        var boardRows = new List<BoardRow>();
        foreach (var row in ordered)
        {
            IEnumerable<CardRow> mine = r switch
            {
                RowsPeople => grid.Where(c => c.User == row.Id),
                RowsCrews => grid.Where(c => c.Team == row.Id),
                _ => grid.Where(c => c.Order.LocationId == row.Id),
            };
            var list = mine.ToList();
            var cells = new List<BoardCapacity>();
            foreach (var col in columns)
            {
                var (avail, notSet) = r switch
                {
                    RowsPeople => Available(model, [row.Id], col, v),
                    RowsCrews => Available(model, members.GetValueOrDefault(row.Id) ?? [], col, v),
                    _ => (0m, true),
                };
                var (hours, unest) = Scheduled(list, col, v, unestimatedHours, shares);
                cells.Add(new BoardCapacity(col.Key, avail, hours, unest, notSet));
            }

            boardRows.Add(new BoardRow(row.Key, row.Label, row.Kind, cells, qualifications.GetValueOrDefault(row.Id) ?? []));
        }

        var facts = await CardFactsAsync(all, site, zone, ct);
        var readiness = await EvaluateReadinessAsync(all, null, ct); // K121: the one evaluator replaces "not_checked"
        var cards = grid.Select(c => Card(c, r, facts, model, readiness)).ToList();
        var trayCards = tray.Select(c => Card(c, r, facts, model, readiness)).ToList();
        var crafts = r == RowsPeople ? await CraftCapacityAsync(ordered.Select(x => x.Id).ToList(), boardRows, columns, ct) : [];
        return new BoardView(site, zone, v, d, r, [.. columns.Select(c => c.Key)], boardRows, cards, trayCards, maxRows, capped, dropTime, crafts);
    }

    /// <summary>
    /// K126 / K128 (3): capacity by craft over the people rows: each person once, under the primary craft (the qualification marked is_primary;
    /// a person with exactly one craft and no primary counts under it; anyone else under "No primary craft"). Cells sum the person rows' cells.
    /// </summary>
    private async Task<IReadOnlyList<BoardCraftCapacity>> CraftCapacityAsync(List<Guid> people, List<BoardRow> rows, List<Column> columns, CancellationToken ct)
    {
        var primary = await PrimaryCraftsAsync(people, ct);
        var result = new List<BoardCraftCapacity>();
        foreach (var g in people.GroupBy(p => primary.TryGetValue(p, out var c) ? c : (null, NoPrimaryCraft)).OrderBy(g => g.Key.Name == NoPrimaryCraft).ThenBy(g => g.Key.Name, StringComparer.OrdinalIgnoreCase))
        {
            var members = g.Select(p => p.ToString()).ToHashSet(StringComparer.Ordinal);
            var mine = rows.Where(r => members.Contains(r.Key)).ToList();
            var cells = columns.Select((col, i) => new BoardCapacity(col.Key, mine.Sum(r => r.Capacity[i].AvailableHours), mine.Sum(r => r.Capacity[i].ScheduledHours),
                mine.Sum(r => r.Capacity[i].Unestimated), mine.All(r => r.Capacity[i].CapacityNotSet))).ToList();
            result.Add(new BoardCraftCapacity(g.Key.Name, g.Key.Type, mine.Count, cells));
        }

        return result;
    }

    /// <summary>
    /// K125 multi_day_spread even_working_days: a card spanning several local days spreads its estimate evenly over its working days (days the
    /// assigned person works per the capacity model; every day when no pattern is set); a one-day card keeps the whole estimate on its day.
    /// </summary>
    private static Dictionary<DateOnly, decimal> Shares(CardRow c, CapacityModel model, bool spread)
    {
        var result = new Dictionary<DateOnly, decimal>();
        if (c.LocalStart is not { } s || c.Order.EstimatedHours is not { } h) return result;
        var first = DateOnly.FromDateTime(s);
        var lastInstant = c.LocalEnd is { } e && e > s ? e.AddTicks(-1) : s;
        var last = DateOnly.FromDateTime(lastInstant);
        if (!spread || last <= first)
        {
            result[first] = h;
            return result;
        }

        var days = new List<DateOnly>();
        for (var d = first; d <= last; d = d.AddDays(1))
        {
            if (c.User is not { } u) days.Add(d);
            else
            {
                var (available, notSet) = model.Day(u, d);
                if (notSet || available > 0) days.Add(d);
            }
        }

        if (days.Count == 0) days.Add(first);
        var each = Math.Round(h / days.Count, 2);
        foreach (var d in days) result[d] = each;
        result[days[^1]] = h - each * (days.Count - 1); // the rounding remainder on the last day keeps the total exact
        return result;
    }

    private async Task<List<Column>> ColumnsAsync(string view, DateOnly d, Guid site, string zone, CancellationToken ct)
    {
        var result = new List<Column>();
        if (view == ViewDay)
        {
            var start = SiteDateMath.StartOfLocalDay(d, zone);
            var end = SiteDateMath.StartOfLocalDay(d.AddDays(1), zone);
            for (var t = start; t < end; t = t.AddHours(1))
            {
                var local = Local(t, zone);
                result.Add(new Column(local.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture), d, local, Local(t.AddHours(1), zone)));
            }

            return result;
        }

        DateOnly first;
        int count;
        if (view == ViewWeek)
        {
            first = SiteDateMath.StartOfWeek(d, await WeekStartDayAsync(site, ct));
            count = 7;
        }
        else
        {
            first = new DateOnly(d.Year, d.Month, 1);
            count = DateTime.DaysInMonth(d.Year, d.Month);
        }

        for (var k = 0; k < count; k++)
        {
            var day = first.AddDays(k);
            result.Add(new Column(Day(day), day, day.ToDateTime(TimeOnly.MinValue), day.AddDays(1).ToDateTime(TimeOnly.MinValue)));
        }

        return result;
    }

    private static (decimal Available, bool NotSet) Available(CapacityModel model, IReadOnlyList<Guid> people, Column col, string view)
    {
        if (people.Count == 0) return (0m, true);
        decimal sum = 0;
        var anySet = false;
        foreach (var p in people)
        {
            var (a, notSet) = view == ViewDay ? model.Interval(p, col.From, col.To) : model.Day(p, col.Date);
            if (notSet) continue;
            anySet = true;
            sum += a;
        }

        return (sum, !anySet);
    }

    private static (decimal Hours, int Unestimated) Scheduled(IReadOnlyList<CardRow> cards, Column col, string view, int unestimatedHours,
        IReadOnlyDictionary<Guid, Dictionary<DateOnly, decimal>> shares)
    {
        decimal hours = 0;
        var unestimated = 0;
        foreach (var c in cards)
        {
            if (c.LocalStart is not { } s) continue;
            if (view == ViewDay)
            {
                if (s >= col.From && s < col.To && c.Order.EstimatedHours is null) unestimated++;
                if (c.Order.EstimatedHours is null) continue;
                var e = c.LocalEnd is { } le && le > s ? le : s;
                hours += CapacityModel.OverlapHours(s, e, col.From, col.To);
                continue;
            }

            if (c.Order.EstimatedHours is null)
            {
                if (DateOnly.FromDateTime(s) == col.Date) unestimated++;
                continue;
            }

            if (shares.TryGetValue(c.Order.Id, out var share) && share.TryGetValue(col.Date, out var part)) hours += part;
        }

        return (hours + unestimated * unestimatedHours, unestimated);
    }

    private sealed record CardFacts(Dictionary<Guid, string> Priorities, Dictionary<Guid, (DateOnly Max, string Source)> HardMax, HashSet<Guid> FrozenOrders);

    private async Task<CardFacts> CardFactsAsync(IReadOnlyList<WorkOrder> all, Guid site, string zone, CancellationToken ct)
    {
        var prioIds = all.Select(w => w.PriorityId).Distinct().ToList();
        var priorities = await db.Set<ConfigListValue>().AsNoTracking().Where(v => prioIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
        var cycleIds = all.Where(w => w.PmCycleId != null).Select(w => w.PmCycleId!.Value).Distinct().ToList();
        var cycles = await (from c in db.Set<PmCycle>().AsNoTracking()
                            join i in db.Set<PmInstance>().AsNoTracking() on c.InstanceId equals i.Id
                            join p in db.Set<PmSchedule>().AsNoTracking() on c.PmScheduleId equals p.Id
                            where cycleIds.Contains(c.Id)
                            select new { c.Id, Max = c.HardMaxLocalDate ?? i.HardMaxDueLocalDate, p.Number, p.Name }).ToListAsync(ct);
        var hardMax = new Dictionary<Guid, (DateOnly, string)>();
        foreach (var w in all.Where(w => w.PmCycleId != null))
        {
            var c = cycles.FirstOrDefault(x => x.Id == w.PmCycleId);
            if (c?.Max is { } m) hardMax[w.Id] = (m, $"{c.Number} {c.Name}");
        }

        // a card in a Frozen week of the site carries the lock (the word "Frozen" on the screen)
        var frozenOrders = new HashSet<Guid>();
        var startDay = await WeekStartDayAsync(site, ct);
        var frozenWeeks = (await db.Set<ScheduleFreeze>().AsNoTracking().Where(f => f.SiteId == site && f.State == PV.FreezeFrozen).Select(f => f.WeekStart).ToListAsync(ct)).ToHashSet();
        foreach (var w in all.Where(w => w.ScheduledStart != null))
        {
            if (frozenWeeks.Contains(SiteDateMath.StartOfWeek(SiteDateMath.ToSiteLocalDate(w.ScheduledStart!.Value, zone), startDay))) frozenOrders.Add(w.Id);
        }

        return new CardFacts(priorities, hardMax, frozenOrders);
    }

    private static BoardCard Card(CardRow c, string rows, CardFacts facts, CapacityModel model, IReadOnlyDictionary<Guid, ReadinessView> readiness)
    {
        var w = c.Order;
        var key = rows switch
        {
            RowsPeople => c.User?.ToString(),
            RowsCrews => c.Team?.ToString(),
            _ => w.LocationId.ToString(),
        };
        var priority = facts.Priorities.GetValueOrDefault(w.PriorityId);
        var hm = facts.HardMax.TryGetValue(w.Id, out var h) ? h : ((DateOnly, string)?)null;
        var leave = c.User is { } u && c.LocalStart is { } s && model.LeaveOverlapping(u, s, c.LocalEnd is { } e && e > s ? e : s.AddMinutes(1)) is not null;
        var ready = readiness.TryGetValue(w.Id, out var rv) ? rv.Overall : ReadinessValues.NotReady;
        return new BoardCard(w.Id, w.Number, w.Title, priority, priority, w.SafetyFlag, ready, w.BrokeIntoSchedule == true, hm?.Item1, hm?.Item2, w.EstimatedHours is null,
            w.ScheduledStart, w.ScheduledEnd, key, !TerminalStatuses.Contains(w.Status), w.RowVersion, w.Status, w.EstimatedHours, leave, facts.FrozenOrders.Contains(w.Id));
    }

    private async Task<Dictionary<Guid, IReadOnlyList<string>>> QualificationsAsync(List<Guid> users, DateOnly today, CancellationToken ct)
    {
        var rows = await (from q in db.Set<Qualification>().AsNoTracking()
                          join t in db.Set<QualificationType>().AsNoTracking() on q.QualificationTypeId equals t.Id
                          where users.Contains(q.UserId) && q.Status == "valid" && (q.ExpiresOn == null || q.ExpiresOn >= today)
                          select new { q.UserId, t.Name }).ToListAsync(ct);
        return rows.GroupBy(x => x.UserId).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(x => x.Name).Distinct().Order(StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>404 for another organization's site or one outside the caller's scheduling.view sites.</summary>
    private async Task VisibleSiteAsync(Guid site, CancellationToken ct)
    {
        if (!await db.Set<Site>().AsNoTracking().AnyAsync(s => s.Id == site, ct)) throw new NotFoundException("Site");
        if (!InScope(await SitesAsync(Actions.View, ct), site)) throw new NotFoundException("Site");
    }

    private async Task EnsureBoardReaderAsync(CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return;
        var a = await access.ForUserAsync(actor.ActorId, null, ct);
        if (!BoardVerbs.Any(x => a.Grants.ContainsKey($"{Areas.Scheduling}.{x}")))
        {
            throw new ForbiddenException("The schedule board is for planners, supervisors and auditors. Your own work is in My day.");
        }
    }

    /// <summary>The site's week start day: its freeze rule's (per-site setting), else rule data scheduling.board week_start_day.</summary>
    private async Task<DayOfWeek> WeekStartDayAsync(Guid site, CancellationToken ct)
    {
        var own = await db.Set<SiteFreezeRule>().AsNoTracking().Where(x => x.SiteId == site).Select(x => x.WeekStartDay).SingleOrDefaultAsync(ct);
        return Weekday(own ?? await TextRuleAsync(PlanningRuleKeys.Board, PlanningRuleKeys.WeekStartDay, ct));
    }

    private static DayOfWeek Weekday(string name) =>
        Enum.TryParse<DayOfWeek>(name.Trim(), ignoreCase: true, out var d) ? d : throw new InvalidOperationException($"'{name}' is not a weekday.");
}

/// <summary>
/// Capacity of people at one site (spec 4.3, 7.6; K104): the working-hours template in force (a site entry wins over an every-site entry),
/// minus active leave, minus closed site calendar exceptions; a night shift belongs to its start date. No template = capacity not set.
/// Times are site-local wall-clock times (DateTime of kind Unspecified).
/// </summary>
internal sealed class CapacityModel
{
    private sealed record Template(Guid? SiteId, DateOnly From, DateOnly? To, Dictionary<DayOfWeek, List<(TimeOnly Start, TimeOnly End)>> Week);

    internal sealed record LeaveSpan(DateTime Start, DateTime End, string? LeaveType);

    private readonly Guid _site;
    private readonly Dictionary<Guid, List<Template>> _templates;
    private readonly Dictionary<Guid, List<LeaveSpan>> _leaves;
    private readonly List<(DateOnly Date, bool Yearly, TimeOnly? Start, TimeOnly? End)> _closed;

    private CapacityModel(Guid site, Dictionary<Guid, List<Template>> templates, Dictionary<Guid, List<LeaveSpan>> leaves, List<(DateOnly, bool, TimeOnly?, TimeOnly?)> closed)
    {
        _site = site;
        _templates = templates;
        _leaves = leaves;
        _closed = closed;
    }

    internal static async Task<CapacityModel> LoadAsync(AppDbContext db, Guid siteId, IReadOnlyCollection<Guid> users, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var ids = users.ToList();
        var fromLocal = from.ToDateTime(TimeOnly.MinValue);
        var toLocal = to.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var entries = await db.Set<PersonAvailability>().AsNoTracking()
            .Where(a => ids.Contains(a.UserId) && a.State == PV.AvailabilityActive && (a.SiteId == null || a.SiteId == siteId))
            .Where(a => (a.Kind == PV.AvailabilityWorkingHours && a.EffectiveFrom <= to && (a.EffectiveTo == null || a.EffectiveTo >= from))
                        || (a.Kind == PV.AvailabilityLeave && a.StartsLocal < toLocal && a.EndsLocal > fromLocal))
            .ToListAsync(ct);
        var templates = entries.Where(a => a.Kind == PV.AvailabilityWorkingHours).GroupBy(a => a.UserId)
            .ToDictionary(g => g.Key, g => g.Select(a => new Template(a.SiteId, a.EffectiveFrom!.Value, a.EffectiveTo, ParseWeek(a.WeeklyPattern))).ToList());
        var leaves = entries.Where(a => a.Kind == PV.AvailabilityLeave).GroupBy(a => a.UserId)
            .ToDictionary(g => g.Key, g => g.Select(a => new LeaveSpan(a.StartsLocal!.Value, a.EndsLocal!.Value, a.LeaveType)).ToList());
        var closed = await (from e in db.Set<BusinessCalendarException>().AsNoTracking()
                            join cal in db.Set<BusinessCalendar>().AsNoTracking() on e.CalendarId equals cal.Id
                            where cal.SiteId == siteId && e.Kind == "closed" && e.RetiredAt == null && e.SupersededById == null
                            select new { e.ExceptionDate, e.RepeatsYearly, e.StartLocal, e.EndLocal }).ToListAsync(ct);
        return new CapacityModel(siteId, templates, leaves, [.. closed.Select(c => (c.ExceptionDate, c.RepeatsYearly, c.StartLocal, c.EndLocal))]);
    }

    /// <summary>The weekly pattern JSON ({ monday: [{ start, end }], ... }); unreadable periods are ignored (the service validates on write).</summary>
    internal static Dictionary<DayOfWeek, List<(TimeOnly Start, TimeOnly End)>> ParseWeek(string? json)
    {
        var result = new Dictionary<DayOfWeek, List<(TimeOnly, TimeOnly)>>();
        if (string.IsNullOrWhiteSpace(json) || JsonNode.Parse(json) is not JsonObject o) return result;
        foreach (var (key, value) in o)
        {
            if (!Enum.TryParse<DayOfWeek>(key, ignoreCase: true, out var day) || value is not JsonArray periods) continue;
            var list = new List<(TimeOnly, TimeOnly)>();
            foreach (var p in periods.OfType<JsonObject>())
            {
                if (TimeOnly.TryParseExact((string?)p["start"], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var s)
                    && TimeOnly.TryParseExact((string?)p["end"], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var e))
                {
                    list.Add((s, e));
                }
            }

            result[day] = list;
        }

        return result;
    }

    private Template? TemplateOn(Guid user, DateOnly date)
    {
        if (!_templates.TryGetValue(user, out var list)) return null;
        var live = list.Where(t => t.From <= date && (t.To is null || t.To >= date)).ToList();
        return live.FirstOrDefault(t => t.SiteId == _site) ?? live.FirstOrDefault(t => t.SiteId is null);
    }

    /// <summary>The working periods that START on the date (a night shift ends the next day).</summary>
    private List<(DateTime Start, DateTime End)> Periods(Guid user, DateOnly date, out bool notSet)
    {
        var t = TemplateOn(user, date);
        notSet = t is null;
        var result = new List<(DateTime, DateTime)>();
        if (t is null || !t.Week.TryGetValue(date.DayOfWeek, out var periods)) return result;
        foreach (var (s, e) in periods)
        {
            if (s == e) continue;
            var start = date.ToDateTime(s);
            var end = e > s ? date.ToDateTime(e) : date.AddDays(1).ToDateTime(e);
            result.Add((start, end));
        }

        return result;
    }

    private List<(DateTime Start, DateTime End)> Unavailable(Guid user, DateTime from, DateTime to)
    {
        var spans = new List<(DateTime, DateTime)>();
        if (_leaves.TryGetValue(user, out var leaves)) spans.AddRange(leaves.Where(l => l.Start < to && l.End > from).Select(l => (l.Start, l.End)));
        for (var d = DateOnly.FromDateTime(from).AddDays(-1); d.ToDateTime(TimeOnly.MinValue) < to; d = d.AddDays(1))
        {
            foreach (var c in _closed.Where(c => c.Date == d || (c.Yearly && c.Date.Month == d.Month && c.Date.Day == d.Day)))
            {
                spans.Add(c.Start is { } s && c.End is { } e && e > s ? (d.ToDateTime(s), d.ToDateTime(e)) : (d.ToDateTime(TimeOnly.MinValue), d.AddDays(1).ToDateTime(TimeOnly.MinValue)));
            }
        }

        return Merge(spans);
    }

    /// <summary>Available hours of the person on the local date (periods starting that day, less leave and closed hours); NotSet without a template.</summary>
    internal (decimal Available, bool NotSet) Day(Guid user, DateOnly date)
    {
        var periods = Periods(user, date, out var notSet);
        if (notSet) return (0m, true);
        decimal sum = 0;
        foreach (var (s, e) in periods)
        {
            sum += Hours(e - s) - Unavailable(user, s, e).Sum(u => OverlapHours(u.Start, u.End, s, e));
        }

        return (Math.Max(sum, 0m), false);
    }

    /// <summary>Available hours inside a local interval (the day board's hour columns).</summary>
    internal (decimal Available, bool NotSet) Interval(Guid user, DateTime from, DateTime to)
    {
        var date = DateOnly.FromDateTime(from);
        var periods = Periods(user, date.AddDays(-1), out _).Concat(Periods(user, date, out var notSet)).ToList();
        if (notSet) return (0m, true);
        decimal sum = 0;
        foreach (var (s, e) in Merge(periods))
        {
            var cs = s > from ? s : from;
            var ce = e < to ? e : to;
            if (ce <= cs) continue;
            sum += Hours(ce - cs) - Unavailable(user, cs, ce).Sum(u => OverlapHours(u.Start, u.End, cs, ce));
        }

        return (Math.Max(sum, 0m), false);
    }

    internal LeaveSpan? LeaveOverlapping(Guid user, DateTime from, DateTime to) =>
        _leaves.TryGetValue(user, out var list) ? list.FirstOrDefault(l => l.Start < to && l.End > from) : null;

    /// <summary>True when the local interval lies inside the person's working periods (no template = no check).</summary>
    internal bool WithinPattern(Guid user, DateTime from, DateTime to)
    {
        var date = DateOnly.FromDateTime(from);
        var periods = Periods(user, date, out var notSet);
        if (notSet) return true;
        periods.AddRange(Periods(user, date.AddDays(-1), out _));
        return Merge(periods).Any(p => p.Start <= from && to <= p.End);
    }

    internal static decimal OverlapHours(DateTime aStart, DateTime aEnd, DateTime bStart, DateTime bEnd)
    {
        var s = aStart > bStart ? aStart : bStart;
        var e = aEnd < bEnd ? aEnd : bEnd;
        return e > s ? Hours(e - s) : 0m;
    }

    private static decimal Hours(TimeSpan span) => Math.Round((decimal)span.TotalMinutes / 60m, 2);

    private static List<(DateTime Start, DateTime End)> Merge(IEnumerable<(DateTime Start, DateTime End)> spans)
    {
        var result = new List<(DateTime Start, DateTime End)>();
        foreach (var (s, e) in spans.Where(x => x.End > x.Start).OrderBy(x => x.Start))
        {
            if (result.Count > 0 && s <= result[^1].End)
            {
                if (e > result[^1].End) result[^1] = (result[^1].Start, e);
            }
            else
            {
                result.Add((s, e));
            }
        }

        return result;
    }
}
