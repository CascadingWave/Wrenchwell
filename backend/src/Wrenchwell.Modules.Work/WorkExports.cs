using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The list exports (Run 3 R7a F124; WOM-38 AC2-AC4, WOM-40 custom columns, WRQ-12 AC4; Functional Spec Work Orders v1 section 7.10;
/// Requests spec 13). Both write through the one shared cell code of <see cref="CsvText"/> (formula neutralisation, UTF-8 with BOM, RFC
/// 4180), read exactly the list's query (same filters and sort) and are limited to the sites where the caller holds the export
/// permission. Work order cost columns appear only for holders of work_orders.view_costs (and carry a value only at sites where they
/// hold it). Each export writes one audit event with the filter summary, the row count and the columns - never the rows.
/// Run 6 R3a (CO-R6-6, K313; <see cref="ExportPlan"/>): an unknown or other-organization site is 404 (K314 amended); a same-organization site outside
/// the caller's sites still gives no rows (Run 3 WOM38_AC3); the count-only query and
/// the cap (rule exports max_rows) come before the first byte; the event is committed before streaming; the rows stream in list order in
/// bounded batches through CsvStreamWriter.
/// </summary>
public sealed class WorkExports(AppDbContext db, WorkOrderService orders, RequestService requests, WorkOrderCustomFields customFields, WorkAccess access,
    IAuditWriter audit, IClock clock, RuleLookup rules, ILogger<WorkExports> log)
{
    private const string ListEntity = "work_order_list";
    private const string RequestListEntity = "request_list";

    public async Task<CsvStream> WorkOrdersAsync(WorkOrderQuery q, CancellationToken ct = default)
    {
        await ExportPlan.EnsureSiteExistsAsync(db, q.SiteId, ct); // K314 (amended): unknown or other-organization site = 404
        var max = await ExportPlan.MaxRowsAsync(rules, ExportPlan.ExportsRuleSet, ct);
        var (count, columns, items) = await orders.ExportAsync(q, Actions.Export, max, ct);
        await ExportPlan.EnsureCapAsync(rules, ExportPlan.ExportsRuleSet, count, ct);
        var labels = columns.Count == 0 ? new Dictionary<Guid, string>() : await customFields.LabelsAsync(columns, ct);
        var costSites = await access.SitesAsync(Areas.WorkOrders, Actions.ViewCosts, ct);
        var costs = costSites is null || costSites.Count > 0;
        var header = new List<string> { "Number", "Title", "Status", "Priority", "Type", "Site", "Location", "Asset", "Due", "Safety flag", "Planned work", "Imported", "Created" };
        header.AddRange(columns.Select(c => labels.GetValueOrDefault(c, c.ToString())));
        if (costs) header.Add("Estimated cost (USD)");
        var summary = WorkOrderListQueries.Summary(q.AsPairs());
        await audit.WriteAsync(new AuditEntry(WorkOrderEvents.Exported, ListEntity, Guid.Empty, null,
            new { filter = summary, row_count = count, custom_columns = columns, cost_columns = costs }, "Work order list exported to CSV"), ct);
        log.LogInformation("Work order list exported: {Rows} rows", count);
        return await ExportPlan.StreamAsync(db, $"work-orders-{clock.UtcNow:yyyyMMdd}.csv", header, Rows(items, i =>
        {
            var cells = new List<object?>
            {
                i.Number, i.Title, i.StatusLabel, i.PriorityLabel, i.TypeLabel, i.SiteName, i.LocationName, i.AssetName, i.DueDate, i.SafetyFlag, i.PlannedWork, i.Imported,
                i.CreatedAt,
            };
            cells.AddRange(columns.Select(c => i.CustomValues?.GetValueOrDefault(c.ToString())));
            if (costs) cells.Add(i.EstimatedCost);
            return cells;
        }, ct), ct, rules: rules);
    }

    /// <summary>
    /// GET /requests/export.csv (WRQ-12 AC4): the request list of the same query (tab, filters, search), every page, limited to the sites
    /// where the caller holds requests.export; formula-neutral like every export.
    /// </summary>
    public async Task<CsvStream> RequestsAsync(RequestQuery q, CancellationToken ct = default)
    {
        await ExportPlan.EnsureSiteExistsAsync(db, q.SiteId, ct); // K314 (amended)
        var exportSites = await access.SitesAsync(Areas.Requests, Actions.Export, ct);
        var max = await ExportPlan.MaxRowsAsync(rules, ExportPlan.ExportsRuleSet, ct);
        var (count, items) = await requests.ExportAsync(q, exportSites, max, ct);
        await ExportPlan.EnsureCapAsync(rules, ExportPlan.ExportsRuleSet, count, ct);
        var header = new[] { "Reference", "Status", "Submitted", "Site", "Location", "Asset", "Category", "Safety concern", "Source", "Suggested urgency", "Requester", "Team", "Description" };
        var summary = WorkOrderListQueries.Summary(new Dictionary<string, string?>
        {
            ["status"] = q.Status, ["siteId"] = q.SiteId?.ToString(), ["tab"] = q.Tab, ["locationId"] = q.LocationId?.ToString(), ["categoryId"] = q.CategoryId?.ToString(),
            ["safety"] = q.Safety?.ToString(), ["source"] = q.Source, ["myTeams"] = q.MyTeams?.ToString(), ["q"] = q.Q, ["mine"] = q.Mine?.ToString(),
        });
        await audit.WriteAsync(new AuditEntry(RequestEvents.Exported, RequestListEntity, Guid.Empty, null,
            new { filter = summary, row_count = count }, "Request list exported to CSV"), ct);
        log.LogInformation("Request list exported: {Rows} rows", count);
        return await ExportPlan.StreamAsync(db, $"requests-{clock.UtcNow:yyyyMMdd}.csv", header, Rows(items, i => new List<object?>
        {
            i.ReferenceCode, i.StatusLabel, i.SubmittedAt, i.SiteName, i.LocationLabel, i.AssetName, i.CategoryName, i.SafetyFlag, i.Source, i.SuggestedUrgency,
            i.RequesterName, i.RoutedTeamName, i.Description,
        }, ct), ct, rules: rules);
    }

    private static async IAsyncEnumerable<IReadOnlyList<object?>> Rows<T>(IAsyncEnumerable<T> items, Func<T, IReadOnlyList<object?>> map,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var i in items.WithCancellation(ct)) yield return map(i);
    }
}
