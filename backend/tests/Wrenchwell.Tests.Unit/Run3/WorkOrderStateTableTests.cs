using System.Reflection;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R1a: the pure work order state table (WorkOrders spec 6.1, the accepted A9 matrix; WOM-04 test notes "matrix
/// table-driven test of every pair"). Contract: WorkOrderStateTable.Rows (Transition, From, To, Event),
/// TryGet(from, transition, out to), AllowedFrom(status); WorkOrderEvents constants.
/// "release" goes back to the stored prior status, so its target is not asserted here (the integration tests do).
/// create and import have no "from" status; they are asserted on Rows only.
/// </summary>
public sealed class WorkOrderStateTableTests
{
    public static readonly string[] Statuses =
        ["draft", "pending_approval", "approved", "planned", "scheduled", "in_progress", "on_hold", "completed", "closed", "cancelled", "declined"];

    public static readonly string[] Transitions =
        ["create", "submit", "approve", "decline", "plan", "schedule", "unschedule", "start", "hold", "release", "complete", "return", "close", "reopen", "cancel", "import"];

    /// <summary>Spec 6.1 WO2..WO16 (WO18 shares approve from draft): (from, transition, to); to = null for release (prior status).</summary>
    public static readonly (string From, string Transition, string? To)[] Legal =
    [
        ("draft", "submit", "pending_approval"),
        ("draft", "approve", "approved"),
        ("pending_approval", "approve", "approved"),
        ("pending_approval", "decline", "declined"),
        ("approved", "plan", "planned"),
        ("approved", "schedule", "scheduled"),
        ("planned", "schedule", "scheduled"),
        ("scheduled", "unschedule", "planned"),
        ("approved", "start", "in_progress"),
        ("planned", "start", "in_progress"),
        ("scheduled", "start", "in_progress"),
        ("approved", "hold", "on_hold"),
        ("planned", "hold", "on_hold"),
        ("scheduled", "hold", "on_hold"),
        ("in_progress", "hold", "on_hold"),
        ("on_hold", "release", null),
        ("in_progress", "complete", "completed"),
        ("completed", "return", "in_progress"),
        ("completed", "close", "closed"),
        ("closed", "reopen", "in_progress"),
        ("draft", "cancel", "cancelled"),
        ("pending_approval", "cancel", "cancelled"),
        ("approved", "cancel", "cancelled"),
        ("planned", "cancel", "cancelled"),
        ("scheduled", "cancel", "cancelled"),
        ("in_progress", "cancel", "cancelled"),
        ("on_hold", "cancel", "cancelled"),
    ];

    public static TheoryData<string, string, string?> LegalPairs()
    {
        var d = new TheoryData<string, string, string?>();
        foreach (var (f, t, to) in Legal) d.Add(f, t, to);
        return d;
    }

    public static TheoryData<string, string> IllegalPairs()
    {
        var d = new TheoryData<string, string>();
        foreach (var s in Statuses)
        {
            foreach (var t in Transitions)
            {
                if (!Legal.Any(l => l.From == s && l.Transition == t)) d.Add(s, t);
            }
        }

        return d;
    }

    [Theory] // WOM-04 / spec 6.1: every legal pair of the A9 matrix is allowed and lands on its target
    [MemberData(nameof(LegalPairs))]
    public void WOM04_GivenLegalPair_WhenLookedUp_ThenAllowedWithTarget(string from, string transition, string? to)
    {
        Assert.True(WorkOrderStateTable.TryGet(from, transition, out var target), $"{from} -> {transition} is legal");
        if (to is not null) Assert.Equal(to, target);
        Assert.Contains(transition, WorkOrderStateTable.AllowedFrom(from));
    }

    [Theory] // WOM-04 / spec 6.1 "Not permitted: any other pair": every other (status, transition) pair is refused
    [MemberData(nameof(IllegalPairs))]
    public void WOM04_GivenAnyOtherPair_WhenLookedUp_ThenRefused(string from, string transition)
    {
        Assert.False(WorkOrderStateTable.TryGet(from, transition, out _), $"{from} -> {transition} must be refused");
        Assert.DoesNotContain(transition, WorkOrderStateTable.AllowedFrom(from));
    }

    [Theory] // spec 6.1: AllowedFrom(status) is exactly the legal transitions of the status
    [MemberData(nameof(StatusData))]
    public void WOM04_GivenStatus_WhenAllowedFromRead_ThenExactlyTheLegalTransitions(string status)
    {
        var expected = Legal.Where(l => l.From == status).Select(l => l.Transition).Distinct().Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, WorkOrderStateTable.AllowedFrom(status).Distinct().Order(StringComparer.Ordinal).ToArray());
    }

    public static TheoryData<string> StatusData()
    {
        var d = new TheoryData<string>();
        foreach (var s in Statuses) d.Add(s);
        return d;
    }

    [Fact] // spec 6.1: Closed -> In progress only by reopen; Closed has no other exit
    public void WOM04_GivenClosed_WhenLookedUp_ThenOnlyReopenToInProgress()
    {
        Assert.Equal(["reopen"], WorkOrderStateTable.AllowedFrom("closed").Distinct().ToArray());
        Assert.True(WorkOrderStateTable.TryGet("closed", "reopen", out var to));
        Assert.Equal("in_progress", to);
        foreach (var t in Transitions.Where(t => t != "reopen")) Assert.False(WorkOrderStateTable.TryGet("closed", t, out _), $"closed -> {t}");
        Assert.DoesNotContain(WorkOrderStateTable.Rows, r => r.From.Contains("closed") && r.Transition != "reopen");
    }

    [Theory] // spec 6.1: Cancelled and Declined are terminal (no transition out)
    [InlineData("cancelled")]
    [InlineData("declined")]
    public void WOM04_GivenTerminalStatus_WhenLookedUp_ThenNothingAllowed(string status)
    {
        Assert.Empty(WorkOrderStateTable.AllowedFrom(status));
        foreach (var t in Transitions) Assert.False(WorkOrderStateTable.TryGet(status, t, out _), $"{status} -> {t}");
        Assert.DoesNotContain(WorkOrderStateTable.Rows, r => r.From.Contains(status));
    }

    [Fact] // spec 6.1 WO1/WO17: create lands in Draft; import lands in Closed or Cancelled; neither has a from status
    public void WOM04_GivenCreateAndImportRows_WhenRead_ThenTargetsPerSpec()
    {
        var create = WorkOrderStateTable.Rows.Where(r => r.Transition == "create").ToList();
        Assert.NotEmpty(create);
        Assert.All(create, r => Assert.Equal("draft", r.To));
        Assert.All(create, r => Assert.DoesNotContain(r.From, f => Statuses.Contains(f)));
        var import = WorkOrderStateTable.Rows.Where(r => r.Transition == "import").ToList();
        Assert.NotEmpty(import);
        Assert.All(import, r => Assert.Contains(r.To, new[] { "closed", "cancelled" }));
        Assert.All(import, r => Assert.DoesNotContain(r.From, f => Statuses.Contains(f)));
    }

    [Fact] // the table covers every transition code and only the 11 status codes
    public void WOM04_GivenRows_WhenRead_ThenEveryTransitionCodePresentAndOnlyKnownStatuses()
    {
        var rows = WorkOrderStateTable.Rows;
        Assert.Equal(Transitions.Order(StringComparer.Ordinal), rows.Select(r => r.Transition).Distinct().Order(StringComparer.Ordinal));
        Assert.All(rows, r => Assert.All(r.From, f => Assert.Contains(f, Statuses)));
        Assert.All(rows.Where(r => r.Transition != "release"), r => Assert.Contains(r.To, Statuses));
    }

    [Fact] // contract 1 / UI Standard 11: each row's event is three segments workorders.workorder.<x>; one event per transition; different transitions have different events; spec names (released, not resumed)
    public void WOM04_GivenRows_WhenEventsRead_ThenThreeSegmentsAndOnePerTransition()
    {
        var rows = WorkOrderStateTable.Rows;
        Assert.All(rows, r => Assert.Matches(@"^workorders\.workorder\.[a-z][a-z_]*$", r.Event));
        var byTransition = rows.GroupBy(r => r.Transition).ToDictionary(g => g.Key, g => g.Select(r => r.Event).Distinct().ToList());
        Assert.All(byTransition, kv => Assert.True(kv.Value.Count == 1, $"{kv.Key}: {string.Join(", ", kv.Value)}"));
        var events = byTransition.Values.Select(v => v[0]).ToList();
        Assert.Equal(events.Count, events.Distinct().Count());

        var expected = new Dictionary<string, string>
        {
            ["create"] = "workorders.workorder.created", ["submit"] = "workorders.workorder.submitted", ["approve"] = "workorders.workorder.approved",
            ["decline"] = "workorders.workorder.declined", ["plan"] = "workorders.workorder.planned", ["schedule"] = "workorders.workorder.scheduled",
            ["unschedule"] = "workorders.workorder.unscheduled", ["start"] = "workorders.workorder.started", ["hold"] = "workorders.workorder.held",
            ["release"] = "workorders.workorder.released", ["complete"] = "workorders.workorder.completed", ["cancel"] = "workorders.workorder.cancelled",
        };
        foreach (var (t, e) in expected) Assert.Equal(e, byTransition[t][0]);
    }

    [Fact] // contract 1: the R1a row events are WorkOrderEvents constants, and every constant is three segments and unique
    public void WOM04_GivenWorkOrderEvents_WhenRead_ThenConstantsThreeSegmentsUniqueAndCoverExecutedRows()
    {
        var constants = typeof(WorkOrderEvents).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.NotEmpty(constants);
        Assert.All(constants, c => Assert.Matches(@"^workorders\.[a-z][a-z_]*\.[a-z][a-z_]*$", c));
        Assert.Equal(constants.Count, constants.Distinct().Count());
        string[] executed = ["create", "submit", "approve", "decline", "plan", "schedule", "unschedule", "start", "hold", "release", "complete", "cancel"];
        foreach (var r in WorkOrderStateTable.Rows.Where(r => executed.Contains(r.Transition))) Assert.Contains(r.Event, constants);
        Assert.DoesNotContain("workorders.workorder.resumed", constants);
    }

    [Theory] // boundary: unknown or empty codes are refused, never thrown
    [InlineData("", "start")]
    [InlineData("draft", "")]
    [InlineData("Draft", "approve")]
    [InlineData("draft", "Approve")]
    [InlineData("rejected", "approve")]
    [InlineData("in_progress", "resume")]
    public void WOM04_GivenUnknownCodes_WhenLookedUp_ThenRefused(string from, string transition)
    {
        Assert.False(WorkOrderStateTable.TryGet(from, transition, out _));
    }
}
