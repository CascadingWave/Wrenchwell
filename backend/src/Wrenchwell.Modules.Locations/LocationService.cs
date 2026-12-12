using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Locations.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Locations;

/// <summary>
/// The location tree (AST-01, PLT-11, amendment A23, PDM section 5). A site is the root node (created by SiteService);
/// buildings, floors, rooms and any licensee node type sit below it to any depth. Every parent change rewrites the
/// closure rows in the same transaction, a subtree move is one action under a lock with one audit event and one
/// location_move row, a node can never be placed under itself or its own descendants (service check here; the closure
/// unique index and the deferred closure trigger make a cycle unrepresentable in the database). Locations are closed and
/// reopened, never deleted. A user sees only the nodes under the sites of their site scope; anything else is "not found".
/// </summary>
public sealed partial class LocationService(
    AppDbContext db, IAuditWriter audit, ActorContext actor, IAccessEvaluator access, ILocationDirectory directory, RuleLookup rules,
    IRetentionStamper stamper, IClock clock, ILogger<LocationService> log, LocationFields fields)
{
    public const string RuleSet = "platform.location_defaults";
    public const string DepthRuleKey = "location.depth_warning_levels";
    private const int AssetsShown = 50;

    // ---------------------------------------------------------------- reads

    /// <summary>Children of a parent (or the sites in scope when no parent is given), with child counts for expand/collapse.</summary>
    public async Task<LocationTreeLevel> TreeAsync(Guid? parentId, bool includeClosed, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(Actions.View, ct);
        int level;
        IQueryable<LocationNode> q;
        if (parentId is { } p)
        {
            await LoadAsync(p, Actions.View, ct);
            level = await db.Set<LocationClosure>().CountAsync(c => c.DescendantId == p, ct) + 1;
            q = db.Set<LocationNode>().Where(n => n.ParentId == p);
        }
        else
        {
            level = 1;
            q = Visible(db.Set<LocationNode>().Where(n => n.IsRoot), scope);
        }

        if (!includeClosed) q = q.Where(n => n.Status == "active");
        var rows = await (from n in q
                          join t in db.Set<LocationNodeType>() on n.NodeTypeId equals t.Id
                          orderby n.NameNormalized, n.Id
                          select new
                          {
                              n.Id, n.Name, n.ShortCode, n.NodeTypeId, TypeName = t.Name, n.ParentId, n.IsRoot, n.Status,
                              Children = db.Set<LocationNode>().Count(c => c.ParentId == n.Id && (includeClosed || c.Status == "active")),
                          }).ToListAsync(ct);
        var items = rows.Select(r => new LocationTreeNode(r.Id, r.Name, r.ShortCode, r.NodeTypeId, r.TypeName, r.ParentId, r.IsRoot, r.Status, level, r.Children)).ToList();
        var levels = await TreeLevelsAsync(scope, ct);
        return new LocationTreeLevel(items, levels, await GuidanceAsync(levels, ct));
    }

    /// <summary>Search by name, short code or description (stored tsvector, prefix match) with the full path of each hit.</summary>
    /// <summary>Server sort (UX1 contract E): name, short code and status; default name ascending.</summary>
    private static readonly SortMap<LocationNode> ListSorts = SortMap<LocationNode>.By(n => n.Id)
        .Key("name", n => n.NameNormalized).Key("shortCode", n => n.ShortCode).Key("status", n => n.Status);

    public Task<LocationPage> SearchAsync(string? search, Guid? nodeTypeId, bool includeClosed, int page, int pageSize, CancellationToken ct = default) =>
        SearchAsync(search, nodeTypeId, includeClosed, page, pageSize, SortRequest.None, ct);

    public async Task<LocationPage> SearchAsync(string? search, Guid? nodeTypeId, bool includeClosed, int page, int pageSize, SortRequest? sort, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(Actions.View, ct);
        var max = await rules.IntAsync(RuleSets.Operational, "page.max_size", ct);
        pageSize = Math.Clamp(pageSize <= 0 ? 25 : pageSize, 1, max);
        page = Math.Max(page, 1);
        var q = Visible(db.Set<LocationNode>(), scope);
        if (!includeClosed) q = q.Where(n => n.Status == "active");
        if (nodeTypeId is { } t) q = q.Where(n => n.NodeTypeId == t);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var words = Words().Matches(search).Select(m => m.Value.ToLowerInvariant()).Take(8).ToList();
            if (words.Count == 0) return new LocationPage([], 0, page, pageSize);
            var query = string.Join(" & ", words.Select(w => w + ":*"));
            q = q.Where(n => n.SearchVector.Matches(EF.Functions.ToTsQuery("simple", query)));
        }

        var total = await q.CountAsync(ct);
        var ordered = ListSorts.Apply(q, sort) ?? q.OrderBy(n => n.NameNormalized).ThenBy(n => n.Id);
        var pageIds = await ordered.Skip((page - 1) * pageSize).Take(pageSize).Select(n => n.Id).ToListAsync(ct);
        var rows = (await (from n in db.Set<LocationNode>()
                           join ty in db.Set<LocationNodeType>() on n.NodeTypeId equals ty.Id
                           where pageIds.Contains(n.Id)
                           select new { n.Id, n.Name, n.ShortCode, n.NodeTypeId, TypeName = ty.Name, n.Status })
            .ToListAsync(ct)).OrderBy(r => pageIds.IndexOf(r.Id)).ToList();
        var ids = rows.Select(r => r.Id).ToList();
        var paths = await directory.PathTextsAsync(ids, ct);
        var levels = await db.Set<LocationClosure>().Where(c => ids.Contains(c.DescendantId)).GroupBy(c => c.DescendantId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return new LocationPage(
            rows.Select(r => new LocationSearchRow(r.Id, r.Name, r.ShortCode, r.NodeTypeId, r.TypeName, paths.GetValueOrDefault(r.Id, r.Name), r.Status, levels.GetValueOrDefault(r.Id, 1))).ToList(),
            total, page, pageSize);
    }

    public async Task<LocationDetail> GetAsync(Guid id, CancellationToken ct = default)
    {
        var node = await LoadAsync(id, Actions.View, ct);
        // Run 9 R4 (PEN-40-AC1, AC2): the location's custom field values and live pack flags
        var detail = await DetailAsync(node, ct);
        var extra = await fields.OfLocationAsync(node.Id, detail.SiteId, ct);
        // Run 9 R5 (PEN-37-AC6, A13, T8): the open holds of the node, and of its child nodes (a portion of the building), never those of assets in it
        var own = await R5Reads.HoldsAsync(db, Wrenchwell.Data.Entities.R5Values.SubjectLocation, [node.Id], ct);
        // the holds of the assets located at this node show here too (PEN-37-AC1: "on the asset detail, its location and the QR landing")
        var assetsHere = await db.Set<Wrenchwell.Data.Entities.Asset>().AsNoTracking().Where(a => a.LocationId == node.Id).Select(a => a.Id).ToListAsync(ct);
        own = [.. own, .. await R5Reads.HoldsAsync(db, Wrenchwell.Data.Entities.R5Values.SubjectAsset, assetsHere, ct)];
        var children = await R5Reads.DescendantLocationsAsync(db, node.Id, ct);
        var below = await R5Reads.HoldsAsync(db, Wrenchwell.Data.Entities.R5Values.SubjectLocation, children, ct);
        var names = await db.Set<Wrenchwell.Data.Entities.LocationNode>().AsNoTracking().Where(n => children.Contains(n.Id) || n.Id == node.Id).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        LocationHoldView View(R5Reads.OpenHold h) => new(h.Id, h.State, h.TargetKind == Wrenchwell.Data.Entities.R5Values.SubjectLocation ? h.TargetId : node.Id,
            names.GetValueOrDefault(h.TargetKind == Wrenchwell.Data.Entities.R5Values.SubjectLocation ? h.TargetId : node.Id), h.ReasonLabel, h.ReasonNote, h.StartedAt,
            h.TargetKind, h.TargetId);
        return detail with
        {
            Fields = extra.Fields, PackFlags = extra.PackFlags, AvailableFlags = extra.AvailableFlags, Holds = [.. own.Select(View)], ChildHolds = [.. below.Select(View)],
            AsOf = clock.UtcNow,
        };
    }

    public async Task<IReadOnlyList<LocationMoveView>> MovesAsync(Guid id, CancellationToken ct = default)
    {
        await LoadAsync(id, Actions.View, ct);
        return await MoveRowsAsync(id, ct);
    }

    // ---------------------------------------------------------------- writes

    /// <summary>Add a node under a parent (scr-ast-location-add). Sites are added on Add site.</summary>
    public async Task<LocationDetail> CreateAsync(LocationInput input, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var errors = FieldErrors(input.Name, input.ShortCode, input.Description, input.ExternalKey);
        if (input.NodeTypeId is null) errors["nodeTypeId"] = ["Choose a node type."];
        if (input.ParentId is null) errors["parentId"] = ["Choose the parent location."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var type = await db.Set<LocationNodeType>().SingleOrDefaultAsync(t => t.Id == input.NodeTypeId, ct)
                   ?? throw new ValidationException("nodeTypeId", "Choose a node type from the list.");
        if (type.IsRootType) throw new ValidationException("nodeTypeId", "A site is added on the Add site screen.");
        if (!type.Active) throw new ValidationException("nodeTypeId", "This node type is inactive. Choose another type.");

        var parent = await LoadAsync(input.ParentId!.Value, Actions.Create, ct);
        if (!await directory.IsOpenForNewAssetsAsync(parent.Id, ct))
        {
            throw new ValidationException("parentId", "The parent location or its site is closed. Nothing new can be placed under it.");
        }

        await CheckAllowedUnderAsync(type, parent.NodeTypeId, "nodeTypeId", ct);
        var code = input.ShortCode!.Trim();
        await CheckSiblingCodeAsync(parent.Id, code, null, ct);
        await CheckExternalKeyAsync(input.ExternalKey, null, ct);

        var node = new LocationNode
        {
            OrgId = orgId, Id = Ids.New(), Name = input.Name!.Trim(), ShortCode = code, NodeTypeId = type.Id, ParentId = parent.Id, IsRoot = false,
            Description = Blank(input.Description), ExternalKey = Blank(input.ExternalKey), Status = "active",
        };
        db.Add(node);
        var ancestors = await db.Set<LocationClosure>().Where(c => c.DescendantId == parent.Id).ToListAsync(ct);
        foreach (var a in ancestors) db.Add(new LocationClosure { OrgId = orgId, AncestorId = a.AncestorId, DescendantId = node.Id, Depth = a.Depth + 1 });
        db.Add(new LocationClosure { OrgId = orgId, AncestorId = node.Id, DescendantId = node.Id, Depth = 0 });
        await db.SaveChangesAsync(ct);

        var site = await directory.SiteOfAsync(node.Id, ct);
        var path = (await directory.PathTextsAsync([node.Id], ct)).GetValueOrDefault(node.Id);
        await audit.WriteAsync(new AuditEntry("location.created", "location_node", node.Id, null,
            new { name = node.Name, short_code = node.ShortCode, node_type = type.Name, parent_id = parent.Id, path, description = node.Description, external_key = node.ExternalKey },
            SiteId: site), ct);
        return await DetailAsync(node, ct);
    }

    /// <summary>Edit name, node type, short code, description, external key (scr-ast-location-detail Overview).</summary>
    public async Task<LocationDetail> UpdateAsync(Guid id, LocationUpdate u, CancellationToken ct = default)
    {
        var node = await LoadAsync(id, Actions.Edit, ct);
        if (u.RowVersion != node.RowVersion) throw new ConcurrencyException();
        if (node.IsRoot) throw new ConflictException("A site is edited on the site screen.");
        if (node.Status == "closed") throw new ConflictException("This location is closed. Reopen it to make changes.");
        var errors = FieldErrors(u.Name, u.ShortCode, u.Description, u.ExternalKey);
        if (u.NodeTypeId is null) errors["nodeTypeId"] = ["Choose a node type."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var oldType = await db.Set<LocationNodeType>().SingleAsync(t => t.Id == node.NodeTypeId, ct);
        var type = oldType;
        if (u.NodeTypeId != node.NodeTypeId)
        {
            type = await db.Set<LocationNodeType>().SingleOrDefaultAsync(t => t.Id == u.NodeTypeId, ct)
                   ?? throw new ValidationException("nodeTypeId", "Choose a node type from the list.");
            if (type.IsRootType) throw new ValidationException("nodeTypeId", "Only a site can have the site type.");
            if (!type.Active) throw new ValidationException("nodeTypeId", "This node type is inactive. Choose another type.");
            var parent = await db.Set<LocationNode>().SingleAsync(n => n.Id == node.ParentId, ct);
            await CheckAllowedUnderAsync(type, parent.NodeTypeId, "nodeTypeId", ct);
            var childTypes = await db.Set<LocationNode>().Where(n => n.ParentId == node.Id).Select(n => n.NodeTypeId).Distinct().ToListAsync(ct);
            foreach (var ctId in childTypes)
            {
                var childType = await db.Set<LocationNodeType>().SingleAsync(t => t.Id == ctId, ct);
                if (!await IsAllowedUnderAsync(childType.Id, type.Id, ct))
                {
                    throw new ValidationException("nodeTypeId", $"A {childType.Name} below this location cannot sit under a {type.Name}.");
                }
            }
        }

        var code = u.ShortCode!.Trim();
        await CheckSiblingCodeAsync(node.ParentId!.Value, code, node.Id, ct);
        await CheckExternalKeyAsync(u.ExternalKey, node.Id, ct);

        var old = new Dictionary<string, object?> { ["name"] = node.Name, ["node_type"] = oldType.Name, ["short_code"] = node.ShortCode, ["description"] = node.Description, ["external_key"] = node.ExternalKey };
        node.Name = u.Name!.Trim();
        node.NodeTypeId = type.Id;
        node.ShortCode = code;
        node.Description = Blank(u.Description);
        node.ExternalKey = Blank(u.ExternalKey);
        var now = new Dictionary<string, object?> { ["name"] = node.Name, ["node_type"] = type.Name, ["short_code"] = node.ShortCode, ["description"] = node.Description, ["external_key"] = node.ExternalKey };
        var changedOld = old.Where(kv => !Equals(kv.Value, now[kv.Key])).ToDictionary(kv => kv.Key, kv => kv.Value);
        if (changedOld.Count == 0) return await DetailAsync(node, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("location.updated", "location_node", node.Id, changedOld,
            changedOld.Keys.ToDictionary(k => k, k => now[k]), SiteId: await directory.SiteOfAsync(node.Id, ct)), ct);
        return await DetailAsync(node, ct);
    }

    /// <summary>
    /// Subtree move (AST-01 AC4/AC5, fn-ast-hierarchy-integrity, PDM H8): one action, under a lock, with the closure rows
    /// rewritten in the same transaction, one audit event on the moved node and one location_move row. Moves in an
    /// organization are serialized by a transaction-scoped advisory lock, so two concurrent moves can never combine into a
    /// cycle; the moved node's row is also locked. A move across sites needs edit permission on both sites.
    /// </summary>
    public async Task<MoveResult> MoveAsync(Guid id, MoveLocation req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var errors = new Dictionary<string, string[]>();
        if (req.NewParentId is null) errors["newParentId"] = ["Choose the new parent location."];
        var reason = (req.Reason ?? string.Empty).Trim();
        if (reason.Length == 0) errors["reason"] = ["Give a reason for the move."];
        else if (reason.Length > 500) errors["reason"] = ["Keep the reason to 500 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var lockKey = "wrenchwell.location_move." + orgId.ToString("N");
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.location_node WHERE org_id = {orgId} AND id = {id} FOR UPDATE", ct);

        var node = await LoadAsync(id, Actions.Edit, ct);
        await db.Entry(node).ReloadAsync(ct); // read after the lock: the latest committed parent and version
        if (node.IsRoot) throw new ConflictException("A site cannot be moved.");
        if (req.RowVersion != node.RowVersion) throw new ConcurrencyException();
        if (node.Status == "closed") throw new ConflictException("This location is closed. Reopen it to move it.");
        var target = await LoadAsync(req.NewParentId!.Value, Actions.Edit, ct);
        if (target.Id == node.ParentId) throw new ValidationException("newParentId", "The location is already under this parent.");
        var intoOwnSubtree = target.Id == node.Id
                             || await db.Set<LocationClosure>().AnyAsync(c => c.AncestorId == node.Id && c.DescendantId == target.Id, ct);
        if (intoOwnSubtree) throw new ValidationException("newParentId", "A location cannot be moved under itself or one of its own descendants (that would make a cycle).");
        if (!await directory.IsOpenForNewAssetsAsync(target.Id, ct))
        {
            throw new ValidationException("newParentId", "The new parent location or its site is closed. Nothing can be moved under it.");
        }

        var type = await db.Set<LocationNodeType>().SingleAsync(t => t.Id == node.NodeTypeId, ct);
        await CheckAllowedUnderAsync(type, target.NodeTypeId, "newParentId", ct);
        if (node.ShortCode is { } code) await CheckSiblingCodeAsync(target.Id, code, node.Id, ct, "newParentId");

        var subtree = await db.Set<LocationClosure>().Where(c => c.AncestorId == node.Id).Select(c => c.DescendantId).ToListAsync(ct);
        var assetsAffected = await db.Set<Asset>().CountAsync(a => subtree.Contains(a.LocationId), ct);
        var oldParentId = node.ParentId!.Value;
        var paths = await directory.PathTextsAsync([oldParentId, target.Id], ct);
        var oldSite = await directory.SiteOfAsync(node.Id, ct);

        // closure rewrite (PDM H8): unlink the subtree from its old ancestors, link it to the new parent's ancestors.
        // The id sets are read first so the delete is one table keyed by arrays: no join for the planner to get wrong
        // when statistics are stale after a bulk load (D50: a semi-join plan took 25 s for a 500-node subtree).
        var oldAncestors = (await db.Set<LocationClosure>().Where(c => c.DescendantId == node.Id && c.AncestorId != node.Id)
            .Select(c => c.AncestorId).ToListAsync(ct)).ToArray();
        var subtreeIds = subtree.ToArray();
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM app.location_closure c
            WHERE c.org_id = {orgId} AND c.ancestor_id = ANY({oldAncestors}) AND c.descendant_id = ANY({subtreeIds})
            """, ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO app.location_closure (org_id, ancestor_id, descendant_id, depth)
            SELECT {orgId}, p.ancestor_id, s.descendant_id, p.depth + s.depth + 1
            FROM app.location_closure p
            JOIN app.location_closure s ON s.org_id = {orgId} AND s.ancestor_id = {node.Id}
            WHERE p.org_id = {orgId} AND p.descendant_id = {target.Id}
            """, ct);
        node.ParentId = target.Id;
        var move = new LocationMove
        {
            OrgId = orgId, Id = Ids.New(), LocationNodeId = node.Id, PreviousParentId = oldParentId, NewParentId = target.Id, MovedAt = clock.UtcNow,
            Reason = reason, AssetsAffectedCount = assetsAffected,
        };
        db.Add(move);
        await db.SaveChangesAsync(ct);

        var newSite = await directory.SiteOfAsync(node.Id, ct);
        await audit.WriteAsync(new AuditEntry("location.moved", "location_node", node.Id,
            new { parent_id = oldParentId, parent_path = paths.GetValueOrDefault(oldParentId), site_id = oldSite },
            new { parent_id = target.Id, parent_path = paths.GetValueOrDefault(target.Id), site_id = newSite, nodes_moved = subtree.Count, assets_affected = assetsAffected, move_id = move.Id },
            reason, SiteId: newSite), ct);
        log.LogInformation("Location subtree moved: {Nodes} nodes, {Assets} assets affected", subtree.Count, assetsAffected);
        return new MoveResult(await DetailAsync(node, ct), move.Id, subtree.Count, assetsAffected);
    }

    /// <summary>
    /// Close (FS scr-ast-location-detail: allowed with children and assets; they remain, readable). Nothing is cascaded:
    /// a closed node blocks new placements in its whole subtree through <see cref="ILocationDirectory.IsOpenForNewAssetsAsync"/>.
    /// The retention stamp of the location starts at closure (record type 'location', trigger 'closed').
    /// </summary>
    public Task<LocationDetail> CloseAsync(Guid id, LocationStatusChange change, CancellationToken ct = default) => SetStatusAsync(id, "closed", change, ct);

    public Task<LocationDetail> ReopenAsync(Guid id, LocationStatusChange change, CancellationToken ct = default) => SetStatusAsync(id, "active", change, ct);

    private async Task<LocationDetail> SetStatusAsync(Guid id, string status, LocationStatusChange change, CancellationToken ct)
    {
        var node = await LoadAsync(id, Actions.Close, ct);
        if (change.RowVersion != node.RowVersion) throw new ConcurrencyException();
        if (node.IsRoot) throw new ConflictException(status == "closed" ? "A site is closed on the site screen." : "A site is reopened on the site screen.");
        var reason = (change.Reason ?? string.Empty).Trim();
        if (reason.Length == 0) throw new ValidationException("reason", "Give a reason.");
        if (reason.Length > 500) throw new ValidationException("reason", "Keep the reason to 500 characters.");
        if (node.Status == status) throw new ConflictException(status == "closed" ? "This location is already closed." : "This location is already open.");
        if (status == "active" && await ClosedAncestorAsync(node.Id, ct) is { } closedAbove)
        {
            throw new ConflictException($"{closedAbove} above this location is closed. Reopen it first.");
        }

        var old = node.Status;
        node.Status = status;
        await db.SaveChangesAsync(ct);
        if (status == "closed") await stamper.StampAsync("location", node.Id, clock.UtcNow, ct);
        await audit.WriteAsync(new AuditEntry(status == "closed" ? "location.closed" : "location.reopened", "location_node", node.Id,
            new { status = old }, new { status }, reason, SiteId: await directory.SiteOfAsync(node.Id, ct)), ct);
        return await DetailAsync(node, ct);
    }

    // ---------------------------------------------------------------- rules and helpers

    /// <summary>The depth guidance (soft warning, never a block) from rule data; tolerant of a missing rule (logged).</summary>
    [RuleGoverned]
    public async Task<DepthGuidance> GuidanceAsync(int levels, CancellationToken ct = default)
    {
        try
        {
            var rule = await rules.GetAsync(RuleSet, DepthRuleKey, null, ct);
            var warnAbove = (int?)rule.Number;
            return new DepthGuidance(warnAbove, rule.Citation, warnAbove is { } w && levels > w);
        }
        catch (InvalidOperationException)
        {
            log.LogWarning("Rule {Set}/{Key} has no approved value; the location depth guidance is not shown", RuleSet, DepthRuleKey);
            return new DepthGuidance(null, null, false);
        }
    }

    private async Task<int> TreeLevelsAsync(SiteSet? scope, CancellationToken ct)
    {
        var q = db.Set<LocationClosure>().AsQueryable();
        if (scope is not null && !scope.AllSites)
        {
            var sites = scope.SiteIds.ToList();
            q = q.Where(c => sites.Contains(c.AncestorId));
        }

        return (await q.MaxAsync(c => (int?)c.Depth, ct) ?? -1) + 1;
    }

    private async Task<LocationDetail> DetailAsync(LocationNode node, CancellationToken ct)
    {
        var typeName = await db.Set<LocationNodeType>().Where(t => t.Id == node.NodeTypeId).Select(t => t.Name).SingleAsync(ct);
        var path = await directory.AncestorPathAsync(node.Id, ct);
        var siteNode = path[0];
        var site = await db.Set<Site>().Where(s => s.Id == siteNode.Id).Select(s => new { s.TimeZone }).SingleOrDefaultAsync(ct);
        var children = await (from c in db.Set<LocationNode>()
                              join t in db.Set<LocationNodeType>() on c.NodeTypeId equals t.Id
                              where c.ParentId == node.Id
                              orderby c.NameNormalized
                              select new LocationChildRow(c.Id, c.Name, c.ShortCode, t.Name, c.Status)).ToListAsync(ct);
        var assetCount = await db.Set<Asset>().CountAsync(a => a.LocationId == node.Id, ct);
        var assets = await db.Set<Asset>().Where(a => a.LocationId == node.Id).OrderBy(a => a.TagNormalized).Take(AssetsShown)
            .Select(a => new LocationAssetRow(a.Id, a.Tag, a.Name, a.Status)).ToListAsync(ct);
        var parentPath = path.Count > 1 ? string.Join(" / ", path.Take(path.Count - 1).Select(p => p.Name)) : null;
        var closedAbove = path.Take(path.Count - 1).LastOrDefault(p => p.Status == "closed")?.Name;
        var updatedBy = await db.Set<AppUser>().Where(x => x.Id == node.UpdatedBy).Select(x => x.FullName).SingleOrDefaultAsync(ct);
        return new LocationDetail(node.Id, node.Name, node.ShortCode, node.NodeTypeId, typeName, node.ParentId, parentPath, node.IsRoot, node.Description, node.ExternalKey,
            node.Status, node.RowVersion, siteNode.Id, siteNode.Name, siteNode.ShortCode, site?.TimeZone ?? string.Empty, path.Count, path, closedAbove,
            await GuidanceAsync(path.Count, ct), children, assetCount, assets, await MoveRowsAsync(node.Id, ct), node.UpdatedAt, updatedBy);
    }

    private async Task<IReadOnlyList<LocationMoveView>> MoveRowsAsync(Guid id, CancellationToken ct)
    {
        var moves = await (from m in db.Set<LocationMove>()
                           join u in db.Set<AppUser>() on m.CreatedBy equals u.Id into us
                           from u in us.DefaultIfEmpty()
                           where m.LocationNodeId == id
                           orderby m.MovedAt descending
                           select new { m, ByName = u != null ? u.FullName : SystemActor.Name }).ToListAsync(ct);
        var paths = await directory.PathTextsAsync(moves.SelectMany(x => new[] { x.m.PreviousParentId, x.m.NewParentId }), ct);
        return moves.Select(x => new LocationMoveView(x.m.Id, x.m.MovedAt, x.ByName, x.m.PreviousParentId, paths.GetValueOrDefault(x.m.PreviousParentId, string.Empty),
            x.m.NewParentId, paths.GetValueOrDefault(x.m.NewParentId, string.Empty), x.m.Reason, x.m.AssetsAffectedCount)).ToList();
    }

    /// <summary>The node, or not found when absent, in another organization, or outside the user's site scope for the action.</summary>
    internal async Task<LocationNode> LoadAsync(Guid id, string action, CancellationToken ct)
    {
        var node = await db.Set<LocationNode>().SingleOrDefaultAsync(n => n.Id == id, ct) ?? throw new NotFoundException("Location");
        var scope = await ScopeAsync(action, ct);
        if (scope is not null && !scope.AllSites)
        {
            var site = await directory.SiteOfAsync(id, ct);
            if (site is null || !scope.SiteIds.Contains(site.Value)) throw new NotFoundException("Location");
        }

        return node;
    }

    private IQueryable<LocationNode> Visible(IQueryable<LocationNode> q, SiteSet? scope)
    {
        if (scope is null || scope.AllSites) return q;
        var sites = scope.SiteIds.ToList();
        return q.Where(n => db.Set<LocationClosure>().Any(c => c.DescendantId == n.Id && sites.Contains(c.AncestorId)));
    }

    /// <summary>The user's site set for locations.&lt;action&gt;; null for a system actor (all sites); an empty set when not granted.</summary>
    private async Task<SiteSet?> ScopeAsync(string action, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return null;
        var a = await access.ForUserAsync(actor.ActorId, null, ct);
        return a.Grants.TryGetValue($"{Areas.Locations}.{action}", out var set) ? set : new SiteSet(false, new HashSet<Guid>());
    }

    private async Task<string?> ClosedAncestorAsync(Guid id, CancellationToken ct) =>
        await (from c in db.Set<LocationClosure>()
               join a in db.Set<LocationNode>() on c.AncestorId equals a.Id
               where c.DescendantId == id && c.Depth > 0 && a.Status == "closed"
               orderby c.Depth
               select a.Name).FirstOrDefaultAsync(ct);

    /// <summary>A type with no allowed-parent rows may sit under any node; otherwise only under the listed parent types.</summary>
    private async Task<bool> IsAllowedUnderAsync(Guid typeId, Guid parentTypeId, CancellationToken ct)
    {
        var allowed = await db.Set<LocationNodeTypeAllowedParent>().Where(a => a.NodeTypeId == typeId).Select(a => a.ParentTypeId).ToListAsync(ct);
        return allowed.Count == 0 || allowed.Contains(parentTypeId);
    }

    private async Task CheckAllowedUnderAsync(LocationNodeType type, Guid parentTypeId, string field, CancellationToken ct)
    {
        if (await IsAllowedUnderAsync(type.Id, parentTypeId, ct)) return;
        var parentType = await db.Set<LocationNodeType>().Where(t => t.Id == parentTypeId).Select(t => t.Name).SingleAsync(ct);
        throw new ValidationException(field, $"A {type.Name} cannot be placed under a {parentType}. Allowed parent types are set on Location types.");
    }

    private async Task CheckSiblingCodeAsync(Guid parentId, string code, Guid? self, CancellationToken ct, string field = "shortCode")
    {
        var normalized = code.ToLowerInvariant();
        if (await db.Set<LocationNode>().AnyAsync(n => n.ParentId == parentId && n.Id != self && n.ShortCode != null && n.ShortCode.ToLower() == normalized, ct))
        {
            throw new ValidationException(field, $"Short code {code} is already used under this parent.");
        }
    }

    private async Task CheckExternalKeyAsync(string? externalKey, Guid? self, CancellationToken ct)
    {
        var key = Blank(externalKey);
        if (key is null) return;
        if (await db.Set<LocationNode>().AnyAsync(n => n.ExternalKey == key && n.Id != self, ct))
        {
            throw new ValidationException("externalKey", "Another location already has this external key.");
        }
    }

    private static Dictionary<string, string[]> FieldErrors(string? name, string? shortCode, string? description, string? externalKey)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(name)) errors["name"] = ["Name is required."];
        else if (name.Trim().Length > 200) errors["name"] = ["Keep the name to 200 characters."];
        if (string.IsNullOrWhiteSpace(shortCode)) errors["shortCode"] = ["Short code is required."];
        else if (shortCode.Trim().Length > 40) errors["shortCode"] = ["Keep the short code to 40 characters."];
        if (description is { } d && d.Trim().Length > 2000) errors["description"] = ["Keep the description to 2000 characters."];
        if (externalKey is { } k && k.Trim().Length > 100) errors["externalKey"] = ["Keep the external key to 100 characters."];
        return errors;
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Words();
}
