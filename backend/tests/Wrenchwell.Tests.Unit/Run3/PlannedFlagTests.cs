// Run 3 R7a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R7A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure; Developer rules at Gate 3).
//   public static class PlanningSeams
//   {
//       public const string NotEvaluated = "Not evaluated";          // WOM-07-AC3: never "No" for an unknown value
//       public const string PlannedLockedCode = "planned_locked";    // PATCH plannedWork=false on a generated or PM-linked order
//       // F128 / WOM-07-AC2 / WOM-45-AC4: generated or PM-linked orders are planned whatever was chosen; otherwise the choice, else the
//       // type default (the API keeps accepting null: the "required, no default" rule is the add form's)
//       public static bool EffectivePlanned(bool? chosen, bool typeDefault, bool generated, Guid? pmScheduleId);
//       public static bool PlannedLocked(bool generated, Guid? pmScheduleId);
//       // a change of the planned flag: null when allowed; PlannedLockedCode when it would set a locked order to false
//       public static string? PlannedChange(bool newValue, bool generated, Guid? pmScheduleId);
//       // the broke-in display: null -> NotEvaluated, true -> "Yes", false -> "No"
//       public static string BrokeInLabel(bool? value);
//       // WOM-07-AC3 "nothing counts null as reactive": only an explicit true counts as broke-in (null is unknown, not false)
//       public static bool CountsAsBrokeIn(bool? value);
//   }
//   public interface IScheduleFreezePoint   // spec 7.4 / 10.4 seam; the Run 3 implementation answers null (Module B absent)
//   {
//       Task<DateTimeOffset?> FreezePointAsync(Guid siteId, DateOnly week, CancellationToken ct = default);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R7a: the planning seams as pure rules (WOM-07 AC1-AC3, WOM-45 AC2/AC4; spec 4.1, 7.4, 10.4; F128). SeamTests (integration)
/// proves the API, the override and the audit.
/// </summary>
public sealed class PlannedFlagTests
{
    private static readonly Guid Pm = Guid.CreateVersion7();

    [Theory] // WOM-07-AC1: a manual order stores the choice; null takes the type default (the API path)
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    public void WOM07_AC1_GivenManualOrder_WhenPlannedResolved_ThenChoiceElseTypeDefault(bool? chosen, bool typeDefault, bool expected)
    {
        Assert.Equal(expected, PlanningSeams.EffectivePlanned(chosen, typeDefault, generated: false, pmScheduleId: null));
    }

    [Theory] // WOM-07-AC2 / WOM-45-AC4: generated or PM-linked means planned, even when No was chosen
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void WOM45_AC4_GivenGeneratedOrPmLinked_WhenPlannedResolved_ThenYes(bool generated, bool linked)
    {
        Assert.True(PlanningSeams.EffectivePlanned(false, false, generated, linked ? Pm : null));
        Assert.True(PlanningSeams.EffectivePlanned(null, false, generated, linked ? Pm : null));
        Assert.True(PlanningSeams.PlannedLocked(generated, linked ? Pm : null));
    }

    [Fact] // WOM-07-AC2: the planner cannot set a generated order to No; Yes stays allowed; a manual order may change either way
    public void WOM07_AC2_GivenGeneratedOrder_WhenSetToNo_ThenRefusedWithCode()
    {
        Assert.Equal(PlanningSeams.PlannedLockedCode, PlanningSeams.PlannedChange(false, generated: true, pmScheduleId: null));
        Assert.Equal(PlanningSeams.PlannedLockedCode, PlanningSeams.PlannedChange(false, generated: false, pmScheduleId: Pm));
        Assert.Null(PlanningSeams.PlannedChange(true, generated: true, pmScheduleId: Pm));
        Assert.Null(PlanningSeams.PlannedChange(false, generated: false, pmScheduleId: null));
        Assert.False(PlanningSeams.PlannedLocked(false, null));
    }

    [Theory] // WOM-07-AC3: the broke-in value shows "Not evaluated" when unknown, never "No"
    [InlineData(null, "Not evaluated")]
    [InlineData(true, "Yes")]
    [InlineData(false, "No")]
    public void WOM07_AC3_GivenBrokeIn_WhenLabelled_ThenNotEvaluatedForNull(bool? value, string label)
    {
        Assert.Equal(label, PlanningSeams.BrokeInLabel(value));
        Assert.Equal("Not evaluated", PlanningSeams.NotEvaluated);
    }

    [Theory] // WOM-07-AC3 "no report counts null as reactive": only an explicit true counts
    [InlineData(null, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void WOM07_AC3_GivenBrokeIn_WhenCounted_ThenNullIsNotCounted(bool? value, bool counts)
    {
        Assert.Equal(counts, PlanningSeams.CountsAsBrokeIn(value));
    }

    [Fact] // spec 7.4 / 10.4: the freeze point seam exists as a contract interface (its Run 3 implementation answers null)
    public void WOM07_GivenContracts_WhenSearched_ThenScheduleFreezePointSeamExists()
    {
        var t = typeof(PlanningSeams).Assembly.GetTypes().SingleOrDefault(x => x.Name == "IScheduleFreezePoint");
        Assert.NotNull(t);
        Assert.True(t!.IsInterface);
    }
}
