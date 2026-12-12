using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

public sealed record LocationBody(string Kind, Guid? SiteId, Guid? ParentId, string Code, string? Name, string? Description, int? RowVersion);

public sealed record CloseRequest(string? Reason);

public sealed record BinContentRow(Guid PartId, string PartNumber, string Description, string Status, bool Hazardous, decimal OnHand);

public sealed record InventoryListValue(Guid Id, string Code, string Label, bool System);

public sealed record InventoryLists(IReadOnlyList<InventoryListValue> Reasons, IReadOnlyList<InventoryListValue> Categories);

public sealed record LocationView(Guid Id, string Kind, Guid SiteId, Guid? ParentId, string Code, string? Name, string? Description, bool IsDefault, string? ShortCode,
    string Status, string? ClosedReason, int BinCount, decimal OnHandUnits, int RowVersion);

/// <summary>
/// Storerooms and bins (INV-09; spec 6, SL1-SL3; Addendum D4, A6). Own table, not location nodes: a storeroom belongs to a site, a bin to
/// a storeroom. Site-scoped: create needs inventory.create at the site, edit and close inventory.edit; outside the caller's sites 404.
/// A new storeroom gets bin MAIN (rule inventory.stock default_bin_code). Closing is terminal and refused while stock or an open
/// reservation remains; a closed location is never reopened.
/// </summary>
public sealed class LocationService(AppDbContext db, InventoryAccess access, IAuditWriter audit, INumberingService numbering, RuleLookup rules, IClock clock)
{
    public async Task<IReadOnlyList<LocationView>> ListAsync(Guid? siteId, string? kind, string? status, Guid? parentId, CancellationToken ct)
    {
        var sites = await access.SitesAsync(Areas.Inventory, Actions.View, ct);
        var q = db.Set<StockLocation>().AsQueryable();
        if (sites is not null) q = q.Where(l => sites.Contains(l.SiteId));
        if (siteId is { } s) q = q.Where(l => l.SiteId == s);
        if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(l => l.Kind == kind);
        if (parentId is { } p) q = q.Where(l => l.ParentId == p);
        q = (status ?? LocationStates.Active) switch { "all" => q, var st => q.Where(l => l.Status == st) };
        var rows = await q.OrderBy(l => l.Kind).ThenBy(l => l.CodeKey).Take(2000).ToListAsync(ct);
        return await ViewsAsync(rows, ct);
    }

    public async Task<LocationView> GetAsync(Guid id, CancellationToken ct)
    {
        var l = await db.Set<StockLocation>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Storeroom or bin");
        await access.EnsureVisibleAsync(l.SiteId, "Storeroom or bin", ct);
        return (await ViewsAsync([l], ct))[0];
    }

    /// <summary>The parts held in a bin (or every bin of a storeroom) with their on-hand quantity; 404 outside the caller's sites.</summary>
    public async Task<IReadOnlyList<BinContentRow>> ContentsAsync(Guid id, CancellationToken ct)
    {
        var l = await db.Set<StockLocation>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Storeroom or bin");
        await access.EnsureVisibleAsync(l.SiteId, "Storeroom or bin", ct);
        var bins = l.Kind == LocationStates.Bin ? [l.Id] : await db.Set<StockLocation>().Where(x => x.ParentId == l.Id).Select(x => x.Id).ToListAsync(ct);
        return await (from b in db.Set<StockBalance>().Where(b => bins.Contains(b.BinId) && b.OnHand != 0)
                      join p in db.Set<Part>() on b.PartId equals p.Id
                      group b by new { p.Id, p.PartNumber, p.Description, p.Status, p.Hazardous } into g
                      orderby g.Key.PartNumber
                      select new BinContentRow(g.Key.Id, g.Key.PartNumber, g.Key.Description, g.Key.Status, g.Key.Hazardous, g.Sum(x => x.OnHand))).ToListAsync(ct);
    }

    /// <summary>The inventory lists a stock screen needs (reasons, part categories), readable with inventory.view (no configuration.view needed).</summary>
    public async Task<InventoryLists> ListsAsync(CancellationToken ct)
    {
        var rows = await (from v in db.Set<ConfigListValue>()
                          join cl in db.Set<ConfigList>() on v.ListId equals cl.Id
                          where cl.OwningArea == Areas.Inventory && v.Active && (cl.Kind == "reason" || cl.Kind == "category")
                          orderby v.SortOrder, v.Label
                          select new { cl.Kind, Value = new InventoryListValue(v.Id, v.Code, v.Label, v.SystemDefined) }).ToListAsync(ct);
        return new InventoryLists(rows.Where(r => r.Kind == "reason").Select(r => r.Value).ToList(), rows.Where(r => r.Kind == "category").Select(r => r.Value).ToList());
    }

    public async Task<LocationView> CreateAsync(LocationBody body, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        Guid siteId;
        StockLocation? parent = null;
        if (body.Kind == LocationStates.Storeroom)
        {
            siteId = body.SiteId ?? throw new ValidationException("siteId", "Choose the site of the storeroom.");
            await access.EnsureVisibleAsync(siteId, "Site", ct);
            if (!await db.Set<Site>().AnyAsync(s => s.Id == siteId, ct)) throw new NotFoundException("Site");
        }
        else if (body.Kind == LocationStates.Bin)
        {
            parent = await db.Set<StockLocation>().SingleOrDefaultAsync(l => l.Id == body.ParentId && l.Kind == LocationStates.Storeroom, ct) ?? throw new NotFoundException("Storeroom");
            siteId = parent.SiteId;
            await access.EnsureVisibleAsync(siteId, "Storeroom", ct);
            if (parent.Status != LocationStates.Active) throw new CodedException(409, InventoryErrors.LocationClosed, $"Storeroom {parent.Code} is closed.");
        }
        else throw new ValidationException("kind", "Choose storeroom or bin.");

        await access.EnsureAsync(Actions.Create, siteId, "Site", "You cannot create storerooms or bins at this site.", ct);
        var code = Validate(body);
        await EnsureCodeFreeAsync(body.Kind, siteId, parent?.Id, code, null, ct);
        var row = await AddAsync(org, body.Kind, siteId, parent?.Id, code, Trim(body.Name), Trim(body.Description), ct);
        if (body.Kind == LocationStates.Storeroom)
        {
            if (!await db.Set<StockLocation>().AnyAsync(l => l.Kind == LocationStates.Storeroom && l.SiteId == siteId && l.IsDefault && l.Status == LocationStates.Active && l.Id != row.Id, ct))
            {
                row.IsDefault = true;
                await db.SaveChangesAsync(ct);
            }

            var binCode = await DefaultBinCodeAsync(ct);
            await AddAsync(org, LocationStates.Bin, siteId, row.Id, binCode, "Main shelf", null, ct);
        }

        return await GetAsync(row.Id, ct);
    }

    public async Task<LocationView> EditAsync(Guid id, LocationBody body, CancellationToken ct)
    {
        var row = await db.Set<StockLocation>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Storeroom or bin");
        await access.EnsureAsync(Actions.Edit, row.SiteId, "Storeroom or bin", "You cannot edit storerooms or bins at this site.", ct);
        if (row.Status != LocationStates.Active) throw new CodedException(409, InventoryErrors.LocationClosed, "A closed location cannot be edited.");
        if (body.RowVersion is { } rv && rv != row.RowVersion) throw new ConcurrencyException();
        var code = Validate(body with { Kind = row.Kind });
        await EnsureCodeFreeAsync(row.Kind, row.SiteId, row.ParentId, code, row.Id, ct);
        var before = new { row.Code, row.Name, row.Description };
        row.Code = code;
        row.Name = Trim(body.Name) ?? (row.Kind == LocationStates.Bin ? null : row.Name);
        row.Description = Trim(body.Description);
        row.UpdatedAt = clock.UtcNow;
        row.UpdatedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.LocationUpdated, InventoryEntityTypes.Location, row.Id, before, new { row.Code, row.Name, row.Description }, null, row.SiteId), ct);
        return await GetAsync(row.Id, ct);
    }

    public async Task<LocationView> MakeDefaultAsync(Guid id, CancellationToken ct)
    {
        var row = await db.Set<StockLocation>().SingleOrDefaultAsync(x => x.Id == id && x.Kind == LocationStates.Storeroom, ct) ?? throw new NotFoundException("Storeroom");
        await access.EnsureAsync(Actions.Edit, row.SiteId, "Storeroom", "You cannot change the default storeroom at this site.", ct);
        if (row.Status != LocationStates.Active) throw new CodedException(409, InventoryErrors.LocationClosed, "A closed storeroom cannot be the default.");
        var others = await db.Set<StockLocation>().Where(l => l.Kind == LocationStates.Storeroom && l.SiteId == row.SiteId && l.IsDefault && l.Id != row.Id).ToListAsync(ct);
        foreach (var o in others) o.IsDefault = false;
        await db.SaveChangesAsync(ct);
        row.IsDefault = true;
        row.UpdatedAt = clock.UtcNow;
        row.UpdatedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.LocationUpdated, InventoryEntityTypes.Location, row.Id, new { isDefault = false }, new { isDefault = true }, null, row.SiteId), ct);
        return await GetAsync(row.Id, ct);
    }

    public async Task<LocationView> CloseAsync(Guid id, CloseRequest req, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var row = await db.Set<StockLocation>().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Storeroom or bin");
        await access.EnsureAsync(Actions.Edit, row.SiteId, "Storeroom or bin", "You cannot close storerooms or bins at this site.", ct);
        var reason = req.Reason?.Trim();
        if (reason is null || reason.Length is < 3 or > 500) throw new ValidationException("reason", "Give a reason of 3 to 500 characters.");
        if (row.Status != LocationStates.Active) throw new CodedException(409, InventoryErrors.LocationClosed, "This location is already closed.");
        var storeroomId = row.Kind == LocationStates.Storeroom ? row.Id : row.ParentId!.Value;
        // spec 6 SL3: the close takes the storeroom lock so no movement lands while it is checked
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"inventory:close:" + org + ":" + storeroomId}, 0))", ct);
        // Gate 4 CSE-R5-21: the location row FOR UPDATE before the emptiness check. A movement reads its bin FOR SHARE in the ledger trigger
        // (M067), so a movement in flight is waited for (and then counted) and a movement after this point sees the closed bin and is refused
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM app.stock_location WHERE org_id = {org} AND id = {row.Id} FOR UPDATE", ct);
        if (row.Kind == LocationStates.Bin)
        {
            var stock = await (from b in db.Set<StockBalance>().Where(b => b.BinId == row.Id && b.OnHand != 0)
                               join p in db.Set<Part>() on b.PartId equals p.Id
                               select new { p.Id, p.PartNumber, b.OnHand }).ToListAsync(ct);
            if (stock.Count > 0)
                throw new CodedException(409, InventoryErrors.LocationNotEmpty, "Move or adjust the stock first: this bin still holds parts.",
                    new Dictionary<string, object?> { ["parts"] = stock.Select(s => new { partId = s.Id, partNumber = s.PartNumber, onHand = s.OnHand }).ToList() });
        }
        else
        {
            if (await db.Set<StockLocation>().AnyAsync(l => l.ParentId == row.Id && l.Status == LocationStates.Active, ct))
                throw new CodedException(409, InventoryErrors.StoreroomHasOpenBins, "Close every bin of the storeroom first.");
            if (await db.Set<StockReservation>().AnyAsync(r => r.StoreroomId == row.Id && (r.State == "active" || r.State == "flagged_aged"), ct))
                throw new CodedException(409, InventoryErrors.HasOpenReservations, "Release the reservations held in this storeroom first.");
        }

        row.Status = LocationStates.Closed;
        row.IsDefault = false;
        row.ClosedAt = clock.UtcNow;
        row.ClosedBy = access.ActorId;
        row.ClosedReason = reason;
        row.UpdatedAt = clock.UtcNow;
        row.UpdatedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.LocationClosed, InventoryEntityTypes.Location, row.Id, new { status = LocationStates.Active },
            new { status = LocationStates.Closed, row.Kind, row.Code }, reason, row.SiteId), ct);
        return await GetAsync(row.Id, ct);
    }

    private async Task<StockLocation> AddAsync(Guid org, string kind, Guid siteId, Guid? parentId, string code, string? name, string? description, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var row = new StockLocation
        {
            OrgId = org, Id = Ids.New(), Kind = kind, SiteId = siteId, ParentId = parentId, Code = code, Name = name, Description = description,
            ShortCode = kind == LocationStates.Bin ? await numbering.NextAsync(InventoryNumbering.BinCode, null, ct) : null, Status = LocationStates.Active,
            CreatedAt = now, CreatedBy = access.ActorId, UpdatedAt = now, UpdatedBy = access.ActorId,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.LocationCreated, InventoryEntityTypes.Location, row.Id, null,
            new { row.Kind, row.Code, row.Name, row.SiteId, row.ParentId, row.ShortCode }, null, siteId), ct);
        return row;
    }

    private async Task<string> DefaultBinCodeAsync(CancellationToken ct)
    {
        var v = await rules.TryGetAsync(InventoryRules.StockSet, InventoryRules.DefaultBinCode, null, ct);
        if (v?.Text is { Length: > 0 } t) return t;
        if (v?.Json is { Length: > 0 } j) return System.Text.Json.JsonSerializer.Deserialize<string>(j) ?? "MAIN";
        throw new InvalidOperationException("Rule inventory.stock/default_bin_code has no value (system seed missing?).");
    }

    private async Task EnsureCodeFreeAsync(string kind, Guid siteId, Guid? parentId, string code, Guid? self, CancellationToken ct)
    {
        var key = code.ToLowerInvariant();
        var taken = kind == LocationStates.Storeroom
            ? await db.Set<StockLocation>().AnyAsync(l => l.Kind == kind && l.SiteId == siteId && l.Status == LocationStates.Active && l.CodeKey == key && l.Id != self, ct)
            : await db.Set<StockLocation>().AnyAsync(l => l.Kind == kind && l.ParentId == parentId && l.Status == LocationStates.Active && l.CodeKey == key && l.Id != self, ct);
        if (taken) throw new CodedException(422, InventoryErrors.CodeTaken, $"The code {code} is already used here.");
    }

    private static string Validate(LocationBody body)
    {
        var code = (body.Code ?? string.Empty).Trim();
        var errors = new Dictionary<string, string[]>();
        if (code.Length is < 1 or > 24 || code.Any(char.IsWhiteSpace) || code.Any(char.IsControl)) errors["code"] = ["Enter a code of 1 to 24 characters without spaces."];
        if (body.Kind == LocationStates.Storeroom && (string.IsNullOrWhiteSpace(body.Name) || body.Name.Trim().Length > 120)) errors["name"] = ["Enter a storeroom name of 1 to 120 characters."];
        if (body.Kind == LocationStates.Bin && body.Name is { Length: > 120 }) errors["name"] = ["The bin name is at most 120 characters."];
        if (body.Description is { Length: > 500 }) errors["description"] = ["The description is at most 500 characters."];
        if (errors.Count > 0) throw new ValidationException(errors);
        return code;
    }

    private async Task<List<LocationView>> ViewsAsync(List<StockLocation> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Id).ToList();
        var bins = await db.Set<StockLocation>().Where(l => l.ParentId != null && ids.Contains(l.ParentId!.Value) && l.Status == LocationStates.Active)
            .GroupBy(l => l.ParentId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var binIds = await db.Set<StockLocation>().Where(l => ids.Contains(l.Id) || (l.ParentId != null && ids.Contains(l.ParentId!.Value))).Select(l => new { l.Id, l.ParentId }).ToListAsync(ct);
        var all = binIds.Select(b => b.Id).ToList();
        var stock = await db.Set<StockBalance>().Where(b => all.Contains(b.BinId)).GroupBy(b => b.BinId).Select(g => new { g.Key, Sum = g.Sum(b => b.OnHand) })
            .ToDictionaryAsync(x => x.Key, x => x.Sum, ct);
        return rows.Select(r =>
        {
            var onHand = r.Kind == LocationStates.Bin ? stock.GetValueOrDefault(r.Id)
                : binIds.Where(b => b.ParentId == r.Id).Sum(b => stock.GetValueOrDefault(b.Id));
            return new LocationView(r.Id, r.Kind, r.SiteId, r.ParentId, r.Code, r.Name, r.Description, r.IsDefault, r.ShortCode, r.Status, r.ClosedReason,
                bins.GetValueOrDefault(r.Id), onHand, r.RowVersion);
        }).ToList();
    }

    private static string? Trim(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
