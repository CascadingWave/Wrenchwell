using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 12 R4 (S1, F756/O-1 style): the items of a manifest key in the latest registered content of every pack switched on for the organization
/// (at the organization or at any site). Core services read pack data through this, never through a pack code literal: the items name their own
/// codes, rule sets and templates. One read per call; the content is small (structure only, F552).
/// </summary>
public static class PackItems
{
    private const string On = "on";

    /// <summary>The items of <paramref name="key"/> (each with its pack code) of the switched-on packs, in pack code order.</summary>
    public static async Task<IReadOnlyList<(string PackCode, JsonObject Item)>> OfKeyAsync(AppDbContext db, string key, CancellationToken ct)
    {
        var on = await db.Set<PackSwitch>().AsNoTracking().Where(s => s.EffectiveTo == null && s.State == On).Select(s => s.PackId).Distinct().ToListAsync(ct);
        if (on.Count == 0) return [];
        var packs = await db.Set<Pack>().AsNoTracking().Where(p => on.Contains(p.Id)).Select(p => new { p.Id, p.Code }).ToListAsync(ct);
        var result = new List<(string, JsonObject)>();
        foreach (var p in packs.OrderBy(x => x.Code, StringComparer.Ordinal))
        {
            var content = await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.PackId == p.Id && v.Content != null)
                .OrderByDescending(v => v.EffectiveFrom).ThenByDescending(v => v.CreatedAt).Select(v => v.Content).FirstOrDefaultAsync(ct);
            if (content is null || JsonNode.Parse(content) is not JsonObject manifest || manifest[key] is not JsonArray items) continue;
            result.AddRange(items.OfType<JsonObject>().Select(i => (p.Code, i)));
        }

        return result;
    }

    /// <summary>The item of <paramref name="key"/> whose name (trimmed, case-insensitive) is <paramref name="name"/>, or null.</summary>
    public static async Task<JsonObject?> ByNameAsync(AppDbContext db, string key, string name, CancellationToken ct) =>
        (await OfKeyAsync(db, key, ct)).Select(x => x.Item).FirstOrDefault(i => Same((string?)i["name"], name));

    /// <summary>The item of <paramref name="key"/> whose code is <paramref name="code"/>, or null.</summary>
    public static async Task<JsonObject?> ByCodeAsync(AppDbContext db, string key, string code, CancellationToken ct) =>
        (await OfKeyAsync(db, key, ct)).Select(x => x.Item).FirstOrDefault(i => string.Equals(Wrenchwell.Data.JsonText.StringOrNull(i, "code"), code, StringComparison.Ordinal));

    /// <summary>
    /// The shipped asset class item of an organization class. Review fix cluster E (fixitems_r4 6, M127): followed by the class's pack item code
    /// (stamped at switch-on), so a rename keeps the item; a class without a code (a licensee class, or one materialized before M127) is matched
    /// by name only while no class of the organization carries that item's code (a licensee class later given the pack class's name gets none).
    /// </summary>
    public static async Task<JsonObject?> ClassItemAsync(AppDbContext db, Guid classId, CancellationToken ct)
    {
        var cls = await db.Set<AssetClass>().AsNoTracking().Where(c => c.Id == classId).Select(c => new { c.Name, c.PackItemCode }).SingleOrDefaultAsync(ct);
        return cls is null ? null
            : await ItemOfAsync(db, AssetClassesKey, cls.Name, cls.PackItemCode, code => db.Set<AssetClass>().AsNoTracking().AnyAsync(c => c.PackItemCode == code, ct), ct);
    }

    /// <summary>
    /// Run 12 R6 cluster H (fixitems_r4b cluster-F 3): the shipped checklist template item of an organization template, by the same rule as
    /// <see cref="ClassItemAsync"/> (its pack item code, else its name while no template of the organization carries that item's code).
    /// </summary>
    public static async Task<JsonObject?> TemplateItemAsync(AppDbContext db, Guid templateId, CancellationToken ct)
    {
        var t = await db.Set<ChecklistTemplate>().AsNoTracking().Where(x => x.Id == templateId).Select(x => new { x.Name, x.PackItemCode }).SingleOrDefaultAsync(ct);
        return t is null ? null
            : await ItemOfAsync(db, ChecklistTemplatesKey, t.Name, t.PackItemCode, code => db.Set<ChecklistTemplate>().AsNoTracking().AnyAsync(x => x.PackItemCode == code, ct), ct);
    }

    /// <summary>
    /// Run 12 R6 cluster H (fixitems_r4b cluster-F 3): THE one name-versus-code rule of a materialized pack row (M127): the item of its pack item
    /// code when it has one; else the item of its name, unless another row of the organization already carries that item's code
    /// (<paramref name="codeTaken"/>), so a licensee row later given a pack item's name gets none.
    /// </summary>
    public static async Task<JsonObject?> ItemOfAsync(AppDbContext db, string key, string name, string? packItemCode, Func<string, Task<bool>> codeTaken, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(codeTaken);
        if (packItemCode is { } code) return await ByCodeAsync(db, key, code, ct);
        var item = await ByNameAsync(db, key, name, ct);
        return (string?)item?["code"] is { } itemCode && await codeTaken(itemCode) ? null : item;
    }

    /// <summary>The manifest key of the checklist template items.</summary>
    public const string ChecklistTemplatesKey = "checklist_templates";

    /// <summary>The manifest key of the asset class items.</summary>
    public const string AssetClassesKey = "asset_classes";

    public static bool Same(string? a, string? b) =>
        a is not null && b is not null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
