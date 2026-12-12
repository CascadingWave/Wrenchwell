using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Run 12 R6 (SAF-70; Addendum S22, S25; forks F508, F541, F917; design D12): the page a role template names as its default_page (the
/// Safety Coordinator's safety_compliance). GET /reports/dashboards/home answers it for a person holding a live assignment of such a template
/// and no personal home copy; everyone else keeps the baseline role default (S22: baseline roles unchanged), and ending the assignment
/// restores it. Everything is read from the content in force of the packs that are on for the organization (<see cref="IPackContentInForce"/>;
/// Reporting reads no switch itself, RPT-06): the page's tiles are the dashboard_tiles items whose page names it, in page order (an item
/// with same_as shows the tile it names, under its own label), then every other registered tile in content order. Each tile is computed
/// LIVE by its measure (content data; the generic kinds below) over the viewer's sites (reports.view and the measure's source verb), exactly
/// per the displayed definition (PackKpiRules for the arithmetic, the compliance register and the no-procedure list for the figures they
/// own, never a second derivation). A measure whose source (record type, asset class, flag definition, report, permit templates) is not
/// registered by a pack on reads "Not set up" with no value (never 0); then a tile whose source verb the viewer lacks is omitted, as is a
/// tile over a record type hidden from the viewer by its visibility rule (the incident count only for incident viewers, SAF-65). Every tile
/// links to its list. Nothing here names a pack, a tile or a record type.
/// </summary>
public sealed class PackDashboardPage(AppDbContext db, ReportAccess gate, KpiStore store, IClock clock, RuleLookup rules, IRecordVisibility visibility,
    IPackContentInForce contents, INoProcedureCounts noProcedure, ComplianceReports compliance)
{
    public const string KindPage = "pack_page";

    // the generic measure kinds a dashboard_tiles item may name (content data carries their parameters)
    public const string ReportSummary = "report_summary";
    public const string SlotPending = "pack_slot_pending";
    public const string AssetsWithoutProcedure = "assets_without_procedure";
    public const string PermitsOpenExpired = "permits_open_expired";
    public const string CountByStatus = "pack_count_by_status";
    public const string CountByClassStatus = "assets_count_by_class_status";
    public const string ValidThroughOverdue = "pack_valid_through_overdue";
    public const string QualificationsExpiring = "qualifications_expiring";

    /// <summary>Run 13 R4 (FLT-52-AC2, AC3): the sum of one column over the rows of a pack report the viewer may run (no row: "Not set up", never 0).</summary>
    public const string DatasetFlagCount = "dataset_flag_count";

    private enum State
    {
        Value,
        NotSetUp,
        Hidden,
    }

    private sealed record Figure(State State, long? Value = null, JsonObject? Extra = null);

    private sealed record PageTile(string Ref, string Title, JsonObject? Measure, string? Link);

    private IReadOnlyList<(string PackCode, JsonObject Content)>? _contents;
    private IReadOnlySet<string>? _hidden;

    /// <summary>The page code of the first live role template assignment of the caller whose template (in the content in force) names a default_page.</summary>
    public async Task<string?> PageCodeAsync(CancellationToken ct)
    {
        var me = gate.ActorId;
        var now = clock.UtcNow;
        var templates = await (from ra in db.Set<RoleAssignment>().AsNoTracking()
                               join r in db.Set<Role>().AsNoTracking() on ra.RoleId equals r.Id
                               where ra.UserId == me && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now) && r.Status == "active" && r.TemplateCode != null
                               select r.TemplateCode!).Distinct().ToListAsync(ct);
        if (templates.Count == 0) return null;
        foreach (var (_, content) in await ContentsAsync(ct))
        {
            foreach (var t in Items(content, "role_templates"))
            {
                if ((string?)t["code"] is { } code && templates.Contains(code) && (string?)t["default_page"] is { Length: > 0 } page) return page;
            }
        }

        return null;
    }

    /// <summary>The page <paramref name="pageCode"/> for the caller: its tiles resolved with the caller's access.</summary>
    public async Task<DashboardView> ViewAsync(string pageCode, CancellationToken ct)
    {
        var tiles = new List<DashboardTileView>();
        var position = 0;
        foreach (var t in await TilesAsync(pageCode, ct))
        {
            var figure = await FigureAsync(t.Measure, ct);
            if (figure.State == State.Hidden) continue;
            var settings = figure.Extra ?? [];
            tiles.Add(figure.State == State.NotSetUp
                ? new DashboardTileView(null, Run6ReportingValues.TileList, t.Ref, t.Title, position, settings, null, null, null, null, false, null, null,
                    Run6ReportingValues.ReasonNotSetUp, DashboardDefinitions.NotSetUp, false, t.Link, null, null, null, null)
                : new DashboardTileView(null, Run6ReportingValues.TileList, t.Ref, t.Title, position, settings, figure.Value, null, null, null, true, null, null,
                    DashboardDefinitions.LiveList, null, false, t.Link, null, null, null, null));
            position++;
        }

        var name = Humanize(pageCode);
        return new DashboardView(Guid.Empty, KindPage, name, null, null, null, null, null, null, Run6ReportingValues.VisibilityPrivate, Run6ReportingValues.StateActive,
            null, null, 1, [], tiles, new DashboardAudienceView([], []), new DashboardActionsView(false, false, false, false), true, null, pageCode);
    }

    /// <summary>The tiles of the page in order: the page items (same_as resolved), then every other registered tile in content order.</summary>
    private async Task<List<PageTile>> TilesAsync(string pageCode, CancellationToken ct)
    {
        var all = (await ContentsAsync(ct)).SelectMany(c => Items(c.Content, "dashboard_tiles")).Where(t => (string?)t["code"] is { Length: > 0 }).ToList();
        var byCode = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var t in all) byCode.TryAdd((string)t["code"]!, t);
        var page = all.Select((t, i) => (Tile: t, Index: i)).Where(x => (string?)x.Tile["page"]?["code"] == pageCode)
            .OrderBy(x => x.Tile["page"]?["order"] is JsonValue o && o.TryGetValue<int>(out var n) ? n : int.MaxValue).ThenBy(x => x.Index).Select(x => x.Tile).ToList();
        var result = new List<PageTile>();
        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in page)
        {
            var code = (string)p["code"]!;
            var target = (string?)p["same_as"] is { Length: > 0 } alias ? alias : code;
            var source = byCode.GetValueOrDefault(target);
            placed.Add(code);
            if (!placed.Add(target) && target != code) continue; // a target shown once
            result.Add(new PageTile(target, (string?)p["label"] ?? target, p["measure"] as JsonObject ?? source?["measure"] as JsonObject,
                (string?)p["link"] ?? (string?)source?["link"] ?? DashboardDefinitions.List(target)?.Link));
        }

        foreach (var t in all)
        {
            var code = (string)t["code"]!;
            if (t["page"] is not null || !placed.Add(code)) continue;
            result.Add(new PageTile(code, (string?)t["label"] ?? code, t["measure"] as JsonObject, (string?)t["link"] ?? DashboardDefinitions.List(code)?.Link));
        }

        return result;
    }

    // ------------------------------------------------------------------------------------------------ measures

    private async Task<Figure> FigureAsync(JsonObject? m, CancellationToken ct)
    {
        try
        {
            return (string?)m?["kind"] switch
            {
                ReportSummary => await ReportSummaryAsync(m!, ct),
                SlotPending => await SlotPendingAsync(m!, ct),
                AssetsWithoutProcedure => await WithoutProcedureAsync(m!, ct),
                PermitsOpenExpired => await PermitsAsync(ct),
                CountByStatus => await CountByStatusAsync(m!, ct),
                CountByClassStatus => await ClassStatusAsync(m!, ct),
                ValidThroughOverdue => await ValidThroughAsync(m!, ct),
                QualificationsExpiring => await QualificationsAsync(ct),
                DatasetFlagCount => await DatasetFlagCountAsync(m!, ct),
                _ => new Figure(State.NotSetUp),
            };
        }
        catch (DomainException e) when (e.Status is 403 or 404)
        {
            return new Figure(State.Hidden); // the viewer lacks the source verb at every site of the page
        }
    }

    /// <summary>A figure of a compliance register's summary (the register the tile opens; one source).</summary>
    private async Task<Figure> ReportSummaryAsync(JsonObject m, CancellationToken ct)
    {
        if ((string?)m["report"] is not { } report || (string?)m["key"] is not { } key || !await RegisteredAsync("report_definitions", [report], ct)) return new Figure(State.NotSetUp);
        var run = await compliance.RunAsync(report, new ReportQuery(null, null, null, 1, 1), ct);
        if (!run.Available) return new Figure(State.NotSetUp);
        return new Figure(State.Value, run.Summary?[key] is JsonValue v && v.TryGetValue<long>(out var n) ? n : 0);
    }

    /// <summary>
    /// Run 13 R4 (FLT-52-AC2, AC3): the sum of the column <c>key</c> over the rows of the pack report <c>report</c> (the board, per vehicle) for the
    /// viewer: a report not registered, or no row at all (no vehicle in the viewer's sites), reads "Not set up"; true counts 1, a number its value.
    /// </summary>
    private async Task<Figure> DatasetFlagCountAsync(JsonObject m, CancellationToken ct)
    {
        if ((string?)m["report"] is not { } report || (string?)m["key"] is not { } key || !await RegisteredAsync("report_definitions", [report], ct)) return new Figure(State.NotSetUp);
        // Run 13 Gate 4 (CS13-5; Tier 1 candidate: a figure computed differently from its definition): every page of the report is summed (the runner
        // caps a page at its maximum page size), as the CSV export reads it to the end, up to the report's row cap
        const int pageSize = int.MaxValue;
        var run = await compliance.RunAsync(report, new ReportQuery(null, null, null, 1, pageSize), ct);
        if (!run.Available || run.Rows.Count == 0) return new Figure(State.NotSetUp);
        var rows = new List<JsonObject>(run.Rows);
        for (var page = 2; rows.Count < Math.Min(run.Total, run.MaxRows); page++)
        {
            var next = await compliance.RunAsync(report, new ReportQuery(null, null, null, page, pageSize), ct);
            if (next.Rows.Count == 0) break;
            rows.AddRange(next.Rows);
        }

        long n = 0;
        foreach (var row in rows)
        {
            n += row[key] switch
            {
                JsonValue v when v.TryGetValue<long>(out var x) => x,
                JsonValue v when v.TryGetValue<bool>(out var b) && b => 1,
                _ => 0,
            };
        }

        return new Figure(State.Value, n);
    }

    /// <summary>The assigned slot signatures not yet given (a pending responsibility review) on the records of a type at the viewer's sites.</summary>
    private async Task<Figure> SlotPendingAsync(JsonObject m, CancellationToken ct)
    {
        if ((string?)m["record_type"] is not { } type || m["slot"] is not JsonValue sv || !sv.TryGetValue<int>(out var slot) || !await RegisteredAsync("record_types", [type], ct))
            return new Figure(State.NotSetUp);
        if (await HiddenAsync(type, ct)) return new Figure(State.Hidden);
        var (all, sites) = await SitesAsync(Areas.PackRecords, ct);
        var n = await (from a in db.Set<RecordSlotAssignment>().AsNoTracking()
                       join p in db.Set<PackRecord>().AsNoTracking() on a.PackRecordId equals p.Id
                       join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                       where t.Code == type && a.SlotNo == slot && a.WithdrawnAt == null && (all || sites.Contains(p.SiteId))
                             && !db.Set<RecordSignature>().Any(s => s.PackRecordId == a.PackRecordId && s.SlotNo == a.SlotNo && s.SignerUserId == a.AssignedUserId)
                       select a.Id).LongCountAsync(ct);
        return new Figure(State.Value, n);
    }

    /// <summary>The flagged assets the no-procedure list shows, summed over the viewer's assets.view sites (that list's own query).</summary>
    private async Task<Figure> WithoutProcedureAsync(JsonObject m, CancellationToken ct)
    {
        if ((string?)m["flag"] is not { } flag || !await RegisteredAsync("flag_definitions", [flag], ct)) return new Figure(State.NotSetUp);
        long n = 0;
        foreach (var site in await SiteListAsync(Areas.Assets, ct)) n += await noProcedure.CountAsync(site, ct);
        return new Figure(State.Value, n);
    }

    /// <summary>The permits open (status current) at the viewer's work_orders.view sites; settings.expired the expired ones (status expired).</summary>
    private async Task<Figure> PermitsAsync(CancellationToken ct)
    {
        if (!await RegisteredAsync("permit_templates", null, ct)) return new Figure(State.NotSetUp);
        var (all, sites) = await SitesAsync(Areas.WorkOrders, ct);
        var rows = await (from p in db.Set<WorkOrderPermit>().AsNoTracking()
                          join w0 in db.Set<WorkOrder>().AsNoTracking() on p.WorkOrderId equals w0.Id into orders
                          from w in orders.DefaultIfEmpty()
                          let site = w != null ? (Guid?)w.SiteId : p.SiteId
                          where (p.Status == SignatureValues.PermitCurrent || p.Status == SignatureValues.PermitExpired) && site != null && (all || sites.Contains(site.Value))
                          group p by p.Status into g
                          select new { Status = g.Key, N = g.LongCount() }).ToListAsync(ct);
        var open = rows.Where(r => r.Status == SignatureValues.PermitCurrent).Sum(r => r.N);
        var expired = rows.Where(r => r.Status == SignatureValues.PermitExpired).Sum(r => r.N);
        return new Figure(State.Value, open, new JsonObject { ["expired"] = expired });
    }

    /// <summary>pack.count_by_status: the records of a type in the listed statuses at the viewer's sites (PackKpiRules.CountByStatus).</summary>
    private async Task<Figure> CountByStatusAsync(JsonObject m, CancellationToken ct)
    {
        if ((string?)m["record_type"] is not { } type || !await RegisteredAsync("record_types", [type], ct)) return new Figure(State.NotSetUp);
        if (await HiddenAsync(type, ct)) return new Figure(State.Hidden);
        var wanted = Strings(m["statuses"]).ToHashSet(StringComparer.Ordinal);
        var (all, sites) = await SitesAsync(Areas.PackRecords, ct);
        var statuses = await (from p in db.Set<PackRecord>().AsNoTracking()
                              join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                              where t.Code == type && (all || sites.Contains(p.SiteId))
                              select p.Status).ToListAsync(ct);
        return new Figure(State.Value, PackKpiRules.CountByStatus(statuses, wanted));
    }

    /// <summary>assets.count_by_class_status: the assets of the listed classes (materialized for the organization) in the status, at the viewer's sites.</summary>
    private async Task<Figure> ClassStatusAsync(JsonObject m, CancellationToken ct)
    {
        var classes = Strings(m["classes"]).ToList();
        if ((string?)m["status"] is not { } status || classes.Count == 0 || !await RegisteredAsync("asset_classes", classes, ct)) return new Figure(State.NotSetUp);
        var materialized = await db.Set<AssetClass>().AsNoTracking().Where(c => c.PackItemCode != null && classes.Contains(c.PackItemCode)).Select(c => c.PackItemCode!).ToListAsync(ct);
        if (materialized.Count == 0) return new Figure(State.NotSetUp);
        var siteIds = (await SiteListAsync(Areas.Assets, ct)).ToArray();
        var assets = await db.Database.SqlQuery<ClassStatusRow>($"""
            SELECT c.pack_item_code AS "ClassCode", a.status AS "Status"
            FROM app.asset a
            JOIN app.asset_class c ON c.org_id = a.org_id AND c.id = a.asset_class_id
            WHERE c.pack_item_code = ANY({materialized.ToArray()})
              AND EXISTS (SELECT 1 FROM app.location_closure lc WHERE lc.org_id = a.org_id AND lc.descendant_id = a.location_id AND lc.ancestor_id = ANY({siteIds}))
            """).ToListAsync(ct);
        var counts = PackKpiRules.CountByClassStatus(assets.Select(a => (a.ClassCode, a.Status)), classes, status);
        return new Figure(State.Value, counts.Values.Sum());
    }

    /// <summary>pack.valid_through_due (overdue): the current derived valid-through dates of a record type before the site-local today, at the viewer's sites.</summary>
    private async Task<Figure> ValidThroughAsync(JsonObject m, CancellationToken ct)
    {
        if ((string?)m["record_type"] is not { } type || !await RegisteredAsync("record_types", [type], ct)) return new Figure(State.NotSetUp);
        if (await HiddenAsync(type, ct)) return new Figure(State.Hidden);
        var (all, sites) = await SitesAsync(Areas.PackRecords, ct);
        var rows = await db.Set<DerivedValidity>().AsNoTracking()
            .Where(v => v.RecordType == type && v.State == R6Values.ValidityCurrent && (all || sites.Contains(v.SiteId)))
            .Select(v => new { v.SiteId, v.ValidThrough }).ToListAsync(ct);
        var zones = await store.SitesAsync(ct);
        long overdue = 0;
        foreach (var g in rows.GroupBy(r => r.SiteId))
        {
            var today = SiteDateMath.ToSiteLocalDate(clock.UtcNow, zones.TryGetValue(g.Key, out var s) ? s.TimeZone : "UTC");
            overdue += PackKpiRules.DueCounts(g.Select(r => (DateOnly?)r.ValidThrough), today, 0).Overdue;
        }

        return new Figure(State.Value, overdue);
    }

    /// <summary>
    /// The valid qualifications of active people whose primary site is one of the viewer's reports.view sites that expire from the
    /// site-local today to today plus the expiring window (rule platform.identity_defaults qualification.expiring_days, the window of the
    /// certificate and qualification expiry report the tile opens). A COUNT only: no names and no personal detail on the tile; the drill-down
    /// list keeps requiring qualifications.view (Run 12 R6, Developer ruling F1004: the safety_coordinator template gains reports.view only).
    /// </summary>
    private async Task<Figure> QualificationsAsync(CancellationToken ct)
    {
        var siteIds = await SiteListAsync(Areas.Reports, ct);
        var window = await rules.IntAsync(ComplianceReports.IdentityRules, ComplianceReports.QualificationExpiringDays, ct);
        var rows = await (from q in db.Set<Qualification>().AsNoTracking()
                          join u in db.Set<AppUser>().AsNoTracking() on q.UserId equals u.Id
                          where q.Status == "valid" && u.Status == "active" && q.ExpiresOn != null && u.PrimarySiteId != null && siteIds.Contains(u.PrimarySiteId.Value)
                          select new { Site = u.PrimarySiteId!.Value, q.ExpiresOn }).ToListAsync(ct);
        var zones = await store.SitesAsync(ct);
        long soon = 0;
        foreach (var g in rows.GroupBy(r => r.Site))
        {
            var today = SiteDateMath.ToSiteLocalDate(clock.UtcNow, zones.TryGetValue(g.Key, out var s) ? s.TimeZone : "UTC");
            soon += PackKpiRules.DueCounts(g.Select(r => r.ExpiresOn), today, window).DueSoon;
        }

        return new Figure(State.Value, soon);
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private sealed class ClassStatusRow
    {
        public string ClassCode { get; set; } = default!;
        public string Status { get; set; } = default!;
    }

    /// <summary>The viewer's sites for the source verb (reports.view and the verb; 403 when none): (all sites, the list).</summary>
    private async Task<(bool All, List<Guid> Sites)> SitesAsync(string area, CancellationToken ct)
    {
        var scope = await gate.ScopeAsync(new ReportSource(area, Actions.View), null, ct);
        return (scope.Sites is null, scope.Sites?.ToList() ?? []);
    }

    private async Task<List<Guid>> SiteListAsync(string area, CancellationToken ct)
    {
        var (all, sites) = await SitesAsync(area, ct);
        return all ? [.. await gate.OrgSitesAsync(ct)] : sites;
    }

    private async Task<bool> HiddenAsync(string type, CancellationToken ct) => (_hidden ??= await visibility.HiddenTypesAsync(ct)).Contains(type);

    /// <summary>Whether a pack on registers the source: an item of <paramref name="key"/> with one of <paramref name="codes"/> (any item when null).</summary>
    private async Task<bool> RegisteredAsync(string key, IReadOnlyCollection<string>? codes, CancellationToken ct) =>
        (await ContentsAsync(ct)).Any(c => Items(c.Content, key).Any(i => codes is null || ((string?)i["code"] is { } code && codes.Contains(code))));

    private async Task<IReadOnlyList<(string PackCode, JsonObject Content)>> ContentsAsync(CancellationToken ct) =>
        _contents ??= [.. (await contents.ContentsAsync(ct)).Select(c => (c.PackCode, JsonNode.Parse(c.Content) as JsonObject ?? [])).Select(c => (c.Item1, c.Item2))];

    private static IEnumerable<JsonObject> Items(JsonObject content, string key) => (content[key] as JsonArray ?? []).OfType<JsonObject>();

    private static IEnumerable<string> Strings(JsonNode? node) =>
        (node as JsonArray ?? []).OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null).OfType<string>();

    private static string Humanize(string code)
    {
        var words = code.Replace('_', ' ').Trim();
        return words.Length == 0 ? code : char.ToUpperInvariant(words[0]) + words[1..];
    }
}
