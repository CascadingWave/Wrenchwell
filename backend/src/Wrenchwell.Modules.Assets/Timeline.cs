using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// The timeline (AST-25, AST-03, fn-ast-rollup): resolves the scope (asset or location, this item only or everything
/// below, current tree or tree as at each event, the viewer's site scope), asks every registered
/// <see cref="ITimelineSource"/>, merges by occurred_at then recorded_at and pages. Read-only: there is no edit or
/// delete of an event anywhere (AST-25 S5).
/// </summary>
public sealed class TimelineService(AppDbContext db, AssetService assets, AssetAccess access, IAssetStructureReader structure, IEnumerable<ITimelineSource> sources,
    AssetCouplingService couplings)
{
    public Task<TimelinePage> ForAssetAsync(Guid assetId, TimelineRequest req, CancellationToken ct = default) => QueryAsync("asset", assetId, req, ct);

    public Task<TimelinePage> ForLocationAsync(Guid locationId, TimelineRequest req, CancellationToken ct = default) => QueryAsync("location", locationId, req, ct);

    private async Task<TimelinePage> QueryAsync(string kind, Guid subjectId, TimelineRequest req, CancellationToken ct)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var level = req.Level == "below" ? "below" : "self";
        var basis = req.Basis == TreeBasis.AsAtEvent ? TreeBasis.AsAtEvent : TreeBasis.Current;
        var page = Math.Max(1, req.Page);
        var size = Math.Clamp(req.PageSize, 1, 200);
        if (req.From is { } f && req.To is { } t && t < f) throw new ValidationException("to", "The end date is before the start date.");

        string label;
        string zone;
        IReadOnlyList<Guid> assetIds = [];
        IReadOnlyList<Guid> locationIds = [];
        if (kind == "asset")
        {
            var (asset, loc) = await assets.LoadAsync(subjectId, ct);
            label = $"{asset.ShortCode} {asset.Name}";
            zone = loc.SiteTimeZone;
            assetIds = level == "below"
                ? await db.Set<AssetClosure>().Where(c => c.AncestorId == subjectId).Select(c => c.DescendantId).ToListAsync(ct)
                : [subjectId];
        }
        else
        {
            var loc = await structure.LocationAsync(subjectId, ct) ?? throw new NotFoundException("Location");
            await access.EnsureVisibleAsync(Areas.Assets, loc.SiteId, "Location", ct);
            label = loc.Path;
            zone = loc.SiteTimeZone;
            locationIds = level == "below" ? await structure.LocationSubtree(subjectId).ToListAsync(ct) : [subjectId];
        }

        var from = req.From is { } fd ? await StartOfDayAsync(fd, zone, ct) : (DateTimeOffset?)null;
        var to = req.To is { } td ? await StartOfDayAsync(td.AddDays(1), zone, ct) : (DateTimeOffset?)null;
        var sites = await access.SitesAsync(Areas.Assets, Actions.View, ct);
        var scope = new TimelineScope(orgId, kind, subjectId, level == "below", basis, assetIds, locationIds, from, to, sites);

        var registered = sources.Select(s => s.EventType).Distinct().ToList();
        var chosen = sources.Where(s => string.IsNullOrWhiteSpace(req.EventType) || s.EventType == req.EventType).ToList();
        var take = page * size + 1;
        var events = new List<(TimelineEvent Event, string? Via)>();
        foreach (var s in chosen) events.AddRange((await s.ReadAsync(scope, take, ct)).Select(e => (e, (string?)null)));
        if (kind == "asset" && req.IncludeCoupled) events.AddRange(await CoupledAsync(subjectId, scope, from, to, chosen, take, ct));
        var orderedPairs = events.OrderByDescending(e => e.Event.OccurredAt).ThenByDescending(e => e.Event.RecordedAt).Skip((page - 1) * size).Take(size + 1).ToList();
        var hasMore = orderedPairs.Count > size;
        if (hasMore) orderedPairs.RemoveAt(size);
        var ordered = orderedPairs.Select(p => p.Event).ToList();
        var via = new Dictionary<TimelineEvent, string>(ReferenceEqualityComparer.Instance);
        foreach (var p in orderedPairs) if (p.Via is { } v) via[p.Event] = v;

        var subjectIds = ordered.Select(e => e.SubjectId).Distinct().ToList();
        var assetLabels = await db.Set<Asset>().Where(a => subjectIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => $"{a.ShortCode} {a.Name}", ct);
        var nodeLabels = await db.Set<LocationNode>().Where(n => subjectIds.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        var paths = await structure.PathsAsync(ordered.Where(e => e.LocationIdAtTime != null).Select(e => e.LocationIdAtTime!.Value), ct);
        var actorIds = ordered.Where(e => e.ActorId != null && e.ActorName == null).Select(e => e.ActorId!.Value).Distinct().ToList();
        var actors = await db.Set<AppUser>().Where(u => actorIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var items = ordered.Select(e => new TimelineItem(e.EventType, e.OccurredAt, e.RecordedAt,
            e.ActorName ?? (e.ActorId is { } a ? actors.GetValueOrDefault(a) : null), e.Summary, e.DetailRef, e.SubjectId,
            assetLabels.GetValueOrDefault(e.SubjectId) ?? nodeLabels.GetValueOrDefault(e.SubjectId),
            e.LocationIdAtTime is { } l && paths.TryGetValue(l, out var p) ? p.Path : null) { ViaCoupling = via.GetValueOrDefault(e) }).ToList();

        var note = kind == "asset"
            ? level == "below" ? "Tree basis: current equipment tree. Includes the components below this asset." : "This asset only."
            : basis == TreeBasis.Current
                ? (level == "below" ? "Tree basis: current tree. Includes assets now in this location and the locations below." : "Tree basis: current tree. Assets now in this location.")
                : (level == "below" ? "Tree basis: as at each event. Includes events that happened in this location or below, including assets since moved out." : "Tree basis: as at each event. Events that happened in this location.");
        return new TimelinePage(kind, subjectId, label, level, basis, note, zone, registered,
            TimelineEventTypes.Planned.Where(x => !registered.Contains(x)).ToList(), items, page, size, hasMore);
    }

    /// <summary>
    /// Run 9 R6 (PEN-41-AC1, K5 A8): the events of each coupled partner (every source) whose occurred instant lies in the coupling period, the
    /// partner's site-local days [started_on, ended_on or today], intersected with the requested window; each carries the partner's tag.
    /// </summary>
    private async Task<List<(TimelineEvent Event, string? Via)>> CoupledAsync(Guid assetId, TimelineScope own, DateTimeOffset? from, DateTimeOffset? to,
        IReadOnlyList<ITimelineSource> chosen, int take, CancellationToken ct)
    {
        var result = new List<(TimelineEvent, string?)>();
        foreach (var (partner, tag, started, ended) in await couplings.PeriodsAsync(assetId, ct))
        {
            var location = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == partner).Select(a => (Guid?)a.LocationId).SingleOrDefaultAsync(ct);
            if (location is not { } l || await structure.LocationAsync(l, ct) is not { } loc) continue;
            var start = await StartOfDayAsync(started, loc.SiteTimeZone, ct);
            DateTimeOffset? end = ended is { } e ? await StartOfDayAsync(e.AddDays(1), loc.SiteTimeZone, ct) : null;
            var windowFrom = from is { } f && f > start ? f : start;
            var windowTo = (to, end) switch { ({ } a, { } b) => a < b ? a : b, ({ } a, null) => a, (null, { } b) => b, _ => (DateTimeOffset?)null };
            if (windowTo is { } wt && wt <= windowFrom) continue;
            var scope = own with { SubjectId = partner, IncludeBelow = false, AssetIds = [partner], LocationIds = [], From = windowFrom, To = windowTo };
            foreach (var s in chosen) result.AddRange((await s.ReadAsync(scope, take, ct)).Select(ev => (ev, (string?)tag)));
        }

        return result;
    }

    private async Task<DateTimeOffset> StartOfDayAsync(DateOnly day, string zone, CancellationToken ct)
    {
        var d = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var rows = await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT ((@d)::timestamp AT TIME ZONE @z) AS \"Value\"",
            new NpgsqlParameter("d", NpgsqlDbType.Timestamp) { Value = d }, new NpgsqlParameter("z", zone)).ToListAsync(ct);
        return rows[0];
    }
}

/// <summary>A row as every SQL source returns it; the source turns it into a summary.</summary>
public sealed class TimelineRow
{
    public Guid Id { get; set; }
    public Guid SubjectId { get; set; }
    public DateTimeOffset At { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public Guid? ActorId { get; set; }
    public string? ActorName { get; set; }
    public Guid? LocationAt { get; set; }
    public string? A { get; set; }
    public string? B { get; set; }
    public string? C { get; set; }
}

/// <summary>
/// Shared SQL for the asset module's timeline sources. Text is composed only from constants; every value is a
/// parameter. Tenant RLS is the floor; each statement also filters org_id explicitly (the ceiling).
/// </summary>
public abstract class SqlTimelineSource(AppDbContext db) : ITimelineSource
{
    public abstract string EventType { get; }

    public abstract Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope scope, int take, CancellationToken ct = default);

    /// <summary>The location an asset was in at a time, derived from its completed transfers (or its current location).</summary>
    protected static string LocationAt(string assetCol, string atCol) => $"""
        COALESCE(
          (SELECT tl.to_location_id FROM app.asset_transfer tl WHERE tl.org_id = @org AND tl.asset_id = {assetCol} AND tl.status = 'completed' AND tl.effective_at <= {atCol} ORDER BY tl.effective_at DESC LIMIT 1),
          (SELECT tf.from_location_id FROM app.asset_transfer tf WHERE tf.org_id = @org AND tf.asset_id = {assetCol} AND tf.status = 'completed' AND tf.effective_at > {atCol} ORDER BY tf.effective_at ASC LIMIT 1),
          (SELECT ac.location_id FROM app.asset ac WHERE ac.org_id = @org AND ac.id = {assetCol}))
        """;

    protected static string AssetScope(TimelineScope s, string assetCol, string locAtExpr) =>
        s.SubjectKind == "asset"
            ? $"{assetCol} = ANY(@assets)"
            : s.Basis == TreeBasis.Current
                ? $"{assetCol} IN (SELECT a2.id FROM app.asset a2 WHERE a2.org_id = @org AND a2.location_id = ANY(@locs))"
                : $"({locAtExpr}) = ANY(@locs)";

    protected static string SiteScope(string locExpr) =>
        $"(@allsites OR EXISTS (SELECT 1 FROM app.location_closure sc WHERE sc.org_id = @org AND sc.descendant_id = ({locExpr}) AND sc.ancestor_id = ANY(@sites)))";

    protected static string Range(string atCol) => $"(@from::timestamptz IS NULL OR {atCol} >= @from) AND (@to::timestamptz IS NULL OR {atCol} < @to)";

    protected async Task<List<TimelineRow>> QueryAsync(string sql, TimelineScope s, int take, CancellationToken ct)
    {
        var p = new object[]
        {
            new NpgsqlParameter("org", s.OrgId),
            new NpgsqlParameter("assets", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = s.AssetIds.ToArray() },
            new NpgsqlParameter("locs", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = s.LocationIds.ToArray() },
            new NpgsqlParameter("allsites", s.AllowedSiteIds is null),
            new NpgsqlParameter("sites", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = (s.AllowedSiteIds ?? []).ToArray() },
            new NpgsqlParameter("from", NpgsqlDbType.TimestampTz) { Value = (object?)s.From ?? DBNull.Value },
            new NpgsqlParameter("to", NpgsqlDbType.TimestampTz) { Value = (object?)s.To ?? DBNull.Value },
            new NpgsqlParameter("take", take),
        };
        return await db.Database.SqlQueryRaw<TimelineRow>(sql, p).ToListAsync(ct);
    }

    protected static string Label(string? status) => status switch
    {
        AssetStatuses.InService => "In service",
        AssetStatuses.OutOfService => "Out of service",
        AssetStatuses.Standby => "Standby",
        AssetStatuses.Retired => "Retired",
        AssetStatuses.Disposed => "Disposed",
        _ => status ?? string.Empty,
    };
}

/// <summary>Status changes (app.asset_status_event): the location at the time is recorded on the event.</summary>
public sealed class StatusTimelineSource(AppDbContext db) : SqlTimelineSource(db)
{
    public override string EventType => TimelineEventTypes.StatusChange;

    public override async Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope s, int take, CancellationToken ct = default)
    {
        var sql = $"""
            SELECT e.id AS "Id", e.asset_id AS "SubjectId", e.effective_at AS "At", e.created_at AS "RecordedAt", e.created_by AS "ActorId", NULL::text AS "ActorName",
                   e.location_id_at_time AS "LocationAt", e.from_status AS "A", e.to_status AS "B",
                   CASE WHEN v.label IS NULL THEN e.reason_text WHEN e.reason_text IS NULL THEN v.label ELSE v.label || ': ' || e.reason_text END AS "C"
            FROM app.asset_status_event e
            LEFT JOIN app.config_list_value v ON v.org_id = e.org_id AND v.id = e.reason_value_id
            WHERE e.org_id = @org AND {AssetScope(s, "e.asset_id", "e.location_id_at_time")} AND {SiteScope("e.location_id_at_time")} AND {Range("e.effective_at")}
            ORDER BY e.effective_at DESC, e.created_at DESC LIMIT @take
            """;
        return (await QueryAsync(sql, s, take, ct)).Select(r => new TimelineEvent(EventType, r.At, r.RecordedAt, r.ActorId, null,
            r.A == r.B ? $"Out of service reason changed{(r.C is null ? string.Empty : $" ({r.C})")}" : $"{Label(r.B)}{(r.C is null ? string.Empty : $" ({r.C})")}",
            $"asset_status_event:{r.Id}", r.LocationAt, r.SubjectId)).ToList();
    }
}

/// <summary>Transfers (app.asset_transfer): one event when requested (at the from location) and one when completed (at the to location).</summary>
public sealed class TransferTimelineSource(AppDbContext db) : SqlTimelineSource(db)
{
    public override string EventType => TimelineEventTypes.Transfer;

    public override async Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope s, int take, CancellationToken ct = default)
    {
        var sql = $"""
            SELECT * FROM (
              SELECT t.id AS "Id", t.asset_id AS "SubjectId", t.requested_at AS "At", t.created_at AS "RecordedAt", t.requested_by AS "ActorId", NULL::text AS "ActorName",
                     t.from_location_id AS "LocationAt", 'requested' AS "A", t.status AS "B", t.reason_text AS "C"
              FROM app.asset_transfer t
              WHERE t.org_id = @org AND t.reason_text NOT LIKE 'Followed parent transfer %'
                AND {AssetScope(s, "t.asset_id", "t.from_location_id")} AND {SiteScope("t.from_location_id")} AND {Range("t.requested_at")}
              UNION ALL
              SELECT t.id, t.asset_id, t.effective_at, t.updated_at, t.updated_by, NULL::text, t.to_location_id, 'completed', t.status, t.reason_text
              FROM app.asset_transfer t
              WHERE t.org_id = @org AND t.status = 'completed'
                AND {AssetScope(s, "t.asset_id", "t.to_location_id")} AND {SiteScope("t.to_location_id")} AND {Range("t.effective_at")}
            ) x ORDER BY x."At" DESC, x."RecordedAt" DESC LIMIT @take
            """;
        var rows = await QueryAsync(sql, s, take, ct);
        var locIds = rows.Select(r => r.LocationAt).ToList();
        return rows.Select(r => new TimelineEvent(EventType, r.At, r.RecordedAt, r.ActorId, null,
            r.A == "requested" ? $"Transfer {TransferService.Reference(r.Id)} requested ({r.C})" : $"Moved by transfer {TransferService.Reference(r.Id)} ({r.C})",
            $"asset_transfer:{r.Id}", r.LocationAt, r.SubjectId)).ToList();
    }
}

/// <summary>Tag changes (app.asset_tag_history): old tags stay findable and their history is shown.</summary>
public sealed class TagTimelineSource(AppDbContext db) : SqlTimelineSource(db)
{
    public override string EventType => TimelineEventTypes.TagChange;

    public override async Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope s, int take, CancellationToken ct = default)
    {
        var loc = LocationAt("h.asset_id", "h.valid_from");
        var sql = $"""
            SELECT h.id AS "Id", h.asset_id AS "SubjectId", h.valid_from AS "At", h.created_at AS "RecordedAt", h.created_by AS "ActorId", NULL::text AS "ActorName",
                   {loc} AS "LocationAt", h.tag AS "A", h.change_reason AS "B", NULL::text AS "C"
            FROM app.asset_tag_history h
            WHERE h.org_id = @org AND {AssetScope(s, "h.asset_id", loc)} AND {SiteScope(loc)} AND {Range("h.valid_from")}
            ORDER BY h.valid_from DESC, h.created_at DESC LIMIT @take
            """;
        return (await QueryAsync(sql, s, take, ct)).Select(r => new TimelineEvent(EventType, r.At, r.RecordedAt, r.ActorId, null,
            r.B == "Created" ? $"Tagged {r.A}" : $"Tag changed to {r.A} ({r.B})", $"asset_tag_history:{r.Id}", r.LocationAt, r.SubjectId)).ToList();
    }
}

/// <summary>Location moves (app.location_move, owned by the Locations module and read here): moves of the asset's location or any location above it, or of nodes in the location subtree.</summary>
public sealed class LocationMoveTimelineSource(AppDbContext db) : SqlTimelineSource(db)
{
    public override string EventType => TimelineEventTypes.LocationMove;

    public override async Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope s, int take, CancellationToken ct = default)
    {
        var scope = s.SubjectKind == "asset"
            ? "m.location_node_id IN (SELECT lc.ancestor_id FROM app.location_closure lc WHERE lc.org_id = @org AND lc.descendant_id IN (SELECT a.location_id FROM app.asset a WHERE a.org_id = @org AND a.id = ANY(@assets)))"
            : "m.location_node_id = ANY(@locs)";
        var sql = $"""
            SELECT m.id AS "Id", m.location_node_id AS "SubjectId", m.moved_at AS "At", m.created_at AS "RecordedAt", m.created_by AS "ActorId", NULL::text AS "ActorName",
                   m.location_node_id AS "LocationAt", n.name AS "A", pp.name || ' to ' || np.name AS "B", m.reason AS "C"
            FROM app.location_move m
            JOIN app.location_node n ON n.org_id = m.org_id AND n.id = m.location_node_id
            JOIN app.location_node pp ON pp.org_id = m.org_id AND pp.id = m.previous_parent_id
            JOIN app.location_node np ON np.org_id = m.org_id AND np.id = m.new_parent_id
            WHERE m.org_id = @org AND {scope} AND {SiteScope("m.location_node_id")} AND {Range("m.moved_at")}
            ORDER BY m.moved_at DESC, m.created_at DESC LIMIT @take
            """;
        return (await QueryAsync(sql, s, take, ct)).Select(r => new TimelineEvent(EventType, r.At, r.RecordedAt, r.ActorId, null,
            $"{r.A} moved from {r.B} ({r.C})", $"location_move:{r.Id}", r.LocationAt, r.SubjectId)).ToList();
    }
}

/// <summary>Other audited changes of the asset (created, edited, flags, rate, restriction): the audit trail is the source. Changes made by an import batch are the "import" source's events (R5a), so they are not listed twice.</summary>
public sealed class AuditTimelineSource(AppDbContext db) : SqlTimelineSource(db)
{
    public override string EventType => TimelineEventTypes.AssetChange;

    // covered by their own sources
    private const string Excluded = "'asset.status_changed','asset.out_of_service_reason_changed','asset.retired','asset.reactivated','asset.disposed','asset.tag_changed','asset.moved'";

    public override async Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope s, int take, CancellationToken ct = default)
    {
        var loc = LocationAt("e.entity_id", "e.occurred_at");
        var sql = $"""
            SELECT e.id AS "Id", e.entity_id AS "SubjectId", e.occurred_at AS "At", e.occurred_at AS "RecordedAt", e.actor_id AS "ActorId", e.actor_name AS "ActorName",
                   {loc} AS "LocationAt", e.action AS "A", e.field_name AS "B", e.reason AS "C"
            FROM audit.audit_event e
            WHERE e.org_id = @org AND e.entity_type = 'asset' AND e.action NOT IN ({Excluded}) AND e.source <> 'import_batch'
              AND {AssetScope(s, "e.entity_id", loc)} AND {SiteScope(loc)} AND {Range("e.occurred_at")}
            ORDER BY e.occurred_at DESC, e.seq DESC LIMIT @take
            """;
        return (await QueryAsync(sql, s, take, ct)).Select(r => new TimelineEvent(EventType, r.At, r.RecordedAt, r.ActorId, r.ActorName,
            Describe(r.A), $"audit_event:{r.Id}", r.LocationAt, r.SubjectId)).ToList();
    }

    private static string Describe(string? action) => action switch
    {
        "asset.created" => "Asset created",
        "asset.updated" => "Asset details changed",
        "asset.pack_flag_set" => "Pack flag set",
        "asset.pack_flag_cleared" => "Pack flag cleared",
        "asset.downtime_rate_set" => "Downtime cost rate set",
        _ => action ?? "Change",
    };
}
