// Run 3 R6b (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R6B (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
//   public sealed record AddendumInput(string? Reason, string? TargetKind, Guid? TargetId, string? FieldName, string? NewValue, string? Body,
//       string? CostImpactNote, bool HasAttachment);
//   public static class AddendumRules
//   {
//       public const string Label = "Addendum";                                         // F112 / 9.2 rule 4
//       public const string CommentLabel = "Comment (not an addendum)";                 // F112 / WOM-64 AC4
//       public const string CommentsHeading = "Comments after closing - not a correction"; // spec 9.2 rule 3
//       public const int ReasonMax = ...;                                               // a cap (the R6a reason cap is fine); tests read the constant
//       public static IReadOnlyList<string> TargetKinds { get; }                        // field, time_entry, step, attachment, cost, other (spec 4)
//       public static bool Allowed(string orderStatus);                                 // only "closed" (addenda exist only after the seal, SL2)
//       // field -> message, empty when valid: reason required (blank/whitespace) and capped; targetKind in the list; field needs fieldName;
//       // time_entry, step and attachment need targetId; something to record: newValue, body or an attachment
//       public static IReadOnlyDictionary<string, string> Errors(AddendumInput input);
//       public static int NextSeq(IEnumerable<int> existing);                           // max + 1, 1 for the first (per order)
//   }
//   public static class CorrectionRouting                                              // F107: one "Ask for a fix" entry point, routed by status
//   {
//       public const string TimeEntryCorrection = "time_entry_correction";             // R5a TE4 (open orders)
//       public const string CorrectionRequest = "work_order_correction_request";       // SL3 (Closed orders)
//       public static string For(string orderStatus);
//   }
//   public static class CorrectionRequestStates { public const string Requested = "requested", Filed = "filed", Declined = "declined";
//       public static bool CanDecide(string state); }                                 // only requested
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R6b: the addendum and correction-request rules as pure functions (WOM-30 AC1, AC5; WOM-64 AC4 labels; Closeout spec 4, 6.3 SL2-SL4,
/// 9.2 rules 3-4; contract F105, F107, F112). AddendumTests and CorrectionRequestTests (integration) prove the HTTP side.
/// </summary>
public sealed class AddendumRulesTests
{
    private static AddendumInput Valid(string? reason = "Wrong part number recorded", string? kind = "other", Guid? target = null, string? field = null, string? newValue = null,
        string? body = "Correct belt is B-88", bool attachment = false) =>
        new(reason, kind, target, field, newValue, body, null, attachment);

    [Fact] // spec 4: the six target kinds, in the spec's order
    public void WOM30_GivenRules_WhenTargetKindsRead_ThenSpecList()
    {
        Assert.Equal(["field", "time_entry", "step", "attachment", "cost", "other"], AddendumRules.TargetKinds.ToArray());
    }

    [Theory] // SL2: addenda exist only on a sealed (Closed) order; every other status edits normally or not at all
    [InlineData("closed", true)]
    [InlineData("completed", false)]
    [InlineData("in_progress", false)]
    [InlineData("cancelled", false)]
    [InlineData("draft", false)]
    public void WOM30_GivenStatus_WhenAddendumAllowed_ThenOnlyClosed(string status, bool allowed) => Assert.Equal(allowed, AddendumRules.Allowed(status));

    [Fact] // WOM-30-AC1: a valid addendum has no errors
    public void WOM30_AC1_GivenValidAddendum_WhenChecked_ThenNoErrors() => Assert.Empty(AddendumRules.Errors(Valid()));

    [Theory] // SL2 "reason required": null, empty and whitespace-only are no reason
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void WOM30_GivenNoReason_WhenChecked_ThenReasonError(string? reason) => Assert.True(AddendumRules.Errors(Valid(reason: reason)).ContainsKey("reason"));

    [Fact] // checklist "max length + 1": the reason at the cap passes, one over fails
    public void WOM30_GivenReasonAtAndOverCap_WhenChecked_ThenOnlyOverFails()
    {
        Assert.False(AddendumRules.Errors(Valid(reason: new string('r', AddendumRules.ReasonMax))).ContainsKey("reason"));
        Assert.True(AddendumRules.Errors(Valid(reason: new string('r', AddendumRules.ReasonMax + 1))).ContainsKey("reason"));
    }

    [Theory] // spec 4: a target kind outside the list (or none) is an error on targetKind
    [InlineData(null)]
    [InlineData("")]
    [InlineData("signature")]
    [InlineData("FIELD")]
    public void WOM30_GivenUnknownTargetKind_WhenChecked_ThenTargetKindError(string? kind) => Assert.True(AddendumRules.Errors(Valid(kind: kind)).ContainsKey("targetKind"));

    [Fact] // WOM-30-AC1 "field, new value, reason": a field addendum names the field
    public void WOM30_AC1_GivenFieldWithoutName_WhenChecked_ThenFieldNameError()
    {
        Assert.True(AddendumRules.Errors(Valid(kind: "field", target: Guid.NewGuid(), field: null, newValue: "B-88", body: null)).ContainsKey("fieldName"));
        Assert.Empty(AddendumRules.Errors(Valid(kind: "field", target: Guid.NewGuid(), field: "title", newValue: "B-88", body: null)));
    }

    [Theory] // spec 4 target_id: a time entry, a step and an attachment addendum point at the record
    [InlineData("time_entry")]
    [InlineData("step")]
    [InlineData("attachment")]
    public void WOM30_GivenRecordTargetWithoutId_WhenChecked_ThenTargetIdError(string kind)
    {
        Assert.True(AddendumRules.Errors(Valid(kind: kind, target: null)).ContainsKey("targetId"));
        Assert.False(AddendumRules.Errors(Valid(kind: kind, target: Guid.NewGuid())).ContainsKey("targetId"));
    }

    [Fact] // an addendum records something: no new value, no text and no attachment is an error; an attachment alone is enough (WOM-23 AC3)
    public void WOM30_GivenNothingToRecord_WhenChecked_ThenError()
    {
        Assert.NotEmpty(AddendumRules.Errors(Valid(newValue: null, body: "  ", attachment: false)));
        Assert.Empty(AddendumRules.Errors(Valid(kind: "other", newValue: null, body: null, attachment: true)));
    }

    [Theory] // SL2 seq per order: 1 for the first, max + 1 after (gaps never reused)
    [InlineData(new int[0], 1)]
    [InlineData(new[] { 1 }, 2)]
    [InlineData(new[] { 1, 2, 3 }, 4)]
    [InlineData(new[] { 3, 1 }, 4)]
    public void WOM30_GivenExistingSeqs_WhenNext_ThenMaxPlusOne(int[] existing, int next) => Assert.Equal(next, AddendumRules.NextSeq(existing));

    [Fact] // F112 / WOM-64-AC4 / spec 9.2 rules 3-4: the labels a screen and a print use, word for word
    public void WOM64_AC4_GivenLabels_WhenRead_ThenAddendumAndCommentWords()
    {
        Assert.Equal("Addendum", AddendumRules.Label);
        Assert.Equal("Comment (not an addendum)", AddendumRules.CommentLabel);
        Assert.Equal("Comments after closing - not a correction", AddendumRules.CommentsHeading);
    }

    [Theory] // F107: one "Ask for a fix" entry point routed by status - a Closed order makes a correction request, any open order the R5a time correction
    [InlineData("closed", "work_order_correction_request")]
    [InlineData("in_progress", "time_entry_correction")]
    [InlineData("on_hold", "time_entry_correction")]
    [InlineData("completed", "time_entry_correction")]
    public void WOM30_AC5_GivenStatus_WhenAskForFixRouted_ThenByStatus(string status, string route)
    {
        Assert.Equal(route, CorrectionRouting.For(status));
        Assert.Equal(CorrectionRouting.CorrectionRequest, CorrectionRouting.For("closed"));
        Assert.Equal(CorrectionRouting.TimeEntryCorrection, CorrectionRouting.For("in_progress"));
    }

    [Theory] // SL4: only a requested correction can be filed or declined; filed and declined are final
    [InlineData("requested", true)]
    [InlineData("filed", false)]
    [InlineData("declined", false)]
    public void WOM30_GivenRequestState_WhenDecided_ThenOnlyRequested(string state, bool canDecide)
    {
        Assert.Equal(canDecide, CorrectionRequestStates.CanDecide(state));
        Assert.Equal("requested", CorrectionRequestStates.Requested);
        Assert.Equal("filed", CorrectionRequestStates.Filed);
        Assert.Equal("declined", CorrectionRequestStates.Declined);
    }
}
