namespace Wrenchwell.Modules.Assets.Contracts;

// ---------- Run 13 R2 (FL12, FLT-30, FLT-28, FLT-34; contract 4, 9) ----------

/// <summary>A hold a check places on an asset: the reason (a hold reason list code), the source (defect_report) and the source record (the defect entry).</summary>
public sealed record PlaceCheckHold(Guid AssetId, string ReasonCode, string Source, Guid SourceRefId, string? Note);

/// <summary>An open hold of an asset (any state but cleared) with the clearance data stamped at placement (the pack, the contact setting, the banner).</summary>
public sealed record OpenAssetHold(Guid Id, string State, string ReasonCode, string ReasonLabel, string? ReasonNote, DateTimeOffset StartedAt, string Source, Guid? SourceRefId,
    string? PackCode, string? ContactSettingKey, string? Banner, Guid SiteId);

/// <summary>
/// Run 13 R2 (FL12; RS-11): the holds a check places and a certification clears (core, additive, internal). A person only, never a rule, an
/// import, the API or a sync replay (403 otherwise); the caller decided its own permission (the driver holds no assets.edit). The hold is the
/// ordinary R5 hold (never downtime, no asset status change); a hold whose clearance rule says clear_on_certification is cleared by the
/// certification in the certifier's transaction (assets.hold.cleared names the certification).
/// </summary>
public interface ICheckHolds
{
    Task<Guid> PlaceByCheckAsync(PlaceCheckHold req, CancellationToken ct = default);

    /// <summary>Locks the holds (id order) for the caller's transaction and answers their current rows (unknown ids are absent).</summary>
    Task<IReadOnlyList<OpenAssetHold>> LockAsync(IReadOnlyCollection<Guid> holdIds, CancellationToken ct = default);

    /// <summary>Clears an open hold by a passing certification of it (409 hold_already_cleared when it was cleared at the same moment).</summary>
    Task ClearByCertificationAsync(Guid holdId, Guid certificationId, CancellationToken ct = default);

    /// <summary>The open holds of an asset (no permission check: the caller has already read the asset under its own rule).</summary>
    Task<IReadOnlyList<OpenAssetHold>> OpenAsync(Guid assetId, CancellationToken ct = default);

    /// <summary>The holds placed for the source records (any state).</summary>
    Task<IReadOnlyList<OpenAssetHold>> OfSourcesAsync(IReadOnlyCollection<Guid> sourceRefIds, CancellationToken ct = default);

    /// <summary>The caller's review acknowledgment of a hold (assets.hold.review_acknowledged once per person; no permission asked: the caller read the record).</summary>
    Task AcknowledgeReviewAsync(Guid holdId, CancellationToken ct = default);
}
