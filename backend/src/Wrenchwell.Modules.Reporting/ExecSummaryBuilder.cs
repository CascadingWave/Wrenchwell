using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// The monthly executive summary (RPT-21, R 10.5; r4_contract.md section 0): a print view built from the SAME kpi_snapshot rows the role
/// dashboards and the operations-leader page read (D5, D11). Each tile carries the month snapshot's value, the definition version stored on
/// that snapshot row and its computed-at time; nothing is recomputed and no KPI is derived here (RPT-21-AC7: this file holds no arithmetic and
/// no threshold literal; a structural test scans it). A missing month snapshot says "No snapshot for this month" (never 0); a deferred KPI says
/// "Not set up"; a cost tile without the cost right says "Not available for your role" with no figure; a non-cost tile whose source verb the
/// viewer lacks is omitted. The viewer (or, in the delivery job, the RECIPIENT) needs reports.view and reports.export; the content is limited to
/// the viewer's sites: one site when asked, the organization roll-up for a viewer of every site, otherwise one tile per visible site. No PDF.
/// </summary>
public sealed class ExecSummaryBuilder(AppDbContext db, ReportAccess gate, KpiStore store)
{
    public const string NoSnapshot = "No snapshot for this month";
    public const string LiveOnly = "Live list: open the operations overview";

    /// <summary>The fixed tile set (orchestrator default, to confirm with a practitioner): entry RPT-21 "Content".</summary>
    public static readonly IReadOnlyList<string> Tiles =
    [
        "wo.backlog_open", "wo.overdue_count", "pm.compliance", "wo.schedule_compliance", "asset.downtime_hours", "asset.availability_pct", "cost.by_type",
        "cost.budget_vs_actual", "inv.stock_value", "inv.slow_movers", "dq.open_by_kind", "asset.bad_actors",
    ];

    public static bool TryMonth(string? text, out DateOnly month)
    {
        month = default;
        if (text is null || !DateTime.TryParseExact(text.Trim(), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return false;
        month = new DateOnly(d.Year, d.Month, 1);
        return true;
    }

    public async Task<ExecSummaryView> BuildAsync(DateOnly month, Guid? siteId, CancellationToken ct)
    {
        if (!await gate.HasAsync(Areas.Reports, Actions.View, ct) || !await gate.HasAsync(Areas.Reports, Actions.Export, ct))
            throw new ForbiddenException("The executive summary needs reports.view and reports.export.");
        var viewScope = await gate.ScopeAsync(new ReportSource(Areas.Reports, Actions.View), null, ct);
        var sites = await store.SitesAsync(ct);
        if (siteId is { } sid && (!sites.ContainsKey(sid) || !viewScope.Covers(sid))) throw new NotFoundException("Site");

        var codes = Tiles.ToHashSet(StringComparer.Ordinal);
        var defs = await db.Set<KpiDefinition>().AsNoTracking().Where(d => d.RetiredAt == null && codes.Contains(d.Code)).ToDictionaryAsync(d => d.Code, StringComparer.Ordinal, ct);
        var defIds = defs.Values.Select(d => d.Id).ToList();
        var rows = await db.Set<KpiSnapshot>().AsNoTracking()
            .Where(s => defIds.Contains(s.KpiDefinitionId) && s.PeriodKind == Run6ReportingValues.PeriodMonth && s.PeriodStart == month
                        && !db.Set<KpiSnapshot>().Any(n => n.SupersedesId == s.Id))
            .ToListAsync(ct);
        var versionIds = rows.Select(r => r.KpiDefinitionVersionId).Distinct().ToList();
        var versions = await db.Set<KpiDefinitionVersion>().AsNoTracking().Where(v => versionIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.VersionNo, ct);
        var link = ReportingDeliveryLinks.ExecSummary(Month(month));

        var tiles = new List<ExecSummaryTile>();
        foreach (var code in Tiles)
        {
            if (!defs.TryGetValue(code, out var d) || KpiComputeRegistry.Find(d.ComputeKey) is not { } f) continue;
            ExecSummaryTile Plain(Guid? site, string reason, string notice, bool restricted) =>
                new(d.Code, d.Name, d.Unit, site, site is { } x ? sites.GetValueOrDefault(x)?.Name : null, null, null, null, reason, notice, restricted, null, link);

            DatasetScope scope;
            try
            {
                scope = await gate.ScopeAsync(f.Sources, null, ct);
            }
            catch (DomainException e) when (e.Status == StatusForbidden)
            {
                if (d.NeedsCost) tiles.Add(Plain(siteId, Run6ReportingValues.ReasonRestricted, DashboardDefinitions.NotForRole, true));
                continue;
            }

            if (siteId is { } only && !scope.Covers(only))
            {
                if (d.NeedsCost) tiles.Add(Plain(siteId, Run6ReportingValues.ReasonRestricted, DashboardDefinitions.NotForRole, true));
                continue;
            }

            if (d.NeedsCost && !scope.CostAllowed && !(siteId is { } one && await gate.CostAllowedAtAsync(one, ct)))
            {
                tiles.Add(Plain(siteId, Run6ReportingValues.ReasonRestricted, DashboardDefinitions.NotForRole, true));
                continue;
            }

            if (!KpiComputeRegistry.IsComputed(d.ComputeKey))
            {
                tiles.Add(Plain(siteId, Run6ReportingValues.ReasonNotSetUp, DashboardDefinitions.NotSetUp, false));
                continue;
            }

            if (KpiComputeRegistry.IsLiveOnly(d.ComputeKey))
            {
                tiles.Add(Plain(siteId, DashboardDefinitions.LiveList, LiveOnly, false));
                continue;
            }

            IReadOnlyList<Guid?> targets = siteId is { } s1 ? [s1]
                : scope.AllSitesVisible ? [null]
                : [.. sites.Values.Where(x => scope.Covers(x.Id)).OrderBy(x => x.Name, StringComparer.Ordinal).Select(x => (Guid?)x.Id)];
            foreach (var target in targets)
            {
                var snap = rows.Where(r => r.KpiDefinitionId == d.Id
                                           && (target is null ? r.ScopeKind == Run6ReportingValues.ScopeAll : r.ScopeKind == Run6ReportingValues.ScopeSite && r.SiteId == target))
                    .OrderByDescending(r => r.ComputedAt).FirstOrDefault();
                if (snap is null)
                {
                    tiles.Add(Plain(target, Run6ReportingValues.ReasonNoData, NoSnapshot, false));
                    continue;
                }

                int? versionNo = versions.TryGetValue(snap.KpiDefinitionVersionId, out var vn) ? vn : null;
                var reason = snap.Value is null ? snap.ReasonCode ?? Run6ReportingValues.ReasonNoData : null;
                var notice = reason switch
                {
                    null => null,
                    Run6ReportingValues.ReasonNotSetUp when d.Code == BudgetService.KpiCode => DashboardDefinitions.NoBudget,
                    Run6ReportingValues.ReasonNotSetUp => DashboardDefinitions.NotSetUp,
                    _ => DashboardDefinitions.NoData,
                };
                tiles.Add(new ExecSummaryTile(d.Code, d.Name, d.Unit, target, target is { } t ? sites.GetValueOrDefault(t)?.Name : null, snap.Value, versionNo, snap.ComputedAt,
                    reason, notice, false, snap.Id, link));
            }
        }

        var asOf = tiles.Where(t => t.AsOf is not null).Select(t => t.AsOf).Max();
        var asOfText = asOf is { } a ? "As of " + a.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC" : NoSnapshot;
        var label = siteId is { } named ? sites[named].Name : viewScope.AllSitesVisible ? "All sites" : "Your sites";
        var title = "Monthly executive summary: " + month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        return new ExecSummaryView(Month(month), title, siteId, label, asOf, asOfText, tiles, link,
            "Figures are the month-end snapshots the dashboards read; nothing is recomputed. Print this page for a paper copy (no PDF is produced).",
            await gate.HasAsync(Areas.Reports, Actions.Create, ct)); // K329: canSend = reports.create (export is already required to open)
    }

    private const int StatusForbidden = (int)System.Net.HttpStatusCode.Forbidden;

    private static string Month(DateOnly month) => month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}
