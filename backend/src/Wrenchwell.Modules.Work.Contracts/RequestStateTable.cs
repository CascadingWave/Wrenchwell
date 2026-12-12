using System.Security.Cryptography;

namespace Wrenchwell.Modules.Work.Contracts;

/// <summary>The 11 request status codes (Functional Spec Requests v1 section 4.4; CHECK-constrained in app.work_request).</summary>
public static class RequestStatuses
{
    public const string AwaitingConfirmation = "awaiting_confirmation";
    public const string Held = "held";
    public const string New = "new";
    public const string InReview = "in_review";
    public const string NeedsInformation = "needs_information";
    public const string PendingSecondReview = "pending_second_review";
    public const string Converted = "converted";
    public const string Declined = "declined";
    public const string Duplicate = "duplicate";
    public const string Spam = "spam";
    public const string Withdrawn = "withdrawn";

    /// <summary>
    /// Run 12 R6 (SAF-67, F530, M130): a person converted the request to a safety incident (converted_pack_record_id). Frozen like a terminal
    /// state (M130 tg_request_snapshot_freeze), but not in <see cref="Terminal"/>: the purge row (T25) and the M035 purge guard leave it out,
    /// so the source of a regulated incident is never purged. The conversion writes it directly (transition convert), not through the table.
    /// </summary>
    public const string ConvertedToIncident = "converted_to_incident";

    /// <summary>Run 13 R2 (FL11, FLT-34, M216): a request converted to a pack record (a reported-by DVIR; converted_pack_record_id), frozen (tg_request_record_freeze).</summary>
    public const string ConvertedToRecord = "converted_to_record";

    public static readonly string[] All =
        [AwaitingConfirmation, Held, New, InReview, NeedsInformation, PendingSecondReview, Converted, Declined, Duplicate, Spam, Withdrawn, ConvertedToIncident];

    /// <summary>States a flag transition (T22 to T24) may act on: every state that is not terminal.</summary>
    public static readonly string[] Open = [AwaitingConfirmation, Held, New, InReview, NeedsInformation, PendingSecondReview];

    /// <summary>Terminal states (spec 4.2 item 3; the freeze trigger keeps them).</summary>
    public static readonly string[] Terminal = [Converted, Declined, Duplicate, Withdrawn, Spam];
}

/// <summary>The transition codes of spec 4.4 (T1 to T25).</summary>
public static class RequestTransitions
{
    public const string SubmitPublic = "submit_public";
    public const string SubmitSignedIn = "submit_signed_in";
    public const string SubmitStaff = "submit_staff";
    public const string Confirm = "confirm";
    public const string ReleaseHeld = "release_held";
    public const string DiscardHeld = "discard_held";
    public const string StartReview = "start_review";
    public const string AskInformation = "ask_information";
    public const string ProvideInformation = "provide_information";
    public const string Decline = "decline";
    public const string ProposeDeclineSafety = "propose_decline_safety";
    public const string ConfirmDeclineSafety = "confirm_decline_safety";
    public const string RejectDeclineSafety = "reject_decline_safety";
    public const string Convert = "convert";
    public const string MarkDuplicate = "mark_duplicate";
    public const string Unmerge = "unmerge";
    public const string MarkSpam = "mark_spam";
    public const string RestoreSpam = "restore_spam";
    public const string Withdraw = "withdraw";
    public const string ExpireUnconfirmed = "expire_unconfirmed";
    public const string Reopen = "reopen";
    public const string AcknowledgeSafety = "acknowledge_safety";
    public const string EscalateSafety = "escalate_safety";
    public const string UnflagSafety = "unflag_safety";
    public const string Purge = "purge";
}

/// <summary>
/// Audit event catalog of the requests module (UI Standard 11: three segments, requests.&lt;entity&gt;.&lt;transition&gt;).
/// Payloads never carry the contact email in clear, a token or an address (spec 4.5).
/// </summary>
public static class RequestEvents
{
    public const string Submitted = "requests.request.submitted";
    public const string Exported = "requests.request.exported"; // R7a F124 (WRQ-12 AC4): the request list CSV (filter summary and row count)
    public const string Confirmed = "requests.request.confirmed";
    public const string Held = "requests.request.held";
    public const string Expired = "requests.request.expired";
    public const string Released = "requests.request.released";
    public const string SpamMarked = "requests.request.spam_marked";
    public const string ReviewStarted = "requests.request.review_started";
    public const string InfoRequested = "requests.request.info_requested";
    public const string InfoProvided = "requests.request.info_provided";
    public const string Declined = "requests.request.declined";
    public const string DeclineProposed = "requests.request.decline_proposed";
    public const string DeclineConfirmed = "requests.request.decline_confirmed";
    public const string DeclineRejected = "requests.request.decline_rejected";
    public const string Converted = "requests.request.converted";

    /// <summary>Run 12 R6 (SAF-67, F530): a person converted a safety concern request to a safety incident (same transaction as the incident).</summary>
    public const string ConvertedToIncident = "requests.request.converted_to_incident";

    /// <summary>Run 13 R2 (FL11, FLT-34): a request converted to a pack record of its asset (same transaction as the record).</summary>
    public const string ConvertedToRecord = "requests.request.converted_to_record";
    public const string Merged = "requests.request.merged";
    public const string Unmerged = "requests.request.unmerged";
    public const string SpamRestored = "requests.request.spam_restored";
    public const string RetentionReleased = "requests.request.retention_released"; // Run 6 CO-R6-4 CSE-27 #4: the spam retention stamp is released on restore
    public const string Withdrawn = "requests.request.withdrawn";
    public const string Reopened = "requests.request.reopened";
    public const string SafetyAcknowledged = "requests.request.safety_acknowledged";
    public const string SafetyEscalated = "requests.request.safety_escalated";
    public const string SafetyUnflagged = "requests.request.safety_unflagged";
    public const string Purged = "requests.request.purged";

    // R3a (contract "Events", WRQ-09-AC1, F40, F45)
    public const string SafetyFlagged = "requests.request.safety_flagged";
    public const string StatusNotified = "requests.request.status_notified";
    public const string StatusLinkResent = "requests.request.status_link_resent";
    public const string ContactMailSent = "requests.contactmail.sent";
    public const string ContactMailFailed = "requests.contactmail.failed";

    public const string LinkCreated = "requests.intakelink.created";
    public const string LinkUpdated = "requests.intakelink.updated";
    public const string LinkEnabled = "requests.intakelink.enabled";
    public const string LinkDisabled = "requests.intakelink.disabled";
    public const string ReviewerDeactivated = "requests.intakelink.reviewer_deactivated"; // Run 6 CO-R6-4 CSE-27 #3: a deactivated user's reviewer row ends
    public const string LinkRotated = "requests.intakelink.rotated";
    public const string LinkExpiryExtended = "requests.intakelink.expiry_extended";
    public const string LinkExpired = "requests.intakelink.expired";
    public const string LinkReviewersUpdated = "requests.intakelink.reviewers_updated";
    public const string LinkQrPrinted = "requests.intakelink.qr_printed";

    public const string AttachmentAdded = "requests.attachment.added";
    public const string AttachmentDownloaded = "requests.attachment.downloaded"; // Run 7 CO-R7-15 I-5: a staff download (ids and size, never the name)

    // R2b (F33): request categories and their form versions
    public const string CategoryCreated = "requests.category.created";
    public const string CategoryUpdated = "requests.category.updated";
    public const string CategoryVersioned = "requests.category.versioned";
    public const string CategoryRetired = "requests.category.retired";
    public const string CategoryActivated = "requests.category.activated";

    // R2b (F34): routing rules, site default queues and the routing of a request at submit
    public const string RoutingRuleCreated = "requests.routingrule.created";
    public const string RoutingRuleUpdated = "requests.routingrule.updated";
    public const string RoutingRuleRetired = "requests.routingrule.retired";
    public const string SiteQueueUpdated = "requests.sitequeue.updated";
    public const string Routed = "requests.request.routed";
}

/// <summary>Entity type names written on the audit rows of the requests module.</summary>
public static class RequestEntityTypes
{
    public const string Request = "work_request";
    public const string IntakeLink = "intake_link";
    public const string Attachment = "request_attachment";
    public const string Category = "request_category";
    public const string RoutingRule = "request_routing_rule";
    public const string SiteQueue = "request_site_queue";
    public const string Comment = "comment";
    public const string ContactMail = "contact_mail_outbox";
}

/// <summary>Stable problem codes of the requests API (spec 16).</summary>
public static class RequestCodes
{
    public const string IntakeUnavailable = "intake_unavailable";
    public const string IntakeNotReady = "intake_not_ready";
    public const string RateLimited = "rate_limited";
    public const string FormTokenInvalid = "form_token_invalid";
    public const string ContactEmailRequired = "contact_email_required";
    public const string AttachmentTypeRefused = "attachment_type_refused";
    public const string AttachmentTooLarge = "attachment_too_large";
    public const string AttachmentLimit = "attachment_limit";

    /// <summary>CO-R7-14 (CSE-20): 429, the link holds as many unsubmitted photos (count or MB) as rule data allows.</summary>
    public const string IntakeUploadLimit = "intake_upload_limit";
    public const string NotFound = "not_found";
    public const string TokenNotRetrievable = "token_not_retrievable";
    public const string InvalidId = "invalid_id";
    public const string ClientIdConflict = "client_id_conflict";
    public const string LinkState = "intake_link_state";

    // R2b (F33, F34)
    public const string CategoryFieldRequired = "category_field_required";
    public const string CategoryRetired = "category_retired";
    public const string CategoryFieldInvalid = "category_field_invalid";
    public const string CategorySystem = "category_system";
    public const string DuplicateCategory = "duplicate_category";
    public const string DuplicateRoutingRule = "duplicate_routing_rule";
    public const string RoutingScope = "routing_scope_mismatch";
    public const string RuleRetired = "routing_rule_retired";

    // R3a (spec 16 codes; contract F41-F45)
    public const string RequestNotOpen = "request_not_open";
    public const string DeclineReasonRequired = "decline_reason_required";
    public const string DeclineReasonInvalid = "decline_reason_invalid";
    public const string SecondReviewerRequired = "second_reviewer_required";
    public const string SecondReviewerNotEligible = "second_reviewer_not_eligible";
    public const string SpamNotAllowedSafety = "spam_not_allowed_safety";
    public const string AlreadyConverted = "already_converted";

    // Run 12 R6 (SAF-67 AC2, AC6): the convert-to-incident refusals (the work order conversion keeps already_converted, F921)
    public const string RequestNotSafetyConcern = "request_not_safety_concern";
    public const string RequestAlreadyConverted = "request_already_converted";
    public const string AssetRetiredChoose = "asset_retired_choose";
    public const string RowVersionConflict = "row_version_conflict";
    public const string NotSafetyFlagged = "not_safety_flagged";
    public const string SafetyAlreadyAcknowledged = "safety_already_acknowledged";
    public const string SafetyNeedsSecondReview = "safety_needs_second_review";
    public const string ReasonRequired = "reason_required";
    public const string DuplicateTargetInvalid = "duplicate_target_invalid";

    /// <summary>Run 8 W3b (K8-92 (3)): 409, a closed, converted or rejected request takes no new staff photo.</summary>
    public const string RequestClosed = "request_closed";

    /// <summary>F45: the one 202 answer of every re-send (hit or miss).</summary>
    public const string ResendText = "If this report exists, we have sent its status link again to the email address it was sent from.";

    /// <summary>WRQ-15-AC2 (R-2): the capped indicator an anonymous person sees for an asset with an open report.</summary>
    public const string OpenReportsText = "1 or more open reports exist for this item";

    /// <summary>The neutral answer of an unknown, disabled, expired or retired link (spec 5.3, 7.1).</summary>
    public const string NeutralText = "Reporting is not available here.";

    /// <summary>The one answer of every status lookup miss (spec 7.6, F29).</summary>
    public const string StatusNotFoundText = "We could not find that report. Check the link in your email.";
}

/// <summary>One row of the request state table. <see cref="From"/> is empty for the submit rows; <see cref="To"/> is null for the flag rows and purge.</summary>
public sealed record RequestTransition(string Transition, IReadOnlyList<string> From, string? To, string Event);

/// <summary>
/// The pure request state table (spec 4.4, T1 to T25, as data). Two-target rows: submit_public lands in
/// awaiting_confirmation or new (safety-flagged, R-13); confirm in new or held (unknown contact on a holding link).
/// "No other transitions exist": <see cref="TryGet"/> refuses every other pair. R2a executes T1 to T4 and T20.
/// </summary>
public static class RequestStateTable
{
    private const string AC = RequestStatuses.AwaitingConfirmation;
    private const string HE = RequestStatuses.Held;
    private const string NE = RequestStatuses.New;
    private const string IR = RequestStatuses.InReview;
    private const string NI = RequestStatuses.NeedsInformation;
    private const string PS = RequestStatuses.PendingSecondReview;
    private const string CV = RequestStatuses.Converted;
    private const string DC = RequestStatuses.Declined;
    private const string DU = RequestStatuses.Duplicate;
    private const string SP = RequestStatuses.Spam;
    private const string WD = RequestStatuses.Withdrawn;

    private static readonly string[] Triage = [NE, IR, NI];

    public static IReadOnlyList<RequestTransition> Rows { get; } =
    [
        new(RequestTransitions.SubmitPublic, [], AC, RequestEvents.Submitted), // T1
        new(RequestTransitions.SubmitPublic, [], NE, RequestEvents.Submitted), // T1 safety-flagged
        new(RequestTransitions.SubmitSignedIn, [], NE, RequestEvents.Submitted), // T2
        new(RequestTransitions.SubmitStaff, [], NE, RequestEvents.Submitted), // T3
        new(RequestTransitions.Confirm, [AC], NE, RequestEvents.Confirmed), // T4
        new(RequestTransitions.Confirm, [AC], HE, RequestEvents.Confirmed), // T4 held (also requests.request.held)
        new(RequestTransitions.ReleaseHeld, [HE], NE, RequestEvents.Released), // T5
        new(RequestTransitions.DiscardHeld, [HE], SP, RequestEvents.SpamMarked), // T6
        new(RequestTransitions.StartReview, [NE], IR, RequestEvents.ReviewStarted), // T7
        new(RequestTransitions.AskInformation, [NE, IR], NI, RequestEvents.InfoRequested), // T8
        new(RequestTransitions.ProvideInformation, [NI], IR, RequestEvents.InfoProvided), // T9
        new(RequestTransitions.Decline, Triage, DC, RequestEvents.Declined), // T10
        new(RequestTransitions.ProposeDeclineSafety, Triage, PS, RequestEvents.DeclineProposed), // T11
        new(RequestTransitions.ConfirmDeclineSafety, [PS], DC, RequestEvents.DeclineConfirmed), // T12
        new(RequestTransitions.RejectDeclineSafety, [PS], IR, RequestEvents.DeclineRejected), // T13
        new(RequestTransitions.Convert, Triage, CV, RequestEvents.Converted), // T14
        new(RequestTransitions.MarkDuplicate, Triage, DU, RequestEvents.Merged), // T15
        new(RequestTransitions.Unmerge, [DU], NE, RequestEvents.Unmerged), // T16
        new(RequestTransitions.MarkSpam, Triage, SP, RequestEvents.SpamMarked), // T17
        new(RequestTransitions.RestoreSpam, [SP], NE, RequestEvents.SpamRestored), // T18
        new(RequestTransitions.Withdraw, [AC, NE, IR, NI], WD, RequestEvents.Withdrawn), // T19
        new(RequestTransitions.ExpireUnconfirmed, [AC], WD, RequestEvents.Expired), // T20
        new(RequestTransitions.Reopen, [DC], IR, RequestEvents.Reopened), // T21
        new(RequestTransitions.AcknowledgeSafety, RequestStatuses.Open, null, RequestEvents.SafetyAcknowledged), // T22
        new(RequestTransitions.EscalateSafety, RequestStatuses.Open, null, RequestEvents.SafetyEscalated), // T23
        // Run 7 CO-R7-15 CSE-24 (Run 3 ruling 2): a withdrawn safety concern stays acknowledgeable and keeps escalating until acknowledged
        new(RequestTransitions.AcknowledgeSafety, [WD], null, RequestEvents.SafetyAcknowledged), // T22 from withdrawn
        new(RequestTransitions.EscalateSafety, [WD], null, RequestEvents.SafetyEscalated), // T23 from withdrawn
        new(RequestTransitions.UnflagSafety, RequestStatuses.Open, null, RequestEvents.SafetyUnflagged), // T24
        new(RequestTransitions.Purge, RequestStatuses.Terminal, null, RequestEvents.Purged), // T25 (retention engine only)
    ];

    /// <summary>
    /// The target of <paramref name="transition"/> from <paramref name="from"/> (the first matching row; a flag row keeps the
    /// status). False for every pair the table does not hold, and for unknown, empty or wrongly cased codes; never throws.
    /// </summary>
    public static bool TryGet(string from, string transition, out string? to)
    {
        to = null;
        if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(transition)) return false;
        foreach (var r in Rows)
        {
            if (!string.Equals(r.Transition, transition, StringComparison.Ordinal) || !r.From.Contains(from, StringComparer.Ordinal)) continue;
            to = r.To ?? from;
            return true;
        }

        return false;
    }

    /// <summary>The transition codes that have a row leaving <paramref name="status"/>.</summary>
    public static IReadOnlyList<string> AllowedFrom(string status) =>
        [.. Rows.Where(r => r.From.Contains(status, StringComparer.Ordinal)).Select(r => r.Transition).Distinct()];
}

/// <summary>
/// Request reference codes (spec 4.1, contract F27, ruling SF-18): 8 random characters of a 30-character alphabet without
/// 0 O 1 I L U, stored without the hyphen and shown XXXX-XXXX. Random (RandomNumberGenerator), never sequential.
/// </summary>
public static class RequestReferenceCodes
{
    public const string Alphabet = "23456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>Characters of a stored code.</summary>
    public const int Length = 8;

    private const int Half = Length / 2;

    public static string Generate()
    {
        Span<char> chars = stackalloc char[Length];
        for (var i = 0; i < chars.Length; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return new string(chars);
    }

    /// <summary>"K7QF92XT" -> "K7QF-92XT"; any other input is returned unchanged.</summary>
    public static string Display(string code) => code.Length == Length ? $"{code[..Half]}-{code[Half..]}" : code;

    /// <summary>Accepts the code as typed or from a link: trims, upper-cases and drops at most one '-'; refuses anything else (never throws).</summary>
    public static bool TryParse(string? input, out string code)
    {
        code = string.Empty;
        if (string.IsNullOrWhiteSpace(input)) return false;
        var s = input.Trim().ToUpperInvariant();
        var dash = s.IndexOf('-', StringComparison.Ordinal);
        if (dash >= 0)
        {
            if (s.IndexOf('-', dash + 1) >= 0) return false;
            s = s.Remove(dash, 1);
        }

        if (s.Length != Length || s.Any(c => !Alphabet.Contains(c, StringComparison.Ordinal))) return false;
        code = s;
        return true;
    }
}

/// <summary>Status labels: the staff names of spec 4.4 and the requester mapping of spec 11 (R2a: no work order status yet).</summary>
public static class RequestStatusLabels
{
    public static string Staff(string status) => status switch
    {
        RequestStatuses.AwaitingConfirmation => "Awaiting confirmation",
        RequestStatuses.Held => "Held",
        RequestStatuses.New => "New",
        RequestStatuses.InReview => "In review",
        RequestStatuses.NeedsInformation => "Needs information",
        RequestStatuses.PendingSecondReview => "Pending second review",
        RequestStatuses.Converted => "Converted",
        RequestStatuses.Declined => "Declined",
        RequestStatuses.Duplicate => "Duplicate",
        RequestStatuses.Spam => "Spam",
        RequestStatuses.Withdrawn => "Withdrawn",
        RequestStatuses.ConvertedToIncident => "Converted to incident", // Run 12 R6 (SAF-67)
        RequestStatuses.ConvertedToRecord => "Converted to defect report", // Run 13 R2 (FLT-34)
        _ => status,
    };

    /// <summary>Spec 11; Spam has no label (the public answer is the generic not-found).</summary>
    public static string Requester(string status) => status switch
    {
        RequestStatuses.AwaitingConfirmation => "Confirm your email",
        RequestStatuses.New or RequestStatuses.Held => "Received",
        RequestStatuses.InReview or RequestStatuses.PendingSecondReview => "Under review",
        RequestStatuses.NeedsInformation => "More information needed",
        RequestStatuses.Converted => "Approved",
        RequestStatuses.Declined => "Declined",
        RequestStatuses.Duplicate => "Already reported",
        RequestStatuses.Withdrawn => "Withdrawn",
        RequestStatuses.ConvertedToIncident => "Under review", // Run 12 R6 (SAF-67, S21): the requester never learns of the incident record
        RequestStatuses.ConvertedToRecord => "Under review", // Run 13 R2 (FLT-34)
        _ => "Received",
    };

    /// <summary>
    /// Spec 11 with the linked work order (R3a): a converted request shows Approved (draft to on hold), In progress, Completed
    /// (completed, closed) or Closed without work (cancelled, declined); every other state as <see cref="Requester(string)"/>.
    /// </summary>
    public static string Requester(string status, string? workOrderStatus) =>
        status != RequestStatuses.Converted || workOrderStatus is null ? Requester(status) : workOrderStatus switch
        {
            WorkOrderStatuses.InProgress => "In progress",
            WorkOrderStatuses.Completed or WorkOrderStatuses.Closed => "Completed",
            WorkOrderStatuses.Cancelled or WorkOrderStatuses.Declined => "Closed without work",
            _ => "Approved",
        };
}
