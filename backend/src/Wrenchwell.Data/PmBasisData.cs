using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 12 R4 (SAF-05; S7, S19): when a PM needs its inspection basis, as pack data. The rule set scheduling.pm_basis lists the PM kinds
/// (pm_kinds) and the protected flags (flag_codes) that make the basis required; no flag code or kind literal decides it in code. Shared by
/// the PM save (Scheduling) and the flag set notice (Assets).
/// </summary>
public static class PmBasisData
{
    public const string RuleSet = "scheduling.pm_basis";
    public const string KindsKey = "pm_kinds";
    public const string FlagsKey = "flag_codes";

    private static async Task<IReadOnlyList<string>> ListAsync(RuleLookup rules, string key, CancellationToken ct)
    {
        var v = await rules.TryGetAsync(RuleSet, key, null, ct);
        return v?.Json is { } json && JsonNode.Parse(json) is JsonArray a ? [.. a.Select(x => (string?)x).OfType<string>()] : [];
    }

    /// <summary>The flag definitions the rule data names (ids).</summary>
    public static async Task<List<Guid>> FlagIdsAsync(AppDbContext db, RuleLookup rules, CancellationToken ct)
    {
        var codes = await ListAsync(rules, FlagsKey, ct);
        if (codes.Count == 0) return [];
        return await db.Set<PackFlagDefinition>().AsNoTracking().Where(f => codes.Contains(f.Code)).Select(f => f.Id).ToListAsync(ct);
    }

    /// <summary>True when <paramref name="kind"/> is a listed kind and one of <paramref name="assetIds"/> carries a listed flag.</summary>
    public static async Task<bool> RequiredAsync(AppDbContext db, RuleLookup rules, string kind, IReadOnlyCollection<Guid> assetIds, CancellationToken ct)
    {
        if (assetIds.Count == 0 || !(await ListAsync(rules, KindsKey, ct)).Contains(kind, StringComparer.Ordinal)) return false;
        var flags = await FlagIdsAsync(db, rules, ct);
        return flags.Count > 0 && await db.Set<AssetPackFlag>().AsNoTracking().AnyAsync(f => assetIds.Contains(f.AssetId) && f.ClearedAt == null && flags.Contains(f.PackFlagDefinitionId), ct);
    }

    /// <summary>The live PMs of a listed kind on the asset (a target or an instance) that carry no basis.</summary>
    public static async Task<List<Guid>> BasislessAsync(AppDbContext db, RuleLookup rules, Guid assetId, CancellationToken ct)
    {
        var kinds = await ListAsync(rules, KindsKey, ct);
        if (kinds.Count == 0) return [];
        var targeted = db.Set<PmTarget>().AsNoTracking().Where(t => t.AssetId == assetId).Select(t => t.PmScheduleId)
            .Union(db.Set<PmInstance>().AsNoTracking().Where(i => i.AssetId == assetId).Select(i => i.PmScheduleId));
        return await db.Set<PmSchedule>().AsNoTracking()
            .Where(p => targeted.Contains(p.Id) && kinds.Contains(p.Kind) && p.BasisKind == null && p.State != "retired" && p.State != "draft")
            .OrderBy(p => p.Number).Select(p => p.Id).ToListAsync(ct);
    }
}
