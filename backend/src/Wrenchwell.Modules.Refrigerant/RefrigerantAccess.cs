using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Refrigerant.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Refrigerant;

/// <summary>
/// Run 14 R1 (RS isolation, RS roles; spec R1 4.2, 4.4, 8): the site scope of the refrigerant area. An appliance, a transaction or a clock outside
/// the caller's refrigerant.view sites, of another organization (RLS), or at a site where the pack is off answers 404 with the body of an unknown
/// id. A system job has every site. A write is person-only: a non-person actor or a refused source (import, rule, sync, AI, system) is refused
/// 403 regulated_action_person_only with one refusal row in its own unit (records.regulatedaction.refused).
/// </summary>
public sealed class RefrigerantAccess(IActorContext actor, IAccessEvaluator access, AppDbContext db, IPackSwitches switches, IRefusalAudit refusals,
    RefrigerantPackIdentity pack)
{
    private EffectiveAccess? _access;

    public Guid ActorId => actor.ActorId;

    public bool IsJob => !ActorKinds.IsEvaluated(actor.ActorKind);

    private async Task<EffectiveAccess> AccessAsync(CancellationToken ct) => _access ??= await access.ForUserAsync(actor.ActorId, null, ct);

    /// <summary>The sites where the caller holds refrigerant.<paramref name="verb"/> (null = every site).</summary>
    public async Task<IReadOnlyCollection<Guid>?> SitesAsync(string verb, CancellationToken ct) => await SitesAsync(Areas.Refrigerant, verb, ct);

    public async Task<IReadOnlyCollection<Guid>?> SitesAsync(string area, string verb, CancellationToken ct)
    {
        if (IsJob) return null;
        var set = (await AccessAsync(ct)).SitesFor($"{area}.{verb}");
        if (set is null) return [];
        return set.AllSites ? null : set.SiteIds.ToList();
    }

    public async Task<bool> HasAsync(string area, string verb, Guid siteId, CancellationToken ct) =>
        IsJob || (await AccessAsync(ct)).HasForSite(area, verb, siteId);

    public Task<bool> HasAsync(string verb, Guid siteId, CancellationToken ct) => HasAsync(Areas.Refrigerant, verb, siteId, ct);

    /// <summary>refrigerant.view at the site AND the pack on at the site; otherwise the unknown-id 404.</summary>
    public async Task EnsureVisibleAsync(Guid siteId, string entity, CancellationToken ct)
    {
        if (!await HasAsync(Actions.View, siteId, ct) || !await switches.IsActiveAsync(pack.PackCode, siteId, ct)) throw new NotFoundException(entity);
    }

    /// <summary>The verb at the site (a visible record), else 403 naming it.</summary>
    public async Task EnsureVerbAsync(string verb, Guid siteId, CancellationToken ct)
    {
        if (!await HasAsync(verb, siteId, ct)) throw new ForbiddenException($"You need {Areas.Refrigerant}.{verb} at this site.");
    }

    /// <summary>Refuses a non-person actor (403 regulated_action_person_only), audited in its own unit.</summary>
    public async Task EnsurePersonAsync(string route, string entityType, Guid entityId, CancellationToken ct)
    {
        if (RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        await refusals.WriteAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, entityType, entityId, null,
            new { route, actor_kind = actor.ActorKind.ToString(), source = actor.Source, code = RegulatedActorGuard.Code }), ct);
        throw new CodedException(403, RegulatedActorGuard.Code, "Only a person can record this on a regulated refrigerant record.");
    }

    /// <summary>The pack id of the pack the module serves (platform row, seeded).</summary>
    public async Task<Guid> PackIdAsync(CancellationToken ct) =>
        await db.Set<Pack>().AsNoTracking().Where(p => p.Code == pack.PackCode).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct) ?? throw new NotFoundException("Pack");

    public Task<bool> PackActiveAsync(Guid siteId, CancellationToken ct) => switches.IsActiveAsync(pack.PackCode, siteId, ct);

    /// <summary>Spec R1 4.4: a pack read with the pack off at every site of the caller (in <paramref name="sites"/>, null = all) answers the unknown 404.</summary>
    public async Task EnsurePackOnSomewhereAsync(IReadOnlyCollection<Guid>? sites, CancellationToken ct)
    {
        var candidates = sites ?? await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        foreach (var s in candidates) if (await PackActiveAsync(s, ct)) return;
        throw new NotFoundException("Pack");
    }

    /// <summary>Run 14 review fix R1-nit: the sites (of <paramref name="sites"/>, null = all of the organization) where the pack is on.</summary>
    public async Task<List<Guid>> ActiveSitesAsync(IReadOnlyCollection<Guid>? sites, CancellationToken ct)
    {
        var candidates = sites ?? await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        var active = new List<Guid>();
        foreach (var s in candidates) if (await PackActiveAsync(s, ct)) active.Add(s);
        return active;
    }

    public RefrigerantPackIdentity Pack => pack;
}
