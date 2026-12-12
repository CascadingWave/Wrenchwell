using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Wrenchwell.Data;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Meters.Contracts;

namespace Wrenchwell.Modules.Meters;

/// <summary>
/// Meter readings on the asset timeline (AST-25 S1): collapsed to one event per meter per day, the day taken in the
/// asset's site time zone. Only counted readings are aggregated (superseded and flagged ones are left out). The event
/// time is the day's latest reading; the summary gives the number of readings, the latest value and, for a cumulative
/// meter, the day's usage. Scope, date range and the viewer's site scope are applied here, as the source contract asks.
/// </summary>
public sealed class MeterReadingTimelineSource(AppDbContext db) : ITimelineSource
{
    public string EventType => TimelineEventTypes.MeterReading;

    // the location an asset was in at a time, from its completed transfers (or its current location)
    private const string LocationAt = """
        COALESCE(
          (SELECT tl.to_location_id FROM app.asset_transfer tl WHERE tl.org_id = @org AND tl.asset_id = x.asset_id AND tl.status = 'completed' AND tl.effective_at <= x.last_at ORDER BY tl.effective_at DESC LIMIT 1),
          (SELECT tf.from_location_id FROM app.asset_transfer tf WHERE tf.org_id = @org AND tf.asset_id = x.asset_id AND tf.status = 'completed' AND tf.effective_at > x.last_at ORDER BY tf.effective_at ASC LIMIT 1),
          (SELECT ac.location_id FROM app.asset ac WHERE ac.org_id = @org AND ac.id = x.asset_id))
        """;

    public async Task<IReadOnlyList<TimelineEvent>> ReadAsync(TimelineScope s, int take, CancellationToken ct = default)
    {
        var assetScope = s.SubjectKind == "asset"
            ? "a.id = ANY(@assets)"
            : s.Basis == TreeBasis.Current ? "a.location_id = ANY(@locs)" : "true";
        var locationFilter = s.SubjectKind == "location" && s.Basis == TreeBasis.AsAtEvent ? "y.loc_at = ANY(@locs)" : "true";
        var sql = $"""
            WITH m AS (
              SELECT mt.id, mt.name, mt.kind, mt.asset_id, st.time_zone AS zone, u.label AS unit
              FROM app.meter mt
              JOIN app.asset a ON a.org_id = mt.org_id AND a.id = mt.asset_id
              JOIN app.location_closure lc ON lc.org_id = a.org_id AND lc.descendant_id = a.location_id
              JOIN app.site st ON st.org_id = lc.org_id AND st.id = lc.ancestor_id
              JOIN app.config_list_value u ON u.org_id = mt.org_id AND u.id = mt.unit_value_id
              WHERE mt.org_id = @org AND {assetScope}
            ), counted AS (
              SELECT m.id AS meter_id, m.asset_id, m.name, m.kind, m.unit, m.zone, r.observed_at, r.received_at, r.value, r.created_by,
                     e.starting_offset + r.value AS lifetime
              FROM m
              JOIN app.meter_reading r ON r.org_id = @org AND r.meter_id = m.id
              JOIN app.meter_epoch e ON e.org_id = r.org_id AND e.id = r.meter_epoch_id
              WHERE {MeterHistoryService.CountedPredicate}
            ), days AS (
              SELECT meter_id, asset_id, name, kind, unit, (observed_at AT TIME ZONE zone)::date AS day,
                     count(*)::int AS readings, min(value) AS min_v, max(value) AS max_v,
                     max(observed_at) AS last_at, max(received_at) AS recorded_at,
                     (array_agg(value ORDER BY observed_at DESC, received_at DESC))[1] AS last_v,
                     (array_agg(lifetime ORDER BY observed_at DESC, received_at DESC))[1] AS last_life,
                     (array_agg(created_by ORDER BY observed_at DESC, received_at DESC))[1] AS actor
              FROM counted GROUP BY meter_id, asset_id, name, kind, unit, (observed_at AT TIME ZONE zone)::date
            ), x AS (
              SELECT d.*, d.last_life - lag(d.last_life) OVER (PARTITION BY d.meter_id ORDER BY d.day) AS usage FROM days d
            ), y AS (
              SELECT x.*, {LocationAt} AS loc_at FROM x
              WHERE (@from::timestamptz IS NULL OR x.last_at >= @from) AND (@to::timestamptz IS NULL OR x.last_at < @to)
            )
            SELECT y.meter_id AS "MeterId", y.asset_id AS "AssetId", y.name AS "Name", y.kind AS "Kind", y.unit AS "Unit", y.day AS "Day", y.readings AS "Readings",
                   y.min_v AS "Min", y.max_v AS "Max", y.last_v AS "Last", y.usage AS "Usage", y.last_at AS "LastAt", y.recorded_at AS "RecordedAt",
                   y.actor AS "ActorId", y.loc_at AS "LocationAt"
            FROM y
            WHERE {locationFilter}
              AND (@allsites OR EXISTS (SELECT 1 FROM app.location_closure sc WHERE sc.org_id = @org AND sc.descendant_id = y.loc_at AND sc.ancestor_id = ANY(@sites)))
            ORDER BY y.last_at DESC, y.recorded_at DESC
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
        var rows = await db.Database.SqlQueryRaw<MeterDayRow>(sql, p).ToListAsync(ct);
        return rows.Select(r => new TimelineEvent(EventType, r.LastAt, r.RecordedAt, r.ActorId, null, Summary(r),
            $"meter_day:{r.MeterId}:{r.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}", r.LocationAt, r.AssetId)).ToList();
    }

    public static string Summary(MeterDayRow r)
    {
        var count = r.Readings == 1 ? "1 reading" : $"{r.Readings} readings";
        if (r.Kind == MeterKinds.Cumulative)
        {
            var usage = r.Usage is { } u ? $", +{ReadingRules.Format(u)} {r.Unit} in the day" : string.Empty;
            return $"{r.Name}: {count}, latest {ReadingRules.Format(r.Last)} {r.Unit}{usage}";
        }

        return r.Readings == 1
            ? $"{r.Name}: {count}, {ReadingRules.Format(r.Last)} {r.Unit}"
            : $"{r.Name}: {count}, {ReadingRules.Format(r.Min)} to {ReadingRules.Format(r.Max)} {r.Unit}, latest {ReadingRules.Format(r.Last)} {r.Unit}";
    }
}

public sealed class MeterDayRow
{
    public Guid MeterId { get; set; }
    public Guid AssetId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public DateOnly Day { get; set; }
    public int Readings { get; set; }
    public decimal Min { get; set; }
    public decimal Max { get; set; }
    public decimal Last { get; set; }
    public decimal? Usage { get; set; }
    public DateTimeOffset LastAt { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public Guid? ActorId { get; set; }
    public Guid? LocationAt { get; set; }
}
