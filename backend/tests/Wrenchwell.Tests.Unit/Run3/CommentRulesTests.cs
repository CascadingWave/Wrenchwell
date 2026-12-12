// Run 3 R5b (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R5B (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
// The window is passed in (rule data comments.edit_window_minutes, default 15, range 1-60) - never a literal in the rules.
//   public static class CommentRules
//   {
//       public const string NotAuthor = "comment_not_author";                       // 403
//       public const string EditWindowClosed = "edit_window_closed";                // 409
//       public const string SealedEdit = "comment_sealed_edit";                     // 409
//       public const string Hidden = "comment_hidden";                              // 409
//       public const string VisibilityOneWay = "visibility_one_way";                // 409: requester -> internal is not a transition
//       public const string VisibilityRequiresRequester = "visibility_requires_requester"; // 422
//       public const string SafetyConfirmRequired = "safety_confirm_required";      // 422
//       public const string NotPermitted = "comment_not_permitted";                 // 403
//       public const string ReasonRequired = "reason_required";                     // 422
//       public const string TooManyMentions = "too_many_mentions";                  // 422
//       public const int MaxMentions = 10;
//       public const int BodyMax = 4000;
//       // C2 window: true while now - postedAt is at most windowMinutes (the boundary minute is inside)
//       public static bool WithinWindow(DateTimeOffset postedAt, DateTimeOffset now, int windowMinutes);
//       // C2: null = the edit may be saved; checked in this order: NotAuthor, Hidden, SealedEdit, EditWindowClosed
//       public static string? EditRefusal(Guid actor, Guid? author, string status, bool afterSeal, DateTimeOffset postedAt, DateTimeOffset now, int windowMinutes);
//       // C3: null = the change may be made; only internal -> requester; a subject without requester refuses; a safety-flagged
//       // subject needs confirmSafety; requester -> requester (no change) is VisibilityOneWay as well
//       public static string? VisibilityRefusal(string current, string requested, bool subjectHasRequester, bool safetyFlagged, bool confirmSafety);
//       // C1 visibility on post: the same requester and safety rules for a new comment (internal never needs anything)
//       public static string? PostVisibilityRefusal(string visibility, bool subjectHasRequester, bool safetyFlagged, bool confirmSafety);
//       // C4: administer, or the author inside the window; a reason (not blank); only a posted comment
//       public static string? HideRefusal(bool administer, bool isAuthor, bool withinWindow, string status, string? reason);
//       // C5: administer only; a reason; only a hidden comment
//       public static string? UnhideRefusal(bool administer, string status, string? reason);
//       // spec 6: at most MaxMentions mentions per comment
//       public static string? MentionCountRefusal(int count);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R5b: the comment state table guards as pure functions (Comments spec 5 C1-C5; WOM-59, WOM-60, WOM-64; contract F76, F80).
/// The integration tests (CommentEditHideTests, CommentVisibilityTests, SealedRecordCommentTests) prove the HTTP side.
/// </summary>
public sealed class CommentRulesTests
{
    private static readonly DateTimeOffset Posted = new(2026, 11, 3, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Author = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid Other = Guid.Parse("01900000-0000-7000-8000-000000000002");
    private const int Window = 15; // the platform default, passed in as rule data

    [Theory] // C2 window boundaries: at posting, at exactly 15:00 inside; 15:01 outside; a 1-minute window (rule range minimum)
    [InlineData(0, 15, true)]
    [InlineData(15 * 60, 15, true)]
    [InlineData(15 * 60 + 1, 15, false)]
    [InlineData(60, 1, true)]
    [InlineData(61, 1, false)]
    [InlineData(60 * 60, 60, true)]
    public void WOM59_GivenElapsedSeconds_WhenWindowChecked_ThenBoundaryInside(int seconds, int window, bool inside) =>
        Assert.Equal(inside, CommentRules.WithinWindow(Posted, Posted.AddSeconds(seconds), window));

    [Fact] // C2: only the author, inside the window, not hidden, not after seal
    public void WOM59_GivenEditCases_WhenGuarded_ThenRefusalCodes()
    {
        var inside = Posted.AddMinutes(5);
        var outside = Posted.AddMinutes(16);
        Assert.Null(CommentRules.EditRefusal(Author, Author, "posted", false, Posted, inside, Window));
        Assert.Equal(CommentRules.NotAuthor, CommentRules.EditRefusal(Other, Author, "posted", false, Posted, inside, Window));
        Assert.Equal(CommentRules.NotAuthor, CommentRules.EditRefusal(Author, null, "posted", false, Posted, inside, Window)); // a contact's reply has no user author
        Assert.Equal(CommentRules.EditWindowClosed, CommentRules.EditRefusal(Author, Author, "posted", false, Posted, outside, Window));
        Assert.Equal(CommentRules.SealedEdit, CommentRules.EditRefusal(Author, Author, "posted", true, Posted, inside, Window));
        Assert.Equal(CommentRules.Hidden, CommentRules.EditRefusal(Author, Author, "hidden", false, Posted, inside, Window));
        Assert.Equal(CommentRules.NotAuthor, CommentRules.EditRefusal(Other, Author, "hidden", true, Posted, outside, Window)); // author first: no probing of state
    }

    [Fact] // C3: one way only; requester needs a subject with a requester; safety needs the confirm
    public void WOM60_GivenVisibilityChanges_WhenGuarded_ThenOneWayRequesterAndSafety()
    {
        Assert.Null(CommentRules.VisibilityRefusal("internal", "requester", subjectHasRequester: true, safetyFlagged: false, confirmSafety: false));
        Assert.Equal(CommentRules.VisibilityOneWay, CommentRules.VisibilityRefusal("requester", "internal", true, false, false));
        Assert.Equal(CommentRules.VisibilityOneWay, CommentRules.VisibilityRefusal("requester", "internal", true, true, true));
        Assert.Equal(CommentRules.VisibilityOneWay, CommentRules.VisibilityRefusal("requester", "requester", true, false, false));
        Assert.Equal(CommentRules.VisibilityRequiresRequester, CommentRules.VisibilityRefusal("internal", "requester", false, false, false));
        Assert.Equal(CommentRules.SafetyConfirmRequired, CommentRules.VisibilityRefusal("internal", "requester", true, true, false));
        Assert.Null(CommentRules.VisibilityRefusal("internal", "requester", true, true, true));
    }

    [Fact] // C1 on post: internal never needs anything (R-11 default); requester-visible as C3
    public void WOM60_GivenPostVisibility_WhenGuarded_ThenSameRules()
    {
        Assert.Null(CommentRules.PostVisibilityRefusal("internal", false, true, false));
        Assert.Null(CommentRules.PostVisibilityRefusal("requester", true, false, false));
        Assert.Equal(CommentRules.VisibilityRequiresRequester, CommentRules.PostVisibilityRefusal("requester", false, false, false));
        Assert.Equal(CommentRules.SafetyConfirmRequired, CommentRules.PostVisibilityRefusal("requester", true, true, false));
        Assert.Null(CommentRules.PostVisibilityRefusal("requester", true, true, true));
    }

    [Fact] // C4/C5: hide by administer or the author inside the window, with a reason, only when posted; unhide by administer, with a reason, only when hidden
    public void WOM59_GivenHideAndUnhide_WhenGuarded_ThenRules()
    {
        Assert.Null(CommentRules.HideRefusal(administer: true, isAuthor: false, withinWindow: false, "posted", "Personal data"));
        Assert.Null(CommentRules.HideRefusal(false, true, true, "posted", "Wrong order"));
        Assert.Equal(CommentRules.NotPermitted, CommentRules.HideRefusal(false, true, false, "posted", "Too late"));
        Assert.Equal(CommentRules.NotPermitted, CommentRules.HideRefusal(false, false, true, "posted", "Not mine"));
        foreach (var blank in new[] { null, "", "   " }) Assert.Equal(CommentRules.ReasonRequired, CommentRules.HideRefusal(true, false, false, "posted", blank));
        Assert.Equal(CommentRules.Hidden, CommentRules.HideRefusal(true, false, false, "hidden", "Again"));

        Assert.Null(CommentRules.UnhideRefusal(true, "hidden", "Hidden by mistake"));
        Assert.Equal(CommentRules.NotPermitted, CommentRules.UnhideRefusal(false, "hidden", "Mine"));
        Assert.Equal(CommentRules.ReasonRequired, CommentRules.UnhideRefusal(true, "hidden", " "));
        Assert.NotNull(CommentRules.UnhideRefusal(true, "posted", "Not hidden"));
    }

    [Theory] // spec 6: 0 to 10 mentions pass; 11 is refused; the cap is the contract's 10
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(10, true)]
    [InlineData(11, false)]
    [InlineData(25, false)]
    public void WOM58_GivenMentionCount_WhenGuarded_ThenAtMostTen(int count, bool ok)
    {
        Assert.Equal(10, CommentRules.MaxMentions);
        if (ok) Assert.Null(CommentRules.MentionCountRefusal(count));
        else Assert.Equal(CommentRules.TooManyMentions, CommentRules.MentionCountRefusal(count));
    }

    [Fact] // spec 2.5: the body cap is 4000 characters (the R3a constant stays the single value)
    public void WOM57_GivenBodyCap_WhenRead_Then4000() => Assert.Equal(4000, CommentRules.BodyMax);
}
