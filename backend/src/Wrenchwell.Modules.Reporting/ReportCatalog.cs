using System.Globalization;
using System.Text.Json.Nodes;
using Wrenchwell.Data;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;
using DS = Wrenchwell.Modules.Reporting.ReportDatasets;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// The standard report catalog (RPT-01; spec section 13; contract 2; orchestrator R3 ruling: the catalog equals the spec section-13 table).
/// Every code is a typed <see cref="ReportDefinition"/> over a dataset of the allow-list with a fixed spec (columns, filters, sort, group by),
/// run through the one composer (<see cref="ReportBuilder"/>): the site scope inside the query through ReportAccess, cost columns ABSENT
/// without work_orders.view_costs at every site in scope, purchasing prices only with purchasing.order or approve (K250), keys never cost.
/// The catalog lists only the reports whose source the caller holds at a site (absent, never greyed); a source that is not built is listed
/// "Not set up" with its reason and never runs to a zero. A run is live; RW-KP-01 reads snapshots (as of their computed time). Catalog
/// access is reports.view plus the dataset's source verb (spec 8.4); exports need reports.export plus the source area's export verb at every
/// site of the export scope.
/// </summary>
public sealed class ReportCatalog(AppDbContext db, ReportBuilder builder, ReportAccess gate, BudgetService budgets, KpiStore store, IClock clock)
{
    public const string BudgetReport = "RW-CO-03";
    private const string DefinitionBase = "/reports/catalog/";

    private static readonly ReportSource WoView = new(Areas.WorkOrders, Actions.View);
    private static readonly ReportSource BudgetAdmin = new(Areas.Reports, Actions.Administer);
    private static readonly ReportSource WoCost = new(Areas.WorkOrders, Actions.ViewCosts, NeedsCost: true);

    private static readonly IReadOnlyDictionary<string, string> FamilyTitles = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["work"] = "Work", ["pm"] = "Preventive maintenance", ["assets"] = "Assets", ["parts"] = "Parts", ["purchasing"] = "Purchasing", ["cost"] = "Cost",
        ["compliance"] = "Compliance", ["data_quality"] = "Data quality", ["kpi"] = "KPIs",
    };

    /// <summary>A catalog entry: the definition and its fixed spec (null for a report that is not built or is built in code).</summary>
    private sealed record Entry(ReportDefinition Def, ReportSpec? Spec, string? DateColumn);

    private static ReportFilterSpec F(string column, string op, JsonNode? value = null) => new(column, op, value);

    private static JsonArray List(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode?)v)]);

    private static ReportSortSpec Asc(string column) => new(column, "asc");

    private static ReportSortSpec Desc(string column) => new(column, "desc");

    private static ReportAggregateSpec A(string fn, string column) => new(column, fn);

    private static Entry E(string code, string title, string family, string description, string dataset, string? kpi, string[] columns, ReportFilterSpec[]? filters = null,
        ReportSortSpec[]? sort = null, string? groupBy = null, ReportAggregateSpec[]? aggregates = null, string? dateColumn = null)
    {
        var ds = DS.Find(dataset) ?? throw new InvalidOperationException("Unknown dataset " + dataset);
        var spec = new ReportSpec(dataset, columns, filters ?? [], sort ?? [], groupBy, aggregates ?? []);
        var shown = (groupBy is null ? columns : groupBy.Split(',')).Select(c => ds.Find(c) ?? throw new InvalidOperationException($"{code}: unknown column {c}"))
            .Select(c => new ReportColumn(c.Code, c.Label, c.OutputType, c.Cost, c.Price))
            .Concat((aggregates ?? []).Select(a => new ReportColumn(a.Fn + "_" + a.Column, a.Fn + " " + a.Column, Col.Number,
                a.Fn is "sum" or "avg" && ds.Find(a.Column) is { Cost: true }, a.Fn is "sum" or "avg" && ds.Find(a.Column) is { Price: true })))
            .ToList();
        var sortText = string.Join(", ", (sort ?? []).Select(s => s.Column + " " + s.Dir));
        var def = new ReportDefinition(code, title, family, shown, ds.Source, sortText.Length == 0 ? "row order" : sortText, AllSites: ds.AllSites, OrgWide: ds.OrgWide)
        {
            Description = description, Dataset = dataset, KpiCode = kpi, ExportVerb = Actions.Export,
        };
        return new Entry(def, spec, dateColumn);
    }

    private static Entry NotBuilt(string code, string title, string family, string description, ReportSource source, string reason, string module) =>
        new(new ReportDefinition(code, title, family, [], source, "none", Available: false, Reason: reason, Module: module)
        {
            Description = description, ExportVerb = Actions.Export,
        }, null, null);

    private static readonly IReadOnlyList<Entry> Entries =
    [
        E("RW-WO-01", "Open work orders by status and age", "work",
            "Every open work order (pending approval to on hold) at your sites with its status, priority, due date and age in days, oldest first. The backlog KPI counts the same open statuses.",
            DS.WorkOrders, KpiCodes.BacklogOpen, ["number", "title", "site", "asset", "status", "priority", "due_date", "age_days"],
            [F("status", "in", List(DS.OpenStatuses))], [Desc("age_days")], dateColumn: "due_date"),
        E("RW-WO-02", "Overdue work orders", "work",
            "Open work orders whose due date plus the overdue grace days of the wo.overdue_count definition in force is before the site's today, earliest due first.",
            DS.WorkOrders, KpiCodes.OverdueCount, ["number", "site", "asset", "due_date", "days_overdue", "assigned_to"], [F("overdue", "is_true")], [Asc("due_date")],
            dateColumn: "due_date"),
        E("RW-WO-03", "Completed work orders and cycle time", "work",
            "Completed and closed work orders with type, priority, when they were requested and closed and the hours from creation to close (a listing; the cycle-time KPI card holds the definition).",
            DS.WorkOrders, "wo.cycle_time", ["number", "type", "priority", "requested_at", "last_closed_at", "cycle_hours"],
            [F("status", "in", List(["completed", "closed"]))], [Desc("last_closed_at")], dateColumn: "last_closed_at"),
        E("RW-WO-04", "Work requests: intake and declines", "work",
            "Work requests at your sites with category, status, when they were submitted, the hours to approval and the decline reason, newest first.",
            DS.WorkRequests, "wo.request_volume", ["number", "site", "category", "status", "submitted_at", "hours_to_approve", "declined_reason"], sort: [Desc("submitted_at")],
            dateColumn: "submitted_at"),
        E("RW-PM-01", "PM compliance by site and asset class", "pm",
            "PM cycles by site and asset class with due and completed dates, outcome and days late. The compliance percentage is the pm.compliance KPI under the definition in force.",
            DS.PmCycles, KpiCodes.PmCompliance, ["site", "asset_class", "due_local_date", "completed_local_date", "outcome", "late_days"], sort: [Asc("site"), Asc("due_local_date")],
            dateColumn: "due_local_date"),
        E("RW-PM-02", "PM cycles late or missed", "pm",
            "PM cycles completed late or missed, with the schedule, asset, due date, outcome, days late and cancel cause, latest first.",
            DS.PmCycles, KpiCodes.PmCompliance, ["schedule", "asset", "due_local_date", "outcome", "late_days", "cancel_cause"], [F("late_or_missed", "is_true")],
            [Desc("late_days")], dateColumn: "due_local_date"),
        E("RW-PM-03", "Planned versus reactive work", "pm",
            "Completed and closed work orders per site: planned (planned work that did not break into the schedule) and reactive (all others) counts, and the planned share of the listed orders.",
            DS.WorkOrders, "wo.planned_pct", ["site"], [F("status", "in", List(["completed", "closed"]))], groupBy: "site",
            aggregates: [A("count", "number"), A("count_true", "planned"), A("count_false", "planned"), A("pct_true", "planned")], dateColumn: "last_closed_at"),
        E("RW-AS-01", "Downtime by asset", "assets",
            "Out-of-service intervals by asset with start, end, hours (an open interval counts to now) and source; the downtime cost column needs the cost right. " +
            "Each interval is costed under the cost.downtime definition version in force on the day it started (shown per row): its flat rate, or the asset rate then " +
            "the class rates; an open, planned or imported interval has no cost, and so has one with no rate in force, one under a flat rate source with no rate set " +
            "(not set up), and one starting on a day with no cost.downtime version in force (no costing version either). A cost.downtime KPI period that spans a version change uses the version in force at the period end, so the two can differ for that period.",
            DS.Downtime, "asset.downtime_hours", ["asset", "site", "started_at", "ended_at", "hours", "source", "downtime_cost", "cost_definition_version"], sort: [Desc("hours")], dateColumn: "started_at"),
        E("RW-AS-02", "Bad actors (top assets)", "assets",
            "Assets ranked by out-of-service hours with the number of intervals; the downtime cost sum needs the cost right. " +
            "Each interval is costed under the cost.downtime definition version in force on the day it started (shown per row in RW-AS-01; a day with no version in force gives no cost); a cost.downtime KPI " +
            "period that spans a version change uses the version in force at the period end, so the two can differ for that period.",
            DS.Downtime, KpiCodes.BadActors, ["asset"], groupBy: "asset", aggregates: [A("sum", "hours"), A("count", "started_at"), A("sum", "downtime_cost")],
            sort: [Desc("sum_hours")], dateColumn: "started_at"),
        E("RW-AS-03", "Failures by mode and cause, MTTR and MTBF", "assets",
            "Work orders with a recorded failure mode, counted by mode and cause. MTTR and MTBF are the asset.mttr_hours and asset.mtbf_hours KPI cards (their definitions apply).",
            DS.WorkOrders, "asset.mttr_hours", ["failure_mode", "failure_cause"], [F("failure_mode", "present")], [Desc("count_number")], "failure_mode,failure_cause",
            [A("count", "number")], "failure_occurred_at"),
        E("RW-PT-01", "Stock on hand and value", "parts",
            "Stock on hand by part, storeroom and bin; value = on hand x the valuation unit cost (the average unit cost under the average method and for a FIFO part with no open cost layer; otherwise under FIFO the priced open layers' value per open unit, an unpriced layer counting with no value; on hand beyond the open layers is valued at that same unit cost; a part with no cost has no value and is counted as unpriced), with the costing method shown; the cost and value columns need work_orders.view_costs at every site in scope.",
            DS.Stock, "inv.stock_value", ["part", "storeroom", "bin", "on_hand", "average_unit_cost", "valuation_unit_cost", "costing_method", "stock_value"], sort: [Asc("part")]), // Run 16 R1 (spec 4.8): + valuation cost, method
        E("RW-PT-02", "Parts below reorder point", "parts",
            "Parts whose on-hand quantity in a bin is below the storeroom's minimum (reorder point).",
            DS.Stock, "inv.stockout_count", ["part", "site", "on_hand", "reorder_point"], [F("below_reorder", "is_true")], [Asc("part")]),
        E("RW-PT-03", "Slow movers and turns", "parts",
            "Stock by days since the last issue, slowest first; the value column needs the cost right. Turns are the inv.turns KPI card.",
            DS.Stock, "inv.slow_movers", ["part", "last_issue_date", "days_since_issue", "stock_value"], sort: [Desc("days_since_issue")]),
        E("RW-PT-04", "Stock movements", "parts",
            "The stock ledger: every receipt, issue, return, scrap, adjustment, transfer and count line, newest first; the unit cost column needs the cost right.",
            DS.StockMovements, "inv.fill_rate", ["occurred_at", "kind", "part", "bin", "quantity_base", "work_order", "reason", "unit_cost"], sort: [Desc("occurred_at")],
            dateColumn: "occurred_at"),
        E("RW-PU-01", "Open purchase orders and backorders", "purchasing",
            "Purchase orders not yet received, closed or cancelled, with vendor, state, expected date and open lines; the total needs purchasing.order or purchasing.approve.",
            DS.PurchaseOrders, "po.cycle_time", ["po_number", "vendor", "state", "expected_date", "open_lines", "total_usd"],
            [F("state", "in", List(["draft", "approved", "sent", "partially_received"]))], [Asc("expected_date")], dateColumn: "expected_date"),
        E("RW-PU-02", "Vendor lead-time performance", "purchasing",
            "Received purchase orders by vendor: orders, the share received by the expected date and the average days from sent to first receipt.",
            DS.PurchaseOrders, "vendor.lead_time_performance", ["vendor"], [F("first_received_at", "present")], [Asc("pct_true_on_time")], "vendor",
            [A("count", "po_number"), A("pct_true", "on_time"), A("avg", "lead_time_days")], "first_received_at"),
        E("RW-PU-03", "Held receipts and price variance", "purchasing",
            "Receipt lines with their state (held, accepted, returned) and over-receipt flag; the price variance needs purchasing.order or purchasing.approve.",
            DS.Receipts, null, ["receipt_number", "po_number", "received_at", "state", "over_receipt", "price_variance_pct"], sort: [Asc("state"), Desc("received_at")],
            dateColumn: "received_at"),
        E("RW-CO-01", "Cost by order and type", "cost",
            "Frozen labor, parts, other and total cost per closed order. A parts figure from before the cutover is not available (pre_cutover), never zero.",
            DS.WorkOrderCosts, "cost.by_type", ["order_number", "site", "asset", "labor_cost", "parts_cost", "other_cost", "total_cost", "parts_cost_status"],
            sort: [Desc("closed_at")], dateColumn: "closed_at"),
        E("RW-CO-02", "Total cost per asset", "cost",
            "Frozen total cost summed per asset (the order's first asset line), with the order count and the orders whose parts figure is from before the cutover.",
            DS.WorkOrderCosts, "cost.per_asset", ["asset", "asset_class", "site"], groupBy: "asset,asset_class,site",
            aggregates: [A("sum", "total_cost"), A("count", "order_number"), A("count_true", "pre_cutover")], sort: [Desc("sum_total_cost")], dateColumn: "closed_at"),
        new(new ReportDefinition(BudgetReport, "Budget versus actual", "cost",
            [new("site", "Site", Col.Text), new("category", "Category", Col.Text), new("month", "Month", Col.Date), new("budget", "Budget (USD)", Col.Number, Cost: true),
             new("actual", "Actual cost (USD)", Col.Number, Cost: true), new("variance", "Variance (USD)", Col.Number, Cost: true),
             new("variance_pct", "Variance (%)", Col.Number, Cost: true)],
            BudgetAdmin, "site, category")
        {
            Description = "Budget against frozen actual cost for the current month per site and category (the RPT-27 budget figures; reports.administer and the cost right).",
            Dataset = DS.WorkOrderCosts, KpiCode = "cost.budget_vs_actual", ExportVerb = Actions.Export,
        }, null, null),
        E("RW-CM-01", "Regulated inspections due and overdue", "compliance",
            "Regulated inspections (of a schedule marked regulated) due or scheduled with the asset, site, due date and days overdue (site-local dates), earliest due first. A record-keeping aid, not a compliance claim.",
            DS.Inspections, "cmp.inspections_overdue", ["inspection", "asset", "site", "due_date", "days_overdue"], [F("state", "in", List(["due", "scheduled"])), F("regulated", "is_true")],
            [Asc("due_date")], dateColumn: "due_date"),
        E("RW-CM-02", "Calibration due and overdue", "compliance",
            "Measuring instruments with the last approved calibration and next due date, never-calibrated first, then by next due.",
            DS.Calibration, "cmp.calibration_overdue", ["instrument", "site", "last_calibrated_on", "next_due", "days_overdue", "never_calibrated"],
            sort: [Desc("never_calibrated"), Asc("next_due")]),
        E("RW-CM-03", "Clock breaches", "compliance",
            "Work-order clocks that breached, with the clock type, due date, breach time and deadline status, latest breach first.",
            DS.ClockBreaches, "cmp.clock_breaches", ["order_number", "site", "rule_type", "due_local_date", "breached_at", "deadline_status"], sort: [Desc("breached_at")],
            dateColumn: "breached_at"),
        E("RW-CM-04", "Certificate and qualification expiries", "compliance",
            "Qualifications expiring within the qualification window or expired, by person, earliest expiry first (names only; needs qualifications.view at every site).",
            DS.Qualifications, "cmp.certificates_expiring", ["person", "qualification", "site", "expires_on", "days_to_expiry", "status"],
            [F("status", "in", List(["expiring", "expired"]))], [Asc("expires_on")], dateColumn: "expires_on"),
        E("RW-CM-05", "Out-of-service log with return-to-service", "compliance",
            "Out-of-service intervals with the return to service and who signed it off, latest first.",
            DS.Downtime, "asset.out_of_service_hours", ["asset", "site", "started_at", "ended_at", "hours", "return_signed_off_by", "return_signed_off_at"],
            sort: [Desc("started_at")], dateColumn: "started_at"),
        NotBuilt("RW-CM-06", "Permit log", "compliance", "The permit log of the Safety pack.", WoView,
            "permits belong to the Safety pack, which is not built; work-order permits are in the compliance report Work-order permit expiry.", "Safety pack (Module K/F1)"),
        E("RW-CM-07", "Records on legal hold", "compliance",
            "Legal holds with the record type, record reference, when and by whom placed and the scope (organization-wide; needs records.view at every site).",
            DS.LegalHolds, null, ["record_type", "record", "placed_at", "placed_by", "reason_code"], sort: [Desc("placed_at")], dateColumn: "placed_at"),
        E("RW-DQ-01", "Open data-quality items", "data_quality",
            "Open data-quality items by kind and site with the record, when opened and the age in days, oldest first, each with its fix link.",
            DS.DataQuality, "dq.open_by_kind", ["kind", "site", "record", "opened_at", "age_days", "fix_link"], [F("status", "eq", "open")], [Desc("age_days")]),
        NotBuilt("RW-DQ-02", "Closed orders with placeholder or incomplete notes", "data_quality",
            "Closed orders whose closeout notes are a placeholder or required fields are missing.", WoView,
            "the closeout required-field guardrail (WOM-46) is not built, so placeholder and missing-field facts are not recorded; dq.required_fields_pct reads Not set up too.",
            "Work orders (WOM-46)"),
        E("RW-KP-01", "KPI values and history", "kpi",
            "Stored KPI snapshots (current values only, never superseded ones) for the KPIs and sites you may see, newest period first; cost KPI figures read restricted without the cost right.",
            DS.KpiSnapshots, null, ["kpi_code", "version_no", "site", "period_kind", "period_start", "value", "reason_code", "computed_at"], sort: [Desc("period_start")],
            dateColumn: "period_start"),
        // Run 12 R6 (SAF-64 AC3, Safety pack report; a pack report code, not one of the spec section-13 RW- codes): who opened which safety data
        // sheet, when (site time, zone named), from which work order and surface; from / to filter the site-local date of the read
        E("rw_sds_access", "Safety data sheet access", "compliance",
            "Every safety data sheet read at your sites (from a work order's safety panel, a part or an area list): who, when in the site's time, the chemical, the sheet revision and the work order.",
            DS.SdsAccess, null, ["reader", "opened_at", "time_zone", "part", "revision_label", "work_order", "work_order_id", "surface", "site"], sort: [Desc("opened_at")],
            dateColumn: "opened_on"),
    ];

    /// <summary>The catalog definitions (structural test: their RW- codes equal the spec section-13 table).</summary>
    public static readonly IReadOnlyList<ReportDefinition> All = [.. Entries.Select(e => e.Def)];

    private static readonly Dictionary<string, Entry> ByCode = Entries.ToDictionary(e => e.Def.Code, StringComparer.Ordinal);

    // ------------------------------------------------------------------------------------------------ the catalog

    /// <summary>GET /reports/catalog: families with the reports the caller may open (absent, never greyed), each with its export flag.</summary>
    public async Task<ReportCatalogView> ListAsync(CancellationToken ct)
    {
        await gate.EnsureCatalogAsync(ct); // K315 (A11)
        var items = new List<ReportCatalogItem>();
        foreach (var e in Entries)
        {
            if (!await VisibleAsync(e, ct)) continue;
            var d = e.Def;
            var canExport = d.Available && await ExportableAsync(e, ct);
            items.Add(new ReportCatalogItem(d.Code, d.Title, d.Family, d.Description ?? d.Title, d.Dataset, d.Available, d.Available ? null : "Not set up: " + d.Reason, d.SourceArea,
                d.SourceVerb, d.ExportVerb, canExport, d.KpiCode, d.KpiCode is { } k ? "/reports/kpi/" + k + "/trend" : DefinitionBase + d.Code, d.Dataset != DS.KpiSnapshots,
                DefinitionBase + d.Code, d.KpiCode is { } kl ? "/reports/kpi/" + kl + "/trend" : null));
        }

        var families = items.GroupBy(i => i.Family).Select(g => new ReportCatalogFamily(g.Key, FamilyTitles.GetValueOrDefault(g.Key, g.Key), [.. g])).ToList();
        return new ReportCatalogView(families, items.Count);
    }

    private async Task<bool> VisibleAsync(Entry e, CancellationToken ct)
    {
        if (e.Def.Code == BudgetReport) return await BudgetVisibleAsync(ct);
        if (e.Spec is null)
        {
            try
            {
                await gate.ScopeAsync(e.Def.Source, null, ct);
                return true;
            }
            catch (DomainException)
            {
                return false;
            }
        }

        return await builder.UsableAsync(DS.Find(e.Spec.Dataset)!, null, ct);
    }

    private async Task<bool> ExportableAsync(Entry e, CancellationToken ct)
    {
        var ds = DS.Find(e.Def.Dataset);
        if (ds is null) return false;
        if (e.Def.Code == BudgetReport)
        {
            try
            {
                await gate.ScopeAsync([BudgetAdmin, WoCost, .. ReportBuilder.ExportSources(ds)], null, ct);
                return true;
            }
            catch (DomainException)
            {
                return false;
            }
        }

        return await builder.UsableAsync(ds, ReportBuilder.ExportSources(ds), ct);
    }

    private async Task<bool> BudgetVisibleAsync(CancellationToken ct)
    {
        try
        {
            var s = await gate.ScopeAsync([BudgetAdmin, WoCost], null, ct);
            return s.CostAllowed;
        }
        catch (DomainException)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------------------------------------ run and export

    /// <summary>The fixed filters of a report plus the caller's query filters: every non-reserved query parameter is a column of the dataset (eq; a comma list is "in").</summary>
    public static IReadOnlyList<ReportFilterSpec> QueryFilters(IEnumerable<KeyValuePair<string, string>> query, string? dateColumn)
    {
        var list = new List<ReportFilterSpec>();
        foreach (var (key, value) in query)
        {
            if (key is "siteId" or "page" or "pageSize" or "sort" or "print") continue;
            var text = value;
            if (key is "from" or "to")
            {
                if (dateColumn is null) continue;
                list.Add(new ReportFilterSpec(dateColumn, key == "from" ? "after_or_on" : "before_or_on", text));
                continue;
            }

            var parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            list.Add(parts.Length > 1 ? new ReportFilterSpec(key, "in", List(parts)) : new ReportFilterSpec(key, parts.Length == 1 && parts[0] is "true" or "false" ? "is_" + parts[0] : "eq", text));
        }

        return list;
    }

    private static IReadOnlyList<ReportFilterSpec> Dated(IReadOnlyList<ReportFilterSpec> filters, string? dateColumn)
    {
        // from / to are inclusive site-local dates of the report's date column
        var from = filters.FirstOrDefault(f => f.Op == "after_or_on");
        var to = filters.FirstOrDefault(f => f.Op == "before_or_on");
        var rest = filters.Where(f => f.Op is not ("after_or_on" or "before_or_on")).ToList();
        if (dateColumn is null || (from is null && to is null)) return rest;
        var lo = from?.Value?.GetValue<string>() ?? "0001-01-01";
        var hi = to?.Value?.GetValue<string>() ?? "9999-12-31";
        rest.Add(new ReportFilterSpec(dateColumn, "between", new JsonArray(lo, hi)));
        return rest;
    }

    private static Entry Find(string code) => ByCode.TryGetValue(code, out var e) ? e : throw new NotFoundException("Report");

    private static CodedException NotSetUp(ReportDefinition d) =>
        new(422, ReportingErrors.ReportNotAvailable, "Not set up: " + d.Reason,
            new Dictionary<string, object?> { ["available"] = false, ["reason"] = "Not set up: " + d.Reason, ["module"] = d.Module });

    /// <summary>GET /reports/catalog/{code}/run: live rows of the caller's scope (404 unknown code or out-of-site filter; 422 "Not set up").</summary>
    public async Task<ReportRunResult> RunAsync(string code, Guid? siteId, IEnumerable<KeyValuePair<string, string>> query, int page, int pageSize, CancellationToken ct,
        bool print = false)
    {
        await gate.EnsureCatalogAsync(ct); // K315 (A11)
        var e = Find(code);
        if (e.Def.Code == BudgetReport) return await BudgetRunAsync(e.Def, siteId, print ? 1 : page, print ? int.MaxValue : pageSize, ct);
        if (e.Spec is null)
        {
            await gate.ScopeAsync(e.Def.Source, null, ct);
            throw NotSetUp(e.Def);
        }

        var compiled = await builder.CompileAsync(e.Spec, SpecMode.Catalog, siteId, Dated(QueryFilters(query, e.DateColumn), e.DateColumn), null, ct);
        return await builder.RunAsync(compiled, e.Def.Code, e.Def.Title, page, pageSize, e.Def.Dataset != DS.KpiSnapshots, ct, print);
    }

    /// <summary>GET /reports/catalog/{code}/export: the streamed CSV (reports.export and the source export verb at every site of the export scope).</summary>
    public async Task<CsvStream> ExportAsync(string code, Guid? siteId, IEnumerable<KeyValuePair<string, string>> query, CancellationToken ct)
    {
        await gate.EnsureCatalogAsync(ct); // K315 (A11)
        var e = Find(code);
        var ds = DS.Find(e.Def.Dataset);
        if (e.Def.Code == BudgetReport) return await BudgetExportAsync(e.Def, siteId, ds!, ct);
        if (e.Spec is null || ds is null)
        {
            await gate.ScopeAsync(e.Def.Source, null, ct);
            throw NotSetUp(e.Def);
        }

        var compiled = await builder.CompileAsync(e.Spec, SpecMode.Catalog, siteId, Dated(QueryFilters(query, e.DateColumn), e.DateColumn), ReportBuilder.ExportSources(ds), ct);
        return await builder.ExportAsync(compiled, e.Def.Code, e.Def.Code.ToLowerInvariant() + "-" + clock.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture), ct);
    }

    /// <summary>True for the catalog report whose export is computed in memory and keeps the refusal above queue_rows (budget versus actual).</summary>
    public static bool StreamsOnly(string code) => ByCode.TryGetValue(code, out var e) && e.Def.Code == BudgetReport;

    /// <summary>
    /// Run 7 ONB-R7-8: a catalog report compiled for an export with the caller's (or, in the queued job, the requester's) access, exactly as
    /// <see cref="ExportAsync"/> does. Budget versus actual is never queued (422 report_not_available on this path; its export streams).
    /// </summary>
    public async Task<ReportExportSource> CompileExportAsync(string code, Guid? siteId, IEnumerable<KeyValuePair<string, string>> query, CancellationToken ct)
    {
        await gate.EnsureCatalogAsync(ct); // K315 (A11)
        var e = Find(code);
        var ds = DS.Find(e.Def.Dataset);
        if (e.Def.Code == BudgetReport)
            throw new CodedException(422, ReportingErrors.ReportNotAvailable, "Budget versus actual is exported directly from the report; it is never queued.");
        if (e.Spec is null || ds is null)
        {
            await gate.ScopeAsync(e.Def.Source, null, ct);
            throw NotSetUp(e.Def);
        }

        var compiled = await builder.CompileAsync(e.Spec, SpecMode.Catalog, siteId, Dated(QueryFilters(query, e.DateColumn), e.DateColumn), ReportBuilder.ExportSources(ds), ct);
        return new ReportExportSource(e.Def.Code, e.Def.Code.ToLowerInvariant() + "-" + clock.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture), e.Def.Title, compiled);
    }

    // ------------------------------------------------------------------------------------------------ RW-CO-03 (budget versus actual: the RPT-27 figures)

    private async Task<(List<JsonObject> Rows, DatasetScope Scope)> BudgetRowsAsync(Guid? siteId, IReadOnlyList<ReportSource>? extra, CancellationToken ct)
    {
        var scope = await gate.ScopeAsync([BudgetAdmin, WoCost, .. extra ?? []], null, ct);
        if (!scope.CostAllowed) throw new CodedException(403, ReportingErrors.ReportSourceForbidden, "Budget versus actual is cost data; it needs work_orders.view_costs at your sites.");
        var sites = await store.SitesAsync(ct);
        if (siteId is { } only && (!sites.ContainsKey(only) || !scope.Covers(only))) throw new NotFoundException("Site");
        var month = await store.OrgTodayAsync(ct);
        var rows = new List<JsonObject>();
        foreach (var site in sites.Values.Where(s => scope.Covers(s.Id) && (siteId is null || s.Id == siteId)))
        {
            var view = await budgets.VsActualAsync(site.Id, month, null, ct);
            rows.AddRange(view.Rows.Select(r => new JsonObject
            {
                ["site"] = site.Name, ["category"] = r.Label, ["month"] = view.PeriodStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["budget"] = r.BudgetUsd,
                ["actual"] = r.ActualUsd, ["variance"] = r.VarianceUsd, ["variance_pct"] = r.VariancePct,
            }));
        }

        return (rows, scope);
    }

    private async Task<ReportRunResult> BudgetRunAsync(ReportDefinition d, Guid? siteId, int page, int pageSize, CancellationToken ct)
    {
        var (rows, _) = await BudgetRowsAsync(siteId, null, ct);
        var p = Math.Max(1, page);
        var size = pageSize < 1 ? 50 : pageSize == int.MaxValue ? Math.Max(1, rows.Count) : Math.Min(pageSize, 200);
        return new ReportRunResult(d.Code, d.Title, true, true, siteId, d.Columns, [.. rows.Skip((p - 1) * size).Take(size)], rows.Count, false, p, size, rows.Count, null,
            rows.Count == 0 ? "No budget lines for this month at your sites" : null);
    }

    private async Task<CsvStream> BudgetExportAsync(ReportDefinition d, Guid? siteId, ReportDataset ds, CancellationToken ct)
    {
        var (rows, scope) = await BudgetRowsAsync(siteId, ReportBuilder.ExportSources(ds), ct);
        await builder.EnsureCapAsync(rows.Count, ct, siteChosen: siteId is not null);
        await builder.AuditExportAsync(d.Code, ds.Code, new JsonObject { ["siteId"] = siteId?.ToString() }, rows.Count, scope, true, false, ct);
        var cells = rows.Select(r => (IReadOnlyList<object?>)[.. d.Columns.Select(c => r[c.Key] is JsonValue v ? (v.TryGetValue<decimal>(out var n) ? n : (object?)v.ToString()) : null)]).ToList();
        return await ExportPlan.StreamAsync(db, d.Code.ToLowerInvariant() + ".csv", [.. d.Columns.Select(c => c.Label)], CsvStream.FromList(cells), ct, rules: new RuleLookup(db, clock));
    }
}
