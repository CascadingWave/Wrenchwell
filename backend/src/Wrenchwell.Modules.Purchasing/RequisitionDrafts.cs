using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Purchasing.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Purchasing;

/// <summary>
/// Reorder drafts (INV-20, D15, F-06; IRequisitionDrafts): ONE open auto draft requisition per (site, preferred vendor), the null vendor
/// counting as one value (ux_requisition_reorder_draft), serialized by a transaction advisory lock on (org, site, vendor). A line per
/// (part, storeroom) suggested by reorder, in the preferred vendor's purchase unit (base quantity / factor, rounded UP to a whole
/// purchase unit when the unit is not the base unit), with the evidence shown to the requester and approver. A later suggestion GROWS a
/// line to it and never shrinks it (a person may have edited it). The draft is never submitted, approved or ordered here: a person
/// submits it and becomes its requester. The Worker writes as the system actor (requester = system, drafted_by_actor_kind system).
/// </summary>
public sealed class RequisitionDrafts(AppDbContext db, PurchasingAccess access, IAuditWriter audit, INumberingService numbering, IPreferredVendor preferred,
    PriceHistory prices) : IRequisitionDrafts
{
    public async Task<(Guid RequisitionId, string Number, bool Created)> UpsertReorderDraftAsync(Guid siteId, Guid? vendorId, IReadOnlyList<ReorderDraftLine> lines, bool system,
        CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        if (!system) await access.EnsureAsync(Actions.Create, siteId, "Site", "You cannot raise requisitions at this site.", ct);
        if (lines.Count == 0) throw new CodedException(422, InventoryErrors.NothingSelected, "Select at least one part to reorder.");
        var lockKey = $"purchasing.reorder:{org}:{siteId}:{vendorId?.ToString() ?? "none"}";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
        var r = await db.Set<Requisition>().SingleOrDefaultAsync(x => x.Source == RequisitionStates.SourceReorderDraft && x.State == RequisitionStates.Draft
                                                                       && x.SiteId == siteId && x.VendorId == vendorId, ct);
        var created = r is null;
        if (r is null)
        {
            r = new Requisition
            {
                OrgId = org, Id = Ids.New(), Number = await numbering.NextAsync(InventoryNumbering.Requisition, null, ct), Kind = RequisitionStates.KindStandard,
                Source = RequisitionStates.SourceReorderDraft, State = RequisitionStates.Draft, RequesterUserId = system ? SystemActor.Id : access.ActorId,
                DraftedByActorKind = system ? "system" : "human", SiteId = siteId, VendorId = vendorId,
            };
            db.Add(r);
            await db.SaveChangesAsync(ct);
        }

        await UpsertLinesAsync(r, vendorId, lines, ct);
        r.TotalUsd = await db.Set<RequisitionLine>().Where(l => l.RequisitionId == r.Id && l.RemovedAt == null).SumAsync(l => (decimal?)l.LineTotalUsd, ct) ?? 0m;
        await db.SaveChangesAsync(ct);
        if (created)
            await audit.WriteAsync(new AuditEntry(PurchasingEvents.RequisitionCreated, PurchasingEntityTypes.Requisition, r.Id, null,
                new { number = r.Number, kind = r.Kind, source = r.Source, siteId, vendorId, actorKind = r.DraftedByActorKind, lines = lines.Count, copiedFrom = (Guid?)null },
                null, siteId), ct);
        return (r.Id, r.Number, created);
    }

    private async Task UpsertLinesAsync(Requisition r, Guid? vendorId, IReadOnlyList<ReorderDraftLine> lines, CancellationToken ct)
    {
        var partIds = lines.Select(l => l.PartId).Distinct().ToList();
        var parts = await db.Set<Part>().AsNoTracking().Where(p => partIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var roomIds = lines.Select(l => l.StoreroomId).Distinct().ToList();
        var rooms = await db.Set<StockLocation>().AsNoTracking().Where(s => roomIds.Contains(s.Id) && s.Kind == Run5InventoryValues.LocationStoreroom).ToDictionaryAsync(s => s.Id, ct);
        var pref = await preferred.ForPartsAsync(partIds, ct);
        var current = vendorId is { } vid ? await prices.CurrentAsync(partIds, [vid], ct) : [];
        var existing = await db.Set<RequisitionLine>().Where(l => l.RequisitionId == r.Id).ToListAsync(ct);
        var nextNo = existing.Count == 0 ? 0 : existing.Max(l => l.LineNo);
        foreach (var d in lines)
        {
            if (!parts.TryGetValue(d.PartId, out var part) || part.Status != Run5InventoryValues.PartActive) continue; // a retired part is never suggested
            if (!rooms.TryGetValue(d.StoreroomId, out var room) || room.SiteId != r.SiteId || d.BaseQuantity <= 0) continue;
            var p = pref.GetValueOrDefault(part.Id);
            var usesVendorUnit = p is not null && p.VendorId == vendorId && p.PurchaseUnitId is not null;
            var factor = usesVendorUnit ? p!.Factor : 1m;
            var qty = usesVendorUnit ? Math.Ceiling(d.BaseQuantity / factor) : d.BaseQuantity;
            var evidence = PurchasingText.ToJson(d.Evidence);
            var line = existing.FirstOrDefault(l => l.RemovedAt == null && l.SuggestedByReorder && l.PartId == part.Id && l.StoreroomId == room.Id);
            if (line is not null)
            {
                if (line.ConversionFactor == factor && qty > line.Quantity) line.Quantity = qty; // grow, never shrink (same unit only)
                line.ReorderEvidence = evidence;
            }
            else
            {
                line = new RequisitionLine
                {
                    OrgId = r.OrgId, Id = Ids.New(), RequisitionId = r.Id, LineNo = ++nextNo, PartId = part.Id, Description = part.Description, Quantity = qty,
                    PurchaseUnitId = usesVendorUnit ? p!.PurchaseUnitId : null, ConversionFactor = factor, CategoryId = part.CategoryId, StoreroomId = room.Id,
                    SuggestedByReorder = true, ReorderEvidence = evidence,
                };
                var price = current.GetValueOrDefault((part.Id, vendorId ?? Guid.Empty));
                if (price is not null && price.PurchaseUnitId == line.PurchaseUnitId) line.EstimatedUnitPriceUsd = price.UnitPriceUsd;
                db.Add(line);
                existing.Add(line);
            }

            line.LineTotalUsd = line.EstimatedUnitPriceUsd is { } up ? PurchasingMath.Cents(line.Quantity * up) : null;
        }

        await db.SaveChangesAsync(ct);
    }
}
