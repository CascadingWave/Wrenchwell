using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Restricted editing (AST-26, ref-ast-edit-restrictions): an active restriction on an asset, a class or a location
/// subtree names the roles that may edit, change status or retire the covered assets. Where several restrictions
/// cover one asset, the editor must hold a named role of each (the strictest reading). Viewing is unaffected.
/// </summary>
public sealed class RestrictionEvaluator(AppDbContext db, AssetAccess access)
{
    public async Task<RestrictionInfo> ForAssetAsync(Asset asset, CancellationToken ct)
    {
        var ancestors = db.Set<LocationClosure>().Where(c => c.DescendantId == asset.LocationId).Select(c => c.AncestorId);
        var restrictions = await db.Set<AssetEditRestriction>()
            .Where(r => r.Active && ((r.AppliesTo == "asset" && r.AssetId == asset.Id)
                                     || (r.AppliesTo == "asset_class" && r.AssetClassId == asset.AssetClassId)
                                     || (r.AppliesTo == "location_subtree" && r.LocationId != null && ancestors.Contains(r.LocationId.Value))))
            .Select(r => new { r.Id, r.Reason }).ToListAsync(ct);
        if (restrictions.Count == 0) return new RestrictionInfo(false, [], true, null);
        var ids = restrictions.Select(r => r.Id).ToList();
        var roles = await (from rr in db.Set<AssetEditRestrictionRole>()
                           join role in db.Set<Role>() on rr.RoleId equals role.Id
                           where ids.Contains(rr.RestrictionId)
                           select new { rr.RestrictionId, rr.RoleId, role.Name }).ToListAsync(ct);
        var mine = await access.RoleIdsAsync(ct);
        var holds = access.IsSystem || ids.All(id => roles.Any(r => r.RestrictionId == id && mine.Contains(r.RoleId)));
        var names = roles.Select(r => r.Name).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();
        return new RestrictionInfo(true, names, holds, restrictions.Select(r => r.Reason).FirstOrDefault(r => r is not null));
    }

    public static string Message(RestrictionInfo r) =>
        r.RoleNames.Count == 0
            ? "Editing this asset is restricted, and no role is named yet."
            : $"Editing this asset is restricted to named roles: {string.Join(", ", r.RoleNames)}.";

    public async Task EnsureCanEditAsync(Asset asset, CancellationToken ct)
    {
        var r = await ForAssetAsync(asset, ct);
        if (r.Restricted && !r.UserHoldsRole) throw new ForbiddenException(Message(r));
    }
}

/// <summary>Management of restrictions (ref-ast-edit-restrictions): add, set roles, deactivate; never deleted.</summary>
public sealed class RestrictionService(AppDbContext db, IAuditWriter audit, IAssetStructureReader structure)
{
    private static readonly string[] Kinds = ["asset", "asset_class", "location_subtree"];

    public async Task<IReadOnlyList<RestrictionView>> ListAsync(CancellationToken ct = default)
    {
        var rows = await db.Set<AssetEditRestriction>().OrderByDescending(r => r.Active).ThenByDescending(r => r.CreatedAt).ToListAsync(ct);
        return await ViewsAsync(rows, ct);
    }

    public async Task<RestrictionView> CreateAsync(SaveRestriction req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var errors = new Dictionary<string, string[]>();
        var kind = req.AppliesTo?.Trim();
        if (kind is null || !Kinds.Contains(kind)) errors["appliesTo"] = ["Choose what the restriction applies to: an asset, a class or a location subtree."];
        if (req.TargetId is null) errors["targetId"] = ["Choose the asset, class or location."];
        var roleIds = (req.RoleIds ?? []).Distinct().ToList();
        if (roleIds.Count == 0) errors["roleIds"] = ["Choose at least one role that may edit."];
        var reason = Clean(req.Reason);
        if (reason is { Length: > 500 }) errors["reason"] = ["Keep the reason to 500 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        var target = req.TargetId!.Value;
        var found = kind switch
        {
            "asset" => await db.Set<Asset>().AnyAsync(a => a.Id == target, ct),
            "asset_class" => await structure.ClassAsync(target, ct) is not null,
            _ => await structure.LocationAsync(target, ct) is not null,
        };
        if (!found) throw new ValidationException("targetId", "Choose the asset, class or location.");
        await EnsureRolesAsync(roleIds, ct);

        var r = new AssetEditRestriction
        {
            OrgId = orgId, Id = Ids.New(), AppliesTo = kind!, Reason = reason, Active = true,
            AssetId = kind == "asset" ? target : null, AssetClassId = kind == "asset_class" ? target : null, LocationId = kind == "location_subtree" ? target : null,
        };
        db.Add(r);
        await db.SaveChangesAsync(ct);
        foreach (var roleId in roleIds) db.Add(new AssetEditRestrictionRole { OrgId = orgId, Id = Ids.New(), RestrictionId = r.Id, RoleId = roleId });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("asset_restriction.created", "asset_edit_restriction", r.Id, null,
            new { applies_to = kind, target_id = target, role_ids = roleIds, reason }, reason), ct);
        return (await ViewsAsync([r], ct))[0];
    }

    public async Task<RestrictionView> SetRolesAsync(Guid id, SetRestrictionRoles req, CancellationToken ct = default)
    {
        var r = await db.Set<AssetEditRestriction>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Restriction");
        if (req.RowVersion != r.RowVersion) throw new ConcurrencyException();
        if (!r.Active) throw new ConflictException("This restriction is inactive.");
        var roleIds = (req.RoleIds ?? []).Distinct().ToList();
        if (roleIds.Count == 0) throw new ValidationException("roleIds", "Choose at least one role that may edit.");
        await EnsureRolesAsync(roleIds, ct);
        var current = await db.Set<AssetEditRestrictionRole>().Where(x => x.RestrictionId == id).ToListAsync(ct);
        var old = current.Select(x => x.RoleId).ToList();
        db.RemoveRange(current.Where(x => !roleIds.Contains(x.RoleId)));
        foreach (var roleId in roleIds.Where(x => !old.Contains(x))) db.Add(new AssetEditRestrictionRole { OrgId = r.OrgId, Id = Ids.New(), RestrictionId = id, RoleId = roleId });
        db.Entry(r).State = EntityState.Modified; // advance the restriction's row version with its role set
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("asset_restriction.roles_changed", "asset_edit_restriction", id, new { role_ids = old }, new { role_ids = roleIds }), ct);
        return (await ViewsAsync([r], ct))[0];
    }

    public async Task<RestrictionView> DeactivateAsync(Guid id, DeactivateRestriction req, CancellationToken ct = default)
    {
        var r = await db.Set<AssetEditRestriction>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Restriction");
        if (req.RowVersion != r.RowVersion) throw new ConcurrencyException();
        if (!r.Active) throw new ConflictException("This restriction is already inactive.");
        var reason = Clean(req.Reason) ?? throw new ValidationException("reason", "Give a reason.");
        if (reason.Length > 500) throw new ValidationException("reason", "Keep the reason to 500 characters.");
        r.Active = false;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("asset_restriction.deactivated", "asset_edit_restriction", id, new { active = true }, new { active = false }, reason), ct);
        return (await ViewsAsync([r], ct))[0];
    }

    private async Task EnsureRolesAsync(List<Guid> roleIds, CancellationToken ct)
    {
        var found = await db.Set<Role>().CountAsync(x => roleIds.Contains(x.Id) && x.Status == "active", ct);
        if (found != roleIds.Count) throw new ValidationException("roleIds", "Choose active roles of this organization.");
    }

    private async Task<List<RestrictionView>> ViewsAsync(List<AssetEditRestriction> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Id).ToList();
        var roles = await (from rr in db.Set<AssetEditRestrictionRole>()
                           join role in db.Set<Role>() on rr.RoleId equals role.Id
                           where ids.Contains(rr.RestrictionId)
                           select new { rr.RestrictionId, role.Id, role.Name }).ToListAsync(ct);
        var assetIds = rows.Where(r => r.AssetId != null).Select(r => r.AssetId!.Value).ToList();
        var assets = await db.Set<Asset>().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => $"{a.Tag} {a.Name}", ct);
        var classes = (await structure.ClassesAsync(ct)).ToDictionary(c => c.Id, c => c.Name);
        var paths = await structure.PathsAsync(rows.Where(r => r.LocationId != null).Select(r => r.LocationId!.Value), ct);
        var creatorIds = rows.Select(r => r.CreatedBy).Distinct().ToList();
        var names = await db.Set<AppUser>().Where(u => creatorIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return rows.Select(r =>
        {
            var target = r.AssetId ?? r.AssetClassId ?? r.LocationId!.Value;
            var label = r.AppliesTo switch
            {
                "asset" => assets.GetValueOrDefault(target, "Asset"),
                "asset_class" => classes.GetValueOrDefault(target, "Class"),
                _ => paths.TryGetValue(target, out var p) ? p.Path : "Location",
            };
            return new RestrictionView(r.Id, r.AppliesTo, target, label,
                roles.Where(x => x.RestrictionId == r.Id).OrderBy(x => x.Name).Select(x => new LookupItem(x.Id, x.Name, true)).ToList(),
                r.Reason, r.Active, r.CreatedAt, names.GetValueOrDefault(r.CreatedBy, "Unknown"), r.RowVersion);
        }).ToList();
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
