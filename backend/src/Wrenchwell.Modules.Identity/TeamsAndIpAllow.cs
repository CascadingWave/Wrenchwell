using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Teams (PLT-18 AC4): named groups at a site with dated membership, used for assignment and for permissions through
/// team role grants (M024). Members hold a team's roles only while their membership is live; removing a member or
/// revoking a grant takes effect on the member's next request (access is evaluated per request). Teams are retired,
/// never deleted. Team address ranges (PLT-19 AC4) are kept here as well.
/// </summary>
public sealed class TeamService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, IpAllowListService ipAllow, IAccessEvaluator access, GrantCeiling ceiling,
    SigningAttestationGuard attestations, SigningGrantTrainingCheck training)
{
    /// <summary>Run 16 R5 (FX16-42): the most warnings one team grant answers; the rest are counted in "more" (every warned person still gets a row).</summary>
    public const int WarningCap = 50;

    /// <summary>Server sort (UX1 contract E): name and status; default name ascending.</summary>
    private static readonly SortMap<Team> ListSorts = SortMap<Team>.By(t => t.Id).Key("name", t => t.NameNormalized).Key("status", t => t.Status);

    public async Task<Page<TeamListItem>> ListAsync(PageRequest q, CancellationToken ct = default)
    {
        var query = db.Set<Team>().AsQueryable();
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var s = q.Search.Trim().ToLowerInvariant();
            query = query.Where(t => t.NameNormalized.Contains(s));
        }

        if (!string.IsNullOrWhiteSpace(q.Status)) query = query.Where(t => t.Status == q.Status);
        var total = await query.CountAsync(ct);
        var size = Math.Clamp(q.PageSize, 1, 100);
        var page = Math.Max(1, q.Page);
        var now = clock.UtcNow;
        var ordered = ListSorts.Apply(query, new SortRequest(q.Sort, q.Dir)) ?? query.OrderBy(t => t.NameNormalized).ThenBy(t => t.Id);
        var rows = await (from t in ordered
                          select new TeamListItem(t.Id, t.Name, t.Description, t.SiteId,
                              db.Set<LocationNode>().Where(n => n.Id == t.SiteId).Select(n => n.Name).FirstOrDefault(), t.Status,
                              db.Set<TeamMember>().Count(m => m.TeamId == t.Id && m.LeftOn == null),
                              db.Set<TeamRoleAssignment>().Count(r => r.TeamId == t.Id && (r.EffectiveTo == null || r.EffectiveTo > now)),
                              db.Set<IpAllowEntry>().Count(e => e.TeamId == t.Id && e.Active)))
            .Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new Page<TeamListItem>(rows, total, page, size);
    }

    public async Task<TeamDetail> GetAsync(Guid id, CancellationToken ct = default)
    {
        var t = await db.Set<Team>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Team");
        var members = await (from m in db.Set<TeamMember>()
                             join u in db.Set<AppUser>() on m.UserId equals u.Id
                             where m.TeamId == id
                             orderby m.LeftOn != null, u.FullName
                             select new TeamMemberView(m.Id, m.UserId, u.FullName, m.JoinedOn, m.LeftOn)).ToListAsync(ct);
        var now = clock.UtcNow;
        var grants = await (from g in db.Set<TeamRoleAssignment>()
                            join r in db.Set<Role>() on g.RoleId equals r.Id
                            join sc in db.Set<SiteScope>() on g.SiteScopeId equals sc.Id
                            where g.TeamId == id && (g.EffectiveTo == null || g.EffectiveTo > now)
                            orderby r.Name
                            select new { g.Id, g.RoleId, r.Name, sc.AppliesToAll, ScopeId = sc.Id, g.EffectiveFrom, g.EffectiveTo, g.GrantReason }).ToListAsync(ct);
        var scopeIds = grants.Select(g => g.ScopeId).ToList();
        var scopeSites = await db.Set<SiteScopeSite>().Where(s => scopeIds.Contains(s.SiteScopeId)).Select(s => new { s.SiteScopeId, s.SiteId }).ToListAsync(ct);
        var roles = grants.Select(g => new TeamRoleView(g.Id, g.RoleId, g.Name, g.AppliesToAll,
            scopeSites.Where(s => s.SiteScopeId == g.ScopeId).Select(s => s.SiteId).ToList(), g.EffectiveFrom, g.EffectiveTo, g.GrantReason)).ToList();
        return new TeamDetail(t.Id, t.Name, t.Description, t.SiteId, t.Status, t.RowVersion, members, roles, await ipAllow.ListAsync(null, id, ct));
    }

    public async Task<Guid> SaveAsync(Guid? id, SaveTeam req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var errors = new Dictionary<string, string[]>();
        var name = req.Name?.Trim();
        if (string.IsNullOrEmpty(name)) errors["name"] = ["Name is required."];
        else if (name.Length > 100) errors["name"] = ["Use at most 100 characters."];
        var description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim();
        if (description is { Length: > 500 }) errors["description"] = ["Use at most 500 characters."];
        if (req.SiteId is not { } siteId) errors["siteId"] = ["Choose a site."];
        else if (!await db.Set<Site>().AnyAsync(s => s.Id == siteId, ct)) errors["siteId"] = ["Choose a site from the list."];
        if (errors.Count > 0) throw new ValidationException(errors);
        var normalized = name!.ToLowerInvariant();
        if (await db.Set<Team>().AnyAsync(t => t.NameNormalized == normalized && t.Id != id, ct)) throw new ValidationException("name", "Another team has this name.");

        if (id is null)
        {
            var team = new Team { OrgId = orgId, Id = Ids.New(), Name = name, Description = description, SiteId = req.SiteId, Status = "active" };
            db.Add(team);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("team.created", "team", team.Id, null, new { team.Name, team.Description, site_id = team.SiteId }), ct);
            return team.Id;
        }

        var t = await LoadEditableAsync(id.Value, ct);
        if (req.RowVersion is not { } rv || rv != t.RowVersion) throw new ConcurrencyException();
        var before = new { t.Name, t.Description, site_id = t.SiteId };
        t.Name = name;
        t.Description = description;
        t.SiteId = req.SiteId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("team.updated", "team", t.Id, before, new { t.Name, t.Description, site_id = t.SiteId }), ct);
        return t.Id;
    }

    public async Task RetireAsync(Guid id, string? reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationException("reason", "Give a reason.");
        var t = await LoadEditableAsync(id, ct);
        t.Status = "retired";
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("team.retired", "team", t.Id, new { status = "active" }, new { status = "retired" }, reason.Trim()), ct);
    }

    public async Task<Guid> AddMemberAsync(Guid teamId, AddTeamMember req, CancellationToken ct = default) => (await AddMemberWithWarningsAsync(teamId, req, ct)).Id;

    /// <summary>Run 17 R2 (OR66): the generic warning text for an actor who may not view qualifications.</summary>
    public const string TrainingCheckNeeded = "Training check needed";

    /// <summary>
    /// Run 16 R5 (FX16-42, RS-R5-6): adds the member and answers the advisory e-record training warning of the roles the team carries (the same
    /// SigningGrantTrainingCheck as a direct grant, at each grant's own sites): at most one warning and one warning_at_grant row for the person,
    /// from the first live signing grant that warns. Never a block.
    /// </summary>
    public async Task<TeamMemberAddedView> AddMemberWithWarningsAsync(Guid teamId, AddTeamMember req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var t = await LoadEditableAsync(teamId, ct);
        if (req.UserId is not { } userId || !await db.Set<AppUser>().AnyAsync(u => u.Id == userId && u.Status != "deactivated" && u.Id != SystemActor.Id, ct))
        {
            throw new ValidationException("userId", "Choose a person from the list.");
        }

        if (await db.Set<TeamMember>().AnyAsync(m => m.TeamId == teamId && m.UserId == userId && m.LeftOn == null, ct)) throw new ValidationException("userId", "This person is already a member.");
        // Run 9 Gate 4 V10: an external account gains no right through a team (the role it was created with is fixed)
        if (await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == userId, ct))
            throw new CodedException(422, IdentityR4Codes.ExternalRoleFixed, "An external account keeps the rights of the role it was created with. It cannot join a team.");

        // R6f finding 3 (D84): joining a team that carries live role grants grants those roles, so it is a role assignment:
        // it needs users.administer (like assigning a role) and nobody adds themselves (like their own role assignments)
        var now = clock.UtcNow;
        if (await db.Set<TeamRoleAssignment>().AnyAsync(g => g.TeamId == teamId && g.EffectiveFrom <= now && (g.EffectiveTo == null || g.EffectiveTo > now), ct)
            && ActorKinds.IsEvaluated(actor.ActorKind))
        {
            if (userId == actor.ActorId) throw new ForbiddenException("This team carries roles, so you cannot add yourself to it. Ask another administrator.");
            if (!(await access.ForUserAsync(actor.ActorId, null, ct)).Has(Areas.Users, Actions.Administer))
            {
                throw new ForbiddenException("This team carries roles; adding a member needs the users administer permission.");
            }
        }

        // R6k F1 (D91): joining grants every role the team carries, so each of those grants must be within the actor's
        // grant ceiling at that grant's own scope, before the member is added (operator console and system jobs skip)
        if (ActorKinds.IsEvaluated(actor.ActorKind))
        {
            // CO-R7-18 row 19 (G4, pinned on purpose): this query deliberately omits EffectiveFrom <= now (the guard above has
            // it). A future-dated team grant is checked here, at join, so it can never become effective later for a member
            // nobody checked against it. Adding the EffectiveFrom filter would loosen the ceiling; do not add it.
            var carried = await (from g in db.Set<TeamRoleAssignment>()
                                 join sc in db.Set<SiteScope>() on g.SiteScopeId equals sc.Id
                                 where g.TeamId == teamId && (g.EffectiveTo == null || g.EffectiveTo > now)
                                 select new { g.RoleId, sc.AppliesToAll, ScopeId = sc.Id }).ToListAsync(ct);
            foreach (var grant in carried)
            {
                var sites = grant.AppliesToAll
                    ? null
                    : await db.Set<SiteScopeSite>().Where(s => s.SiteScopeId == grant.ScopeId).Select(s => s.SiteId).ToListAsync(ct);
                await ceiling.EnsureRoleWithinAsync(grant.RoleId, grant.AppliesToAll, sites, ct);
            }
        }

        // R1+R2 review fix (item 3; REC-25, PD13): joining a team grants its roles, so a role carrying pack_records.sign needs the person's identity
        // attestation while the regulated records pack is on (422 identity_attestation_required, one refusal row); the guard's SystemJob skip (F1648)
        // stays; a future-dated grant is checked at join as the ceiling above is
        foreach (var roleId in await db.Set<TeamRoleAssignment>().Where(g => g.TeamId == teamId && (g.EffectiveTo == null || g.EffectiveTo > now))
                     .Select(g => g.RoleId).Distinct().ToListAsync(ct))
        {
            await attestations.EnsureAsync(roleId, [userId], "team_member", ct);
        }

        var today = await BusinessDate.TodayAsync(db, ct);
        var m = new TeamMember { OrgId = orgId, Id = Ids.New(), TeamId = t.Id, UserId = userId, JoinedOn = today };
        db.Add(m);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("team.member_added", "team", t.Id, null, new { user_id = userId, joined_on = today }), ct);

        var grants = await (from g in db.Set<TeamRoleAssignment>().AsNoTracking()
                            join r in db.Set<Role>().AsNoTracking() on g.RoleId equals r.Id
                            join sc in db.Set<SiteScope>().AsNoTracking() on g.SiteScopeId equals sc.Id
                            // OR52: the warning reads the grants in force now, of active roles (a future-dated grant or a retired role grants nothing yet)
                            where g.TeamId == teamId && g.EffectiveFrom <= now && (g.EffectiveTo == null || g.EffectiveTo > now) && r.Status == "active"
                            orderby g.EffectiveFrom, g.Id
                            select new { g.RoleId, r.Name, sc.AppliesToAll, ScopeId = sc.Id }).ToListAsync(ct);
        // Run 17 R2 (FX17-18, OR59): EVERY live grant the team carries is checked (one warning_at_grant row per grant, as a direct grant writes),
        // and the answer lists the findings once each (deduplicated by code and training type; the finding depends on the person)
        var all = new List<(string Code, string TypeName, DateOnly? ExpiresOn)>();
        var warnedScopes = new List<IReadOnlyCollection<Guid>?>(); // Run 17 R2 fix (R2F-3): the sites of the grants that warned (null = all sites)
        foreach (var grant in grants)
        {
            var sites = grant.AppliesToAll ? null : await db.Set<SiteScopeSite>().AsNoTracking().Where(s => s.SiteScopeId == grant.ScopeId).Select(s => s.SiteId).ToListAsync(ct);
            var found = await training.CheckAsync(userId, grant.RoleId, grant.Name, sites, ct);
            if (found.Count > 0) warnedScopes.Add(sites);
            foreach (var w in found)
                if (!all.Any(x => x.Code == w.Code && x.TypeName == w.TypeName)) all.Add((w.Code, w.TypeName, w.ExpiresOn));
        }

        if (all.Count == 0) return new TeamMemberAddedView(m.Id, []);
        var name = await db.Set<AppUser>().AsNoTracking().Where(u => u.Id == userId).Select(u => u.FullName).SingleAsync(ct);
        // Run 17 R2 (FX17-18, OR66, RS privacy, conservative): the person's training state (code, type, expiry) is shown only to an actor who may
        // view qualifications; a teams.edit holder without that right is told a training check is needed, no details (the audit row keeps them)
        // Run 17 R2 fix (R2F-3, RS): per site: the actor must hold qualifications.view at EVERY site of the grants that warned (an all-sites grant
        // needs it on all sites), else the generic answer
        if (!await MaySeeTrainingAtAsync(warnedScopes, ct))
            return new TeamMemberAddedView(m.Id, [new TeamGrantWarningView(userId, name, null, TrainingCheckNeeded, null)]);
        return new TeamMemberAddedView(m.Id, [.. all.Select(w => new TeamGrantWarningView(userId, name, w.Code, w.TypeName, w.ExpiresOn))]);
    }

    /// <summary>Ends the membership today: the team's roles stop applying to the person on their next request (AC4).</summary>
    public async Task RemoveMemberAsync(Guid teamId, Guid memberId, CancellationToken ct = default)
    {
        var t = await LoadEditableAsync(teamId, ct);
        var m = await db.Set<TeamMember>().SingleOrDefaultAsync(x => x.Id == memberId && x.TeamId == teamId && x.LeftOn == null, ct) ?? throw new NotFoundException("Team member");
        var today = await BusinessDate.TodayAsync(db, ct);
        m.LeftOn = today < m.JoinedOn ? m.JoinedOn : today;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("team.member_removed", "team", t.Id, new { user_id = m.UserId, left_on = (DateOnly?)null }, new { user_id = m.UserId, left_on = m.LeftOn }), ct);
    }

    public async Task<Guid> AssignRoleAsync(Guid teamId, AssignTeamRole req, CancellationToken ct = default) => (await AssignRoleWithWarningsAsync(teamId, req, ct)).Id;

    /// <summary>
    /// Run 16 R5 (FX16-42, RS-R5-6): grants the role to the team and answers the advisory e-record training warning of every live member (the
    /// same SigningGrantTrainingCheck as a direct grant, one warning_at_grant row per warned person); the answer lists the first
    /// <see cref="WarningCap"/> warnings (by name) and counts the rest in More; team.role_granted's payload carries warned_count. Never a block.
    /// </summary>
    public async Task<TeamRoleGrantedView> AssignRoleWithWarningsAsync(Guid teamId, AssignTeamRole req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var t = await LoadEditableAsync(teamId, ct);
        if (string.IsNullOrWhiteSpace(req.Reason)) throw new ValidationException("reason", "Give a reason for the grant.");
        var role = await db.Set<Role>().SingleOrDefaultAsync(r => r.Id == req.RoleId && r.Status == "active", ct) ?? throw new ValidationException("roleId", "Choose an active role.");
        // a person cannot widen their own access through a team they belong to (same rule as their own role assignments)
        if (await db.Set<TeamMember>().AnyAsync(m => m.TeamId == teamId && m.UserId == actor.ActorId && m.LeftOn == null, ct))
        {
            throw new ForbiddenException("You are a member of this team, so you cannot change its roles. Ask another administrator.");
        }

        // R6k F1 (D91): a team grant counts toward every member's access, so it has the same ceiling as a user grant; an empty
        // named-site list stays the 422 below it always was (CO-R7-18 row 18: the ceiling no longer passes it vacuously)
        if (!req.AllSites && !(req.SiteIds ?? []).Any()) throw new ValidationException("siteIds", "Choose at least one site, or all sites.");
        await ceiling.EnsureRoleWithinAsync(role.Id, req.AllSites, req.SiteIds, ct);
        // Run 15 R2 (REC-25, PD13): every live member of the team needs an identity attestation before the team gets a Part 11 signing permission
        await attestations.EnsureAsync(role.Id, await db.Set<TeamMember>().Where(m => m.TeamId == teamId && m.LeftOn == null).Select(m => m.UserId).ToListAsync(ct), "team_role_assignment", ct);

        Guid scopeId;
        if (req.AllSites)
        {
            scopeId = await db.Set<SiteScope>().Where(s => s.AppliesToAll).OrderBy(s => s.Id).Select(s => s.Id).FirstAsync(ct);
        }
        else
        {
            var siteIds = (req.SiteIds ?? []).Distinct().ToList(); // not empty: refused 422 above, before the ceiling (review fix round 1, 23)
            if (await db.Set<Site>().CountAsync(s => siteIds.Contains(s.Id), ct) != siteIds.Count) throw new ValidationException("siteIds", "One of the sites was not found.");
            var scope = new SiteScope { OrgId = orgId, Id = Ids.New(), AppliesToAll = false };
            db.Add(scope);
            foreach (var s in siteIds) db.Add(new SiteScopeSite { OrgId = orgId, Id = Ids.New(), SiteScopeId = scope.Id, SiteId = s });
            scopeId = scope.Id;
        }

        var g = new TeamRoleAssignment
        {
            OrgId = orgId, Id = Ids.New(), TeamId = t.Id, RoleId = role.Id, SiteScopeId = scopeId, EffectiveFrom = clock.UtcNow,
            GrantedBy = actor.ActorId, GrantReason = req.Reason.Trim(),
        };
        db.Add(g);
        await db.SaveChangesAsync(ct);

        var members = await (from m in db.Set<TeamMember>().AsNoTracking()
                             join u in db.Set<AppUser>().AsNoTracking() on m.UserId equals u.Id
                             where m.TeamId == teamId && m.LeftOn == null && u.Status != "deactivated" // OR32: a deactivated member signs nothing
                             orderby u.FullName, u.Id
                             select new { u.Id, u.FullName }).ToListAsync(ct);
        var warnedSites = req.AllSites ? null : (IReadOnlyCollection<Guid>)(req.SiteIds ?? []).Distinct().ToList();
        var people = members.DistinctBy(x => x.Id).ToList();
        // OR31: one batched check for the whole team (one qualification query), in name order
        var found = await training.CheckManyAsync([.. people.Select(p => p.Id)], role.Id, role.Name, warnedSites, ct);
        // Run 17 R2 fix (R2F-6, RS privacy, pre-existing): the same per-site qualifications gate as joining a team: without it each warned
        // person is named with the generic "Training check needed" (no code, no type, no expiry); the audit rows keep the details
        // Orchestrator R3-R5 gate item 3 (RS audit): the audited count comes from the FULL findings, before the privacy view is chosen, so the
        // audit value never depends on who granted; only the answer is generic
        var warnedCount = people.Sum(p => (found.GetValueOrDefault(p.Id) ?? []).DistinctBy(w => (w.Code, w.TypeName)).Count());
        var detail = await MaySeeTrainingAtAsync([warnedSites], ct);
        var warnings = people.SelectMany(p => (found.GetValueOrDefault(p.Id) ?? []).Select(w => detail
            ? new TeamGrantWarningView(p.Id, p.FullName, w.Code, w.TypeName, w.ExpiresOn)
            : new TeamGrantWarningView(p.Id, p.FullName, null, TrainingCheckNeeded, null)).DistinctBy(v => (v.UserId, v.Code, v.TypeName))).ToList();

        await audit.WriteAsync(new AuditEntry("team.role_granted", "team", t.Id, null,
            new { role = role.Name, req.AllSites, site_ids = req.SiteIds ?? [], warned_count = warnedCount }, req.Reason.Trim()), ct);
        return new TeamRoleGrantedView(g.Id, [.. warnings.Take(WarningCap)], Math.Max(0, warnings.Count - WarningCap));
    }

    /// <summary>
    /// Run 17 R2 fix (R2F-3, R2F-6, RS): true when the actor may see a person's training state for grants at these site scopes (null = all
    /// sites): the actor's OWN qualifications.view grant (a delegation does not count, conservative) covers every listed site, and all sites
    /// for an all-sites grant. The operator console and system jobs (not evaluated) see the details.
    /// </summary>
    private async Task<bool> MaySeeTrainingAtAsync(IEnumerable<IReadOnlyCollection<Guid>?> scopes, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return true;
        var own = (await access.ForUserAsync(actor.ActorId, null, ct)).OwnSitesFor($"{Areas.Qualifications}.{Actions.View}");
        if (own is null) return false;
        if (own.AllSites) return true;
        foreach (var s in scopes)
        {
            if (s is null || !s.All(own.SiteIds.Contains)) return false;
        }

        return true;
    }

    public async Task RevokeRoleAsync(Guid teamId, Guid grantId, string? reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationException("reason", "Give a reason.");
        var g = await db.Set<TeamRoleAssignment>().SingleOrDefaultAsync(x => x.Id == grantId && x.TeamId == teamId && x.EffectiveTo == null, ct)
            ?? throw new NotFoundException("Team role");
        if (await db.Set<TeamMember>().AnyAsync(m => m.TeamId == teamId && m.UserId == actor.ActorId && m.LeftOn == null, ct))
        {
            throw new ForbiddenException("You are a member of this team, so you cannot change its roles. Ask another administrator.");
        }

        g.EffectiveTo = clock.UtcNow;
        g.RevokedBy = actor.ActorId;
        g.RevokeReason = reason.Trim();
        await db.SaveChangesAsync(ct);
        var role = await db.Set<Role>().Where(r => r.Id == g.RoleId).Select(r => r.Name).SingleAsync(ct);
        await audit.WriteAsync(new AuditEntry("team.role_revoked", "team", teamId, new { role }, null, reason.Trim()), ct);
    }

    private async Task<Team> LoadEditableAsync(Guid id, CancellationToken ct)
    {
        var t = await db.Set<Team>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Team");
        if (t.Status == "retired") throw new ConflictException($"{t.Name} is retired. Members and ranges cannot be changed.");
        return t;
    }
}

/// <summary>
/// Address allow-lists for sign-in (PLT-19 AC3, AC4, AC6). A person with any active range of their own or of a team they
/// are a live member of may sign in only from inside one of those ranges; everyone else is unrestricted. A refused
/// sign-in gets the generic sign-in failure and a security event. Saving a range that would refuse the saving
/// administrator's own current address needs an explicit confirmation, and is refused outright when they are the last
/// administrator (the break-glass tool, run on the server, is the only way back; it can clear an administrator's ranges).
/// </summary>
public sealed class IpAllowListService(AppDbContext db, ActorContext actor, IAuditWriter audit, IServiceScopeFactory scopes)
{
    public async Task<IReadOnlyList<IpRangeView>> ListAsync(Guid? userId, Guid? teamId, CancellationToken ct = default)
    {
        var rows = await (from e in db.Set<IpAllowEntry>()
                          join u in db.Set<AppUser>() on e.CreatedBy equals u.Id into adders
                          from u in adders.DefaultIfEmpty()
                          where (userId != null && e.UserId == userId) || (teamId != null && e.TeamId == teamId)
                          orderby e.Active descending, e.CreatedAt
                          select new { e, Name = u == null ? "Wrenchwell system" : u.FullName }).ToListAsync(ct);
        return rows.Select(r => new IpRangeView(r.e.Id, r.e.AppliesTo, r.e.UserId, r.e.TeamId, r.e.AddressRange.ToString(), r.e.Description, r.e.Active, r.Name, r.e.CreatedAt)).ToList();
    }

    public async Task<Guid> AddAsync(Guid? userId, Guid? teamId, AddIpRange req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (userId is { } u && !await db.Set<AppUser>().AnyAsync(x => x.Id == u && x.Id != SystemActor.Id, ct)) throw new NotFoundException("User");
        if (teamId is { } t)
        {
            var team = await db.Set<Team>().SingleOrDefaultAsync(x => x.Id == t, ct) ?? throw new NotFoundException("Team");
            if (team.Status == "retired") throw new ConflictException($"{team.Name} is retired. Members and ranges cannot be changed.");
        }

        if (!TryParseRange(req.Range, out var range)) throw new ValidationException("range", "Enter an address range such as 203.0.113.0/24 or a single address.");
        var description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim();
        if (description is { Length: > 200 }) throw new ValidationException("description", "Use at most 200 characters.");

        // AC6: would the actor's own current address be refused after this change?
        var affectsActor = userId == actor.ActorId
            || (teamId is { } tid && await db.Set<TeamMember>().AnyAsync(m => m.TeamId == tid && m.UserId == actor.ActorId && m.LeftOn == null, ct));
        if (affectsActor && actor.SourceAddress is { } here)
        {
            var current = await RangesForAsync(actor.ActorId, ct);
            current.Add(range);
            if (!current.Any(r => r.Contains(Normalize(here))))
            {
                if (await IsLastAdministratorAsync(actor.ActorId, ct))
                {
                    throw new ConflictException("This range would lock you out, and you are the last administrator. Add a range that includes your current address, or make someone else an administrator first.");
                }

                if (!req.ConfirmOwnLockout)
                {
                    throw new ConflictException($"This range does not include your current address ({Normalize(here)}). After it is saved you can no longer sign in from here. Confirm to save it anyway.");
                }
            }
        }

        var e = new IpAllowEntry
        {
            OrgId = orgId, Id = Ids.New(), AppliesTo = userId is not null ? "user" : "team", UserId = userId, TeamId = teamId, AddressRange = range,
            Description = description, Active = true,
        };
        db.Add(e);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("ip_allow.added", userId is not null ? "app_user" : "team", userId ?? teamId!.Value, null,
            new { range = range.ToString(), e.Description, own_lockout_confirmed = req.ConfirmOwnLockout && affectsActor }), ct);
        return e.Id;
    }

    public async Task DeactivateAsync(Guid entryId, CancellationToken ct = default)
    {
        var e = await db.Set<IpAllowEntry>().SingleOrDefaultAsync(x => x.Id == entryId && x.Active, ct) ?? throw new NotFoundException("Address range");
        e.Active = false;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("ip_allow.removed", e.UserId is not null ? "app_user" : "team", e.UserId ?? e.TeamId!.Value,
            new { range = e.AddressRange.ToString(), active = true }, new { active = false }), ct);
    }

    /// <summary>True when the person may sign in from the address (no applicable range, or inside one). Runs in the caller's tenant scope.</summary>
    public async Task<bool> IsAllowedAsync(Guid userId, IPAddress? source, CancellationToken ct = default)
    {
        var ranges = await RangesForAsync(userId, ct);
        if (ranges.Count == 0) return true;
        if (source is null) return false;
        var address = Normalize(source);
        return ranges.Any(r => r.Contains(address));
    }

    /// <summary>
    /// Backstop for every session issue path (password, second factor, single sign-on, badge): a refusal is audited in
    /// its own unit of work (the caller's transaction rolls back) and answered with the generic sign-in failure.
    /// </summary>
    public async Task EnsureAllowedAsync(AppUser user, IPAddress? source, string path, CancellationToken ct)
    {
        if (await IsAllowedAsync(user.Id, source, ct)) return;
        await RecordDenialInOwnUnitAsync(user, source, path, ct);
        throw new UnauthenticatedException("We could not sign you in with those details. Check them and try again.");
    }

    public async Task RecordDenialInOwnUnitAsync(AppUser user, IPAddress? source, string path, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var a = sp.GetRequiredService<ActorContext>();
        a.SetUser(user.OrgId, user.Id, user.FullName, null);
        a.SourceAddress = source;
        var db2 = sp.GetRequiredService<AppDbContext>();
        await db2.BeginTenantScopeAsync(user.OrgId, ct);
        await sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(IdentityActions.IpDenied, "app_user", user.Id, null, new { path, address = source?.ToString() }), ct);
        await db2.CommitTenantScopeAsync(ct);
    }

    private async Task<List<IPNetwork>> RangesForAsync(Guid userId, CancellationToken ct)
    {
        var teamIds = db.Set<TeamMember>().Where(m => m.UserId == userId && m.LeftOn == null).Select(m => m.TeamId);
        return await db.Set<IpAllowEntry>()
            .Where(e => e.Active && ((e.AppliesTo == "user" && e.UserId == userId)
                                     || (e.AppliesTo == "team" && teamIds.Contains(e.TeamId!.Value) && db.Set<Team>().Any(t => t.Id == e.TeamId && t.Status == "active"))))
            .Select(e => e.AddressRange).ToListAsync(ct);
    }

    private async Task<bool> IsLastAdministratorAsync(Guid userId, CancellationToken ct)
    {
        var holders = await (from ra in db.Set<RoleAssignment>()
                             join u in db.Set<AppUser>() on ra.UserId equals u.Id
                             join rp in db.Set<RolePermission>() on ra.RoleId equals rp.RoleId
                             join p in db.Set<Permission>() on rp.PermissionId equals p.Id
                             where u.Status == "active" && p.Area == Areas.Users && p.Action == Actions.Administer && ra.EffectiveTo == null && rp.EffectiveTo == null
                             select ra.UserId).Distinct().ToListAsync(ct);
        return holders.Count == 1 && holders[0] == userId;
    }

    public static IPAddress Normalize(IPAddress a) => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;

    public static bool TryParseRange(string? text, out IPNetwork range)
    {
        range = default;
        var s = text?.Trim();
        if (string.IsNullOrEmpty(s)) return false;
        if (!s.Contains('/', StringComparison.Ordinal))
        {
            if (!IPAddress.TryParse(s, out var single)) return false;
            single = Normalize(single);
            range = new IPNetwork(single, single.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128);
            return true;
        }

        var parts = s.Split('/');
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var address)
            || !int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var prefix)) return false;
        address = Normalize(address);
        var bytes = address.GetAddressBytes();
        if (prefix > bytes.Length * 8) return false;
        // the database type (cidr) requires the host bits to be zero: "10.0.0.5/24" is refused here, never by a database error
        for (var bit = prefix; bit < bytes.Length * 8; bit++)
        {
            if ((bytes[bit / 8] & (0x80 >> (bit % 8))) != 0) return false;
        }

        range = new IPNetwork(address, prefix);
        return true;
    }
}
