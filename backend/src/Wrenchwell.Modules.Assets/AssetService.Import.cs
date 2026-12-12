using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>The batch an imported record came from: its external key and import_batch_id are stamped on the record (R5a, AST-08).</summary>
public sealed record ImportStamp(Guid BatchId, string BatchNumber, string? ExternalKey);

/// <summary>
/// Import support for the asset templates (R5a): the same create and edit paths as the screens, so an import enforces
/// the same validation and raises the same warnings (AST-06 S4); undo of a created asset retires it (AST-16: never a delete).
/// </summary>
public sealed partial class AssetService
{
    /// <summary>Every warning an import acknowledges on the user's behalf: warnings never block (AST-06); they are reported per row and recorded as data-quality items.</summary>
    internal static readonly string[] AllWarningCodes =
    [
        AssetWarningCodes.DuplicateSerial, AssetWarningCodes.SimilarName, AssetWarningCodes.NamingConvention, AssetWarningCodes.ParentInOtherLocation,
        AssetWarningCodes.PurchaseAfterInstall, AssetWarningCodes.TagReuse,
    ];

    internal Task<(CreatedAsset Created, List<AssetWarning> Warnings)> CreateForImportAsync(CreateAsset req, ImportStamp stamp, CancellationToken ct) =>
        CreateCoreAsync(req, stamp, ct);

    /// <summary>
    /// Why an asset an import created cannot be undone, or null: it was changed after the batch committed (any audit
    /// event on it since), or something now refers to it that the batch did not create (a component, a transfer, a
    /// meter, a document, a warranty, a printed label).
    /// </summary>
    internal async Task<string?> ImportUndoBlockerAsync(Guid id, CancellationToken ct)
    {
        var a = await db.Set<Asset>().Where(x => x.Id == id).Select(x => new { x.Id, x.ShortCode, x.Status, x.ImportBatchId }).SingleOrDefaultAsync(ct);
        if (a is null) return "the asset no longer exists or is outside your sites.";
        if (!AssetStatuses.IsLive(a.Status)) return $"asset {a.ShortCode} is already {a.Status}.";
        var committedAt = await db.Set<ImportBatch>().Where(b => b.Id == a.ImportBatchId).Select(b => b.CommittedAt).SingleOrDefaultAsync(ct);
        if (committedAt is { } at && await db.Set<AuditEvent>().AnyAsync(e => e.EntityType == RecordType && e.EntityId == id && e.OccurredAt > at, ct))
        {
            return $"asset {a.ShortCode} was edited or used after the import.";
        }

        if (await db.Set<Asset>().AnyAsync(c => c.ParentAssetId == id && c.ImportBatchId != a.ImportBatchId, ct)) return $"asset {a.ShortCode} has components added after the import.";
        if (await db.Set<AssetTransfer>().AnyAsync(t => t.AssetId == id, ct)) return $"asset {a.ShortCode} has a transfer.";
        if (await db.Set<Meter>().AnyAsync(m => m.AssetId == id, ct)) return $"asset {a.ShortCode} has meters.";
        if (await db.Set<Document>().AnyAsync(d => d.AssetId == id, ct)) return $"asset {a.ShortCode} has documents.";
        if (await db.Set<Warranty>().AnyAsync(w => w.AssetId == id, ct)) return $"asset {a.ShortCode} has a warranty.";
        if (await db.Set<LabelPrintRecord>().AnyAsync(l => l.AssetId == id, ct)) return $"asset {a.ShortCode} has printed labels.";
        return null;
    }

    /// <summary>Undo of an imported asset: retired with the reason (its components from the same batch with it), and its external key released so a corrected file can use it again.</summary>
    internal async Task UndoImportAsync(Guid id, string reason, CancellationToken ct)
    {
        var asset = await db.Set<Asset>().SingleOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Asset");
        if (AssetStatuses.IsLive(asset.Status))
        {
            await RetireAsync(id, new RetireAsset(null, reason.Length > 1000 ? reason[..1000] : reason, null, null, "retire", asset.RowVersion), ct);
            db.ChangeTracker.Clear();
            asset = await db.Set<Asset>().SingleAsync(a => a.Id == id, ct);
        }

        if (asset.ExternalKey is null) return;
        var (_, loc) = await LoadAsync(id, ct);
        var key = asset.ExternalKey;
        asset.ExternalKey = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("asset.import_undone", RecordType, id, new { external_key = key, import_batch_id = asset.ImportBatchId }, new { external_key = (string?)null },
            reason, SiteId: loc.SiteId, FieldName: "external_key"), ct);
    }
}
