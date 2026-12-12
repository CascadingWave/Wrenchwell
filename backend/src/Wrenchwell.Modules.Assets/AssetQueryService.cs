using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// The location-first asset browser (scr-ast-asset-list, AST-04): a location subtree through location_closure, search
/// over the tsvector plus current and old tags, serial and short code, filters, and server-side paging. Limited to the
/// viewer's site scope; retired and disposed assets are hidden unless Show retired is on.
/// </summary>
public sealed partial class AssetQueryService(AppDbContext db, AssetAccess access, IAssetStructureReader structure, AssetService assets, IClock clock)
{
    /// <summary>Server sort (UX1 contract E): the list's visible text columns; default tag ascending.</summary>
    private static readonly SortMap<Asset> ListSorts = SortMap<Asset>.By(a => a.Id)
        .Key("tag", a => a.TagNormalized).Key("name", a => a.Name).Key("shortCode", a => a.ShortCode).Key("status", a => a.Status)
        .Key("safetyCritical", a => a.SafetyCritical);

    public async Task<AssetPage> ListAsync(AssetQuery q, CancellationToken ct = default)
    {
        var page = Math.Max(1, q.Page);
        var size = Math.Clamp(q.PageSize, 1, 200);
        var visible = await VisibleAsync(ct);
        var any = await visible.AnyAsync(ct);
        var query = visible;
        if (!q.ShowRetired) query = query.Where(a => a.Status != AssetStatuses.Retired && a.Status != AssetStatuses.Disposed);
        if (q.LocationId is { } loc)
        {
            if (q.IncludeBelow)
            {
                var subtree = structure.LocationSubtree(loc);
                query = query.Where(a => subtree.Contains(a.LocationId));
            }
            else
            {
                query = query.Where(a => a.LocationId == loc);
            }
        }

        if (q.SiteId is { } site)
        {
            var siteNodes = structure.LocationSubtree(site);
            query = query.Where(a => siteNodes.Contains(a.LocationId));
        }

        if (q.ClassId is { } cls) query = query.Where(a => a.AssetClassId == cls);
        if (q.CheckedOut == true) query = query.Where(a => db.Set<CustodyRecord>().Any(r => r.AssetId == a.Id && r.Status == CustodyStatuses.Out)); // Run 2 AST-30
        if (!string.IsNullOrWhiteSpace(q.Status)) query = query.Where(a => a.Status == q.Status);
        if (q.CriticalityLevelId is { } crit) query = query.Where(a => a.CriticalityLevelId == crit);
        if (q.SafetyCritical is { } sc) query = query.Where(a => a.SafetyCritical == sc);
        if (!string.IsNullOrWhiteSpace(q.PackFlag))
        {
            var flagged = from f in db.Set<AssetPackFlag>()
                          join d in db.Set<PackFlagDefinition>() on f.PackFlagDefinitionId equals d.Id
                          where d.Code == q.PackFlag && f.ClearedAt == null
                          select f.AssetId;
            query = query.Where(a => flagged.Contains(a.Id));
        }

        // Run 15 R7 (FDA-34, spec 4.4): the attribute filter (the value in force today; an unknown code 422; RLS keeps other organizations' values out)
        Dictionary<Guid, Dictionary<string, string>>? attrValues = null;
        if (!string.IsNullOrWhiteSpace(q.Attr))
        {
            attrValues = await AttributeMatchesAsync(q.Attr, ct);
            var matched = attrValues.Keys.ToList();
            query = query.Where(a => matched.Contains(a.Id));
        }

        string? term = null;
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            term = AssetService.NormalizeTag(q.Search);
            if (term.Length > 100) throw new ValidationException("search", "Keep the search to 100 characters.");
            var tokens = Tokens().Matches(term).Select(m => m.Value).Distinct().Take(8).ToList();
            var prefix = tokens.Count == 0 ? null : string.Join(" & ", tokens.Select(t => t + ":*"));
            var oldTags = db.Set<AssetTagHistory>().Where(h => h.TagNormalized.Contains(term)).Select(h => h.AssetId);
            var t = term;
            query = prefix is null
                ? query.Where(a => a.TagNormalized.Contains(t) || a.ShortCode.ToLower().Contains(t) || (a.SerialNormalized != null && a.SerialNormalized.Contains(t)) || oldTags.Contains(a.Id))
                : query.Where(a => a.SearchVector.Matches(EF.Functions.ToTsQuery("simple", prefix)) || a.TagNormalized.Contains(t) || a.ShortCode.ToLower().Contains(t)
                                   || (a.SerialNormalized != null && a.SerialNormalized.Contains(t)) || oldTags.Contains(a.Id));
        }

        var total = await query.CountAsync(ct);
        var ordered = ListSorts.Apply(query, q.Sort) ?? query.OrderBy(a => a.TagNormalized).ThenBy(a => a.Id);
        var rows = await ordered.Skip((page - 1) * size).Take(size)
            .Select(a => new { a.Id, a.ShortCode, a.Tag, a.TagNormalized, a.Name, a.AssetClassId, a.LocationId, a.Status, a.CriticalityLevelId, a.SafetyCritical, a.NeedsCompletion, a.IsCatchAll })
            .ToListAsync(ct);

        var ids = rows.Select(r => r.Id).ToList();
        var paths = await structure.PathsAsync(rows.Select(r => r.LocationId), ct);
        var classes = (await structure.ClassesAsync(ct)).ToDictionary(c => c.Id, c => c.Name);
        var levels = (await structure.CriticalityLevelsAsync(ct)).ToDictionary(l => l.Id, l => l.Label);
        var flags = await (from f in db.Set<AssetPackFlag>()
                           join d in db.Set<PackFlagDefinition>() on f.PackFlagDefinitionId equals d.Id
                           where ids.Contains(f.AssetId) && f.ClearedAt == null
                           select new { f.AssetId, d.Name }).ToListAsync(ct);
        var oldMatches = term is null
            ? []
            : await db.Set<AssetTagHistory>().Where(h => ids.Contains(h.AssetId) && h.ValidTo != null && h.TagNormalized.Contains(term)).Select(h => new { h.AssetId, h.Tag }).ToListAsync(ct);

        var now = clock.UtcNow; // CR-09: the same clock as the detail marker and the custody list
        var outRows = await db.Set<CustodyRecord>().Where(c => ids.Contains(c.AssetId) && c.Status == CustodyStatuses.Out)
            .Select(c => new { c.AssetId, Overdue = c.OverdueFlaggedAt != null || c.DueBackAt < now }).ToDictionaryAsync(c => c.AssetId, c => c.Overdue, ct);
        var items = rows.Select(r => new AssetListItem(r.Id, r.ShortCode, r.Tag, r.Name, r.AssetClassId, classes.GetValueOrDefault(r.AssetClassId, "Unknown class"), r.LocationId,
            paths.TryGetValue(r.LocationId, out var p) ? p.Path : "Unknown location", r.Status,
            r.CriticalityLevelId is { } c ? levels.GetValueOrDefault(c) : null, r.SafetyCritical, r.NeedsCompletion, r.IsCatchAll,
            flags.Where(f => f.AssetId == r.Id).Select(f => f.Name).Order().ToList(),
            term is not null && !r.TagNormalized.Contains(term) ? oldMatches.FirstOrDefault(o => o.AssetId == r.Id)?.Tag : null,
            outRows.ContainsKey(r.Id), outRows.GetValueOrDefault(r.Id)) { Attributes = attrValues?.GetValueOrDefault(r.Id) }).ToList();
        return new AssetPage(items, total, page, size, any);
    }

    private const int AttrFiltersMax = 2;

    /// <summary>
    /// Run 15 R7 (FDA-34; spec 4.4): the assets whose value in force today equals each filter (code:value, at most 2, comma separated; a text value
    /// compared ignoring case, a choice exactly), with the values matched. An unknown attribute code, an empty value or more than 2 filters is 422.
    /// A blank value is never a match (not set is not zero).
    /// </summary>
    private async Task<Dictionary<Guid, Dictionary<string, string>>> AttributeMatchesAsync(string attr, CancellationToken ct)
    {
        var parts = attr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is 0 or > AttrFiltersMax) throw new ValidationException("attr", $"Filter by 1 to {AttrFiltersMax} attributes, as code:value.");
        var filters = new List<(AttributeDefinition Def, string Value)>();
        foreach (var part in parts)
        {
            var at = part.IndexOf(':', StringComparison.Ordinal);
            var code = at <= 0 ? null : part[..at].Trim();
            var value = at <= 0 ? null : part[(at + 1)..].Trim();
            if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(value)) throw new ValidationException("attr", "Filter by an attribute as code:value.");
            var def = await db.Set<AttributeDefinition>().AsNoTracking().FirstOrDefaultAsync(d => d.Code == code && d.SubjectKind == AttributeValueService.SubjectAsset, ct)
                      ?? throw new ValidationException("attr", $"{code} is not an asset attribute.");
            filters.Add((def, value));
        }

        // Run 16 R3/R4 (FX16-15, C8): "the value in force today" is read at each asset's SITE business date (the location's root site, one query
        // for the subjects found; one local date per distinct site), never the UTC date
        var now = clock.UtcNow;
        var siteDates = new Dictionary<Guid, DateOnly>();
        DateOnly? orgToday = null;
        Dictionary<Guid, Dictionary<string, string>>? result = null;
        foreach (var (def, value) in filters)
        {
            var rows = await db.Set<AttributeValueHistory>().AsNoTracking().Where(h => h.SubjectKind == AttributeValueService.SubjectAsset && h.AttributeCode == def.Code).ToListAsync(ct);
            var subjects = rows.Select(r => r.SubjectId).Distinct().ToArray();
            var siteOf = subjects.Length == 0 ? new Dictionary<Guid, Guid>() : (await db.Database.SqlQuery<AssetSiteRow>($"""
                SELECT a.id AS "AssetId", r.id AS "SiteId" FROM app.asset a
                JOIN app.location_closure c ON c.org_id = a.org_id AND c.descendant_id = a.location_id
                JOIN app.location_node r ON r.org_id = c.org_id AND r.id = c.ancestor_id AND r.is_root
                WHERE a.id = ANY({subjects})
                """).ToListAsync(ct)).ToDictionary(x => x.AssetId, x => x.SiteId);
            foreach (var site in siteOf.Values.Distinct().Where(x => !siteDates.ContainsKey(x)).ToList())
                siteDates[site] = await Wrenchwell.Data.R5Reads.LocalDateAsync(db, site, now, ct);
            var hits = new Dictionary<Guid, string>();
            foreach (var g in rows.GroupBy(r => r.SubjectId))
            {
                // OR21: an asset whose location has no root site (no closure row) is read at the organization's business date, not dropped
                var day = siteOf.TryGetValue(g.Key, out var site) ? siteDates[site] : orgToday ??= await Wrenchwell.Data.BusinessDate.DateOfAsync(db, now, ct);
                if (AttributeValueService.Head([.. g], day) is not { } head) continue;
                var text = System.Text.Json.JsonSerializer.Deserialize<string?>(head.Value);
                if (string.IsNullOrWhiteSpace(text)) continue;
                var same = def.ValueType == "choice" ? string.Equals(text, value, StringComparison.Ordinal) : string.Equals(text.Trim(), value, StringComparison.OrdinalIgnoreCase);
                if (same) hits[g.Key] = text;
            }

            if (result is null) result = hits.ToDictionary(h => h.Key, h => new Dictionary<string, string>(StringComparer.Ordinal) { [def.Code] = h.Value });
            else
            {
                foreach (var id in result.Keys.Where(k => !hits.ContainsKey(k)).ToList()) result.Remove(id);
                foreach (var (id, v) in hits.Where(h => result.ContainsKey(h.Key))) result[id][def.Code] = v;
            }
        }

        return result ?? [];
    }

    /// <summary>The browser's location tree, one level at a time, with counts of visible live assets in each subtree.</summary>
    public async Task<IReadOnlyList<BrowseLocation>> BrowseAsync(Guid? parentId, CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Areas.Assets, Actions.View, ct);
        if (parentId is { } pid)
        {
            var parent = await structure.LocationAsync(pid, ct) ?? throw new NotFoundException("Location");
            if (sites is not null && !sites.Contains(parent.SiteId)) throw new NotFoundException("Location");
        }

        var nodes = (await structure.ChildLocationsAsync(parentId, ct)).Where(n => parentId is not null || sites is null || sites.Contains(n.Id)).ToList();
        var nodeIds = nodes.Select(n => n.Id).ToList();
        var visible = await VisibleAsync(ct);
        var counts = await (from c in db.Set<LocationClosure>()
                            join a in visible on c.DescendantId equals a.LocationId
                            where nodeIds.Contains(c.AncestorId) && a.Status != AssetStatuses.Retired && a.Status != AssetStatuses.Disposed
                            group a by c.AncestorId into g
                            select new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return nodes.Select(n => new BrowseLocation(n.Id, n.ParentId, n.Name, n.ShortCode, n.IsRoot, n.Status, n.HasChildren, counts.GetValueOrDefault(n.Id))).ToList();
    }

    /// <summary>Choices for the add, edit, status, transfer and restriction forms and the browser filters.</summary>
    public async Task<AssetLookups> LookupsAsync(CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Areas.Assets, Actions.View, ct);
        var classes = await structure.ClassesAsync(ct);
        var levels = await structure.CriticalityLevelsAsync(ct);
        var allSites = (await structure.SitesAsync(ct)).Where(s => sites is null || sites.Contains(s.Id)).ToList();
        var locations = (await structure.AllLocationsAsync(ct)).Where(l => sites is null || sites.Contains(l.SiteId)).ToList();
        var roles = await db.Set<Role>().Where(r => r.Status == "active").OrderBy(r => r.NameNormalized).Select(r => new LookupItem(r.Id, r.Name, true, null)).ToListAsync(ct);
        return new AssetLookups(
            classes.Select(c => new LookupItem(c.Id, c.Name, c.Active, c.NamingConvention)).ToList(),
            levels.Select(l => new LookupItem(l.Id, l.Label, l.Active, l.Consequence)).ToList(),
            allSites.Select(s => new LookupItem(s.Id, s.Name, s.Open, s.TimeZone)).ToList(),
            locations.Select(l => new LocationOption(l.Id, l.Path, l.SiteId, l.Open)).ToList(),
            await ListValuesAsync(AssetService.OutOfServiceReasons, ct),
            await ListValuesAsync(AssetService.RetirementReasons, ct),
            await ListValuesAsync(TransferService.TransferReasons, ct),
            await assets.AvailablePackFlagsAsync(null, ct),
            roles,
            await access.HasAsync(Areas.Assets, Actions.Create, ct),
            await access.HasAsync(Areas.Assets, Actions.Edit, ct),
            await access.HasAsync(Areas.Assets, Actions.Administer, ct),
            await ListValuesAsync(HoldService.ReasonList, ct));
    }

    private async Task<IReadOnlyList<LookupItem>> ListValuesAsync(string listName, CancellationToken ct) =>
        await (from v in db.Set<ConfigListValue>()
               join l in db.Set<ConfigList>() on v.ListId equals l.Id
               where l.NameNormalized == listName && v.Active
               orderby v.SortOrder, v.Label
               select new LookupItem(v.Id, v.Label, v.Active, v.Code)).ToListAsync(ct);

    /// <summary>Assets in the viewer's site scope (assets.view): none when the user has no scope (AST-26 S1).</summary>
    private async Task<IQueryable<Asset>> VisibleAsync(CancellationToken ct)
    {
        var sites = await access.SitesAsync(Areas.Assets, Actions.View, ct);
        if (sites is null) return db.Set<Asset>();
        var locations = structure.LocationsUnderSites(sites);
        return db.Set<Asset>().Where(a => locations.Contains(a.LocationId));
    }

    [GeneratedRegex("[a-z0-9]+")]
    private static partial Regex Tokens();
}

/// <summary>Run 16 R4 (FX16-15): an asset and its site (the root of its location).</summary>
internal sealed class AssetSiteRow
{
    public Guid AssetId { get; set; }
    public Guid SiteId { get; set; }
}
