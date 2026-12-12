using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 14 R6 (REF-62-AC4; Functional Spec Refrigerant R6 section 8; RR23): exclusive flag groups. A flag_definitions item may name an
/// exclusive_group (pack content, the version switched on at the asset's site); an asset carries at most one live flag of a group. The
/// existing "family" key keeps its meaning (the pack family, family_code), so the group is a new key (disclosed: the spec's "family" collided).
/// No schema change: the group is read from the pinned content. Generic: no pack or flag code here.
/// </summary>
public static class PackFlagGroups
{
    public const string ConflictCode = "flag_family_conflict";
    public const string ContentKey = "exclusive_group";

    /// <summary>The code of a live flag of the asset in the same exclusive group as <paramref name="flagDefinitionId"/>, or null.</summary>
    public static async Task<string?> ConflictAsync(AppDbContext db, Guid assetId, Guid flagDefinitionId, Guid siteId, CancellationToken ct)
    {
        var def = await db.Set<PackFlagDefinition>().AsNoTracking().Where(d => d.Id == flagDefinitionId).Select(d => new { d.PackId, d.Code }).SingleOrDefaultAsync(ct);
        if (def is null) return null;
        var content = await PackContentPins.SwitchedOn(db, def.PackId, siteId).Select(v => v.Content).FirstOrDefaultAsync(ct)
                      ?? await PackContentPins.SwitchedOn(db, def.PackId, null).Select(v => v.Content).FirstOrDefaultAsync(ct);
        var groups = GroupsOf(content);
        if (!groups.TryGetValue(def.Code, out var group)) return null;
        var members = groups.Where(g => g.Value == group && g.Key != def.Code).Select(g => g.Key).ToList();
        if (members.Count == 0) return null;
        return await (from f in db.Set<AssetPackFlag>().AsNoTracking()
                      join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                      where f.AssetId == assetId && f.ClearedAt == null && d.PackId == def.PackId && members.Contains(d.Code)
                      select d.Code).FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Run 15 R5 (FDA-05, spec Pack D R5 4.2): whether the flag's item in the content pinned at the site (else the organization) says
    /// reason_required true (no column: the content version holds it, as for exclusive_group). Generic: no pack or flag code here.
    /// </summary>
    public static async Task<bool> ReasonRequiredAsync(AppDbContext db, Guid flagDefinitionId, Guid siteId, CancellationToken ct)
    {
        var def = await db.Set<PackFlagDefinition>().AsNoTracking().Where(d => d.Id == flagDefinitionId).Select(d => new { d.PackId, d.Code }).SingleOrDefaultAsync(ct);
        if (def is null) return false;
        var content = await PackContentPins.SwitchedOn(db, def.PackId, siteId).Select(v => v.Content).FirstOrDefaultAsync(ct)
                      ?? await PackContentPins.SwitchedOn(db, def.PackId, null).Select(v => v.Content).FirstOrDefaultAsync(ct)
                      ?? await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.PackId == def.PackId).OrderByDescending(v => v.CreatedAt).Select(v => v.Content).FirstOrDefaultAsync(ct);
        if (string.IsNullOrEmpty(content)) return false;
        using var doc = JsonDocument.Parse(content);
        if (!doc.RootElement.TryGetProperty("flag_definitions", out var flags) || flags.ValueKind != JsonValueKind.Array) return false;
        foreach (var f in flags.EnumerateArray())
        {
            if (f.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String && c.GetString() == def.Code)
                return f.TryGetProperty(Contracts.PackFlagReasons.ContentKey, out var r) && r.ValueKind == JsonValueKind.True;
        }

        return false;
    }

    /// <summary>flag code to exclusive group of a content version.</summary>
    public static Dictionary<string, string> GroupsOf(string? content)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(content)) return map;
        using var doc = JsonDocument.Parse(content);
        if (!doc.RootElement.TryGetProperty("flag_definitions", out var flags) || flags.ValueKind != JsonValueKind.Array) return map;
        foreach (var f in flags.EnumerateArray())
        {
            if (f.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String && f.TryGetProperty(ContentKey, out var g) && g.ValueKind == JsonValueKind.String)
                map[c.GetString()!] = g.GetString()!;
        }

        return map;
    }
}
