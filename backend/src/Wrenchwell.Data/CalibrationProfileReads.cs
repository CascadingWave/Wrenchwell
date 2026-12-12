using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 15 R6 (FDA-24 to FDA-28; spec Pack D R6 3.2; R6-RC10): the generic content key calibration_profile of the packs switched on at a site.
/// The site's own live switch row decides first (a site switched off reads no profile even when the organization is on), else the organization's
/// row; the content read is the version that switch pins (PackContentPins, in force). The first pack carrying a profile wins (pack code order);
/// null when none. Core code names no pack: the pack code is only handed back for the one setting key the profile names. Read only, under RLS.
/// </summary>
public static class CalibrationProfileReads
{
    public const string Key = "calibration_profile";

    private const string On = "on";

    /// <summary>A calibration profile in force at a site: its pack, the content version and the profile object.</summary>
    public sealed record Profile(Guid PackId, string PackCode, string ContentVersion, JsonObject Item)
    {
        // Run 15 G4 (CR2-6): every string read is safe (Text: a non-string value reads as null, never an InvalidOperationException), as the adopt
        // preview's reads (CR1-3)
        public string Code => Text(Item["code"]) ?? string.Empty;

        public IReadOnlyList<string> Kinds => Strings(Item["kinds"]);

        public IReadOnlyList<string> ToleranceModes => Strings(Item["tolerance_modes"]);

        public string? ParameterSetCode => Text(Item["tolerance_parameter_set"]);

        public string? EnvironmentSetting => Text(Item["environment_required_setting"]);

        public bool SetOutOfService => (Item["out_of_tolerance"] as JsonObject)?["set_out_of_service"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

        public string? NoticeType => Text((Item["out_of_tolerance"] as JsonObject)?["notice_type"]);

        public bool ReturnRequiresPass => Item["return_requires_pass"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

        /// <summary>The field names the profile requires for <paramref name="kind"/> (a closed list, PackManifestValidator.CalibrationRequiredFields).</summary>
        public IReadOnlyList<string> RequiredFields(string kind) => Strings((Item["required_fields"] as JsonObject)?[kind]);

        public IReadOnlyDictionary<string, IReadOnlyList<string>> AllRequiredFields =>
            (Item["required_fields"] as JsonObject ?? new JsonObject()).ToDictionary(p => p.Key, p => (IReadOnlyList<string>)Strings(p.Value), StringComparer.Ordinal);

        private static List<string> Strings(JsonNode? n) => n is JsonArray a ? [.. a.Select(Text).OfType<string>()] : [];

        /// <summary>The string value of a node; null for a missing node or any non-string value (CR2-6).</summary>
        private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    }

    /// <summary>The profile in force at <paramref name="siteId"/>, or null (no pack carrying one is on there).</summary>
    public static async Task<Profile?> ForSiteAsync(AppDbContext db, Guid siteId, CancellationToken ct, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = await db.Set<PackSwitch>().AsNoTracking().Where(s => s.EffectiveTo == null && (s.SiteId == siteId || s.SiteId == null))
            .Select(s => new { s.PackId, s.SiteId, s.State }).ToListAsync(ct);
        var onPacks = rows.GroupBy(r => r.PackId)
            .Where(g => (g.FirstOrDefault(r => r.SiteId == siteId) ?? g.FirstOrDefault(r => r.SiteId == null))?.State == On)
            .Select(g => g.Key).ToList();
        if (onPacks.Count == 0) return null;
        var packs = await db.Set<Pack>().AsNoTracking().Where(p => onPacks.Contains(p.Id)).Select(p => new { p.Id, p.Code }).ToListAsync(ct);
        foreach (var pack in packs.OrderBy(p => p.Code, StringComparer.Ordinal))
        {
            var version = await PackContentPins.InForceVersionAsync(db, pack.Id, siteId, ct, now, earliestWhenNoneEffective: true);
            if (version is not { Content: { } content } || !content.Contains(Key, StringComparison.Ordinal)) continue;
            JsonNode? root;
            try
            {
                root = JsonNode.Parse(content);
            }
            catch (System.Text.Json.JsonException)
            {
                continue; // a malformed content text carries no profile
            }

            if (root?[Key] is not JsonObject item) continue;
            var label = await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.Id == version.Value.Id).Select(v => v.Version).SingleAsync(ct);
            return new Profile(pack.Id, pack.Code, label, item);
        }

        return null;
    }
}

/// <summary>
/// Run 15 R6 (FDA-15, FDA-16; spec Pack D R6 4.2, 4.3): the class_config_fallback block a live pack flag of an asset names for a key, read from the
/// content in force at the asset's site (the same read as the Assets module's ClassConfigFallback, shared here so the Work module can use it);
/// with the pack the flag belongs to (its code, for a pack setting the block names). Data only: no pack, flag or key literal in a caller.
/// </summary>
public static class FlagConfigFallback
{
    /// <summary>A fallback block and the pack of the flag that carries it.</summary>
    public sealed record Block(JsonObject Fallback, Guid PackId, string PackCode, string FlagCode);

    /// <summary>The fallback block of the asset's live flags (the first one carrying <paramref name="key"/>), or null.</summary>
    public static async Task<Block?> ForAssetAsync(AppDbContext db, Guid assetId, string key, CancellationToken ct, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var flags = await (from f in db.Set<AssetPackFlag>().AsNoTracking()
                           join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                           join p in db.Set<Pack>().AsNoTracking() on d.PackId equals p.Id
                           where f.AssetId == assetId && f.ClearedAt == null
                           select new { d.Code, d.PackId, PackCode = p.Code }).ToListAsync(ct);
        if (flags.Count == 0) return null;
        var location = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => a.LocationId).SingleOrDefaultAsync(ct);
        var siteId = await R5Reads.SiteOfLocationAsync(db, location, ct);
        foreach (var f in flags)
        {
            var content = await PackContentPins.InForceContentAsync(db, f.PackId, siteId, ct, now, earliestWhenNoneEffective: true);
            if (content is null || !content.Contains("class_config_fallback", StringComparison.Ordinal)) continue;
            JsonNode? root;
            try
            {
                root = JsonNode.Parse(content);
            }
            catch (System.Text.Json.JsonException)
            {
                continue;
            }

            var item = (root?["flag_definitions"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(x => JsonText.StringOrNull(x, "code") == f.Code) /* FX16-38 */;
            if (item?["class_config_fallback"] is JsonObject fallback && fallback[key] is not null) return new Block(fallback, f.PackId, f.PackCode, f.Code);
        }

        return null;
    }
}
