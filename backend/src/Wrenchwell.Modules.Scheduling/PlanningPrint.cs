using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// Run 4 R6b print CSV (PLN-11; Functional Spec Planning v1 section 7.10; forks K123, K127): the board's query (view, date, siteId) plus the
/// backlog filters (assignee, team, type, priority, source, asset class), only the rows the caller can see. The server writer (CsvText)
/// neutralises = + - @ tab and carriage return with a leading quote; numbers are numbers; every time is written local, with the site zone column
/// and the UTC column. Cost columns only with work_orders.view_costs at the site (and includeCosts). Capped at csv_max_rows (the answer carries
/// the notice), streamed over csv_stream_over_rows. Audited scheduling.export.created with the scope, the filters and the row count.
/// </summary>
public sealed partial class PlanningService
{
    private const string PrintExportEntity = "schedule_print_export";

    public async Task<SchedulePrintFile> PrintCsvAsync(string? view, DateOnly? date, string? rows, Guid? siteId, BacklogQuery filters, bool includeCosts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filters);
        if ((siteId ?? filters.Site) is not { } site) throw new ValidationException("siteId", "Choose the site.");
        if (filters.Site is { } other && other != site) await VisibleSiteAsync(other, ct);
        await VisibleSiteAsync(site, ct);
        await EnsureAtSiteAsync(Actions.Export, site, "You cannot export the schedule of this site.", ct);
        var v = (Clean(view) ?? ViewWeek).ToLowerInvariant();
        if (v is not (ViewDay or ViewWeek or ViewMonth)) throw new ValidationException("view", "Choose day, week or month.");
        var zone = await PmShared.ZoneAsync(db, site, ct);
        var d = date ?? SiteDateMath.Today(clock, zone);
        var columns = await ColumnsAsync(v, d, site, zone, ct);
        var from = SiteDateMath.StartOfLocalDay(columns[0].Date, zone);
        var to = SiteDateMath.StartOfLocalDay(columns[^1].Date.AddDays(1), zone);
        var costs = includeCosts && await CanSeeCostsAsync(site, ct);

        var q = db.Set<WorkOrder>().AsNoTracking()
            .Where(w => w.SiteId == site && w.ScheduledStart >= from && w.ScheduledStart < to && w.Status != WorkOrderStatuses.Cancelled && w.Status != WorkOrderStatuses.Declined);
        if (filters.Type is { } t) q = q.Where(w => w.TypeId == t);
        if (filters.Priority is { } p) q = q.Where(w => w.PriorityId == p);
        if (Clean(filters.Source) is { } source) q = q.Where(w => w.Source == source);
        if (filters.Assignee is { } a)
        {
            q = q.Where(w => db.Set<WorkOrderAssignment>().Any(x => x.WorkOrderId == w.Id && x.State == WorkOrderAssignmentStates.Active && x.AssigneeUserId == a));
        }

        if (filters.Team is { } team)
        {
            q = q.Where(w => db.Set<WorkOrderAssignment>().Any(x => x.WorkOrderId == w.Id && x.State == WorkOrderAssignmentStates.Active && x.AssigneeTeamId == team));
        }

        var orders = await q.OrderBy(w => w.ScheduledStart).ThenBy(w => w.Number).ToListAsync(ct);
        var facts = await OrderFactsAsync(orders, ct);
        if (filters.AssetClass is { } cls) orders = [.. orders.Where(w => facts.AssetClass.TryGetValue(w.Id, out var c) && c == cls)];
        if (filters.Regulated is { } reg) orders = [.. orders.Where(w => (facts.HardMax.TryGetValue(w.Id, out var h) && h.Regulated) == reg)];

        var max = await rules.IntAsync(PlanningRuleKeys.Export, PlanningRuleKeys.CsvMaxRows, ct);
        var total = orders.Count;
        var capped = total > max;
        var kept = orders.Take(max).ToList();
        var readiness = await EvaluateReadinessAsync(kept, null, ct); // Run 7 CO-R7-13 (CSE-R6-50): readiness only for the rows in the file
        List<string> header =
        [
            "work_order_number", "title", "status", "priority", "type", "asset", "location", "assignee", "start_local", "end_local", "site_time_zone", "start_utc", "end_utc",
            "estimated_hours", "readiness",
        ];
        if (costs) header.AddRange(["estimated_cost", "labor_cost", "parts_cost", "total_cost"]);
        var data = kept.Select(w =>
        {
            var who = facts.Assignees.GetValueOrDefault(w.Id);
            List<object?> row =
            [
                w.Number, w.Title, w.Status, facts.Labels.GetValueOrDefault(w.PriorityId), facts.Labels.GetValueOrDefault(w.TypeId),
                facts.FirstAsset.TryGetValue(w.Id, out var fa) ? $"{fa.Tag} {fa.Name}" : null, facts.Locations.GetValueOrDefault(w.LocationId), who.Name,
                w.ScheduledStart is { } s ? Local(s, zone) : null, w.ScheduledEnd is { } e ? Local(e, zone) : null, zone, w.ScheduledStart, w.ScheduledEnd, w.EstimatedHours,
                readiness.TryGetValue(w.Id, out var r) ? r.Overall : null,
            ];
            if (costs) row.AddRange([w.EstimatedCost, w.LaborCost, w.PartsCost, w.TotalCost]);
            return (IReadOnlyList<object?>)row;
        });
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.ExportCreated, PrintExportEntity, Ids.New(), null, new
        {
            filter = new
            {
                site_id = site, view = v, date = d, rows = Clean(rows), assignee_user_id = filters.Assignee, team_id = filters.Team, type_id = filters.Type, priority_id = filters.Priority,
                source = Clean(filters.Source), asset_class_id = filters.AssetClass, regulated = filters.Regulated, include_costs = costs,
            },
            row_count = kept.Count, total_rows = total, capped, max_rows = max, format = "csv", columns = header.Count, subject = "schedule",
        }, null, site), ct);
        log.LogInformation("Schedule export of {Rows} rows (capped {Capped})", kept.Count, capped);
        // Run 6 R3a (CO-R6-6): the truncate-with-header behaviour is kept (F-48, listed for the orchestrator); the event is committed before
        // streaming and every file streams through CsvStreamWriter (csv_stream_over_rows no longer decides: there is one path)
        var notice = capped ? $"Capped at {max} of {total} rows (csv_max_rows); narrow the filters to export the rest." : null;
        return new SchedulePrintFile(await ExportPlan.StreamAsync(db, $"schedule-{clock.UtcNow:yyyyMMdd-HHmmss}.csv", header, CsvStream.FromList(data), ct, notice, rules), kept.Count, total, capped, max);
    }

    private async Task<bool> CanSeeCostsAsync(Guid site, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return true;
        return (await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.WorkOrders, Actions.ViewCosts, site);
    }
}
