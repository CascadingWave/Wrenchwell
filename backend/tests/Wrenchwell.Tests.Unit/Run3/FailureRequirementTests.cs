// Run 3 R6a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R6A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
//   public sealed record FailurePick(Guid? ObservedFailureId, Guid? CauseId, Guid? MechanismId, Guid? FailedComponentId, Guid? HowDetectedId, Guid? RemedyId);
//   public static class FailureRules
//   {
//       public const int OtherTextMax = 200;   // the lean cap (WOM-20), a constant, not a setting
//       // the kinds in display order: observed_failure, cause, mechanism, failed_component, how_detected, remedy
//       public static IReadOnlyList<string> Kinds { get; }
//       // F97 required set (mechanism optional): observed_failure, cause, failed_component, how_detected, remedy
//       public static IReadOnlyList<string> RequiredKinds { get; }
//       // Closeout spec 8.1: breakdown always; safety_critical when unplanned; regulated_inspection for an asset with a failed result; routine never
//       public static bool Required(string level, bool plannedWork, bool assetFailed);
//       // the required kinds with no pick, in display order
//       public static IReadOnlyList<string> Missing(FailurePick pick);
//       // the "Other" free text: null or up to OtherTextMax characters
//       public static bool OtherTextWithinCap(string? text);
//       // the kinds shown under closeout.failure_fields_max (1-6): the optional mechanism is the first to go
//       public static IReadOnlyList<string> VisibleKinds(int failureFieldsMax);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R6a: when failure data is required and what is missing (Closeout spec 8; WOM-20; WOM-03 AC2; contract F97). CloseoutCompleteTests
/// (integration) proves the HTTP side.
/// </summary>
public sealed class FailureRequirementTests
{
    [Theory] // spec 8.1 per level and planned flag (and the failed-asset rule for regulated inspections)
    [InlineData("routine", false, false, false)]
    [InlineData("routine", true, true, false)]
    [InlineData("breakdown", true, false, true)]
    [InlineData("breakdown", false, false, true)]
    [InlineData("safety_critical", false, false, true)]
    [InlineData("safety_critical", true, false, false)]
    [InlineData("regulated_inspection", true, false, false)]
    [InlineData("regulated_inspection", true, true, true)]
    [InlineData("regulated_inspection", false, true, true)]
    public void WOM20_GivenLevelPlannedAndOutcome_WhenRequirementChecked_ThenSpecTable(string level, bool planned, bool assetFailed, bool required) =>
        Assert.Equal(required, FailureRules.Required(level, planned, assetFailed));

    [Fact] // F97: the required set is five kinds; mechanism optional
    public void WOM20_GivenRequiredKinds_WhenRead_ThenFiveWithoutMechanism()
    {
        Assert.Equal(["observed_failure", "cause", "failed_component", "how_detected", "remedy"], FailureRules.RequiredKinds);
        Assert.Equal(["observed_failure", "cause", "mechanism", "failed_component", "how_detected", "remedy"], FailureRules.Kinds);
    }

    [Fact] // WOM-20-AC1: each missing field is named; nothing picked names all five; mechanism never listed
    public void WOM20_AC1_GivenPartialPick_WhenMissingListed_ThenEachRequiredKindNamed()
    {
        var none = new FailurePick(null, null, null, null, null, null);
        Assert.Equal(FailureRules.RequiredKinds, FailureRules.Missing(none));
        Func<Guid> g = Guid.CreateVersion7;
        var three = new FailurePick(g(), g(), null, null, null, g());
        Assert.Equal(["failed_component", "how_detected"], FailureRules.Missing(three));
        var full = new FailurePick(g(), g(), null, g(), g(), g());
        Assert.Empty(FailureRules.Missing(full));
    }

    [Theory] // WOM-20-AC3 boundaries: other text cap 200 (null fine; 200 fine; 201 refused)
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(200, true)]
    [InlineData(201, false)]
    [InlineData(1000, false)]
    public void WOM20_AC3_GivenOtherTextLength_WhenChecked_ThenCappedAt200(int length, bool ok)
    {
        Assert.Equal(ok, FailureRules.OtherTextWithinCap(new string('x', length)));
        Assert.True(FailureRules.OtherTextWithinCap(null));
        Assert.Equal(200, FailureRules.OtherTextMax);
    }

    [Fact] // spec 7 / 8.4: the visible-fields cap (default 6) drops the optional mechanism first; at 6 all kinds show
    public void WOM20_GivenFailureFieldsMax_WhenVisibleKindsComputed_ThenMechanismDroppedFirst()
    {
        Assert.Equal(FailureRules.Kinds, FailureRules.VisibleKinds(6));
        Assert.Equal(FailureRules.RequiredKinds, FailureRules.VisibleKinds(5));
    }
}
