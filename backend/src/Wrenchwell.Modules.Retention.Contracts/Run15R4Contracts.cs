using System.Text.Json;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Retention.Contracts;

/// <summary>
/// Run 15 R4 (REC-48, PD19, RS-1; spec Pack D R4 4.2 item 4): the written policy gate at every point where a Part 11 style signature is about to
/// be created (slot and record-level pack signatures, work order closeout signatures). The pack must be on at the site and the protected setting
/// regulated_records.policy_ack_block on (default); a person without an acknowledgment of the revision in force of each policy document is
/// answered 409 policy_ack_required with documents[{documentId, title, revisionNo}]. No policy in force: no gate. Read only (the caller audits).
/// </summary>
public interface IPolicyAckGate
{
    /// <summary>The refusal to answer, or null when the signing may proceed.</summary>
    Task<CodedException?> RefusalAsync(Guid userId, Guid siteId, string level, CancellationToken ct = default);
}

/// <summary>
/// Run 15 G4 (CSE-1; PD13, PD14, REC-25-AC4, REC-52): the ONE shared signer check of every Part 11 signing path (pack record slot, record-level
/// and addendum signatures, procedure header approval, permit slots and cancel factors, certifications, the DVIR review, work-order step and
/// closeout signatures). At part11 only, while the regulated records pack is on at the site: a signer without an unrevoked identity attestation
/// is refused 403 signature_identity_unverified; then a sign-only (external) account is refused 403 external_signer_part11_refused unless the
/// protected setting allows it. Read only and before the ceremony (never a failed attempt); the caller writes the required refusal row (F1620).
/// The structural test Run15G4CseStructuralTests lists every caller of the ceremony and fails when one does not call this check.
/// </summary>
public interface IPart11SignerChecks
{
    Task EnsureSignerAsync(string level, Guid siteId, CancellationToken ct = default);
}

/// <summary>Run 15 R4 (REC-48): the refusal codes of the acknowledgment route and of the gate.</summary>
public static class PolicyAckCodes
{
    public const string Required = "policy_ack_required";
    public const string RequiredText = "Read and acknowledge the current revision of the e-signature policy before you sign.";
    public const string AlreadyAcknowledged = "already_acknowledged";
    public const string AlreadyAcknowledgedText = "You have already acknowledged this revision.";
    public const string RevisionNotCurrent = "policy_ack_revision_not_current";
    public const string RevisionNotCurrentText = "This is not the revision in force. Acknowledge the revision in force.";
    public const string FileChanged = "policy_ack_file_changed";
    public const string FileChangedText = "The file you read is not the file stored for this revision. Open the revision again.";
    public const string SharedDevice = "policy_ack_shared_device";
    public const string SharedDeviceText = "Acknowledge the policy on your own device, signed in as yourself.";
    public const string ConfirmRequired = "policy_ack_confirm_required";
    public const string ConfirmRequiredText = "Tick the confirmation that you have read the revision.";

    /// <summary>The acknowledgment screen line (a UI string, never statement text).</summary>
    public static string ReadLine(int revisionNo, string title) => $"I have read revision {revisionNo} of {title}.";
}

/// <summary>POST /regulated-records/policy-acknowledgments.</summary>
public sealed record AcknowledgePolicy(Guid? DocumentId, int? RevisionNo, string? FileSha256, bool? Confirm);

/// <summary>The 201 answer of an acknowledgment.</summary>
public sealed record PolicyAcknowledgmentView(Guid Id, Guid UserId, Guid DocumentId, int RevisionNo, DateTimeOffset AcknowledgedAt, string FileSha256, Guid? SessionId)
{
    public string? DocumentTitle { get; init; }

    public string? SignerNamePrinted { get; init; }
}

/// <summary>GET /regulated-records/policy-acknowledgments/pending: one policy revision the caller must (in_force) or will (upcoming) acknowledge.</summary>
public sealed record PendingPolicyView(Guid DocumentId, string Title, int RevisionNo, DateOnly? EffectiveOn, bool Blocking, string State)
{
    /// <summary>The acknowledgment screen line.</summary>
    public string ReadLine => PolicyAckCodes.ReadLine(RevisionNo, Title);

    /// <summary>The stored file hash of the revision (the screen's fallback when the browser cannot hash the file it showed).</summary>
    public string? FileSha256 { get; init; }
}

/// <summary>Run 15 R4 (REC-52, RC4; spec Pack D R4 3.5, 4.6 item 3): the label of a register document linked as an outside signature scan.</summary>
public static class PackOutsideSignatureLabel
{
    /// <summary>The link role of a contractor's paper signature scan.</summary>
    public const string Role = "outside_signature_scan";

    /// <summary>The layout key that names the label.</summary>
    public const string LayoutKey = "outside_signature_label";

    /// <summary>The default label (a negation, never a claim).</summary>
    public const string Default = "Attached scan of a signature made outside this system. Not an electronic signature under this pack.";

    /// <summary>The layout string when it has text, else <see cref="Default"/>.</summary>
    public static string For(string? layoutLabel) => string.IsNullOrWhiteSpace(layoutLabel) ? Default : layoutLabel.Trim();
}

/// <summary>Run 15 R4 (REC-50, RC11; spec Pack D R4 4.4 item 5): the signed pack addendum.</summary>
public static class PackAddendumSignatures
{
    public const string Signed = "records.packaddendum.signed";
    public const string Required = "addendum_signature_required";
    public const string RequiredText = "This record type needs a signed addendum. Give your password and authenticator code.";

    /// <summary>The layout key of a record type whose addenda are signed: {required: true, meaning: code}.</summary>
    public const string LayoutKey = "addendum_signature";

    /// <summary>The content schema of an addendum signature (a frozen addendum row; never the record's own content).</summary>
    public const string ContentSchema = "addendum_v1";

    /// <summary>The subject key inside the addendum content.</summary>
    public const string SubjectKey = "addendum_id";

    /// <summary>
    /// The addendum_v1 content: addendum_id, content_schema, field_code, kind, new_value, old_value, pack_record_id, reason, record_version, seq,
    /// site_id (the stored JSON text of the old and new values as written).
    /// </summary>
    public static JsonElement Content(Guid addendumId, Guid packRecordId, Guid siteId, int seq, string kind, string? fieldCode, string? oldValue, string? newValue, string reason,
        int recordVersion) =>
        JsonSerializer.SerializeToElement(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["addendum_id"] = addendumId, ["content_schema"] = ContentSchema, ["field_code"] = fieldCode, ["kind"] = kind, ["new_value"] = newValue, ["old_value"] = oldValue,
            ["pack_record_id"] = packRecordId, ["reason"] = reason, ["record_version"] = recordVersion, ["seq"] = seq, ["site_id"] = siteId,
        });
}

/// <summary>Run 15 R4 (REC-52, RC4): one register document linked to a pack record as an outside signature scan, with its fixed label.</summary>
public sealed record PackOutsideSignatureView(Guid LinkId, Guid DocumentId, string? DocumentTitle, string Label, DateTimeOffset LinkedAt);
