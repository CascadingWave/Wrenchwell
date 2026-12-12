using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 9 R5 shared reads (D15 to D17): the site of an asset or a location node (the root of its closure), site-local dates and times (the
/// database converts with the site's IANA zone, as <see cref="BusinessDate"/> does for the organization), and the open holds of assets and
/// locations with their reason labels (one read seam for the asset detail, the location detail and the scan landing). Read only; inside the
/// caller's tenant scope (RLS).
/// </summary>
public static class R5Reads
{
    public sealed record OpenHold(Guid Id, string State, string TargetKind, Guid TargetId, string ReasonLabel, string? ReasonNote, DateTimeOffset StartedAt,
        DateTimeOffset? RestoredAt, DateTimeOffset? ClearedAt, bool CountsAsDowntime);

    /// <summary>The site (root node) of a location node, or null when the node is unknown to the scope.</summary>
    public static async Task<Guid?> SiteOfLocationAsync(AppDbContext db, Guid locationId, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT r.id AS "Value" FROM app.location_closure c JOIN app.location_node r ON r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root
            WHERE c.descendant_id = {locationId}
            """).Select(g => (Guid?)g).FirstOrDefaultAsync(ct);

    /// <summary>The site of an asset (its location's root), or null when the asset is unknown to the scope.</summary>
    public static async Task<Guid?> SiteOfAssetAsync(AppDbContext db, Guid assetId, CancellationToken ct)
    {
        var location = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => (Guid?)a.LocationId).SingleOrDefaultAsync(ct);
        return location is { } l ? await SiteOfLocationAsync(db, l, ct) : null;
    }

    /// <summary>The site-local date of an instant at a site (the site's IANA zone).</summary>
    public static async Task<DateOnly> LocalDateAsync(AppDbContext db, Guid siteId, DateTimeOffset instant, CancellationToken ct)
    {
        var utc = instant.ToUniversalTime();
        return await db.Database.SqlQuery<DateOnly>($"SELECT ({utc} AT TIME ZONE s.time_zone)::date AS \"Value\" FROM app.site s WHERE s.id = {siteId}").SingleAsync(ct);
    }

    /// <summary>The site-local wall time of an instant, "HH:mm" (24-hour).</summary>
    public static async Task<string> LocalTimeAsync(AppDbContext db, Guid siteId, DateTimeOffset instant, CancellationToken ct)
    {
        var utc = instant.ToUniversalTime();
        return await db.Database.SqlQuery<string>($"SELECT to_char({utc} AT TIME ZONE s.time_zone, 'HH24:MI') AS \"Value\" FROM app.site s WHERE s.id = {siteId}").SingleAsync(ct);
    }

    /// <summary>The site-local date of each site at an instant (one query; R5-FIX R5-7).</summary>
    public static async Task<Dictionary<Guid, DateOnly>> LocalDatesAsync(AppDbContext db, IReadOnlyCollection<Guid> siteIds, DateTimeOffset instant, CancellationToken ct)
    {
        var result = new Dictionary<Guid, DateOnly>();
        var ids = siteIds.Distinct().ToArray();
        if (ids.Length == 0) return result;
        var utc = instant.ToUniversalTime();
        var rows = await db.Database.SqlQuery<string>($"""
            SELECT s.id::text || '|' || to_char(({utc} AT TIME ZONE s.time_zone)::date, 'YYYY-MM-DD') AS "Value" FROM app.site s WHERE s.id = ANY({ids})
            """).ToListAsync(ct);
        foreach (var row in rows)
        {
            var bar = row.IndexOf('|', StringComparison.Ordinal);
            result[Guid.Parse(row[..bar])] = DateOnly.ParseExact(row[(bar + 1)..], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        }

        return result;
    }

    /// <summary>The site-local date of each (site, instant) pair, in input order (one query; R5-FIX R5-9). An unknown site gives no entry.</summary>
    public static async Task<Dictionary<int, DateOnly>> LocalDatesOfAsync(AppDbContext db, IReadOnlyList<(Guid Site, DateTimeOffset At)> pairs, CancellationToken ct)
    {
        var result = new Dictionary<int, DateOnly>();
        if (pairs.Count == 0) return result;
        var sites = pairs.Select(x => x.Site).ToArray();
        var ats = pairs.Select(x => x.At.ToUniversalTime()).ToArray();
        var rows = await db.Database.SqlQuery<string>($"""
            SELECT (u.n - 1)::text || '|' || to_char((u.at AT TIME ZONE s.time_zone)::date, 'YYYY-MM-DD') AS "Value"
            FROM unnest({sites}::uuid[], {ats}::timestamptz[]) WITH ORDINALITY AS u(site, at, n) JOIN app.site s ON s.id = u.site
            """).ToListAsync(ct);
        foreach (var row in rows)
        {
            var bar = row.IndexOf('|', StringComparison.Ordinal);
            result[int.Parse(row[..bar], System.Globalization.CultureInfo.InvariantCulture)] =
                DateOnly.ParseExact(row[(bar + 1)..], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        }

        return result;
    }

    /// <summary>The holds of the targets (open ones only unless <paramref name="includeCleared"/>), oldest first, with the reason label.</summary>
    public static async Task<List<OpenHold>> HoldsAsync(AppDbContext db, string targetKind, IReadOnlyCollection<Guid> targetIds, CancellationToken ct, bool includeCleared = false)
    {
        if (targetIds.Count == 0) return [];
        var ids = targetIds.Distinct().ToList();
        var q = from h in db.Set<Hold>().AsNoTracking()
                join v in db.Set<ConfigListValue>().AsNoTracking() on h.ReasonValueId equals v.Id
                where h.TargetKind == targetKind && ids.Contains(h.TargetId)
                select new { h, v.Label };
        if (!includeCleared) q = q.Where(x => x.h.State != R5Values.HoldCleared);
        var rows = await q.OrderBy(x => x.h.StartedAt).ThenBy(x => x.h.Id).ToListAsync(ct);
        return [.. rows.Select(x => new OpenHold(x.h.Id, x.h.State, x.h.TargetKind, x.h.TargetId, x.Label, x.h.ReasonNote, x.h.StartedAt, x.h.RestoredAt, x.h.ClearedAt,
            x.h.CountsAsDowntime))];
    }

    /// <summary>The descendants of a location node (not the node itself).</summary>
    public static async Task<List<Guid>> DescendantLocationsAsync(AppDbContext db, Guid locationId, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"""
            SELECT c.descendant_id AS "Value" FROM app.location_closure c WHERE c.ancestor_id = {locationId} AND c.descendant_id <> {locationId}
            """).ToListAsync(ct);
}
