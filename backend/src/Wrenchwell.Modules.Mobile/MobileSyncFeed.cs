using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Mobile.Contracts;

namespace Wrenchwell.Modules.Mobile;

/// <summary>
/// Run 8 R5a, the A3 download plumbing (K8-67 (1), (2); K8-68; K8-70): what each sync collection holds for the caller. Scope is
/// computed here from the caller's own assignments and site grants (D28) and every read runs inside the tenant scope, so another
/// site's or organization's record never appears. work_order rows gain the nested detail (assembled by the API composition from
/// the existing services, <see cref="IMobileFeedExtras"/>); asset, count and lookup are FLAT rows with string ids (K8-68 S5).
/// Reads are batched per page (one query per kind, never one per record) except where only a per-record service exists.
/// </summary>
public sealed partial class MobileSyncService
{
    /// <summary>One candidate of a collection: the keyset key (a Guid; a lookup's is derived from its name), its time and its payload.</summary>
    private sealed record FeedItem(Guid Key, DateTimeOffset UpdatedAt, object Payload);

    private static readonly DateTimeOffset StampEpoch = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <param name="only">K8-82 a10: when set (fetch), only these ids are stamped and read - the scope is still computed in full.</param>
    /// <param name="horizonDays">Run 8 W5a (K8-101 (4)): the asked work_order horizon (/changes?horizonDays), as the manifest takes it.</param>
    private async Task<List<FeedItem>> CandidatesAsync(string collection, Guid deviceId, IMobileFeedExtras extras, CancellationToken ct, IReadOnlySet<Guid>? only = null, int? horizonDays = null)
    {
        switch (collection)
        {
            case "work_order":
            {
                // K8-71: the row's version and time are the order's DETAIL stamp (one aggregate query for the whole scope), so any
                // detail source that moves re-sends the row with a strictly higher rowVersion
                var orders = (await ScopedOrdersAsync(null, horizonDays, ct)).Orders;
                if (only is not null) orders = [.. orders.Where(o => only.Contains(o.Id))];
                var stamps = await WorkOrderStampsAsync([.. orders.Select(o => o.Id)], ct);
                return [.. orders.Select(o => stamps.TryGetValue(o.Id, out var st)
                    ? new FeedItem(o.Id, st.UpdatedAt, new OrderCandidate(o, (int)Math.Min(st.Version, int.MaxValue), st.UpdatedAt))
                    : new FeedItem(o.Id, o.UpdatedAt, new OrderCandidate(o, o.RowVersion, o.UpdatedAt)))];
            }
            case "asset":
                return [.. (await AssetsInScopeAsync(null, only, ct)).Select(a => new FeedItem(Guid.Parse(a.Id), a.UpdatedAt, a))];
            case "count":
                return [.. (await CountSheetsAsync(only, ct)).Select(c => new FeedItem(Guid.Parse(c.Id), c.UpdatedAt, c))];
            case "lookup":
                return [.. (await extras.LookupsAsync(deviceId, ct)).Select(l => new FeedItem(NameKey(l.Id), l.UpdatedAt, l))];
            default:
                return []; // checklist, document, part, location, permit: no flat feed yet (their content rides on the orders)
        }
    }

    private static async Task<IReadOnlyList<object>> MaterializeAsync(string collection, List<FeedItem> rows, IMobileFeedExtras extras, CancellationToken ct)
    {
        if (collection == "asset" && rows.Count > 0)
        {
            // Run 8 W5b (K8-102, scr-mob-asset): each asset row carries the Asset screen's details and short history, read as the caller
            var assets = rows.Select(r => (AssetSyncRow)r.Payload).ToList();
            var assetDetails = await extras.AssetDetailsAsync([.. assets.Select(a => Guid.Parse(a.Id))], ct);
            return [.. assets.Select(a => assetDetails.TryGetValue(Guid.Parse(a.Id), out var d) ? a with { Detail = d } : a)];
        }

        if (collection != "work_order") return [.. rows.Select(r => r.Payload)];
        var orders = rows.Select(r => (OrderCandidate)r.Payload).ToList();
        IReadOnlyDictionary<Guid, WorkOrderSyncDetail> details = orders.Count == 0 ? new Dictionary<Guid, WorkOrderSyncDetail>() : await extras.WorkOrderDetailsAsync([.. orders.Select(o => o.W.Id)], ct);
        // K8-71: top-level rowVersion/updatedAt = the detail stamp; detail.rowVersion stays the order's OWN row_version.
        // K8-82 a1/a7: an order whose detail could not be assembled is LEFT OUT of the page - a detail-less (or partial) row would
        // carry the stamp over the device's good copy; the manifest still lists the order, so the device fetches it later
        return [.. orders.Where(c => details.ContainsKey(c.W.Id)).Select(c => new SyncRecordRow(c.W.Id, c.Version, c.UpdatedAt, c.W.Number, c.W.Title, c.W.Status, c.W.SiteId, c.W.DueDate)
        {
            Detail = details[c.W.Id],
            ScheduledStart = c.W.ScheduledStart, // K8-114 (4)
        })];
    }

    private sealed record OrderCandidate(WorkOrder W, int Version, DateTimeOffset UpdatedAt);

    /// <summary>One order's detail stamp: the SUM of its source rows' row_versions and their newest updated_at (K8-71).</summary>
    public sealed class SourceStamp
    {
        public Guid Id { get; set; }

        public long Version { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }
    }

    /// <summary>
    /// K8-71: ONE aggregate query for every order of the scope - the order row plus every source row of its detail (steps and
    /// their results, safety items, the acknowledgement, permits, part lines, the order's asset links and those assets' meters,
    /// and - Run 8 R5b D2 - the order's time entries and attachments, which ride the detail as timeEntries and documents),
    /// summed by row_version (soft-delete only, so every change raises the sum) with the newest updated_at. Runs as ww_app inside
    /// the tenant scope, so row-level security holds the floor. K8-82: also the readings of those meters (a4: the meter's last value;
    /// readings are append-only, so the sum only grows), the order's site row (b6: siteTimeZone) and the app_user rows of the time
    /// entries' entered-by people (b6: enteredBy name, each person once per order).
    /// </summary>
    private async Task<Dictionary<Guid, SourceStamp>> WorkOrderStampsAsync(Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) return [];
        var rows = await db.Database.SqlQuery<SourceStamp>($"""
            SELECT x.wo AS "Id", sum(x.rv)::bigint AS "Version", max(x.ts) AS "UpdatedAt" FROM (
                SELECT w.id AS wo, w.row_version AS rv, w.updated_at AS ts FROM app.work_order w WHERE w.id = ANY({ids})
                UNION ALL SELECT s.work_order_id, s.row_version, s.updated_at FROM app.work_order_step s WHERE s.work_order_id = ANY({ids})
                UNION ALL SELECT i.work_order_id, i.row_version, i.updated_at FROM app.work_order_safety_item i WHERE i.work_order_id = ANY({ids})
                UNION ALL SELECT k.work_order_id, k.row_version, k.updated_at FROM app.work_order_safety_ack k WHERE k.work_order_id = ANY({ids})
                UNION ALL SELECT p.work_order_id, p.row_version, p.updated_at FROM app.work_order_permit p WHERE p.work_order_id = ANY({ids})
                UNION ALL SELECT l.work_order_id, l.row_version, l.updated_at FROM app.work_order_part_line l WHERE l.work_order_id = ANY({ids})
                UNION ALL SELECT a.work_order_id, a.row_version, a.updated_at FROM app.work_order_asset a WHERE a.work_order_id = ANY({ids})
                UNION ALL SELECT a.work_order_id, m.row_version, m.updated_at FROM app.work_order_asset a
                    JOIN app.meter m ON m.org_id = a.org_id AND m.asset_id = a.asset_id WHERE a.work_order_id = ANY({ids})
                UNION ALL SELECT t.work_order_id, t.row_version, t.updated_at FROM app.time_entry t WHERE t.work_order_id = ANY({ids})
                UNION ALL SELECT f.work_order_id, f.row_version, f.updated_at FROM app.work_order_attachment f WHERE f.work_order_id = ANY({ids})
                UNION ALL SELECT a.work_order_id, r.row_version, r.updated_at FROM app.work_order_asset a
                    JOIN app.meter m ON m.org_id = a.org_id AND m.asset_id = a.asset_id
                    JOIN app.meter_reading r ON r.org_id = m.org_id AND r.meter_id = m.id WHERE a.work_order_id = ANY({ids})
                UNION ALL SELECT w.id, s.row_version, s.updated_at FROM app.work_order w
                    JOIN app.site s ON s.org_id = w.org_id AND s.id = w.site_id WHERE w.id = ANY({ids})
                UNION ALL SELECT d.wo, d.rv, d.ts FROM (SELECT DISTINCT t.work_order_id AS wo, u.id AS uid, u.row_version AS rv, u.updated_at AS ts
                    FROM app.time_entry t JOIN app.app_user u ON u.org_id = t.org_id AND u.id = t.entered_by WHERE t.work_order_id = ANY({ids})) d
            ) x GROUP BY x.wo
            """).ToListAsync(ct);
        return rows.ToDictionary(r => r.Id);
    }

    /// <summary>A lookup record's stable keyset key: derived from its name (lookup ids are names, K8-68 S5).</summary>
    private static Guid NameKey(string name) => new(MD5.HashData(Encoding.UTF8.GetBytes("ww.sync.lookup:" + name)));

    // ============================================================================ asset

    /// <summary>
    /// K8-67 (2): the assets at the sites where the caller holds assets.view, plus the assets on the caller's downloaded orders
    /// (a technician scans and reports on them). The site is the asset's location root. Retired assets keep their row (status
    /// tells the device), so a retirement is delivered rather than silently left on the device.
    /// </summary>
    /// <param name="scopedOrderIds">The caller's scoped order ids when already read (the manifest); null reads them.</param>
    /// <param name="only">K8-82 a10: restrict the read to these asset ids (fetch); the scope rule is unchanged.</param>
    private async Task<List<AssetSyncRow>> AssetsInScopeAsync(IReadOnlyCollection<Guid>? scopedOrderIds, IReadOnlySet<Guid>? only, CancellationToken ct)
    {
        var my = await access.ForUserAsync(Me, null, ct);
        var sites = my.Grants.TryGetValue($"{Areas.Assets}.{Actions.View}", out var s) ? s : null;
        List<Guid> orderIds = scopedOrderIds is null ? [.. (await ScopedOrdersAsync(null, null, ct)).Orders.Select(o => o.Id)] : [.. scopedOrderIds];
        var onOrders = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => orderIds.Contains(l.WorkOrderId)).Select(l => l.AssetId).Distinct().ToListAsync(ct);
        var all = sites is { AllSites: true };
        List<Guid> siteIds = sites is { AllSites: false } ? [.. sites.SiteIds] : [];
        var assets = db.Set<Asset>().AsNoTracking();
        if (only is not null)
        {
            List<Guid> onlyIds = [.. only];
            assets = assets.Where(a => onlyIds.Contains(a.Id));
        }

        var rows = await (from a in assets
                          join c in db.Set<LocationClosure>().AsNoTracking() on a.LocationId equals c.DescendantId
                          join n in db.Set<LocationNode>().AsNoTracking() on c.AncestorId equals n.Id
                          where n.IsRoot && (all || siteIds.Contains(n.Id) || onOrders.Contains(a.Id))
                          select new { a.Id, a.RowVersion, a.UpdatedAt, a.ShortCode, a.Tag, a.Name, SiteId = n.Id, a.LocationId, a.Status }).ToListAsync(ct);
        return [.. rows.DistinctBy(r => r.Id).Select(r => new AssetSyncRow(r.Id.ToString(), r.RowVersion, r.UpdatedAt, r.ShortCode, r.Tag, r.Name, r.SiteId, r.LocationId, r.Status))];
    }

    /// <summary>Run 8 W5b (K8-102 (4)): the asset class of each asset of a page (one query; tenant scope applies), for the offered failure codes.</summary>
    public async Task<IReadOnlyDictionary<Guid, Guid>> AssetClassesAsync(IReadOnlyCollection<Guid> assetIds, CancellationToken ct = default)
    {
        if (assetIds.Count == 0) return new Dictionary<Guid, Guid>();
        List<Guid> ids = [.. assetIds];
        return await db.Set<Asset>().AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.AssetClassId, ct);
    }

    // ============================================================================ count

    /// <summary>
    /// K8-67 (2): count sheets ONLY to a holder of inventory.count, at the sites it is held for: every started sheet (a planned one
    /// has no lines yet), and a finished one while it changed inside the download horizon so its end reaches the device. Lines are
    /// the counter's view - part, bin and round - and NEVER a snapshot, expected or variance figure (K230).
    /// </summary>
    /// <param name="only">K8-82 a10: restrict the read to these sheet ids (fetch); the scope rule is unchanged.</param>
    private async Task<List<CountSyncRow>> CountSheetsAsync(IReadOnlySet<Guid>? only, CancellationToken ct)
    {
        var my = await access.ForUserAsync(Me, null, ct);
        if (!my.Grants.TryGetValue($"{Areas.Inventory}.{Actions.Count}", out var sites)) return [];
        var horizon = Math.Clamp(await Rule("horizon_days", 7, ct), 1, 30);
        var since = clock.UtcNow.AddDays(-horizon);
        string[] live = [Run5R4Values.CountInProgress, Run5R4Values.CountSubmitted, Run5R4Values.CountRejected];
        List<Guid> siteIds = sites.AllSites ? [] : [.. sites.SiteIds];
        var sheetQuery = db.Set<CountSheet>().AsNoTracking();
        if (only is not null)
        {
            List<Guid> onlyIds = [.. only];
            sheetQuery = sheetQuery.Where(x => onlyIds.Contains(x.Id));
        }

        var sheets = await sheetQuery
            .Where(x => x.State != Run5R4Values.CountPlanned && (live.Contains(x.State) || x.UpdatedAt >= since) && (sites.AllSites || siteIds.Contains(x.SiteId)))
            .ToListAsync(ct);
        if (sheets.Count == 0) return [];
        var sheetIds = sheets.Select(x => x.Id).ToList();
        var lines = await db.Set<CountLine>().AsNoTracking().Where(l => sheetIds.Contains(l.SheetId))
            .OrderBy(l => l.CreatedAt).ThenBy(l => l.Round).ThenBy(l => l.Id).ToListAsync(ct);
        var partIds = lines.Select(l => l.PartId).Distinct().ToList();
        var parts = await db.Set<Part>().AsNoTracking().Where(p => partIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => new { p.PartNumber, p.Description }, ct);
        var locationIds = lines.Select(l => l.BinId).Concat(sheets.Select(x => x.StoreroomId)).Distinct().ToList();
        var codes = await db.Set<StockLocation>().AsNoTracking().Where(l => locationIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Code, ct);
        var bySheet = lines.ToLookup(l => l.SheetId);
        return [.. sheets.Select(x => new CountSyncRow(x.Id.ToString(), x.RowVersion, x.UpdatedAt, x.Number, codes.GetValueOrDefault(x.StoreroomId) ?? string.Empty,
            x.StoreroomId, x.SiteId, x.State, x.Blind,
            [.. bySheet[x.Id].Select(l => new CountSyncLine(l.Id, l.PartId, parts.GetValueOrDefault(l.PartId)?.Description ?? string.Empty,
                parts.GetValueOrDefault(l.PartId)?.PartNumber ?? string.Empty, l.BinId, codes.GetValueOrDefault(l.BinId) ?? string.Empty, l.Round))]))];
    }

    // ============================================================================ batched reads for the API composition

    /// <summary>A bin of a storeroom holding a part, with its on-hand figure (the catalogue's own source, StockBalance).</summary>
    public sealed record BinFigure(Guid StoreroomId, Guid PartId, Guid BinId, string BinCode, decimal OnHand);

    /// <summary>ONE read for every (storeroom, part) of a page of part lines: the bins of those storerooms holding those parts.</summary>
    public async Task<IReadOnlyList<BinFigure>> BinFiguresAsync(IReadOnlyCollection<Guid> storeroomIds, IReadOnlyCollection<Guid> partIds, CancellationToken ct = default)
    {
        if (storeroomIds.Count == 0 || partIds.Count == 0) return [];
        return await (from b in db.Set<StockBalance>().AsNoTracking()
                      join bin in db.Set<StockLocation>().AsNoTracking() on b.BinId equals bin.Id
                      where bin.ParentId != null && storeroomIds.Contains(bin.ParentId.Value) && partIds.Contains(b.PartId)
                      select new BinFigure(bin.ParentId!.Value, b.PartId, bin.Id, bin.Code, b.OnHand)).ToListAsync(ct);
    }

    /// <summary>Display codes and parent storerooms of bins named directly on part lines.</summary>
    public async Task<IReadOnlyDictionary<Guid, (string Code, Guid? StoreroomId)>> BinsAsync(IReadOnlyCollection<Guid> binIds, CancellationToken ct = default)
    {
        if (binIds.Count == 0) return new Dictionary<Guid, (string, Guid?)>();
        return await db.Set<StockLocation>().AsNoTracking().Where(l => binIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => (l.Code, l.ParentId), ct);
    }

    /// <summary>A lookup row's K8-71 stamp: the SUM of its source rows' row_versions (never collides within a second) and their newest time.</summary>
    public readonly record struct LookupStamp(int Version, DateTimeOffset UpdatedAt);

    private sealed record SourcePart(long Version, DateTimeOffset? UpdatedAt);

    private static async Task<SourcePart> SumAsync<T>(IQueryable<T> q, System.Linq.Expressions.Expression<Func<T, int>> rv,
        System.Linq.Expressions.Expression<Func<T, DateTimeOffset?>> ts, CancellationToken ct) =>
        new(await q.Select(rv).SumAsync(x => (long)x, ct), await q.MaxAsync(ts, ct));

    private static LookupStamp Stamp(params SourcePart[] parts) =>
        new((int)Math.Clamp(parts.Sum(p => p.Version), 1L, int.MaxValue), Newest([.. parts.Select(p => p.UpdatedAt)]));

    /// <summary>
    /// auth_me's sources (K8-71): the caller's own row, their role assignments and the permission rows of those roles. A new grant
    /// adds a row and every change bumps one (soft-delete only), so the sum strictly grows; unchanged sources keep it stable.
    /// K8-82 a5: also the team-derived grants the access evaluator reads - the caller's team member rows, those teams (status), the
    /// teams' role assignments - and the role rows (status) of every role reached either way, with those roles' permissions.
    /// </summary>
    public async Task<LookupStamp> PermissionStampAsync(CancellationToken ct = default)
    {
        var user = db.Set<AppUser>().AsNoTracking().Where(u => u.Id == Me);
        var (direct, viaTeam) = AccessRoleIds();
        var permissions = db.Set<RolePermission>().AsNoTracking().Where(p => direct.Contains(p.RoleId) || viaTeam.Contains(p.RoleId));
        return Stamp([await SumAsync(user, x => x.RowVersion, x => x.UpdatedAt, ct), .. await AccessSourcesAsync(ct),
            await SumAsync(permissions, x => x.RowVersion, x => x.UpdatedAt, ct)]);
    }

    /// <summary>K8-82 a5: the ids of every role the caller holds directly or through a team (queryable, one SQL each use).</summary>
    private (IQueryable<Guid> Direct, IQueryable<Guid> ViaTeam) AccessRoleIds()
    {
        var teamIds = db.Set<TeamMember>().AsNoTracking().Where(m => m.UserId == Me).Select(m => m.TeamId);
        return (db.Set<RoleAssignment>().AsNoTracking().Where(a => a.UserId == Me).Select(a => a.RoleId),
            db.Set<TeamRoleAssignment>().AsNoTracking().Where(a => teamIds.Contains(a.TeamId)).Select(a => a.RoleId));
    }

    /// <summary>
    /// K8-82 a5: the rows the caller's grants (permissions and site scope) derive from - own role assignments, team member rows, those
    /// teams, the teams' role assignments and every role reached. Soft-delete only, so each change raises the sum; never lowers it.
    /// </summary>
    private async Task<SourcePart[]> AccessSourcesAsync(CancellationToken ct)
    {
        var assignments = db.Set<RoleAssignment>().AsNoTracking().Where(a => a.UserId == Me);
        var members = db.Set<TeamMember>().AsNoTracking().Where(m => m.UserId == Me);
        var teamIds = members.Select(m => m.TeamId);
        var teams = db.Set<Team>().AsNoTracking().Where(x => teamIds.Contains(x.Id));
        var teamGrants = db.Set<TeamRoleAssignment>().AsNoTracking().Where(a => teamIds.Contains(a.TeamId));
        var (direct, viaTeam) = AccessRoleIds();
        var roles = db.Set<Role>().AsNoTracking().Where(r => direct.Contains(r.Id) || viaTeam.Contains(r.Id));
        return
        [
            await SumAsync(assignments, x => x.RowVersion, x => x.UpdatedAt, ct), await SumAsync(members, x => x.RowVersion, x => x.UpdatedAt, ct),
            await SumAsync(teams, x => x.RowVersion, x => x.UpdatedAt, ct), await SumAsync(teamGrants, x => x.RowVersion, x => x.UpdatedAt, ct),
            await SumAsync(roles, x => x.RowVersion, x => x.UpdatedAt, ct),
        ];
    }

    /// <summary>signature_settings: part11 from rule workorders.signature; workstation = the CALLING device's mode; the stamp of the device row and the rule rows.</summary>
    public async Task<(bool Part11, bool Workstation, LookupStamp Stamp)> SignatureSettingsAsync(Guid deviceId, CancellationToken ct = default)
    {
        var part11 = (await rules.TryGetAsync(RuleSets.WorkOrderSignature, RuleSets.SignaturePart11Enabled, null, ct))?.Bool ?? false;
        var mode = await db.Set<MobileDevice>().AsNoTracking().Where(d => d.Id == deviceId).Select(d => d.Mode).SingleOrDefaultAsync(ct);
        var device = db.Set<MobileDevice>().AsNoTracking().Where(d => d.Id == deviceId);
        var sets = db.Set<RuleSet>().AsNoTracking().Where(r => r.Name == RuleSets.WorkOrderSignature);
        var setIds = sets.Select(r => r.Id);
        var values = db.Set<RuleValue>().AsNoTracking().Where(v => setIds.Contains(v.RuleSetId));
        return (part11, mode == "workstation", Stamp(await SumAsync(device, x => x.RowVersion, x => x.UpdatedAt, ct),
            await SumAsync(sets, x => x.RowVersion, x => x.UpdatedAt, ct), await SumAsync(values, x => x.RowVersion, x => x.UpdatedAt, ct)));
    }

    /// <summary>
    /// wo_lookups (K8-71): EVERY value of the served lists (active or not, so a value leaving the list still raises the sum), the
    /// locations, and the caller's grant sources (their site scope). K8-82 a5: the locations summed are ALL of the organization's
    /// (not only the served sites'), so a site leaving the caller's scope never LOWERS the stamp - the grant change raises it; the
    /// grant sources include the team-derived ones (<see cref="AccessSourcesAsync"/>).
    /// </summary>
    public async Task<LookupStamp> LookupStampAsync(IReadOnlyCollection<Guid> listValueIds, CancellationToken ct = default)
    {
        var listIds = db.Set<ConfigListValue>().AsNoTracking().Where(v => listValueIds.Contains(v.Id)).Select(v => v.ListId);
        var values = db.Set<ConfigListValue>().AsNoTracking().Where(v => listIds.Contains(v.ListId));
        var locations = db.Set<LocationNode>().AsNoTracking(); // the tenant scope: this organization's rows only
        return Stamp([await SumAsync(values, x => x.RowVersion, x => x.UpdatedAt, ct), await SumAsync(locations, x => x.RowVersion, x => x.UpdatedAt, ct),
            .. await AccessSourcesAsync(ct)]);
    }

    private static DateTimeOffset Newest(params DateTimeOffset?[] stamps) =>
        stamps.Where(x => x is not null).Select(x => x!.Value).DefaultIfEmpty(StampEpoch).Max();
}
