using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Inventory;

public sealed record ReorderToggleBody(bool ReorderOff);

/// <summary>
/// Run 5 R4 additions to the part master: the lean writes of the parts import (INV-33, K233; the same validation, freeze rules and audit
/// events as the screen paths, without building the screen view per row) and the Reorder off toggle (K238, INV-20).
/// </summary>
public sealed partial class PartService
{
    /// <summary>The active part with this number (ignoring case and inner spaces), else null; <paramref name="retired"/> tells whether only a retired one exists.</summary>
    internal async Task<(Part? Active, bool Retired)> ByNumberAsync(string number, CancellationToken ct)
    {
        var key = NormalizeNumber(number).ToLowerInvariant();
        var rows = await db.Set<Part>().Where(p => p.PartNumberKey == key).ToListAsync(ct);
        var active = rows.FirstOrDefault(p => p.Status == PartStates.Active);
        return (active, active is null && rows.Count > 0);
    }

    /// <summary>A part category of the inventory "category" list by code or label (ignoring case).</summary>
    internal async Task<Guid?> CategoryAsync(string text, CancellationToken ct)
    {
        var t = text.Trim().ToLowerInvariant();
        var hits = await (from v in db.Set<ConfigListValue>()
                          join l in db.Set<ConfigList>() on v.ListId equals l.Id
                          where l.OwningArea == Areas.Inventory && l.Kind == "category" && (v.Code.ToLower() == t || v.Label.ToLower() == t)
                          select new { v.Id, v.Code }).ToListAsync(ct);
        return hits.FirstOrDefault(h => string.Equals(h.Code, text.Trim(), StringComparison.OrdinalIgnoreCase))?.Id ?? (hits.Count == 1 ? hits[0].Id : null);
    }

    /// <summary>PT1 by the import: the same validation as the screen; created_actor_kind import; audited inventory.part.created.</summary>
    internal async Task<Part> ImportCreateAsync(PartBody body, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var number = NormalizeNumber(body.PartNumber);
        await ValidateAsync(body, number, null, ct);
        var now = clock.UtcNow;
        var part = new Part
        {
            OrgId = org, Id = Ids.New(), PartNumber = number, Description = body.Description.Trim(), Manufacturer = Trim(body.Manufacturer),
            ManufacturerPartNumber = Trim(body.ManufacturerPartNumber), CategoryId = body.CategoryId, BaseUnitId = body.BaseUnitId, Hazardous = body.Hazardous,
            ShelfLifeDays = body.ShelfLifeDays, CountTier = body.CountTier, CriticalityDerived = CriticalityBands.C,
            ShortCode = await numbering.NextAsync(InventoryNumbering.PartCode, null, ct), Status = PartStates.Active, CreatedActorKind = LedgerActorKinds.Import,
            CreatedAt = now, CreatedBy = access.ActorId, UpdatedAt = now, UpdatedBy = access.ActorId,
        };
        db.Add(part);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.PartCreated, InventoryEntityTypes.Part, part.Id, null, Snapshot(part)), ct);
        return part;
    }

    /// <summary>PT2 by the import (the part number is never renamed by an import; the base unit is frozen after the first ledger row).</summary>
    internal async Task ImportEditAsync(Part part, PartBody body, CancellationToken ct)
    {
        if (part.FirstTransactionAt is not null && body.BaseUnitId != part.BaseUnitId)
            throw new CodedException(409, InventoryErrors.UnitFrozen, "The base unit cannot change after stock has moved on this part.");
        await ValidateAsync(body with { PartNumber = part.PartNumber }, part.PartNumber, part.Id, ct);
        var before = Snapshot(part);
        part.Description = body.Description.Trim();
        part.Manufacturer = Trim(body.Manufacturer);
        part.ManufacturerPartNumber = Trim(body.ManufacturerPartNumber);
        part.CategoryId = body.CategoryId;
        part.BaseUnitId = body.BaseUnitId;
        part.Hazardous = body.Hazardous;
        part.ShelfLifeDays = body.ShelfLifeDays;
        Touch(part);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.PartUpdated, InventoryEntityTypes.Part, part.Id, before, Snapshot(part)), ct);
    }

    /// <summary>
    /// The import's unit conversion: false when the part already converts the unit with the same factor; a different factor for a unit the part
    /// already converts (or used with another factor) is refused (a unit keeps one factor, spec 4.3); otherwise the conversion is added.
    /// </summary>
    internal async Task<bool> ImportConversionAsync(Part part, UnitOfMeasure unit, decimal factor, CancellationToken ct)
    {
        var live = await db.Set<PartUomConversion>().AsNoTracking().FirstOrDefaultAsync(c => c.PartId == part.Id && c.UnitId == unit.Id && c.RetiredAt == null, ct);
        if (live is not null)
        {
            if (live.FactorToBase == factor) return false;
            throw new CodedException(409, InventoryImportErrors.FactorDiffers,
                $"Part {part.PartNumber} already converts {unit.Code} with factor {live.FactorToBase.ToString(System.Globalization.CultureInfo.InvariantCulture)}; a unit keeps one factor ({InventoryImportErrors.FactorDiffers}).");
        }

        await AddConversionAsync(part.Id, new ConversionBody(unit.Id, factor, ForPurchase: true, ForIssue: true), ct);
        return true;
    }

    /// <summary>The import's supplier number: false when the part already carries it for the supplier; otherwise added (audited as the screen does).</summary>
    internal async Task<bool> ImportSupplierNumberAsync(Part part, string supplierName, string supplierPartNumber, CancellationToken ct)
    {
        var key = supplierPartNumber.Trim().ToLowerInvariant();
        var name = supplierName.Trim().ToLower();
        if (await db.Set<PartSupplierNumber>().AnyAsync(s => s.PartId == part.Id && s.RetiredAt == null && s.SupplierPartNumberKey == key && s.SupplierName != null &&
                                                             s.SupplierName.ToLower() == name, ct))
            return false;
        await AddSupplierNumberAsync(part.Id, new SupplierNumberBody(supplierName, null, supplierPartNumber, null), ct);
        return true;
    }

    /// <summary>
    /// The import's stocking levels at one storeroom (the screen's checks: inventory.edit at the site, min &lt;= max, 4 decimals, lead time 0 to
    /// 730). A value left empty keeps the stored one. False when nothing changes. Reorder stays as it is (on for a new row).
    /// </summary>
    internal async Task<bool> ImportStockingAsync(Part part, StockLocation room, decimal? min, decimal? max, int? lead, CancellationToken ct)
    {
        var row = await db.Set<PartStoreroomSetting>().AsNoTracking().FirstOrDefaultAsync(s => s.PartId == part.Id && s.StoreroomId == room.Id, ct);
        var body = new StoreroomSettingBody(min ?? row?.MinQuantity, max ?? row?.MaxQuantity, lead ?? row?.LeadTimeDays, row?.SafetyStock, row?.ReorderEnabled ?? true,
            row?.DefaultBinId);
        if (row is not null && row.MinQuantity == body.MinQuantity && row.MaxQuantity == body.MaxQuantity && row.LeadTimeDays == body.LeadTimeDays) return false;
        await SetStoreroomAsync(part.Id, room.Id, body, ct);
        return true;
    }

    /// <summary>
    /// Undo of a part the import created (AST-08 S6 rule): refused once stock moved on it or anything refers to it (bill of materials, work order
    /// or PM part lines, reservations, requisitions, orders, vendor links and prices, alternates, suitability, attachments, transfers, counts).
    /// </summary>
    internal async Task<string?> ImportUndoBlockerAsync(Guid partId, CancellationToken ct)
    {
        var p = await db.Set<Part>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == partId, ct);
        if (p is null) return null;
        if (p.Status != PartStates.Active) return $"part {p.PartNumber} is already retired.";
        if (p.FirstTransactionAt is not null || await db.Set<StockTransaction>().AnyAsync(t => t.PartId == partId, ct)) return $"stock has moved on part {p.PartNumber}.";
        var referenced =
            await db.Set<AssetBomLine>().AnyAsync(l => l.PartId == partId, ct) ||
            await db.Set<WorkOrderPartLine>().AnyAsync(l => l.PartId == partId, ct) ||
            await db.Set<PmPartLine>().AnyAsync(l => l.PartId == partId, ct) ||
            await db.Set<StockReservation>().AnyAsync(r => r.PartId == partId, ct) ||
            await db.Set<RequisitionLine>().AnyAsync(l => l.PartId == partId, ct) ||
            await db.Set<PurchaseOrderLine>().AnyAsync(l => l.PartId == partId, ct) ||
            await db.Set<PartVendor>().AnyAsync(l => l.PartId == partId, ct) ||
            await db.Set<PartPrice>().AnyAsync(l => l.PartId == partId, ct) ||
            await db.Set<PartAlternate>().AnyAsync(a => a.PartId == partId || a.AlternatePartId == partId, ct) ||
            await db.Set<PartClassSuitability>().AnyAsync(s => s.PartId == partId, ct) ||
            await db.Set<PartAttachment>().AnyAsync(a => a.PartId == partId, ct) ||
            await db.Set<StockTransferLine>().AnyAsync(l => l.PartId == partId, ct) ||
            await db.Set<CountLine>().AnyAsync(l => l.PartId == partId, ct);
        return referenced ? $"part {p.PartNumber} is used since the import (a list, order, link or record refers to it)." : null;
    }

    /// <summary>Undo of an imported part: retired with the undo reason (never deleted, standing ruling 2 spirit; PT4 audit).</summary>
    internal async Task ImportUndoAsync(Guid partId, string reason, CancellationToken ct)
    {
        var text = reason.Length > 500 ? reason[..500] : reason;
        await TransitionAsync(partId, new PartTransitionRequest(PartStates.Retire, text.Length < 3 ? "Import undone" : text), ct);
    }

    /// <summary>
    /// K238 (INV-20 "Reorder off"): turns automatic reorder of the part at one storeroom off or on (inventory.edit at the storeroom's site; 404
    /// outside the caller's sites). A storeroom without a stocking row gets one. Audited inventory.part.updated on the stocking row.
    /// </summary>
    public async Task<PartView> SetReorderOffAsync(Guid partId, Guid storeroomId, ReorderToggleBody body, CancellationToken ct)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var part = await db.Set<Part>().FirstOrDefaultAsync(x => x.Id == partId, ct) ?? throw new NotFoundException("Part");
        var room = await db.Set<StockLocation>().FirstOrDefaultAsync(l => l.Id == storeroomId && l.Kind == LocationStates.Storeroom, ct) ?? throw new NotFoundException("Storeroom");
        await access.EnsureAsync(Actions.Edit, room.SiteId, "Storeroom", "You cannot change reordering at this site.", ct);
        var row = await db.Set<PartStoreroomSetting>().FirstOrDefaultAsync(s => s.PartId == partId && s.StoreroomId == storeroomId, ct);
        var enabled = !body.ReorderOff;
        if (row is not null && row.ReorderEnabled == enabled) return await ViewAsync(part, ct);
        var now = clock.UtcNow;
        bool? before = row?.ReorderEnabled;
        if (row is null)
        {
            row = new PartStoreroomSetting { OrgId = org, Id = Ids.New(), PartId = partId, StoreroomId = storeroomId, CreatedAt = now, CreatedBy = access.ActorId };
            db.Add(row);
        }

        row.ReorderEnabled = enabled;
        row.UpdatedAt = now;
        row.UpdatedBy = access.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(InventoryEvents.PartUpdated, InventoryEntityTypes.StoreroomSetting, row.Id, new { reorderEnabled = before },
            new { partId, storeroom = room.Code, reorderEnabled = enabled, reorderOff = body.ReorderOff }, null, room.SiteId), ct);
        return await ViewAsync(part, ct);
    }
}
