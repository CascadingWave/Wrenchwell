// Run 3 R3a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R3A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3):
//   public static class RequestCodes { ... const string RequestNotOpen = "request_not_open", DeclineReasonRequired =
//       "decline_reason_required", SecondReviewerRequired = "second_reviewer_required", SpamNotAllowedSafety = "spam_not_allowed_safety",
//       AlreadyConverted = "already_converted", AssetRetiredChoose = "asset_retired_choose" }   (spec 16 codes, added to the R2a class)
//   public static class RequestTransitionGuards
//   {
//       // every permission the caller must hold at the request's site for a transition code of RequestTransitions (spec 4.4, 13)
//       public static IReadOnlyList<string> PermissionsFor(string transition);
//       // true when the transition needs a reason (decline: a reason id; the others: reason text)
//       public static bool ReasonRequired(string transition);
//       // null = allowed; else the spec 16 code of the refusal for this status and safety flag
//       public static string? Refusal(string transition, string status, bool safetyFlag);
//       // R-17: the reviewers who may confirm a safety decline: candidates minus the proposer, the requester and the assignees of a linked order
//       public static IReadOnlyList<Guid> EligibleSecondReviewers(IEnumerable<Guid> candidates, Guid proposer, Guid? requesterUserId, IEnumerable<Guid> linkedOrderAssignees);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R3a: request transition guards as data (spec 4.4 T5-T25, 13; contract F41-F44; R-17). The state table itself is
/// RequestStateTableTests (R2a); this file proves who may take each transition, which need a reason, the refusal codes and the
/// R-17 second reviewer rule (including the "none eligible" branch, which the integration organizations cannot reach).
/// </summary>
public sealed class RequestTransitionGuardTests
{
    public static TheoryData<string, string[]> Permissions() => new()
    {
        { "release_held", ["requests.triage"] }, // T5
        { "discard_held", ["requests.spam"] }, // T6
        { "start_review", ["requests.triage"] }, // T7
        { "ask_information", ["requests.triage"] }, // T8
        { "decline", ["requests.triage"] }, // T10
        { "propose_decline_safety", ["requests.triage"] }, // T11
        { "confirm_decline_safety", ["requests.triage"] }, // T12
        { "reject_decline_safety", ["requests.triage"] }, // T13
        { "convert", ["requests.triage", "work_orders.create"] }, // T14
        { "mark_duplicate", ["requests.triage"] }, // T15
        { "unmerge", ["requests.triage"] }, // T16
        { "mark_spam", ["requests.spam"] }, // T17
        { "restore_spam", ["requests.administer"] }, // T18
        { "reopen", ["requests.administer"] }, // T21
        { "acknowledge_safety", ["requests.triage"] }, // T22
        { "unflag_safety", ["requests.triage"] }, // T24
    };

    [Theory] // spec 4.4 "Who may do it" / 13: the permission set of each staff transition, as data
    [MemberData(nameof(Permissions))]
    public void WRQ06_GivenTransition_WhenPermissionsRead_ThenSpecSet(string transition, string[] expected) =>
        Assert.Equal(expected.Order(StringComparer.Ordinal), RequestTransitionGuards.PermissionsFor(transition).Order(StringComparer.Ordinal));

    [Theory] // spec 4.4 guards: these transitions need a reason
    [InlineData("discard_held")]
    [InlineData("decline")]
    [InlineData("propose_decline_safety")]
    [InlineData("reject_decline_safety")]
    [InlineData("mark_duplicate")]
    [InlineData("unmerge")]
    [InlineData("mark_spam")]
    [InlineData("restore_spam")]
    [InlineData("reopen")]
    [InlineData("unflag_safety")]
    public void WRQ06_GivenReasonedTransition_WhenRead_ThenReasonRequired(string transition) => Assert.True(RequestTransitionGuards.ReasonRequired(transition));

    [Theory] // and these do not
    [InlineData("release_held")]
    [InlineData("start_review")]
    [InlineData("convert")]
    [InlineData("acknowledge_safety")]
    [InlineData("confirm_decline_safety")]
    public void WRQ06_GivenPlainTransition_WhenRead_ThenNoReason(string transition) => Assert.False(RequestTransitionGuards.ReasonRequired(transition));

    [Theory] // allowed pairs answer null
    [InlineData("start_review", "new", false)]
    [InlineData("ask_information", "in_review", false)]
    [InlineData("decline", "needs_information", false)]
    [InlineData("propose_decline_safety", "in_review", true)]
    [InlineData("confirm_decline_safety", "pending_second_review", true)]
    [InlineData("convert", "new", true)]
    [InlineData("mark_spam", "in_review", false)]
    [InlineData("restore_spam", "spam", false)]
    [InlineData("acknowledge_safety", "new", true)]
    [InlineData("acknowledge_safety", "awaiting_confirmation", true)]
    [InlineData("unflag_safety", "in_review", true)]
    [InlineData("withdraw", "needs_information", false)]
    public void WRQ06_GivenAllowedPair_WhenChecked_ThenNoRefusal(string transition, string status, bool safety) =>
        Assert.Null(RequestTransitionGuards.Refusal(transition, status, safety));

    [Theory] // spec 16 codes for the refused pairs
    [InlineData("mark_spam", "new", true, "spam_not_allowed_safety")] // T17: never on a safety-flagged request
    [InlineData("discard_held", "held", true, "spam_not_allowed_safety")] // T6
    [InlineData("start_review", "in_review", false, "request_not_open")]
    [InlineData("convert", "declined", false, "request_not_open")]
    [InlineData("withdraw", "converted", false, "request_not_open")] // T19: not after Converted
    [InlineData("restore_spam", "new", false, "request_not_open")]
    [InlineData("unmerge", "new", false, "request_not_open")]
    public void WRQ06_GivenRefusedPair_WhenChecked_ThenSpecCode(string transition, string status, bool safety, string code) =>
        Assert.Equal(code, RequestTransitionGuards.Refusal(transition, status, safety));

    [Theory] // refusals whose code QA does not fix (the spec names none): non-null is enough
    [InlineData("decline", "new", true)] // T10: NOT safety-flagged (the safety path is T11)
    [InlineData("propose_decline_safety", "new", false)] // T11: only with the flag
    [InlineData("acknowledge_safety", "new", false)] // T22: only with the flag
    [InlineData("unflag_safety", "new", false)] // T24: only with the flag
    [InlineData("reopen", "spam", false)] // T21: not for Spam or Withdrawn
    [InlineData("reopen", "withdrawn", false)]
    [InlineData("convert", "converted", false)] // the service answers already_converted with the order id (spec 16)
    [InlineData("acknowledge_safety", "converted", true)] // flag rows act on open states only
    public void WRQ09_GivenGuardedPair_WhenChecked_ThenRefused(string transition, string status, bool safety) =>
        Assert.NotNull(RequestTransitionGuards.Refusal(transition, status, safety));

    [Theory] // never throws on junk
    [InlineData("", "new")]
    [InlineData("START_REVIEW", "new")]
    [InlineData("start_review", "")]
    [InlineData("teleport", "new")]
    public void WRQ06_GivenUnknownInput_WhenChecked_ThenRefusedWithoutThrowing(string transition, string status) =>
        Assert.NotNull(RequestTransitionGuards.Refusal(transition, status, false));

    // ============================================================================ R-17 second reviewer

    private static readonly Guid Proposer = Guid.CreateVersion7();
    private static readonly Guid Requester = Guid.CreateVersion7();
    private static readonly Guid Assignee = Guid.CreateVersion7();
    private static readonly Guid Other = Guid.CreateVersion7();
    private static readonly Guid Fallback = Guid.CreateVersion7();

    [Fact] // R-17: the proposer, the requester and the assignee of a linked order are excluded; the others remain
    public void WRQ09_R17_GivenCandidates_WhenFiltered_ThenProposerRequesterAssigneeExcluded()
    {
        var eligible = RequestTransitionGuards.EligibleSecondReviewers([Proposer, Requester, Assignee, Other, Fallback], Proposer, Requester, [Assignee]);
        Assert.Equal(new[] { Other, Fallback }.Order(), eligible.Order());
    }

    [Fact] // R-17 one-person site: only the named fallback remains -> the fallback confirms
    public void WRQ09_R17_GivenOnlyFallbackBesideProposer_WhenFiltered_ThenFallbackOnly() =>
        Assert.Equal([Fallback], RequestTransitionGuards.EligibleSecondReviewers([Proposer, Fallback], Proposer, null, []));

    [Fact] // R-17 none eligible: the fallback is also the requester -> empty (the service answers 409 second_reviewer_required, the request stays open)
    public void WRQ09_R17_GivenNoneEligible_WhenFiltered_ThenEmpty()
    {
        Assert.Empty(RequestTransitionGuards.EligibleSecondReviewers([Proposer, Fallback], Proposer, Fallback, []));
        Assert.Empty(RequestTransitionGuards.EligibleSecondReviewers([Proposer], Proposer, null, []));
        Assert.Empty(RequestTransitionGuards.EligibleSecondReviewers([], Proposer, null, []));
        Assert.Equal("second_reviewer_required", RequestCodes.SecondReviewerRequired);
    }

    [Fact] // duplicates in the candidate list count once (a reviewer both designated and fallback)
    public void WRQ09_R17_GivenDuplicateCandidates_WhenFiltered_ThenDistinct() =>
        Assert.Equal([Other], RequestTransitionGuards.EligibleSecondReviewers([Other, Other, Proposer], Proposer, null, []));

    [Fact] // spec 16: the stable codes exist with their spec spelling
    public void WRQ_GivenRequestCodes_WhenRead_ThenSpecSpelling()
    {
        Assert.Equal("request_not_open", RequestCodes.RequestNotOpen);
        Assert.Equal("decline_reason_required", RequestCodes.DeclineReasonRequired);
        Assert.Equal("spam_not_allowed_safety", RequestCodes.SpamNotAllowedSafety);
        Assert.Equal("already_converted", RequestCodes.AlreadyConverted);
        Assert.Equal("asset_retired_choose", RequestCodes.AssetRetiredChoose);
    }
}
