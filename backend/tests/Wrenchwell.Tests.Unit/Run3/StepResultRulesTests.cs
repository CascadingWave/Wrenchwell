// Run 3 R4a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R4A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
// Uses ChoiceDefinition from ChecklistTemplateRulesTests' header.
//   public static class StepResults { const string Pending = "pending", Passed = "passed", Failed = "failed", Done = "done", Skipped = "skipped",
//       NotApplicable = "not_applicable", NothingFound = "nothing_found"; }
//   public sealed record StepSnapshot(Guid Id, Guid? WorkOrderAssetId, string StepType, string Label, bool Required, string Result, decimal? MinValue,
//       decimal? MaxValue, int? MaxLength, int? MinCount, IReadOnlyList<ChoiceDefinition>? Choices);
//   public sealed record StepInput(string Result, string? Value, string? ChoiceValue, int PhotoCount, string? SkipReason);
//   // Errors: field name -> messages (the ValidationException shape); empty when the input is accepted
//   public sealed record StepOutcome(string Result, string? ValueText, decimal? ValueNumber, bool OutOfTolerance, IReadOnlyDictionary<string, string[]> Errors);
//   public static class StepResultRules
//   {
//       // ST1/ST2/ST3/ST5: the stored outcome of one input on one step (number kept as typed and unrounded; tolerance flags, never blocks;
//       //   a pick-list choice with fails lands as failed; skip needs a reason)
//       public static StepOutcome Evaluate(StepSnapshot step, StepInput input);
//       // spec 7.2: outside [min, max] inclusive; an open bound never flags
//       public static bool OutOfTolerance(decimal value, decimal? min, decimal? max);
//       // ST1 / F56 guard: null when the step may be recorded now; "signature_required" for a signature step (R4b signs);
//       //   "step_locked" when the order is completed or closed; "wo_not_in_progress" when not started (a before_start step may be
//       //   recorded in approved, planned and scheduled)
//       public static string? RecordRefusal(string orderStatus, bool beforeStart, string stepType);
//       // ST4: the required number, photo and signature steps of the scope still pending (non-empty = "nothing found" is refused)
//       public static IReadOnlyList<StepSnapshot> NothingFoundMissing(IReadOnlyList<StepSnapshot> scope);
//       // ST4: the steps "nothing found" passes - the pending check steps of the scope
//       public static IReadOnlyList<Guid> NothingFoundTargets(IReadOnlyList<StepSnapshot> scope);
//       // ST6 guard: null when a follow-up may be created from the step; "step_not_failed" otherwise
//       public static string? FollowUpRefusal(string result);
//       // C10 / F58: the required steps without a result (pending) - completion is refused while any remain
//       public static IReadOnlyList<StepSnapshot> MissingForCompletion(IReadOnlyList<StepSnapshot> steps);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R4a: step recording rules as pure functions (Checklists spec 5, 5.1 ST1-ST6, 7.1, 7.2; contract F55, F56, F58; WOM-13
/// AC4 "unrounded, as typed"). Boundary and edge cases live here (the cheapest layer); WorkOrderStepTests proves the HTTP side.
/// </summary>
public sealed class StepResultRulesTests
{
    private static readonly Guid LineA = Guid.CreateVersion7();
    private static readonly Guid LineB = Guid.CreateVersion7();

    private static StepSnapshot Step(string type, string label = "Step", bool required = true, string result = "pending", decimal? min = null, decimal? max = null,
        int? maxLength = null, int? minCount = null, ChoiceDefinition[]? choices = null, Guid? line = null) =>
        new(Guid.CreateVersion7(), line, type, label, required, result, min, max, maxLength, minCount, choices);

    private static StepInput In(string result, string? value = null, string? choice = null, int photos = 0, string? skip = null) => new(result, value, choice, photos, skip);

    // ============================================================================ number (ST1, 7.2, WOM-13-AC4)

    [Fact] // WOM-13-AC4: 7.125 is kept as typed and unrounded; in range
    public void WOM13_AC4_GivenTypedDecimal_WhenEvaluated_ThenKeptAsTypedAndUnrounded()
    {
        var o = StepResultRules.Evaluate(Step("number", min: 0m, max: 10m), In("done", "7.125"));
        Assert.Empty(o.Errors);
        Assert.Equal("done", o.Result);
        Assert.Equal("7.125", o.ValueText);
        Assert.Equal(7.125m, o.ValueNumber);
        Assert.False(o.OutOfTolerance);
    }

    [Theory] // spec 2.3 "stored as typed": trailing zeros and many decimals are kept in the text; the number is not rounded
    [InlineData("12.50", "12.5")]
    [InlineData("0.000001", "0.000001")]
    [InlineData("3.14159265358979", "3.14159265358979")]
    [InlineData("-4", "-4")]
    public void WOM13_GivenTypedNumber_WhenEvaluated_ThenTextAsTypedAndValueExact(string typed, string expected)
    {
        var o = StepResultRules.Evaluate(Step("number"), In("done", typed));
        Assert.Equal(typed, o.ValueText);
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), o.ValueNumber);
    }

    [Theory] // WOM-13-AC4 / 7.2: 12 is flagged out of range and still recorded (never blocked)
    [InlineData("12")]
    [InlineData("-0.5")]
    public void WOM13_AC4_GivenOutOfRange_WhenEvaluated_ThenFlaggedNotBlocked(string typed)
    {
        var o = StepResultRules.Evaluate(Step("number", min: 0m, max: 10m), In("done", typed));
        Assert.Empty(o.Errors);
        Assert.Equal("done", o.Result);
        Assert.True(o.OutOfTolerance);
        Assert.Equal(typed, o.ValueText);
    }

    [Theory] // 7.2 boundaries: inclusive bounds; just outside flags; open bounds never flag
    [InlineData(0d, 0d, 10d, false)]
    [InlineData(10d, 0d, 10d, false)]
    [InlineData(-0.0001d, 0d, 10d, true)]
    [InlineData(10.0001d, 0d, 10d, true)]
    [InlineData(1000000d, null, null, false)]
    [InlineData(-5d, null, 10d, false)]
    [InlineData(11d, null, 10d, true)]
    [InlineData(-1d, 0d, null, true)]
    [InlineData(1e20d, 0d, 10d, true)]
    public void WOM13_GivenValueAndRange_WhenToleranceChecked_ThenInclusive(double value, double? min, double? max, bool outside) =>
        Assert.Equal(outside, StepResultRules.OutOfTolerance((decimal)value, (decimal?)min, (decimal?)max));

    [Theory] // ST1: a number step needs a number - empty, whitespace, letters and two numbers are field errors on "value"
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("7.1.2")]
    [InlineData("7 8")]
    public void WOM13_ST1_GivenNotANumber_WhenEvaluated_ThenFieldError(string? typed) =>
        Assert.True(StepResultRules.Evaluate(Step("number", min: 0m, max: 10m), In("done", typed)).Errors.ContainsKey("value"));

    // ============================================================================ text, photo, check, pick list

    [Theory] // ST1 text: within max length; one over, empty and whitespace-only are field errors
    [InlineData(20, false)]
    [InlineData(21, true)]
    [InlineData(0, true)]
    public void WOM13_ST1_GivenTextLength_WhenEvaluated_ThenMaxLengthEnforced(int length, bool error) =>
        Assert.Equal(error, StepResultRules.Evaluate(Step("text", maxLength: 20), In("done", new string('t', length))).Errors.Count > 0);

    [Fact] // ST1 text: whitespace only is not a value
    public void WOM13_ST1_GivenWhitespaceText_WhenEvaluated_ThenFieldError() =>
        Assert.True(StepResultRules.Evaluate(Step("text", maxLength: 20), In("done", "    ")).Errors.ContainsKey("value"));

    [Theory] // ST1 photo: min_count photos needed for done
    [InlineData(1, 0, true)]
    [InlineData(1, 1, false)]
    [InlineData(2, 1, true)]
    [InlineData(2, 3, false)]
    public void WOM13_ST1_GivenPhotoCount_WhenEvaluated_ThenMinCountEnforced(int minCount, int photos, bool error) =>
        Assert.Equal(error, StepResultRules.Evaluate(Step("photo", minCount: minCount), In("done", photos: photos)).Errors.Count > 0);

    [Theory] // ST1/ST2 check: passed or failed are explicit; "done" or pending is not a check result
    [InlineData("passed", false)]
    [InlineData("failed", false)]
    [InlineData("done", true)]
    [InlineData("pending", true)]
    public void WOM13_ST1_GivenCheckResult_WhenEvaluated_ThenOnlyPassOrFail(string result, bool error) =>
        Assert.Equal(error, StepResultRules.Evaluate(Step("check"), In(result)).Errors.Count > 0);

    [Fact] // ST2 / 7.1: a pick-list choice with fails lands as failed; another choice is done; an unknown or missing choice is a field error
    public void WOM13_ST2_GivenPickListChoices_WhenEvaluated_ThenFailsChoiceFails()
    {
        ChoiceDefinition[] choices = [new("good", "Good", false), new("weeping", "Weeping", false), new("failed", "Failed", true)];
        var step = Step("pick_list", choices: choices);
        Assert.Equal("failed", StepResultRules.Evaluate(step, In("done", choice: "failed")).Result);
        Assert.Equal("done", StepResultRules.Evaluate(step, In("done", choice: "weeping")).Result);
        Assert.True(StepResultRules.Evaluate(step, In("done", choice: "rusty")).Errors.ContainsKey("choiceValue"));
        Assert.True(StepResultRules.Evaluate(step, In("done")).Errors.ContainsKey("choiceValue"));
    }

    // ============================================================================ skip (ST3)

    [Theory] // ST3: skip needs a reason; null, empty and whitespace are field errors on skipReason
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("No grease nipple fitted", false)]
    public void WOM13_ST3_GivenSkipReason_WhenEvaluated_ThenReasonRequired(string? reason, bool error)
    {
        var o = StepResultRules.Evaluate(Step("number", min: 0m, max: 1m), In("skipped", skip: reason));
        Assert.Equal(error, o.Errors.ContainsKey("skipReason"));
        if (!error) Assert.Equal("skipped", o.Result);
    }

    // ============================================================================ guards (ST1, ST5, F56)

    [Theory] // ST1 / F56 guards by order status and step type
    [InlineData("in_progress", false, "check", null)]
    [InlineData("in_progress", false, "signature", "signature_required")]
    [InlineData("approved", false, "check", "wo_not_in_progress")]
    [InlineData("approved", true, "check", null)]
    [InlineData("planned", true, "check", null)]
    [InlineData("scheduled", true, "check", null)]
    [InlineData("draft", true, "check", "wo_not_in_progress")]
    [InlineData("on_hold", false, "check", "wo_not_in_progress")]
    [InlineData("completed", false, "check", "step_locked")]
    [InlineData("closed", false, "check", "step_locked")]
    [InlineData("cancelled", false, "check", "step_locked")]
    public void WOM13_ST1_GivenOrderStatus_WhenRecordAsked_ThenRefusalOrNull(string status, bool beforeStart, string type, string? code) =>
        Assert.Equal(code, StepResultRules.RecordRefusal(status, beforeStart, type));

    // ============================================================================ nothing found (ST4)

    [Fact] // ST4: refused while a required number, photo or signature step is pending; optional ones and text do not block
    public void WOM13_ST4_GivenRequiredNumberPending_WhenNothingFoundAsked_ThenMissingListed()
    {
        var number = Step("number", "Suction pressure");
        var photo = Step("photo", "Nameplate");
        var scope = new[] { Step("check", "No leaks"), number, photo, Step("number", "Optional", required: false), Step("text", "Notes") };
        Assert.Equal([number.Id, photo.Id], StepResultRules.NothingFoundMissing(scope).Select(s => s.Id).ToArray());
        Assert.Empty(StepResultRules.NothingFoundMissing([Step("check", "No leaks"), Step("number", "Done", result: "done")]));
    }

    [Fact] // ST4: only pending check steps are passed; failed, passed and skipped stay as they are
    public void WOM13_ST4_GivenMixedResults_WhenNothingFound_ThenOnlyPendingChecksTargeted()
    {
        var a = Step("check", "A");
        var b = Step("check", "B", result: "failed");
        var c = Step("check", "C", result: "passed");
        var d = Step("check", "D", result: "skipped");
        var e = Step("check", "E");
        Assert.Equal([a.Id, e.Id], StepResultRules.NothingFoundTargets([a, b, c, d, e, Step("text", "T")]).ToArray());
    }

    [Fact] // ST4 per scope: the caller passes one line's steps - the other line is never touched
    public void WOM13_ST4_GivenLineScope_WhenTargeted_ThenOnlyThatLine()
    {
        var a = Step("check", "Drain", line: LineA);
        var b = Step("check", "Drain", line: LineB);
        var targets = StepResultRules.NothingFoundTargets(new[] { a, b }.Where(s => s.WorkOrderAssetId == LineA).ToList());
        Assert.Equal([a.Id], targets.ToArray());
    }

    // ============================================================================ follow-up and completion (ST6, F58)

    [Theory] // ST6: a follow-up only from a failed step
    [InlineData("failed", null)]
    [InlineData("passed", "step_not_failed")]
    [InlineData("pending", "step_not_failed")]
    [InlineData("done", "step_not_failed")]
    [InlineData("skipped", "step_not_failed")]
    public void WOM14_ST6_GivenResult_WhenFollowUpAsked_ThenFailedOnly(string result, string? code) =>
        Assert.Equal(code, StepResultRules.FollowUpRefusal(result));

    [Fact] // WOM-13-AC1 / F58: the required steps still pending are what blocks completion; optional pending and skipped do not
    public void WOM13_AC1_GivenStepsWithPendingRequired_WhenCompletionChecked_ThenMissingListed()
    {
        var photo = Step("photo", "Photo of nameplate");
        var steps = new[] { Step("number", "Pressure", result: "done"), photo, Step("check", "Optional", required: false), Step("check", "Skipped", result: "skipped") };
        Assert.Equal([photo.Id], StepResultRules.MissingForCompletion(steps).Select(s => s.Id).ToArray());
    }
}
