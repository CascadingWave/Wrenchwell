using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 7 R3 (ONB-R7-3, ONB-R7-4): values shared by the labels module (which writes the location label event) and the first-steps read
/// model in the imports module (which counts it). The labels module's own constant points here, so there is one spelling.
/// </summary>
public static partial class Run7OnboardingValues
{
    /// <summary>One audit event per location label print request (ids and counts, never names; RB-10).</summary>
    public const string LocationLabelPrinted = "labels.location.printed";
}

/// <summary>
/// Run 7 R3 (ONB-R7-6): the path of short codes from the site to a location ("NG1/BLD-A/PR"), the form the location and asset imports
/// resolve (ImportLocationPath, LocationImportTemplate). A node on the way without a short code makes the path unknown (null), so an export
/// never writes a path the import cannot read back. One query per call, bounded by the ids given.
/// </summary>
public static class LocationCodePaths
{
    public static async Task<Dictionary<Guid, string?>> OfAsync(AppDbContext db, IEnumerable<Guid> locationIds, CancellationToken ct)
    {
        var ids = locationIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var rows = await (from c in db.Set<LocationClosure>().AsNoTracking()
                          join n in db.Set<LocationNode>().AsNoTracking() on c.AncestorId equals n.Id
                          where ids.Contains(c.DescendantId)
                          select new { c.DescendantId, c.Depth, n.ShortCode }).ToListAsync(ct);
        return rows.GroupBy(r => r.DescendantId).ToDictionary(
            g => g.Key,
            g => g.Any(r => string.IsNullOrWhiteSpace(r.ShortCode)) ? null : string.Join("/", g.OrderByDescending(r => r.Depth).Select(r => r.ShortCode!.Trim())));
    }
}
