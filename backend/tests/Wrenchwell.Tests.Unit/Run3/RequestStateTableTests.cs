// Run 3 R2a (QA, red first). Guarded until the round's types exist; the builder removes the guard.
// Expected contract types (namespace Wrenchwell.Modules.Work.Contracts, mirroring WorkOrderStateTable):
//   static class RequestStatuses { const string AwaitingConfirmation = "awaiting_confirmation", Held = "held", New = "new",
//       InReview = "in_review", NeedsInformation = "needs_information", PendingSecondReview = "pending_second_review",
//       Converted = "converted", Declined = "declined", Duplicate = "duplicate", Spam = "spam", Withdrawn = "withdrawn"; string[] All }
//   sealed record RequestTransition(string Transition, IReadOnlyList<string> From, string? To, string Event)
//       (From empty for the submit rows T1-T3; To null for the flag rows T22-T24 and purge T25, which change no status)
//   static class RequestStateTable { IReadOnlyList<RequestTransition> Rows; bool TryGet(string from, string transition, out string? to);
//       IReadOnlyList<string> AllowedFrom(string status) }
//   static class RequestEvents { const string ... = "requests.<entity>.<transition>" }
using System.Reflection;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R2a: the pure request state table (FunctionalSpec Requests v1 section 4.4, T1-T25, as data; contract section 5).
/// R2a executes T1-T4 and T20; the other rows are data for later rounds and are asserted here so the table is complete once.
/// Status codes are the snake_case of the spec state names (QA assumption, the work order convention).
/// Two-target rows: T1 submit_public lands in awaiting_confirmation or new (safety-flagged); T4 confirm in new or held.
/// </summary>
public sealed class RequestStateTableTests
{
    public static readonly string[] Statuses =
    [
        "awaiting_confirmation", "held", "new", "in_review", "needs_information", "pending_second_review",
        "converted", "declined", "duplicate", "spam", "withdrawn",
    ];

    private static readonly string[] Triage = ["new", "in_review", "needs_information"];

    /// <summary>Spec 4.4 status-changing rows with a from status (T4-T21): (from, transition, to, event).</summary>
    public static readonly (string From, string Transition, string To, string Event)[] Legal =
    [
        ("awaiting_confirmation", "confirm", "new", "requests.request.confirmed"), // T4 (or held)
        ("held", "release_held", "new", "requests.request.released"), // T5
        ("held", "discard_held", "spam", "requests.request.spam_marked"), // T6
        ("new", "start_review", "in_review", "requests.request.review_started"), // T7
        ("new", "ask_information", "needs_information", "requests.request.info_requested"), // T8
        ("in_review", "ask_information", "needs_information", "requests.request.info_requested"),
        ("needs_information", "provide_information", "in_review", "requests.request.info_provided"), // T9
        .. Triage.Select(s => (s, "decline", "declined", "requests.request.declined")), // T10
        .. Triage.Select(s => (s, "propose_decline_safety", "pending_second_review", "requests.request.decline_proposed")), // T11
        ("pending_second_review", "confirm_decline_safety", "declined", "requests.request.decline_confirmed"), // T12
        ("pending_second_review", "reject_decline_safety", "in_review", "requests.request.decline_rejected"), // T13
        .. Triage.Select(s => (s, "convert", "converted", "requests.request.converted")), // T14
        .. Triage.Select(s => (s, "mark_duplicate", "duplicate", "requests.request.merged")), // T15
        ("duplicate", "unmerge", "new", "requests.request.unmerged"), // T16
        .. Triage.Select(s => (s, "mark_spam", "spam", "requests.request.spam_marked")), // T17
        ("spam", "restore_spam", "new", "requests.request.spam_restored"), // T18
        .. new[] { "awaiting_confirmation", "new", "in_review", "needs_information" }.Select(s => (s, "withdraw", "withdrawn", "requests.request.withdrawn")), // T19
        ("awaiting_confirmation", "expire_unconfirmed", "withdrawn", "requests.request.expired"), // T20
        ("declined", "reopen", "in_review", "requests.request.reopened"), // T21
    ];

    public static readonly string[] StatusTransitions = [.. Legal.Select(l => l.Transition).Distinct()];

    public static TheoryData<string, string, string> LegalPairs()
    {
        var d = new TheoryData<string, string, string>();
        foreach (var (f, t, to, _) in Legal) d.Add(f, t, to);
        return d;
    }

    public static TheoryData<string, string> IllegalPairs()
    {
        var d = new TheoryData<string, string>();
        foreach (var s in Statuses)
        {
            foreach (var t in StatusTransitions)
            {
                if (!Legal.Any(l => l.From == s && l.Transition == t)) d.Add(s, t);
            }
        }

        return d;
    }

    [Theory] // spec 4.4: every legal pair is allowed and lands on its target (confirm may also land on held)
    [MemberData(nameof(LegalPairs))]
    public void WRQ_GivenLegalPair_WhenLookedUp_ThenAllowedWithTarget(string from, string transition, string to)
    {
        Assert.True(RequestStateTable.TryGet(from, transition, out var target), $"{from} -> {transition} is legal");
        if (transition == "confirm") Assert.Contains(target, new[] { "new", "held" });
        else Assert.Equal(to, target);
        Assert.Contains(transition, RequestStateTable.AllowedFrom(from));
    }

    [Theory] // spec 4.4 "No other transitions exist": every other (status, status-changing transition) pair is refused
    [MemberData(nameof(IllegalPairs))]
    public void WRQ_GivenAnyOtherPair_WhenLookedUp_ThenRefused(string from, string transition)
    {
        Assert.False(RequestStateTable.TryGet(from, transition, out _), $"{from} -> {transition} must be refused");
    }

    [Fact] // T1-T3: the submit rows have no from status; T1 lands in awaiting_confirmation or new; T2 and T3 in new; all audit requests.request.submitted
    public void WRQ_GivenSubmitRows_WhenRead_ThenTargetsAndSubmittedEvent()
    {
        var t1 = RequestStateTable.Rows.Where(r => r.Transition == "submit_public").ToList();
        Assert.Equal(new[] { "awaiting_confirmation", "new" }, t1.Select(r => r.To!).Order(StringComparer.Ordinal).ToArray());
        foreach (var t in new[] { "submit_signed_in", "submit_staff" })
        {
            var rows = RequestStateTable.Rows.Where(r => r.Transition == t).ToList();
            Assert.Single(rows);
            Assert.Equal("new", rows[0].To);
        }

        Assert.All(RequestStateTable.Rows.Where(r => r.Transition.StartsWith("submit_", StringComparison.Ordinal)), r =>
        {
            Assert.Empty(r.From);
            Assert.Equal("requests.request.submitted", r.Event);
        });
    }

    [Fact] // T4: confirm leaves awaiting_confirmation only, to new or held
    public void WRQ_GivenConfirmRows_WhenRead_ThenNewOrHeldFromAwaitingOnly()
    {
        var rows = RequestStateTable.Rows.Where(r => r.Transition == "confirm").ToList();
        Assert.Equal(new[] { "held", "new" }, rows.Select(r => r.To!).Distinct().Order(StringComparer.Ordinal).ToArray());
        Assert.All(rows, r => Assert.Equal(["awaiting_confirmation"], r.From));
    }

    [Theory] // spec 4.4: Converted, Withdrawn are terminal; Declined only reopens; Spam only restores; Duplicate only unmerges (no status-changing exit otherwise)
    [InlineData("converted", new string[0])]
    [InlineData("withdrawn", new string[0])]
    [InlineData("declined", new[] { "reopen" })]
    [InlineData("spam", new[] { "restore_spam" })]
    [InlineData("duplicate", new[] { "unmerge" })]
    public void WRQ_GivenTerminalLikeStatus_WhenAllowedFromRead_ThenOnlyItsExit(string status, string[] exits)
    {
        var allowed = RequestStateTable.AllowedFrom(status).Where(StatusTransitions.Contains).Distinct().Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(exits.Order(StringComparer.Ordinal).ToArray(), allowed);
    }

    [Fact] // T22-T25: the flag rows (acknowledge, escalate, unflag safety) and purge exist with their events and change no status
    public void WRQ_GivenFlagAndPurgeRows_WhenRead_ThenPresentWithEventsAndNoStatusChange()
    {
        var expected = new Dictionary<string, string>
        {
            ["acknowledge_safety"] = "requests.request.safety_acknowledged",
            ["escalate_safety"] = "requests.request.safety_escalated",
            ["unflag_safety"] = "requests.request.safety_unflagged",
            ["purge"] = "requests.request.purged",
        };
        foreach (var (t, e) in expected)
        {
            var rows = RequestStateTable.Rows.Where(r => r.Transition == t).ToList();
            Assert.True(rows.Count >= 1, $"{t} row present");
            Assert.All(rows, r => Assert.Equal(e, r.Event));
            Assert.All(rows.Where(r => t != "purge"), r => Assert.True(r.To is null || r.From.All(f => f == r.To), $"{t} changes no status"));
        }
    }

    [Fact] // the rows cover every spec transition code and only the 11 status codes
    public void WRQ_GivenRows_WhenRead_ThenAllTwentyFiveTransitionsAndKnownStatusesOnly()
    {
        string[] codes =
        [
            "submit_public", "submit_signed_in", "submit_staff", "confirm", "release_held", "discard_held", "start_review", "ask_information",
            "provide_information", "decline", "propose_decline_safety", "confirm_decline_safety", "reject_decline_safety", "convert", "mark_duplicate",
            "unmerge", "mark_spam", "restore_spam", "withdraw", "expire_unconfirmed", "reopen", "acknowledge_safety", "escalate_safety", "unflag_safety", "purge",
        ];
        Assert.Equal(codes.Order(StringComparer.Ordinal), RequestStateTable.Rows.Select(r => r.Transition).Distinct().Order(StringComparer.Ordinal));
        Assert.All(RequestStateTable.Rows, r => Assert.All(r.From, f => Assert.Contains(f, Statuses)));
        Assert.All(RequestStateTable.Rows.Where(r => r.To is not null), r => Assert.Contains(r.To, Statuses));
    }

    [Fact] // spec 4.4 audit column: each status-changing row carries its spec event
    public void WRQ_GivenRows_WhenEventsRead_ThenSpecEvents()
    {
        foreach (var (from, transition, _, ev) in Legal)
        {
            var row = RequestStateTable.Rows.First(r => r.Transition == transition && r.From.Contains(from));
            Assert.Equal(ev, row.Event);
        }
    }

    [Fact] // contract 3 events: RequestEvents constants are three segments under requests., unique, and cover the R2a events and every row event
    public void WRQ_GivenRequestEvents_WhenRead_ThenThreeSegmentsUniqueAndCoverRows()
    {
        var constants = typeof(RequestEvents).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.All(constants, c => Assert.Matches(@"^requests\.[a-z][a-z_]*\.[a-z][a-z_]*$", c));
        Assert.Equal(constants.Count, constants.Distinct().Count());
        string[] r2a =
        [
            "requests.request.submitted", "requests.request.confirmed", "requests.request.held", "requests.request.expired",
            "requests.intakelink.created", "requests.intakelink.enabled", "requests.intakelink.disabled", "requests.intakelink.rotated",
            "requests.intakelink.expiry_extended", "requests.intakelink.expired", "requests.intakelink.reviewers_updated", "requests.intakelink.qr_printed",
            "requests.attachment.added",
        ];
        foreach (var e in r2a) Assert.Contains(e, constants);
        foreach (var r in RequestStateTable.Rows.Where(r => r.Transition is "submit_public" or "submit_signed_in" or "submit_staff" or "confirm" or "expire_unconfirmed")) Assert.Contains(r.Event, constants);
    }

    [Theory] // boundary: unknown, empty or wrongly-cased codes are refused, never thrown; spec words "Rejected"/"Unconfirmed" are not codes
    [InlineData("", "confirm")]
    [InlineData("awaiting_confirmation", "")]
    [InlineData("New", "start_review")]
    [InlineData("new", "Start_review")]
    [InlineData("unconfirmed", "confirm")]
    [InlineData("new", "reject")]
    public void WRQ_GivenUnknownCodes_WhenLookedUp_ThenRefused(string from, string transition)
    {
        Assert.False(RequestStateTable.TryGet(from, transition, out _));
    }
}
