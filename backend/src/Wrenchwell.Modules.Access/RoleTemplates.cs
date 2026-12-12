using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Access;

public sealed record RoleTemplateGrantView(string Area, string Verb);

public sealed record RoleTemplateInstanceView(Guid RoleId, Guid UserId, Guid? SiteId, string Reason, DateTimeOffset CreatedAt);

public sealed record RoleTemplateView(string Code, string Label, string? Family, bool PerSite, IReadOnlyList<RoleTemplateGrantView> Grants,
    IReadOnlyList<RoleTemplateInstanceView> Instances);

public sealed record InstantiateRoleTemplate(Guid? UserId, Guid? SiteId, string? Reason);

public sealed record RoleTemplateInstanceCreated(Guid RoleId, string TemplateCode, Guid UserId, Guid SiteId);

/// <summary>
/// Run 12 R1c (S22, E6; forks F537, F575): the role templates of the packs on for the organization (at the organization or at any site), read
/// from the content version pinned at switch-on (else the pack's latest), and their instances. An instance is an app.role with template_code
/// and the template's grants as role_permission rows (every grant must be a permission of the catalog, F575), assigned to one person limited to
/// one site with the reason; access.roletemplate.instantiated in the same unit of work. The same template for the same person and site is
/// one instance: an advisory lock serializes two administrators at once (one 201, one 409), and the operation id replays the first answer.
/// An unknown template, person or site (another organization's id is invisible, RLS) answers 404 alike.
/// </summary>
public sealed class RoleTemplateService(AppDbContext db, IAuditWriter audit, IActorContext actor, IClock clock, IGrantCeiling ceiling)
{
    public const string Entity = "Role template";
    private const int ReasonMin = 3;
    private const int ReasonMax = 500;
    private const string On = "on";
    private static readonly string RolesAdminister = $"{Areas.Roles}.{Actions.Administer}";

    private sealed record Template(string Code, string Label, string? Family, bool PerSite, IReadOnlyList<RoleTemplateGrantView> Grants, Guid PackId, bool SitePackRequired = false);

    /// <summary>Run 13 R1 (FLT-57 AC4, F1229): with a site, only the templates of packs on at that site (an organization-wide switch covers every site).</summary>
    public async Task<IReadOnlyList<RoleTemplateView>> ListAsync(CancellationToken ct = default, Guid? siteId = null)
    {
        var templates = await TemplatesAsync(ct);
        if (siteId is { } only)
        {
            var on = await PacksOnAtAsync(only, ct);
            templates = [.. templates.Where(t => !t.SitePackRequired || on.Contains(t.PackId))];
        }

        var codes = templates.Select(t => t.Code).ToList();
        var instances = await (from r in db.Set<Role>().AsNoTracking()
                               join a in db.Set<RoleAssignment>().AsNoTracking() on r.Id equals a.RoleId
                               where r.TemplateCode != null && codes.Contains(r.TemplateCode) && a.EffectiveTo == null
                               select new { r.TemplateCode, r.Id, a.UserId, a.SiteScopeId, a.GrantReason, a.CreatedAt }).ToListAsync(ct);
        var scopes = instances.Select(i => i.SiteScopeId).Distinct().ToList();
        var sites = await db.Set<SiteScopeSite>().AsNoTracking().Where(s => scopes.Contains(s.SiteScopeId)).ToListAsync(ct);
        return
        [
            .. templates.Select(t => new RoleTemplateView(t.Code, t.Label, t.Family, t.PerSite, t.Grants,
                [.. instances.Where(i => i.TemplateCode == t.Code).OrderBy(i => i.CreatedAt)
                    .Select(i => new RoleTemplateInstanceView(i.Id, i.UserId, sites.FirstOrDefault(s => s.SiteScopeId == i.SiteScopeId)?.SiteId, i.GrantReason, i.CreatedAt))])),
        ];
    }

    public async Task<RoleTemplateInstanceCreated> InstantiateAsync(string code, InstantiateRoleTemplate req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("A person instantiates a role template.");
        var template = (await TemplatesAsync(ct)).FirstOrDefault(t => t.Code == code?.Trim()) ?? throw new NotFoundException(Entity);
        if (req.UserId is not { } userId || !await db.Set<AppUser>().AnyAsync(u => u.Id == userId && u.Status != "deactivated", ct)) throw new NotFoundException("User");
        if (req.SiteId is not { } siteId || !await db.Set<Site>().AnyAsync(s => s.Id == siteId, ct)) throw new NotFoundException("Site");
        // Run 13 R1 (FLT-57 AC4, F1229, RS roles): a template is instantiated only at a site where its pack is on
        // Run 13 R1 (F1248): only a template whose pack data asks for it (site_pack_required); the Safety templates keep their Run 12 behaviour
        if (template.SitePackRequired && !(await PacksOnAtAsync(siteId, ct)).Contains(template.PackId))
            throw new CodedException(422, "pack_not_active", "The pack of this role template is not switched on at this site.");
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length < ReasonMin || reason.Length > ReasonMax)
            throw new ValidationException("reason", $"Say why the person holds this role, in {ReasonMin} to {ReasonMax} characters.");
        if (userId == actor.ActorId) throw new ForbiddenException("You cannot change your own roles.");
        var catalog = await db.Set<Permission>().AsNoTracking().ToDictionaryAsync(p => $"{p.Area}.{p.Action}", p => p.Id, ct);
        var keys = template.Grants.Select(g => $"{g.Area}.{g.Verb}").Distinct(StringComparer.Ordinal).ToList();
        if (keys.FirstOrDefault(k => !catalog.ContainsKey(k)) is { } unknown)
            throw new CodedException(422, "role_template_invalid", $"The template grants {unknown}, which is not a permission of this release.");
        // Run 12 RF (r1c item 1, RS roles): the grant ceiling of every other assignment path, for the template keys on the target site, after the
        // visibility 404s and before anything is written: users.administer and roles.administer at the site, and every key granted (template-only
        // keys: roles.administer, F593)
        await ceiling.EnsureKeysWithinAsync([.. keys, RolesAdminister], false, [siteId], ct);

        // one instance per template, person and site: two administrators at once wait on this lock, and the second finds the first's instance
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({$"roletemplate:{orgId}:{template.Code}:{userId}:{siteId}"}, 0))", ct);
        var now = clock.UtcNow;
        var exists = await (from r in db.Set<Role>()
                            join a in db.Set<RoleAssignment>() on r.Id equals a.RoleId
                            join s in db.Set<SiteScopeSite>() on a.SiteScopeId equals s.SiteScopeId
                            where r.TemplateCode == template.Code && a.UserId == userId && s.SiteId == siteId && a.EffectiveTo == null
                            select r.Id).AnyAsync(ct);
        if (exists) throw new CodedException(409, "template_instance_exists", "This person already holds this role template at this site."); // Run 13 R1 (FLT-57 AC3): the code on the existing 409

        var roleId = Ids.New();
        var label = template.Label.Length > 80 ? template.Label[..80] : template.Label;
        var role = new Role
        {
            OrgId = orgId, Id = roleId, Name = $"{label} {roleId.ToString("N")[^8..]}", TemplateCode = template.Code,
            Description = $"Role template {template.Code} at one site (S22).",
        };
        db.Add(role);
        foreach (var key in keys)
            db.Add(new RolePermission { OrgId = orgId, Id = Ids.New(), RoleId = roleId, PermissionId = catalog[key], EffectiveFrom = now, GrantedBy = actor.ActorId });
        var scope = new SiteScope { OrgId = orgId, Id = Ids.New(), AppliesToAll = false };
        db.Add(scope);
        db.Add(new SiteScopeSite { OrgId = orgId, Id = Ids.New(), SiteScopeId = scope.Id, SiteId = siteId });
        db.Add(new RoleAssignment
        {
            OrgId = orgId, Id = Ids.New(), UserId = userId, RoleId = roleId, SiteScopeId = scope.Id, EffectiveFrom = now, GrantedBy = actor.ActorId, GrantReason = reason,
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(RoleTemplateEvents.Instantiated, "role", roleId, null,
            new { template_code = template.Code, role_id = roleId, role = role.Name, user_id = userId, site_id = siteId, permissions = keys }, reason, SiteId: siteId), ct);
        return new RoleTemplateInstanceCreated(roleId, template.Code, userId, siteId);
    }

    /// <summary>
    /// The packs on at a site. Run 13 Gate 4 (CS13-20): the effective switch, as PackSwitchService.Effective decides it: the site's own live row,
    /// else the organization's (a site switched off overrides an organization on).
    /// </summary>
    private async Task<HashSet<Guid>> PacksOnAtAsync(Guid siteId, CancellationToken ct)
    {
        var live = await db.Set<PackSwitch>().AsNoTracking().Where(s => s.EffectiveTo == null && (s.SiteId == siteId || s.SiteId == null))
            .Select(s => new { s.PackId, s.SiteId, s.State }).ToListAsync(ct);
        return [.. live.GroupBy(s => s.PackId).Where(g => ((g.FirstOrDefault(s => s.SiteId == siteId) ?? g.FirstOrDefault(s => s.SiteId == null))?.State) == On).Select(g => g.Key)];
    }

    /// <summary>The templates of the packs on for the organization or at one of its sites (first pack wins for a code given twice).</summary>
    private async Task<List<Template>> TemplatesAsync(CancellationToken ct)
    {
        var switches = await db.Set<PackSwitch>().AsNoTracking().Where(s => s.EffectiveTo == null && s.State == On).Select(s => new { s.PackId, s.ContentVersionId }).ToListAsync(ct);
        var packIds = switches.Select(s => s.PackId).Distinct().ToList();
        if (packIds.Count == 0) return [];
        var versions = await db.Set<PackContentVersion>().AsNoTracking().Where(v => packIds.Contains(v.PackId) && v.Content != null)
            .Select(v => new { v.Id, v.PackId, v.EffectiveFrom, v.CreatedAt, v.Content }).ToListAsync(ct);
        var result = new List<Template>();
        foreach (var packId in packIds.Order())
        {
            var pinned = switches.Where(s => s.PackId == packId && s.ContentVersionId != null).Select(s => s.ContentVersionId).ToHashSet();
            var version = versions.Where(v => v.PackId == packId && pinned.Contains(v.Id)).OrderByDescending(v => v.EffectiveFrom).ThenByDescending(v => v.CreatedAt).FirstOrDefault()
                          ?? versions.Where(v => v.PackId == packId).OrderByDescending(v => v.EffectiveFrom).ThenByDescending(v => v.CreatedAt).FirstOrDefault();
            if (version is null || JsonNode.Parse(version.Content!) is not JsonObject content || content["role_templates"] is not JsonArray items) continue;
            foreach (var t in items.OfType<JsonObject>())
            {
                if ((string?)t["code"] is not { } c || result.Any(r => r.Code == c)) continue;
                var grants = (t["grants"] as JsonArray ?? []).OfType<JsonObject>()
                    .Select(g => new RoleTemplateGrantView((string?)g["area"] ?? string.Empty, (string?)g["verb"] ?? string.Empty)).ToList();
                result.Add(new Template(c, (string?)t["label"] ?? c, (string?)t["family"], (bool?)t["per_site"] ?? true, grants, packId, (bool?)t["site_pack_required"] == true));
            }
        }

        return [.. result.OrderBy(t => t.Code, StringComparer.Ordinal)];
    }
}
