using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Locations.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Locations;

/// <summary>
/// Location node types (ref-ast-location-types, AST-01 AC3): the licensee's own labels (building, floor or area, room ...)
/// added and renamed without a code change; the site type is the only root type and is created with the organization;
/// a type in use is made inactive, never deleted. Allowed parent types limit where a type may be placed; a type with no
/// allowed parents may sit under any node. Changing the allowed parents affects new placements and moves only.
/// </summary>
public sealed class LocationTypeService(AppDbContext db, IAuditWriter audit)
{
    public const string RootTypeName = "Site";

    public async Task<IReadOnlyList<LocationTypeView>> ListAsync(CancellationToken ct = default)
    {
        var types = await db.Set<LocationNodeType>().OrderByDescending(t => t.IsRootType).ThenBy(t => t.NameNormalized).ToListAsync(ct);
        var allowed = await db.Set<LocationNodeTypeAllowedParent>().ToListAsync(ct);
        var counts = await db.Set<LocationNode>().GroupBy(n => n.NodeTypeId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return types.Select(t => View(t, allowed, counts.GetValueOrDefault(t.Id))).ToList();
    }

    public async Task<LocationTypeView> CreateAsync(SaveLocationType req, CancellationToken ct = default)
    {
        var (name, guidance) = Validate(req);
        await CheckNameAsync(name, null, ct);
        var parents = await ParentsAsync(req.AllowedParentTypeIds, null, ct);
        var type = new LocationNodeType { Id = Ids.New(), Name = name, LevelGuidance = guidance, IsRootType = false, Active = true };
        db.Add(type);
        foreach (var p in parents) db.Add(new LocationNodeTypeAllowedParent { Id = Ids.New(), NodeTypeId = type.Id, ParentTypeId = p });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("location_type.created", "location_node_type", type.Id, null,
            new { name, level_guidance = guidance, allowed_parent_type_ids = parents }, Clean(req.Note)), ct);
        return await GetAsync(type.Id, ct);
    }

    public async Task<LocationTypeView> UpdateAsync(Guid id, SaveLocationType req, CancellationToken ct = default)
    {
        var type = await db.Set<LocationNodeType>().SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Location type");
        if (req.RowVersion != type.RowVersion) throw new ConcurrencyException();
        var (name, guidance) = Validate(req);
        await CheckNameAsync(name, id, ct);
        var parents = type.IsRootType ? [] : await ParentsAsync(req.AllowedParentTypeIds, id, ct);
        if (type.IsRootType && req.AllowedParentTypeIds is { Count: > 0 }) throw new ValidationException("allowedParentTypeIds", "The site type is the root; it has no parent types.");
        var current = await db.Set<LocationNodeTypeAllowedParent>().Where(a => a.NodeTypeId == id).ToListAsync(ct);
        var old = new { name = type.Name, level_guidance = type.LevelGuidance, allowed_parent_type_ids = current.Select(a => a.ParentTypeId).Order().ToList() };
        type.Name = name;
        type.LevelGuidance = guidance;
        foreach (var gone in current.Where(a => !parents.Contains(a.ParentTypeId))) db.Remove(gone);
        foreach (var p in parents.Where(p => current.All(a => a.ParentTypeId != p))) db.Add(new LocationNodeTypeAllowedParent { Id = Ids.New(), NodeTypeId = id, ParentTypeId = p });
        db.Entry(type).State = EntityState.Modified; // the type's row version guards its allowed-parent set as well
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("location_type.updated", "location_node_type", id, old,
            new { name, level_guidance = guidance, allowed_parent_type_ids = parents.Order().ToList() }, Clean(req.Note)), ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Make inactive (or active again). A type in use stays on its nodes; inactive types cannot be chosen for new nodes.</summary>
    public async Task<LocationTypeView> SetActiveAsync(Guid id, bool active, LocationTypeStatusChange change, CancellationToken ct = default)
    {
        var type = await db.Set<LocationNodeType>().SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("Location type");
        if (type.IsRootType && !active) throw new ConflictException("The site type cannot be made inactive.");
        var reason = (change.Reason ?? string.Empty).Trim();
        if (reason.Length == 0) throw new ValidationException("reason", "Give a reason.");
        if (reason.Length > 500) throw new ValidationException("reason", "Keep the reason to 500 characters.");
        if (type.Active == active) throw new ConflictException(active ? "This type is already active." : "This type is already inactive.");
        type.Active = active;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(active ? "location_type.activated" : "location_type.deactivated", "location_node_type", id,
            new { active = !active }, new { active }, reason), ct);
        return await GetAsync(id, ct);
    }

    /// <summary>The site (root) type; created with the organization baseline (and by the first site if missing).</summary>
    public async Task<LocationNodeType> EnsureRootTypeAsync(CancellationToken ct = default)
    {
        var root = await db.Set<LocationNodeType>().SingleOrDefaultAsync(t => t.IsRootType, ct);
        if (root is not null) return root;
        root = new LocationNodeType { Id = Ids.New(), Name = RootTypeName, IsRootType = true, LevelGuidance = "Top level: one per site" };
        db.Add(root);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("location_type.created", "location_node_type", root.Id, null, new { name = root.Name, root = true }), ct);
        return root;
    }

    private async Task<LocationTypeView> GetAsync(Guid id, CancellationToken ct)
    {
        var t = await db.Set<LocationNodeType>().SingleAsync(x => x.Id == id, ct);
        var allowed = await db.Set<LocationNodeTypeAllowedParent>().Where(a => a.NodeTypeId == id).ToListAsync(ct);
        return View(t, allowed, await db.Set<LocationNode>().CountAsync(n => n.NodeTypeId == id, ct));
    }

    private static LocationTypeView View(LocationNodeType t, IEnumerable<LocationNodeTypeAllowedParent> allowed, int count) =>
        new(t.Id, t.Name, t.LevelGuidance, t.IsRootType, t.Active, allowed.Where(a => a.NodeTypeId == t.Id).Select(a => a.ParentTypeId).ToList(), count, t.RowVersion);

    private static (string Name, string? Guidance) Validate(SaveLocationType req)
    {
        var errors = new Dictionary<string, string[]>();
        var name = (req.Name ?? string.Empty).Trim();
        if (name.Length == 0) errors["name"] = ["Name is required."];
        else if (name.Length > 100) errors["name"] = ["Keep the name to 100 characters."];
        var guidance = string.IsNullOrWhiteSpace(req.LevelGuidance) ? null : req.LevelGuidance.Trim();
        if (guidance is { Length: > 500 }) errors["levelGuidance"] = ["Keep the guidance to 500 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        return (name, guidance);
    }

    private async Task CheckNameAsync(string name, Guid? self, CancellationToken ct)
    {
        var normalized = name.ToLowerInvariant();
        if (await db.Set<LocationNodeType>().AnyAsync(t => t.NameNormalized == normalized && t.Id != self, ct))
        {
            throw new ValidationException("name", "A location type with this name already exists.");
        }
    }

    /// <summary>Allowed parent types must exist in the organization (an id of another organization is simply not found).</summary>
    private async Task<List<Guid>> ParentsAsync(IReadOnlyList<Guid>? ids, Guid? self, CancellationToken ct)
    {
        var wanted = (ids ?? []).Distinct().ToList();
        if (wanted.Count == 0) return wanted;
        var found = await db.Set<LocationNodeType>().Where(t => wanted.Contains(t.Id)).Select(t => t.Id).ToListAsync(ct);
        if (self is { } s && wanted.Contains(s)) found.Add(s);
        if (found.Distinct().Count() != wanted.Count) throw new ValidationException("allowedParentTypeIds", "Choose parent types from the list.");
        return wanted;
    }

    private static string? Clean(string? note)
    {
        var n = note?.Trim();
        if (n is { Length: > 500 }) throw new ValidationException("note", "Keep the note to 500 characters.");
        return string.IsNullOrEmpty(n) ? null : n;
    }
}
