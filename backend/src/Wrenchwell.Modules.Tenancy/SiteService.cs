using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Tenancy;

/// <summary>
/// Sites (PLT-11): a site is the root node of the location tree plus its profile (app.site, 1:1, same id).
/// The root node type is created on first use. Sites are closed and reopened, never deleted. A signed-in user sees only
/// the sites of their site scope (sites.view); a site outside it is answered "not found" like another organization's.
/// </summary>
public sealed class SiteService(AppDbContext db, IAuditWriter audit, ActorContext actor, IAccessEvaluator access) : ISiteService
{
    public async Task<Guid> CreateAsync(SiteInput input, CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        await ValidateAsync(input.Name, input.ShortCode, input.AddressLine1, input.City, input.Country, input.TimeZone, input.Latitude, input.Longitude, null, ct);

        var rootType = await db.Set<LocationNodeType>().SingleOrDefaultAsync(t => t.IsRootType, ct);
        if (rootType is null)
        {
            rootType = new LocationNodeType { OrgId = orgId, Id = Ids.New(), Name = "Site", IsRootType = true, LevelGuidance = "Top level: one per site" };
            db.Add(rootType);
        }

        var node = new LocationNode
        {
            OrgId = orgId, Id = Ids.New(), Name = input.Name.Trim(), ShortCode = Blank(input.ShortCode), NodeTypeId = rootType.Id,
            ParentId = null, IsRoot = true,
        };
        db.Add(node);
        db.Add(new LocationClosure { OrgId = orgId, AncestorId = node.Id, DescendantId = node.Id, Depth = 0 });
        var site = new Site
        {
            OrgId = orgId, Id = node.Id, AddressLine1 = input.AddressLine1.Trim(), AddressLine2 = Blank(input.AddressLine2), City = input.City.Trim(),
            Region = Blank(input.Region), PostalCode = Blank(input.PostalCode), Country = input.Country!, TimeZone = input.TimeZone!,
            ContactName = Blank(input.ContactName), ContactDetails = Blank(input.ContactDetails), Latitude = input.Latitude, Longitude = input.Longitude,
        };
        db.Add(site);
        await db.SaveChangesAsync(ct);
        // Run 4 R1b (PLN-09, DBE finding S2): the first time zone history row of a new site
        await SiteScheduleService.RecordZoneAsync(db, site.Id, site.TimeZone, null, DateTimeOffset.UtcNow, "Zone set when the site was created", actor.ActorId, null, ct);
        await audit.WriteAsync(new AuditEntry("site.created", "site", site.Id, null,
            new { node.Name, node.ShortCode, site.City, site.Country, site.TimeZone }, SiteId: site.Id), ct);
        return site.Id;
    }

    public async Task<IReadOnlyList<SiteSummary>> ListAsync(CancellationToken ct = default)
    {
        var scope = await ScopeAsync(Actions.View, ct);
        var rows = await (from s in db.Set<Site>()
                          join n in db.Set<LocationNode>() on s.Id equals n.Id
                          orderby n.NameNormalized
                          select new SiteSummary(s.Id, n.Name, n.ShortCode, s.City, s.Country, s.TimeZone, n.Status)).ToListAsync(ct);
        return rows.Where(r => scope is null || scope.AllSites || scope.SiteIds.Contains(r.Id)).ToList();
    }

    /// <summary>Run 17 R4 (S17-18): a search is used up to its first QueryMax characters (the WorkOrderLookupService contract).</summary>
    private const int QueryMax = 200;

    private const string LikeEscape = @"\"; // Npgsql sends ESCAPE '' for the two-argument ILike, so the escape character is named

    private static string EscapeLike(string s) => s.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal);

    public async Task<IReadOnlyList<SiteListItem>> ListVisibleAsync(string? status, string? search, CancellationToken ct = default)
    {
        var scope = await ScopeAsync(Actions.View, ct);
        var q = from s in db.Set<Site>()
                join n in db.Set<LocationNode>() on s.Id equals n.Id
                select new { s, n };
        if (status is "active" or "closed") q = q.Where(x => x.n.Status == status);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var trimmed = search.Trim();
            var term = $"%{EscapeLike(trimmed.Length > QueryMax ? trimmed[..QueryMax] : trimmed)}%"; // Run 17 R4 (S17-18): wildcards literal; at most QueryMax characters
            q = q.Where(x => EF.Functions.ILike(x.n.Name, term, LikeEscape) || (x.n.ShortCode != null && EF.Functions.ILike(x.n.ShortCode, term, LikeEscape))
                             || EF.Functions.ILike(x.s.City, term, LikeEscape) || EF.Functions.ILike(x.s.AddressLine1, term, LikeEscape));
        }

        var rows = await q.OrderBy(x => x.n.NameNormalized)
            .Select(x => new SiteListItem(x.s.Id, x.n.Name, x.n.ShortCode, x.s.AddressLine1, x.s.City, x.s.Region, x.s.Country, x.s.TimeZone, x.n.Status))
            .ToListAsync(ct);
        return rows.Where(r => scope is null || scope.AllSites || scope.SiteIds.Contains(r.Id)).ToList();
    }

    public async Task<SiteDetail> GetAsync(Guid id, CancellationToken ct = default)
    {
        var (site, node) = await LoadAsync(id, Actions.View, ct);
        return Detail(site, node);
    }

    public async Task<SiteDetail> UpdateAsync(Guid id, SiteUpdate u, CancellationToken ct = default)
    {
        var (site, node) = await LoadAsync(id, Actions.Edit, ct);
        if (u.RowVersion != site.RowVersion) throw new ConcurrencyException();
        if (node.Status == "closed") throw new ConflictException("This site is closed. Reopen it to make changes.");
        await ValidateAsync(u.Name, u.ShortCode, u.AddressLine1, u.City, u.Country, u.TimeZone, u.Latitude, u.Longitude, id, ct);
        if (!string.Equals(u.TimeZone, site.TimeZone, StringComparison.Ordinal))
        {
            // review fix round 1 F7 (RULING, conservative, RS): the zone is changed only on the dedicated route (scheduling.administer, a reason,
            // effective now); the site form refuses a different zone and saves nothing. An equal zone is no change.
            throw new CodedException(409, SiteCodes.UseTimeZoneChange, "Change the time zone on the site time-zone screen: it needs a reason and the administer permission.",
                new Dictionary<string, object?> { ["route"] = $"/api/v1/scheduling/sites/{id}/time-zone", ["timeZone"] = site.TimeZone });
        }

        var old = Detail(site, node);
        node.Name = u.Name.Trim();
        node.ShortCode = Blank(u.ShortCode);
        site.AddressLine1 = u.AddressLine1.Trim();
        site.AddressLine2 = Blank(u.AddressLine2);
        site.City = u.City.Trim();
        site.Region = Blank(u.Region);
        site.PostalCode = Blank(u.PostalCode);
        site.Country = u.Country;
        site.ContactName = Blank(u.ContactName);
        site.ContactDetails = Blank(u.ContactDetails);
        site.Latitude = u.Latitude;
        site.Longitude = u.Longitude;
        db.ChangeTracker.DetectChanges();
        if (db.Entry(site).State == EntityState.Unchanged && db.Entry(node).State == EntityState.Unchanged) return old;
        // the site profile's row version guards the whole site: advance it even when only the node changed
        if (db.Entry(site).State == EntityState.Unchanged) db.Entry(site).State = EntityState.Modified;
        await db.SaveChangesAsync(ct);
        var now = Detail(site, node);
        await audit.WriteAsync(new AuditEntry("site.updated", "site", id, Changed(old, now, true), Changed(old, now, false), SiteId: id), ct);
        return now; // F7: the zone is never changed here (the K28 site-form zone history path is retired with it)
    }

    /// <summary>PLT-11 AC5: a closed site keeps its records readable; there is no delete action for sites.</summary>
    public Task<SiteDetail> CloseAsync(Guid id, SiteStatusChange change, CancellationToken ct = default) => SetStatusAsync(id, "closed", change, ct);

    public Task<SiteDetail> ReopenAsync(Guid id, SiteStatusChange change, CancellationToken ct = default) => SetStatusAsync(id, "active", change, ct);

    private async Task<SiteDetail> SetStatusAsync(Guid id, string status, SiteStatusChange change, CancellationToken ct)
    {
        var (site, node) = await LoadAsync(id, Actions.Close, ct);
        if (change.RowVersion != site.RowVersion) throw new ConcurrencyException();
        var reason = (change.Reason ?? string.Empty).Trim();
        if (reason.Length == 0) throw new ValidationException("reason", "Give a reason.");
        if (reason.Length > 500) throw new ValidationException("reason", "Keep the reason to 500 characters.");
        if (node.Status == status) throw new ConflictException(status == "closed" ? "This site is already closed." : "This site is already open.");
        var old = node.Status;
        node.Status = status;
        db.Entry(site).State = EntityState.Modified; // advance the site's row version with the status change
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(status == "closed" ? "site.closed" : "site.reopened", "site", id, new { status = old }, new { status }, reason, SiteId: id), ct);
        return Detail(site, node);
    }

    /// <summary>The site and its root node, or not found when absent, in another organization, or outside the user's scope for the action.</summary>
    internal async Task<(Site Site, LocationNode Node)> LoadAsync(Guid id, string action, CancellationToken ct)
    {
        var site = await db.Set<Site>().SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Site");
        var scope = await ScopeAsync(action, ct);
        if (scope is not null && !scope.AllSites && !scope.SiteIds.Contains(id)) throw new NotFoundException("Site");
        var node = await db.Set<LocationNode>().SingleAsync(n => n.Id == id, ct);
        return (site, node);
    }

    /// <summary>The user's site set for sites.&lt;action&gt;; null for a system actor (all sites); an empty set when not granted.</summary>
    private async Task<SiteSet?> ScopeAsync(string action, CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return null;
        var a = await access.ForUserAsync(actor.ActorId, null, ct);
        return a.Grants.TryGetValue($"{Areas.Sites}.{action}", out var set) ? set : new SiteSet(false, new HashSet<Guid>());
    }

    private async Task ValidateAsync(string? name, string? shortCode, string? line1, string? city, string? country, string? zone, decimal? lat, decimal? lon, Guid? self, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(name)) errors["name"] = ["Enter the site name."];
        else if (name.Trim().Length > 200) errors["name"] = ["Keep the name to 200 characters."];
        if (shortCode is { } sc && sc.Trim().Length > 40) errors["shortCode"] = ["Keep the short code to 40 characters."];
        if (string.IsNullOrWhiteSpace(line1)) errors["addressLine1"] = ["Enter the street address."];
        if (string.IsNullOrWhiteSpace(city)) errors["city"] = ["Enter the city."];
        if (country is null || country.Length != 2 || !country.All(char.IsAsciiLetterUpper)) errors["country"] = ["Use the two-letter country code, for example US."];
        if (string.IsNullOrWhiteSpace(zone)) errors["timeZone"] = ["Choose the site time zone."];
        else if (!SiteDateMath.IsKnownZone(zone) || !await TimeZones.IsValidAsync(db, zone, ct)) errors["timeZone"] = ["Choose a time zone from the list (for example America/Chicago)."]; // G4-A6: the server date class must resolve it
        if ((lat is null) != (lon is null)) errors["coordinates"] = ["Give both latitude and longitude, or neither."];
        else if (lat is < -90 or > 90 || lon is < -180 or > 180) errors["coordinates"] = ["Latitude is -90 to 90 and longitude -180 to 180."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var normalized = name!.Trim().ToLowerInvariant();
        if (await db.Set<LocationNode>().AnyAsync(n => n.IsRoot && n.NameNormalized == normalized && n.Id != self, ct))
        {
            throw new ValidationException("name", "A site with this name already exists.");
        }
    }

    private static SiteDetail Detail(Site s, LocationNode n) => new(s.Id, n.Name, n.ShortCode, s.AddressLine1, s.AddressLine2, s.City, s.Region, s.PostalCode, s.Country,
        s.Latitude, s.Longitude, s.TimeZone, s.ContactName, s.ContactDetails, n.Status, s.RowVersion, s.UpdatedAt);

    /// <summary>Only the fields that changed, old or new side.</summary>
    private static Dictionary<string, object?> Changed(SiteDetail a, SiteDetail b, bool old)
    {
        var d = new Dictionary<string, object?>();
        void C(string k, object? x, object? y)
        {
            if (!Equals(x, y)) d[k] = old ? x : y;
        }

        C("name", a.Name, b.Name);
        C("short_code", a.ShortCode, b.ShortCode);
        C("address_line1", a.AddressLine1, b.AddressLine1);
        C("address_line2", a.AddressLine2, b.AddressLine2);
        C("city", a.City, b.City);
        C("region", a.Region, b.Region);
        C("postal_code", a.PostalCode, b.PostalCode);
        C("country", a.Country, b.Country);
        C("latitude", a.Latitude, b.Latitude);
        C("longitude", a.Longitude, b.Longitude);
        C("time_zone", a.TimeZone, b.TimeZone);
        C("contact_name", a.ContactName, b.ContactName);
        C("contact_details", a.ContactDetails, b.ContactDetails);
        return d;
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
