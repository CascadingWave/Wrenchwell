using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>
/// The purchasing side of availability and reorder (r3_design.md section 2; Inventory spec 7.2, 13): on order per part and storeroom
/// (open quantity of live lines of Approved, Sent and Partially received orders, in BASE units through the frozen factor), the open
/// requisition quantity (Draft, Submitted, Changed, and Approved lines not yet on a live order) and the preferred active vendor of a
/// part. Not site filtered: the caller limits the storerooms it shows. Read-only.
/// </summary>
public sealed class OnOrderSource(AppDbContext db) : IOnOrderSource, IOpenRequisitionLines, IPreferredVendor
{
    public async Task<IReadOnlyDictionary<(Guid PartId, Guid StoreroomId), decimal>> OnOrderAsync(IReadOnlyCollection<Guid> partIds, CancellationToken ct = default)
    {
        if (partIds.Count == 0) return new Dictionary<(Guid, Guid), decimal>();
        var rows = await (from l in db.Set<PurchaseOrderLine>().AsNoTracking()
                          join o in db.Set<PurchaseOrder>() on l.PurchaseOrderId equals o.Id
                          where l.PartId != null && partIds.Contains(l.PartId.Value) && !l.Cancelled && PurchaseOrderStates.OnOrder.Contains(o.State)
                          select new { PartId = l.PartId!.Value, Room = l.StoreroomId ?? o.ShipToStoreroomId, Open = l.QuantityOrdered - l.ReceivedQty - l.ShortClosedQty, l.ConversionFactor })
            .ToListAsync(ct);
        return rows.Where(r => r.Open > 0).GroupBy(r => (r.PartId, r.Room)).ToDictionary(g => g.Key, g => g.Sum(r => r.Open * r.ConversionFactor));
    }

    /// <summary>
    /// Run 5 R4 (K237, INV-16): the earliest expected date per part and storeroom among the open on-order lines (the line's expected date,
    /// else the order's); a part with nothing open on order, or no date on any open line, has no entry.
    /// </summary>
    public async Task<IReadOnlyDictionary<(Guid PartId, Guid StoreroomId), DateOnly>> ExpectedAsync(IReadOnlyCollection<Guid> partIds, CancellationToken ct = default)
    {
        if (partIds.Count == 0) return new Dictionary<(Guid, Guid), DateOnly>();
        var rows = await (from l in db.Set<PurchaseOrderLine>().AsNoTracking()
                          join o in db.Set<PurchaseOrder>() on l.PurchaseOrderId equals o.Id
                          where l.PartId != null && partIds.Contains(l.PartId.Value) && !l.Cancelled && PurchaseOrderStates.OnOrder.Contains(o.State)
                          select new { PartId = l.PartId!.Value, Room = l.StoreroomId ?? o.ShipToStoreroomId, Open = l.QuantityOrdered - l.ReceivedQty - l.ShortClosedQty,
                                       Expected = l.ExpectedDate ?? o.ExpectedDate })
            .ToListAsync(ct);
        return rows.Where(r => r.Open > 0 && r.Expected is not null).GroupBy(r => (r.PartId, r.Room)).ToDictionary(g => g.Key, g => g.Min(r => r.Expected!.Value));
    }

    public async Task<IReadOnlyDictionary<(Guid PartId, Guid StoreroomId), decimal>> OpenAsync(IReadOnlyCollection<Guid> partIds, CancellationToken ct = default)
    {
        if (partIds.Count == 0) return new Dictionary<(Guid, Guid), decimal>();
        var lines = await (from l in db.Set<RequisitionLine>().AsNoTracking()
                           join r in db.Set<Requisition>() on l.RequisitionId equals r.Id
                           where l.RemovedAt == null && l.PartId != null && l.StoreroomId != null && partIds.Contains(l.PartId.Value) && RequisitionStates.Open.Contains(r.State)
                           select new { l.Id, PartId = l.PartId!.Value, Room = l.StoreroomId!.Value, Base = l.Quantity * l.ConversionFactor }).ToListAsync(ct);
        var ids = lines.Select(l => l.Id).ToList();
        var ordered = await (from pl in db.Set<PurchaseOrderLine>().AsNoTracking()
                             join o in db.Set<PurchaseOrder>() on pl.PurchaseOrderId equals o.Id
                             where ids.Contains(pl.RequisitionLineId) && !pl.Cancelled && o.State != PurchaseOrderStates.Cancelled
                             select pl.RequisitionLineId).Distinct().ToListAsync(ct);
        var onOrder = ordered.ToHashSet();
        return lines.Where(l => !onOrder.Contains(l.Id)).GroupBy(l => (l.PartId, l.Room)).ToDictionary(g => g.Key, g => g.Sum(l => l.Base));
    }

    public async Task<IReadOnlyDictionary<Guid, PreferredVendorRef>> ForPartsAsync(IReadOnlyCollection<Guid> partIds, CancellationToken ct = default)
    {
        if (partIds.Count == 0) return new Dictionary<Guid, PreferredVendorRef>();
        var links = await (from l in db.Set<PartVendor>().AsNoTracking()
                           join v in db.Set<Vendor>() on l.VendorId equals v.Id
                           where partIds.Contains(l.PartId) && l.Active && l.Preferred && v.Status == VendorStates.Active
                           select new { l, VendorName = v.Name }).ToListAsync(ct);
        var unitPairs = links.Where(x => x.l.PurchaseUnitId != null).Select(x => x.l.PartId).Distinct().ToList();
        var conversions = await db.Set<PartUomConversion>().AsNoTracking().Where(c => unitPairs.Contains(c.PartId) && c.RetiredAt == null && c.ForPurchase).ToListAsync(ct);
        var result = new Dictionary<Guid, PreferredVendorRef>();
        foreach (var x in links)
        {
            // a purchase unit without a live purchase conversion falls back to the base unit (factor 1, no unit)
            var conv = x.l.PurchaseUnitId is { } u ? conversions.FirstOrDefault(c => c.PartId == x.l.PartId && c.UnitId == u) : null;
            result[x.l.PartId] = new PreferredVendorRef(x.l.VendorId, x.VendorName, x.l.LeadTimeDays, x.l.MinOrderQty, x.l.OrderMultiple, conv?.UnitId, conv?.FactorToBase ?? 1m);
        }

        return result;
    }
}
