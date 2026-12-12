using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 13b R2 (HR13, HR17, HCF-26): the non-blocking prompt at the source of a shutdown, generic over pack data (no pack, record type or class
/// in code). An asset prompts for the record type its class names in pack_config.shutdown_prompt {record_type, on} when the event is listed;
/// a class with no pack_config falls back to a live pack flag of the asset whose definition item carries class_config_fallback.shutdown_prompt.
/// No prompt when the pack of the class or flag is off at the site, or when an open record of that type already names the asset. Read only,
/// inside the caller's tenant scope; a failure is the caller's to swallow (the prompt never blocks, D4).
/// </summary>
public static class ShutdownPromptReads
{
    public const string WorkOrderStart = "work_order_start";
    public const string OutOfService = "out_of_service";

    /// <summary>Run 15 K (FX15-6): the query tag of the prompt's first read (an SQL comment).</summary>
    public const string QueryTag = "ww:shutdown_prompt_read";

    public sealed record Prompt(string Code, string RecordType, string PackCode, Guid AssetId, string Event);

    public static async Task<IReadOnlyList<Prompt>> ForAssetAsync(AppDbContext db, Guid assetId, Guid siteId, string evt, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        // Run 15 K (FX15-6): the first read carries a query tag (a SQL comment, no behaviour) so the forced-database-error test can find it
        var cls = await (from a in db.Set<Asset>().AsNoTracking()
                         join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
                         where a.Id == assetId
                         select new { c.PackConfig, c.PackId }).TagWith(QueryTag).SingleOrDefaultAsync(ct);
        if (cls is null) return [];
        var found = new List<((string Type, string Code) Of, Guid PackId)>();
        if (cls.PackConfig is not null && cls.PackId is { } classPack)
        {
            if (Of(JsonNode.Parse(cls.PackConfig) as JsonObject, evt) is { } t) found.Add((t, classPack));
        }
        else
        {
            // HR17: a licensee class (no pack_config) prompts through a live pack flag whose definition item names the fallback
            var flags = await (from f in db.Set<AssetPackFlag>().AsNoTracking()
                               join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                               join p in db.Set<Pack>().AsNoTracking() on d.PackId equals p.Id
                               where f.AssetId == assetId && f.ClearedAt == null
                               select new { d.Code, d.PackId, PackCode = p.Code }).ToListAsync(ct);
            foreach (var f in flags)
            {
                var content = await PackSettingReads.ContentAsync(db, f.PackCode, siteId, ct);
                var item = (content?["flag_definitions"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(x => Wrenchwell.Data.JsonText.StringOrNull(x, "code") == f.Code);
                if (Of(item?["class_config_fallback"] as JsonObject, evt) is { } t) found.Add((t, f.PackId));
            }
        }

        var prompts = new List<Prompt>();
        foreach (var ((type, code), packId) in found.Distinct())
        {
            var packCode = await db.Set<Pack>().AsNoTracking().Where(p => p.Id == packId).Select(p => p.Code).SingleAsync(ct);
            if (!await ActiveAsync(db, packId, siteId, ct)) continue;
            var open = await (from r in db.Set<PackRecord>().AsNoTracking()
                              join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                              where t.Code == type && r.AssetId == assetId && r.ClosedAt == null
                              select r.Id).AnyAsync(ct);
            if (!open) prompts.Add(new Prompt(code, type, packCode, assetId, evt));
        }

        return prompts;
    }

    /// <summary>The record type and the prompt code (data: shutdown_prompt.code, default open_record) when the block names the event.</summary>
    private static (string Type, string Code)? Of(JsonObject? config, string evt) =>
        config?["shutdown_prompt"] is JsonObject sp && sp["on"] is JsonArray on && on.Any(x => Wrenchwell.Data.JsonText.StringOrNull(x) == evt) && Wrenchwell.Data.JsonText.StringOrNull(sp, "record_type") is { Length: > 0 } t /* OR29 */
            ? (t, Wrenchwell.Data.JsonText.StringOrNull(sp, "code") ?? "open_record") : null;

    /// <summary>The pack on at the site (a site switch row in force, else an organization-wide one), as the pack switch reads it.</summary>
    private static async Task<bool> ActiveAsync(AppDbContext db, Guid packId, Guid siteId, CancellationToken ct)
    {
        var rows = await db.Set<PackSwitch>().AsNoTracking().Where(x => x.PackId == packId && x.EffectiveTo == null && (x.SiteId == siteId || x.SiteId == null))
            .Select(x => new { x.SiteId, x.State }).ToListAsync(ct);
        var site = rows.FirstOrDefault(r => r.SiteId == siteId);
        return (site ?? rows.FirstOrDefault(r => r.SiteId == null))?.State == "on";
    }
}
