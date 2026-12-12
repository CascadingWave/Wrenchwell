// Run 3 R4b (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R4B (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3).
//   public sealed record GatePermit(Guid PermitTemplateId, string Name, bool LegallyRequired, bool Current);   // a required permit and whether a current one is on file
//   public sealed record GateStep(Guid StepId, string Label, string BlockMode, bool Passed);                      // a before_start step; BlockMode "hard" | "warn_reason"
//   public sealed record GateInput(bool HasSafetyItems, bool Acknowledged, IReadOnlyList<GatePermit> Permits, IReadOnlyList<GateStep> BeforeStartSteps,
//       bool Evaluable);                                                                                           // Evaluable false = a service could not be asked (fail closed)
//   public sealed record GateMissing(string Kind, string Name, bool Hard, string Message);                      // Kind "acknowledgement" | "permit" | "step" | "unavailable"
//   public sealed record GateResult(bool Ready, IReadOnlyList<GateMissing> Missing)
//   {
//       public bool HasHard => Missing.Any(m => m.Hard);
//   }
//   public static class StartGate
//   {
//       public const string Blocked = "wo_gate_blocked";
//       public static GateResult Evaluate(GateInput input);
//       // WO9: null = the start may proceed; "wo_gate_blocked" when any hard item is missing, or a soft item is missing and no reason
//       //   was given (a blank or whitespace reason is no reason)
//       public static string? StartRefusal(GateResult result, string? gateReason);
//       // domain rule 5: the gate applies to the start transition only (never complete, close, hold, release, cancel)
//       public static bool AppliesTo(string transition);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R4b: the start gate as a pure function (Checklists spec 8 table; WOM-27; D8; contract F65): panel acknowledgement required in
/// both modes, legally required permit = hard (no override), internal permit = soft (reason), before_start hard/warn_reason, fail
/// closed when the gate cannot be evaluated, never blocks complete. StartGateTests (integration) proves the HTTP side.
/// </summary>
public sealed class StartGateTests
{
    private static GatePermit Permit(string name, bool legal, bool current) => new(Guid.CreateVersion7(), name, legal, current);

    private static GateStep Step(string label, string mode, bool passed) => new(Guid.CreateVersion7(), label, mode, passed);

    private static GateInput In(bool ack = true, GatePermit[]? permits = null, GateStep[]? steps = null, bool evaluable = true, bool hasItems = true) =>
        new(hasItems, ack, permits ?? [], steps ?? [], evaluable);

    [Fact] // everything in place: ready, nothing missing, the start proceeds without a reason
    public void WOM27_GivenAllConditionsMet_WhenEvaluated_ThenReady()
    {
        var r = StartGate.Evaluate(In(permits: [Permit("Hot work permit", true, true)], steps: [Step("Isolate", "hard", true)]));
        Assert.True(r.Ready);
        Assert.Empty(r.Missing);
        Assert.Null(StartGate.StartRefusal(r, null));
    }

    [Fact] // WOM-27-AC1: a legally required permit missing or not current is hard, named, and a reason never overrides it
    public void WOM27_AC1_GivenLegallyRequiredPermitNotCurrent_WhenStarting_ThenHardBlockNamingPermitNoOverride()
    {
        var r = StartGate.Evaluate(In(permits: [Permit("Hot work permit", true, false)]));
        Assert.False(r.Ready);
        var m = Assert.Single(r.Missing);
        Assert.Equal("permit", m.Kind);
        Assert.Equal("Hot work permit", m.Name);
        Assert.True(m.Hard);
        Assert.Contains("Hot work permit", m.Message, StringComparison.Ordinal);
        Assert.Equal(StartGate.Blocked, StartGate.StartRefusal(r, null));
        Assert.Equal(StartGate.Blocked, StartGate.StartRefusal(r, "Permit office closed"));
    }

    [Theory] // WOM-27-AC2: an internal permit missing is soft: refused without a reason (blank and whitespace are no reason), allowed with one
    [InlineData(null, StartGate.Blocked)]
    [InlineData("", StartGate.Blocked)]
    [InlineData("   ", StartGate.Blocked)]
    [InlineData("Permit office closed overnight", null)]
    public void WOM27_AC2_GivenInternalPermitMissing_WhenStarting_ThenReasonDecides(string? reason, string? expected)
    {
        var r = StartGate.Evaluate(In(permits: [Permit("Internal work permit", false, false)]));
        Assert.False(r.Ready);
        Assert.False(Assert.Single(r.Missing).Hard);
        Assert.Equal(expected, StartGate.StartRefusal(r, reason));
    }

    [Fact] // spec 8: the panel acknowledgement is required in both modes; missing it is hard (no reason overrides it)
    public void WOM26_GivenPanelNotAcknowledged_WhenStarting_ThenHardAcknowledgementMissing()
    {
        var r = StartGate.Evaluate(In(ack: false));
        var m = Assert.Single(r.Missing);
        Assert.Equal("acknowledgement", m.Kind);
        Assert.True(m.Hard);
        Assert.Equal(StartGate.Blocked, StartGate.StartRefusal(r, "I read it, honest"));
    }

    [Fact] // Closeout spec 11 "implicit start": an order with no safety items has nothing to acknowledge
    public void WOM27_GivenNoSafetyItems_WhenNotAcknowledged_ThenNotMissing()
    {
        var r = StartGate.Evaluate(In(ack: false, hasItems: false));
        Assert.True(r.Ready);
        Assert.Empty(r.Missing);
    }

    [Fact] // spec 8: a before_start step with hard not passed refuses the start naming the step; warn_reason needs a reason; passed steps are not listed
    public void WOM27_GivenBeforeStartSteps_WhenEvaluated_ThenHardAndWarnListedNamed()
    {
        var r = StartGate.Evaluate(In(steps: [Step("Isolate and lock out", "hard", false), Step("Walk the area", "warn_reason", false), Step("Gas test", "hard", true)]));
        Assert.Equal(2, r.Missing.Count);
        Assert.Contains(r.Missing, m => m.Kind == "step" && m.Name == "Isolate and lock out" && m.Hard);
        Assert.Contains(r.Missing, m => m.Kind == "step" && m.Name == "Walk the area" && !m.Hard);
        Assert.DoesNotContain(r.Missing, m => m.Name == "Gas test");
        Assert.Equal(StartGate.Blocked, StartGate.StartRefusal(r, "Reason given"));

        var warnOnly = StartGate.Evaluate(In(steps: [Step("Walk the area", "warn_reason", false)]));
        Assert.Equal(StartGate.Blocked, StartGate.StartRefusal(warnOnly, null));
        Assert.Null(StartGate.StartRefusal(warnOnly, "Area walked by the shift lead"));
    }

    [Fact] // spec 8 / UI Standard 9.4: the refusal lists exactly what is missing - every item, each once
    public void WOM27_GivenSeveralMissing_WhenEvaluated_ThenEachListedOnce()
    {
        var r = StartGate.Evaluate(In(ack: false, permits: [Permit("Hot work permit", true, false), Permit("Confined space permit", true, true), Permit("Internal work permit", false, false)],
            steps: [Step("Isolate and lock out", "hard", false)]));
        Assert.Equal(4, r.Missing.Count);
        Assert.Equal(r.Missing.Count, r.Missing.Select(m => m.Kind + "|" + m.Name).Distinct().Count());
        Assert.DoesNotContain(r.Missing, m => m.Name == "Confined space permit");
    }

    [Theory] // WOM-27-AC5 / PD4: when the gate cannot be evaluated it fails closed (hard, even with a reason) and says to try again; a timeout is never a pass
    [InlineData(null)]
    [InlineData("Supervisor said go")]
    public void WOM27_AC5_GivenGateNotEvaluable_WhenStarting_ThenFailClosedWithRetryMessage(string? reason)
    {
        var r = StartGate.Evaluate(In(evaluable: false));
        Assert.False(r.Ready);
        var m = Assert.Single(r.Missing);
        Assert.Equal("unavailable", m.Kind);
        Assert.True(m.Hard);
        Assert.Contains("confirm the permit", m.Message, StringComparison.OrdinalIgnoreCase); // spec 8 "Cannot confirm..." / AC5 "Could not confirm..." (Gate 3)
        Assert.Contains("try again", m.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(StartGate.StartRefusal(r, reason));
    }

    [Theory] // WOM-27-AC4 / domain rule 5: the gate is a start gate only - it never blocks complete or close (or any other transition)
    [InlineData("start", true)]
    [InlineData("complete", false)]
    [InlineData("close", false)]
    [InlineData("hold", false)]
    [InlineData("release", false)]
    [InlineData("cancel", false)]
    public void WOM27_AC4_GivenTransition_WhenAsked_ThenGateAppliesToStartOnly(string transition, bool applies) => Assert.Equal(applies, StartGate.AppliesTo(transition));
}
