using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Wrenchwell.Modules.Work.Contracts;

// ---------- Run 9 R5 permit engine (PEN-34; D15; forks K532, K533, K545; M099) ----------

/// <summary>The R5 permit audit events (three segments; docs/audit/event-catalog.md). The Run 3 events (added, cancelled, expired) stay in <see cref="SignatureEvents"/>.</summary>
public static class PermitR5Events
{
    public const string VersionDrafted = "checklists.permittemplateversion.drafted";
    public const string VersionUpdated = "checklists.permittemplateversion.updated";
    public const string VersionPublished = "checklists.permittemplateversion.published";
    public const string VersionRetired = "checklists.permittemplateversion.retired";
    public const string HardStopChanged = "checklists.permittemplate.hard_stop_changed";
    public const string PermitUpdated = "workorders.permit.updated";
    public const string SlotSigned = "workorders.permit.slot_signed";
    public const string Activated = "workorders.permit.activated";
    public const string Linked = "workorders.permit.linked";
    public const string LinkEnded = "workorders.permit.link_ended";
    public const string CancelledEarly = "workorders.permit.cancelled_early";
    public const string ReminderSent = "workorders.permit.reminder_sent";
}

public static class PermitR5EntityTypes
{
    public const string Version = "permit_template_version";
    public const string Link = "permit_link";
    public const string DocumentPin = "document_pin";
}

/// <summary>The R5 permit refusal codes.</summary>
public static class PermitR5Codes
{
    public const string VersionFrozen = "permit_template_version_frozen";
    public const string VersionNotPublished = "permit_template_version_not_published";
    public const string SlotOrder = "permit_slot_order";
    public const string SlotAlreadySigned = "permit_slot_already_signed";
    public const string SlotSameSigner = "permit_slot_same_signer";
    public const string SlotUnknown = "permit_slot_unknown";
    public const string NotPending = "permit_not_signable";
    public const string MinimumWait = "permit_minimum_wait_not_reached";
    public const string SubjectNotFound = "permit_subject_not_found";
    public const string LinkExists = "permit_link_exists";
    public const string SignedFieldsFrozen = "permit_signed_fields_frozen";
    public const string PinExists = "document_pin_exists";
    public const string PinNoApprovedRevision = "document_no_approved_revision";

    /// <summary>Run 9 Gate 4 H1: a work-order permit of a template with a published version is entered under that version (422).</summary>
    public const string VersionRequired = "permit_version_required";

    /// <summary>Run 9 Gate 4 H8 (K762): a legally required permit item stays on the safety panel and stays required (409).</summary>
    public const string ItemLegallyRequired = "permit_item_legally_required";
}

/// <summary>Notification types of the R5 permit engine (seeded in system-seed.json).</summary>
public static class PermitR5NoticeTypes
{
    public const string Expiring = "work_order_permit_expiring";
}

/// <summary>A field of a permit template version (fields schema): key, label, type text|number|date|choice, required, choices (choice only).</summary>
/// <remarks>
/// Run 12 R2 (QA skeleton, spec R2 2.2, S17 b c e): the fields schema JSON gains post_sign (written after the first slot signature only as an
/// append-only permit_field_entry), locked (a pack template keeps it in every later version), required_when ({field_key, equals | in[]}),
/// role_code (person kind: the named user holds that role at the site), counts_entrants and the starter label; kinds datetime and person.
/// </remarks>
public sealed record PermitFieldDef(string? Key, string? Label, string? Type, bool? Required, IReadOnlyList<string>? Choices = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? PostSign = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Locked = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonObject? RequiredWhen = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RoleCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? CountsEntrants = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StarterLabel = null);

/// <summary>A signer slot of a permit template version: number, meaning, the signer's role and whether it is required for activation.</summary>
/// <remarks>Run 12 R2 (QA skeleton, S17e): role_code (held by the signer at the site, a role template code) and signer_field (the person field naming the signer).</remarks>
public sealed record PermitSlotDef(int? SlotNo, string? Meaning, string? SignerRole, bool? Required,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RoleCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SignerField = null);

/// <summary>POST /checklists/permit-templates/{id}/versions and PUT /checklists/permit-template-versions/{id} (T2).</summary>
/// <remarks>
/// Run 12 R2 (spec R2 2.2, S17 d f h m, S18, S34): the draft also carries the anchor field, the minimum-wait condition, the cancel signer role,
/// whether the planner must give a duration, the offline-start data (F510 minutes), retention in days (S34) and the program review months.
/// </remarks>
public sealed record SavePermitTemplateVersion(IReadOnlyList<PermitFieldDef>? FieldsSchema, IReadOnlyList<PermitSlotDef>? SignerSlots, int? MaxDurationMinutes,
    int? MinWaitMinutes, string? EarlyClose, bool? CancelRequiresSignature, IReadOnlyList<int>? ReminderLeadMinutes, int? RetentionMonths, int? RowVersion = null,
    string? AnchorField = null, JsonObject? MinWaitCondition = null, string? CancelSignerRole = null, bool? DurationRequired = null, bool? OfflineStartAllowed = null,
    int? OfflineStalenessMinutes = null, string? OfflineReason = null, int? RetentionDays = null, int? ProgramReviewMonths = null);

/// <summary>Run 12 R2 (SAF-01 AC2): POST /checklists/permit-template-versions/{id}/publish {effectiveFrom} (null = the publish day, the site-local IClock day).</summary>
public sealed record PublishPermitTemplateVersion(DateOnly? EffectiveFrom);

public sealed record RetirePermitTemplateVersion(string? Reason);

public sealed record PermitTemplateVersionView(Guid Id, Guid PermitTemplateId, int VersionNo, string State, bool? HardStop, IReadOnlyList<PermitFieldDef> FieldsSchema,
    IReadOnlyList<PermitSlotDef> SignerSlots, int MaxDurationMinutes, int? MinWaitMinutes, string? EarlyClose, bool CancelRequiresSignature,
    IReadOnlyList<int> ReminderLeadMinutes, int? RetentionMonths, DateTimeOffset? PublishedAt, DateTimeOffset? RetiredAt, int RowVersion,
    DateOnly? EffectiveFrom = null, string? AnchorField = null, JsonObject? MinWaitCondition = null, string? CancelSignerRole = null, bool DurationRequired = false,
    bool OfflineStartAllowed = false, int? OfflineStalenessMinutes = null, string? OfflineReason = null, int? RetentionDays = null, int? ProgramReviewMonths = null);

/// <summary>GET /checklists/permit-templates/{id} with its versions (newest first).</summary>
public sealed record PermitTemplateDetailView(Guid Id, string Name, bool LegallyRequired, int? ValidityHours, bool RequiresNumber, bool Active, Guid? PackId,
    DateTimeOffset? RetiredAt, int RowVersion, IReadOnlyList<PermitTemplateVersionView> Versions);

/// <summary>POST /permits (D15): a permit on an asset or a location node, without a work order.</summary>
/// <remarks>Run 12 R2 (S17 h j): or a selector group (templateGroup) whose template the subject's pack flag picks; the planner's duration in minutes.</remarks>
public sealed record CreateSubjectPermit(Guid? Id, Guid? PermitTemplateVersionId, string? SubjectKind, Guid? SubjectId, string? PermitNumber, JsonObject? FieldValues,
    string? TemplateGroup = null, int? RequestedDurationMinutes = null);

/// <summary>PUT /permits/{id}: the field values of a pending or current permit.</summary>
/// <remarks>Run 12 R2 (S17h): the requested duration changes before activation only (409 permit_duration_fixed after).</remarks>
public sealed record UpdatePermitFields(JsonObject? FieldValues, int? RowVersion, int? RequestedDurationMinutes = null);

/// <remarks>
/// Run 9 Gate 4 S7 and review R1-2 (K769): <c>RowVersion</c> is the permit's row version the signer read and is required: missing answers 422
/// (field rowVersion), a stale one 409 record_version_changed.
/// </remarks>
public sealed record SignPermitSlot(string? Password, string? SecondFactorCode, int? RowVersion, string? Credential = null, string? SecondFactor = null,
    string? QualificationAckReason = null)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15).</summary>
    public override string ToString() => nameof(SignPermitSlot);
}

/// <summary>POST /permits/{id}/cancel; the factors only when the version asks for a signed cancellation.</summary>
/// <remarks>
/// Run 12 R2 (S17 c f g; spec 3.3): the at-cancel entries (problems noted, required post-sign fields), a decision per open depends_on child, and
/// the override reason of a permits.administer cancel.
/// </remarks>
public sealed record CancelPermit(string? Reason, string? Password = null, string? SecondFactorCode = null, string? Credential = null, string? SecondFactor = null,
    IReadOnlyList<AddPermitEntry>? Entries = null, IReadOnlyList<PermitChildDecision>? ChildDecisions = null, string? OverrideReason = null)
{
    /// <summary>Never printed: a record's generated ToString would include the secret members (Run 7 CO-R7-15).</summary>
    public override string ToString() => nameof(CancelPermit);
}

/// <summary>POST /permits/{id}/links.</summary>
public sealed record AddPermitLink(string? TargetKind, Guid? TargetId, string? LinkKind);

public sealed record PermitLinkView(Guid Id, string TargetKind, Guid TargetId, string LinkKind, DateTimeOffset CreatedAt, DateTimeOffset? EndedAt);

public sealed record PermitSlotStateView(int SlotNo, string Meaning, string? SignerRole, bool Required, Guid? SignedByUserId, string? SignedByName, DateTimeOffset? SignedAt,
    Guid? SignatureId);

/// <summary>GET /permits/{id} (T3).</summary>
public sealed record PermitDetailView(Guid Id, string Status, bool Current, Guid PermitTemplateId, string Name, Guid? PermitTemplateVersionId, int? VersionNo,
    int? MaxDurationMinutes, int? MinWaitMinutes, string? EarlyClose, IReadOnlyList<PermitFieldDef> FieldsSchema, IReadOnlyList<PermitSlotDef> SignerSlots,
    IReadOnlyList<PermitSlotStateView> Slots, JsonObject? FieldValues, string? PermitNumber, DateTimeOffset? IssuedAt, DateTimeOffset? ExpiresAt, DateTimeOffset? ExpiredAt,
    DateTimeOffset? CancelledAt, string? CancelReason, Guid? WorkOrderId, string? SubjectKind, Guid? SubjectId, Guid SiteId, bool HardStop, Guid EnteredBy,
    IReadOnlyList<PermitLinkView> Links, int RowVersion, int? RequestedDurationMinutes = null, Guid? DurationSetBy = null,
    IReadOnlyList<PermitEntryView>? Entries = null, IReadOnlyList<PermitChildView>? Children = null, string? CancelAuthorityBasis = null, string? TemplateCode = null);

/// <remarks>
/// Run 12 R2c (QA skeleton, SAF-52, S17m, F510): the item adds the version's offline data - OfflineAllowed (offline_start_allowed) and
/// StalenessMinutes (offline_staleness_minutes of the version, else the organization rule permit_status_staleness_minutes).
/// </remarks>
public sealed record PermitStatusItem(Guid PermitId, string Name, string? PermitNumber, string Status, DateTimeOffset? ExpiresAt, bool HardStop, bool Current)
{
    public bool OfflineAllowed { get; init; }

    public int? StalenessMinutes { get; init; }
}

/// <summary>GET /permits/status (T5, PD4): the server's permit status with the instant it was read and how long it counts as verified.</summary>
public sealed record PermitStatusView(DateTimeOffset AsOf, DateTimeOffset VerifiedUntil, int StalenessMinutes, IReadOnlyList<PermitStatusItem> Items);

/// <summary>POST /work-orders/{id}/documents (D16, PEN-35-AC1): pin the document's current approved revision.</summary>
public sealed record PinDocument(Guid? DocumentId);

public sealed record DocumentPinCreated(Guid Id, Guid DocumentId, Guid DocumentRevisionId, int RevisionNo);

public sealed record DocumentPinView(Guid PinId, Guid DocumentId, string Title, Guid DocumentRevisionId, int RevisionNo, Guid FileObjectId, string? ApproverName,
    DateTimeOffset? ApprovedAt, DateOnly? EffectiveDate, int? LatestApprovedRevisionNo, bool NewerRevisionExists, DateTimeOffset PinnedAt, string? PinnedByName,
    DateTimeOffset? ReleasedAt, string? ReleasedReason);

public sealed record DocumentPinsView(Guid WorkOrderId, IReadOnlyList<DocumentPinView> Items);

public sealed record ReleaseDocumentPin(string? Reason);

/// <summary>
/// Run 9 R5 (PEN-34-AC5): the port through which a permit slot is signed on the R3 record signature path (app.record_signature, subject kind
/// work_order_permit): the signing ceremony checks the factors (a person; password and second factor), and the signature row with its stored
/// content is written in the caller's transaction. Implemented by the records module (RecordSigningCore). A failed ceremony throws its refusal.
/// </summary>
public interface IPermitSignaturePort
{
    /// <remarks>Run 9 Gate 4 S7: <paramref name="recordVersion"/> is the permit's row version signed (stored as record_signature.record_version).</remarks>
    Task<PermitSignatureResult> SignSlotAsync(Guid permitId, int slotNo, string meaning, Guid siteId, string? password, string? secondFactorCode,
        System.Text.Json.JsonElement content, int recordVersion, CancellationToken ct);

    /// <summary>The ceremony only (a signed cancellation, K-fork): no signature row is stored.</summary>
    Task VerifyFactorsAsync(Guid permitId, Guid siteId, string? password, string? secondFactorCode, CancellationToken ct);
}

/// <summary>
/// Run 9 Gate 4 S7: the content of a permit slot as signed (RFC 8785 canonical JSON is hashed), one builder for the signing (the permit service)
/// and the verify of a permit signature (the records module rebuilds it from the live permit row, so a changed permit reads changed_after_signing).
/// </summary>
public static class PermitSignedContent
{
    public static System.Text.Json.JsonElement Build(string? fieldValuesJson, string? meaning, Guid permitId, string? permitNumber, Guid templateId, Guid? versionId,
        string? signerRole, int slotNo, Guid? subjectId, string? subjectKind, Guid? workOrderId) =>
        System.Text.Json.JsonSerializer.SerializeToElement(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["field_values"] = fieldValuesJson is null ? null : JsonNode.Parse(fieldValuesJson) as JsonObject, ["meaning"] = meaning, ["permit_id"] = permitId,
            ["permit_number"] = permitNumber, ["permit_template_id"] = templateId, ["permit_template_version_id"] = versionId, ["signer_role"] = signerRole,
            ["slot_no"] = slotNo, ["subject_id"] = subjectId, ["subject_kind"] = subjectKind, ["work_order_id"] = workOrderId,
        });
}

public sealed record PermitSignatureResult(Guid SignatureId, Guid SignerUserId, string SignerName, DateTimeOffset SignedAt, string Level, string AuthMethod);
