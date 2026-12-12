// Run 3 R6a (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R6A (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
//   public sealed record ThreeTapFacts(string Level, bool PlannedWork, bool VerificationRequired, bool RequiredValueStepEmpty, bool GateNeedsAcknowledgement);
//   public static class ThreeTap
//   {
//       public const string RequiredStepEmpty = "required_step_empty";       // a required number, photo or signature step is empty
//       public const string FailureRequired = "failure_required";            // FailureRules.Required(level, planned, false)
//       public const string VerificationRequired = "verification_required";  // the computed mode is not "none"
//       // Closeout spec 11 "Not offered when ...": the blockers in this order; empty = the 3-tap path is offered. An acknowledgement
//       // is NOT a blocker: it lengthens the path by exactly that step.
//       public static IReadOnlyList<string> Blockers(ThreeTapFacts facts);
//       public static bool Offered(ThreeTapFacts facts);
//       // F99 implicit start: approved, planned or scheduled AND nothing to acknowledge
//       public static bool ImplicitStart(string status, bool gateNeedsAcknowledgement);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R6a: when the 3-tap routine closeout is offered and when the start is implicit (Closeout spec 11; MOB-24 AC1/AC2; contract F99).
/// ThreeTapTests (integration) proves the HTTP side; run3-r6a.spec.ts measures the taps.
/// </summary>
public sealed class ThreeTapEligibilityTests
{
    private static ThreeTapFacts Routine => new("routine", true, false, false, false);

    [Fact] // MOB-24-AC1: routine, planned, no verification, nothing empty -> offered with no blocker
    public void MOB24_AC1_GivenRoutine_WhenChecked_ThenOffered()
    {
        Assert.Empty(ThreeTap.Blockers(Routine));
        Assert.True(ThreeTap.Offered(Routine));
    }

    [Fact] // spec 11: a required number/photo/signature step empty -> not offered
    public void MOB24_GivenRequiredValueStepEmpty_WhenChecked_ThenNotOffered()
    {
        var f = Routine with { RequiredValueStepEmpty = true };
        Assert.Equal([ThreeTap.RequiredStepEmpty], ThreeTap.Blockers(f));
        Assert.False(ThreeTap.Offered(f));
    }

    [Theory] // MOB-24-AC2: failure data required (breakdown; unplanned safety-critical) -> not offered
    [InlineData("breakdown", true)]
    [InlineData("breakdown", false)]
    [InlineData("safety_critical", false)]
    public void MOB24_AC2_GivenFailureDataRequired_WhenChecked_ThenNotOffered(string level, bool planned)
    {
        var f = Routine with { Level = level, PlannedWork = planned };
        Assert.Contains(ThreeTap.FailureRequired, ThreeTap.Blockers(f));
        Assert.False(ThreeTap.Offered(f));
    }

    [Fact] // MOB-24-AC2: verification required (safety flag, out of service, type) -> not offered; planned safety-critical blocks on verification only
    public void MOB24_AC2_GivenVerificationRequired_WhenChecked_ThenNotOffered()
    {
        Assert.Equal([ThreeTap.VerificationRequired], ThreeTap.Blockers(Routine with { VerificationRequired = true }));
        Assert.Equal([ThreeTap.VerificationRequired], ThreeTap.Blockers(new ThreeTapFacts("safety_critical", true, true, false, false)));
    }

    [Fact] // every blocker is listed (the screen names each in words)
    public void MOB24_GivenEverythingMissing_WhenChecked_ThenAllBlockersListed()
    {
        var f = new ThreeTapFacts("breakdown", false, true, true, true);
        Assert.Equal(new[] { ThreeTap.RequiredStepEmpty, ThreeTap.FailureRequired, ThreeTap.VerificationRequired }.Order(), ThreeTap.Blockers(f).Order());
    }

    [Fact] // spec 11: an acknowledgement lengthens the path but does not block it
    public void MOB24_GivenAcknowledgementNeeded_WhenChecked_ThenStillOffered() =>
        Assert.True(ThreeTap.Offered(Routine with { GateNeedsAcknowledgement = true }));

    [Theory] // F99 implicit start: approved, planned, scheduled with nothing to acknowledge; never with an acknowledgement or from other statuses
    [InlineData("approved", false, true)]
    [InlineData("planned", false, true)]
    [InlineData("scheduled", false, true)]
    [InlineData("approved", true, false)]
    [InlineData("in_progress", false, false)]
    [InlineData("draft", false, false)]
    [InlineData("on_hold", false, false)]
    [InlineData("pending_approval", false, false)]
    public void MOB24_GivenStatusAndGate_WhenImplicitStartChecked_ThenOnlyFromReadyStatusesWithNothingToAcknowledge(string status, bool ack, bool implicitStart) =>
        Assert.Equal(implicitStart, ThreeTap.ImplicitStart(status, ack));
}
