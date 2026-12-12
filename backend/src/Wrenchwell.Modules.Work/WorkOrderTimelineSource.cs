using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Wrenchwell.Data;
using Wrenchwell.Modules.Assets.Contracts;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 13 R3 (FL7, FLT-19 AC2; spec 4): the completed work orders on the asset timeline, dated by the completion's occurred-at (WOM-42: a late
/// entry shows when the work happened, its recorded-at apart) with the values of the order's pack-provisioned fields (the nature) in the
/// summary. Scope, date range and the viewer's site scope are applied here, as the source contract asks; org_id is filtered explicitly too.
/// Run 13 fix round 2 (B4): a line removed from the order (removed_at) puts no row on that asset's timeline.
/// </summary>
public sealed class WorkOrderTimelineSource(AppDbContext db) : ITimelineSource
{
    public string EventType => TimelineEventTypes.WorkOrder;

    public async Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope s, int take, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(s);
        var scope = s.SubjectKind == "asset" ? "l.asset_id = ANY(@assets)" : "w.location_id = ANY(@locs)";
        var sql = $"""
            WITH done AS (
              SELECT DISTINCT ON (e.work_order_id) e.work_order_id, e.occurred_at, e.recorded_at, e.actor_user_id
              FROM app.work_order_status_event e
              WHERE e.org_id = @org AND e.to_status = 'completed'
              ORDER BY e.work_order_id, e.recorded_at DESC
            )
            SELECT w.id AS "WorkOrderId", l.asset_id AS "AssetId", w.number AS "Number", w.title AS "Title", d.occurred_at AS "OccurredAt", d.recorded_at AS "RecordedAt",
                   d.actor_user_id AS "ActorId", w.location_id AS "LocationId",
                   (SELECT string_agg(cd.label || ': ' || cv.value_text, ', ' ORDER BY cd.label) FROM app.custom_field_value cv
                      JOIN app.custom_field_definition cd ON cd.org_id = cv.org_id AND cd.id = cv.definition_id
                    WHERE cv.org_id = w.org_id AND cv.record_type = 'work_order' AND cv.record_id = w.id AND cd.pack_item_code IS NOT NULL AND cv.value_text IS NOT NULL) AS "Packed"
            FROM done d
            JOIN app.work_order w ON w.org_id = @org AND w.id = d.work_order_id
            JOIN app.work_order_asset l ON l.org_id = w.org_id AND l.work_order_id = w.id AND l.removed_at IS NULL
            WHERE {scope}
              AND (@from::timestamptz IS NULL OR d.occurred_at >= @from) AND (@to::timestamptz IS NULL OR d.occurred_at < @to)
              AND (@allsites OR w.site_id = ANY(@sites))
            ORDER BY d.occurred_at DESC, d.recorded_at DESC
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
        var rows = await db.Database.SqlQueryRaw<WorkOrderTimelineRow>(sql, p).ToListAsync(ct);
        return [.. rows.Select(r => new TimelineEvent(EventType, r.OccurredAt, r.RecordedAt, r.ActorId, null,
            $"{r.Number} {r.Title}: completed" + (r.Packed is { Length: > 0 } packed ? $" ({packed})" : string.Empty), $"work_order:{r.WorkOrderId}", r.LocationId, r.AssetId))];
    }
}

public sealed class WorkOrderTimelineRow
{
    public Guid WorkOrderId { get; set; }
    public Guid AssetId { get; set; }
    public string Number { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public Guid? ActorId { get; set; }
    public Guid? LocationId { get; set; }
    public string? Packed { get; set; }
}
