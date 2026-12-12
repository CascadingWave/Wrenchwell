using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Wrenchwell.Data;
using Wrenchwell.Modules.Assets.Contracts;

namespace Wrenchwell.Modules.Imports;

/// <summary>
/// Timeline source "import" (AST-25, AST-08): an asset created or updated by a committed import batch (an undone
/// batch keeps its history). The event time is the commit time; the location at the time comes from the asset's
/// completed transfers, as for the asset module's own sources. Text composed from constants; values are parameters.
/// </summary>
public sealed class ImportTimelineSource(AppDbContext db) : ITimelineSource
{
    public string EventType => TimelineEventTypes.Import;

    private const string LocationAt = """
        COALESCE(
          (SELECT tl.to_location_id FROM app.asset_transfer tl WHERE tl.org_id = @org AND tl.asset_id = r.target_record_id AND tl.status = 'completed' AND tl.effective_at <= b.committed_at ORDER BY tl.effective_at DESC LIMIT 1),
          (SELECT tf.from_location_id FROM app.asset_transfer tf WHERE tf.org_id = @org AND tf.asset_id = r.target_record_id AND tf.status = 'completed' AND tf.effective_at > b.committed_at ORDER BY tf.effective_at ASC LIMIT 1),
          (SELECT ac.location_id FROM app.asset ac WHERE ac.org_id = @org AND ac.id = r.target_record_id))
        """;

    public async Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope s, int take, CancellationToken ct = default)
    {
        var scope = s.SubjectKind == "asset"
            ? "r.target_record_id = ANY(@assets)"
            : s.Basis == TreeBasis.Current
                ? "r.target_record_id IN (SELECT a2.id FROM app.asset a2 WHERE a2.org_id = @org AND a2.location_id = ANY(@locs))"
                : $"({LocationAt}) = ANY(@locs)";
        var sql = $"""
            SELECT r.id AS "Id", r.target_record_id AS "SubjectId", b.committed_at AS "At", r.updated_at AS "RecordedAt", b.committed_by AS "ActorId",
                   {LocationAt} AS "LocationAt", r.outcome AS "Outcome", b.batch_number AS "BatchNumber", b.id AS "BatchId"
            FROM app.import_row_result r
            JOIN app.import_batch b ON b.org_id = r.org_id AND b.id = r.batch_id
            WHERE r.org_id = @org AND b.status IN ('committed', 'undone') AND r.target_record_type = 'asset' AND r.outcome IN ('created', 'updated')
              AND {scope}
              AND (@allsites OR EXISTS (SELECT 1 FROM app.location_closure sc WHERE sc.org_id = @org AND sc.descendant_id = ({LocationAt}) AND sc.ancestor_id = ANY(@sites)))
              AND (@from::timestamptz IS NULL OR b.committed_at >= @from) AND (@to::timestamptz IS NULL OR b.committed_at < @to)
            ORDER BY b.committed_at DESC, r.row_number DESC LIMIT @take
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
        var rows = await db.Database.SqlQueryRaw<ImportTimelineRow>(sql, p).ToListAsync(ct);
        return rows.Select(r => new TimelineEvent(EventType, r.At, r.RecordedAt, r.ActorId, null,
            r.Outcome == "created" ? $"Created by import {r.BatchNumber}" : $"Updated by import {r.BatchNumber}",
            $"import_batch:{r.BatchId}", r.LocationAt, r.SubjectId)).ToList();
    }
}

public sealed class ImportTimelineRow
{
    public Guid Id { get; set; }
    public Guid SubjectId { get; set; }
    public DateTimeOffset At { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public Guid? ActorId { get; set; }
    public Guid? LocationAt { get; set; }
    public string Outcome { get; set; } = string.Empty;
    public string BatchNumber { get; set; } = string.Empty;
    public Guid BatchId { get; set; }
}
