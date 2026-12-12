using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Food;

/// <summary>
/// Run 15 R5 (FDA-05, FDA-08, FDA-09, FDA-10; spec Pack D R5 4.8; F1612): the Food report sources. Each reads under the caller's organization
/// (RLS) and the site set the report runner gives (the caller's sites where the pack is on; a site outside it lists no row), lists nothing for an
/// external account, and bounds what it reads (Truncated, never a silent drop). The rows are facts the customer recorded; nothing here decides
/// that a part or an asset is suitable for food.
/// </summary>
internal static class FoodRows
{
    public const int Max = 5000;

    public static string Iso(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    public static async Task<Dictionary<Guid, string>> NamesAsync(AppDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : await db.Set<LocationNode>().AsNoTracking().Where(n => list.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
    }

    public static async Task<Dictionary<Guid, string>> PeopleAsync(AppDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : await db.Set<AppUser>().AsNoTracking().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }

    /// <summary>The orders (id to site and number) at the sites whose live asset lines carry one of <paramref name="flags"/>, with the flagged asset.</summary>
    public static async Task<List<(Guid Order, Guid Site, string Number, Guid Asset, string Tag)>> FlaggedOrdersAsync(AppDbContext db, IReadOnlyCollection<Guid>? sites,
        IReadOnlyCollection<string> flags, CancellationToken ct)
    {
        var siteList = sites?.ToList();
        var rows = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                          join w in db.Set<WorkOrder>().AsNoTracking() on l.WorkOrderId equals w.Id
                          join a in db.Set<Asset>().AsNoTracking() on l.AssetId equals a.Id
                          join f in db.Set<AssetPackFlag>().AsNoTracking() on a.Id equals f.AssetId
                          join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                          where l.RemovedAt == null && f.ClearedAt == null && flags.Contains(d.Code) && (siteList == null || siteList.Contains(w.SiteId))
                          select new { Order = w.Id, w.SiteId, w.Number, Asset = a.Id, a.Tag }).Distinct().Take(Max + 1).ToListAsync(ct);
        return [.. rows.Select(r => (r.Order, r.SiteId, r.Number, r.Asset, r.Tag))];
    }
}

/// <summary>pack_food_unclassified (FDA-05-AC3): the live assets at a site where Food is on carrying none of the three food-contact values.</summary>
public sealed class FoodUnclassifiedRows(AppDbContext db, IActorContext actor) : IPackRowSource, IPackRowSourceTruncation
{
    public bool Truncated { get; private set; }

    public string Source => "pack_food_unclassified";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("assetNumber", "Asset", "text"), new("name", "Name", "text"), new("site", "Site", "text"), new("location", "Location", "text"), new("class", "Class", "text"),
        new("since", "Since", "date"), new("assetId", "Asset id", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.Assets, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        Truncated = false;
        if (await FoodPack.IsExternalAsync(db, actor, ct)) return [];
        var siteList = sites?.ToList();
        var classified = from f in db.Set<AssetPackFlag>().AsNoTracking()
                         join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                         where f.ClearedAt == null && FoodPack.ClassFlags.Contains(d.Code)
                         select f.AssetId;
        var assets = await (from a in db.Set<Asset>().AsNoTracking()
                            join c in db.Set<LocationClosure>().AsNoTracking() on a.LocationId equals c.DescendantId
                            join s in db.Set<Site>().AsNoTracking() on c.AncestorId equals s.Id
                            where a.Status != "retired" && !classified.Contains(a.Id) && (siteList == null || siteList.Contains(s.Id))
                            orderby a.Tag
                            select new { a.Id, a.Tag, a.Name, a.LocationId, a.AssetClassId, SiteId = s.Id, a.CreatedAt }).Take(FoodRows.Max + 1).ToListAsync(ct);
        Truncated = assets.Count > FoodRows.Max;
        if (Truncated) assets = assets[..FoodRows.Max];
        var names = await FoodRows.NamesAsync(db, assets.Select(a => a.SiteId).Concat(assets.Select(a => a.LocationId)), ct);
        var classIds = assets.Select(a => a.AssetClassId).Distinct().ToList();
        var classes = await db.Set<AssetClass>().AsNoTracking().Where(c => classIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        return [.. assets.Select(a => new JsonObject
        {
            ["assetNumber"] = a.Tag, ["name"] = a.Name, ["site"] = names.GetValueOrDefault(a.SiteId), ["location"] = names.GetValueOrDefault(a.LocationId),
            ["class"] = classes.GetValueOrDefault(a.AssetClassId), ["since"] = a.CreatedAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["assetId"] = a.Id.ToString("D"),
        })];
    }
}

/// <summary>
/// pack_food_part_warnings (FDA-09-AC5, FDA-10-AC1): the stored warnings of the Food pack's part checks (kind warning, with the reason, the user
/// and whether a notice went out), and the non-catalogue part lines on orders of a food-contact surface asset (kind not_evaluated: a free-text
/// item has no food-grade attribute, so it is listed, never judged).
/// </summary>
public sealed class FoodPartWarningRows(AppDbContext db, IActorContext actor) : IPackRowSource, IPackRowSourceTruncation
{
    public bool Truncated { get; private set; }

    public string Source => "pack_food_part_warnings";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("when", "When", "date"), new("site", "Site", "text"), new("workOrder", "Work order", "text"), new("asset", "Asset", "text"), new("part", "Part", "text"),
        new("kind", "Kind", "text"), new("message", "Message", "text"), new("reason", "Reason", "text"), new("user", "User", "text"), new("noticeSent", "Notice sent", "bool"),
    ];

    public (string Area, string Action) Permission => (Areas.Inventory, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        Truncated = false;
        if (await FoodPack.IsExternalAsync(db, actor, ct)) return [];
        var siteList = sites?.ToList();
        var warnings = await (from w in db.Set<PartCheckWarning>().AsNoTracking()
                              join c in db.Set<PartFlagCheck>().AsNoTracking() on w.CheckId equals c.Id
                              join p in db.Set<Part>().AsNoTracking() on w.PartId equals p.Id
                              where c.PackCode == FoodPack.Code && (siteList == null || siteList.Contains(w.SiteId))
                              orderby w.AcknowledgedAt descending
                              select new { w.Id, w.SiteId, w.WorkOrderId, w.TargetKind, w.TargetId, Part = p.PartNumber + " " + p.Description, w.Message, w.Reason, w.AcknowledgedBy, w.AcknowledgedAt })
            .Take(FoodRows.Max + 1).ToListAsync(ct);
        var flagged = await FoodRows.FlaggedOrdersAsync(db, sites, [FoodPack.FlagContact], ct);
        var orderIds = flagged.Select(f => f.Order).Distinct().ToList();
        var lines = orderIds.Count == 0 ? [] : await db.Set<WorkOrderPartLine>().AsNoTracking().Where(l => l.NonCatalogue && orderIds.Contains(l.WorkOrderId))
            .OrderByDescending(l => l.CreatedAt).Take(FoodRows.Max + 1).ToListAsync(ct);
        Truncated = warnings.Count > FoodRows.Max || lines.Count > FoodRows.Max || flagged.Count > FoodRows.Max;
        if (warnings.Count > FoodRows.Max) warnings = warnings[..FoodRows.Max];
        if (lines.Count > FoodRows.Max) lines = lines[..FoodRows.Max];

        var warningIds = warnings.Select(w => w.Id).ToList();
        var noticed = warningIds.Count == 0 ? new HashSet<Guid>() : (await db.Database.SqlQuery<Guid>($"""
            SELECT entity_id AS "Value" FROM audit.audit_event WHERE action = {PartCheckEvents.Noticed} AND entity_id = ANY({warningIds.ToArray()})
            """).ToListAsync(ct)).ToHashSet();
        var woIds = warnings.Where(w => w.WorkOrderId != null).Select(w => w.WorkOrderId!.Value).Concat(orderIds).Distinct().ToList();
        var numbers = woIds.Count == 0 ? [] : await db.Set<WorkOrder>().AsNoTracking().Where(w => woIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id, w => w.Number, ct);
        var assetIds = warnings.Where(w => w.TargetKind == "asset").Select(w => w.TargetId).Distinct().ToList();
        var tags = assetIds.Count == 0 ? [] : await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Tag, ct);
        var names = await FoodRows.NamesAsync(db, warnings.Select(w => w.SiteId).Concat(flagged.Select(f => f.Site)), ct);
        var people = await FoodRows.PeopleAsync(db, warnings.Select(w => w.AcknowledgedBy).Concat(lines.Select(l => l.EnteredBy)), ct);

        var rows = new List<JsonObject>();
        foreach (var w in warnings)
        {
            rows.Add(new JsonObject
            {
                ["when"] = FoodRows.Iso(w.AcknowledgedAt), ["site"] = names.GetValueOrDefault(w.SiteId), ["workOrder"] = w.WorkOrderId is { } wo ? numbers.GetValueOrDefault(wo) : null,
                ["asset"] = w.TargetKind == "asset" ? tags.GetValueOrDefault(w.TargetId) : null, ["part"] = w.Part, ["kind"] = "warning", ["message"] = w.Message,
                ["reason"] = w.Reason, ["user"] = people.GetValueOrDefault(w.AcknowledgedBy), ["noticeSent"] = noticed.Contains(w.Id),
            });
        }

        foreach (var l in lines)
        {
            var order = flagged.First(f => f.Order == l.WorkOrderId);
            rows.Add(new JsonObject
            {
                ["when"] = FoodRows.Iso(l.CreatedAt), ["site"] = names.GetValueOrDefault(order.Site), ["workOrder"] = order.Number, ["asset"] = order.Tag, ["part"] = l.Description,
                ["kind"] = "not_evaluated", ["message"] = "Not evaluated: a non-stock item has no recorded attribute", ["reason"] = null,
                ["user"] = people.GetValueOrDefault(l.EnteredBy), ["noticeSent"] = false,
            });
        }

        return rows;
    }
}

/// <summary>
/// pack_food_part_approvals (FDA-08-AC2): the alternate part substitutions made under the override (INV-02) on orders of a food-contact surface
/// or food-area asset: who approved, when and the reason. A class mismatch is never approved here (PD22: it stays a hard stop).
/// </summary>
public sealed class FoodPartApprovalRows(AppDbContext db, IActorContext actor) : IPackRowSource, IPackRowSourceTruncation
{
    public bool Truncated { get; private set; }

    public string Source => "pack_food_part_approvals";

    public IReadOnlyList<PackRowColumn> Columns { get; } =
    [
        new("when", "When", "date"), new("site", "Site", "text"), new("workOrder", "Work order", "text"), new("asset", "Asset", "text"), new("part", "Part", "text"),
        new("approvedBy", "Approved by", "text"), new("approvedById", "Approver id", "text"), new("reason", "Reason", "text"),
    ];

    public (string Area, string Action) Permission => (Areas.Inventory, Actions.View);

    public async Task<IReadOnlyList<JsonObject>> RowsAsync(IReadOnlySet<Guid>? sites, CancellationToken ct = default)
    {
        Truncated = false;
        if (await FoodPack.IsExternalAsync(db, actor, ct)) return [];
        var flagged = await FoodRows.FlaggedOrdersAsync(db, sites, FoodPack.FoodFlags, ct);
        var orderIds = flagged.Select(f => f.Order).Distinct().ToList();
        if (orderIds.Count == 0) return [];
        var lines = await db.Set<WorkOrderPartLine>().AsNoTracking().Where(l => l.SubstitutionApprovedBy != null && orderIds.Contains(l.WorkOrderId))
            .OrderByDescending(l => l.SubstitutionApprovedAt).Take(FoodRows.Max + 1).ToListAsync(ct);
        Truncated = lines.Count > FoodRows.Max || flagged.Count > FoodRows.Max;
        if (lines.Count > FoodRows.Max) lines = lines[..FoodRows.Max];
        var names = await FoodRows.NamesAsync(db, flagged.Select(f => f.Site), ct);
        var people = await FoodRows.PeopleAsync(db, lines.Select(l => l.SubstitutionApprovedBy!.Value), ct);
        return [.. lines.Select(l =>
        {
            var order = flagged.First(f => f.Order == l.WorkOrderId);
            return new JsonObject
            {
                ["when"] = l.SubstitutionApprovedAt is { } at ? FoodRows.Iso(at) : null, ["site"] = names.GetValueOrDefault(order.Site), ["workOrder"] = order.Number,
                ["asset"] = order.Tag, ["part"] = l.Description, ["approvedBy"] = people.GetValueOrDefault(l.SubstitutionApprovedBy!.Value),
                ["approvedById"] = l.SubstitutionApprovedBy!.Value.ToString("D"), ["reason"] = l.SubstitutionReason,
            };
        })];
    }
}
