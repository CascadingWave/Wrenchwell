using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Budgets per site, site-local month and category, and budget against actual (RPT-27; Addendum D7; contract section 2). A budget is cost data:
/// set, retire AND read need reports.administer PLUS work_orders.view_costs at the site (C-07; through the one gate, never a service account).
/// A budget line is never edited: a set for a live key retires the previous line FIRST and inserts the new one in one unit of work (the live
/// unique index is not deferrable); retained, retire only (no DELETE route). Amounts are USD cents: a third decimal is refused (422), never
/// rounded. Audited: reporting.budget.set (old and new amount, the reason) and reporting.budget.retired.
/// </summary>
public sealed class BudgetService(AppDbContext db, ReportAccess gate, KpiStore store, IAuditWriter audit, IClock clock)
{
    public const string KpiCode = "cost.budget_vs_actual";
    public const string Total = "total";
    private const int NoteMax = 500;
    private const int ReasonMin = 3;
    private const int ReasonMax = 500;
    private const int MonthsPerYear = 12;
    private const int PercentScale = 1;
    private const decimal Hundred = 100m;

    private static readonly ReportSource[] Sources = [new(Areas.Reports, Actions.Administer), new(Areas.WorkOrders, Actions.ViewCosts, NeedsCost: true)];

    // ------------------------------------------------------------------------------------------------ reads

    public async Task<IReadOnlyList<ReportBudgetView>> ListAsync(Guid? siteId, DateOnly? from, DateOnly? to, bool history, CancellationToken ct)
    {
        var scope = await ScopeAsync(siteId, ct);
        var q = db.Set<ReportBudget>().AsNoTracking();
        if (siteId is { } sid) q = q.Where(b => b.SiteId == sid);
        else if (scope.Sites is { } visible)
        {
            var ids = visible.ToList();
            q = q.Where(b => ids.Contains(b.SiteId));
        }

        if (from is { } f) q = q.Where(b => b.PeriodStart >= f);
        if (to is { } t) q = q.Where(b => b.PeriodStart <= t);
        if (!history) q = q.Where(b => b.RetiredAt == null);
        var rows = await q.OrderBy(b => b.SiteId).ThenBy(b => b.PeriodStart).ThenBy(b => b.Category).ThenBy(b => b.CreatedAt).ToListAsync(ct);
        return await ViewsAsync(rows, ct);
    }

    public async Task<ReportBudgetView> GetAsync(Guid id, CancellationToken ct)
    {
        var row = await db.Set<ReportBudget>().AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw new NotFoundException("Budget");
        await ScopeAsync(row.SiteId, ct);
        return (await ViewsAsync([row], ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ set and retire

    public async Task<ReportBudgetView> SetAsync(ReportBudgetBody body, CancellationToken ct)
    {
        if (body.SiteId is not { } siteId) throw new ValidationException("siteId", "Choose a site.");
        await ScopeAsync(siteId, ct);
        var category = body.Category?.Trim().ToLowerInvariant();
        if (category is null || !Run6ReportingValues.BudgetCategories.Contains(category))
            throw Refused(ReportingErrors.BudgetCategoryInvalid, "category", "Choose labor, parts or other (the total is derived).");
        if (body.AmountUsd is not { } amount || amount < decimal.Zero || decimal.Round(amount, 2) != amount)
            throw Refused(ReportingErrors.BudgetAmountInvalid, "amountUsd", "Enter an amount in US dollars of zero or more, with at most two decimals.");
        if (body.PeriodStart is not { } period || period.Day != 1)
            throw Refused(ReportingErrors.BudgetPeriodInvalid, "periodStart", "Choose a month: the period starts on the first day of the month.");
        if (body.AssetClassId is { } classId && !await db.Set<AssetClass>().AsNoTracking().AnyAsync(c => c.Id == classId, ct)) throw new NotFoundException("Asset class");
        var note = KpiLibraryService.Clean(body.Note);
        if (note is { Length: > NoteMax }) throw new ValidationException("note", $"Keep the note to {NoteMax} characters.");
        var reason = KpiLibraryService.Clean(body.Reason);

        var previous = await db.Set<ReportBudget>().FirstOrDefaultAsync(b => b.SiteId == siteId && b.PeriodStart == period && b.Category == category
                                                                           && b.AssetClassId == body.AssetClassId && b.RetiredAt == null, ct);
        var now = clock.UtcNow;
        if (previous is not null)
        {
            if (body.RowVersion is { } rv && rv != previous.RowVersion) throw new ConcurrencyException(new { previous.Id, previous.RowVersion });
            if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax)
                throw new CodedException(422, ReportingErrors.ReasonRequired, $"Give the reason for the change ({ReasonMin} to {ReasonMax} characters).",
                    KpiLibraryService.Errors("reason", $"Enter {ReasonMin} to {ReasonMax} characters."));
            // retire FIRST (the live unique index is not deferrable), then insert, in the same unit of work
            previous.RetiredAt = now;
            previous.RetiredBy = gate.ActorId;
            previous.RetiredReason = reason;
            previous.UpdatedAt = now;
            previous.UpdatedBy = gate.ActorId;
            await db.SaveChangesAsync(ct);
        }
        else if (reason is { Length: > ReasonMax })
        {
            throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        }

        var row = new ReportBudget
        {
            OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = Ids.New(), SiteId = siteId, PeriodStart = period, Category = category,
            AssetClassId = body.AssetClassId, AmountUsd = amount, Note = note, SetBy = gate.ActorId, SetAt = now, CreatedAt = now, CreatedBy = gate.ActorId, UpdatedAt = now,
            UpdatedBy = gate.ActorId,
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new ConflictException("Someone set this budget at the same moment. Reload and try again.");
        }

        await audit.WriteAsync(new AuditEntry(ReportingEvents.BudgetSet, ReportingEntityTypes.ReportBudget, row.Id,
            previous is null ? null : new { id = previous.Id, amount_usd = previous.AmountUsd, note = previous.Note },
            new { site_id = siteId, period_start = period, category, asset_class_id = body.AssetClassId, amount_usd = amount, note, replaces = previous?.Id }, reason, siteId), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    public async Task<ReportBudgetView> RetireAsync(Guid id, ReportBudgetRetireBody body, CancellationToken ct)
    {
        var row = await db.Set<ReportBudget>().FirstOrDefaultAsync(b => b.Id == id, ct) ?? throw new NotFoundException("Budget");
        await ScopeAsync(row.SiteId, ct);
        var reason = KpiLibraryService.Clean(body.Reason);
        if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax)
            throw new CodedException(422, ReportingErrors.ReasonRequired, $"Give the reason for retiring the budget ({ReasonMin} to {ReasonMax} characters).",
                KpiLibraryService.Errors("reason", $"Enter {ReasonMin} to {ReasonMax} characters."));
        if (body.RowVersion is { } rv && rv != row.RowVersion) throw new ConcurrencyException(new { row.Id, row.RowVersion });
        if (row.RetiredAt is not null) throw new ConflictException("This budget line is already retired.");
        var now = clock.UtcNow;
        row.RetiredAt = now;
        row.RetiredBy = gate.ActorId;
        row.RetiredReason = reason;
        row.UpdatedAt = now;
        row.UpdatedBy = gate.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.BudgetRetired, ReportingEntityTypes.ReportBudget, row.Id,
            new { amount_usd = row.AmountUsd, retired_at = (DateTimeOffset?)null },
            new { site_id = row.SiteId, period_start = row.PeriodStart, category = row.Category, amount_usd = row.AmountUsd, retired_at = now }, reason, row.SiteId), ct);
        return (await ViewsAsync([row], ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ budget against actual

    /// <summary>
    /// GET vs-actual: <paramref name="month"/> (any day of it; the site-local calendar month) or <paramref name="year"/> (the twelve months
    /// summed; "budget covers m of 12 months" when some months have no budget). Through the gate (administer + view_costs at the site).
    /// </summary>
    public async Task<BudgetVsActualView> VsActualAsync(Guid? siteId, DateOnly? month, int? year, CancellationToken ct)
    {
        var scope = await ScopeAsync(siteId, ct);
        var all = await store.SitesAsync(ct);
        // K309: without a site, the roll-up of every site where the caller holds administer + view_costs ("All sites" or "Your sites (n of m)")
        var sites = siteId is { } sid ? [all[sid]] : all.Values.Where(s => scope.Covers(s.Id)).ToList();
        var label = siteId is { } one ? all[one].Name
            : scope.AllSitesVisible ? "All sites"
            : $"Your sites ({sites.Count.ToString(CultureInfo.InvariantCulture)} of {all.Count.ToString(CultureInfo.InvariantCulture)})";
        var version = await VersionNoAsync(ct);
        DateOnly start, end;
        var months = new List<BudgetMonth>();
        var grain = Run6ReportingValues.PeriodMonth;
        if (year is { } y)
        {
            if (y is < 2000 or > 9999) throw Refused(ReportingErrors.BudgetPeriodInvalid, "year", "Choose a calendar year.");
            (start, end, grain) = (new DateOnly(y, 1, 1), new DateOnly(y, MonthsPerYear, 1).AddMonths(1).AddDays(-1), "year");
        }
        else
        {
            if (month is not { } any) throw Refused(ReportingErrors.BudgetPeriodInvalid, "month", "Choose a month.");
            start = new DateOnly(any.Year, any.Month, 1);
            end = start.AddMonths(1).AddDays(-1);
        }

        var covered = 0;
        var periods = 0;
        for (var m = start; m <= end; m = m.AddMonths(1))
        {
            periods++;
            var perSite = new List<BudgetMonth>();
            foreach (var site in sites) perSite.Add(await MonthAsync(site, m, ct));
            var monthSum = Sum(m, perSite);
            if (monthSum.Budget.Count > 0) covered++;
            months.Add(monthSum);
        }

        var total = Sum(start, months);
        var coverage = grain == "year" && covered != periods
            ? $"budget covers {covered.ToString(CultureInfo.InvariantCulture)} of {periods.ToString(CultureInfo.InvariantCulture)} months"
            : null;
        return new BudgetVsActualView(siteId, siteId is { } s1 ? all[s1].Name : label, start, end, grain, true, total.Budget.Count == 0, Lines(total), total.Excluded,
            coverage, KpiCode, version, clock.UtcNow, label);
    }

    /// <summary>Sums months or sites: budgets by category (only lines that exist), every actual, parts not available and excluded orders.</summary>
    private static BudgetMonth Sum(DateOnly start, IReadOnlyList<BudgetMonth> parts)
    {
        var budget = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var actual = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var p in parts)
        {
            foreach (var (k, v) in p.Budget) budget[k] = budget.GetValueOrDefault(k) + v;
            foreach (var (k, v) in p.Actual) actual[k] = actual.GetValueOrDefault(k) + v;
        }

        return new BudgetMonth(start, budget, actual, parts.Sum(p => p.PartsNotAvailable), parts.Sum(p => p.Excluded), [.. parts.SelectMany(p => p.Budgets)]);
    }

    /// <summary>
    /// The budgets and frozen actual costs of one site and site-local month (RPT-27 rules; the KPI calculator of cost.budget_vs_actual reads the
    /// same figures through this method, no second derivation). Actual = the frozen order costs (cost_frozen_at inside the site-local month;
    /// cancelled orders never count); orders flagged kpi_excluded are left out and counted; a null parts cost is "not available", never 0.
    /// </summary>
    public async Task<BudgetMonth> MonthAsync(KpiSite site, DateOnly monthStart, CancellationToken ct, DateTimeOffset? until = null)
    {
        var budgets = await db.Set<ReportBudget>().AsNoTracking()
            .Where(b => b.SiteId == site.Id && b.PeriodStart == monthStart && b.RetiredAt == null && b.AssetClassId == null).ToListAsync(ct);
        var from = SiteDateMath.StartOfLocalDay(monthStart, site.TimeZone).ToUniversalTime();
        var to = SiteDateMath.StartOfLocalDay(monthStart.AddMonths(1), site.TimeZone).ToUniversalTime();
        // CSE-R6-09: a period that ends inside the month (a day or week snapshot) counts the actuals frozen by its end, never month-to-date beyond it
        if (until is { } u && u.ToUniversalTime() < to) to = u.ToUniversalTime();
        var orders = await db.Database.SqlQuery<FrozenCost>($"""
            SELECT w.labor_cost AS "Labor", w.parts_cost AS "Parts", w.other_cost AS "Other", w.kpi_excluded AS "Excluded"
            FROM app.work_order w
            WHERE w.site_id = {site.Id} AND w.cost_frozen_at >= {from} AND w.cost_frozen_at < {to} AND w.status <> 'cancelled'
            """).ToListAsync(ct);
        var counted = orders.Where(o => !o.Excluded).ToList();
        var actual = new Dictionary<string, decimal>(StringComparer.Ordinal)
        {
            [Run6ReportingValues.BudgetLabor] = counted.Sum(o => o.Labor ?? decimal.Zero),
            [Run6ReportingValues.BudgetParts] = counted.Sum(o => o.Parts ?? decimal.Zero),
            [Run6ReportingValues.BudgetOther] = counted.Sum(o => o.Other ?? decimal.Zero),
        };
        var budget = budgets.GroupBy(b => b.Category).ToDictionary(g => g.Key, g => g.Sum(b => b.AmountUsd), StringComparer.Ordinal);
        return new BudgetMonth(monthStart, budget, actual, counted.Count(o => o.Parts is null), orders.Count - counted.Count, budgets);
    }

    /// <summary>The figures of one month: budget by category (only lines that exist), actual by category, parts not available, excluded orders.</summary>
    public sealed record BudgetMonth(DateOnly Start, IReadOnlyDictionary<string, decimal> Budget, IReadOnlyDictionary<string, decimal> Actual, int PartsNotAvailable, int Excluded,
        IReadOnlyList<ReportBudget> Budgets);

    /// <summary>
    /// The category lines and the total line of a month (RPT-27-AC2, AC3): variance = actual minus budget; percent to one decimal, none for a
    /// zero budget; a category with no budget line is "No budget" and kept out of the total; a site with no budget is "Not set up" throughout.
    /// </summary>
    [RuleGoverned]
    public static List<BudgetVsActualRow> Lines(BudgetMonth m)
    {
        var rows = new List<BudgetVsActualRow>();
        var notSetUp = m.Budget.Count == 0;
        decimal totalBudget = 0, totalActual = 0;
        var noBudget = 0;
        var partsPartial = m.PartsNotAvailable > 0;
        foreach (var category in Run6ReportingValues.BudgetCategories)
        {
            var actual = m.Actual.GetValueOrDefault(category);
            var partial = partsPartial && category == Run6ReportingValues.BudgetParts;
            var partialNote = partial ? Partial(m.PartsNotAvailable) : null;
            if (notSetUp)
            {
                rows.Add(new BudgetVsActualRow(category, Label(category), null, actual, null, null, null, true, false, partial, partial ? m.PartsNotAvailable : 0, "Not set up"));
                continue;
            }

            if (!m.Budget.TryGetValue(category, out var budget))
            {
                noBudget++;
                rows.Add(new BudgetVsActualRow(category, Label(category), null, actual, null, null, null, false, true, partial, partial ? m.PartsNotAvailable : 0, "No budget"));
                continue;
            }

            totalBudget += budget;
            totalActual += actual;
            var (variance, pct, text) = Variance(budget, actual);
            rows.Add(new BudgetVsActualRow(category, Label(category), budget, actual, variance, pct, text, false, false, partial, partial ? m.PartsNotAvailable : 0, partialNote));
        }

        if (notSetUp)
        {
            rows.Add(new BudgetVsActualRow(Total, "Total", null, m.Actual.Values.Sum(), null, null, null, true, false, partsPartial, m.PartsNotAvailable, "Not set up"));
            return rows;
        }

        var (tv, tp, tt) = Variance(totalBudget, totalActual);
        var partsInTotal = partsPartial && m.Budget.ContainsKey(Run6ReportingValues.BudgetParts);
        var notes = new List<string>();
        if (partsInTotal) notes.Add(Partial(m.PartsNotAvailable));
        if (noBudget > 0) notes.Add($"{noBudget.ToString(CultureInfo.InvariantCulture)} {(noBudget == 1 ? "category" : "categories")} with no budget left out of the total");
        rows.Add(new BudgetVsActualRow(Total, "Total", totalBudget, totalActual, tv, tp, tt, false, false, partsInTotal, partsInTotal ? m.PartsNotAvailable : 0,
            notes.Count == 0 ? null : string.Join("; ", notes)));
        return rows;
    }

    private static (decimal Variance, decimal? Pct, string? Text) Variance(decimal budget, decimal actual)
    {
        var variance = actual - budget;
        if (budget == decimal.Zero) return (variance, null, "Not available (zero budget)");
        var pct = decimal.Round(variance / budget * Hundred, PercentScale, MidpointRounding.AwayFromZero);
        return (variance, pct, null);
    }

    private static string Partial(int orders) =>
        $"partial: parts not available for {orders.ToString(CultureInfo.InvariantCulture)} {(orders == 1 ? "order" : "orders")}";

    private static string Label(string category) => category switch
    {
        Run6ReportingValues.BudgetLabor => "Labor",
        Run6ReportingValues.BudgetParts => "Parts",
        _ => "Other",
    };

    private async Task<int?> VersionNoAsync(CancellationToken ct)
    {
        var def = await db.Set<KpiDefinition>().AsNoTracking().FirstOrDefaultAsync(d => d.Code == KpiCode, ct);
        if (def is null) return null;
        return KpiStore.InForce(await store.VersionsAsync(def.Id, ct), await store.OrgTodayAsync(ct))?.VersionNo;
    }

    // ------------------------------------------------------------------------------------------------ helpers

    /// <summary>The gate: reports.administer AND work_orders.view_costs at the site (403 without them anywhere, 404 for a site outside them).</summary>
    private async Task<DatasetScope> ScopeAsync(Guid? siteId, CancellationToken ct)
    {
        if (gate.IsServiceAccount) throw new ForbiddenException("Budgets are cost data; an API key never reads them.");
        // the sites where the caller holds reports.view, reports.administer AND work_orders.view_costs (403 when there is none)
        var scope = await gate.ScopeAsync(Sources, null, ct);
        if (siteId is { } sid && (!(await store.SitesAsync(ct)).ContainsKey(sid) || !scope.Covers(sid))) throw new NotFoundException("Site");
        return scope;
    }

    private async Task<List<ReportBudgetView>> ViewsAsync(IReadOnlyList<ReportBudget> rows, CancellationToken ct)
    {
        var sites = await store.SitesAsync(ct);
        var names = await store.NamesAsync(rows.Select(r => (Guid?)r.SetBy), ct);
        return
        [
            .. rows.Select(r => new ReportBudgetView(r.Id, r.SiteId, sites.TryGetValue(r.SiteId, out var s) ? s.Name : null, r.PeriodStart, r.Category, r.AssetClassId, r.AmountUsd,
                r.Note, r.SetBy, names.GetValueOrDefault(r.SetBy), r.SetAt, r.RetiredAt, r.RetiredBy, r.RetiredReason, r.RowVersion)),
        ];
    }

    private static CodedException Refused(string code, string field, string message) => new(422, code, message, KpiLibraryService.Errors(field, message));

    private sealed class FrozenCost
    {
        public decimal? Labor { get; set; }
        public decimal? Parts { get; set; }
        public decimal? Other { get; set; }
        public bool Excluded { get; set; }
    }
}
