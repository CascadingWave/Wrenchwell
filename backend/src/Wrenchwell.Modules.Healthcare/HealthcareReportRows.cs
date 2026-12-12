using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Healthcare.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Healthcare;

/// <summary>
/// Run 13b R1 (HCF-09, 10, 11, 12; RC3): shared reads of the Healthcare report sources. Every read runs under the caller's organization (RLS)
/// and the site set the report runner gives (the caller's sites where the pack is on); a site outside it lists no row. The rows are the
/// facts the customer filed: nothing here decides coverage, adequacy or a legal status (HR27).
/// </summary>
public sealed class HealthcareReads(AppDbContext db, IClock clock, HealthcareTypeScope scope)
{
    /// <summary>A bound on the records one run reads (the runner pages and caps the rows it answers).</summary>
    public const int MaxRecords = 5000;

    /// <summary>Review fix (FX1-1): true when the last read hit <see cref="MaxRecords"/> (the run then answers truncated, never a silent drop).</summary>
    public bool Truncated { get; private set; }

    public sealed record Rec(Guid Id, Guid SiteId, Guid? LocationNodeId, Guid? AssetId, string Title, string Status, DateTimeOffset? ClosedAt, Dictionary<string, string?> Fields);

    /// <summary>The records of <paramref name="typeCode"/> at the sites (null = every site), with their field_change addenda applied.</summary>
    public async Task<List<Rec>> RecordsAsync(string typeCode, IReadOnlySet<Guid>? sites, CancellationToken ct)
    {
        if (await scope.HidesAsync(typeCode, ct)) return []; // Gate 4 fix (CSE-1): an external account or a hidden type reads nothing here
        // review fix (FX1-1): the caller's site set is part of the query, BEFORE the bound (a site-restricted caller never loses rows to other sites)
        var siteList = sites?.ToList();
        var rows = await (from r in db.Set<PackRecord>().AsNoTracking()
                          join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                          where t.Code == typeCode && (siteList == null || siteList.Contains(r.SiteId))
                          orderby r.CreatedAt, r.Id
                          select new { r.Id, r.SiteId, r.LocationNodeId, r.AssetId, r.Title, r.Status, r.ClosedAt, r.Fields }).Take(MaxRecords + 1).ToListAsync(ct);
        Truncated |= rows.Count > MaxRecords; // review fix (FX2 nit): an earlier hit in the same run is kept
        if (Truncated) rows = rows[..MaxRecords];
        var list = new List<Rec>();
        foreach (var r in rows)
        {
            list.Add(new Rec(r.Id, r.SiteId, r.LocationNodeId, r.AssetId, r.Title, r.Status, r.ClosedAt, await PackRecordVehicles.EffectiveFieldsAsync(db, r.Id, r.Fields, ct)));
        }

        return list;
    }

    /// <summary>The names of location nodes (a site is a location node of the same id).</summary>
    public async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var set = ids.Distinct().ToList();
        return set.Count == 0 ? [] : await db.Set<LocationNode>().AsNoTracking().Where(n => set.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
    }

    /// <summary>The tag and name of assets.</summary>
    public async Task<Dictionary<Guid, string>> AssetLabelsAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var set = ids.Distinct().ToList();
        return set.Count == 0 ? [] : await db.Set<Asset>().AsNoTracking().Where(a => set.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Tag + " " + a.Name, ct);
    }

    /// <summary>The site-local date of each site (the as-of date when the run names none: never UTC, Standards Guide business dates).</summary>
    public async Task<Dictionary<Guid, DateOnly>> TodayAsync(IEnumerable<Guid> siteIds, CancellationToken ct)
    {
        var set = siteIds.Distinct().ToList();
        var zones = set.Count == 0 ? [] : await db.Set<Site>().AsNoTracking().Where(s => set.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.TimeZone, ct);
        return zones.ToDictionary(kv => kv.Key, kv => SiteDateMath.ToSiteLocalDate(clock.UtcNow, kv.Value));
    }

    public static DateOnly? Date(string? v) =>
        v is { Length: >= 10 } && DateOnly.TryParseExact(v[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    public static string? Text(IReadOnlyDictionary<string, string?> f, string code) => HealthcareRecordHook.Text(f, code);

    public static string Ds(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>Run 13b R1 (HCF-09-AC2): report source pack_code_editions: per site and code, the latest edition record effective on the as-of date.</summary>
public sealed class CodeEditionRows(HealthcareReads reads) : IPackRowSource, IPackRowSourceFiltered, IPackRowSourceTruncation
{
    public bool Truncated => reads.Truncated;

    public string Source => "pack_code_editions";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("recordId", "Record", "text"), new("number", "Record title", "text"), new("site", "Site", "text"), new("code", "Code", "text"),
        new("editionYear", "Edition year", "number"), new("effectiveFrom", "Effective from", "date"), new("interimAmendments", "Interim amendments", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.PackRecords, Actions.View);

    public Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default) =>
        RowsAsync(sites, new PackRowFilter(null, null, null, new Dictionary<string, string>()), ct);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, PackRowFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var records = await reads.RecordsAsync(HcfCodes.CodeEdition, sites, ct);
        var today = await reads.TodayAsync(records.Select(r => r.SiteId), ct);
        var names = await reads.NamesAsync(records.Select(r => r.SiteId), ct);
        var rows = new List<JsonObject>();
        // the record in force: the latest effective_from on or before the as-of date (ties: the later record), per site and code
        foreach (var g in records.GroupBy(r => (r.SiteId, Code: HealthcareReads.Text(r.Fields, "code") ?? string.Empty)))
        {
            var asOf = filter.AsOf ?? today.GetValueOrDefault(g.Key.SiteId);
            var inForce = g.Select(r => (r, From: HealthcareReads.Date(HealthcareReads.Text(r.Fields, "effective_from"))))
                .Where(x => x.From is { } f && f <= asOf).OrderBy(x => x.From).ThenBy(x => x.r.Id).Select(x => x.r).LastOrDefault();
            if (inForce is null) continue;
            rows.Add(new JsonObject
            {
                ["recordId"] = inForce.Id.ToString("D"), ["number"] = inForce.Title, ["site"] = names.GetValueOrDefault(inForce.SiteId), ["code"] = g.Key.Code,
                ["editionYear"] = int.TryParse(HealthcareReads.Text(inForce.Fields, "edition_year"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) ? y : null,
                ["effectiveFrom"] = HealthcareReads.Text(inForce.Fields, "effective_from"), ["interimAmendments"] = HealthcareReads.Text(inForce.Fields, "interim_amendments"),
            });
        }

        return rows;
    }
}

/// <summary>Run 13b R1 (HCF-10): report source pack_waivers: the filed waivers and State-code findings with their review date (a passed review is a fact, never a block).</summary>
public sealed class WaiverRows(HealthcareReads reads) : IPackRowSource, IPackRowSourceFiltered, IPackRowSourceTruncation
{
    public bool Truncated => reads.Truncated;

    public string Source => "pack_waivers";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("recordId", "Record", "text"), new("number", "Record title", "text"), new("site", "Site", "text"), new("kind", "Kind", "text"),
        new("provisionAffected", "Provision affected", "text"), new("periodStart", "Period start", "date"), new("periodEnd", "Period end", "date"),
        new("reviewDate", "Review date", "date"), new("reviewPassed", "Review date passed", "bool"), new("status", "Status", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.PackRecords, Actions.View);

    public Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default) =>
        RowsAsync(sites, new PackRowFilter(null, null, null, new Dictionary<string, string>()), ct);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, PackRowFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var records = await reads.RecordsAsync(HcfCodes.Waiver, sites, ct);
        var today = await reads.TodayAsync(records.Select(r => r.SiteId), ct);
        var names = await reads.NamesAsync(records.Select(r => r.SiteId), ct);
        return [.. records.Select(r =>
        {
            var asOf = filter.AsOf ?? today.GetValueOrDefault(r.SiteId);
            var review = HealthcareReads.Date(HealthcareReads.Text(r.Fields, "review_date"));
            return new JsonObject
            {
                ["recordId"] = r.Id.ToString("D"), ["number"] = r.Title, ["site"] = names.GetValueOrDefault(r.SiteId), ["kind"] = HealthcareReads.Text(r.Fields, "kind"),
                ["provisionAffected"] = HealthcareReads.Text(r.Fields, "provision_affected"), ["periodStart"] = HealthcareReads.Text(r.Fields, "period_start"),
                ["periodEnd"] = HealthcareReads.Text(r.Fields, "period_end"), ["reviewDate"] = HealthcareReads.Text(r.Fields, "review_date"),
                ["reviewPassed"] = review is { } d && d < asOf, ["status"] = r.Status,
            };
        })];
    }
}

/// <summary>
/// Run 13b R1 (HCF-12, HR4): report source pack_emergency_supply: the open markings per location with the finding the customer's own marking
/// shows: "supply source missing" (yes with no source asset), "no lamp listed" (no with no battery lamp), "unknown" (marked unknown).
/// </summary>
public sealed class EmergencySupplyRows(HealthcareReads reads) : IPackRowSource, IPackRowSourceTruncation
{
    public bool Truncated => reads.Truncated;

    public const string SourceMissing = "supply source missing";
    public const string NoLamp = "no lamp listed";
    public const string Unknown = "unknown";

    public string Source => "pack_emergency_supply";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("recordId", "Record", "text"), new("site", "Site", "text"), new("location", "Location", "text"), new("supply", "Emergency supply (customer's marking)", "text"),
        new("sourceAsset", "Source asset", "text"), new("lamps", "Battery lamp", "text"), new("finding", "Finding", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.PackRecords, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        var records = (await reads.RecordsAsync(HcfCodes.EmergencySupply, sites, ct)).Where(r => r.ClosedAt is null).ToList();
        var names = await reads.NamesAsync(records.Select(r => r.SiteId).Concat(records.Select(r => r.LocationNodeId).OfType<Guid>()), ct);
        var assetIds = records.SelectMany(r => new[] { HealthcareReads.Text(r.Fields, "source_asset"), HealthcareReads.Text(r.Fields, "battery_lamp") })
            .Select(v => Guid.TryParse(v, out var g) ? g : (Guid?)null).OfType<Guid>();
        var assets = await reads.AssetLabelsAsync(assetIds, ct);
        return [.. records.Select(r =>
        {
            var supply = HealthcareReads.Text(r.Fields, "supply");
            var source = Guid.TryParse(HealthcareReads.Text(r.Fields, "source_asset"), out var s) ? assets.GetValueOrDefault(s) : null;
            var lamp = Guid.TryParse(HealthcareReads.Text(r.Fields, "battery_lamp"), out var l) ? assets.GetValueOrDefault(l) : null;
            var finding = supply switch
            {
                "yes" when source is null => SourceMissing,
                "no" when lamp is null => NoLamp,
                "unknown" => Unknown,
                _ => string.Empty,
            };
            return new JsonObject
            {
                ["recordId"] = r.Id.ToString("D"), ["site"] = names.GetValueOrDefault(r.SiteId),
                ["location"] = r.LocationNodeId is { } loc ? names.GetValueOrDefault(loc) : null, ["supply"] = supply, ["sourceAsset"] = source, ["lamps"] = lamp, ["finding"] = finding,
            };
        })];
    }
}

/// <summary>
/// Run 13b R1 (HCF-11-AC2, HR3): report source pack_life_safety_unflagged: assets of the pack's classes that ask for flags (pack_config
/// expected_flags) and do not carry every one of them. Generic over the class data; the pack is the module's identity.
/// </summary>
public sealed class LifeSafetyUnflaggedRows(AppDbContext db, HealthcarePackIdentity pack, HealthcareTypeScope scope) : IPackRowSource, IPackRowSourceTruncation
{
    public bool Truncated { get; private set; }

    public string Source => "pack_life_safety_unflagged";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("assetId", "Asset id", "text"), new("assetNumber", "Asset", "text"), new("name", "Name", "text"), new("class", "Class", "text"), new("site", "Site", "text"),
        new("missingFlags", "Flags asked for", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.Assets, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        if (await scope.IsExternalAsync(ct)) return []; // Gate 4 fix (CSE-1): nothing of the healthcare area for an external account
        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == pack.PackCode).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct);
        if (packId is null) return [];
        var siteList = sites?.ToList(); // review fix (FX1-1): the site set before the bound
        var assets = await (from a in db.Set<Asset>().AsNoTracking()
                            join c in db.Set<AssetClass>().AsNoTracking() on a.AssetClassId equals c.Id
                            join lc in db.Set<LocationClosure>().AsNoTracking() on a.LocationId equals lc.DescendantId
                            join s in db.Set<Site>().AsNoTracking() on lc.AncestorId equals s.Id
                            where c.PackId == packId && c.PackConfig != null && a.Status != "retired" && (siteList == null || siteList.Contains(s.Id))
                            orderby a.Tag
                            select new { a.Id, a.Tag, a.Name, Class = c.Name, c.PackConfig, SiteId = s.Id }).Take(HealthcareReads.MaxRecords + 1).ToListAsync(ct);
        Truncated = assets.Count > HealthcareReads.MaxRecords;
        if (Truncated) assets = assets[..HealthcareReads.MaxRecords];
        var ids = assets.Select(a => a.Id).ToList();
        var live = await (from f in db.Set<AssetPackFlag>().AsNoTracking()
                          join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                          where ids.Contains(f.AssetId) && f.ClearedAt == null
                          select new { f.AssetId, d.Code }).ToListAsync(ct);
        var flags = live.GroupBy(x => x.AssetId).ToDictionary(g => g.Key, g => g.Select(x => x.Code).ToHashSet(StringComparer.Ordinal));
        var siteNames = await db.Set<LocationNode>().AsNoTracking().Where(n => assets.Select(a => a.SiteId).Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        var rows = new List<JsonObject>();
        foreach (var a in assets)
        {
            var missing = ClassPackConfigRules.ExpectedFlags(a.PackConfig).Where(f => !(flags.GetValueOrDefault(a.Id)?.Contains(f) ?? false)).ToList();
            if (missing.Count == 0) continue;
            rows.Add(new JsonObject
            {
                ["assetId"] = a.Id.ToString("D"), ["assetNumber"] = a.Tag, ["name"] = a.Name, ["class"] = a.Class, ["site"] = siteNames.GetValueOrDefault(a.SiteId),
                ["missingFlags"] = string.Join(", ", missing),
            });
        }

        return rows;
    }
}
