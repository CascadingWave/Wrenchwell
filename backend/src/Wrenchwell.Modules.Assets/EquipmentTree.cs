using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// The equipment tree (AST-02, fn-ast-hierarchy-integrity, A23 amendment): parent_asset_id is the source of truth and
/// app.asset_closure is maintained in the same transaction. Every change takes a transaction-scoped advisory lock per
/// organization so two moves never interleave; the deferred constraint trigger ctrg_asset_closure_matches_parent
/// re-checks the closure at commit.
/// </summary>
public sealed class EquipmentTree(AppDbContext db)
{
    public async Task LockAsync(CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"ww.asset_tree." + org}, 0))", ct);
    }

    /// <summary>Closure rows for a new asset: itself at depth 0 and every ancestor of its parent one level further.</summary>
    public async Task InsertLeafAsync(Guid assetId, Guid? parentId, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        db.Add(new AssetClosure { OrgId = org, AncestorId = assetId, DescendantId = assetId, Depth = 0 });
        if (parentId is { } p)
        {
            var ancestors = await db.Set<AssetClosure>().Where(c => c.DescendantId == p).Select(c => new { c.AncestorId, c.Depth }).ToListAsync(ct);
            foreach (var a in ancestors) db.Add(new AssetClosure { OrgId = org, AncestorId = a.AncestorId, DescendantId = assetId, Depth = a.Depth + 1 });
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>True when <paramref name="candidateParent"/> is the asset itself or one of its descendants (a cycle).</summary>
    public Task<bool> WouldCycleAsync(Guid assetId, Guid candidateParent, CancellationToken ct) =>
        db.Set<AssetClosure>().AnyAsync(c => c.AncestorId == assetId && c.DescendantId == candidateParent, ct);

    /// <summary>The asset's current descendants (not itself).</summary>
    public async Task<List<Guid>> DescendantsAsync(Guid assetId, CancellationToken ct) =>
        await db.Set<AssetClosure>().Where(c => c.AncestorId == assetId && c.Depth > 0).Select(c => c.DescendantId).ToListAsync(ct);

    /// <summary>
    /// Moves the subtree rooted at <paramref name="assetId"/> under <paramref name="newParentId"/> (or to the top level):
    /// drops the links from outside ancestors to the subtree and adds the new parent's ancestors (one statement each).
    /// The caller has taken the lock, checked the cycle and updates parent_asset_id in the same transaction.
    /// </summary>
    public async Task MoveSubtreeAsync(Guid assetId, Guid? newParentId, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        // the subtree is read first so the delete is one table keyed by an array (no semi-join plan on stale statistics, D50)
        var sub = await db.Database.SqlQuery<Guid>($"SELECT descendant_id AS \"Value\" FROM app.asset_closure WHERE org_id = {org} AND ancestor_id = {assetId}").ToArrayAsync(ct);
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM app.asset_closure d
            WHERE d.org_id = {org} AND d.descendant_id = ANY({sub}) AND NOT (d.ancestor_id = ANY({sub}))
            """, ct);
        if (newParentId is { } p)
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO app.asset_closure (org_id, ancestor_id, descendant_id, depth)
                SELECT {org}, up.ancestor_id, down.descendant_id, up.depth + down.depth + 1
                FROM app.asset_closure up
                JOIN app.asset_closure down ON down.org_id = {org} AND down.ancestor_id = {assetId}
                WHERE up.org_id = {org} AND up.descendant_id = {p}
                """, ct);
        }
    }
}
