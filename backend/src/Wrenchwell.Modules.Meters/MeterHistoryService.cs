using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Wrenchwell.Data;
using Wrenchwell.Modules.Meters.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Meters;

/// <summary>
/// The readings history of one meter (AST-22 "history"): every reading as stored (including superseded and flagged
/// ones, marked), paged server-side (Standards Guide #3), and daily aggregates of the counted readings in the site's
/// time zone (C5). Deltas and usage are derived at read time in observed order, so an out-of-order reading recomputes
/// them by construction (AST-22 S4). Lifetime = epoch starting offset + register value, so totals continue across
/// rollovers and replacements (AST-22 S6). SQL text is constant; every value is a parameter; org_id is filtered
/// explicitly on top of RLS.
/// </summary>
public sealed class MeterHistoryService(AppDbContext db, MeterAccess access)
{
    // a reading counts when it is neither superseded nor flagged decrease, conflict or outlier (K75)
    internal const string CountedPredicate = """
        NOT (r.flags && ARRAY['decrease','conflict','outlier']::text[])
        AND NOT EXISTS (SELECT 1 FROM app.meter_reading s WHERE s.org_id = r.org_id AND s.supersedes_reading_id = r.id)
        """;

    /// <summary>
    /// Server sort (UX1 contract E) of the raw-SQL history lists: each whitelisted key maps to a constant ORDER BY fragment
    /// (the request text never reaches the SQL); every order ends with a unique tiebreaker.
    /// </summary>
    private static readonly Dictionary<string, string> ReadingOrder = new(StringComparer.Ordinal)
    {
        ["observedAt"] = "r.observed_at {0}, r.received_at {0}", ["receivedAt"] = "r.received_at {0}", ["value"] = "r.value {0}", ["source"] = "r.source {0}",
    };

    private static readonly Dictionary<string, string> DailyOrder = new(StringComparer.Ordinal)
    {
        ["day"] = "day {0}", ["readings"] = "readings {0}", ["min"] = "min_v {0}", ["max"] = "max_v {0}", ["usage"] = "usage {0}",
    };

    private static string OrderBy(Dictionary<string, string> keys, SortRequest? sort, string fallback, string tiebreak) =>
        ListSort.Parse(sort, keys.Keys) is { } p ? string.Format(System.Globalization.CultureInfo.InvariantCulture, keys[p.Key], p.Descending ? "DESC" : "ASC") + ", " + tiebreak : fallback;

    public async Task<ReadingPage> ReadingsAsync(Guid meterId, ReadingQuery q, CancellationToken ct = default)
    {
        var (meter, asset) = await access.MeterAsync(meterId, ct);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (q.From is { } f && q.To is { } t && t < f) throw new ValidationException("to", "The end date is before the start date.");
        var page = Math.Max(1, q.Page);
        var size = Math.Clamp(q.PageSize, 1, 200);
        var order = OrderBy(ReadingOrder, q.Sort, "r.observed_at DESC, r.received_at DESC", "r.id ASC");
        var range = """
            (@from::date IS NULL OR r.observed_at >= (@from::date::timestamp AT TIME ZONE @zone))
            AND (@to::date IS NULL OR r.observed_at < ((@to::date + 1)::timestamp AT TIME ZONE @zone))
            """;
        var countSql = $"""
            SELECT count(*)::int AS "Value" FROM app.meter_reading r WHERE r.org_id = @org AND r.meter_id = @meter AND {range}
            """;
        var total = (await db.Database.SqlQueryRaw<int>(countSql, Params(orgId, meterId, asset.TimeZone, q.From, q.To, 0, 0)).ToListAsync(ct))[0];
        var pageSql = $"""
            SELECT r.id AS "Id", r.value AS "Value", e.starting_offset + r.value AS "Lifetime", r.observed_at AS "ObservedAt", r.received_at AS "ReceivedAt",
                   r.source AS "Source", r.source_ref AS "SourceRef", e.epoch_no AS "EpochNo", array_to_string(r.flags, ',') AS "Flags", r.flag_reason AS "FlagReason",
                   r.supersedes_reading_id AS "SupersedesReadingId",
                   EXISTS (SELECT 1 FROM app.meter_reading s WHERE s.org_id = r.org_id AND s.supersedes_reading_id = r.id) AS "Superseded",
                   p.lifetime AS "PrevLifetime", u.full_name AS "RecordedBy"
            FROM app.meter_reading r
            JOIN app.meter_epoch e ON e.org_id = r.org_id AND e.id = r.meter_epoch_id
            LEFT JOIN app.app_user u ON u.org_id = r.org_id AND u.id = r.created_by
            LEFT JOIN LATERAL (
              SELECT pe.starting_offset + pr.value AS lifetime
              FROM app.meter_reading pr JOIN app.meter_epoch pe ON pe.org_id = pr.org_id AND pe.id = pr.meter_epoch_id
              WHERE pr.org_id = r.org_id AND pr.meter_id = r.meter_id AND pr.observed_at < r.observed_at
                AND NOT (pr.flags && ARRAY['decrease','conflict','outlier']::text[])
                AND NOT EXISTS (SELECT 1 FROM app.meter_reading ps WHERE ps.org_id = pr.org_id AND ps.supersedes_reading_id = pr.id)
              ORDER BY pr.observed_at DESC, pr.received_at DESC LIMIT 1) p ON true
            WHERE r.org_id = @org AND r.meter_id = @meter AND {range}
            ORDER BY {order}
            LIMIT @take OFFSET @skip
            """;
        var rows = await db.Database.SqlQueryRaw<ReadingSqlRow>(pageSql, Params(orgId, meterId, asset.TimeZone, q.From, q.To, size, (page - 1) * size)).ToListAsync(ct);
        var items = rows.Select(r =>
        {
            var flags = string.IsNullOrEmpty(r.Flags) ? [] : r.Flags.Split(',');
            var needsReason = !r.Superseded && flags.Any(ReadingFlags.Blocking.Contains);
            var counted = !r.Superseded && !needsReason;
            var delta = counted && meter.Kind == MeterKinds.Cumulative && r.PrevLifetime is { } p ? r.Lifetime - p : (decimal?)null;
            return new ReadingRow(r.Id, r.Value, r.Lifetime, delta, r.ObservedAt, r.ReceivedAt, r.Source, r.SourceRef, r.EpochNo, flags, r.FlagReason,
                r.SupersedesReadingId, r.Superseded, needsReason, r.RecordedBy);
        }).ToList();
        return new ReadingPage(items, total, page, size, asset.TimeZone);
    }

    public async Task<DailyPage> DailyAsync(Guid meterId, ReadingQuery q, CancellationToken ct = default)
    {
        var (meter, asset) = await access.MeterAsync(meterId, ct);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (q.From is { } f && q.To is { } t && t < f) throw new ValidationException("to", "The end date is before the start date.");
        var page = Math.Max(1, q.Page);
        var size = Math.Clamp(q.PageSize, 1, 366);
        var order = OrderBy(DailyOrder, q.Sort, "day DESC", "day ASC");
        var unit = await db.Set<Wrenchwell.Data.Entities.ConfigListValue>().Where(v => v.Id == meter.UnitValueId).Select(v => v.Label).SingleAsync(ct);
        var dailySql = $"""
            WITH counted AS (
              SELECT r.observed_at, r.received_at, r.value, e.starting_offset + r.value AS lifetime
              FROM app.meter_reading r JOIN app.meter_epoch e ON e.org_id = r.org_id AND e.id = r.meter_epoch_id
              WHERE r.org_id = @org AND r.meter_id = @meter AND {CountedPredicate}
            ), d AS (
              SELECT (observed_at AT TIME ZONE @zone)::date AS day, observed_at, received_at, value, lifetime,
                     lifetime - lag(lifetime) OVER (ORDER BY observed_at, received_at) AS delta
              FROM counted
            ), g AS (
              SELECT day, count(*)::int AS readings, min(value) AS min_v, max(value) AS max_v, avg(value) AS avg_v,
                     (array_agg(value ORDER BY observed_at DESC, received_at DESC))[1] AS last_v,
                     (array_agg(lifetime ORDER BY observed_at DESC, received_at DESC))[1] AS last_life,
                     coalesce(sum(delta), 0) AS usage
              FROM d
              WHERE (@from::date IS NULL OR day >= @from::date) AND (@to::date IS NULL OR day <= @to::date)
              GROUP BY day
            )
            SELECT day AS "Day", readings AS "Readings", min_v AS "Min", max_v AS "Max", round(avg_v, 6) AS "Average", last_v AS "Last", last_life AS "LastLifetime",
                   usage AS "Usage", count(*) OVER ()::int AS "Total"
            FROM g ORDER BY {order} LIMIT @take OFFSET @skip
            """;
        var rows = await db.Database.SqlQueryRaw<DailySqlRow>(dailySql, Params(orgId, meterId, asset.TimeZone, q.From, q.To, size, (page - 1) * size)).ToListAsync(ct);
        var total = rows.Count > 0 ? rows[0].Total : 0;
        if (rows.Count == 0 && page > 1)
        {
            total = (await DailyAsync(meterId, q with { Page = 1, PageSize = 1 }, ct)).Total;
        }

        var items = rows.Select(r => new DailyAggregate(r.Day, r.Readings, r.Min, r.Max, r.Average, r.Last, r.LastLifetime,
            meter.Kind == MeterKinds.Cumulative ? r.Usage : 0m)).ToList();
        return new DailyPage(items, total, page, size, asset.TimeZone, meter.Kind, unit);
    }

    private static object[] Params(Guid org, Guid meter, string zone, DateOnly? from, DateOnly? to, int take, int skip) =>
    [
        new NpgsqlParameter("org", org),
        new NpgsqlParameter("meter", meter),
        new NpgsqlParameter("zone", zone),
        new NpgsqlParameter("from", NpgsqlDbType.Date) { Value = (object?)from ?? DBNull.Value },
        new NpgsqlParameter("to", NpgsqlDbType.Date) { Value = (object?)to ?? DBNull.Value },
        new NpgsqlParameter("take", take),
        new NpgsqlParameter("skip", skip),
    ];
}

public sealed class ReadingSqlRow
{
    public Guid Id { get; set; }
    public decimal Value { get; set; }
    public decimal Lifetime { get; set; }
    public DateTimeOffset ObservedAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public string Source { get; set; } = string.Empty;
    public string SourceRef { get; set; } = string.Empty;
    public int EpochNo { get; set; }
    public string? Flags { get; set; }
    public string? FlagReason { get; set; }
    public Guid? SupersedesReadingId { get; set; }
    public bool Superseded { get; set; }
    public decimal? PrevLifetime { get; set; }
    public string? RecordedBy { get; set; }
}

public sealed class DailySqlRow
{
    public DateOnly Day { get; set; }
    public int Readings { get; set; }
    public decimal Min { get; set; }
    public decimal Max { get; set; }
    public decimal Average { get; set; }
    public decimal Last { get; set; }
    public decimal LastLifetime { get; set; }
    public decimal Usage { get; set; }
    public int Total { get; set; }
}
