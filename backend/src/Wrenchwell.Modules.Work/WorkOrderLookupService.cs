using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The data the work order add form and the detail dialogs need (R1b contract section 9, a frontend builder finding after
/// R1a), so Planner, Supervisor and Technician need neither configuration.view nor assets.view: the active types,
/// priorities and reasons of the work order lists, the caller's work_orders.view sites with their open locations, and a
/// search over the live assets of the caller's work_orders.create sites (typed asset code entry, MOB-02-AC4). Everything
/// is read inside the caller's organization (row-level security); nothing outside the caller's sites is returned.
/// </summary>
public sealed class WorkOrderLookupService(AppDbContext db, WorkAccess access, RequestCategoryService categories, WorkOrderCustomFields customFields, WorkOrderService orders,
    WorkOrderTemplateService templates)
{
    private const int SearchMax = 50;
    private const int QueryMax = 100;

    /// <summary>The add-form data; R2b WOM-40: the active work order custom fields, with the point <paramref name="typeId"/> requires each.</summary>
    public async Task<WorkOrderLookups> LookupsAsync(Guid? typeId = null, CancellationToken ct = default) => await LookupsAsync(typeId, [], ct);

    /// <summary>
    /// R4a: also the active work order templates ("Start from template", F60) and the checklists offered for the chosen type and
    /// assets (spec 6: auto-attached ones flagged; several non-auto candidates make the picker). Withdrawn and never-published
    /// templates are not offered.
    /// </summary>
    public async Task<WorkOrderLookups> LookupsAsync(Guid? typeId, IReadOnlyList<Guid> assetIds, CancellationToken ct = default)
    {
        var types = await ActiveValuesAsync(WorkOrderLists.Type, ct);
        var typeIds = types.Select(v => v.Id).ToList();
        var typeSettings = await db.Set<WorkOrderTypeSetting>().AsNoTracking().Where(s => typeIds.Contains(s.TypeValueId)).ToDictionaryAsync(s => s.TypeValueId, s => s.CloseoutLevel, ct);
        var priorities = await ActiveValuesAsync(WorkOrderLists.Priority, ct);
        var priorityIds = priorities.Select(v => v.Id).ToList();
        var prioritySettings = await db.Set<WorkOrderPrioritySetting>().AsNoTracking().Where(s => priorityIds.Contains(s.PriorityValueId)).ToDictionaryAsync(s => s.PriorityValueId, ct);

        var (sites, locations) = await SitesAndLocationsAsync(Areas.WorkOrders, Actions.View, ct);

        return new WorkOrderLookups(
            types.Select(v => new LookupType(v.Id, v.Code, v.Label, typeSettings.GetValueOrDefault(v.Id))).ToList(),
            priorities.Select(v => (v, s: prioritySettings.GetValueOrDefault(v.Id))).OrderBy(x => x.s?.Rank ?? short.MaxValue).ThenBy(x => x.v.SortOrder)
                .Select(x => new LookupPriority(x.v.Id, x.v.Code, x.v.Label, x.s?.Rank ?? 0, x.s?.Emergency ?? false)).ToList(),
            await ReasonsAsync(WorkOrderLists.HoldReason, ct),
            await ReasonsAsync(WorkOrderLists.CancelReason, ct),
            await ReasonsAsync(WorkOrderLists.DeclineReason, ct),
            sites,
            locations,
            await customFields.LookupAsync(typeId, ct),
            await templates.ListAsync(Wrenchwell.Data.Entities.ChecklistValues.Active, ct),
            await CandidatesAsync(typeId, assetIds, ct),
            await ReasonsAsync(OutOfServiceReasonList, ct, AssetsArea),
            await ReasonsAsync(WorkOrderLists.OtherCostCategory, ct),
            await AllValuesAsync(RemoteVerificationMethodList, ct));
    }

    // R6a F95: the "Remote verification method" list (active and retired, each with its flag)
    private const string RemoteVerificationMethodList = "remote verification method";

    private async Task<IReadOnlyList<LookupListValue>> AllValuesAsync(string normalizedName, CancellationToken ct) =>
        await (from v in db.Set<ConfigListValue>().AsNoTracking()
               join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
               where l.OwningArea == WorkOrderLists.Area && l.NameNormalized == normalizedName
               orderby v.SortOrder, v.Label
               select new LookupListValue(v.Id, v.Code, v.Label, v.Active)).ToListAsync(ct);

    // R5a: the downtime dialog's reasons live in the assets area's list (the same list the asset status path validates against)
    private const string AssetsArea = "assets";
    private const string OutOfServiceReasonList = "Out-of-service reason";

    private async Task<IReadOnlyList<ChecklistCandidate>> CandidatesAsync(Guid? typeId, IReadOnlyList<Guid> assetIds, CancellationToken ct)
    {
        var ids = assetIds.Distinct().ToList();
        if (typeId is null && ids.Count == 0) return [];
        var assets = await db.Set<Asset>().AsNoTracking().Where(a => ids.Contains(a.Id)).Select(a => new Wrenchwell.Modules.Work.Contracts.AssetRef(a.Id, a.AssetClassId)).ToListAsync(ct);
        var catalog = await orders.ChecklistCatalogAsync(ct);
        var resolution = ChecklistResolver.Resolve([], [.. catalog.Select(c => c.Candidate)], typeId ?? Guid.Empty, assets);
        return [.. resolution.Attached.Select(id => (id, auto: true)).Concat(resolution.Offered.Select(id => (id, auto: false)))
            .Select(x => (entry: catalog.Single(c => c.Candidate.TemplateId == x.id), x.auto))
            .Select(x => new ChecklistCandidate(x.entry.Candidate.TemplateId, x.entry.Name, x.entry.Kind, x.auto, x.entry.VersionNo))];
    }

    /// <summary>
    /// Run 3 R2a (PEN-31 AC1, frontend builder finding): the staff request add form of a caller holding only requests.create
    /// (Operator, Requester): the sites where they hold requests.create and their open locations. Nothing else.
    /// </summary>
    public async Task<RequestLookups> RequestLookupsAsync(CancellationToken ct = default)
    {
        var (sites, locations) = await SitesAndLocationsAsync(Areas.Requests, Actions.Create, ct);
        var normalized = RequestLists.DeclineReason.ToLowerInvariant();
        var reasons = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                             join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                             where l.NameNormalized == normalized && v.Active
                             orderby v.SortOrder, v.Label
                             select new LookupValue(v.Id, v.Code, v.Label)).ToListAsync(ct);
        return new RequestLookups(sites, locations.Select(l => new RequestLookupLocation(l.Id, l.SiteId, l.Path)).ToList(),
            await categories.ActiveForFormsAsync(anonymous: false, ct), reasons); // R2b WRQ-11: active categories with their current form; R3a: request decline reasons
    }

    private async Task<(List<LookupSite> Sites, List<LookupLocation> Locations)> SitesAndLocationsAsync(string area, string action, CancellationToken ct)
    {
        var scope = await access.SitesAsync(area, action, ct);
        var roots = db.Set<LocationNode>().AsNoTracking().Where(n => n.IsRoot && n.Status == "active");
        if (scope is not null) roots = roots.Where(n => scope.Contains(n.Id));
        var sites = await roots.OrderBy(n => n.Name).Select(n => new LookupSite(n.Id, n.Name)).ToListAsync(ct);
        var siteIds = sites.Select(s => s.Id).ToList();
        var nodes = await (from c in db.Set<LocationClosure>()
                           join n in db.Set<LocationNode>() on c.DescendantId equals n.Id
                           where siteIds.Contains(c.AncestorId)
                           select new { SiteId = c.AncestorId, n.Id, n.Name, n.ParentId, n.Status }).AsNoTracking().ToListAsync(ct);
        var byId = nodes.GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
        string PathOf(Guid id)
        {
            var names = new List<string>();
            for (var cur = byId.GetValueOrDefault(id); cur is not null && names.Count <= byId.Count; cur = cur.ParentId is { } p ? byId.GetValueOrDefault(p) : null) names.Add(cur.Name);
            names.Reverse();
            return string.Join(" / ", names);
        }

        bool OpenChain(Guid id)
        {
            for (var cur = byId.GetValueOrDefault(id); cur is not null; cur = cur.ParentId is { } p ? byId.GetValueOrDefault(p) : null)
            {
                if (cur.Status != "active") return false;
            }

            return true;
        }

        var locations = byId.Values.Where(n => OpenChain(n.Id)).Select(n => new LookupLocation(n.Id, n.SiteId, n.Name, PathOf(n.Id)))
            .OrderBy(l => l.Path, StringComparer.OrdinalIgnoreCase).ToList();
        return (sites, locations);
    }

    /// <summary>Live assets of the caller's work_orders.create sites whose name, tag or short code contains q; locationId narrows to that location and below.</summary>
    public Task<IReadOnlyList<AssetSearchItem>> SearchAssetsAsync(string? q, Guid? locationId, CancellationToken ct = default) =>
        SearchAssetsAsync(q, locationId, Areas.WorkOrders, Actions.Create, ct);

    /// <summary>The same search over the sites where the caller holds <paramref name="area"/>.<paramref name="action"/> (R2a: requests.create).</summary>
    public async Task<IReadOnlyList<AssetSearchItem>> SearchAssetsAsync(string? q, Guid? locationId, string area, string action, CancellationToken ct = default)
    {
        var scope = await access.SitesAsync(area, action, ct);
        var rows = from a in db.Set<Asset>().AsNoTracking()
                   join c in db.Set<LocationClosure>() on a.LocationId equals c.DescendantId
                   join n in db.Set<LocationNode>() on c.AncestorId equals n.Id
                   where n.IsRoot && a.Status != AssetStatuses.Retired && a.Status != AssetStatuses.Disposed
                   select new { a, SiteId = n.Id };
        if (scope is not null) rows = rows.Where(r => scope.Contains(r.SiteId));
        if (locationId is { } loc)
        {
            rows = rows.Where(r => db.Set<LocationClosure>().Any(c => c.AncestorId == loc && c.DescendantId == r.a.LocationId));
        }

        var term = q?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            if (term.Length > QueryMax) term = term[..QueryMax];
            var like = $"%{EscapeLike(term)}%";
            rows = rows.Where(r => EF.Functions.ILike(r.a.Name, like, "\\") || EF.Functions.ILike(r.a.Tag, like, "\\") || EF.Functions.ILike(r.a.ShortCode, like, "\\"));
        }

        return await rows.OrderBy(r => r.a.Name).ThenBy(r => r.a.ShortCode).Take(SearchMax)
            .Select(r => new AssetSearchItem(r.a.Id, r.a.Name, r.a.Tag, r.a.ShortCode, r.a.SafetyCritical)).ToListAsync(ct);
    }

    private async Task<List<ConfigListValue>> ActiveValuesAsync(string listName, CancellationToken ct, string area = WorkOrderLists.Area)
    {
        var normalized = listName.Trim().ToLowerInvariant();
        return await (from v in db.Set<ConfigListValue>()
                      join l in db.Set<ConfigList>() on v.ListId equals l.Id
                      where l.OwningArea == area && l.NameNormalized == normalized && v.Active
                      orderby v.SortOrder, v.Label
                      select v).AsNoTracking().ToListAsync(ct);
    }

    private async Task<IReadOnlyList<LookupValue>> ReasonsAsync(string listName, CancellationToken ct, string area = WorkOrderLists.Area) =>
        (await ActiveValuesAsync(listName, ct, area)).Select(v => new LookupValue(v.Id, v.Code, v.Label)).ToList();

    private static string EscapeLike(string s) => s.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal);
}
