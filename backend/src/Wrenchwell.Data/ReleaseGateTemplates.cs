using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 15 R6 (FDA-13, FDA-14; spec Pack D R6 3.7, 4.1): which organization checklist templates are clean-and-release prompt lists: their shipped
/// pack item (PackItems.TemplateItemAsync: by pack item code, else name) carries release_gate true. Data only: no pack or template literal.
/// </summary>
public static class ReleaseGateTemplates
{
    public const string Key = "release_gate";

    /// <summary>The subset of <paramref name="templateIds"/> whose pack item says release_gate true.</summary>
    public static async Task<HashSet<Guid>> OfAsync(AppDbContext db, IEnumerable<Guid> templateIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var result = new HashSet<Guid>();
        foreach (var id in templateIds.Distinct())
        {
            var item = await PackItems.TemplateItemAsync(db, id, ct);
            if (item?[Key] is JsonValue v && v.TryGetValue<bool>(out var gate) && gate) result.Add(id);
        }

        return result;
    }

    /// <summary>
    /// Run 15 R7 (FDA-31; spec Pack D R7 4.1): whether a pack switched on at <paramref name="siteId"/> (its site row, else its organization row) ships
    /// a release-gated checklist template in the content version in force there. The scan shows releasePending only then (null otherwise: no new
    /// field with the pack off). Data only: no pack is named.
    /// </summary>
    public static async Task<bool> GatedPackOnAtSiteAsync(AppDbContext db, Guid siteId, CancellationToken ct, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = await db.Set<PackSwitch>().AsNoTracking().Where(s => s.EffectiveTo == null && (s.SiteId == siteId || s.SiteId == null))
            .Select(s => new { s.PackId, s.SiteId, s.State }).ToListAsync(ct);
        var onPacks = rows.GroupBy(r => r.PackId)
            .Where(g => (g.FirstOrDefault(r => r.SiteId == siteId) ?? g.FirstOrDefault(r => r.SiteId == null))?.State == "on")
            .Select(g => g.Key).ToList();
        foreach (var pack in onPacks)
        {
            var version = await PackContentPins.InForceVersionAsync(db, pack, siteId, ct, now, earliestWhenNoneEffective: true);
            if (version is not { Content: { } content } || !content.Contains(Key, StringComparison.Ordinal)) continue;
            JsonNode? root;
            try
            {
                root = JsonNode.Parse(content);
            }
            catch (System.Text.Json.JsonException)
            {
                continue;
            }

            if ((root?["checklist_templates"] as JsonArray ?? []).OfType<JsonObject>().Any(t => t[Key] is JsonValue v && v.TryGetValue<bool>(out var g) && g)) return true;
        }

        return false;
    }
}
