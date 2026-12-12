namespace Wrenchwell.Modules.Retention.Contracts;

/// <summary>
/// Retention engine (PLT-23, A8): stamps retain_until at a record's trigger event from the longest applicable approved
/// policy; never shortens it; after expiry the record is "eligible, kept"; holds beat expiry; purge only through an
/// approved purge policy with a prior dry run. A record type with no approved policy is never stamped and is kept
/// (decision D32: no retention period is invented).
/// </summary>
public interface IRetentionStamper
{
    /// <summary>Stamps (or lengthens) the record's retain-until date. Returns false when no policy applies.</summary>
    Task<bool> StampAsync(string recordTypeCode, Guid recordId, DateTimeOffset triggerOccurredAt, CancellationToken ct = default);

    /// <summary>True when an active legal hold covers the record (by record, asset, user or record type).</summary>
    Task<bool> IsHeldAsync(string recordTypeCode, Guid recordId, CancellationToken ct = default);
}

/// <summary>
/// Run 3 R3a (spec 4.4 T25, PEN-16 AC5): told by the purge execution, inside its transaction and before the delete, which
/// records of a type are about to be purged, so the owning module writes its own audit event (for example
/// requests.request.purged with the purge policy id). The audit rows stay after the purge. An observer must not change the
/// records; a failure rolls the purge back.
/// </summary>
public interface IPurgeObserver
{
    Task OnPurgingAsync(string recordTypeCode, IReadOnlyList<Guid> recordIds, Guid purgePolicyId, Guid purgeRecordId, CancellationToken ct = default);
}

/// <summary>A registered record type (SCR-AUD-005). Regulated (PEN-13, M032): a closed record of the type takes addenda only.</summary>
public sealed record RecordTypeView(Guid Id, string Code, string Name, string OwningModule, string TableName, string TriggerEvent, bool PurgeSupported, string Description, bool Regulated,
    string? PackCode = null, int? FloorValue = null, string? FloorUnit = null, string? FloorCitation = null, string? SignatureLevel = null, string? FloorBanner = null);

/// <summary>A retention policy version. AnchorWarning (PEN-16-AC2): the anchor kind is not evaluated, records under it are kept (eligible: never).</summary>
public sealed record PolicyView(
    Guid Id, Guid RecordTypeId, string RecordTypeCode, string RecordTypeName, int PeriodValue, string PeriodUnit, string TriggerEvent, string Basis,
    string? SourceCitation, int Version, DateOnly EffectiveFrom, DateOnly? EffectiveTo, string Scope, Guid? ApprovedBy, string? ApprovedByName, bool Current,
    string AnchorKind, string? AnchorEvent, bool AnchorWarning, string? AnchorEventB = null, string? AnchorLinkRelation = null, int? SourceFloorValue = null,
    string? SourceFloorUnit = null);

/// <summary>A proposed organization override (decision D33): approved by a different person, then inserted.</summary>
public sealed record PolicyProposal(Guid Id, Guid RecordTypeId, string RecordTypeName, int PeriodValue, string PeriodUnit, string Basis, string? SourceCitation,
    Guid ProposedBy, string ProposedByName, DateTimeOffset ProposedAt, string Status, string AnchorKind, string? AnchorEvent);

/// <summary>
/// A retention policy proposal. AnchorKind (PEN-16, M032): absent = own_event (the record type's trigger event, evaluated);
/// later_of or linked_record_event are stored with AnchorEvent but never evaluated, so records under them are kept.
/// </summary>
public sealed record ProposePolicyRequest(Guid RecordTypeId, int PeriodValue, string PeriodUnit, string Basis, string? SourceCitation, DateOnly? EffectiveFrom,
    string? AnchorKind = null, string? AnchorEvent = null, string? AnchorEventB = null, string? AnchorLinkRelation = null, string? AnchorLinkRelationB = null,
    RetentionAcknowledgmentInput? Acknowledgment = null);

/// <summary>Run 9 R2 (PEN-15): the acknowledgment of a period shorter than the source floor: why (10 to 1000 characters).</summary>
public sealed record RetentionAcknowledgmentInput(string? Reason);

public sealed record StampView(Guid Id, string RecordTypeCode, string RecordTypeName, Guid RecordId, DateTimeOffset TriggerOccurredAt, DateOnly RetainUntil, int PolicyVersion, string Status, DateTimeOffset StampedAt);

public sealed record HoldView(
    Guid Id, string Reference, string ScopeKind, Guid? ScopeRecordTypeId, string? ScopeRecordTypeName, Guid? ScopeRecordId, DateOnly? DateFrom, DateOnly? DateTo,
    string Reason, Guid PlacedBy, string PlacedByName, DateTimeOffset PlacedAt, Guid? ReleasedBy, string? ReleasedByName, DateTimeOffset? ReleasedAt, string? ReleaseReason, int RowVersion);

public sealed record PlaceHoldRequest(string ScopeKind, Guid? ScopeRecordTypeId, Guid? ScopeRecordId, DateOnly? DateFrom, DateOnly? DateTo, string Reason);

public sealed record ReleaseHoldRequest(string Reason, int RowVersion);

public sealed record PurgePolicyView(
    Guid Id, string Reference, Guid RecordTypeId, string RecordTypeName, string Criteria, string Status, Guid CreatedBy, string CreatedByName,
    Guid? ApprovedBy, string? ApprovedByName, DateTimeOffset? ApprovedAt, PurgePreview? Preview, int RowVersion);

public sealed record PurgePreview(Guid DryRunRef, DateTimeOffset RanAt, int WouldPurge, int ExcludedByHold, int RuleVersion);

public sealed record PurgeRecordView(Guid Id, Guid PurgePolicyId, string RecordTypeName, long RecordsPurged, int RuleVersion, string ApprovedByName, string ExecutedByName, DateTimeOffset ExecutedAt, string ManifestHash, Guid DryRunRef);

public sealed record CreatePurgePolicyRequest(Guid RecordTypeId);

public static class RecordTypes
{
    public const string User = "user";
    public const string Role = "role";
    public const string Site = "site";
    public const string ExportManifest = "export_manifest";
    public const string LegalHold = "legal_hold";
    public const string PurgeRecord = "purge_record";
    public const string AuditEvent = "audit_event";
    public const string WorkRequest = "work_request"; // Run 7 CO-R7-15 I-1: purged through rules.purge_request_family
}
