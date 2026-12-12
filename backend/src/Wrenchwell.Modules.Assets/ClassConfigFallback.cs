using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 13b R3 (HR17, HCF-50, F1556): the class_config_fallback of a live pack flag of an asset: a licensee class (no pack_config) takes the
/// retire guards and the return-with-overdue block a flag's definition item names (for example the life-safety flag). Data only: the flag's
/// own item says what applies; a pack class keeps its own pack_config.
/// </summary>
/// <remarks>
/// Review fix (FX3-2): the content read is the version IN FORCE for the asset's site (the pinned or switched-on version, PackContentPins.SwitchedOn;
/// the organization switch when the site has none), never the newest staged version, so an unadopted content version never changes the rule
/// early; a malformed content text reads as no fallback. One helper serves the retire and the return paths.
/// </remarks>
public static class ClassConfigFallback
{
    /// <summary>The fallback block of the asset's live flags (the first one carrying <paramref name="key"/>), from the content in force at the asset's site, or null.</summary>
    public static async Task<JsonObject?> BlockAsync(AppDbContext db, Guid assetId, string key, CancellationToken ct, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var flags = await (from f in db.Set<AssetPackFlag>().AsNoTracking()
                           join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                           where f.AssetId == assetId && f.ClearedAt == null
                           select new { d.Code, d.PackId }).ToListAsync(ct);
        if (flags.Count == 0) return null;
        var location = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => a.LocationId).SingleOrDefaultAsync(ct);
        var siteId = await R5Reads.SiteOfLocationAsync(db, location, ct);
        foreach (var f in flags)
        {
            var content = await PackContentPins.InForceContentAsync(db, f.PackId, siteId, ct, now, earliestWhenNoneEffective: true); // the guards fail closed
            if (content is null || !content.Contains("class_config_fallback", StringComparison.Ordinal)) continue;
            JsonNode? root;
            try
            {
                root = JsonNode.Parse(content);
            }
            catch (System.Text.Json.JsonException)
            {
                continue; // a malformed content text names no fallback
            }

            var item = (root?["flag_definitions"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(x => Wrenchwell.Data.JsonText.StringOrNull(x, "code") == f.Code);
            if (item?["class_config_fallback"] is JsonObject fallback && fallback[key] is not null) return fallback;
        }

        return null;
    }

    /// <summary>The class's own config, else (no pack_config) a config holding only the retire guards of a live flag's fallback.</summary>
    public static async Task<ClassPackConfig?> RetireConfigAsync(AppDbContext db, Guid assetId, ClassPackConfig? own, CancellationToken ct, DateTimeOffset? now = null)
    {
        if (own is not null) return own;
        if (await BlockAsync(db, assetId, "retire_guards", ct, now) is not { } fallback) return null;
        return ClassPackConfig.Parse(new JsonObject { ["required_fields"] = new JsonArray(), ["retire_guards"] = fallback["retire_guards"]!.DeepClone() }.ToJsonString());
    }

    /// <summary>The return_with_overdue block of a licensee class asset from a live flag's fallback (the shared helper of the return path).</summary>
    public static async Task<JsonObject?> ReturnBlockAsync(AppDbContext db, Guid assetId, CancellationToken ct, DateTimeOffset? now = null) =>
        (await BlockAsync(db, assetId, "return_with_overdue", ct, now))?["return_with_overdue"] as JsonObject;
}
