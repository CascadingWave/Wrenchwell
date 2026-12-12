using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Mobile.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Mobile;

/// <summary>
/// Run 8 R2 (MR8-14, MOB-06; OfflineSync spec v1 section 5; M202): "offline" marks on asset documents and part
/// attachments. RETAINED: unmark retires the row (who, when), never deletes it; one live mark per target; the next
/// manifest drops a retired target. Marking needs documents.edit; the list is read by any signed-in caller because
/// the app downloads from it - a document mark only where the caller may view work at the document's asset site (Run 8 W5a,
/// MR8-14-AC1, K8-101 (1); the D28 site test).
/// </summary>
public sealed class OfflineDocumentMarkService(AppDbContext db, ActorContext actor, IAuditWriter audit, IClock clock, IAccessEvaluator access,
    Wrenchwell.Modules.Assets.Contracts.IRestrictedDocumentTypes restricted) // Run 15 G4 (CR1-2; REC-46)
{
    /// <summary>Run 15 G4 (CR1-2; REC-46): a register document of a restricted type the caller may not read is the unknown-id 404 here too.</summary>
    private async Task EnsureNotRestrictedAsync(Guid documentId, CancellationToken ct)
    {
        if ((await OfflineMarkScope.RestrictedAsync(db, [documentId], await restricted.HiddenTypeValueIdsAsync(ct), ct)).Count > 0) throw new NotFoundException("Document");
    }

    /// <summary>
    /// Run 17 R4 (S17-11): an asset's document is marked or unmarked only where the caller holds documents.edit at the asset's site (the root of
    /// its location); elsewhere it is the same 404 as an unknown id. A document of an asset class (no asset, no site) keeps the route's
    /// documents.edit-anywhere test.
    /// </summary>
    private async Task EnsureEditableAtSiteAsync(Guid? assetId, CancellationToken ct)
    {
        if (assetId is not { } asset) return;
        var site = await R5Reads.SiteOfAssetAsync(db, asset, ct);
        var mine = await access.ForUserAsync(actor.ActorId, null, ct);
        // Orchestrator R3-R5 gate item 8: an asset with no site falls back to documents.edit at ALL sites (not a 404 for every caller); a site-
        // bound editor still gets the same not-found answer as an unknown id (S17-11)
        var may = site is { } s
            ? mine.HasForSite(Areas.Documents, Actions.Edit, s)
            : mine.OwnSitesFor($"{Areas.Documents}.{Actions.Edit}") is { AllSites: true }; // CR2-4: own grants decide an all-sites requirement (no delegated-use record)
        if (!may) throw new NotFoundException("Document");
    }

    /// <summary>AC1: mark. Idempotent - a live mark answers itself; a foreign or unknown document answers not found.</summary>
    public async Task<Guid> MarkAsync(Guid documentId, CancellationToken ct = default)
    {
        var document = await db.Set<Document>().AsNoTracking().SingleOrDefaultAsync(d => d.Id == documentId, ct) ?? throw new NotFoundException("Document");
        await EnsureEditableAtSiteAsync(document.AssetId, ct); // Run 17 R4 (S17-11)
        await EnsureNotRestrictedAsync(documentId, ct);
        var live = await db.Set<OfflineDocumentMark>().AsNoTracking()
            .SingleOrDefaultAsync(m => m.DocumentId == documentId && m.RetiredAt == null, ct);
        if (live is not null) return live.Id;

        var mark = new OfflineDocumentMark
        {
            OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = Ids.New(),
            DocumentId = documentId, MarkedBy = actor.ActorId, MarkedAt = clock.UtcNow,
        };
        db.Add(mark);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.DocumentMarked, "document", documentId, null, new { mark_id = mark.Id }), ct);
        return mark.Id;
    }

    /// <summary>
    /// AC2: unmark RETIRES (retired_at, retired_by); the row and its history stay. Run 15 G4 (CR2-3): the caller may always retire their own live
    /// mark, even when the document's type became restricted for them after they marked it (marking it again stays the unknown-id 404 and the
    /// list stays filtered); anyone else's mark of a restricted document is the same 404 as an unknown id (CR1-2).
    /// </summary>
    public async Task UnmarkAsync(Guid documentId, CancellationToken ct = default)
    {
        var live = await db.Set<OfflineDocumentMark>()
            .SingleOrDefaultAsync(m => m.DocumentId == documentId && m.RetiredAt == null, ct) ?? throw new NotFoundException("Document");
        if (live.MarkedBy != actor.ActorId)
        {
            // Run 17 R4 (S17-11): another person's mark of an asset document is retired only where the caller holds documents.edit at its site
            var assetId = await db.Set<Document>().AsNoTracking().Where(d => d.Id == documentId).Select(d => d.AssetId).SingleOrDefaultAsync(ct);
            await EnsureEditableAtSiteAsync(assetId, ct);
            await EnsureNotRestrictedAsync(documentId, ct); // Run 15 G4 (CR1-2, CR2-3): the same 404 as an unknown id
        }

        live.RetiredAt = clock.UtcNow;
        live.RetiredBy = actor.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(MobileEvents.DocumentUnmarked, "document", documentId, null, new { mark_id = live.Id }), ct);
    }

    /// <summary>
    /// AC1: the live marks, with who and when (names, not just ids, for the admin screen). A document mark is listed only where the
    /// caller holds work_orders.view at the document's asset site (W5a, K8-101 (1)); part attachment marks are not site-bound.
    /// </summary>
    public async Task<IReadOnlyList<OfflineMarkRow>> ListAsync(CancellationToken ct = default)
    {
        var rows = await (from m in db.Set<OfflineDocumentMark>().AsNoTracking()
                          where m.RetiredAt == null
                          join u in db.Set<AppUser>().AsNoTracking() on m.MarkedBy equals u.Id
                          join d in db.Set<Document>().AsNoTracking() on m.DocumentId equals (Guid?)d.Id into docs
                          from d in docs.DefaultIfEmpty()
                          orderby m.MarkedAt descending
                          select new { Row = new OfflineMarkRow(m.Id, m.DocumentId, m.PartAttachmentId, u.FullName, m.MarkedAt, m.RetiredAt), AssetId = d == null ? null : d.AssetId })
            .ToListAsync(ct);
        var documents = rows.Where(r => r.Row.DocumentId is not null).Select(r => (r.Row.DocumentId!.Value, r.AssetId)).ToList();
        var visible = documents.Count == 0 ? [] : await OfflineMarkScope.VisibleDocumentsAsync(db, await access.ForUserAsync(actor.ActorId, null, ct), documents,
            await restricted.HiddenTypeValueIdsAsync(ct), ct); // Run 15 G4 (CR1-2; REC-46)
        return [.. rows.Where(r => r.Row.DocumentId is not { } doc || visible.Contains(doc)).Select(r => r.Row).Take(500)];
    }
}
