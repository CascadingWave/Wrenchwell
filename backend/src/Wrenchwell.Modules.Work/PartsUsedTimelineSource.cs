using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Wrenchwell.Data;
using Wrenchwell.Modules.Assets.Contracts;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 15 R5 (FDA-09-AC1, spec Pack D R5 4.3 "the issued part on the timeline"): the parts issued from stock to a work order on the asset
/// timeline (the planned parts_used source): one row per issue ledger row, on the asset the issue names, else on each live asset line of the
/// order, dated by its recorded time; the summary names the order, the quantity as entered and the part. Scope, date range and the viewer's site
/// scope are applied here (the source contract); org_id is filtered explicitly too. Generic: no pack is named.
/// </summary>
public sealed class PartsUsedTimelineSource(AppDbContext db) : ITimelineSource
{
    public string EventType => TimelineEventTypes.PartsUsed;

    public async Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope s, int take, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(s);
        var scope = s.SubjectKind == "asset" ? "coalesce(st.asset_id, l.asset_id) = ANY(@assets)" : "w.location_id = ANY(@locs)";
        var sql = $"""
            SELECT st.id AS "TransactionId", w.id AS "WorkOrderId", coalesce(st.asset_id, l.asset_id) AS "AssetId", w.number AS "Number", p.part_number AS "PartNumber",
                   p.description AS "Description", st.entered_quantity AS "Quantity", st.recorded_at AS "RecordedAt", st.actor_user_id AS "ActorId", w.location_id AS "LocationId"
            FROM app.stock_transaction st
            JOIN app.work_order w ON w.org_id = st.org_id AND w.id = st.work_order_id
            JOIN app.part p ON p.org_id = st.org_id AND p.id = st.part_id
            LEFT JOIN app.work_order_asset l ON l.org_id = w.org_id AND l.work_order_id = w.id AND l.removed_at IS NULL AND st.asset_id IS NULL
            WHERE st.org_id = @org AND st.kind = 'issue' AND {scope}
              AND (@from::timestamptz IS NULL OR st.recorded_at >= @from) AND (@to::timestamptz IS NULL OR st.recorded_at < @to)
              AND (@allsites OR w.site_id = ANY(@sites))
            ORDER BY st.recorded_at DESC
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
        var rows = await db.Database.SqlQueryRaw<PartsUsedTimelineRow>(sql, p).ToListAsync(ct);
        return [.. rows.Where(r => r.AssetId is not null).Select(r => new TimelineEvent(EventType, r.RecordedAt, r.RecordedAt, r.ActorId, null,
            $"{r.Number}: issued {r.Quantity.ToString("0.####", CultureInfo.InvariantCulture)} of {r.PartNumber} {r.Description}", $"work_order:{r.WorkOrderId}", r.LocationId, r.AssetId!.Value))];
    }
}

public sealed class PartsUsedTimelineRow
{
    public Guid TransactionId { get; set; }
    public Guid WorkOrderId { get; set; }
    public Guid? AssetId { get; set; }
    public string Number { get; set; } = string.Empty;
    public string PartNumber { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public Guid? ActorId { get; set; }
    public Guid? LocationId { get; set; }
}
