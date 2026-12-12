using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using A = Wrenchwell.Modules.Work.Contracts.WorkOrderAssignmentStates;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The work order list (Run 3 R7a: WOM-37 AC1, AC4; WOM-02 AC4; WOM-40 leftovers; Functional Spec Work Orders v1 section 7.9; F122):
/// free-text search over number, alias, title, description, asset tag, name and short code, location and requester names; filters;
/// server sort with nulls last; one custom field filter at a time; custom field columns. Site scope is always applied (work_orders.view
/// sites; a named site outside them gives no rows, never an error). The export (F124) reads exactly this query.
/// </summary>
public sealed partial class WorkOrderService
{
    public async Task<WorkOrderPage> ListAsync(WorkOrderQuery q, CancellationToken ct = default)
    {
        var (rows, sort, columns) = await QueryAsync(q, Actions.View, ct);
        var total = await rows.CountAsync(ct);
        var size = WorkOrderListQueries.PageSize(q.PageSize);
        var page = Math.Max(q.Page ?? 1, 1);
        var list = await Sorted(rows, sort).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new WorkOrderPage(await ItemsAsync(list, columns, ct), total, page, size);
    }


    /// <summary>
    /// Run 6 R3a (CO-R6-6): the list export's plan. The count-only query of exactly this list at the sites where the caller holds
    /// <paramref name="action"/>, then the items in list order. Run 7 CO-R7-2: the list is read as ONE ordered statement with LIMIT max_rows
    /// (ExportPlan.OneStatement, materialised and bounded by the cap checked before the first byte; review fix round 1, 6), and the lookups run per
    /// 500-row slice while the response streams.
    /// </summary>
    internal async Task<(int Count, IReadOnlyList<Guid> Columns, IAsyncEnumerable<WorkOrderListItem> Items)> ExportAsync(WorkOrderQuery q, string action, int maxRows,
        CancellationToken ct)
    {
        var (rows, sort, columns) = await QueryAsync(q, action, ct);
        var count = await rows.CountAsync(ct);
        return (count, columns, Batches(Sorted(rows, sort), columns, maxRows, ct));
    }

    /// <summary>Run 7 CO-R7-2 (R4-2): the list read as ONE ordered statement with LIMIT (ExportPlan.OneStatement), the lookups per slice.</summary>
    private async IAsyncEnumerable<WorkOrderListItem> Batches(IQueryable<WorkOrder> sorted, IReadOnlyList<Guid> columns, int maxRows,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var batch in ExportPlan.OneStatement(sorted, maxRows, ct))
        {
            foreach (var item in await ItemsAsync([.. batch], columns, ct)) yield return item;
        }
    }

    /// <summary>The filtered rows, the sort and the custom field columns of a list query; field errors (422) before any read.</summary>
    private async Task<(IQueryable<WorkOrder> Rows, WorkOrderListSort Sort, IReadOnlyList<Guid> Columns)> QueryAsync(WorkOrderQuery q, string action, CancellationToken ct)
    {
        var sort = WorkOrderListQueries.ParseSort(q.Sort, q.Dir);
        var (dueFrom, dueTo) = WorkOrderListQueries.ParseRange("due", q.DueFrom, q.DueTo);
        var (createdFrom, createdTo) = WorkOrderListQueries.ParseRange("created", q.CreatedFrom, q.CreatedTo);
        var custom = WorkOrderListQueries.ParseCustom(q.CustomFieldId, q.CustomValue, q.CustomMin, q.CustomMax, q.CustomFrom, q.CustomTo);
        var columns = ParseColumns(q.Columns);
        string? view = null;
        if (!string.IsNullOrWhiteSpace(q.View))
        {
            // R6a F100: the "Awaiting verification" view; any other name is a field error
            if (q.View.Trim() != WorkOrderListViews.AwaitingVerification) throw new ValidationException("view", "Choose a known view.");
            view = WorkOrderListViews.AwaitingVerification;
        }

        CustomFieldDefinition? field = null;
        if (custom is not null)
        {
            field = await db.Set<CustomFieldDefinition>().AsNoTracking().SingleOrDefaultAsync(d => d.Id == custom.FieldId && d.AppliesTo == WorkOrderCustomFields.RecordType, ct);
            if (field is null) throw new ValidationException("customFieldId", "Choose a custom field of work orders.");
        }

        var known = columns.Count == 0 ? [] : await db.Set<CustomFieldDefinition>().AsNoTracking()
            .Where(d => columns.Contains(d.Id) && d.AppliesTo == WorkOrderCustomFields.RecordType).Select(d => d.Id).ToListAsync(ct);
        columns = [.. columns.Where(known.Contains)]; // an unknown or other-organization column is dropped silently (it is display only)

        var sites = await access.SitesAsync(Areas.WorkOrders, action, ct);
        var rows = db.Set<WorkOrder>().AsNoTracking();
        if (sites is not null) rows = rows.Where(w => sites.Contains(w.SiteId));
        var statuses = WorkOrderListQueries.Statuses(q.Status);
        if (statuses.Length > 0) rows = rows.Where(w => statuses.Contains(w.Status));
        if (q.SiteId is { } site) rows = rows.Where(w => w.SiteId == site);
        if (q.Unassigned == true) rows = UnassignedOnly(rows); // R3b spec 6.2: the unassigned queue
        if (view == WorkOrderListViews.AwaitingVerification)
        {
            rows = rows.Where(w => w.Status == S.Completed
                                   && db.Set<WorkOrderCloseout>().Any(c => c.WorkOrderId == w.Id && c.State == CloseoutValues.StateAwaitingVerification));
        }

        if (q.TypeId is { } type) rows = rows.Where(w => w.TypeId == type);
        if (q.PriorityId is { } priority) rows = rows.Where(w => w.PriorityId == priority);
        if (q.LocationId is { } loc) rows = rows.Where(w => db.Set<LocationClosure>().Any(c => c.AncestorId == loc && c.DescendantId == w.LocationId));
        if (q.AssetId is { } asset) rows = rows.Where(w => db.Set<WorkOrderAsset>().Any(l => l.WorkOrderId == w.Id && l.AssetId == asset && l.RemovedAt == null));
        if (q.AssigneeId is { } assignee)
        {
            rows = rows.Where(w => db.Set<WorkOrderAssignment>().Any(a => a.WorkOrderId == w.Id && a.State == A.Active && a.AssigneeUserId == assignee));
        }

        if (q.TeamId is { } team) rows = rows.Where(w => db.Set<WorkOrderAssignment>().Any(a => a.WorkOrderId == w.Id && a.State == A.Active && a.AssigneeTeamId == team));
        if (q.Safety is { } safety) rows = rows.Where(w => w.SafetyFlag == safety);
        if (q.Planned is { } planned) rows = rows.Where(w => w.PlannedWork == planned);
        if (q.Generated is { } generated) rows = rows.Where(w => w.Generated == generated);
        if (q.Imported is { } imported) rows = rows.Where(w => w.Imported == imported);
        if (q.ProjectId is { } project) rows = rows.Where(w => w.ProjectId == project); // Gate 4 cheap gap (site scope above still applies)
        if (dueFrom is { } df) rows = rows.Where(w => w.DueDate >= df);
        if (dueTo is { } dt) rows = rows.Where(w => w.DueDate <= dt);
        if (createdFrom is { } cf)
        {
            var from = new DateTimeOffset(cf.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            rows = rows.Where(w => w.CreatedAt >= from);
        }

        if (createdTo is { } cto)
        {
            var before = new DateTimeOffset(cto.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            rows = rows.Where(w => w.CreatedAt < before);
        }

        if (custom is not null) rows = CustomFiltered(rows, field!, custom);
        if (!string.IsNullOrWhiteSpace(q.Q))
        {
            // F122 / spec 7.9 / WOM-02 AC4: number, alias, title, description, an asset's tag, name or short code, the location, the requester
            var term = $"%{EscapeLike(q.Q.Trim())}%";
            rows = rows.Where(w => EF.Functions.ILike(w.Number, term, "\\") || EF.Functions.ILike(w.Title, term, "\\")
                                   || (w.ProvisionalAlias != null && EF.Functions.ILike(w.ProvisionalAlias, term, "\\"))
                                   || (w.Description != null && EF.Functions.ILike(w.Description, term, "\\"))
                                   || db.Set<WorkOrderAsset>().Any(l => l.WorkOrderId == w.Id && l.RemovedAt == null
                                                                      && db.Set<Asset>().Any(a => a.Id == l.AssetId
                                                                          && (EF.Functions.ILike(a.Tag, term, "\\") || EF.Functions.ILike(a.Name, term, "\\") || EF.Functions.ILike(a.ShortCode, term, "\\"))))
                                   || db.Set<LocationNode>().Any(n => n.Id == w.LocationId && EF.Functions.ILike(n.Name, term, "\\"))
                                   || (w.RequesterUserId != null && db.Set<AppUser>().Any(u => u.Id == w.RequesterUserId && EF.Functions.ILike(u.FullName, term, "\\"))));
        }

        return (rows, sort, columns);
    }

    /// <summary>One custom field condition (WOM-40): text contains (case-insensitive), choice and boolean equal, number and date ranges inclusive.</summary>
    private IQueryable<WorkOrder> CustomFiltered(IQueryable<WorkOrder> rows, CustomFieldDefinition field, CustomFieldFilter f)
    {
        var values = db.Set<CustomFieldValue>().Where(v => v.RecordType == WorkOrderCustomFields.RecordType && v.DefinitionId == field.Id);
        switch (WorkOrderListQueries.FilterKind(field.DataKind))
        {
            case "contains":
                if (f.Value is null) throw new ValidationException("customValue", "Enter the text to look for.");
                var like = $"%{EscapeLike(f.Value)}%";
                values = values.Where(v => v.ValueText != null && EF.Functions.ILike(v.ValueText, like, "\\"));
                break;
            case "equals" when field.DataKind == "boolean":
                if (!bool.TryParse(f.Value, out var flag)) throw new ValidationException("customValue", "Choose true or false.");
                values = values.Where(v => v.ValueBool == flag);
                break;
            case "equals":
                if (f.Value is null) throw new ValidationException("customValue", "Choose the value to look for.");
                values = values.Where(v => v.ValueText == f.Value);
                break;
            case "range" when field.DataKind == "number":
                if (f.Min is null && f.Max is null)
                {
                    if (f.Value is null || !decimal.TryParse(f.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact))
                    {
                        throw new ValidationException("customMin", "Enter a minimum or a maximum.");
                    }

                    values = values.Where(v => v.ValueNumber == exact);
                }

                if (f.Min is { } min) values = values.Where(v => v.ValueNumber >= min);
                if (f.Max is { } max) values = values.Where(v => v.ValueNumber <= max);
                break;
            default:
                var from = f.From;
                var to = f.To;
                if (from is null && to is null)
                {
                    if (f.Value is null || !DateOnly.TryParseExact(f.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                    {
                        throw new ValidationException("customFrom", "Enter a start or an end date.");
                    }

                    from = to = day;
                }

                if (from is { } a) values = values.Where(v => v.ValueDate >= a);
                if (to is { } b) values = values.Where(v => v.ValueDate <= b);
                break;
        }

        return rows.Where(w => values.Any(v => v.RecordId == w.Id));
    }

    /// <summary>F122 sort keys; nulls last in both directions; the id breaks ties so paging is stable.</summary>
    private IQueryable<WorkOrder> Sorted(IQueryable<WorkOrder> rows, WorkOrderListSort sort)
    {
        var d = sort.Descending;
        switch (sort.Key)
        {
            case "number":
                return d ? rows.OrderByDescending(w => w.Number).ThenByDescending(w => w.Id) : rows.OrderBy(w => w.Number).ThenBy(w => w.Id);
            case "priority":
                var ranks = db.Set<WorkOrderPrioritySetting>();
                // rank 1 is the most urgent; an unranked priority (0 or no setting) sorts last
                var ranked = rows.Select(w => new { W = w, Rank = ranks.Where(p => p.PriorityValueId == w.PriorityId && p.Rank > 0).Select(p => (int?)p.Rank).FirstOrDefault() });
                var byRank = d ? ranked.OrderBy(x => x.Rank == null).ThenByDescending(x => x.Rank) : ranked.OrderBy(x => x.Rank == null).ThenBy(x => x.Rank);
                return byRank.ThenByDescending(x => x.W.CreatedAt).ThenBy(x => x.W.Id).Select(x => x.W);
            case "due":
                var byDue = d ? rows.OrderBy(w => w.DueDate == null).ThenByDescending(w => w.DueDate) : rows.OrderBy(w => w.DueDate == null).ThenBy(w => w.DueDate);
                return byDue.ThenByDescending(w => w.CreatedAt).ThenBy(w => w.Id);
            case "updated":
                return d ? rows.OrderByDescending(w => w.UpdatedAt).ThenByDescending(w => w.Id) : rows.OrderBy(w => w.UpdatedAt).ThenBy(w => w.Id);
            default:
                return d ? rows.OrderByDescending(w => w.CreatedAt).ThenByDescending(w => w.Id) : rows.OrderBy(w => w.CreatedAt).ThenBy(w => w.Id);
        }
    }

    private static List<Guid> ParseColumns(string? csv)
    {
        var result = new List<Guid>();
        if (string.IsNullOrWhiteSpace(csv)) return result;
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // the saved view's built-in column keys (number, title, ...) are the screen's; only definition ids are server columns
            if (Guid.TryParse(part, out var id) && !result.Contains(id)) result.Add(id);
        }

        return result;
    }

    private async Task<IReadOnlyList<WorkOrderListItem>> ItemsAsync(List<WorkOrder> list, IReadOnlyList<Guid> columns, CancellationToken ct)
    {
        if (list.Count == 0) return [];
        var ids = list.Select(w => w.Id).ToList();
        var labels = await LabelsAsync(list.Select(w => w.PriorityId).Concat(list.Select(w => w.TypeId)), ct);
        var placeIds = list.Select(w => w.SiteId).Concat(list.Select(w => w.LocationId)).Distinct().ToList();
        var places = await db.Set<LocationNode>().AsNoTracking().Where(n => placeIds.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        var firstAssets = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                                 join a in db.Set<Asset>() on l.AssetId equals a.Id
                                 where ids.Contains(l.WorkOrderId) && l.RemovedAt == null
                                 select new { l.WorkOrderId, l.Sequence, a.Name }).ToListAsync(ct);
        var priorityIds = list.Select(w => w.PriorityId).Distinct().ToList();
        var ranks = await db.Set<WorkOrderPrioritySetting>().AsNoTracking().Where(p => priorityIds.Contains(p.PriorityValueId))
            .ToDictionaryAsync(p => p.PriorityValueId, p => (int)p.Rank, ct);
        var statusLabels = await StatusLabelsAsync(ct);
        var costSites = new Dictionary<Guid, bool>();
        foreach (var s in list.Select(w => w.SiteId).Distinct()) costSites[s] = await access.HasForSiteAsync(Areas.WorkOrders, Actions.ViewCosts, s, ct);
        var custom = columns.Count == 0 ? null : await customFields.ColumnsAsync(ids, columns, ct);
        return [.. list.Select(w => new WorkOrderListItem(w.Id, w.Number, w.Title, w.Status, statusLabels.GetValueOrDefault(w.Status, w.Status), w.PriorityId,
            labels.GetValueOrDefault(w.PriorityId, string.Empty), w.SiteId, places.GetValueOrDefault(w.SiteId, string.Empty),
            firstAssets.Where(f => f.WorkOrderId == w.Id).OrderBy(f => f.Sequence).Select(f => f.Name).FirstOrDefault(), w.DueDate, w.SafetyFlag, w.CreatedAt,
            w.TypeId, labels.GetValueOrDefault(w.TypeId, string.Empty), places.GetValueOrDefault(w.LocationId, string.Empty), w.PlannedWork, w.Generated, w.Imported,
            w.ProvisionalAlias, w.BrokeIntoSchedule, w.UpdatedAt, ranks.GetValueOrDefault(w.PriorityId),
            costSites[w.SiteId] ? w.EstimatedCost : null,
            custom is null ? null : columns.ToDictionary(c => c.ToString(), c => custom.GetValueOrDefault(w.Id)?.GetValueOrDefault(c))))];
    }
}
