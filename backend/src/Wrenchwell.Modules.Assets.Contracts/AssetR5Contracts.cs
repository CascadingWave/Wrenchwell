namespace Wrenchwell.Modules.Assets.Contracts;

// ---------- Run 9 R5 (PEN-35 to PEN-38, PEN-31-AC8/AC9; D16, D17; forks K535 to K537; M099) ----------

/// <summary>The R5 audit events of documents, the controlled register and holds (three segments; docs/audit/event-catalog.md).</summary>
public static class AssetR5Events
{
    public const string RevisionDrafted = "assets.documentrevision.drafted";
    public const string RevisionApproved = "assets.documentrevision.approved";
    public const string RevisionSuperseded = "assets.documentrevision.superseded";

    /// <summary>Run 15 R3 (REC-46, PD20): one row per download of a register (controlled) document, written before the bytes (pack regulated_records on).</summary>
    public const string RevisionDownloaded = "assets.documentrevision.downloaded";
    public const string LinkAdded = "assets.documentlink.added";
    public const string LinkEnded = "assets.documentlink.ended";
    public const string PinCreated = "assets.documentpin.created";
    public const string PinReleased = "assets.documentpin.released";
    public const string ApprovalSettingChanged = "assets.document.approval_setting_changed";
    public const string RegisterRegistered = "assets.controlleddocument.registered";
    public const string RegisterReviewed = "assets.controlleddocument.reviewed";
    public const string RegisterRetired = "assets.controlleddocument.retired";
    public const string RegisterOwnerChanged = "assets.controlleddocument.owner_changed";
    public const string RegisterReminderSent = "assets.controlleddocument.review_reminder_sent";
    public const string HoldPlaced = "assets.hold.placed";
    public const string HoldUpdated = "assets.hold.updated";
    public const string HoldRestored = "assets.hold.restored";
    public const string HoldCleared = "assets.hold.cleared";
    public const string HoldClearedWithOverride = "assets.hold.cleared_with_override";
    public const string HoldDowntimeMarked = "assets.hold.downtime_marked";
    public const string HoldReviewAcknowledged = "assets.hold.review_acknowledged";
}

/// <summary>Entity types of the R5 audit events.</summary>
public static class AssetR5EntityTypes
{
    public const string Document = "document";
    public const string DocumentRevision = "document_revision";
    public const string DocumentLink = "document_link";
    public const string DocumentPin = "document_pin";
    public const string ControlledDocument = "controlled_document";
    public const string Hold = "hold";
}

/// <summary>The R5 refusal codes.</summary>
public static class AssetR5Codes
{
    /// <summary>Run 14 R3 (spec 2.4): a status change the class guards with a confirmation was sent without it (422).</summary>
    public const string StatusConfirmationRequired = "status_confirmation_required";

    public const string ConcurrentUpdate = "concurrent_update"; // R5-FIX R5-8: a stale review (409)
    public const string ApproverMustDiffer = "document_approver_must_differ";
    public const string AlreadyApproved = "document_revision_already_approved";
    public const string RevisionNotDraft = "document_revision_not_draft";
    public const string LinkExists = "document_link_exists";
    public const string LinkTargetNotFound = "document_link_target_not_found";
    public const string OwnerRequired = "controlled_document_owner_required";
    public const string RegisterRetired = "controlled_document_retired";
    public const string HoldTargetNotFound = "hold_target_not_found";
    public const string CertificationRequired = "hold_clearance_certification_required";
    public const string OverrideNotAllowed = "hold_clearance_override_not_allowed";
    public const string AlreadyCleared = "hold_already_cleared";
    public const string NotRestored = "hold_not_restored";
    public const string HoldNotActive = "hold_not_active";
    public const string PersonOnly = "person_only";
    public const string MothballIntervalRequired = "mothball_interval_required";
    public const string TransitionNotAllowed = "asset_status_transition_not_allowed";
}

/// <summary>Notification types of R5 (seeded in system-seed.json).</summary>
public static class AssetR5NoticeTypes
{
    public const string ReviewDue = "controlled_document_review_due";
}

// ---------- documents (PEN-35, D16) ----------

/// <summary>GET /documents/{id}: one revision. <see cref="ApprovedByName"/> null with <see cref="ApprovedByUserId"/> null = a legacy revision (no approver recorded).</summary>
public sealed record DocumentRevisionStateView(Guid Id, int RevisionNo, string State, Guid? ApprovedByUserId, string? ApprovedByName, DateTimeOffset? ApprovedAt,
    DateOnly? EffectiveDate, DateTimeOffset? SupersededAt, Guid FileObjectId, string FileName, Guid UploadedByUserId, string UploadedByName, DateTimeOffset UploadedAt,
    string? RevisionNote);

/// <summary>GET /documents/{id} (T6).</summary>
public sealed record DocumentDetailView(Guid Id, string Title, string OwnerKind, Guid? AssetId, Guid? AssetClassId, Guid? ControlledDocumentId, string Status,
    bool ApprovalRequired, int? CurrentRevisionNo, IReadOnlyList<DocumentRevisionStateView> Revisions, IReadOnlyList<DocumentLinkView> Links, bool CanApprove, int RowVersion);

/// <summary>PUT /documents/{id}/approval.</summary>
public sealed record SetDocumentApproval(bool? ApprovalRequired, string? Reason, int? RowVersion);

/// <summary>POST /documents/{id}/links. Run 12 R1d (SAF-17): an optional link type (common or specific) and location text (1 to 200), write-once.</summary>
public sealed record AddDocumentLink(string? TargetKind, Guid? TargetId, string? LinkType = null, string? LocationText = null);

public sealed record DocumentLinkView(Guid Id, Guid DocumentId, string TargetKind, Guid TargetId, string? TargetLabel, DateTimeOffset CreatedAt, string? CreatedByName,
    DateTimeOffset? EndedAt, string? EndedByName, string? LinkType = null, string? LocationText = null);

/// <summary>GET /locations/{id}/documents: the documents linked to a location (open links).</summary>
public sealed record LocationDocumentsView(Guid LocationId, IReadOnlyList<DocumentRow> Items);

// ---------- the controlled register (PEN-36, D16) ----------

public sealed record NewControlledDocument(string? Title, Guid? DocumentTypeValueId, Guid? SiteId, Guid? OwnerUserId, int? ReviewIntervalMonths, DateOnly? ReviewDueOn,
    string? Description, DateOnly? EffectiveDate);

public sealed record ControlledDocumentView(Guid Id, Guid DocumentId, string Title, Guid DocumentTypeValueId, string? DocumentTypeLabel, Guid? SiteId, string? SiteName,
    Guid OwnerUserId, string? OwnerName, int ReviewIntervalMonths, DateOnly ReviewDueOn, DateOnly? LastReviewedOn, string Status, bool Overdue, int? CurrentRevisionNo,
    DateTimeOffset? RetiredAt, int RowVersion);

/// <remarks>R5-FIX R5-8: rowVersion is required (stale: 409 concurrent_update); a date before the last review is refused 422.</remarks>
public sealed record ReviewControlledDocument(DateOnly? ReviewedOn, int? RowVersion = null);

public sealed record RetireControlledDocument(string? Reason);

public sealed record ChangeControlledDocumentOwner(Guid? OwnerUserId, int? RowVersion);

// ---------- holds (PEN-37, D17, K535) ----------

/// <summary>POST /holds.</summary>
public sealed record PlaceHold(string? TargetKind, Guid? TargetId, Guid? ReasonValueId, string? ReasonNote, string? Source, Guid? SourceRefId, DateOnly? ExpectedEndOn,
    bool? CountsAsDowntime);

/// <summary>PUT /holds/{id}: only the members present change (absent or null keeps the stored value; an empty reasonNote clears the note).</summary>
public sealed record UpdateHold(bool? CountsAsDowntime, DateOnly? ExpectedEndOn, string? ReasonNote, int? RowVersion);

/// <summary>POST /holds/{id}/clear (assets.approve, K535): an effective certification of the hold, or an override reason where the rule allows one.</summary>
public sealed record ClearHold(Guid? CertificationId, string? OverrideReason);

public sealed record HoldDetailView(Guid Id, string State, string TargetKind, Guid TargetId, string? TargetLabel, Guid SiteId, Guid ReasonValueId, string ReasonCode,
    string ReasonLabel, string? ReasonNote, string Source, Guid? SourceRefId, DateOnly? ExpectedEndOn, bool CountsAsDowntime, DateTimeOffset StartedAt, string? StartedByName,
    DateTimeOffset? RestoredAt, string? RestoredByName, DateTimeOffset? ClearedAt, string? ClearedByName, Guid? ClearCertificationId, string? OverrideReason,
    bool ClearanceRequired, bool OverrideAllowed, int AgeMinutes, int AcknowledgmentCount, int RowVersion);

public sealed record HoldListItem(Guid Id, string State, string TargetKind, Guid TargetId, string? TargetLabel, Guid SiteId, string ReasonLabel, string? ReasonNote,
    DateTimeOffset StartedAt, DateTimeOffset? RestoredAt, DateTimeOffset? ClearedAt, bool CountsAsDowntime, int AgeMinutes);

public sealed record HoldListView(IReadOnlyList<HoldListItem> Items);

/// <summary>
/// The open holds on an asset detail, a location detail and the scan landing (T8). Run 9 K684 (additive): ClearanceRequired is true when a
/// status clearance rule for the hold's reason is in force (the hold is cleared with a certification of the hold, PEN-37-AC2).
/// </summary>
public sealed record AssetHoldView(Guid Id, string State, string ReasonLabel, string? ReasonNote, DateTimeOffset StartedAt, bool CountsAsDowntime,
    bool ClearanceRequired = false);

public sealed record HoldAcknowledgmentView(Guid Id, Guid HoldId, Guid UserId, DateTimeOffset AcknowledgedAt);

// ---------- mothballed and idle assets (PEN-38) ----------

public sealed record IdleAssetRow(Guid AssetId, string ShortCode, string Tag, string Name, string Status, Guid SiteId, DateOnly? IdleSince, int? IdleDays, DateOnly? MothballReviewOn);

public sealed record IdleAssetsView(IReadOnlyList<IdleAssetRow> Items);
