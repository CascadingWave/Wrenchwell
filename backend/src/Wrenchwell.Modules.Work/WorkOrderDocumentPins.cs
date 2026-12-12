using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 9 R5 (PEN-35-AC1, AM-08-AC2, D16; contract R5Support T6): a work order pins the current approved revision of a document. The order shows
/// the pinned revision (its file, approver and effective date) and flags when a newer approved revision exists; a later revision never
/// rewrites the pin. A pin is released with a reason (the row stays: who, when, why), never deleted. The order's site decides (work_orders.view
/// to read, work_orders.edit to pin and release; the document must be readable: documents.view at its site, or anywhere for an
/// organization-wide document). Audited assets.documentpin.created and released in the request's transaction.
/// </summary>
public sealed class WorkOrderDocumentPins(AppDbContext db, IAuditWriter audit, WorkAccess access, IActorContext actor, IClock clock)
{
    private const string OrderEntity = "Work order";
    private const string PinEntity = "Document pin";
    private const int ReasonMax = 500;

    private Guid Me => actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;

    public async Task<DocumentPinCreated> PinAsync(Guid workOrderId, PinDocument req, CancellationToken ct = default)
    {
        var w = await OrderAsync(workOrderId, ct);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Edit, w.SiteId, "You cannot change the documents of work orders at this site.", ct);
        if (S.IsSealed(w.Status)) throw new CodedException(409, WorkOrderCodes.Sealed, "This work order is closed; its documents no longer change.");
        if (req.DocumentId is not { } docId) throw new ValidationException("documentId", "Choose the document.");
        var doc = await DocumentAsync(docId, ct);
        if (doc.CurrentRevisionNo is not { } current) throw new CodedException(409, PermitR5Codes.PinNoApprovedRevision, "The document has no approved revision to pin.");
        var rev = await db.Set<DocumentRevision>().AsNoTracking().SingleOrDefaultAsync(r => r.DocumentId == doc.Id && r.RevisionNo == current, ct);
        if (rev is null || rev.State != R5Values.RevisionApproved) throw new CodedException(409, PermitR5Codes.PinNoApprovedRevision, "The document has no approved revision to pin.");
        var pin = new DocumentPin { Id = Ids.New(), WorkOrderId = w.Id, DocumentId = doc.Id, DocumentRevisionId = rev.Id, RevisionNo = rev.RevisionNo };
        db.Add(pin);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new CodedException(409, PermitR5Codes.PinExists, "This document is already pinned to the work order; release that pin first.");
        }

        await audit.WriteAsync(new AuditEntry(Wrenchwell.Modules.Assets.Contracts.AssetR5Events.PinCreated, PermitR5EntityTypes.DocumentPin, pin.Id, null,
            new { work_order_id = w.Id, number = w.Number, document_id = doc.Id, title = doc.Title, document_revision_id = rev.Id, revision_no = rev.RevisionNo }, SiteId: w.SiteId), ct);
        return new DocumentPinCreated(pin.Id, doc.Id, rev.Id, rev.RevisionNo);
    }

    /// <summary>GET /work-orders/{id}/documents: the live pins with the pinned revision and whether a newer approved revision exists.</summary>
    public async Task<DocumentPinsView> ListAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await OrderAsync(workOrderId, ct);
        var pins = await db.Set<DocumentPin>().AsNoTracking().Where(p => p.WorkOrderId == w.Id && p.ReleasedAt == null).OrderBy(p => p.CreatedAt).ToListAsync(ct);
        var docIds = pins.Select(p => p.DocumentId).Distinct().ToList();
        var docs = await db.Set<Document>().AsNoTracking().Where(d => docIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        var revIds = pins.Select(p => p.DocumentRevisionId).ToList();
        var revs = await db.Set<DocumentRevision>().AsNoTracking().Where(r => revIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, ct);
        var latest = await db.Set<DocumentRevision>().AsNoTracking().Where(r => docIds.Contains(r.DocumentId) && r.State == R5Values.RevisionApproved)
            .GroupBy(r => r.DocumentId).Select(g => new { g.Key, Max = g.Max(r => r.RevisionNo) }).ToDictionaryAsync(x => x.Key, x => x.Max, ct);
        var userIds = revs.Values.Select(r => r.ApprovedBy ?? r.CreatedBy).Concat(pins.Select(p => p.CreatedBy)).Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var items = pins.Select(p =>
        {
            var d = docs.GetValueOrDefault(p.DocumentId);
            var r = revs.GetValueOrDefault(p.DocumentRevisionId);
            int? newest = latest.TryGetValue(p.DocumentId, out var m) ? m : d?.CurrentRevisionNo;
            return new DocumentPinView(p.Id, p.DocumentId, d?.Title ?? string.Empty, p.DocumentRevisionId, p.RevisionNo, r?.FileObjectId ?? Guid.Empty,
                r?.ApprovedBy is { } a ? names.GetValueOrDefault(a) : null, r?.ApprovedAt, r?.EffectiveDate, newest, newest is { } n && n > p.RevisionNo, p.CreatedAt,
                names.GetValueOrDefault(p.CreatedBy), p.ReleasedAt, p.ReleasedReason);
        }).ToList();
        return new DocumentPinsView(w.Id, items);
    }

    /// <summary>POST /document-pins/{id}/release {reason}: the pin stops showing; the row keeps who released it, when and why.</summary>
    public async Task<DocumentPinView> ReleaseAsync(Guid pinId, ReleaseDocumentPin req, CancellationToken ct = default)
    {
        var pin = await db.Set<DocumentPin>().SingleOrDefaultAsync(p => p.Id == pinId, ct) ?? throw new NotFoundException(PinEntity);
        var w = await db.Set<WorkOrder>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == pin.WorkOrderId, ct) ?? throw new NotFoundException(PinEntity);
        await access.EnsureVisibleAsync(Areas.WorkOrders, w.SiteId, PinEntity, ct);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Edit, w.SiteId, "You cannot change the documents of work orders at this site.", ct);
        if (S.IsSealed(w.Status)) throw new CodedException(409, WorkOrderCodes.Sealed, "This work order is closed; its documents no longer change.");
        if (pin.ReleasedAt is not null) throw new ConflictException("This pin was already released.");
        var reason = string.IsNullOrWhiteSpace(req.Reason) ? throw new ValidationException("reason", "Give the reason for releasing the pin.") : req.Reason.Trim();
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        pin.ReleasedAt = clock.UtcNow;
        pin.ReleasedBy = Me;
        pin.ReleasedReason = reason;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(Wrenchwell.Modules.Assets.Contracts.AssetR5Events.PinReleased, PermitR5EntityTypes.DocumentPin, pin.Id, new { released_at = (DateTimeOffset?)null },
            new { work_order_id = w.Id, document_id = pin.DocumentId, revision_no = pin.RevisionNo, released_at = pin.ReleasedAt }, reason, w.SiteId), ct);
        return (await ListReleasedAsync(pin, ct));
    }

    private async Task<DocumentPinView> ListReleasedAsync(DocumentPin p, CancellationToken ct)
    {
        var d = await db.Set<Document>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == p.DocumentId, ct);
        var r = await db.Set<DocumentRevision>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == p.DocumentRevisionId, ct);
        return new DocumentPinView(p.Id, p.DocumentId, d?.Title ?? string.Empty, p.DocumentRevisionId, p.RevisionNo, r?.FileObjectId ?? Guid.Empty, null, r?.ApprovedAt, r?.EffectiveDate,
            d?.CurrentRevisionNo, d?.CurrentRevisionNo > p.RevisionNo, p.CreatedAt, null, p.ReleasedAt, p.ReleasedReason);
    }

    private async Task<WorkOrder> OrderAsync(Guid id, CancellationToken ct)
    {
        var w = await db.Set<WorkOrder>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(OrderEntity);
        await access.EnsureVisibleAsync(Areas.WorkOrders, w.SiteId, OrderEntity, ct);
        return w;
    }

    /// <summary>A document the caller can read (documents.view at its asset's or register row's site; anywhere for one without a site); else 404.</summary>
    private async Task<Document> DocumentAsync(Guid id, CancellationToken ct)
    {
        var doc = await db.Set<Document>().AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Document");
        Guid? site = doc.AssetId is { } a ? await R5Reads.SiteOfAssetAsync(db, a, ct)
            : doc.OwnerKind == R5Values.OwnerRegister ? await db.Set<ControlledDocument>().AsNoTracking().Where(c => c.DocumentId == doc.Id).Select(c => c.SiteId).SingleOrDefaultAsync(ct)
            : null;
        var visible = site is { } s
            ? await access.HasForSiteAsync(Areas.Documents, Actions.View, s, ct)
            : await access.SitesAsync(Areas.Documents, Actions.View, ct) is not { Count: 0 };
        if (!visible) throw new NotFoundException("Document");
        if (doc.Status == "archived") throw new ConflictException("This document is archived; pin a current document.");
        return doc;
    }
}
