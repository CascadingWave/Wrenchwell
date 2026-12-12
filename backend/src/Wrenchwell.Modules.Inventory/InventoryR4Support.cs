using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

/// <summary>
/// Run 5 R4 helpers shared by counts, calibration, the jobs and the reminder sources: rule data read as numbers, flags, texts and day lists
/// (never a literal in code), site facts (name, time zone, the site of a location through location_closure) and the recipients of the
/// inventory notices. "Storeroom users" of a site are the active users (never the system actor) holding inventory.receive there (the
/// Storeroom baseline role; administrators hold it too); count holders hold inventory.count. Addresses are never read here.
/// </summary>
public sealed class InventoryR4Support(AppDbContext db, RuleLookup rules, IAccessEvaluator evaluator, IClock clock)
{
    private readonly Dictionary<Guid, EffectiveAccess> _access = [];
    private List<Guid>? _users;

    public async Task<decimal> NumberAsync(string set, string key, CancellationToken ct) =>
        (await rules.GetAsync(set, key, null, ct)).Number ?? throw new InvalidOperationException($"Rule {set}/{key} has no number.");

    public Task<bool> BoolAsync(string set, string key, CancellationToken ct) => rules.BoolAsync(set, key, ct);

    /// <summary>A text rule value given as text or as a JSON string; null when unset.</summary>
    public async Task<string?> TextAsync(string set, string key, CancellationToken ct)
    {
        var v = await rules.TryGetAsync(set, key, null, ct);
        if (v?.Text is { Length: > 0 } t) return t;
        if (v?.Json is { Length: > 0 } j)
        {
            using var doc = JsonDocument.Parse(j);
            return doc.RootElement.ValueKind == JsonValueKind.String ? doc.RootElement.GetString() : doc.RootElement.GetRawText();
        }

        return null;
    }

    /// <summary>A JSON list of whole days (for example warn_days_list); empty when unset.</summary>
    public async Task<IReadOnlyList<int>> DayListAsync(string set, string key, CancellationToken ct)
    {
        var v = await rules.TryGetAsync(set, key, null, ct);
        if (string.IsNullOrWhiteSpace(v?.Json)) return v?.Number is { } n ? [(int)n] : [];
        return JsonSerializer.Deserialize<int[]>(v.Json) ?? [];
    }

    /// <summary>A JSON object of text values (for example tier_cadence); empty when unset.</summary>
    public async Task<IReadOnlyDictionary<string, string>> TextMapAsync(string set, string key, CancellationToken ct)
    {
        var v = await rules.TryGetAsync(set, key, null, ct);
        if (string.IsNullOrWhiteSpace(v?.Json)) return new Dictionary<string, string>();
        return JsonSerializer.Deserialize<Dictionary<string, string>>(v.Json) ?? [];
    }

    /// <summary>The site (root location node) of each location.</summary>
    public async Task<Dictionary<Guid, Guid>> SitesOfLocationsAsync(IReadOnlyCollection<Guid> locationIds, CancellationToken ct)
    {
        if (locationIds.Count == 0) return [];
        var rows = await (from c in db.Set<LocationClosure>()
                          join n in db.Set<LocationNode>() on c.AncestorId equals n.Id
                          where locationIds.Contains(c.DescendantId) && n.IsRoot
                          select new { c.DescendantId, Site = n.Id }).ToListAsync(ct);
        var result = new Dictionary<Guid, Guid>();
        foreach (var r in rows) result.TryAdd(r.DescendantId, r.Site);
        return result;
    }

    public sealed record SiteFacts(Guid Id, string Name, string TimeZone);

    public async Task<Dictionary<Guid, SiteFacts>> SitesAsync(IReadOnlyCollection<Guid> siteIds, CancellationToken ct)
    {
        if (siteIds.Count == 0) return [];
        return await (from s in db.Set<Site>().AsNoTracking()
                      join n in db.Set<LocationNode>() on s.Id equals n.Id
                      where siteIds.Contains(s.Id)
                      select new SiteFacts(s.Id, n.Name, s.TimeZone)).ToDictionaryAsync(s => s.Id, ct);
    }

    public DateOnly TodayAt(SiteFacts site) => SiteDateMath.Today(clock, site.TimeZone);

    /// <summary>Active users (never the system actor) holding area.action AND area.view at the site.</summary>
    public async Task<IReadOnlyList<Guid>> HoldersAsync(string area, string action, Guid siteId, CancellationToken ct)
    {
        _users ??= await db.Set<AppUser>().AsNoTracking().Where(u => u.Status == "active" && u.Id != SystemActor.Id).Select(u => u.Id).ToListAsync(ct);
        var result = new List<Guid>();
        foreach (var u in _users)
        {
            if (!_access.TryGetValue(u, out var a)) _access[u] = a = await evaluator.ForUserAsync(u, null, ct);
            // G4 CSE-R5-44: a notice about a site goes only to people who may also VIEW that area at the site (the ReorderService / PurchasingNotices rule)
            if (a.HasForSite(area, action, siteId) && a.HasForSite(area, Actions.View, siteId)) result.Add(u);
        }

        return result;
    }

    public Task<IReadOnlyList<Guid>> StoreroomUsersAsync(Guid siteId, CancellationToken ct) => HoldersAsync(Areas.Inventory, Actions.Receive, siteId, ct);

    /// <summary>A per-organization transaction advisory lock tried without waiting (false: another worker holds it).</summary>
    public async Task<bool> TryLockAsync(string name, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var key = name + ":" + org;
        return await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtextextended({key}, 0)) AS \"Value\"").FirstAsync(ct);
    }
}
