using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;

namespace Wrenchwell.Modules.Assets;

/// <summary>One document of the pick list: the id, title, current revision and owner (asset or asset class).</summary>
public sealed record DocumentPickItem(Guid Id, string Title, int? CurrentRevisionNo, string OwnerKind, Guid? AssetId, Guid? AssetClassId);

/// <summary>The page of the document pick list.</summary>
public sealed record DocumentPickList(IReadOnlyList<DocumentPickItem> Items);

/// <summary>
/// Run 9 R4 (PEN-29, qualification scope kind document): the pick list of documents a qualification can be scoped to. Lists the current
/// (not archived) documents of assets at the sites where the caller holds documents.view, and the asset class documents (organization
/// reference documents) when the caller holds documents.view anywhere; R5-FIX R5-3: register documents by their register row's site
/// (organization-wide rows to every documents.view holder). Read only; a document outside the caller's sites is never listed.
/// </summary>
public sealed class DocumentPicker(AppDbContext db, AssetAccess access, RestrictedDocuments restricted)
{
    private const int Max = 500;

    public async Task<DocumentPickList> ListAsync(string? q, CancellationToken ct = default)
    {
        if (!await access.HasAsync(Areas.Documents, Actions.View, ct)) return new([]);
        var sites = await access.SitesAsync(Areas.Documents, Actions.View, ct);
        var docs = db.Set<Document>().AsNoTracking().Where(d => d.Status != "archived");
        docs = DocumentService.VisibleAt(db, docs, sites, await restricted.HiddenTypeValueIdsAsync(ct)); // R5-FIX R5-3: the shared visible-documents predicate (register rows by their site)

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            var pattern = "%" + term.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal) + "%";
            docs = docs.Where(d => EF.Functions.ILike(d.Title, pattern, @"\"));
        }

        var items = await docs.OrderBy(d => d.Title).ThenBy(d => d.Id).Take(Max)
            .Select(d => new DocumentPickItem(d.Id, d.Title, d.CurrentRevisionNo, d.OwnerKind, d.AssetId, d.AssetClassId)).ToListAsync(ct);
        return new(items);
    }
}
