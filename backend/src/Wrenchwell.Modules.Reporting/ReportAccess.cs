using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// The one reporting gate (Addendum D3, RPT-05, contract section 3). reports.* is necessary, never sufficient: a dataset or KPI declares its
/// source area and verb, and the rows are those of the sites where the principal holds every source verb (and reports.view). Cost columns only
/// with work_orders.view_costs at EVERY site in scope (Gate 3 Q3: a mixed-site caller loses cost for the whole result) and never for a service
/// account (RS1); purchasing prices only with purchasing.order or purchasing.approve at every site in scope (K250), never for a key. A system
/// actor (the snapshot job) sees every site. Tenant scope only: no operator path reaches this class (PLT-43).
/// </summary>
public sealed class ReportAccess(IActorContext actor, IAccessEvaluator evaluator, AppDbContext db, IClock clock) : IReportAccess
{
    private readonly Dictionary<Guid, EffectiveAccess> _access = [];
    private List<Guid>? _sites;
    private Guid? _recipient;

    public bool IsSystem => _recipient is null && !ActorKinds.IsEvaluated(actor.ActorKind);

    public bool IsServiceAccount => _recipient is null && actor.ActorKind == ActorKind.ServiceAccount;

    public Guid ActorId => _recipient ?? actor.ActorId;

    /// <summary>
    /// Run 6 R4a (RPT-03, RPT-21, RS3): the scheduled-delivery job evaluates EACH recipient as that user (system jobs bypass per-user access,
    /// so nothing is inherited from the owner or the job). After this call every decision of this scope is the recipient's own
    /// (IAccessEvaluator.ForUserAsync); the audit actor stays the system job. One recipient per scope.
    /// </summary>
    public void ActAsRecipient(Guid userId)
    {
        if (_recipient is { } r && r != userId) throw new InvalidOperationException("One recipient per scope.");
        _recipient = userId;
    }

    public Task<DatasetScope> ScopeAsync(ReportSource source, ReportPrincipal? principal, CancellationToken ct = default) => ScopeAsync([source], principal, ct);

    /// <summary>The scope of a source that needs several verbs (for example cost.downtime: work_orders.view and assets.view): the sites where all are held.</summary>
    public async Task<DatasetScope> ScopeAsync(IReadOnlyList<ReportSource> sources, ReportPrincipal? principal, CancellationToken ct = default)
    {
        if (principal is null && IsSystem) return new DatasetScope(null, true, true, false, true);
        var a = await AccessOfAsync(principal, ct);
        var serviceAccount = principal is null && IsServiceAccount;
        if (!a.Has(Areas.Reports, Actions.View)) throw new ForbiddenException("Reports need reports.view.");
        var scope = Grant(a, Areas.Reports, Actions.View);
        foreach (var s in sources)
        {
            var g = Grant(a, s.Area, s.Verb);
            if (g is null) throw Forbidden(s);
            scope = scope is null ? g : scope.Intersect(g);
        }

        var sites = await ResolveAsync(scope!, ct);
        if (sites.Count == 0) throw Forbidden(sources[0]);
        var all = await OrgSitesAsync(ct);
        var allVisible = all.All(sites.Contains);
        var cost = !serviceAccount && await CoversAsync(a, [(Areas.WorkOrders, Actions.ViewCosts)], sites, ct);
        var prices = !serviceAccount && await CoversAsync(a, [(Areas.Purchasing, Actions.Order), (Areas.Purchasing, Actions.Approve)], sites, ct);
        return new DatasetScope(allVisible ? null : sites, cost, prices, serviceAccount, allVisible);
    }

    /// <summary>
    /// R2 contract 0 (the stricter per-site rule): whether the caller may see cost at ONE site (work_orders.view_costs there; never a service
    /// account; always the system actor). A single-site read the caller may cost sees costs although a mixed-site scope does not.
    /// </summary>
    public async Task<bool> CostAllowedAtAsync(Guid siteId, CancellationToken ct = default)
    {
        if (IsSystem) return true;
        if (IsServiceAccount) return false;
        return await CoversAsync(await AccessOfAsync(null, ct), [(Areas.WorkOrders, Actions.ViewCosts)], new HashSet<Guid> { siteId }, ct);
    }

    public async Task<ReportAccessView> DecisionAsync(CancellationToken ct = default)
    {
        if (IsSystem) return new ReportAccessView(true, true, true, true, true, true, CostAll, true, true, true, true, true, true);
        var a = await AccessOfAsync(null, ct);
        if (!a.Has(Areas.Reports, Actions.View)) throw new ForbiddenException("Reports need reports.view.");
        var catalog = CatalogRule(a);
        string costs;
        if (IsServiceAccount) costs = CostNone;
        else
        {
            var g = Grant(a, Areas.WorkOrders, Actions.ViewCosts);
            if (g is null) costs = CostNone;
            else
            {
                var sites = await ResolveAsync(g, ct);
                var org = await OrgSitesAsync(ct);
                costs = sites.Count == 0 ? CostNone : org.All(sites.Contains) ? CostAll : CostSome;
            }
        }

        return new ReportAccessView(true, catalog, a.Has(Areas.Reports, Actions.Administer), a.Has(Areas.Reports, Actions.Approve), a.Has(Areas.Reports, Actions.Edit),
            a.Has(Areas.Reports, Actions.Export), costs, a.Has(Areas.Reports, Actions.Administer), a.Has(Areas.Reports, Actions.Export), await BudgetsAsync(a, ct),
            await OperationsAllowedAsync(ct), a.Has(Areas.Reports, Actions.Create), a.Has(Areas.Reports, Actions.Edit)); // Run 6 R3a (K320): operations, create, alerts
    }

    /// <summary>
    /// Run 6 R3a (RPT-20, K317): the operations-leader page rule. reports.view through a role other than the "own dashboard only" baseline
    /// roles Technician and Storeroom (D2); a service account with reports.view reads it (costs hidden, RS1); the system actor always.
    /// </summary>
    public async Task<bool> OperationsAllowedAsync(CancellationToken ct = default)
    {
        if (IsSystem) return true;
        if (!(await AccessOfAsync(null, ct)).Has(Areas.Reports, Actions.View)) return false;
        if (IsServiceAccount) return true;
        var me = ActorId;
        var now = clock.UtcNow;
        var holders = await (from ra in db.Set<RoleAssignment>().AsNoTracking()
                             join r in db.Set<Role>().AsNoTracking() on ra.RoleId equals r.Id
                             join rp in db.Set<RolePermission>().AsNoTracking() on r.Id equals rp.RoleId
                             join p in db.Set<Permission>().AsNoTracking() on rp.PermissionId equals p.Id
                             where ra.UserId == me && ra.EffectiveFrom <= now && (ra.EffectiveTo == null || ra.EffectiveTo > now) && r.Status == "active"
                                   && rp.EffectiveFrom <= now && (rp.EffectiveTo == null || rp.EffectiveTo > now) && p.Area == Areas.Reports && p.Action == Actions.View
                             select new { r.Name, r.Baseline }).ToListAsync(ct);
        return holders.Any(h => !(h.Baseline && DashboardDefinitions.DashboardOnlyRoles.Contains(h.Name)));
    }

    /// <summary>K309: budgets are visible when reports.administer and work_orders.view_costs are both held at one site or more (never a key).</summary>
    private async Task<bool> BudgetsAsync(EffectiveAccess a, CancellationToken ct)
    {
        if (IsServiceAccount || Grant(a, Areas.Reports, Actions.Administer) is not { } admin || Grant(a, Areas.WorkOrders, Actions.ViewCosts) is not { } cost) return false;
        return (await ResolveAsync(admin.Intersect(cost), ct)).Count > 0;
    }

    public const string CostAll = "all";
    public const string CostSome = "some";
    public const string CostNone = "none";

    /// <summary>
    /// A11 catalog-access rule: reports.view alone opens dashboards and Home only; the KPI library, definitions, trend, settings and targets
    /// need reports.view plus one of create, export, approve, administer. A service account (scopes view and export only) reads definitions
    /// with reports.view (RPT-08 permissions, RPT-13: keys read the setting in force through the definition endpoint).
    /// </summary>
    public async Task EnsureCatalogAsync(CancellationToken ct)
    {
        if (IsSystem) return;
        var a = await AccessOfAsync(null, ct);
        if (!a.Has(Areas.Reports, Actions.View) || !CatalogRule(a))
            throw new ForbiddenException("The KPI library needs reports.view with reports.create, export, approve or administer.");
    }

    public async Task<bool> HasAsync(string area, string action, CancellationToken ct)
    {
        if (IsSystem) return true;
        return (await AccessOfAsync(null, ct)).Has(area, action);
    }

    /// <summary>Every site of the organization (the denominator of "Your sites (n of m)").</summary>
    public async Task<IReadOnlyList<Guid>> OrgSitesAsync(CancellationToken ct) =>
        _sites ??= await db.Set<Site>().AsNoTracking().OrderBy(s => s.Id).Select(s => s.Id).ToListAsync(ct);

    private bool CatalogRule(EffectiveAccess a) =>
        IsServiceAccount || a.Has(Areas.Reports, Actions.Create) || a.Has(Areas.Reports, Actions.Export) || a.Has(Areas.Reports, Actions.Approve) ||
        a.Has(Areas.Reports, Actions.Administer);

    private static CodedException Forbidden(ReportSource s) =>
        new(403, ReportingErrors.ReportSourceForbidden, $"This KPI or report reads {s.Area.Replace('_', ' ')} data; it needs {s.Area}.{s.Verb} at a site.");

    private static SiteSet? Grant(EffectiveAccess a, string area, string verb) => a.Grants.TryGetValue($"{area}.{verb}", out var s) ? s : null;

    private async Task<IReadOnlySet<Guid>> ResolveAsync(SiteSet set, CancellationToken ct) =>
        set.AllSites ? (await OrgSitesAsync(ct)).ToHashSet() : set.SiteIds.Where((await OrgSitesAsync(ct)).Contains).ToHashSet();

    private async Task<bool> CoversAsync(EffectiveAccess a, (string Area, string Verb)[] anyOf, IReadOnlySet<Guid> sites, CancellationToken ct)
    {
        SiteSet? union = null;
        foreach (var (area, verb) in anyOf)
        {
            if (Grant(a, area, verb) is { } g) union = union is null ? g : union.Union(g);
        }

        if (union is null) return false;
        var held = await ResolveAsync(union, ct);
        return sites.All(held.Contains);
    }

    private async Task<EffectiveAccess> AccessOfAsync(ReportPrincipal? principal, CancellationToken ct)
    {
        var user = principal?.UserId ?? ActorId;
        if (!_access.TryGetValue(user, out var a)) _access[user] = a = await evaluator.ForUserAsync(user, null, ct);
        return a;
    }
}
