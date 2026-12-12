using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>
/// The append-only price history of a part at a vendor (INV-22, D14; spec 4.1, 7.6): one app.part_price row per manual entry or
/// accepted receipt line (source receipt names it), audited purchasing.price.recorded in the caller's unit of work. The current price
/// is the newest by effective date, then by recorded time. A row is never updated.
/// </summary>
public sealed class PriceHistory(AppDbContext db, IAuditWriter audit, PurchasingAccess access, IClock clock)
{
    public async Task<PartPrice> AppendAsync(Guid partId, Guid vendorId, decimal unitPriceUsd, Guid? purchaseUnitId, DateOnly effectiveOn, string source, Guid? receiptLineId,
        CancellationToken ct)
    {
        if (unitPriceUsd < 0) throw new ValidationException("unitPriceUsd", "A price cannot be negative.");
        var now = clock.UtcNow;
        var row = new PartPrice
        {
            OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = Ids.New(), PartId = partId, VendorId = vendorId,
            UnitPriceUsd = PurchasingMath.UnitPrice(unitPriceUsd), PurchaseUnitId = purchaseUnitId, EffectiveOn = effectiveOn, Source = source,
            ReceiptLineId = receiptLineId, RecordedBy = access.ActorId, RecordedAt = now, CreatedAt = now, CreatedBy = access.ActorId,
        };
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PurchasingEvents.PriceRecorded, PurchasingEntityTypes.PartPrice, row.Id, null,
            new { partId, vendorId, unitPriceUsd = row.UnitPriceUsd, purchaseUnitId, effectiveOn, source, receiptLineId }), ct);
        return row;
    }

    /// <summary>The current price per (part, vendor) pair asked for.</summary>
    public async Task<Dictionary<(Guid PartId, Guid VendorId), PartPrice>> CurrentAsync(IReadOnlyCollection<Guid> partIds, IReadOnlyCollection<Guid>? vendorIds, CancellationToken ct)
    {
        var q = db.Set<PartPrice>().AsNoTracking().Where(p => partIds.Contains(p.PartId));
        if (vendorIds is not null) q = q.Where(p => vendorIds.Contains(p.VendorId));
        var rows = await q.ToListAsync(ct);
        return rows.GroupBy(p => (p.PartId, p.VendorId))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.EffectiveOn).ThenByDescending(p => p.RecordedAt).ThenByDescending(p => p.Id).First());
    }
}
