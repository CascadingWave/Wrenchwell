using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 13 R1 (FLT-12, spec R1 section 6): the list of the assets of a pack-provisioned class (by the class's pack item code, M127) at the
/// caller's sites for the area verb the route names: tag, make, model, serial number, status, the attributes in force today, the units
/// coupled today and the latest reading of each class meter. Generic: the route passes the class item code and the list verb.
/// </summary>
public sealed class PackClassAssetList(AppDbContext db, AssetAccess access, IAssetStructureReader structure, IClock clock)
{
    /// <summary>A page cap (recurring-defect checklist item 4). Run 13 fix round 1 (2a): settable so a test can lower it (seam S1); never set in product code.</summary>
    internal static int MaxRows { get; set; } = 500;

    public async Task<IReadOnlyList<ListValueRow>> ListValuesAsync(string listCode, CancellationToken ct = default) =>
        await (from v in db.Set<ConfigListValue>().AsNoTracking()
               join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
               where l.Code == listCode && v.Active
               orderby v.SortOrder, v.Label
               select new ListValueRow(v.Id, v.Code, v.Label)).ToListAsync(ct);

    public async Task<IReadOnlyList<PackClassAssetRow>> ListAsync(string classItemCode, string area, string action, Guid? siteId, CancellationToken ct = default, bool disposed = false)
    {
        var sites = await access.SitesAsync(area, action, ct);
        var assetSites = await access.SitesAsync(Areas.Assets, Actions.View, ct);
        var cls = await db.Set<AssetClass>().AsNoTracking().Where(c => c.PackItemCode == classItemCode).Select(c => new { c.Id, c.PackConfig }).FirstOrDefaultAsync(ct);
        if (cls is null) return [];
        var cfg = ClassPackConfig.Parse(cls.PackConfig) ?? ClassPackConfig.Empty;
        // Run 13 fix round 1 (2a): the caller's sites (and the siteId filter) are applied in the query BEFORE the cap, so a page cap in tag order
        // never drops a vehicle of the caller's own site behind earlier tags of other sites
        IReadOnlyCollection<Guid>? allowed = null;
        foreach (var set in new[] { sites, assetSites, siteId is { } one ? (IReadOnlyCollection<Guid>)[one] : null })
            if (set is not null) allowed = allowed is null ? [.. set] : [.. allowed.Intersect(set)];
        if (allowed is { Count: 0 }) return [];
        // Run 13 R4 (FLT-51-AC1): the disposed filter lists only disposed vehicles; the default list never shows them
        var query = db.Set<Asset>().AsNoTracking().Where(a => a.AssetClassId == cls.Id && (disposed ? a.Status == AssetStatuses.Disposed : a.Status != AssetStatuses.Disposed));
        if (allowed is not null)
        {
            var locations = structure.LocationsUnderSites(allowed);
            query = query.Where(a => locations.Contains(a.LocationId));
        }

        var all = await query.OrderBy(a => a.Tag).Take(MaxRows)
            .Select(a => new { a.Id, a.Tag, a.Name, a.Manufacturer, a.Model, a.SerialNumber, a.Status, a.LocationId }).ToListAsync(ct);
        var siteOf = new Dictionary<Guid, LocationFacts>();
        foreach (var locId in all.Select(a => a.LocationId).Distinct())
            if (await structure.LocationAsync(locId, ct) is { } loc) siteOf[locId] = loc;

        // Run 13 fix round 1 (2c): "today" is the application clock's instant as the site-local date of each vehicle's site, never the UTC date
        var now = clock.UtcNow;
        var rows = all.Where(a => siteOf.ContainsKey(a.LocationId)).Select(a => new
            {
                a.Id, a.Tag, a.Name, a.Manufacturer, a.Model, a.SerialNumber, a.Status, siteOf[a.LocationId].SiteId,
                Today = SiteDateMath.ToSiteLocalDate(now, siteOf[a.LocationId].SiteTimeZone),
            })
            .Where(r => (sites is null || sites.Contains(r.SiteId)) && (assetSites is null || assetSites.Contains(r.SiteId)) && (siteId is null || r.SiteId == siteId)).ToList();
        if (rows.Count == 0) return [];
        var ids = rows.Select(r => r.Id).ToList();
        var first = rows.Min(r => r.Today);
        var last = rows.Max(r => r.Today);
        var values = await db.Set<AttributeValueHistory>().AsNoTracking().Where(v => v.SubjectKind == "asset" && ids.Contains(v.SubjectId)).ToListAsync(ct);
        var couplings = await db.Set<AssetCoupling>().AsNoTracking()
            .Where(c => (ids.Contains(c.AssetLoId) || ids.Contains(c.AssetHiId)) && c.StartedOn <= last && (c.EndedOn == null || c.EndedOn >= first)).ToListAsync(ct);
        var meterCodes = cfg.Meters.Select(m => m.Code).ToList();
        var meters = await db.Set<Meter>().AsNoTracking().Where(m => ids.Contains(m.AssetId) && m.Code != null && meterCodes.Contains(m.Code)).Select(m => new { m.Id, m.AssetId, m.Code }).ToListAsync(ct);
        var meterIds = meters.Select(m => m.Id).ToList();
        var latest = await db.Set<MeterReading>().AsNoTracking().Where(r => meterIds.Contains(r.MeterId))
            .GroupBy(r => r.MeterId).Select(g => g.OrderByDescending(r => r.ObservedAt).Select(r => new { r.MeterId, r.Value, r.ObservedAt }).First()).ToListAsync(ct);
        return
        [
            .. rows.OrderBy(r => r.Tag, StringComparer.OrdinalIgnoreCase).Select(r =>
            {
                var attrs = values.Where(v => v.SubjectId == r.Id).GroupBy(v => v.AttributeCode)
                    .Select(g => (g.Key, Head: AttributeValueService.Head([.. g], r.Today)))
                    .Where(x => x.Head is not null).ToDictionary(x => x.Key, x => JsonSerializer.Deserialize<string?>(x.Head!.Value));
                var coupled = couplings.Where(c => (c.AssetLoId == r.Id || c.AssetHiId == r.Id) && c.StartedOn <= r.Today && (c.EndedOn == null || c.EndedOn >= r.Today)).Select(c => c.AssetLoId == r.Id ? c.AssetHiId : c.AssetLoId).ToList();
                var readings = meters.Where(m => m.AssetId == r.Id).Select(m => (m.Code!, latest.FirstOrDefault(l => l.MeterId == m.Id)))
                    .Where(x => x.Item2 is not null).ToDictionary(x => x.Item1, x => (decimal?)x.Item2!.Value);
                return new PackClassAssetRow(r.Id, r.Tag, r.Name, r.Manufacturer, r.Model, r.SerialNumber, r.Status, r.SiteId, attrs, coupled, readings);
            }),
        ];
    }
}

/// <summary>Run 13 R1: an active value of a config list named by code (the disposal reasons a class names).</summary>
public sealed record ListValueRow(Guid Id, string Code, string Label);

public sealed record PackClassAssetRow(Guid Id, string Tag, string Name, string? Manufacturer, string? Model, string? SerialNumber, string Status, Guid SiteId,
    IReadOnlyDictionary<string, string?> Attributes, IReadOnlyList<Guid> CoupledNow, IReadOnlyDictionary<string, decimal?> LatestReadings);
