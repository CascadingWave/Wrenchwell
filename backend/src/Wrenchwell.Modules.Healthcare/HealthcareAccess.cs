using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Healthcare.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Healthcare;

/// <summary>
/// Run 13b R2 (RS isolation, RC4; spec R2 7, 8): the site scope of the healthcare area (the Run 14 RefrigerantAccess pattern). A record outside
/// the caller's healthcare.view sites, of another organization (RLS), or at a site where the pack is off answers 404 with the body of an
/// unknown id. A write is person-only: a non-person actor or a refused source (import, rule, sync, AI, system, API key) is refused 403
/// regulated_action_person_only with one refusal row in its own unit (records.regulatedaction.refused).
/// </summary>
public sealed class HealthcareAccess(IActorContext actor, IAccessEvaluator access, AppDbContext db, IPackSwitches switches, IRefusalAudit refusals, HealthcarePackIdentity pack,
    HealthcareTypeScope scope)
{
    public const string Entity = "Impairment";
    private EffectiveAccess? _access;

    public Guid ActorId => actor.ActorId;

    public bool IsJob => !ActorKinds.IsEvaluated(actor.ActorKind);

    public string PackCode => pack.PackCode;

    private async Task<EffectiveAccess> AccessAsync(CancellationToken ct) => _access ??= await access.ForUserAsync(actor.ActorId, null, ct);

    /// <summary>The sites where the caller holds healthcare.<paramref name="verb"/> (null = every site).</summary>
    public async Task<IReadOnlyCollection<Guid>?> SitesAsync(string verb, CancellationToken ct)
    {
        if (IsJob) return null;
        var set = (await AccessAsync(ct)).SitesFor($"{Areas.Healthcare}.{verb}");
        if (set is null) return [];
        return set.AllSites ? null : set.SiteIds.ToList();
    }

    public async Task<bool> HasAsync(string verb, Guid siteId, CancellationToken ct) => IsJob || (await AccessAsync(ct)).HasForSite(Areas.Healthcare, verb, siteId);

    public Task<bool> PackActiveAsync(Guid siteId, CancellationToken ct) => switches.IsActiveAsync(pack.PackCode, siteId, ct);

    /// <summary>healthcare.view at the site AND the pack on at the site; otherwise the unknown-id 404.</summary>
    public async Task EnsureVisibleAsync(Guid siteId, CancellationToken ct)
    {
        if (!await HasAsync(Actions.View, siteId, ct) || !await PackActiveAsync(siteId, ct) || await scope.HidesAsync(HcfR2Codes.Impairment, ct)) throw new NotFoundException(Entity);
    }

    /// <summary>Visible records stay readable after a switch-off (HR16): healthcare.view at the site only.</summary>
    public async Task EnsureReadableAsync(Guid siteId, CancellationToken ct)
    {
        if (!await HasAsync(Actions.View, siteId, ct) || await scope.HidesAsync(HcfR2Codes.Impairment, ct)) throw new NotFoundException(Entity); // CSE-1
    }

    /// <summary>The verb at the site (a visible record), else 403 naming it.</summary>
    public async Task EnsureVerbAsync(string verb, Guid siteId, CancellationToken ct)
    {
        if (!await HasAsync(verb, siteId, ct)) throw new ForbiddenException($"You need {Areas.Healthcare}.{verb} at this site.");
    }

    /// <summary>Refuses a non-person actor or a refused source (403 regulated_action_person_only), audited in its own unit.</summary>
    public async Task EnsurePersonAsync(string route, Guid entityId, CancellationToken ct)
    {
        if (RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        await refusals.WriteAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, "pack_record", entityId, null,
            new { route, record_type = HcfR2Codes.Impairment, actor_kind = actor.ActorKind.ToString(), source = actor.Source, code = RegulatedActorGuard.Code }), ct);
        throw new CodedException(403, RegulatedActorGuard.Code, "Only a person can record this on a fire protection impairment.");
    }

    /// <summary>The caller's healthcare.view sites where the pack is on (the board and history read nothing else).</summary>
    public async Task<IReadOnlySet<Guid>> PackSitesAsync(CancellationToken ct)
    {
        if (await scope.HidesAsync(HcfR2Codes.Impairment, ct)) return new HashSet<Guid>(); // Gate 4 fix (CSE-1): the board and history read nothing
        var view = await SitesAsync(Actions.View, ct) ?? await db.Set<Site>().AsNoTracking().Select(s => s.Id).ToListAsync(ct);
        var set = new HashSet<Guid>();
        foreach (var s in view)
            if (await PackActiveAsync(s, ct)) set.Add(s);
        return set;
    }

    public async Task<string> ZoneAsync(Guid siteId, CancellationToken ct) =>
        await db.Set<Site>().AsNoTracking().Where(s => s.Id == siteId).Select(s => s.TimeZone).SingleOrDefaultAsync(ct) ?? throw new NotFoundException(Entity);

    /// <summary>Whether <paramref name="nodeId"/> is a location node inside the site's tree.</summary>
    public Task<bool> InSiteAsync(Guid nodeId, Guid siteId, CancellationToken ct) =>
        db.Set<LocationClosure>().AsNoTracking().AnyAsync(c => c.AncestorId == siteId && c.DescendantId == nodeId, ct);
}
