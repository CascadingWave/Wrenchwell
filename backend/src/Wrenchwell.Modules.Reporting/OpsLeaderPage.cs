using System.Globalization;
using System.Text.Json.Nodes;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// The operations leader page (RPT-20, D11; r3_contract.md section 4): GET /reports/operations?siteId=. A FIXED page held in code
/// (<see cref="DashboardDefinitions.OpsLeader"/>): backlog, overdue, schedule compliance, PM compliance, downtime and its cost, cost versus
/// budget, stock value and stockouts, the top bad actors (live), overdue regulated inspections and the safety-flagged list, for one site or
/// all the leader's sites, each from SNAPSHOTS with the trend and "As of" (D5). Not offered to Technician or Storeroom (403, D2). Every tile
/// follows the VIEWER's source verb, site scope and cost rule: a tile the viewer may not read is omitted, a cost tile without the cost right
/// reads "Not available for your role" with no number. A site outside the caller's reports.view sites, an unknown site and another
/// organization's site answer the same 404. Opening is not audited. The PM figure is the snapshot trend's figure (one source, RPT-20-AC9).
/// </summary>
/// <remarks>
/// Run 12 R6 (SAF-11 AC3, K-INC4; F538, F541): a list tile that a switched-on pack tile replaces (the incident log replaces the stopgap
/// safety_flagged_open) shows the replacing tile, with its count, to a viewer of the pack's record type; everyone else keeps the list tile.
/// </remarks>
public sealed class OpsLeaderPage(DashboardService dashboards, ReportAccess gate, KpiStore store, PackReplacingTiles replacing)
{
    public async Task<OpsLeaderView> ReadAsync(Guid? siteId, CancellationToken ct)
    {
        if (!await dashboards.OpsAllowedAsync(ct)) throw new ForbiddenException("The operations overview is not offered to this role.");
        var scope = await gate.ScopeAsync(new ReportSource(Areas.Reports, Actions.View), null, ct);
        var sites = await store.SitesAsync(ct);
        if (siteId is { } sid && (!sites.ContainsKey(sid) || !scope.Covers(sid))) throw new NotFoundException("Site");

        var settings = new JsonObject();
        if (siteId is { } s) settings["siteId"] = s.ToString();
        var tiles = new List<DashboardTileView>();
        var position = 0;
        foreach (var seed in DashboardDefinitions.OpsLeader)
        {
            DashboardTileView? tile;
            if (seed.Kind == Run6ReportingValues.TileKpi)
            {
                var d = await dashboards.KpiAsync(seed.Ref, ct);
                tile = d is null ? null : await dashboards.KpiTileAsync(d, null, position, (JsonObject)settings.DeepClone(), siteId, omitUnreadable: true, ct);
            }
            else
            {
                tile = await replacing.ReplacementAsync(seed.Ref, position, (JsonObject)settings.DeepClone(), siteId, ct)
                       ?? await dashboards.ListTileAsync(seed.Ref, null, position, (JsonObject)settings.DeepClone(), omitUnreadable: true, ct);
            }

            if (tile is null) continue;
            tiles.Add(tile);
            position++;
        }

        var visible = sites.Values.Where(x => scope.Covers(x.Id)).Select(x => new OpsSiteOption(x.Id, x.Name)).ToList();
        var label = siteId is { } one ? sites[one].Name
            : scope.AllSitesVisible ? "All sites"
            : $"Your sites ({visible.Count.ToString(CultureInfo.InvariantCulture)} of {sites.Count.ToString(CultureInfo.InvariantCulture)})";
        return new OpsLeaderView(siteId, label, tiles.Max(t => t.AsOf), tiles, visible);
    }
}
