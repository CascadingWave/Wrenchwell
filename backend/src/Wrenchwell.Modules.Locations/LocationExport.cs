using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Locations;

/// <summary>
/// Run 7 R3 ONB-R7-6 (RB-12, BR-26, BR-27): the locations CSV export in the locations import template's own columns, so the file re-imports
/// (the parent by its external key when it has one and always by its path of short codes from the site). Sites themselves are not rows (a
/// site is added on the site screen, not by the import). The ExportPlan steps: (0) a site filter outside the caller's export sites, or not
/// a site of the organization, answers 404; (1) count; (2) cap max_rows of rule set exports before the first byte; (3) ONE
/// locations.export.created (filter, row count, costs false; never rows) committed before the first byte; (4) the rows streamed in one
/// statement with every cell neutralised. Rows only at the caller's export sites (locations.export and locations.view). Closed locations
/// only with includeRetired.
/// </summary>
public sealed class LocationExport(AppDbContext db, IActorContext actor, IAccessEvaluator access, IAuditWriter audit, RuleLookup rules)
{
    public const string ExportCreated = "locations.export.created";

    private sealed class Row
    {
        public Guid? ParentId { get; init; }
        public string? ExternalKey { get; init; }
        public string Name { get; init; } = string.Empty;
        public string NodeType { get; init; } = string.Empty;
        public string? ShortCode { get; init; }
        public string? ParentKey { get; init; }
        public string? Description { get; init; }
    }

    public async Task<CsvStream> ExportAsync(Guid? siteId, bool includeRetired, CancellationToken ct = default)
    {
        await ExportPlan.BeginSnapshotAsync(db, ct); // fix round 3 FR-R7-2: count, event and read in one REPEATABLE READ snapshot
        var sites = await ExportSitesAsync(ct);
        await ExportPlan.EnsureSiteInViewAsync(db, siteId, sites, ct);
        var q = from n in db.Set<LocationNode>().AsNoTracking()
                join c in db.Set<LocationClosure>() on n.Id equals c.DescendantId
                join r in db.Set<LocationNode>() on c.AncestorId equals r.Id
                where r.IsRoot && !n.IsRoot
                select new { N = n, SiteId = r.Id };
        if (sites is not null) q = q.Where(x => sites.Contains(x.SiteId));
        if (siteId is { } s) q = q.Where(x => x.SiteId == s);
        if (!includeRetired) q = q.Where(x => x.N.Status != "closed");
        var count = await q.CountAsync(ct);
        var max = await ExportPlan.EnsureCapAsync(rules, ExportPlan.ExportsRuleSet, count, ct);
        await ExportPlan.AfterCountAsync(db, ct); // fix round 3 FR-R7-2: the event in a short default transaction, the read adopts the snapshot
        var ordered = from x in q
                      join t in db.Set<LocationNodeType>() on x.N.NodeTypeId equals t.Id
                      join p in db.Set<LocationNode>() on x.N.ParentId equals p.Id into ps
                      from p in ps.DefaultIfEmpty()
                      orderby x.SiteId, x.N.NameNormalized, x.N.Id
                      select new Row
                      {
                          ParentId = x.N.ParentId, ExternalKey = x.N.ExternalKey, Name = x.N.Name, NodeType = t.Name, ShortCode = x.N.ShortCode,
                          ParentKey = p == null ? null : p.ExternalKey, Description = x.N.Description,
                      };
        await audit.WriteAsync(new AuditEntry(ExportCreated, "export", Ids.New(), null, new
        {
            report = "locations", filter = new { siteId, includeRetired, sites = sites is null ? "all" : "export sites" }, rowCount = count, costs = false,
        }, SiteId: siteId), ct);
        var header = LocationImportTemplate.TemplateColumns.Select(c => c.Name).ToList();
        return await ExportPlan.StreamAsync(db, "locations.csv", header, RowsAsync(ordered, max, ct), ct, rules: rules);
    }

    /// <summary>One statement (ExportPlan.OneStatement), then per slice one lookup of the parents' short-code paths.</summary>
    private async IAsyncEnumerable<IReadOnlyList<object?>> RowsAsync(IQueryable<Row> ordered, int max, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var slice in ExportPlan.OneStatement(ordered, max, ct))
        {
            var paths = await LocationCodePaths.OfAsync(db, slice.Where(r => r.ParentId is not null).Select(r => r.ParentId!.Value), ct);
            foreach (var r in slice)
            {
                var parentPath = r.ParentId is { } pid ? paths.GetValueOrDefault(pid) : null;
                yield return [r.ExternalKey, r.Name, r.NodeType, r.ShortCode, r.ParentKey, parentPath, r.Description];
            }
        }
    }

    /// <summary>The caller's export sites: locations.export intersected with locations.view; null = every site (a system actor, or all-sites grants).</summary>
    private async Task<IReadOnlyCollection<Guid>?> ExportSitesAsync(CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return null;
        var a = await access.ForUserAsync(actor.ActorId, null, ct);
        // fix round 3 FR-R7-4: the one rule (EffectiveAccess.SitesFor): a delegation counts only for the verb it delegates (export and view
        // are never delegated, so a delegated approve never widens the export sites)
        var export = a.SitesFor($"{Areas.Locations}.{Actions.Export}") ?? new SiteSet(false, new HashSet<Guid>());
        var view = a.SitesFor($"{Areas.Locations}.{Actions.View}") ?? new SiteSet(false, new HashSet<Guid>());
        if (export.AllSites && view.AllSites) return null;
        if (export.AllSites) return [.. view.SiteIds];
        if (view.AllSites) return [.. export.SiteIds];
        return [.. export.SiteIds.Intersect(view.SiteIds)];
    }
}
