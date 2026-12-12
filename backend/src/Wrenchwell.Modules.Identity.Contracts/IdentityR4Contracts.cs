using System.Text.Json;

namespace Wrenchwell.Modules.Identity.Contracts;

// Run 9 R4 (PEN-29, PEN-30, PEN-31 amendment, PEN-33, AM-04; forks K526, K527, K529 to K531, K625; Addendum D13, D36): scoped qualifications,
// qualification requirements and their gates (assignment, signing), external_read accounts. Event names are three segments.

/// <summary>The R4 identity audit events (spec 7); each is backticked in docs/audit/event-catalog.md.</summary>
public static class IdentityR4Events
{
    public const string QualificationEnded = "identity.qualification.ended";
    public const string RetrainingFlagged = "identity.qualification.retraining_flagged";
    public const string RetrainingCleared = "identity.qualification.retraining_cleared";
    public const string RequirementCreated = "identity.qualificationrequirement.created";
    public const string RequirementUpdated = "identity.qualificationrequirement.updated";
    public const string RequirementRetired = "identity.qualificationrequirement.retired";
    public const string RequirementEnforcementChanged = "identity.qualificationrequirement.enforcement_changed";
    public const string SigningWarningOverridden = "identity.qualification.signing_warning_overridden";
    public const string SigningBlocked = "identity.qualification.signing_blocked";
    public const string ExternalAccountCreated = "identity.externalaccount.created";
    public const string ExternalAccountExtended = "identity.externalaccount.extended";
    public const string ExternalAccountExpired = "identity.externalaccount.expired";
}

/// <summary>SAF-R9-42: an action name of Run 1 kept as built (two segments), catalogued in R4; not one of the three-segment R4 events.</summary>
public static class QualificationActions
{
    /// <summary>The assignment override of the WOM-11 warning.</summary>
    public const string WarningOverridden = "qualification.warning_overridden";
}

/// <summary>The entity types the R4 identity services audit.</summary>
public static class IdentityR4EntityTypes
{
    public const string Qualification = "qualification";
    public const string Requirement = "qualification_requirement";
    public const string ExternalAccount = "external_account";
}

/// <summary>The R4 identity problem codes and their fixed texts (spec 5).</summary>
public static class IdentityR4Codes
{
    public const string ScopeRevisionUnknown = "qualification_scope_revision_unknown";
    public const string EndedBeforeIssued = "qualification_ended_before_issued";
    public const string QualificationInvalid = "qualification_invalid";
    public const string QualificationWarning = "qualification_warning";
    public const string QualificationRequired = "qualification_required";
    public const string QualificationUnconfirmed = "qualification_unconfirmed";
    public const string UnconfirmedText = "Cannot confirm the qualification, try again.";
    public const string ConcurrentUpdate = "concurrent_update";
    public const string ConcurrentUpdateText = "Someone else changed this at the same time. Reload and try again.";
    public const string RequirementSubjectInvalid = "requirement_subject_invalid";
    public const string RequirementInvalid = "requirement_invalid";
    public const string ReasonRequired = "reason_required";
    public const string LifetimeExceeded = "external_account_lifetime_exceeded";
    public const string RoleNotReadOnly = "external_role_not_read_only";
    public const string ExternalRoleFixed = "external_account_role_fixed";
    public const string ExternalAccountInvalid = "external_account_invalid";
    public const string ExternalAccountEnded = "external_account_ended";

    /// <summary>The sentence of a block row refusing a signing (PEN-30-AC4).</summary>
    public static string RequiredText(IEnumerable<string> missing) =>
        $"You do not hold the required qualification: {string.Join(", ", missing)}. This record type blocks signing until it is current.";
}

/// <summary>The vocabularies of the R4 qualification columns (M097 CHECKs).</summary>
public static class QualificationScopes
{
    public const string Document = "document";
    public const string PackRecord = "pack_record";
    public const string AssetClass = "asset_class";
    public static readonly string[] Kinds = [Document, PackRecord, AssetClass];
    public static readonly string[] Roles = ["authorized", "affected", "other"];

    public const string SubjectAssetClass = "asset_class";
    public const string SubjectWorkOrderTemplate = "work_order_template";
    public const string SubjectChecklistTemplate = "checklist_template";
    public const string SubjectPermitTemplate = "permit_template";
    public const string SubjectRecordType = "record_type";
    public static readonly string[] SubjectKinds = [SubjectAssetClass, SubjectWorkOrderTemplate, SubjectChecklistTemplate, SubjectPermitTemplate, SubjectRecordType];

    public const string AtAssignment = "assignment";
    public const string AtSigning = "signing";
    public const string Warn = "warn";
    public const string Block = "block";

    /// <summary>The computed status of a qualification past its ended date (never stored).</summary>
    public const string Ended = "ended";
}

/// <summary>The rule keys of external accounts (rule set platform.identity_defaults, PK11).</summary>
public static class ExternalAccountRules
{
    public const string Set = "platform.identity_defaults";
    public const string MaxLifetimeDays = "external_account.max_lifetime_days";
}

// ---------- the seams (K531: in the callee's Contracts) ----------

/// <summary>
/// PEN-29-AC2 (D13): told by the owner of a scoped thing (a pack record procedure, a document) that a new revision exists, in the revision's own
/// transaction. The qualifications of an earlier revision stay valid; each is flagged retraining_for_revision once (an audit row and the
/// qualification_retraining_needed notice to the person and the Supervisor/Approver holders at the person's site).
/// </summary>
public interface IQualificationScopeRevisionPort
{
    Task RevisionRaisedAsync(string scopeKind, Guid scopeRefId, int newRevision, string scopeName, CancellationToken ct = default);
}

/// <summary>One qualification type a subject needs at a check point, and how a gap is enforced.</summary>
public sealed record RequiredQualification(Guid QualificationTypeId, string TypeName, string Enforcement, string Source, Guid? RequirementId, string? AnyOfGroup = null); // Run 14 R6 (M250): a member of an any-of group

/// <summary>
/// PEN-30 (K527): the requirement gate. The required set of a work order (the template's array, the requirement rows of its template, its
/// assets' classes, its checklists and permits) or of a record type (rows naming the code, optionally a slot), and the signing check: a gap on a
/// warn row answers 409 qualification_warning until a reason is given (then identity.qualification.signing_warning_overridden in the signing's
/// transaction); a gap on a block row answers 409 qualification_required (identity.qualification.signing_blocked, in its own unit); a lookup that
/// fails answers 409 qualification_unconfirmed on a block row and the warning on a warn row (fail closed). Never at verify (the verifier 403 stays).
/// </summary>
public interface IQualificationGate
{
    Task<IReadOnlyList<RequiredQualification>> ForWorkOrderAsync(Guid workOrderId, string? checkAt, CancellationToken ct = default);

    Task<IReadOnlyList<RequiredQualification>> ForRecordTypeAsync(string recordTypeCode, int? slotNo, string? checkAt, CancellationToken ct = default);

    /// <summary>Run 9 Gate 4 H3: the live requirement rows of one permit template (subject kind permit_template) at a check point.</summary>
    Task<IReadOnlyList<RequiredQualification>> ForPermitTemplateAsync(Guid permitTemplateId, string? checkAt, CancellationToken ct = default);

    Task CheckSigningAsync(Guid signerUserId, IReadOnlyList<RequiredQualification> required, string? acknowledgeReason, string subjectType, Guid subjectId, Guid? siteId,
        CancellationToken ct = default);

    /// <summary>
    /// Run 15 R6 (Developer ruling F1695; Tier 1 candidate): the same check as <see cref="CheckSigningAsync"/>, but an acknowledged warning is NOT
    /// written yet: it is returned (null when there is none) and the caller writes it with <see cref="RecordOverrideAsync"/> after the signature
    /// lands, in the signature's transaction. So the override audit row (which locks the audit chain head) is never held while the ceremony writes
    /// a failed attempt, or a refusal row, in a unit of its own; and the override evidence exists only for a signature that was given.
    /// </summary>
    Task<PendingQualificationOverride?> CheckSigningDeferredAsync(Guid signerUserId, IReadOnlyList<RequiredQualification> required, string? acknowledgeReason, string subjectType,
        Guid subjectId, Guid? siteId, CancellationToken ct = default);

    /// <summary>Run 15 R6 (F1695): identity.qualification.signing_warning_overridden and the supervisor notice of a deferred override (the signature landed).</summary>
    Task RecordOverrideAsync(PendingQualificationOverride pending, CancellationToken ct = default);
}

/// <summary>Run 15 R6 (F1695): one gap of an acknowledged qualification warning (the requirement and the signer's status for it).</summary>
public sealed record OverriddenQualificationGap(RequiredQualification Required, string Status);

/// <summary>Run 15 R6 (F1695): an acknowledged qualification warning of a signing, to be recorded once the signature lands.</summary>
public sealed record PendingQualificationOverride(Guid SignerUserId, IReadOnlyList<OverriddenQualificationGap> Gaps, string Reason, string SubjectType, Guid SubjectId, Guid? SiteId);

/// <summary>PEN-33 (K526): read by the role grant: an external account's role is fixed at creation (any further grant is refused).</summary>
public static class ExternalAccess
{
    /// <summary>The only verb an external_read role may hold in any area.</summary>
    public const string ReadOnlyVerb = "view";
}

// ---------- requests and views ----------

public sealed record AttestationTick(string? Code, string? Text, bool? Ticked);

public sealed record EndQualification(DateOnly? EndedOn, string? Reason);

public sealed record QualifiedPerson(Guid QualificationId, Guid UserId, string Name, string? RoleCode, string Status, DateOnly? ExpiresOn, int? ScopeRevision,
    int? RetrainingForRevision);

public sealed record SaveRequirement(string? SubjectKind, Guid? SubjectId, string? SubjectCode, Guid? QualificationTypeId, string? ScopeKind, Guid? ScopeRefId, int? ScopeRevision,
    string? RoleCode, string? SlotCode, IReadOnlyList<string>? CheckAt, string? Enforcement, string? Reason, int? RowVersion);

public sealed record RetireRequest(string? Reason);

public sealed record RequirementView(Guid Id, string SubjectKind, Guid? SubjectId, string? SubjectCode, Guid QualificationTypeId, string TypeName, string? ScopeKind, Guid? ScopeRefId,
    int? ScopeRevision, string? RoleCode, string? SlotCode, IReadOnlyList<string> CheckAt, string Enforcement, string? EnforcementReason, DateTimeOffset? RetiredAt,
    string? RetireReason, DateTimeOffset CreatedAt, int RowVersion);

/// <remarks>Run 14 R6 (review R6-3): an any-of group is ONE row: <see cref="AnyOfGroup"/> names it, <see cref="MemberTypeIds"/> and
/// <see cref="MemberNames"/> its member types (any one satisfies it); <see cref="QualificationTypeId"/> is its first member.</remarks>
public sealed record WorkOrderRequirementView(Guid QualificationTypeId, string TypeName, string Enforcement, string Source, Guid? RequirementId,
    IReadOnlyList<Guid>? HolderUserIds = null, string? AnyOfGroup = null, IReadOnlyList<Guid>? MemberTypeIds = null, IReadOnlyList<string>? MemberNames = null); // Run 13 R4 (FLT-45-AC2): the order's people holding it now

public sealed record CreateExternalAccount(string? Name, string? Email, Guid? RoleId, IReadOnlyList<Guid>? SiteIds, IReadOnlyList<string>? RecordTypeCodes, DateOnly? DateFrom,
    DateOnly? DateTo, DateOnly? ExpiresOn);

public sealed record ExtendExternalAccount(DateOnly? NewExpiresOn, string? Reason, int? RowVersion);

public sealed record ExternalAccountView(Guid Id, Guid UserId, string Name, string Email, string Kind, string Status, Guid? RoleId, string? RoleName, IReadOnlyList<Guid> SiteIds,
    IReadOnlyList<string> RecordTypeCodes, DateOnly? DateFrom, DateOnly? DateTo, DateOnly? ExpiresOn, DateTimeOffset ExpiresAt, int ExtensionCount, string? LastExtensionReason,
    DateTimeOffset? DeactivatedAt, string? DeactivatedReason, DateTimeOffset CreatedAt, int RowVersion, string? AcceptPath = null);

/// <summary>A qualification's R4 fields as a JSON-friendly bundle (the save body adds them to <see cref="SaveQualification"/>).</summary>
public sealed record QualificationScopeFields(string? ScopeKind, Guid? ScopeRefId, int? ScopeRevision, string? RoleCode, JsonElement? Basis, IReadOnlyList<AttestationTick>? Attestations,
    Guid? AssessorUserId, DateOnly? EndedOn);
