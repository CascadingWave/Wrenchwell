using System.Text.Json.Nodes;

namespace Wrenchwell.Modules.Work.Contracts;

// Run 12 R2b (SAF-01, SAF-47, SAF-48, SAF-50, SAF-51; Functional Spec Safety R2 sections 2 to 5; Addendum S17 (b) to (j)). QA compile skeleton,
// written red first: the unit tests (Wrenchwell.Tests.Unit/Run12/PermitRulesR12Tests) assume this shape; every body throws until the Developer
// implements it. Pure rules only (no database); the services (PermitService, WorkOrderService permit path, the template service) call them.

/// <summary>The outcome of the minimum-wait check at cancel (S17d, SAF-50 AC2 to AC4).</summary>
public sealed record PermitMinimumWait(string Outcome, DateTimeOffset? EarliestCloseAt)
{
    /// <summary>No wait applies (no minimum wait, the condition does not hold, or the permit is not current).</summary>
    public const string None = "none";

    /// <summary>The version names an anchor field, the condition holds and the anchor is not recorded (409 permit_anchor_missing).</summary>
    public const string AnchorMissing = "anchor_missing";

    /// <summary>Before the earliest close (409 permit_minimum_wait_not_reached naming the earliest site-local time).</summary>
    public const string NotReached = "not_reached";

    /// <summary>The wait has passed.</summary>
    public const string Reached = "reached";
}

/// <summary>A published version of a template as the effective-date pick reads it (SAF-01 AC2).</summary>
public sealed record PermitVersionFact(Guid VersionId, int VersionNo, DateOnly? EffectiveFrom);

/// <summary>A template of a selector group (S17j, F513): the template and the flag value that picks it.</summary>
public sealed record PermitSelectorFact(Guid TemplateId, bool WhenFlag);

/// <summary>An open depends_on link: <see cref="Parent"/> depends on <see cref="Child"/> (SAF-51).</summary>
public sealed record PermitDependency(Guid Parent, Guid Child);

/// <summary>Run 12 R2 permit audit events (three segments; docs/audit/event-catalog.md, spec R2 section 7 without workorders.permit.actor_refused, F502).</summary>
public static class PermitR12Events
{
    public const string FieldEntered = "workorders.permit.field_entered";
    public const string WorkEnded = "workorders.permit.work_ended";
    public const string DurationSet = "workorders.permit.duration_set";
    public const string CancelAuthorityOverride = "workorders.permit.cancel_authority_override";
    public const string ChildKept = "workorders.permit.child_kept";
    public const string PastEndAlertSent = "workorders.permit.past_end_alert_sent";
    public const string StartedOnCache = "workorders.permit.started_on_cache";
    public const string OfflineStartFlagged = "workorders.permit.offline_start_flagged";
    public const string Printed = "workorders.permit.printed";
    public const string ModeSelected = "workorders.permit.mode_selected";
    public const string ReviewReminderSent = "workorders.permit.review_reminder_sent";
}

/// <summary>Run 12 R2 permit template audit events (three segments).</summary>
public static class PermitTemplateR12Events
{
    public const string PackLoaded = "checklists.permittemplate.pack_loaded";
    public const string SelectorChanged = "checklists.permittemplate.selector_changed";
    public const string OfflineChanged = "checklists.permittemplate.offline_changed";
}

/// <summary>Run 12 R2 refusal codes (spec R2 section 5; F503 keeps permit_field_required for permits).</summary>
public static class PermitR12Codes
{
    /// <summary>Run 12 Gate 4 (CSE-3, Developer ruling F1058): a person-supplied end of work outside issue .. the database clock now (plus the device tolerance).</summary>
    public const string WorkEndedInvalid = "work_ended_at_invalid";

    /// <summary>Run 12 Gate 4 (CSE-4, Developer ruling F1059): a pack permit template with no published version issues no permit.</summary>
    public const string TemplateNotPublished = "permit_template_not_published";

    public const string FieldRequired = "permit_field_required";
    public const string FieldRequiredAtCancel = "permit_field_required_at_cancel";
    public const string SignerRoleMissing = "permit_signer_role_missing";
    public const string SignerNotNamed = "permit_signer_not_named";
    public const string PersonRoleMissing = "permit_person_role_missing";
    public const string LockedFieldMissing = "permit_locked_field_missing";
    public const string EffectiveFromPast = "effective_from_past";
    public const string DurationExceeds = "permit_duration_exceeds_template";
    public const string DurationFixed = "permit_duration_fixed";
    public const string CancelNotAuthorized = "permit_cancel_not_authorized";
    public const string OverrideRequired = "override_reason_required";
    public const string AlreadyClosed = "permit_already_closed";
    public const string NotCurrent = "permit_not_current";
    public const string FieldInvalid = "permit_field_invalid";
    public const string ModeByAsset = "permit_mode_selected_by_asset";
    public const string AnchorMissing = "permit_anchor_missing";
    public const string AnchorSet = "anchor_already_set";
    public const string ChildrenOpen = "permit_children_open";
    public const string ChildDecisionInvalid = "child_decision_invalid";

    /// <summary>Run 12 RF (r2 item 7): a cancel naming the same linked permit in two decisions.</summary>
    public const string ChildDecisionDuplicate = "child_decision_duplicate";

    /// <summary>Run 12 RF (r2 item 5): a start whose cached permit time is after the start or after the database clock.</summary>
    public const string CachedAtInvalid = "permit_cached_at_invalid";

    /// <summary>Run 12 RF C (R2 delta): GET /signature-policy for a permit with a slotNo that is not a signer slot of the permit's version.</summary>
    public const string SlotNoInvalid = "slot_no_invalid";

    public const string LinkCycle = "permit_link_cycle";
    public const string OfflineReasonRequired = "offline_reason_required";
}

/// <summary>Run 12 R2 values: the depends_on link kind (SAF-51), the child decisions and the cancel authority bases (S17f).</summary>
public static class PermitR12Values
{
    public const string DependsOn = "depends_on";
    public const string DecisionCancel = "cancel";
    public const string DecisionKeep = "keep";
    public const string BasisRole = "role";
    public const string BasisAdminister = "administer";

    /// <summary>The permission area and verb of the cancel override (S22, F506).</summary>
    public const string PermitsArea = "permits";

    public const string AdministerVerb = "administer";

    /// <summary>The retention anchor source of a permit (F527): work_order_permit.cancelled_at.</summary>
    public const string RetentionAnchorCancelled = "permit.cancelled";
}

/// <summary>POST /permits/{id}/entries (S17c): one value of a post_sign field; a correction names the entry it supersedes.</summary>
public sealed record AddPermitEntry(string? FieldKey, JsonNode? Value, string? TesterLabel = null, DateTimeOffset? OccurredAt = null, Guid? SupersedesEntryId = null);

/// <summary>A permit_field_entry as answered (entered_at is the database clock).</summary>
public sealed record PermitEntryView(Guid Id, string FieldKey, int EntrySeq, JsonNode? Value, string? TesterLabel, Guid EnteredBy, string? EnteredByName,
    DateTimeOffset? EnteredAt, DateTimeOffset? OccurredAt, Guid? SupersedesEntryId);

/// <summary>A decision about one open depends_on child at a parent's cancel (SAF-51): cancel (with the child's reason) or keep.</summary>
public sealed record PermitChildDecision(Guid? ChildPermitId, string? Action, string? Reason = null);

/// <summary>An open depends_on child of a permit (the cancel preview, the 409 permit_children_open body, the detail).</summary>
public sealed record PermitChildView(Guid PermitId, string? PermitNumber, string Status, DateTimeOffset? ExpiresAt, string Name);

/// <summary>The minimum-wait state of a permit at a cancel (S17d): none, anchor_missing, not_reached or reached, with the earliest close.</summary>
public sealed record PermitMinimumWaitView(string Outcome, DateTimeOffset? EarliestCloseAt, string? EarliestCloseLocal, string? AnchorField);

/// <summary>GET /permits/{id}/cancel-preview (spec 3.3).</summary>
public sealed record PermitCancelPreview(Guid PermitId, string Status, IReadOnlyList<PermitChildView> Children, IReadOnlyList<PermitFieldDef> AtCancelFields,
    PermitMinimumWaitView MinimumWait, bool OverrideNeeded);

/// <summary>A field of the print model with its value.</summary>
public sealed record PermitPrintField(string Key, string Label, string? Value);

/// <summary>A slot signature of the print model (signer, the time and the time at the site).</summary>
public sealed record PermitPrintSignature(int SlotNo, string Meaning, string? SignerName, DateTimeOffset? SignedAt, string? SignedAtLocal);

/// <summary>GET /permits/{id}/print (SAF-48 AC5): the model the print page renders; times at the site with the zone named; the QR target.</summary>
public sealed record PermitPrintView(Guid PermitId, string TemplateName, int? VersionNo, string? PermitNumber, string Status, bool HardStop, string? SiteName,
    IReadOnlyList<PermitPrintField> Fields, IReadOnlyList<PermitEntryView> Entries, IReadOnlyList<PermitPrintSignature> Signatures, string? IssuedAtLocal,
    string? ExpiresAtLocal, string? CancelledAtLocal, string? CancelReason, string QrTarget);

// ------------------------------------------------------------------------------------------------ Run 12 R2c (QA compile skeleton, red first)
// SAF-49 (program review list, S18, F544), SAF-52 (offline, S17m, S28, F534), SAF-53 (permit board, S17k l, S25, S26), F683 (RS retention).
// Shapes only: the integration tests in Wrenchwell.Tests.Integration/Run12 (R2BoardTests, R2ProgramReviewTests, R2OfflineTests,
// R2RetentionStampTests; contract header R12PermitR2cSupport.cs N1 to N10) read these members as camelCase JSON. Nothing here is wired yet.

/// <summary>Run 12 R2c notification types (manifest notification_types of the shipped safety_permits pack, S26).</summary>
public static class PermitR12NoticeTypes
{
    /// <summary>Lead reminder and past-end alert of a permit (variants lead and past_end, SAF-53 design).</summary>
    public const string Expiry = "permit_expiry";

    public const string ProgramReviewDue = "permit_program_review_due";
    public const string OfflineStart = "permit_offline_start";
    public const string OfflineStartInvalid = "permit_offline_start_invalid";
}

/// <summary>Run 12 R2c board states of a permit (SAF-53 design; S37: expired and not cancelled is still open).</summary>
public static class PermitBoardStates
{
    public const string Pending = "pending";
    public const string Current = "current";
    public const string Expiring = "expiring";
    public const string PastEndNotCancelled = "past_end_not_cancelled";
    public const string ParentCancelledChildOpen = "parent_cancelled_child_open";
}

/// <summary>
/// GET /permits (SAF-53, work_orders.view, the caller's sites only; filters siteId, status, templateId, subjectKind, cursor): one row of the board.
/// Supervisor = the slot 1 signer, or the user named in the slot 1 signer_field while pending. Times UTC plus site-local text "h:mm AM CDT".
/// MinutesLeft by the database clock (negative past the end); EntrantsCount = entries of fields flagged counts_entrants (null without one).
/// Default order: past end first, then least time left. Open = pending, current, expired-not-cancelled (S37).
/// </summary>
public sealed record PermitBoardRow(Guid Id, string? PermitNumber, Guid PermitTemplateId, string TemplateName, string? TemplateCode, int? VersionNo, string? SubjectKind,
    Guid? SubjectId, string? SubjectName, Guid? WorkOrderId, Guid SiteId, Guid? SupervisorUserId, string? SupervisorName, string Status, string BoardState,
    DateTimeOffset? IssuedAt, DateTimeOffset? ExpiresAt, string? ExpiresAtLocal, int? MinutesLeft, int? EntrantsCount, int OpenChildren);

/// <summary>GET /permits: a page of board rows and the cursor of the next page (null on the last page).</summary>
public sealed record PermitBoardPage(IReadOnlyList<PermitBoardRow> Items, string? NextCursor);

/// <summary>
/// GET /permits/review-list (SAF-49, reports.view, site scoped; filters siteId, templateId, from, to, needsReview): one permit of a template with
/// program_review_months. ListedBecause problems | incident | by_date. ReviewedIn* = the CLOSED permit_program_review record linking the permit
/// (pack_record_link kind permit), blank otherwise. ReviewDue = the site-local date program_review_months after the link of a problem permit
/// (F544), else after issued_at.
/// </summary>
public sealed record PermitReviewListRow(Guid PermitId, string? PermitNumber, Guid PermitTemplateId, string TemplateName, string? SubjectKind, string? SubjectName,
    Guid SiteId, string? SiteName, DateTimeOffset? IssuedAt, DateTimeOffset? CancelledAt, string? CancelledByName, bool ProblemsNoted, string? ProblemsText,
    string ListedBecause, Guid? ReviewedInRecordId, string? ReviewedInTitle, DateOnly? ReviewedOn, DateOnly? ReviewDue,
    string? ListedForIncidents = null); // Run 12 R6 part B (SAF-66 AC3, D9): ListedBecause incident: the titles of the incidents the caller may see
