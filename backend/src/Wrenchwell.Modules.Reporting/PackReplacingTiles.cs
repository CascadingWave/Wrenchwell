using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Run 12 R6 (SAF-11 AC3, K-INC4; S25, F538, F541): a pack dashboard tile that replaces a code-held list tile (its manifest dashboard_tiles
/// item names <c>replaces</c> and the <c>record_type</c> it counts). Shown, in the replaced tile's place, only to a viewer who sees the record
/// type (IRecordVisibility) and holds pack_records.view with reports.view at the page's site: the count of the type's open records (not
/// closed) the viewer may see. Everyone else keeps the replaced tile and never sees a count. The tile applies once the organization holds the
/// type's visibility rules (written when its pack is switched on; RPT-06: no pack or plan gate is read here); read from the latest content
/// version of each loaded pack. Nothing here names a pack, a tile or a record type.
/// </summary>
public sealed class PackReplacingTiles(AppDbContext db, ReportAccess gate, IRecordVisibility visibility)
{
    public async Task<DashboardTileView?> ReplacementAsync(string replacedCode, int position, JsonObject settings, Guid? siteId, CancellationToken ct)
    {
        var tile = await TileAsync(replacedCode, ct);
        if (tile is null) return null;
        var (code, label, typeCode) = tile.Value;
        var type = await db.Set<RecordType>().AsNoTracking().Where(t => t.Code == typeCode && t.PackCode != null && t.TableName == "app.pack_record")
            .Select(t => new { t.Id }).SingleOrDefaultAsync(ct);
        if (type is null || (await visibility.HiddenTypesAsync(ct)).Contains(typeCode)) return null;
        if (!await db.Set<VisibilityRule>().AsNoTracking().AnyAsync(r => r.SubjectKind == VisibilityValues.RecordType && r.SubjectCode == typeCode
                && r.Effect == VisibilityValues.VisibleOnly && r.RetiredAt == null, ct)) return null; // the organization never took the type's rules: the stopgap stays
        DatasetScope scope;
        try
        {
            scope = await gate.ScopeAsync(new ReportSource(Areas.PackRecords, Actions.View), null, ct);
        }
        catch (DomainException e) when (e.Status == 403)
        {
            return null;
        }

        if (siteId is { } only && !scope.Covers(only)) return null;
        var q = db.Set<PackRecord>().AsNoTracking().Where(r => r.RecordTypeId == type.Id && r.ClosedAt == null);
        if (scope.Sites is { } sites)
        {
            var list = sites.ToList();
            q = q.Where(r => list.Contains(r.SiteId));
        }

        if (siteId is { } s) q = q.Where(r => r.SiteId == s);
        var count = await q.CountAsync(ct);
        return new DashboardTileView(null, Run6ReportingValues.TileList, code, label, position, settings, count, null, null, null, true, null, null, DashboardDefinitions.LiveList,
            null, false, "/safety/incidents", null, null, null, null);
    }

    /// <summary>The first tile of the loaded packs' latest content that replaces <paramref name="replacedCode"/> and names a record type.</summary>
    private async Task<(string Code, string Label, string RecordType)?> TileAsync(string replacedCode, CancellationToken ct)
    {
        var versions = await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.Content != null)
            .Select(v => new { v.PackId, v.EffectiveFrom, v.CreatedAt, v.Content }).ToListAsync(ct);
        foreach (var latest in versions.GroupBy(v => v.PackId).OrderBy(g => g.Key).Select(g => g.OrderByDescending(v => v.EffectiveFrom).ThenByDescending(v => v.CreatedAt).First()))
        {
            if (JsonNode.Parse(latest.Content!) is not JsonObject content || content["dashboard_tiles"] is not JsonArray tiles) continue;
            foreach (var t in tiles.OfType<JsonObject>())
            {
                if ((string?)t["replaces"] == replacedCode && (string?)t["record_type"] is { Length: > 0 } rt && (string?)t["code"] is { } c)
                    return (c, (string?)t["label"] ?? c, rt);
            }
        }

        return null;
    }
}
