// Run 3 R3b (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R3B (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3):
//   public static class WorkOrderAssignmentStates { const string Active = "active", Released = "released", Superseded = "superseded"; }
//   public sealed record AssignmentSnapshot(Guid Id, Guid? UserId, Guid? TeamId, string State, DateTimeOffset? AssigneeInactiveAt);
//   public static class WorkOrderCodes { ... const string AlreadyTaken = "wo_already_taken", ReapprovalPending = "reapproval_pending",
//       ExemptionNotConfigured = "exemption_not_configured", ApproveOwnOrder = "approve_own_order", QualificationWarning = "qualification_warning" }
//   public static class WorkOrderAssignmentRules
//   {
//       // spec 6.2: statuses whose orders can sit in the unassigned queue (approved, planned, scheduled)
//       public static IReadOnlyList<string> QueueStatuses { get; }
//       // a row with a live assignee: state active and assignee_inactive_at null
//       public static bool IsLive(AssignmentSnapshot row);
//       // spec 6.2: in the queue = a queue status and no live row (a flagged inactive assignee does not count)
//       public static bool InUnassignedQueue(string status, IReadOnlyList<AssignmentSnapshot> rows);
//       // AS1: exactly one of person or team
//       public static bool ValidTarget(Guid? userId, Guid? teamId);
//       // AS1 guard: null when the order accepts an assignment; else WorkOrderCodes.Sealed (closed, cancelled, declined)
//       public static string? AssignRefusal(string status);
//       // AS2 guard: null when a pick is allowed; WorkOrderCodes.AlreadyTaken when a live person row exists; "wo_not_in_queue" when
//       //   the status is not a queue status or a team holds it
//       public static string? PickRefusal(string status, IReadOnlyList<AssignmentSnapshot> rows);
//       // AS3 guard: null when allowed; "forbidden" when the caller is neither the row's person nor holds work_orders.assign;
//       //   "assignment_not_active" when the row is not active; "wo_in_progress" when the order is In progress and the row's person is
//       //   the executor, unless the caller is a supervisor
//       public static string? ReleaseRefusal(AssignmentSnapshot row, Guid caller, bool callerMayAssign, bool callerIsSupervisor, string status, Guid? executorUserId);
//       // AS3/AS5: the order returns to the queue when no other live row remains once this row leaves
//       public static bool ReturnsToQueue(IReadOnlyList<AssignmentSnapshot> rows, Guid leavingRowId);
//       // WOM-11-AC4: the qualification warning is shown once per order and assignee
//       public static bool ShouldWarn(Guid userId, IEnumerable<Guid> alreadyWarnedOnThisOrder);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R3b: work order assignment rules as pure functions (WorkOrders spec 6.2 AS1-AS5, 6.1 WO9, 7.3; contract F47, F48;
/// WOM-09 test notes "row-version race on pick, group ownership rule"). The database side of the pick race (partial unique index,
/// row version) is proved by the integration suite; this file proves the decisions.
/// </summary>
public sealed class AssignmentRulesTests
{
    private static readonly Guid Ann = Guid.CreateVersion7();
    private static readonly Guid Bob = Guid.CreateVersion7();
    private static readonly Guid Crew = Guid.CreateVersion7();

    private static AssignmentSnapshot Person(Guid user, string state = "active", DateTimeOffset? inactive = null) =>
        new(Guid.CreateVersion7(), user, null, state, inactive);

    private static AssignmentSnapshot Team(Guid team, string state = "active") => new(Guid.CreateVersion7(), null, team, state, null);

    [Fact] // contract codes are the spec strings
    public void WOM09_GivenCodes_WhenRead_ThenContractStrings()
    {
        Assert.Equal("wo_already_taken", WorkOrderCodes.AlreadyTaken);
        Assert.Equal("reapproval_pending", WorkOrderCodes.ReapprovalPending);
        Assert.Equal("exemption_not_configured", WorkOrderCodes.ExemptionNotConfigured);
        Assert.Equal("approve_own_order", WorkOrderCodes.ApproveOwnOrder);
        Assert.Equal("qualification_warning", WorkOrderCodes.QualificationWarning);
        Assert.Equal(["active", "released", "superseded"], new[] { WorkOrderAssignmentStates.Active, WorkOrderAssignmentStates.Released, WorkOrderAssignmentStates.Superseded });
    }

    [Fact] // spec 6.2: the queue statuses are exactly Approved, Planned, Scheduled
    public void WOM09_GivenQueueStatuses_WhenRead_ThenApprovedPlannedScheduled() =>
        Assert.Equal(["approved", "planned", "scheduled"], WorkOrderAssignmentRules.QueueStatuses.Order(StringComparer.Ordinal));

    [Theory] // spec 6.2: in the queue only with a queue status and no live row
    [InlineData("approved", true)]
    [InlineData("planned", true)]
    [InlineData("scheduled", true)]
    [InlineData("draft", false)]
    [InlineData("pending_approval", false)]
    [InlineData("in_progress", false)]
    [InlineData("on_hold", false)]
    [InlineData("completed", false)]
    [InlineData("closed", false)]
    [InlineData("cancelled", false)]
    [InlineData("declined", false)]
    public void WOM09_GivenNoRows_WhenQueueChecked_ThenOnlyQueueStatuses(string status, bool expected) =>
        Assert.Equal(expected, WorkOrderAssignmentRules.InUnassignedQueue(status, []));

    [Fact] // spec 6.2: released and superseded rows and a flagged inactive assignee leave the order in the queue; one live person or team takes it out
    public void WOM09_GivenRowStates_WhenQueueChecked_ThenOnlyLiveRowsCount()
    {
        Assert.True(WorkOrderAssignmentRules.InUnassignedQueue("approved", [Person(Ann, "released"), Person(Bob, "superseded")]));
        Assert.True(WorkOrderAssignmentRules.InUnassignedQueue("approved", [Person(Ann, inactive: DateTimeOffset.UtcNow)]));
        Assert.False(WorkOrderAssignmentRules.InUnassignedQueue("approved", [Person(Ann)]));
        Assert.False(WorkOrderAssignmentRules.InUnassignedQueue("approved", [Team(Crew)]));
        Assert.False(WorkOrderAssignmentRules.IsLive(Person(Ann, inactive: DateTimeOffset.UtcNow)));
        Assert.True(WorkOrderAssignmentRules.IsLive(Team(Crew)));
    }

    [Theory] // AS1 / F47: exactly one of person or team
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void WOM09_GivenTarget_WhenValidated_ThenExactlyOne(bool user, bool team, bool expected) =>
        Assert.Equal(expected, WorkOrderAssignmentRules.ValidTarget(user ? Ann : null, team ? Crew : null));

    [Theory] // AS1 guard: not Closed, Cancelled or Declined
    [InlineData("closed")]
    [InlineData("cancelled")]
    [InlineData("declined")]
    public void WOM09_GivenSealedOrder_WhenAssigning_ThenRefusedSealed(string status) =>
        Assert.Equal(WorkOrderCodes.Sealed, WorkOrderAssignmentRules.AssignRefusal(status));

    [Theory]
    [InlineData("draft")]
    [InlineData("pending_approval")]
    [InlineData("approved")]
    [InlineData("in_progress")]
    [InlineData("on_hold")]
    [InlineData("completed")]
    public void WOM09_GivenOpenOrder_WhenAssigning_ThenAllowed(string status) => Assert.Null(WorkOrderAssignmentRules.AssignRefusal(status));

    [Fact] // AS2 race rule: the second pick sees a live person row and is refused wo_already_taken; a released row does not block
    public void WOM09_GivenLivePersonRow_WhenPicking_ThenAlreadyTaken()
    {
        Assert.Null(WorkOrderAssignmentRules.PickRefusal("approved", []));
        Assert.Null(WorkOrderAssignmentRules.PickRefusal("scheduled", [Person(Ann, "released")]));
        Assert.Equal(WorkOrderCodes.AlreadyTaken, WorkOrderAssignmentRules.PickRefusal("approved", [Person(Ann)]));
        Assert.Null(WorkOrderAssignmentRules.PickRefusal("approved", [Person(Ann, inactive: DateTimeOffset.UtcNow)])); // back in the queue (AS5)
    }

    [Theory] // AS2: only queue orders can be picked
    [InlineData("draft")]
    [InlineData("pending_approval")]
    [InlineData("in_progress")]
    [InlineData("closed")]
    public void WOM09_GivenNonQueueStatus_WhenPicking_ThenNotInQueue(string status) =>
        Assert.Equal("wo_not_in_queue", WorkOrderAssignmentRules.PickRefusal(status, []));

    [Fact] // AS2 / spec 6.2 group rule: an order held by a team is not in the queue (a member starts it instead of picking)
    public void WOM09_GivenTeamHolds_WhenPicking_ThenNotInQueue() =>
        Assert.Equal("wo_not_in_queue", WorkOrderAssignmentRules.PickRefusal("approved", [Team(Crew)]));

    [Fact] // AS3: the assignee or a holder of work_orders.assign may release; anyone else is refused
    public void WOM09_GivenCaller_WhenReleasing_ThenAssigneeOrAssignerOnly()
    {
        var row = Person(Ann);
        Assert.Null(WorkOrderAssignmentRules.ReleaseRefusal(row, Ann, false, false, "approved", null));
        Assert.Null(WorkOrderAssignmentRules.ReleaseRefusal(row, Bob, true, false, "approved", null));
        Assert.Equal("forbidden", WorkOrderAssignmentRules.ReleaseRefusal(row, Bob, false, false, "approved", null));
        Assert.Equal("assignment_not_active", WorkOrderAssignmentRules.ReleaseRefusal(Person(Ann, "released"), Ann, true, true, "approved", null));
    }

    [Fact] // AS3 guard: not while the order is In progress by this person, unless a supervisor; another assignee of the same order may leave
    public void WOM09_GivenInProgressByAssignee_WhenReleasing_ThenOnlySupervisor()
    {
        var row = Person(Ann);
        Assert.Equal("wo_in_progress", WorkOrderAssignmentRules.ReleaseRefusal(row, Ann, false, false, "in_progress", Ann));
        Assert.Equal("wo_in_progress", WorkOrderAssignmentRules.ReleaseRefusal(row, Bob, true, false, "in_progress", Ann));
        Assert.Null(WorkOrderAssignmentRules.ReleaseRefusal(row, Bob, true, true, "in_progress", Ann));
        Assert.Null(WorkOrderAssignmentRules.ReleaseRefusal(Person(Bob), Bob, false, false, "in_progress", Ann));
    }

    [Fact] // AS3 / AS5: the order returns to the queue only when the leaving row was the last live one
    public void WOM09_GivenRows_WhenOneLeaves_ThenQueueOnlyWhenNoneLeft()
    {
        var a = Person(Ann);
        var b = Person(Bob);
        Assert.True(WorkOrderAssignmentRules.ReturnsToQueue([a], a.Id));
        Assert.False(WorkOrderAssignmentRules.ReturnsToQueue([a, b], a.Id));
        Assert.True(WorkOrderAssignmentRules.ReturnsToQueue([a, Person(Bob, inactive: DateTimeOffset.UtcNow)], a.Id));
        Assert.False(WorkOrderAssignmentRules.ReturnsToQueue([a, Team(Crew)], a.Id));
    }

    [Fact] // WOM-11-AC4: warn once per order and person; a different person is warned
    public void WOM11_GivenWarnedBefore_WhenAssignedAgain_ThenNoSecondWarning()
    {
        Assert.True(WorkOrderAssignmentRules.ShouldWarn(Ann, []));
        Assert.False(WorkOrderAssignmentRules.ShouldWarn(Ann, [Ann]));
        Assert.True(WorkOrderAssignmentRules.ShouldWarn(Bob, [Ann]));
    }
}
