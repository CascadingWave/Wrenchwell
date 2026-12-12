namespace Wrenchwell.Modules.Retention.Contracts;

// Run 9 R3 (PEN-19 to PEN-22, PEN-24 to PEN-28; Functional Spec Pack enablement R3 sections 3 to 7 as ruled by D7 to D12, D33 to D36, forks
// K519 to K526): record signatures by slot, group acknowledgment, separation of duties as data, step-up settings per record type, procedure
// authorizations, certifications and status clearance. Event names are three segments; each is backticked in docs/audit/event-catalog.md.

/// <summary>The audit events of record signing, slots, step-up settings, procedure authorizations, certifications and clearance (spec 7).</summary>
public static class RecordSigningEvents
{
    public const string Signed = "records.signature.signed";
    public const string AttemptFailed = "records.signature.attempt_failed";
    public const string Refused = "records.signature.refused";
    public const string Verified = "records.signature.verified";
    public const string SeparationOverridden = "records.separation.overridden";
    public const string SlotRuleRegistered = "records.slotrule.registered";
    public const string SlotAssigned = "records.slotassignment.assigned";
    public const string SlotWithdrawn = "records.slotassignment.withdrawn";
    public const string SlotCompleted = "records.slot.completed";
    public const string StepUpDrafted = "records.stepupsetting.drafted";
    public const string StepUpApproved = "records.stepupsetting.approved";
    public const string StepUpWithdrawn = "records.stepupsetting.withdrawn";
    public const string ProcedureRecorded = "records.procedureauthorization.recorded";
    public const string ProcedureEnded = "records.procedureauthorization.ended";
    public const string CertificationRecorded = "records.certification.recorded";
    public const string ClearanceRuleRegistered = "records.clearancerule.registered";

    /// <summary>Run 15 R1 (REC-12, PD17): one bulk verify of both signature stores of the organization (counts, the first mismatch ids, the trigger).</summary>
    public const string VerifiedAll = "records.signature.verifiedall";
    public const string ClearanceRefused = "records.clearance.refused";
    public const string ClearanceOverridden = "records.clearance.overridden";
}

/// <summary>The entity types the R3 records services audit.</summary>
public static class RecordSigningEntityTypes
{
    public const string SlotRule = "signature_slot_rule";
    public const string SlotAssignment = "record_slot_assignment";
    public const string StepUpSetting = "record_type_step_up_setting";
    public const string ProcedureAuthorization = "procedure_authorization";
    public const string Certification = "certification";
    public const string ClearanceRule = "status_clearance_rule";
}

/// <summary>The R3 problem codes (spec 5) and their fixed texts.</summary>
public static class RecordSigningCodes
{
    /// <summary>Run 9 R4 (PEN-33, fix C for external_read): a view-only external account takes no signature slot.</summary>
    public const string ExternalReadNoSlot = "external_read_no_slot";

    public const string OutOfOrder = "signature_slot_out_of_order";
    public const string MeaningNotAllowed = "signature_meaning_not_allowed";

    /// <summary>Run 15 R1 (REC-08, F1618): the slot's meaning is a retired (inactive) list value.</summary>
    public const string MeaningRetired = "signature_meaning_retired";

    public const string MeaningListText = "Choose the meaning from the list.";

    public static string MeaningRetiredText(string label) => $"Meaning {label} is retired. Ask an administrator to end this slot rule and add a new one.";
    public const string SeparationOfDuties = "signature_separation_of_duties";
    public const string OverrideNotAllowed = "signature_override_not_allowed";
    public const string OverrideReasonRequired = "signature_override_reason_required";
    public const string IdentityUnverified = "signature_identity_unverified";
    public const string AccountExpired = "signature_account_expired";
    public const string FirstOnlineRequired = "signature_first_online_required";
    public const string OfflineSharedDevice = "signature_offline_shared_device";
    public const string RecordVersionChanged = "record_version_changed";
    public const string SlotRuleInvalid = "slot_rule_invalid";
    public const string ClearanceRequired = "status_clearance_required";
    public const string ClearanceOverrideNotAllowed = "status_clearance_override_not_allowed";
    public const string ClearanceOverrideReasonRequired = "status_clearance_override_reason_required";
    public const string StepUpModeNotSupported = "step_up_mode_not_supported";
    public const string StepUpDraftOpen = "step_up_setting_draft_open";
    public const string SsoPasswordUnavailable = "signature_sso_password_unavailable";
    public const string CertificationTypeUnknown = "certification_type_unknown";

    public const string IdentityUnverifiedText = "Identity verification is required before you can sign this.";
    public const string AccountExpiredText = "Your sign-only access has ended. Ask the administrator who invited you.";
    public const string FirstOnlineText = "The first signing in a session must be made online.";
    public const string OfflineSharedText = "Signing offline is not allowed on a shared device.";
    public const string VersionChangedText = "The record changed since you opened it. Reload it and sign again.";
    public const string SsoPasswordText = "Your account signs in through your company's sign-in service and has no password here, so it cannot give a Part 11 style signature.";
    public const string ProcedureUserText = "You are authorized on this procedure and cannot sign this inspection.";

    /// <summary>Run 12 R3 (S12, SAF-27-AC2): the procedure-user reason sets beyond the authorized employee.</summary>
    public const string WorkOrderAssigneeText = "You used this procedure in the last 12 months and cannot sign this inspection.";

    public const string LockoutApplicantText = "You applied a lock under this procedure in the last 12 months and cannot sign this inspection.";

    public const string RecordCreatorText = "You created this record and cannot sign this slot.";
    public const string PerformerText = "You performed this work and cannot sign this slot.";
    public const string EarlierSignerText = "You signed an earlier slot of this record and cannot sign this one.";
    public const string OverrideNotAllowedText = "This slot does not allow an override of the separation of duties.";
    public const string OverrideReasonText = "Give the reason for the override in at least 10 characters.";

    /// <summary>"Slot n (label, meaning) must be signed first."</summary>
    public static string OutOfOrderText(int slotNo, string label, string meaning) => $"Slot {slotNo} ({label}, {meaning}) must be signed first.";

    /// <summary>"{type label} is required before this status."</summary>
    public static string ClearanceText(string typeLabel) => $"{typeLabel} is required before this status.";
}

/// <summary>The separation-of-duties sets a slot rule may exclude (PEN-26, D11).</summary>
public static class SeparationSets
{
    public const string Performer = "performer";
    public const string EarlierSigner = "earlier_signer";
    public const string ProcedureUser = "procedure_user";

    /// <summary>Run 12 R3 (SAF-26-AC3, M123): the person who created the record (a marker's approver differs from the person who marks).</summary>
    public const string RecordCreator = "record_creator";

    /// <summary>
    /// Run 13b R2 (HR12, RC6, HCF-24; M258): the people who did the repair: the doers of the work orders linked to the record (link kind
    /// work_order, open) and the authors of the record's entries of the kinds its layout names in repairer_entry_kinds (data, never a type in code).
    /// </summary>
    public const string Repairer = "repairer";

    public static readonly string[] All = [Performer, EarlierSigner, ProcedureUser, RecordCreator, Repairer];
}

/// <summary>Run 13b R2 (HR12, RC6): the repairer set of a pack record, one owner of the rule (the slot signing and a module's remote signing path read it).</summary>
public interface IPackRecordRepairers
{
    Task<bool> IsRepairerAsync(Guid packRecordId, Guid userId, CancellationToken ct = default);
}

/// <summary>Verify results (K521): a signature without stored content is never reported verified.</summary>
public static class VerifyResults
{
    public const string Verified = "verified";
    public const string ChangedAfterSigning = "changed_after_signing";
    public const string StoredContentAltered = "stored_content_altered";
    public const string SupersededStoredOnly = "superseded_stored_only";
    public const string ContentNotStored = "content_not_stored";
    // Run 15 R1 (REC-10, PD4): the stored content names another subject than the signature row; the stored content declares a schema this build
    // does not know (never verified); the bulk run's class for an older-version signature of an edited record (counted, never a mismatch, RC16)
    public const string SignatureSubjectMismatch = "signature_subject_mismatch";
    public const string ContentSchemaUnsupported = "content_schema_unsupported";
    public const string SupersededByLaterVersion = "superseded_by_later_version";
    public const string LegacyNotice = "As-signed content not stored (signed before Run 9).";
}

/// <summary>Certification outcomes and subject types (PEN-28).</summary>
public static class CertificationValues
{
    public const string Certified = "certified";
    public const string RepairUnnecessary = "repair_unnecessary";
    public const string NotCertified = "not_certified";
    public static readonly string[] Outcomes = [Certified, RepairUnnecessary, NotCertified];
    public static readonly string[] Clearing = [Certified, RepairUnnecessary];
    public static readonly string[] SubjectTypes = ["asset", "pack_record", "hold"]; // Run 9 R5 (K535): a hold is certified before it is cleared

    /// <summary>The catalog record type of certifications (system-seed.json); its signature level is set like a pack type's (PEN-14).</summary>
    public const string RecordTypeCode = "certification";

    /// <summary>Run 9 R3-FIX2 R3d-1 (M098): one successor per certification (org_id, supersedes_certification_id) where it supersedes one (23505 -> 409).</summary>
    public const string SupersedesUnique = "ux_certification_supersedes";
}

// ---------- requests and views ----------

/// <summary>POST /pack-records/{id}/signatures (Q2). Never printed (it carries the typed factors).</summary>
public sealed record SignRecordSlot(int? SlotNo, int? RecordVersion, string? Meaning, string? Password, string? SecondFactorCode, string? Credential = null,
    string? SecondFactor = null, bool? CapturedOffline = null, DateTimeOffset? ClientTime = null, string? DeviceId = null, string? OverrideReason = null,
    string? QualificationAckReason = null, string? Pin = null,
    System.Text.Json.JsonElement? SignerUserId = null, System.Text.Json.JsonElement? Signer = null, System.Text.Json.JsonElement? OnBehalfOf = null)
{
    // Run 15 R2 (REC-19-AC2): SignerUserId, Signer and OnBehalfOf are read only to refuse them (422 naming the field): the signer is the session owner
    public override string ToString() => $"SignRecordSlot {{ SlotNo = {SlotNo}, RecordVersion = {RecordVersion} }}";
}

public sealed record RecordSignatureView(Guid Id, int? SlotNo, Guid SignerUserId, string SignerName, string Meaning, string? MeaningLabel, DateTimeOffset SignedAt,
    DateTimeOffset? ClientTime, bool CapturedOffline, int RecordVersion, string HashAlg, string HashPrefix, string Level, string AuthMethod, Guid? SessionId,
    string? OverrideReason, Guid? PackRecordId, Guid? CertificationId)
{
    /// <summary>Run 15 R1 (REC-05, RC12): true when <see cref="MeaningLabel"/> is the label stored at signing; false for a row signed before M264 (the live label).</summary>
    public bool MeaningLabelSnapshot { get; init; }

    /// <summary>Run 15 R7 (FDA-36, D6): the warnings shown with a signature that went on (a warn-only qualification gap), null when none.</summary>
    public IReadOnlyList<string>? Warnings { get; init; }

    /// <summary>Run 15 R1 (REC-02): the pack content version in force when the signature was made (null before M264 or for a core subject with the pack off).</summary>
    public Guid? ContentVersionId { get; init; }

    /// <summary>Run 15 R4 (REC-50, RC11): the subject kind (pack_record, pack_record_addendum, ...).</summary>
    public string? SubjectKind { get; init; }

    /// <summary>Run 15 R4 (REC-50, RC11): the addendum a signed-addendum signature names (null otherwise).</summary>
    public Guid? PackRecordAddendumId { get; init; }
}

/// <summary>A slot of a record now (PEN-20, PEN-24): its state, whether its rule allows an override, the label of its meaning and the signatures given in it.</summary>
public sealed record SlotStateView(int SlotNo, string Label, string Meaning, bool Required, string SignerMode, int? MinSigners, string State, string? Reason,
    bool AllowOverride, string? MeaningLabel, IReadOnlyList<SlotSignatureView> Signatures)
{
    /// <summary>Run 15 R2 (REC-27, contract C5): whether the caller may sign the slot now (the sign verb at the record's site and, for a slot
    /// with slot_templates, one of its templates by assignment there).</summary>
    public bool CallerMaySign { get; init; }

    /// <summary>Run 15 R2 (REC-27): the role template codes the slot needs (empty when the layout names none).</summary>
    public IReadOnlyList<string> RequiredTemplates { get; init; } = [];
}

/// <summary>A signature already given in a slot (the signer's printed name and the server time of signing).</summary>
public sealed record SlotSignatureView(string SignerName, DateTimeOffset SignedAt)
{
    /// <summary>Run 15 R1 (REC-05): the meaning label stored with the signature (the live label for a row signed before M264).</summary>
    public string? MeaningLabel { get; init; }
}

public sealed record PendingSignerView(int SlotNo, Guid UserId, string Name, string State, DateTimeOffset? SignedAt, Guid? AssignmentId);

public sealed record AssignSlot(int? SlotNo, Guid? UserId);

public sealed record WithdrawAssignment(string? Reason);

public sealed record SlotAssignmentView(Guid Id, Guid PackRecordId, int SlotNo, Guid UserId, string? UserName, DateTimeOffset AssignedAt, DateTimeOffset? WithdrawnAt,
    string? WithdrawReason);

public sealed record SlotRuleView(Guid Id, string RecordTypeCode, int SlotNo, string Label, string Meaning, string SignerRole, bool Required, string SignerMode,
    int? MinSigners, IReadOnlyList<string> ExcludedSets, string? ProcedureRefField, bool AllowOverride, bool RequireIdentityAttestation, int? SignOnlyMaxDays,
    DateOnly EffectiveFrom);

public sealed record DraftStepUpSetting(string? RecordTypeCode, Guid? RecordTypeId, string? StepUpMode, DateOnly? EffectiveFrom, string? Reason);

public sealed record WithdrawStepUpSetting(string? Reason);

public sealed record StepUpSettingView(Guid Id, Guid RecordTypeId, string RecordTypeCode, string StepUpMode, string Status, DateOnly EffectiveFrom, string Reason,
    Guid DraftedBy, Guid? ApprovedBy, DateTimeOffset? ApprovedAt, DateTimeOffset? WithdrawnAt, string? WithdrawReason);

public sealed record RecordProcedureAuthorization(string? ProcedureRef, Guid? UserId, string? Basis, DateOnly? EffectiveFrom);

public sealed record EndProcedureAuthorization(DateOnly? EffectiveTo);

public sealed record ProcedureAuthorizationView(Guid Id, string ProcedureRef, Guid UserId, string? UserName, string Basis, DateOnly EffectiveFrom, DateOnly? EffectiveTo);

/// <summary>POST /certifications (Q7). Never printed (it carries the typed factors).</summary>
public sealed record CreateCertification(string? CertificationTypeCode, string? Outcome, string? SubjectType, Guid? SubjectId, string? Reason, Guid? SupersedesId,
    string? Password, string? SecondFactorCode, string? Credential = null, string? SecondFactor = null)
{
    public override string ToString() => $"CreateCertification {{ Type = {CertificationTypeCode}, Outcome = {Outcome} }}";
}

public sealed record CertificationView(Guid Id, string CertificationTypeCode, string CertificationTypeLabel, string Outcome, string SubjectType, Guid SubjectId, Guid SiteId,
    string? Reason, Guid CertifierUserId, string? CertifierName, DateTimeOffset CertifiedAt, Guid? SupersedesId, RecordSignatureView? Signature);

public sealed record ClearanceRuleView(Guid Id, string RecordTypeCode, string StatusCode, string CertificationTypeCode, string? TemplateCode, bool AllowOverride,
    DateOnly EffectiveFrom);

/// <summary>GET /signature-policy for a pack record slot (Q5): what the dialog asks now (K523: stepUpMode, firstInSession, componentsRequired).</summary>
public sealed record RecordSignaturePolicyView(string Level, string DeviceClass, IReadOnlyList<string> Requires, string StepUpMode, bool FirstInSession, int ComponentsRequired,
    bool SignOnly, int? SlotNo, string? SlotMeaning)
{
    /// <summary>Run 15 R1 (REC-09, spec Pack D R1 4.6): the caller's full name now, recorded as the printed name when the signature is made.</summary>
    public string? SignerName { get; init; }

    public int? RecordVersion { get; init; }

    public string? RecordTitle { get; init; }

    /// <summary>What one signature signs (never a field value).</summary>
    public SigningContentSummaryView? ContentSummary { get; init; }

    /// <summary>The signing statement in force (a supplied text only; null when only a placeholder is in force).</summary>
    public SigningStatementView? Statement { get; init; }

    /// <summary>The active values of the Signature meaning list.</summary>
    public IReadOnlyList<SigningMeaningView> Meanings { get; init; } = [];
}

/// <summary>Run 15 R1 (REC-09): the summary of what a signature covers: the record type label, the status, the count of fields and of entries signed.</summary>
public sealed record SigningContentSummaryView(string RecordType, string RecordTypeLabel, string Status, int FieldCount, int EntryCount);

/// <summary>Run 15 R1 (REC-08, REC-09): an active value of the Signature meaning list.</summary>
public sealed record SigningMeaningView(string Code, string Label);

public sealed record VerifyResultView(Guid SignatureId, string Result, string Hash, string HashAlg, int? RecordVersion);

public sealed record AsSignedView(Guid SignatureId, System.Text.Json.JsonElement? SignedContent, int? RecordVersion, string HashAlg, string? Notice);

/// <summary>Run 13 R2 (FL8; contract 5, 8): the refusal codes of a PIN signature.</summary>
public static class PackPinCodes
{
    /// <summary>403: a shared-device (badge) session signs with the signer's own PIN.</summary>
    public const string PinRequired = "pin_required";

    /// <summary>403: the PIN is not the signer's own (a wrong one counts toward the badge lockout).</summary>
    public const string PinInvalid = "pin_invalid";

    /// <summary>422: a PIN sent for a slot whose rule does not allow one.</summary>
    public const string PinNotAllowed = "pin_not_allowed";

    /// <summary>The words that name who resets a locked PIN (the start screen and the locked refusal).</summary>
    public const string AskAdministrator = "Ask an administrator to reset your PIN";
}

/// <summary>Run 13 R2 (FLT-28, FLT-29; contract 5): the refusal codes of a certification decided by a certification policy.</summary>
public static class PackCertificationCodes
{
    /// <summary>409: a certification of an irreversible type is never superseded or reversed (the original is kept).</summary>
    public const string Irreversible = "certification_irreversible";
    public const string IrreversibleText = "A certification of this type is final: it is never superseded or reversed. Add a dated addendum to the report to correct the record.";

    /// <summary>409: "certified" needs every linked work order completed (the body names the order and its status).</summary>
    public const string WorkOrderNotCompleted = "certification_work_order_not_completed";

    /// <summary>403: the certifier is in a separation set of the type (the reporting driver, the repairing technician, the first certifier).</summary>
    public const string Separation = "certification_separation";

    /// <summary>422: the outcome needs a reason (repair_unnecessary).</summary>
    public const string ReasonRequired = "reason_required";
}
