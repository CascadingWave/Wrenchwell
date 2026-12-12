using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 13 R2 (FL10, FL33; F1217, FLT-25, FLT-56 AC4): the shared reads of a pack's content and of its protected site settings. A setting in
/// force on a site-local date is the approved (or since superseded) row of the site with the latest effective_from not after that date, else
/// the organization's row (site_id null) by the same rule, else the pack default (pack_settings[].default of the content version the site's
/// switch-on pinned). Read only, inside the caller's tenant scope (RLS); never writes app.pack_site_setting (PackSiteSettingService does).
/// </summary>
public static class PackSettingReads
{
    public const string SourceSite = "site";
    public const string SourceOrganization = "organization";
    public const string SourceDefault = "pack_default";

    /// <summary>A value in force: the JSON value (null when the pack states none), where it came from and the row id (null for the default).</summary>
    public sealed record SettingValue(JsonNode? Value, string Source, Guid? RowId)
    {
        public bool Bool => Value is JsonValue v && v.TryGetValue<bool>(out var b) && b;

        public int? Int => Value is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;

        public string? Text => Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    }

    /// <summary>The content of <paramref name="packCode"/> pinned by the switch-on at <paramref name="siteId"/> (else the organization's, else the newest), or null.</summary>
    public static async Task<JsonObject?> ContentAsync(AppDbContext db, string packCode, Guid? siteId, CancellationToken ct)
    {
        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == packCode).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        if (packId is not { } id) return null;
        string? text = null;
        if (siteId is { } s && await db.Set<PackSwitch>().AsNoTracking().AnyAsync(x => x.PackId == id && x.SiteId == s && x.State == "on" && x.EffectiveTo == null, ct))
            text = await PackContentPins.SwitchedOn(db, id, s).Select(v => v.Content).FirstOrDefaultAsync(ct);
        text ??= await PackContentPins.SwitchedOn(db, id, null).Select(v => v.Content).FirstOrDefaultAsync(ct);
        return text is null ? null : JsonNode.Parse(text) as JsonObject;
    }

    /// <summary>The pack_settings item of <paramref name="key"/> in <paramref name="content"/>, or null.</summary>
    public static JsonObject? Definition(JsonObject? content, string key) =>
        content?["pack_settings"] is JsonArray a ? a.OfType<JsonObject>().FirstOrDefault(s => (string?)s["key"] == key) : null;

    /// <summary>The value of <paramref name="key"/> in force at <paramref name="siteId"/> on <paramref name="day"/> (the site-local date).</summary>
    public static async Task<SettingValue> ResolveAsync(AppDbContext db, string packCode, Guid? siteId, string key, DateOnly day, CancellationToken ct, JsonObject? content = null)
    {
        // Run 13 Gate 4 (CS13-16): every approved or superseded row of the scope is read, whatever its date, because a superseded row is in force
        // only until the start of the approval that replaced it (an approval later in time, directly or through a chain): a future-dated value
        // superseded by an earlier-dated one never comes back into force on its own date with no approval in force
        var all = await db.Set<PackSiteSetting>().AsNoTracking()
            .Where(r => r.PackCode == packCode && r.SettingKey == key && (r.SiteId == siteId || r.SiteId == null)
                        && (r.Status == Run13FleetR2Values.SettingApproved || r.Status == Run13FleetR2Values.SettingSuperseded))
            .ToListAsync(ct);
        bool InForce(PackSiteSetting r) =>
            r.EffectiveFrom <= day && (r.Status == Run13FleetR2Values.SettingApproved
                                       || !all.Any(n => n.SiteId == r.SiteId && n.Id != r.Id && (n.ApprovedAt ?? DateTimeOffset.MinValue) > (r.ApprovedAt ?? DateTimeOffset.MinValue)
                                                        && n.EffectiveFrom <= day));
        var rows = all.Where(InForce).ToList();
        static PackSiteSetting? Pick(IEnumerable<PackSiteSetting> rs) =>
            rs.OrderByDescending(r => r.EffectiveFrom).ThenBy(r => r.Status == Run13FleetR2Values.SettingApproved ? 0 : 1).ThenByDescending(r => r.ApprovedAt).FirstOrDefault();
        if (siteId is not null && Pick(rows.Where(r => r.SiteId == siteId)) is { } site) return new SettingValue(JsonNode.Parse(site.Value), SourceSite, site.Id);
        if (Pick(rows.Where(r => r.SiteId == null)) is { } org) return new SettingValue(JsonNode.Parse(org.Value), SourceOrganization, org.Id);
        content ??= await ContentAsync(db, packCode, siteId, ct);
        return new SettingValue(Definition(content, key)?["default"]?.DeepClone(), SourceDefault, null);
    }

    /// <summary>The value of <paramref name="key"/> in force at the site today (the site-local date of <paramref name="now"/>).</summary>
    public static async Task<SettingValue> NowAsync(AppDbContext db, string packCode, Guid siteId, string key, DateTimeOffset now, CancellationToken ct, JsonObject? content = null) =>
        await ResolveAsync(db, packCode, siteId, key, await R5Reads.LocalDateAsync(db, siteId, now, ct), ct, content);

    /// <summary>
    /// Run 13 R2 (FLT-28, F1218): the certification_types item of <paramref name="code"/> in the content of a pack switched on at the site (or for
    /// the organization), or null for a core certification type (no pack data).
    /// </summary>
    public static async Task<JsonObject?> CertificationTypeAsync(AppDbContext db, string code, Guid siteId, CancellationToken ct)
    {
        var packs = await db.Set<PackSwitch>().AsNoTracking().Where(s => s.State == "on" && s.EffectiveTo == null && (s.SiteId == siteId || s.SiteId == null))
            .Select(s => s.PackId).Distinct().ToListAsync(ct);
        foreach (var packId in packs)
        {
            var text = await PackContentPins.SwitchedOn(db, packId, siteId).Select(v => v.Content).FirstOrDefaultAsync(ct)
                       ?? await PackContentPins.SwitchedOn(db, packId, null).Select(v => v.Content).FirstOrDefaultAsync(ct);
            if (text is null || !text.Contains(code, StringComparison.Ordinal) || JsonNode.Parse(text) is not JsonObject content) continue;
            if (content["certification_types"] is JsonArray a && a.OfType<JsonObject>().FirstOrDefault(c => Wrenchwell.Data.JsonText.StringOrNull(c, "code") == code) is { } item) return item;
        }

        return null;
    }
}
