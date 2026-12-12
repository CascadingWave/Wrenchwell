using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 16 R5 (FX16-44, RS-R5-5): <see cref="IDocumentRevisionVisibility"/> over the one visible-documents predicate
/// (<see cref="DocumentService.VisibleAt"/> with the caller's documents.view sites and the restricted-type mask, as the document picker). The
/// tenant filter (RLS and the org query filter) already hides another organization's revision, so it answers false like an absent id.
/// </summary>
public sealed class DocumentRevisionVisibility(AppDbContext db, AssetAccess access, RestrictedDocuments restricted) : IDocumentRevisionVisibility
{
    public async Task<bool> IsVisibleApprovedAsync(Guid revisionId, CancellationToken ct = default)
    {
        var docs = await VisibleAsync(ct);
        if (docs is null) return false;
        return await db.Set<DocumentRevision>().AsNoTracking()
            .AnyAsync(r => r.Id == revisionId && r.State == R5Values.RevisionApproved && docs.Any(d => d.Id == r.DocumentId && d.Status != "archived"), ct);
    }

    public async Task<DocumentRevisionRef?> DescribeAsync(Guid revisionId, CancellationToken ct = default)
    {
        var docs = await VisibleAsync(ct);
        if (docs is null) return null;
        return await (from r in db.Set<DocumentRevision>().AsNoTracking()
                      join d in docs on r.DocumentId equals d.Id
                      where r.Id == revisionId
                      select new DocumentRevisionRef(d.Id, d.Title, r.RevisionNo)).FirstOrDefaultAsync(ct);
    }

    /// <summary>The documents the caller may see (null: documents.view nowhere).</summary>
    private async Task<IQueryable<Document>?> VisibleAsync(CancellationToken ct)
    {
        if (!await access.HasAsync(Areas.Documents, Actions.View, ct)) return null;
        var sites = await access.SitesAsync(Areas.Documents, Actions.View, ct);
        return DocumentService.VisibleAt(db, db.Set<Document>().AsNoTracking(), sites, await restricted.HiddenTypeValueIdsAsync(ct));
    }
}
