namespace Wrenchwell.Modules.Work.Contracts;

// ---------- Run 3 R5b: comments and mentions on requests and work orders (contract F76-F82; Functional Spec Comments v1 sections 2-15) ----------

/// <summary>
/// The comment state table guards as pure functions (Comments spec 5 C1-C5; WOM-59, WOM-60, WOM-64). The edit window is passed
/// in (rule data comments.edit_window_minutes), never a literal here. Each guard answers null (allowed) or one refusal code.
/// </summary>
public static class CommentRules
{
    public const string NotAuthor = "comment_not_author";                       // 403
    public const string EditWindowClosed = "edit_window_closed";                // 409
    public const string SealedEdit = "comment_sealed_edit";                     // 409
    public const string Hidden = "comment_hidden";                              // 409
    public const string NotHidden = "comment_not_hidden";                       // 409
    public const string VisibilityOneWay = "visibility_one_way";                // 409: requester -> internal is not a transition
    public const string VisibilityRequiresRequester = "visibility_requires_requester"; // 422
    public const string SafetyConfirmRequired = "safety_confirm_required";      // 422
    public const string NotPermitted = "comment_not_permitted";                 // 403
    public const string ReasonRequired = "reason_required";                     // 422
    public const string TooManyMentions = "too_many_mentions";                  // 422
    public const string SubjectNotSupported = "subject_not_supported";          // 422 (R-9)
    public const int MaxMentions = 10;
    public const int BodyMax = 4000;

    /// <summary>Spec 9: a requester-visible notice carries at most the first this many characters of the visible text.</summary>
    public const int RequesterExcerptMax = 500;

    /// <summary>C2 window: true while now - postedAt is at most <paramref name="windowMinutes"/> (the boundary minute is inside).</summary>
    public static bool WithinWindow(DateTimeOffset postedAt, DateTimeOffset now, int windowMinutes) => now - postedAt <= TimeSpan.FromMinutes(windowMinutes);

    /// <summary>C2: null = the edit may be saved; checked in this order: NotAuthor, Hidden, SealedEdit, EditWindowClosed.</summary>
    public static string? EditRefusal(Guid actor, Guid? author, string status, bool afterSeal, DateTimeOffset postedAt, DateTimeOffset now, int windowMinutes)
    {
        if (author is not { } a || a != actor) return NotAuthor;
        if (status == CommentStatuses.Hidden) return Hidden;
        if (afterSeal) return SealedEdit;
        return WithinWindow(postedAt, now, windowMinutes) ? null : EditWindowClosed;
    }

    /// <summary>C3: only internal -> requester; a subject without requester refuses; a safety-flagged subject needs confirmSafety.</summary>
    public static string? VisibilityRefusal(string current, string requested, bool subjectHasRequester, bool safetyFlagged, bool confirmSafety)
    {
        if (current != CommentVisibilities.Internal || requested != CommentVisibilities.Requester) return VisibilityOneWay;
        return PostVisibilityRefusal(requested, subjectHasRequester, safetyFlagged, confirmSafety);
    }

    /// <summary>C1 visibility on post: internal never needs anything; requester-visible as C3.</summary>
    public static string? PostVisibilityRefusal(string visibility, bool subjectHasRequester, bool safetyFlagged, bool confirmSafety)
    {
        if (visibility != CommentVisibilities.Requester) return null;
        if (!subjectHasRequester) return VisibilityRequiresRequester;
        return safetyFlagged && !confirmSafety ? SafetyConfirmRequired : null;
    }

    /// <summary>C4: administer, or the author inside the window; a reason (not blank); only a posted comment.</summary>
    public static string? HideRefusal(bool administer, bool isAuthor, bool withinWindow, string status, string? reason)
    {
        if (!administer && !(isAuthor && withinWindow)) return NotPermitted;
        if (string.IsNullOrWhiteSpace(reason)) return ReasonRequired;
        return status == CommentStatuses.Hidden ? Hidden : null;
    }

    /// <summary>C5: administer only; a reason; only a hidden comment.</summary>
    public static string? UnhideRefusal(bool administer, string status, string? reason)
    {
        if (!administer) return NotPermitted;
        if (string.IsNullOrWhiteSpace(reason)) return ReasonRequired;
        return status == CommentStatuses.Hidden ? null : NotHidden;
    }

    /// <summary>Spec 6: at most <see cref="MaxMentions"/> mentions per comment.</summary>
    public static string? MentionCountRefusal(int count) => MentionCountRefusal(count, MaxMentions);

    /// <summary>Spec 6 with the rule value comments.mentions_max (never above <see cref="MaxMentions"/>).</summary>
    public static string? MentionCountRefusal(int count, int max) => count > Math.Min(max, MaxMentions) ? TooManyMentions : null;

    /// <summary>Spec 9: the first characters of a visible text a requester notice may carry.</summary>
    public static string Excerpt(string text) => text.Length <= RequesterExcerptMax ? text : text[..RequesterExcerptMax];
}

/// <summary>The stored values of app.comment as the API names them (M035).</summary>
public static class CommentVisibilities
{
    public const string Internal = "internal";
    public const string Requester = "requester";
}

public static class CommentStatuses
{
    public const string Posted = "posted";
    public const string Hidden = "hidden";
}

/// <summary>Subject types wired in Run 3 (R-9); anything else is refused with subject_not_supported.</summary>
public static class CommentSubjects
{
    public const string Request = "request";
    public const string WorkOrder = "work_order";

    public static bool Supported(string? s) => s is Request or WorkOrder;
}

/// <summary>A person the mention rules look at: whether they are active and where they may view the subject's type.</summary>
public sealed record MentionPerson(Guid Id, string Name, bool Active, bool CanViewSubjectType, bool AllSites, IReadOnlyCollection<Guid> Sites);

/// <summary>
/// Mention candidates, role expansion and the generic refusal (Comments spec 6; WOM-58; contract F77). The database decides who
/// can view the subject; these rules filter and shape the result so a refusal never leaks why.
/// </summary>
public static class MentionRules
{
    public const int MinQuery = 2;
    public const int MaxResults = 8;
    // the contract ceiling of a role mention (F77); the rule value comments.role_expansion_cap applies below it
    public const int RoleExpansionCap = 25;
    public const string NotAllowed = "mention_not_allowed";
    public const string GenericMessage = "One or more people you mentioned cannot be notified about this record";

    public static bool QueryLongEnough(string? q) => (q?.Trim().Length ?? 0) >= MinQuery;

    public static bool CanBeMentioned(MentionPerson p, Guid subjectSite) => p.Active && p.CanViewSubjectType && (p.AllSites || p.Sites.Contains(subjectSite));

    public static IReadOnlyList<Guid> Candidates(IEnumerable<MentionPerson> people, Guid subjectSite, string q)
    {
        var term = q.Trim();
        return [.. people.Where(p => CanBeMentioned(p, subjectSite) && p.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
            .GroupBy(p => p.Id).Select(g => g.First()).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Take(MaxResults).Select(p => p.Id)];
    }

    public static IReadOnlyList<Guid> ExpandRole(IEnumerable<MentionPerson> members, Guid subjectSite) => ExpandRole(members, subjectSite, RoleExpansionCap);

    /// <summary>With the rule value comments.role_expansion_cap (never above <see cref="RoleExpansionCap"/>).</summary>
    public static IReadOnlyList<Guid> ExpandRole(IEnumerable<MentionPerson> members, Guid subjectSite, int cap) =>
        [.. members.Where(p => CanBeMentioned(p, subjectSite)).GroupBy(p => p.Id).Select(g => g.First())
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Take(Math.Min(cap, RoleExpansionCap)).Select(p => p.Id)];

    public static string? Refusal(IEnumerable<Guid> mentioned, IEnumerable<Guid> allowed)
    {
        var ok = allowed.ToHashSet();
        return mentioned.All(ok.Contains) ? null : NotAllowed;
    }
}

// ---------- API shapes (QA H1-H8, ruled at Gate 3) ----------

/// <summary>One mention of a post or edit: kind user or role and its id; the server stores ids, never display names.</summary>
public sealed record MentionInput(string? Kind, Guid? Id);

/// <summary>POST /requests/{id}/comments and /work-orders/{id}/comments (C1/C7). Id is the client UUIDv7 (idempotency key).</summary>
public sealed record PostCommentRequest(
    Guid? Id,
    string? Body,
    string? Visibility,
    IReadOnlyList<MentionInput>? Mentions = null,
    IReadOnlyList<Guid>? AttachmentIds = null,
    bool? ConfirmSafety = null);

/// <summary>PUT /comments/{id} (C2).</summary>
public sealed record EditCommentRequest(string? Body, int? RowVersion, IReadOnlyList<MentionInput>? Mentions = null);

/// <summary>POST /comments/{id}/visibility (C3).</summary>
public sealed record CommentVisibilityRequest(string? Visibility, bool? ConfirmSafety, int? RowVersion);

/// <summary>POST /comments/{id}/hide and /unhide (C4, C5).</summary>
public sealed record CommentReasonRequest(string? Reason, int? RowVersion);

/// <summary>A file attached to a comment.</summary>
/// <remarks>CSE-1 (F143): <see cref="Held"/> when the bytes wait for the safety check (no preview, no download; <see cref="ContentUrl"/> null);
/// <see cref="Previewable"/> an image the client may show inline.</remarks>
public sealed record CommentAttachmentView(Guid Id, Guid FileId, string FileName, string ContentType, long SizeBytes, string? Label, bool Photo, string? ContentUrl = null,
    bool Held = false, bool Previewable = false);

/// <summary>The bytes of one comment file (always sent as an attachment).</summary>
public sealed record CommentFileContent(string FileName, string ContentType, byte[] Content);

/// <summary>What the caller may do with one comment (the panel shows only these actions).</summary>
public sealed record CommentActions(bool Edit, bool Hide, bool Unhide, bool MakeVisible, bool Revisions);

/// <summary>The thread of a subject as the caller may see it, plus what the composer may offer.</summary>
public sealed record CommentThreadView(
    string SubjectType,
    Guid SubjectId,
    IReadOnlyList<CommentView> Items,
    bool CanPost,
    bool CanAdminister,
    bool HasRequester,
    bool SafetyFlagged,
    bool Sealed,
    bool RequesterView,
    int EditWindowMinutes);

/// <summary>GET /comments/{id}/revisions: one prior text per edit.</summary>
/// <remarks>CSE-3 (F145): <see cref="PriorBody"/> is null and <see cref="TextVisible"/> false for a hidden comment unless the caller holds comments.administer.</remarks>
public sealed record CommentRevisionView(int Version, string? PriorBody, Guid EditedBy, string? EditedByName, DateTimeOffset EditedAt, bool TextVisible = true);

/// <summary>GET /comments/mention-candidates: a person or a role (roles expand at post time).</summary>
public sealed record MentionCandidate(string Kind, Guid Id, string Name);

/// <summary>POST /comments/attachments: the staged file id to send in attachmentIds.</summary>
public sealed record StagedCommentFile(Guid FileId, string FileName, string ContentType, long SizeBytes, bool Photo);
