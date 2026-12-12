using System.Text.Json.Serialization;

namespace Wrenchwell.Modules.Work.Contracts;

// ---------- Run 3 R3a: triage, comments, conversion, duplicates, public status (contract F39-F46, "API additions") ----------

/// <summary>
/// The body of every staff action POST /requests/{id}/{action} (spec 16): the row version and the action's fields
/// (question for ask; reasonId and text for decline and propose-decline; reason for the reasoned actions; targetKind and
/// targetId for merge).
/// </summary>
public sealed record RequestActionBody(
    int? RowVersion,
    string? Question = null,
    Guid? ReasonId = null,
    string? Text = null,
    string? Reason = null,
    string? TargetKind = null,
    Guid? TargetId = null);

/// <summary>POST /requests/{id}/comments (F39): plain text 1 to 4000 characters; visibility internal (default for staff, R-11) or requester.</summary>
public sealed record PostCommentBody(string? Body, string? Visibility);

/// <summary>
/// A comment as the caller may see it. <see cref="AuthorName"/> is a person's name for staff, "You" or "Maintenance team" for the
/// requester. R5b (H1): <see cref="Body"/> is null for a hidden comment unless the caller holds comments.administer (staff see
/// who hid it, when and why); requester paths never list a hidden or internal comment.
/// </summary>
public sealed record CommentView(
    Guid Id,
    string? Body,
    string Visibility,
    string Kind,
    string AuthorKind,
    string? AuthorName,
    DateTimeOffset PostedAt,
    string Status = "posted",
    int EditCount = 0,
    DateTimeOffset? EditedAt = null,
    bool AfterSeal = false,
    string? HiddenByName = null,
    DateTimeOffset? HiddenAt = null,
    string? HideReason = null,
    int RowVersion = 1,
    IReadOnlyList<CommentAttachmentView>? Attachments = null,
    DateTimeOffset? EditableUntil = null,
    CommentActions? Actions = null,
    string? SubjectType = null,
    Guid? SubjectId = null,
    bool TextVisible = true, // CSE-3 (F145): false for a hidden comment unless the caller holds comments.administer (server-decided)
    bool FilesVisible = true) // CSE-3 (F145): the files of a hidden comment are listed for comments.administer only
{
    public bool Edited => EditCount > 0;
}

/// <summary>
/// POST /requests/{id}/convert (T14, F41) with the header X-Client-Operation-Id. Type, priority, location and a title are
/// required; the suggested urgency is copied into the description as a note, never as the priority.
/// </summary>
public sealed record ConvertRequestBody(
    Guid? TypeId,
    Guid? PriorityId,
    Guid? LocationId,
    IReadOnlyList<Guid>? AssetIds,
    string? Title,
    string? Description,
    DateTimeOffset? PlannedStart,
    bool? ConfirmRetiredAsset);

/// <summary>
/// Run 12 R6 (SAF-67, F530): POST /requests/{id}/convert-to-incident with the header X-Client-Operation-Id. <see cref="IncidentType"/> is a code
/// of the organization's incident type list; <see cref="OccurredAt"/> defaults to the request's submission time.
/// </summary>
public sealed record ConvertToIncidentBody(string? IncidentType, string? Severity, DateTimeOffset? OccurredAt);

/// <summary>Run 12 R6 (SAF-67): the answer of the conversion to an incident (201; a replay 200 with the same ids).</summary>
public sealed record RequestIncidentRef(Guid RequestId, Guid IncidentId);

/// <summary>The work order a request became (two-way link, spec 9).</summary>
public sealed record RequestWorkOrderRef(Guid Id, string Number, string Status, string StatusLabel);

/// <summary>One suggestion of GET /requests/{id}/duplicates (F42): an open request or work order the caller may see.</summary>
public sealed record DuplicateSuggestion(string Kind, Guid Id, string Reference, string Title, string Status, Guid? AssetId, Guid LocationId, double Score, DateTimeOffset At);

/// <summary>A requester-visible comment on the public status page: the author is "You" or "Maintenance team" (never a staff name).</summary>
public sealed record PublicComment(string Body, string Author, DateTimeOffset PostedAt);

/// <summary>POST /public/requests/status/reply (F45, T9).</summary>
public sealed record PublicReplyBody(string? Code, string? Token, string? Body) { public override string ToString() => "PublicReplyBody { [redacted] }"; /* Run 16 R3 (FX16-7): a credential member is never printed */ }

/// <summary>POST /public/requests/status/resend (F40): only the reference code.</summary>
/// <summary>R3b carry-in (RS tenant isolation): the reference code AND the contact email of the same request (platform.resolve_request_resend).</summary>
public sealed record ResendBody(string? Code, string? Email = null);

/// <summary>The comment catalog events (F39; UI Standard 11: three segments). Kept apart from RequestEvents (all requests.*).</summary>
public static class CommentEvents
{
    public const string Posted = "comments.comment.posted";
    public const string Edited = "comments.comment.edited"; // R5b C2 (prior text in the old value)
    public const string FirstShown = "comments.comment.first_shown"; // Run 6 CO-R6-4 CSE-27 #2: first delivered to the requester (ids only, never the text)
    public const string VisibilityChanged = "comments.comment.visibility_changed"; // R5b C3
    public const string Hidden = "comments.comment.hidden"; // R5b C4
    public const string Unhidden = "comments.comment.unhidden"; // R5b C5
    public const string MentionNotified = "comments.comment.mention_notified"; // R5b C6 (actor system)
    public const string AttachmentDownloaded = "comments.attachment.downloaded"; // R5b F81: each download of a comment file
}

/// <summary>
/// Request transition guards as data (spec 4.4 T5 to T25, spec 13; contract F41 to F44; ruling R-17): who may take a
/// transition, which need a reason, the refusal of a (transition, status, safety flag) triple and the eligible second
/// reviewers of a safety decline. Pure, no database; the service applies them at the request's site.
/// </summary>
public static class RequestTransitionGuards
{
    private const string Requests = "requests";

    private static string P(string action) => $"{Requests}.{action}";

    private static readonly Dictionary<string, string[]> Permissions = new(StringComparer.Ordinal)
    {
        [RequestTransitions.ReleaseHeld] = [P("triage")],
        [RequestTransitions.DiscardHeld] = [P("spam")],
        [RequestTransitions.StartReview] = [P("triage")],
        [RequestTransitions.AskInformation] = [P("triage")],
        [RequestTransitions.Decline] = [P("triage")],
        [RequestTransitions.ProposeDeclineSafety] = [P("triage")],
        [RequestTransitions.ConfirmDeclineSafety] = [P("triage")],
        [RequestTransitions.RejectDeclineSafety] = [P("triage")],
        [RequestTransitions.Convert] = [P("triage"), "work_orders.create"],
        [RequestTransitions.MarkDuplicate] = [P("triage")],
        [RequestTransitions.Unmerge] = [P("triage")],
        [RequestTransitions.MarkSpam] = [P("spam")],
        [RequestTransitions.RestoreSpam] = [P("administer")],
        [RequestTransitions.Reopen] = [P("administer")],
        [RequestTransitions.AcknowledgeSafety] = [P("triage")],
        [RequestTransitions.UnflagSafety] = [P("triage")],
    };

    private static readonly HashSet<string> Reasoned = new(StringComparer.Ordinal)
    {
        RequestTransitions.DiscardHeld, RequestTransitions.Decline, RequestTransitions.ProposeDeclineSafety, RequestTransitions.RejectDeclineSafety,
        RequestTransitions.MarkDuplicate, RequestTransitions.Unmerge, RequestTransitions.MarkSpam, RequestTransitions.RestoreSpam, RequestTransitions.Reopen,
        RequestTransitions.UnflagSafety,
    };

    /// <summary>Transitions taken only on a safety-flagged request (T11 propose, T22 acknowledge, T24 unflag).</summary>
    private static readonly HashSet<string> FlagOnly = new(StringComparer.Ordinal)
    {
        RequestTransitions.ProposeDeclineSafety, RequestTransitions.AcknowledgeSafety, RequestTransitions.UnflagSafety,
    };

    /// <summary>
    /// Every permission ("area.action") the caller must hold at the request's site. Empty for the requester's own
    /// transitions (withdraw, provide information) and the system ones; they are checked by ownership or not by people.
    /// </summary>
    public static IReadOnlyList<string> PermissionsFor(string transition) =>
        transition is not null && Permissions.TryGetValue(transition, out var p) ? p : [];

    /// <summary>True when the transition needs a reason (decline and propose-decline: a reason id; the others: reason text).</summary>
    public static bool ReasonRequired(string transition) => transition is not null && Reasoned.Contains(transition);

    /// <summary>
    /// Null when the transition may be taken from <paramref name="status"/> with the safety flag <paramref name="safetyFlag"/>;
    /// otherwise the spec 16 code of the refusal: request_not_open (no row of the state table), spam_not_allowed_safety (T6,
    /// T17), safety_needs_second_review (T10 on a flagged request: the path is T11), not_safety_flagged (T11, T22, T24 without
    /// the flag). Never throws.
    /// </summary>
    public static string? Refusal(string transition, string status, bool safetyFlag)
    {
        if (string.IsNullOrEmpty(transition) || string.IsNullOrEmpty(status)) return RequestCodes.RequestNotOpen;
        if (!RequestStateTable.TryGet(status, transition, out _)) return RequestCodes.RequestNotOpen;
        if (safetyFlag && transition is RequestTransitions.MarkSpam or RequestTransitions.DiscardHeld) return RequestCodes.SpamNotAllowedSafety;
        if (safetyFlag && transition == RequestTransitions.Decline) return RequestCodes.SafetyNeedsSecondReview;
        if (!safetyFlag && FlagOnly.Contains(transition)) return RequestCodes.NotSafetyFlagged;
        return null;
    }

    /// <summary>
    /// R-17: the reviewers who may confirm a safety decline: the candidates (each once) without the proposer, the requester
    /// and the assignees of a linked order. Empty means no eligible second reviewer: the request cannot be declined.
    /// </summary>
    public static IReadOnlyList<Guid> EligibleSecondReviewers(IEnumerable<Guid> candidates, Guid proposer, Guid? requesterUserId, IEnumerable<Guid> linkedOrderAssignees)
    {
        var excluded = new HashSet<Guid>(linkedOrderAssignees) { proposer };
        if (requesterUserId is { } r) excluded.Add(r);
        return [.. candidates.Distinct().Where(c => !excluded.Contains(c))];
    }
}

/// <summary>The staff action routes of spec 16 and the transition each takes.</summary>
public static class RequestActions
{
    public static readonly IReadOnlyDictionary<string, string> Transitions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["start-review"] = RequestTransitions.StartReview,
        ["ask"] = RequestTransitions.AskInformation,
        ["decline"] = RequestTransitions.Decline,
        ["propose-decline"] = RequestTransitions.ProposeDeclineSafety,
        ["confirm-decline"] = RequestTransitions.ConfirmDeclineSafety,
        ["reject-decline"] = RequestTransitions.RejectDeclineSafety,
        ["merge"] = RequestTransitions.MarkDuplicate,
        ["unmerge"] = RequestTransitions.Unmerge,
        ["spam"] = RequestTransitions.MarkSpam,
        ["restore"] = RequestTransitions.RestoreSpam,
        ["withdraw"] = RequestTransitions.Withdraw,
        ["reopen"] = RequestTransitions.Reopen,
        ["ack-safety"] = RequestTransitions.AcknowledgeSafety,
        ["unflag-safety"] = RequestTransitions.UnflagSafety,
        ["release"] = RequestTransitions.ReleaseHeld,
        ["discard"] = RequestTransitions.DiscardHeld,
        ["convert"] = RequestTransitions.Convert,
    };
}

/// <summary>The extra fields of the request view (R3a): set only where they apply.</summary>
public sealed record RequestTriageInfo(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? DuplicateOfRequestId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? DuplicateOfWorkOrderId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? DeclineProposedBy,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? SafetyAcknowledgedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SafetyAcknowledgedByName,
    int SafetyEscalatedLevel,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? NeedsInfoSince);
