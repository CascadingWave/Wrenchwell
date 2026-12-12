using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.RequestStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// GET /requests/{id}/duplicates (WRQ-15; spec 8.3; contract F42): the open requests and open work orders the caller may see
/// on the same asset, or at the same location (and of the same category when set), inside requests.duplicate_window_days,
/// whose text overlaps by at least requests.duplicate_min_score (<see cref="DuplicateScorer"/>). Requests are filtered like
/// the queue (all in scope for a reviewer, own for anyone else); work orders by work_orders.view.
/// </summary>
public sealed class RequestDuplicates(AppDbContext db, RequestGate gate, WorkAccess access, RuleLookup rules, IClock clock)
{
    private static readonly string[] Open = [.. S.Open.Where(s => s != S.AwaitingConfirmation)];

    public async Task<IReadOnlyList<DuplicateSuggestion>> ForAsync(Guid id, CancellationToken ct = default)
    {
        var r = await gate.VisibleAsync(id, track: false, ct);
        var window = await rules.IntAsync(RuleSets.RequestsTriage, "requests.duplicate_window_days", ct);
        var minScore = (double)((await rules.GetAsync(RuleSets.RequestsTriage, "requests.duplicate_min_score", null, ct)).Number ?? 1m);
        var now = clock.UtcNow;
        var since = now.AddDays(-window);

        var requestSites = await access.SitesAsync(Areas.Requests, Actions.View, ct);
        var allSites = await gate.SeesAllSitesAsync(ct); // CSE-4 (F146): every request only at the sites where the caller sees all
        var me = gate.Me;
        var rq = db.Set<WorkRequest>().AsNoTracking()
            .Where(x => x.Id != r.Id && Open.Contains(x.Status) && x.SubmittedAt >= since && ((r.AssetId != null && x.AssetId == r.AssetId) || x.LocationId == r.LocationId));
        if (requestSites is not null) rq = rq.Where(x => requestSites.Contains(x.SiteId));
        if (allSites is not null) rq = rq.Where(x => allSites.Contains(x.SiteId) || x.RequesterUserId == me);
        var requests = await rq.Select(x => new { x.Id, x.ReferenceCode, x.Status, x.AssetId, x.LocationId, x.CategoryId, x.Description, x.SubmittedAt }).ToListAsync(ct);

        var orderSites = await access.SitesAsync(Areas.WorkOrders, Actions.View, ct);
        var wq = from w in db.Set<WorkOrder>().AsNoTracking()
                 where w.CreatedAt >= since && w.Status != WorkOrderStatuses.Closed && w.Status != WorkOrderStatuses.Cancelled && w.Status != WorkOrderStatuses.Declined
                       && w.Status != WorkOrderStatuses.Completed
                 select w;
        if (orderSites is not null) wq = wq.Where(w => orderSites.Contains(w.SiteId));
        var orders = await (from w in wq
                            let onProbeAsset = r.AssetId != null && db.Set<WorkOrderAsset>().Any(l => l.WorkOrderId == w.Id && l.AssetId == r.AssetId)
                            let first = db.Set<WorkOrderAsset>().Where(l => l.WorkOrderId == w.Id).OrderBy(l => l.Sequence).Select(l => (Guid?)l.AssetId).FirstOrDefault()
                            where w.LocationId == r.LocationId || onProbeAsset
                            select new { w.Id, w.Number, w.Title, w.Description, w.Status, w.LocationId, w.CreatedAt, Asset = onProbeAsset ? r.AssetId : first }).ToListAsync(ct);

        var candidates = requests.Select(x => new DuplicateCandidate(x.Id, "request", x.AssetId, x.LocationId, x.CategoryId, x.Description, x.SubmittedAt))
            .Concat(orders.Select(w => new DuplicateCandidate(w.Id, "work_order", w.Asset, w.LocationId, null,
                $"{w.Title} {w.Description}", w.CreatedAt)))
            .ToList();
        var matches = DuplicateScorer.Match(new DuplicateProbe(r.Id, r.AssetId, r.LocationId, r.CategoryId, r.Description), candidates, window, minScore, now);
        return [.. matches.Select(m =>
        {
            if (m.Candidate.Kind == "request")
            {
                var x = requests.First(q => q.Id == m.Candidate.Id);
                return new DuplicateSuggestion("request", x.Id, RequestReferenceCodes.Display(x.ReferenceCode), Short(x.Description), x.Status, x.AssetId, x.LocationId, m.Score, x.SubmittedAt);
            }

            var w = orders.First(o => o.Id == m.Candidate.Id);
            return new DuplicateSuggestion("work_order", w.Id, w.Number, w.Title, w.Status, w.Asset, w.LocationId, m.Score, w.CreatedAt);
        })];
    }

    private const int TitleMax = 120;

    private static string Short(string s) => s.Length <= TitleMax ? s : s[..TitleMax] + "...";
}

/// <summary>
/// Merged requests on the asset history (WRQ-07-AC1; spec 8.3): a request linked as a duplicate shows on its asset's
/// timeline with its reference and the request or work order it was merged into. Event type "request_duplicate".
/// </summary>
public sealed class RequestDuplicateTimelineSource(AppDbContext db) : ITimelineSource
{
    public const string Type = "request_duplicate";

    public string EventType => Type;

    private sealed class Row
    {
        public Guid Id { get; set; }
        public Guid AssetId { get; set; }
        public string ReferenceCode { get; set; } = string.Empty;
        public DateTimeOffset At { get; set; }
        public DateTimeOffset RecordedAt { get; set; }
        public Guid? ActorId { get; set; }
        public Guid LocationId { get; set; }
        public string? Target { get; set; }
        public string? TargetRequest { get; set; }
    }

    public async Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope s, int take, CancellationToken ct = default)
    {
        var scope = s.SubjectKind == "asset" ? "r.asset_id = ANY(@assets)" : "r.location_id = ANY(@locs)";
        var sql = $"""
            SELECT r.id AS "Id", r.asset_id AS "AssetId", r.reference_code AS "ReferenceCode", h.occurred_at AS "At", h.recorded_at AS "RecordedAt",
                   h.actor_user_id AS "ActorId", r.location_id AS "LocationId",
                   (SELECT w.number FROM app.work_order w WHERE w.org_id = r.org_id AND w.id = r.duplicate_of_work_order_id) AS "Target",
                   (SELECT t.reference_code FROM app.work_request t WHERE t.org_id = r.org_id AND t.id = r.duplicate_of_request_id) AS "TargetRequest"
            FROM app.work_request r
            JOIN LATERAL (SELECT x.occurred_at, x.recorded_at, x.actor_user_id FROM app.request_status_history x
                          WHERE x.org_id = r.org_id AND x.request_id = r.id AND x.to_status = 'duplicate' ORDER BY x.recorded_at DESC LIMIT 1) h ON true
            WHERE r.org_id = @org AND r.status = 'duplicate' AND r.asset_id IS NOT NULL AND {scope}
              AND (@from::timestamptz IS NULL OR h.occurred_at >= @from) AND (@to::timestamptz IS NULL OR h.occurred_at < @to)
              AND (@allsites OR r.site_id = ANY(@sites))
            ORDER BY h.occurred_at DESC
            LIMIT @take
            """;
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
        var rows = await db.Database.SqlQueryRaw<Row>(sql, p).ToListAsync(ct);
        return [.. rows.Select(x => new TimelineEvent(EventType, x.At, x.RecordedAt, x.ActorId, null,
            $"Request {RequestReferenceCodes.Display(x.ReferenceCode)} linked as a duplicate of "
                + (x.Target is { } wo ? $"work order {wo}" : x.TargetRequest is { } tr ? $"request {RequestReferenceCodes.Display(tr)}" : "another record"),
            $"request:{x.Id}", x.LocationId, x.AssetId))];
    }
}

/// <summary>
/// T25 (PEN-16 AC5): the retention engine purges spam requests; before they go each is audited requests.request.purged
/// with the purge policy and record ids (actor: the person executing the approved purge). The audit rows stay.
/// </summary>
public sealed class RequestPurgeObserver(AppDbContext db, IAuditWriter audit) : IPurgeObserver
{
    public async Task OnPurgingAsync(string recordTypeCode, IReadOnlyList<Guid> recordIds, Guid purgePolicyId, Guid purgeRecordId, CancellationToken ct = default)
    {
        if (recordTypeCode != RequestTriageService.RecordType || recordIds.Count == 0) return;
        var rows = await db.Set<WorkRequest>().AsNoTracking().Where(r => recordIds.Contains(r.Id)).Select(r => new { r.Id, r.ReferenceCode, r.SiteId, r.Status }).ToListAsync(ct);
        foreach (var r in rows)
        {
            await audit.WriteAsync(new AuditEntry(RequestEvents.Purged, RequestEntityTypes.Request, r.Id, new { status = r.Status },
                new { request_id = r.Id, reference_code = r.ReferenceCode, site_id = r.SiteId, status_from = r.Status, purge_policy_id = purgePolicyId, purge_record_id = purgeRecordId, actor_kind = "system" },
                SiteId: r.SiteId), ct);
        }
    }
}
