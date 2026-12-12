using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>One export of the catalog (P 3.7): the route, its permission and the rule set and key that cap it (null = a single record, no cap).</summary>
public sealed record ExportDefinition(string Code, string Title, string Scope, string Route, string Area, string Verb, IReadOnlyList<string> AlsoRequires, string? LimitSet,
    string? LimitKey, bool CostColumns, string? Note = null);

/// <summary>
/// The import and export catalog (PLT-31; r3_contract.md section 6): GET /reports/imports-exports lists EVERY installed import template
/// (the framework's IImportTemplate registry intersected with platform.import_template) and EVERY CSV export of the product, each with its
/// permission, whether the CALLER may run it (allowed; the entry is listed either way so the page explains what a person may not do) and
/// the limit rule (rule set and key) with the value in force. The PM schedule import has its own path (Run 4) and is listed as a seam. Run 7
/// ONB-R7-1: the users import (pending invitations only) is one of the templates. Read only, never audited; the caller's own organization only (rule data and permissions are tenant-scoped).
/// </summary>
public sealed class ImportExportCatalog(ReportAccess gate, IEnumerable<IImportTemplate> templates, AppDbContext db, RuleLookup rules, IClock clock)
{
    public const string ImportLimitSet = "platform.operations_defaults";
    public const string ImportLimitKey = "limit.import_rows";
    private const string ExportsSet = "exports";
    private const string MaxRows = "max_rows";

    private static readonly string[] None = [];

    /// <summary>Every CSV export of the product (routes as mapped in Wrenchwell.Api; caps per K313).</summary>
    public static readonly IReadOnlyList<ExportDefinition> Exports =
    [
        new("work_orders", "Work orders", "list", "/work-orders/export.csv", Areas.WorkOrders, Actions.Export, None, ExportsSet, MaxRows, true),
        new("requests", "Requests", "list", "/requests/export.csv", Areas.Requests, Actions.Export, None, ExportsSet, MaxRows, false),
        new("inventory.parts", "Parts", "list", "/inventory/parts/export.csv", Areas.Inventory, Actions.Export, None, "inventory.export", MaxRows, true),
        new("inventory.stock", "Stock levels", "list", "/inventory/stock/export.csv", Areas.Inventory, Actions.Export, None, "inventory.export", MaxRows, true),
        new("inventory.ledger", "Stock ledger", "list", "/inventory/ledger/export.csv", Areas.Inventory, Actions.Export, None, "inventory.export", MaxRows, true),
        new("inventory.counts", "Count sheets", "list", "/inventory/counts/export.csv", Areas.Inventory, Actions.Export, None, "inventory.export", MaxRows, false),
        new("inventory.calibration", "Instrument calibration", "list", "/inventory/calibration/export.csv", Areas.Inventory, Actions.Export, None, "inventory.export", MaxRows, false),
        new("inventory.negative_overrides", "Negative-stock overrides", "list", "/inventory/reports/negative-overrides.csv", Areas.Inventory, Actions.Export, None, ExportsSet,
            MaxRows, false),
        new("purchasing.vendors", "Vendors", "list", "/purchasing/vendors/export.csv", Areas.Purchasing, Actions.Export, None, "purchasing.export", MaxRows, false),
        new("purchasing.orders", "Purchase orders", "list", "/purchasing/orders/export.csv", Areas.Purchasing, Actions.Export, None, "purchasing.export", MaxRows, true),
        new("purchasing.requisitions", "Requisitions", "list", "/purchasing/requisitions/export.csv", Areas.Purchasing, Actions.Export, None, "purchasing.export", MaxRows, true),
        new("purchasing.receipts", "Receipts", "list", "/purchasing/receipts/export.csv", Areas.Purchasing, Actions.Export, None, "purchasing.export", MaxRows, true),
        new("purchasing.order_csv", "One purchase order", "record", "/purchasing/orders/{id}/csv", Areas.Purchasing, Actions.View, None, null, null, true),
        new("scheduling.inspections", "Inspections", "list", "/scheduling/inspections/export", Areas.Scheduling, Actions.Export, None, ExportsSet, MaxRows, false),
        new("scheduling.pm", "PM schedules", "list", "/scheduling/pm/export", Areas.Scheduling, Actions.Export, None, ExportsSet, MaxRows, false),
        new("scheduling.freeze_breakins", "Schedule freeze break-ins", "list", "/scheduling/freeze/breakins.csv", Areas.Scheduling, Actions.Export, None, ExportsSet, MaxRows, false),
        new("scheduling.planning_print", "Planning board (print CSV)", "list", "/scheduling/print.csv", Areas.Scheduling, Actions.Export, None, "scheduling.export", "csv_max_rows",
            true, "Keeps its truncate-with-header behaviour (F-48)."),
        // Run 7 ONB-R7-6 (RB-12): the onboarding records export in their import template's columns, with no cost or price column (K369)
        new("assets", "Assets", "list", "/assets/export.csv", Areas.Assets, Actions.Export, None, ExportsSet, MaxRows, false),
        new("locations", "Locations", "list", "/locations/export.csv", Areas.Locations, Actions.Export, None, ExportsSet, MaxRows, false),
        new("asset_classes", "Asset classes", "list", "/asset-classes/export.csv", Areas.AssetClasses, Actions.Export, None, ExportsSet, MaxRows, false),
        new("automation.runs", "Automation run log", "list", "/automation/runs/export.csv", Areas.Automation, Actions.View, None, ExportsSet, MaxRows, false),
        new("audit.security", "Security audit", "tenant", "/records/audit/security/export", Areas.Audit, Actions.Export, None, null, null, false),
        new("reporting.report", "Catalog report", "list", "/reports/catalog/{code}/export", Areas.Reports, Actions.Export, ["the report's source export verb at every site in scope"],
            "reporting.export", MaxRows, true),
        new("reporting.saved_report", "Saved report", "list", "/reports/saved/{id}/export", Areas.Reports, Actions.Export, ["the dataset's source export verb at every site in scope"],
            "reporting.export", MaxRows, true),
    ];

    public async Task<ImportExportCatalogView> ReadAsync(CancellationToken ct)
    {
        var installed = await db.Set<ImportTemplate>().AsNoTracking().Select(t => new { t.TargetKind, t.Version }).ToListAsync(ct);
        var mayImport = await gate.HasAsync(Areas.Imports, Actions.Create, ct);
        var importLimit = await LimitAsync(ImportLimitSet, ImportLimitKey, ct);
        var imports = new List<ImportExportEntryView>();
        foreach (var t in templates.Where(t => installed.Any(i => i.TargetKind == t.TargetKind && i.Version == t.Version)).OrderBy(t => t.ImportOrder)
                     .ThenBy(t => t.TargetKind, StringComparer.Ordinal))
        {
            var also = new List<string> { $"{Areas.Imports}.{Actions.Create}" };
            var allowed = mayImport && await gate.HasAsync(t.Permission.Area, t.Permission.Action, ct);
            if (t.TargetKind == Run6ReportingValues.ImportReportBudgets)
            {
                also.Add($"{Areas.WorkOrders}.{Actions.ViewCosts}");
                allowed = allowed && await gate.HasAsync(Areas.WorkOrders, Actions.ViewCosts, ct);
            }
            else if (t.TargetKind == Run6ReportingValues.ImportKpiTargets)
            {
                also.Add("the KPI's source verb at the site");
            }

            string? rule = $"{ImportLimitSet} {ImportLimitKey}";
            var limit = importLimit;
            if (t is IImportRowLimit own)
            {
                var max = await own.MaxRowsAsync(ct);
                limit = limit is { } l ? Math.Min(l, max) : max;
                rule += " and the template's own max_rows";
            }

            imports.Add(new ImportExportEntryView(t.TargetKind, Title(t.TargetKind), "import", t.Permission.Area, t.Permission.Action, $"{t.Permission.Area}.{t.Permission.Action}", also,
                allowed, rule, limit, "list", $"/imports/templates/{t.TargetKind}/csv", "csv", t.Columns.Any(c => c.Name.EndsWith("_usd", StringComparison.Ordinal) || c.Name.Contains("cost", StringComparison.Ordinal)),
                false, null));
        }

        // the PM schedule import keeps its own path (Run 4 K61, K63): listed as a seam, not run through the import wizard
        imports.Add(new ImportExportEntryView("pm_schedules", "PM schedules", "import", Areas.Scheduling, Actions.Create, $"{Areas.Scheduling}.{Actions.Create}", None,
            await gate.HasAsync(Areas.Scheduling, Actions.Create, ct), null, null, "list", "/scheduling/pm/import/preview", "csv", false, true,
            "Own import path on the PM schedules page (preview, then commit)."));

        var exports = new List<ImportExportEntryView>();
        foreach (var e in Exports)
        {
            var allowed = await gate.HasAsync(e.Area, e.Verb, ct);
            exports.Add(new ImportExportEntryView(e.Code, e.Title, "export", e.Area, e.Verb, $"{e.Area}.{e.Verb}", e.AlsoRequires, allowed,
                e.LimitSet is null ? null : $"{e.LimitSet} {e.LimitKey}", e.LimitSet is null ? null : await LimitAsync(e.LimitSet, e.LimitKey!, ct), e.Scope, e.Route, "csv",
                e.CostColumns, false, e.Note ?? (e.CostColumns ? "Cost columns only with the cost permission." : null)));
        }

        return new ImportExportCatalogView(imports, exports, clock.UtcNow);
    }

    private async Task<int?> LimitAsync(string set, string key, CancellationToken ct) =>
        await rules.TryGetAsync(set, key, null, ct) is { Number: { } n } ? (int)n : null;

    private static string Title(string kind) => kind switch
    {
        "asset_classes" => "Asset classes",
        "locations" => "Locations",
        "assets" => "Assets",
        "asset_hierarchy" => "Asset hierarchy",
        "meters" => "Meters",
        "meter_readings" => "Meter readings",
        "work_orders" => "Work order history",
        "parts" => "Parts",
        "vendors" => "Vendors",
        "stock_levels" => "Stock levels",
        Run6ReportingValues.ImportKpiTargets => "KPI targets",
        Run6ReportingValues.ImportReportBudgets => "Maintenance budgets",
        _ => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(kind.Replace('_', ' ')),
    };
}

/// <summary>Shared cell parsing of the reporting import templates.</summary>
internal static class ReportingImportCells
{
    public static string? Text(IReadOnlyDictionary<string, string?> values, string column) =>
        values.TryGetValue(column, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : null;

    public static DateOnly? Date(string? text) =>
        text is not null && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    public static decimal? Number(string? text) =>
        text is not null && decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>The site of a site code (location node short code, ignoring case); null when unknown.</summary>
    public static async Task<Guid?> SiteAsync(AppDbContext db, string code, CancellationToken ct)
    {
        var key = code.ToLowerInvariant();
        return await (from s in db.Set<Site>().AsNoTracking()
                      join n in db.Set<LocationNode>().AsNoTracking() on s.Id equals n.Id
                      where n.ShortCode != null && n.ShortCode.ToLower() == key
                      select (Guid?)s.Id).FirstOrDefaultAsync(ct);
    }

    public static ImportRowOutcome Fail(string? key, string? column, string text) => ImportRowOutcome.Fail(key, new ImportMessage(column, text));
}

/// <summary>
/// The kpi_targets import template v1 (PLT-31, RPT-14; contract 6): one KPI target per row through <see cref="KpiTargetService.SetAsync"/>
/// (the same rules as the form: reports.edit plus the KPI's source verb at the site, view_costs for a cost KPI, never a past date, a KPI with
/// direction none takes no target, a later target closes the previous open one). Permission imports.create plus reports.edit (checked by the
/// framework before any row is read). Each committed row audits reporting.kpi.target_set with the batch and row as its source. A target is
/// never removed, so a batch cannot be undone (set a new target instead).
/// </summary>
public sealed class KpiTargetImportTemplate(AppDbContext db, KpiTargetService targets) : IImportTemplate
{
    public string TargetKind => Run6ReportingValues.ImportKpiTargets;

    public int Version => 1;

    public int ImportOrder => 95;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("kpi_code", true, "The KPI code (as in the KPI library).", "pm.compliance"),
        new("site_code", false, "The site's short code; empty = an organization-wide target (needs the KPI's source permission at every site).", "MAIN"),
        new("value", true, "The target value (zero or more, in the KPI's unit).", "90"),
        new("effective_from", true, "The first day the target applies (yyyy-mm-dd; today or later, the site's calendar).", "2027-01-01"),
        new("note", false, "A note (up to 300 characters).", null),
    ];

    public (string Area, string Action) Permission => (Areas.Reports, Actions.Edit);

    public async Task<ImportRowOutcome> ApplyRowAsync(ImportRowContext context, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        var code = ReportingImportCells.Text(values, "kpi_code");
        var siteCode = ReportingImportCells.Text(values, "site_code");
        var key = code is null ? null : siteCode is null ? code : $"{code}@{siteCode}";
        var errors = new List<ImportMessage>();
        if (code is null) errors.Add(new("kpi_code", "The KPI code is required."));
        var valueText = ReportingImportCells.Text(values, "value");
        var value = ReportingImportCells.Number(valueText);
        if (value is null) errors.Add(new("value", valueText is null ? "The target value is required." : $"'{valueText}' is not a number."));
        var fromText = ReportingImportCells.Text(values, "effective_from");
        var from = ReportingImportCells.Date(fromText);
        if (from is null) errors.Add(new("effective_from", fromText is null ? "The effective date is required." : $"'{fromText}' is not a date (use yyyy-mm-dd)."));
        if (errors.Count > 0) return ImportRowOutcome.Fail(key, [.. errors]);
        Guid? site = null;
        if (siteCode is not null)
        {
            site = await ReportingImportCells.SiteAsync(db, siteCode, ct);
            if (site is null) return ReportingImportCells.Fail(key, "site_code", $"No site {siteCode} (site_not_found).");
        }

        try
        {
            var t = await targets.SetAsync(new KpiTargetBody(code, site, null, value, from, ReportingImportCells.Text(values, "note")), ct,
                new { import_batch_id = context.BatchId, batch_number = context.BatchNumber, row = context.RowNumber });
            return new ImportRowOutcome(ImportOutcomes.Created, ReportingEntityTypes.KpiTarget, t.Id, key, []);
        }
        catch (NotFoundException e)
        {
            return ReportingImportCells.Fail(key, e.Entity == "Site" ? "site_code" : "kpi_code",
                e.Entity == "Site" ? $"Site {siteCode} is not one of your sites (site_not_found)." : $"No KPI {code} (kpi_not_found).");
        }
        catch (DomainException e) when (e.Status is 403 or 409 or 422)
        {
            return ReportingImportCells.Fail(key, null, e.Message + (e.Code is { } c ? $" ({c})" : string.Empty));
        }
    }

    public Task<string?> UndoBlockerAsync(string targetRecordType, Guid targetRecordId, CancellationToken ct = default) =>
        Task.FromResult<string?>("A KPI target is never removed; set a new target instead.");

    public Task UndoAsync(string targetRecordType, Guid targetRecordId, string reason, CancellationToken ct = default) =>
        throw new ConflictException("A KPI target is never removed; set a new target instead.");
}

/// <summary>
/// The report_budgets import template v1 (PLT-31, RPT-27; contract 6, K304): one monthly budget line per row through
/// <see cref="BudgetService.SetAsync"/> (reports.administer AND work_orders.view_costs at the site; the framework checks imports.create plus
/// reports.administer before any row is read, the service the cost right per site). A period is one site-local month (period_start the
/// first day, period_end the last). A line that already has a live budget is refused (overlap; change it on the budgets page, with a
/// reason). Each row audits reporting.budget.set. Budgets are retired, never removed, so a batch cannot be undone.
/// </summary>
public sealed class ReportBudgetImportTemplate(AppDbContext db, BudgetService budgets, ReportAccess gate) : IImportTemplate
{
    public string TargetKind => Run6ReportingValues.ImportReportBudgets;

    public int Version => 1;

    public int ImportOrder => 96;

    public IReadOnlyList<ImportColumn> Columns { get; } =
    [
        new("site_code", true, "The site's short code.", "MAIN"),
        new("period_start", true, "The first day of the month (yyyy-mm-dd).", "2027-01-01"),
        new("period_end", true, "The last day of the same month (yyyy-mm-dd).", "2027-01-31"),
        new("category", true, "labor, parts or other.", "parts"),
        new("amount_usd", true, "The budget in US dollars (at most two decimals).", "12500.00"),
        new("note", false, "A note (up to 500 characters).", null),
    ];

    public (string Area, string Action) Permission => (Areas.Reports, Actions.Administer);

    public async Task<ImportRowOutcome> ApplyRowAsync(ImportRowContext context, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        var siteCode = ReportingImportCells.Text(values, "site_code");
        var category = ReportingImportCells.Text(values, "category")?.ToLowerInvariant();
        var start = ReportingImportCells.Date(ReportingImportCells.Text(values, "period_start"));
        var end = ReportingImportCells.Date(ReportingImportCells.Text(values, "period_end"));
        var amountText = ReportingImportCells.Text(values, "amount_usd");
        var amount = ReportingImportCells.Number(amountText);
        var key = $"{siteCode}:{start:yyyy-MM}:{category}";
        var errors = new List<ImportMessage>();
        if (siteCode is null) errors.Add(new("site_code", "The site code is required."));
        if (start is null) errors.Add(new("period_start", "Enter the first day of the month (yyyy-mm-dd)."));
        if (end is null) errors.Add(new("period_end", "Enter the last day of the month (yyyy-mm-dd)."));
        if (start is { } s && (s.Day != 1 || end is { } last && last != s.AddMonths(1).AddDays(-1)))
            errors.Add(new("period_end", "A budget period is one month: the first to the last day of the same month."));
        if (category is null) errors.Add(new("category", "The category is required (labor, parts or other)."));
        if (amount is null) errors.Add(new("amount_usd", amountText is null ? "The amount is required." : $"'{amountText}' is not an amount in USD."));
        if (errors.Count > 0) return ImportRowOutcome.Fail(key, [.. errors]);
        var site = await ReportingImportCells.SiteAsync(db, siteCode!, ct);
        if (site is null) return ReportingImportCells.Fail(key, "site_code", $"No site {siteCode} (site_not_found).");
        if (!await gate.CostAllowedAtAsync(site.Value, ct)) return ReportingImportCells.Fail(key, "site_code", $"Budgets at {siteCode} need work_orders.view_costs there.");
        if (await db.Set<ReportBudget>().AsNoTracking().AnyAsync(b => b.SiteId == site && b.PeriodStart == start && b.Category == category && b.AssetClassId == null && b.RetiredAt == null, ct))
            return ReportingImportCells.Fail(key, "period_start", "A budget exists for this site, month and category; change it on the budgets page (with a reason).");
        try
        {
            var b = await budgets.SetAsync(new ReportBudgetBody(site, start, category, amount, ReportingImportCells.Text(values, "note"), null), ct);
            return new ImportRowOutcome(ImportOutcomes.Created, ReportingEntityTypes.ReportBudget, b.Id, key, []);
        }
        catch (NotFoundException)
        {
            return ReportingImportCells.Fail(key, "site_code", $"Site {siteCode} is not one of your sites (site_not_found).");
        }
        catch (DomainException e) when (e.Status is 403 or 409 or 422)
        {
            return ReportingImportCells.Fail(key, null, e.Message + (e.Code is { } c ? $" ({c})" : string.Empty));
        }
    }

    public Task<string?> UndoBlockerAsync(string targetRecordType, Guid targetRecordId, CancellationToken ct = default) =>
        Task.FromResult<string?>("A budget is retired on the budgets page, never removed by an undo.");

    public Task UndoAsync(string targetRecordType, Guid targetRecordId, string reason, CancellationToken ct = default) =>
        throw new ConflictException("A budget is retired on the budgets page, never removed by an undo.");
}
