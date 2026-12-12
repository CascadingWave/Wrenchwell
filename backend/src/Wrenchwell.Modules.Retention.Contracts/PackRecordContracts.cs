using System.Text.Json;
using System.Text.Json.Nodes;

namespace Wrenchwell.Modules.Retention.Contracts;

// Run 9 R2 (PEN-13 to PEN-16; Functional Spec Pack enablement R2 sections 3 to 5, 7): generic pack records, signature levels per record type,
// the retention source floor with its acknowledgment and the evaluated retention anchors. Event names are three segments (K515, K516).

/// <summary>The audit events of pack records and signature levels (spec 7); each is backticked in docs/audit/event-catalog.md.</summary>
public static class PackRecordEvents
{
    public const string Created = "records.packrecord.created";
    public const string Updated = "records.packrecord.updated";
    public const string StatusChanged = "records.packrecord.status_changed";
    public const string Closed = "records.packrecord.closed";
    public const string Reopened = "records.packrecord.reopened";
    public const string AddendumAdded = "records.packaddendum.added";
    public const string SignatureSigned = "records.packsignature.signed";
    public const string LevelSet = "records.signaturelevel.set";
    public const string LevelProposed = "records.signaturelevel.proposed";
    public const string LevelApproved = "records.signaturelevel.approved";
}

/// <summary>The audit events of the retention floor and the anchored stamp (spec 7).</summary>
public static class RetentionEvents
{
    public const string FloorAcknowledged = "records.retentionfloor.acknowledged";

    /// <summary>Run 12 Gate 4 (CSE-18, Developer ruling F1061): a holder acknowledgment not joined by a proposal in time lapsed (withdrawn).</summary>
    public const string FloorAcknowledgmentLapsed = "records.retentionfloor.lapsed";
    public const string StampAnchored = "records.retentionstamp.anchored";
}

/// <summary>The entity types the R2 records services audit.</summary>
public static class PackRecordEntityTypes
{
    public const string Record = "pack_record";
    public const string Addendum = "pack_record_addendum";
    public const string Signature = "record_signature";
    public const string Level = "record_type_signature_level";
    public const string Acknowledgment = "retention_acknowledgment";
    public const string Stamp = "retention_stamp";
}

/// <summary>The problem codes of R2 (spec 3 and 5).</summary>
public static class PackRecordCodes
{
    public const string TypeUnknown = "pack_type_unknown";
    public const string FieldsInvalid = "fields_invalid";
    public const string StatusInvalid = "status_invalid";
    public const string RecordSealed = "record_sealed";
    public const string SealedRegulated = "record_sealed_regulated";
    public const string AddendumRequiresClosed = "addendum_requires_closed";
    public const string ActorNotAllowed = "pack_record_actor_not_allowed";
    public const string CredentialsRequired = "signature_credentials_required";
    public const string LevelExists = "signature_level_exists";
    public const string EffectiveDatePassed = "effective_date_passed";
    public const string BelowFloor = "retention_below_floor";
    public const string AnchorSourceUnavailable = "anchor_source_unavailable";
    public const string AnchorRelationRequired = "anchor_relation_required";

    public const string SealedText = "This record is closed. Add an addendum with a reason instead of editing it.";
    public const string SealedRegulatedText = "A regulated record cannot be reopened.";
    public const string CredentialsRequiredText = "A Part 11 style signature needs your password and an authenticator code.";
    public const string ProposerText = "You proposed this change; another administrator must approve it.";
    public const string EffectiveDatePassedText = "The effective date has passed. Propose the change again.";
}

/// <summary>The signature levels of a record type (the D8 levels of the one signing service).</summary>
public static class PackSignatureLevels
{
    public const string Simple = "simple";
    public const string Part11 = "part11";
    public static readonly string[] All = [Simple, Part11];

    /// <summary>The strictness order: part11 is stricter than simple.</summary>
    public static int Rank(string level) => level == Part11 ? 1 : 0;
}

/// <summary>
/// PEN-13 / AM-21: whether a record type takes addenda only once closed (the catalog's regulated flag), read from data, never from a literal
/// type code. The work-order side keeps its own sealed_regulated from the work order type setting.
/// </summary>
public interface IRecordSeal
{
    Task<bool> AddendaOnlyAsync(Guid recordTypeId, CancellationToken ct = default);
}

/// <summary>PEN-14: the signature level of a record type for the organization on a date (latest approved row on or before it; else the pack default).</summary>
public interface IRecordTypeSignatureLevel
{
    Task<string> LevelAsync(Guid recordTypeId, DateOnly onDate, CancellationToken ct = default);
}

/// <summary>
/// PEN-16: the registry of retention anchor sources and link relations (core code; a pack chooses sources and relations as data, it cannot add
/// a source). A source whose backing data is not built yet is known but unavailable: a policy naming it is refused at save.
/// </summary>
public interface IRetentionAnchorResolver
{
    bool IsKnownSource(string source);

    bool IsAvailableSource(string source);

    bool IsKnownRelation(string relation);

    /// <summary>The instant of <paramref name="source"/> for the record (through <paramref name="relation"/> when given), or null while it has not happened.</summary>
    Task<DateTimeOffset?> ResolveAsync(string source, string? relation, Guid recordId, CancellationToken ct = default);
}

/// <summary>PEN-17 (the attribute recompute job): a pack record gains a calc_recompute addendum naming the new calculation run.</summary>
public interface IPackRecordAddenda
{
    Task<bool> AddRecomputeAddendumAsync(Guid packRecordId, Guid oldRunId, Guid newRunId, string reason, CancellationToken ct = default);
}

/// <summary>
/// Run 9 R6 (PEN-42, PEN-47; K706): told inside the pack record's unit of work when a record is closed (its closing status) and when a closed
/// record gains a field addendum, so the derived valid-through date (Scheduling) and the timed entry plans (Work) follow. A failure rolls the
/// change back. Implementations read the record through their own queries (the row is saved first).
/// </summary>
public interface IPackRecordLifecycle
{
    Task ClosedAsync(Guid packRecordId, CancellationToken ct = default);

    Task FieldAmendedAsync(Guid packRecordId, string fieldCode, CancellationToken ct = default);

    /// <summary>
    /// Run 12 R3 (SAF-26, SAF-29): a slot of the record was signed, in the signature's transaction (after the lock when the signature locked
    /// it); <paramref name="afterLock"/> is true for an acknowledgment of a slot allowed after the lock (S36), which never changes the record.
    /// </summary>
    Task SlotSignedAsync(Guid packRecordId, int slotNo, Guid signatureId, bool afterLock, CancellationToken ct = default) => Task.CompletedTask;
}

// ---------- views and requests ----------

public sealed record PackStatusView(string Code, string Label, bool Closing);

public sealed record PackFieldView(string Code, string Label, string Kind, bool Required, int? MaxLength, int? Scale, IReadOnlyList<string>? Choices);

/// <summary>Run 12 R1f (F629): <see cref="Layout"/> is the layout of the type in force (camelCase keys, hidden fields absent), null for a type without layouts.</summary>
public sealed record PackRecordTypeView(Guid Id, string Code, string Name, string PackCode, bool Regulated, string Level, IReadOnlyList<PackStatusView> Statuses,
    IReadOnlyList<PackFieldView> Fields, JsonObject? Layout = null);

public sealed record PackAddendumView(Guid Id, int Seq, string Kind, string? FieldCode, string? OldValue, string? NewValue, string Reason, Guid? CalcRunId, Guid CreatedBy,
    string? CreatedByName, DateTimeOffset CreatedAt)
{
    /// <summary>Run 15 R4 (REC-50, RC11): the signature of a signed addendum (subject pack_record_addendum), null for an unsigned one.</summary>
    public Guid? SignatureId { get; init; }
}

public sealed record PackSignatureView(Guid Id, int RecordVersion, string Level, string AuthMethod, string HashAlg, string Meaning, DateTimeOffset SignedAt, Guid SignerUserId,
    string SignerName, bool SignedVersionCurrent)
{
    /// <summary>Run 14 R5 (REF-57-AC4): "external sign-only" when the signer signed through a sign-only external account; null for staff.</summary>
    public string? SignerKind { get; init; }

    /// <summary>Run 15 R1 (REC-05): the meaning label stored with the signature.</summary>
    public string? MeaningLabel { get; init; }
}

/// <summary>Run 12 R1f (F629): <see cref="Layout"/> is the layout of the record's own <see cref="LayoutVersion"/> (camelCase keys, hidden fields absent) on single-record reads.</summary>
public sealed record PackRecordView(
    Guid Id, string RecordTypeCode, string RecordTypeName, Guid SiteId, Guid? AssetId, Guid? LocationNodeId, string Title, string Status, IReadOnlyDictionary<string, string?> Fields,
    int RecordVersion, int RowVersion, DateTimeOffset? ClosedAt, Guid? ClosedBy, bool SealedRegulated, bool Regulated, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    IReadOnlyList<PackAddendumView> Addenda, IReadOnlyList<PackSignatureView> Signatures, int? LayoutVersion = null, DateTimeOffset? LockedAt = null,
    IReadOnlyList<PackRecordWarningView>? Warnings = null, JsonObject? Layout = null, bool? EligibleInspectorsApplicable = null,
    IReadOnlyList<string>? FollowUpNotes = null, // Run 12 R6 (SAF-07 AC3): the layout's not-set text of an interval follow-up that opened no task
    bool? OwnerView = null, string? StatusLabel = null, // Run 12 R6b (F1016)
    IReadOnlyList<string>? SnapshotGaps = null, IReadOnlyList<PackStampWarningView>? StampWarnings = null) // Run 14 R6 (REF-60, spec 2.6): the stamp warnings of a create (saved; listed for review). Run 13 R1 (FLT-16 AC3): snapshot fields whose source had no value at the record's occurred-at. Run 12 R6b (F1016): single-record reads - read through the owner-visible exception alone; the status's label
{
    /// <summary>Run 15 R4 (REC-52, RC4): the register documents linked as outside signature scans, each with its label (attachments, never signatures).</summary>
    public IReadOnlyList<PackOutsideSignatureView>? OutsideSignatures { get; init; }
}

/// <summary>Run 14 R6 (REF-60, spec 2.6): a stamp warning of a save answer (stampWarnings): code, user text, the person it is about.</summary>
public sealed record PackStampWarningView(string Code, string Message, Guid? UserId);

/// <summary>
/// Run 14 R6 (REF-59-AC3, spec 6): the certification badge of a person in a picker: state (held, no_certification, suspended, revoked, expired,
/// apprentice) and the names of the types held today; never a certificate number.
/// </summary>
public sealed record PersonCertificationView(string State, IReadOnlyList<string> Types);

/// <summary>Run 12 R6b (F1017, RS identity): a person a pack record's person field offers - id and display name only (Run 14 R6: and the certification badge).</summary>
// Run 14 R6 (REF-59 spec line 52): no badge where no certification pack is on: the key is absent, so the Run 12 D3 people list stays id and name only
public sealed record PackPersonView(Guid Id, string Name,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] PersonCertificationView? Certification = null);

/// <summary>
/// Run 12 review fix L3 (fixitems_r5b 3, ruling F1036): a people read - the people (id and name) and whether the cap cut the list
/// (<see cref="Truncated"/>); a record's people always include the active people already named on it.
/// </summary>
public sealed record PackPeoplePage(IReadOnlyList<PackPersonView> Items, bool Truncated);

public sealed record CreatePackRecord(string? RecordTypeCode, Guid? SiteId, Guid? AssetId, Guid? LocationNodeId, string? Title, IReadOnlyDictionary<string, JsonElement>? Fields);

public sealed record EditPackRecord(IReadOnlyDictionary<string, JsonElement>? Fields, int? RowVersion);

/// <summary>Run 9 R3 (PEN-28): <see cref="ClearanceOverrideReason"/> clears a status rule without a certification where the rule allows it.</summary>
public sealed record ChangePackRecordStatus(string? ToStatus, string? Reason, string? ClearanceOverrideReason = null);

/// <summary>
/// The sign body (password and second factor, also accepted as credential and secondFactor). Never printed. Run 12 Gate 4 (CSE-8, F1068):
/// <see cref="RecordVersion"/> is the version the signer read; when sent, a record changed since is 409 record_version_changed (optional).
/// </summary>
public sealed record SignPackRecord(string? Meaning, string? Password, string? SecondFactorCode, string? Credential = null, string? SecondFactor = null, int? RecordVersion = null)
{
    public override string ToString() => $"SignPackRecord {{ Meaning = {Meaning} }}";
}

public sealed record ReopenPackRecord(string? Reason);

public sealed record AddPackAddendum(string? FieldCode, JsonElement? NewValue, string? Reason)
{
    /// <summary>Run 15 R4 (REC-50, RC11): the ceremony of a signed addendum (required when the layout has addendum_signature); aliases credential, secondFactor.</summary>
    public string? Password { get; init; }

    public string? SecondFactorCode { get; init; }

    public string? Credential { get; init; }

    public string? SecondFactor { get; init; }

    /// <summary>The reason given for a training warning at signing (as the slot signing's qualificationAckReason).</summary>
    public string? QualificationAckReason { get; init; }

    /// <summary>Run 15 G4 (ST-5, CO-R7-15-AC9): never prints the ceremony secrets (Password, SecondFactorCode, Credential, SecondFactor), as SignPackRecord.</summary>
    public override string ToString() => $"AddPackAddendum {{ FieldCode = {FieldCode} }}";
}

public sealed record SaveSignatureLevel(string? Level, DateOnly? EffectiveFrom, string? Reason);

public sealed record SignatureLevelView(Guid Id, string RecordTypeCode, string Level, DateOnly EffectiveFrom, string? Reason, Guid ProposedBy, string? ProposedByName,
    DateTimeOffset ProposedAt, Guid? ApprovedBy, string? ApprovedByName, DateTimeOffset? ApprovedAt);

public sealed record RetentionAcknowledgmentView(Guid Id, Guid RecordTypeId, string RecordTypeCode, string RecordTypeName, int FloorValue, string FloorUnit, string? FloorCitation,
    int SetValue, string SetUnit, string Reason, Guid AcknowledgedBy, string? AcknowledgedByName, DateTimeOffset AcknowledgedAt, DateOnly? EffectiveFrom, string Status,
    Guid? ProposalId, Guid? PolicyId); // Run 12 R6 (F913): null while a holder's acknowledgment waits for its proposal

/// <summary>
/// Run 12 R6 (SAF-68 AC2, AC3; S23, F913): POST /records/retention/acknowledgments by a holder of retention.acknowledge_floor: the record type,
/// the shorter period and the reason (10 to 1000). A later proposal of the same type and period joins it.
/// </summary>
public sealed record AcknowledgeFloorRequest(Guid? RecordTypeId, int? PeriodValue, string? PeriodUnit, string? Reason);

public sealed record PendingAnchorView(Guid RecordId, string RecordTypeCode, string RecordTypeName, Guid SiteId, string Title, string AnchorKind, string MissingAnchor);
