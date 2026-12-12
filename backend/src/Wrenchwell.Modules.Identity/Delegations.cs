using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Identity;

/// <summary>
/// Delegation of approvals (PLT-17, fn-idn-delegation-resolution). An approver names a delegate for a dated period and a
/// scope (approval areas and sites). The delegate gains only approve rights the delegator holds, inside the scope and the
/// period (the access evaluator applies it on each request); nothing else of the delegator's is passed. A delegation
/// cannot name oneself, cannot be passed on (delegated rights never count as the delegate's own), is audited at creation
/// and revocation, and a revocation applies on the next request. Separation of duties is kept: the creator-cannot-approve
/// rule compares the person acting, and an approval used on someone's behalf is audited "on behalf of" them.
/// </summary>
public sealed class DelegationService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, IAccessEvaluator access)
{
    /// <summary>The areas whose approvals can be delegated (areas with an approve action in the permission catalog).</summary>
    public async Task<IReadOnlyList<string>> ApprovalAreasAsync(CancellationToken ct = default) =>
        await db.Set<Permission>().Where(p => p.Action == Actions.Approve).Select(p => p.Area).Distinct().OrderBy(a => a).ToListAsync(ct);

    /// <remarks>
    /// Run 9 Gate 4 V9, V10: an external account (sign-only or external read) is offered nothing (no staff list, no area); the people offered as
    /// delegates leave out external accounts (a delegation to one is refused).
    /// </remarks>
    public async Task<DelegationOptions> OptionsAsync(CancellationToken ct = default)
    {
        if (await IsExternalAsync(actor.ActorId, ct)) return new DelegationOptions([], [], false);
        var mine = await access.ForUserAsync(actor.ActorId, null, ct);
        var areas = (await ApprovalAreasAsync(ct)).ToList();
        var forOthers = mine.OwnGrants.ContainsKey($"{Areas.Delegations}.{Actions.Administer}");
        if (!forOthers) areas = areas.Where(a => mine.OwnGrants.ContainsKey($"{a}.{Actions.Approve}")).ToList();
        var externals = db.Set<ExternalAccount>().AsNoTracking().Select(a => a.UserId);
        var people = await db.Set<AppUser>().Where(u => u.Status == "active" && u.Id != SystemActor.Id && !externals.Contains(u.Id)).OrderBy(u => u.FullName)
            .Select(u => new DelegationPerson(u.Id, u.FullName)).ToListAsync(ct);
        return new DelegationOptions(areas, people, forOthers);
    }

    /// <summary>Run 9 Gate 4 V9, V10: whether the person holds an external account of any kind (any status).</summary>
    private Task<bool> IsExternalAsync(Guid userId, CancellationToken ct) => db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == userId, ct);

    /// <summary>Delegations the person gave or received; with delegations.view, all of the organization's.</summary>
    public async Task<IReadOnlyList<DelegationView>> ListAsync(string? status, CancellationToken ct = default)
    {
        var mine = await access.ForUserAsync(actor.ActorId, null, ct);
        var all = mine.OwnGrants.ContainsKey($"{Areas.Delegations}.{Actions.View}");
        var q = db.Set<Delegation>().AsQueryable();
        if (!all) q = q.Where(d => d.DelegatorId == actor.ActorId || d.DelegateId == actor.ActorId);
        var rows = await (from d in q
                          join a in db.Set<AppUser>() on d.DelegatorId equals a.Id
                          join b in db.Set<AppUser>() on d.DelegateId equals b.Id
                          orderby d.StartsOn descending, d.CreatedAt descending
                          select new { d, A = a.FullName, B = b.FullName }).ToListAsync(ct);
        var today = await BusinessDate.TodayAsync(db, ct);
        var views = rows.Select(r => View(r.d, r.A, r.B, today)).ToList();
        return string.IsNullOrWhiteSpace(status) ? views : views.Where(v => v.Status == status).ToList();
    }

    public async Task<DelegationView> GetAsync(Guid id, CancellationToken ct = default)
    {
        var d = await VisibleAsync(id, ct);
        var names = await db.Set<AppUser>().Where(u => u.Id == d.DelegatorId || u.Id == d.DelegateId).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return View(d, names[d.DelegatorId], names[d.DelegateId], await BusinessDate.TodayAsync(db, ct));
    }

    public async Task<Guid> CreateAsync(CreateDelegation req, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var mine = await access.ForUserAsync(actor.ActorId, null, ct);
        var delegatorId = req.DelegatorId ?? actor.ActorId;
        if (delegatorId != actor.ActorId && !mine.OwnGrants.ContainsKey($"{Areas.Delegations}.{Actions.Administer}"))
        {
            throw new ForbiddenException("You can only delegate your own approvals.");
        }

        // R6f finding 4 (D84): administering delegations for others never makes the administrator the delegate
        if (delegatorId != actor.ActorId && req.DelegateId == actor.ActorId)
        {
            throw new ForbiddenException("You cannot make yourself the delegate of another approver. Ask another administrator.");
        }

        // Run 9 Gate 4 V10: an external account gains no right through a delegation, as delegate or delegator (the role it was created with is fixed)
        if ((req.DelegateId is { } named && await IsExternalAsync(named, ct)) || await IsExternalAsync(delegatorId, ct))
            throw new CodedException(422, IdentityR4Codes.ExternalRoleFixed, "An external account keeps the rights of the role it was created with. It cannot take part in a delegation.");
        var errors = new Dictionary<string, string[]>();
        var delegator = await db.Set<AppUser>().SingleOrDefaultAsync(u => u.Id == delegatorId && u.Status == "active" && u.Id != SystemActor.Id, ct);
        if (delegator is null) errors["delegatorId"] = ["Choose an active approver."];
        if (req.DelegateId is not { } delegateId) errors["delegateId"] = ["Choose a delegate."];
        else if (delegateId == delegatorId) errors["delegateId"] = ["An approver cannot delegate to themselves."];
        else if (!await db.Set<AppUser>().AnyAsync(u => u.Id == delegateId && u.Status == "active" && u.Id != SystemActor.Id, ct)) errors["delegateId"] = ["Choose an active person as the delegate."];
        var today = await BusinessDate.TodayAsync(db, ct);
        if (req.StartsOn is not { } starts) errors["startsOn"] = ["Choose a start date."];
        else if (starts < today) errors["startsOn"] = ["The period cannot start in the past."];
        if (req.EndsOn is not { } ends) errors["endsOn"] = ["Choose an end date."];
        else if (req.StartsOn is { } s2 && ends < s2) errors["endsOn"] = ["The end date cannot be before the start date."];
        var reason = string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim();
        if (reason is { Length: > 500 }) errors["reason"] = ["Use at most 500 characters."];
        var areas = (req.Areas ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var sites = req.AllSites ? [] : (req.SiteIds ?? []).Distinct().ToList();
        if (areas.Count == 0) errors["areas"] = ["Choose at least one approval area."];
        if (!req.AllSites && sites.Count == 0) errors["siteIds"] = ["Choose at least one site, or all sites."];
        if (errors.Count > 0) throw new ValidationException(errors);

        // never wider than the delegator's own approve rights (on the scope's sites)
        var theirs = await access.ForUserAsync(delegatorId, null, ct);
        var validAreas = await ApprovalAreasAsync(ct);
        foreach (var area in areas)
        {
            if (!validAreas.Contains(area) || !theirs.OwnGrants.TryGetValue($"{area}.{Actions.Approve}", out var own))
            {
                errors["areas"] = [$"{delegator!.FullName} cannot approve {area.Replace('_', ' ')}, so it cannot be delegated."];
                break;
            }

            if (req.AllSites && !own.AllSites) errors["siteIds"] = ["The delegator does not approve at all sites; choose their sites."];
            else if (!req.AllSites && !own.AllSites && sites.Any(s => !own.SiteIds.Contains(s))) errors["siteIds"] = ["Choose only sites where the delegator approves."];
        }

        if (!req.AllSites && await db.Set<Site>().CountAsync(s => sites.Contains(s.Id), ct) != sites.Count) errors["siteIds"] = ["One of the sites was not found."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var scope = JsonSerializer.Serialize(new { areas, allSites = req.AllSites, siteIds = sites });
        var d = new Delegation
        {
            OrgId = orgId, Id = Ids.New(), DelegatorId = delegatorId, DelegateId = req.DelegateId!.Value, StartsOn = req.StartsOn!.Value, EndsOn = req.EndsOn!.Value,
            Scope = scope, Reason = reason,
        };
        db.Add(d);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("delegation.created", "delegation", d.Id, null,
            new { delegator_id = d.DelegatorId, delegate_id = d.DelegateId, starts_on = d.StartsOn, ends_on = d.EndsOn, areas, all_sites = req.AllSites, site_ids = sites }, reason), ct);
        return d.Id;
    }

    /// <summary>AC4: revocation is audited and applies on the next request (access is evaluated per request).</summary>
    public async Task RevokeAsync(Guid id, string? reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ValidationException("reason", "Give a reason.");
        var d = await VisibleAsync(id, ct);
        var mine = await access.ForUserAsync(actor.ActorId, null, ct);
        if (d.DelegatorId != actor.ActorId && !mine.OwnGrants.ContainsKey($"{Areas.Delegations}.{Actions.Administer}"))
        {
            throw new ForbiddenException("Only the approver or an administrator can revoke this delegation.");
        }

        if (d.RevokedAt is not null) throw new ConflictException("This delegation is already revoked.");
        d.RevokedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("delegation.revoked", "delegation", d.Id, new { revoked = false }, new { revoked = true }, reason.Trim()), ct);
    }

    private async Task<Delegation> VisibleAsync(Guid id, CancellationToken ct)
    {
        var d = await db.Set<Delegation>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Delegation");
        if (d.DelegatorId == actor.ActorId || d.DelegateId == actor.ActorId) return d;
        var mine = await access.ForUserAsync(actor.ActorId, null, ct);
        if (!mine.OwnGrants.ContainsKey($"{Areas.Delegations}.{Actions.View}")) throw new NotFoundException("Delegation");
        return d;
    }

    /// <summary>app.delegation.scope as stored: {"areas":[...],"allSites":bool,"siteIds":[...]}.</summary>
    public static DelegationScope ParseScope(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var areas = r.TryGetProperty("areas", out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToList() : [];
            var all = r.TryGetProperty("allSites", out var al) && al.ValueKind == JsonValueKind.True;
            var sites = r.TryGetProperty("siteIds", out var si) && si.ValueKind == JsonValueKind.Array ? si.EnumerateArray().Select(x => x.GetGuid()).ToList() : [];
            return new DelegationScope(areas, all, sites);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return new DelegationScope([], false, []);
        }
    }

    private static DelegationView View(Delegation d, string delegator, string @delegate, DateOnly today)
    {
        var s = ParseScope(d.Scope);
        var status = d.RevokedAt is not null ? "revoked" : today < d.StartsOn ? "scheduled" : today > d.EndsOn ? "ended" : "active";
        return new DelegationView(d.Id, d.DelegatorId, delegator, d.DelegateId, @delegate, d.StartsOn, d.EndsOn, s, d.Reason, d.RevokedAt, status, d.CreatedAt);
    }
}
