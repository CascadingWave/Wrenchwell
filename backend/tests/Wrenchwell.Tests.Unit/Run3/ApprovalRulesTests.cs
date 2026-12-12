// Run 3 R3b (QA, red first). Guarded until the round's types exist; the builder defines RUN3_R3B (or removes the guard).
// Expected contract types (QA proposal; namespace Wrenchwell.Modules.Work.Contracts, pure, no database; Developer rules at Gate 3):
//   public static class WorkOrderApprovalStates
//   {
//       const string Pending = "pending", Approved = "approved", Declined = "declined", ExemptPending = "exempt_pending",
//           ExemptApproved = "exempt_approved", ExemptLapsed = "exempt_lapsed", Superseded = "superseded";
//       static readonly string[] All;   // the seven, in this order
//   }
//   public static class WorkOrderApprovalRules
//   {
//       // spec 6.3: approval applies when the type requires it or the estimate is at or above the threshold; no threshold (null)
//       //   never applies by cost; no estimate never applies by cost
//       public static bool Applies(bool typeApprovalRequired, decimal? estimatedCost, decimal? thresholdUsd);
//       // AP7: an estimate edit after approval opens round n+1 when the latest round is approved, a threshold is set, the new
//       //   estimate is at or above it and higher than the approved estimate snapshot
//       public static bool NeedsReapproval(string? latestState, decimal? approvedEstimate, decimal? newEstimate, decimal? thresholdUsd);
//       // WO9 / AP7: start is blocked while a round after the first is pending (the order stays Approved)
//       public static bool StartBlocked(string? latestState, int latestRound);
//       // WO18 / AP4 guard: null when allowed; "exemption_not_emergency" when the priority is not emergency;
//       //   WorkOrderCodes.ExemptionNotConfigured when after_fact_approval_hours is unset
//       public static string? ExemptionRefusal(bool priorityIsEmergency, decimal? afterFactHours);
//       // AP4: due-by = exempted at + window
//       public static DateTimeOffset DueBy(DateTimeOffset exemptedAt, decimal afterFactHours);
//       // AP6 guard: exempt_pending and now later than due-by (the due-by instant itself is still inside the window)
//       public static bool IsLapsed(string state, DateTimeOffset dueBy, DateTimeOffset now);
//       // F49 separation: WorkOrderCodes.ApproveOwnOrder when the actor, or the approver the actor stands in for (delegation), created
//       //   the order or is the requester of its linked request; else null
//       public static string? SeparationRefusal(Guid actor, Guid? onBehalfOf, Guid createdBy, Guid? requesterUserId);
//       // AP7 round numbering
//       public static int NextRound(int? lastRound);
//   }
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run3;

/// <summary>
/// Run 3 R3b: work order approval rules as pure functions (WorkOrders spec 6.3 AP1-AP7, 6.1 WO2/WO9/WO18; contract F49; WOM-34
/// test notes "threshold check on estimate change, lapse job with a fake clock, own-approval refusal"). Boundaries: "at or above"
/// the threshold applies; the due-by instant itself is not lapsed; amounts are decimal (no floating point).
/// </summary>
public sealed class ApprovalRulesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 3, 15, 0, 0, TimeSpan.Zero);
    private static readonly Guid Creator = Guid.CreateVersion7();
    private static readonly Guid Approver = Guid.CreateVersion7();
    private static readonly Guid Requester = Guid.CreateVersion7();

    [Fact] // spec 6.3 states
    public void WOM34_GivenStates_WhenRead_ThenSpecSeven() =>
        Assert.Equal(["pending", "approved", "declined", "exempt_pending", "exempt_approved", "exempt_lapsed", "superseded"], WorkOrderApprovalStates.All);

    [Theory] // spec 6.3 / WOM-34-AC1, AC2: by type or by cost at or above the threshold; no threshold = never by cost
    [InlineData(false, 750.00, 500.00, true)]
    [InlineData(false, 500.00, 500.00, true)]
    [InlineData(false, 499.99, 500.00, false)]
    [InlineData(false, 0.00, 500.00, false)]
    [InlineData(false, 1000000.00, null, false)]
    [InlineData(false, null, 500.00, false)]
    [InlineData(true, null, null, true)]
    [InlineData(true, 0.00, 500.00, true)]
    public void WOM34_GivenTypeEstimateThreshold_WhenChecked_ThenAppliesAsSpec(bool typeRequired, double? estimate, double? threshold, bool expected) =>
        Assert.Equal(expected, WorkOrderApprovalRules.Applies(typeRequired, (decimal?)estimate, (decimal?)threshold));

    [Fact] // threshold zero (an admin may set it): every estimate including 0 needs approval; a missing estimate does not
    public void WOM34_GivenZeroThreshold_WhenChecked_ThenEveryEstimateApplies()
    {
        Assert.True(WorkOrderApprovalRules.Applies(false, 0m, 0m));
        Assert.False(WorkOrderApprovalRules.Applies(false, null, 0m));
    }

    [Theory] // AP7: raised from below to at/above the threshold after approval -> new round; lowered, unchanged, no threshold or not approved -> none
    [InlineData("approved", 100.00, 2400.00, 500.00, true)]
    [InlineData("approved", 100.00, 500.00, 500.00, true)]
    [InlineData("approved", 100.00, 499.99, 500.00, false)]
    [InlineData("approved", 900.00, 300.00, 500.00, false)]
    [InlineData("approved", 900.00, 900.00, 500.00, false)]
    [InlineData("approved", 100.00, 2400.00, null, false)]
    [InlineData("pending", 100.00, 2400.00, 500.00, false)]
    [InlineData("declined", 100.00, 2400.00, 500.00, false)]
    [InlineData(null, 100.00, 2400.00, 500.00, false)]
    public void WOM34_AP7_GivenEstimateEdit_WhenChecked_ThenReapprovalOnlyWhenRaisedAcross(string? state, double approved, double next, double? threshold, bool expected) =>
        Assert.Equal(expected, WorkOrderApprovalRules.NeedsReapproval(state, (decimal)approved, (decimal)next, (decimal?)threshold));

    [Theory] // WO9 / AP7: start blocked while a later round is pending; round 1 pending is the Pending approval status (not this guard)
    [InlineData("pending", 2, true)]
    [InlineData("pending", 3, true)]
    [InlineData("approved", 2, false)]
    [InlineData("exempt_pending", 1, false)]
    [InlineData(null, 0, false)]
    public void WOM34_AP7_GivenLatestRound_WhenStarting_ThenBlockedOnlyByPendingReapproval(string? state, int round, bool expected) =>
        Assert.Equal(expected, WorkOrderApprovalRules.StartBlocked(state, round));

    [Fact] // WO18 / AP4 guards: emergency priority and a configured window
    public void WOM34_WO18_GivenPriorityAndWindow_WhenExempting_ThenGuarded()
    {
        Assert.Null(WorkOrderApprovalRules.ExemptionRefusal(true, 4m));
        Assert.Equal(WorkOrderCodes.ExemptionNotConfigured, WorkOrderApprovalRules.ExemptionRefusal(true, null));
        Assert.Equal("exemption_not_emergency", WorkOrderApprovalRules.ExemptionRefusal(false, 4m));
    }

    [Fact] // AP4: due-by is the exemption time plus the window (fractional hours allowed)
    public void WOM34_AP4_GivenWindow_WhenExempted_ThenDueByAdded()
    {
        Assert.Equal(T0.AddHours(4), WorkOrderApprovalRules.DueBy(T0, 4m));
        Assert.Equal(T0.AddMinutes(90), WorkOrderApprovalRules.DueBy(T0, 1.5m));
    }

    [Fact] // AP6 boundary: at due-by not lapsed; one second later lapsed; only exempt_pending lapses
    public void WOM34_AP6_GivenDueBy_WhenChecked_ThenLapsedOnlyAfterAndOnlyPending()
    {
        var due = T0.AddHours(4);
        Assert.False(WorkOrderApprovalRules.IsLapsed("exempt_pending", due, due.AddSeconds(-1)));
        Assert.False(WorkOrderApprovalRules.IsLapsed("exempt_pending", due, due));
        Assert.True(WorkOrderApprovalRules.IsLapsed("exempt_pending", due, due.AddSeconds(1)));
        Assert.False(WorkOrderApprovalRules.IsLapsed("exempt_approved", due, due.AddDays(1)));
        Assert.False(WorkOrderApprovalRules.IsLapsed("exempt_lapsed", due, due.AddDays(1))); // never twice
    }

    [Fact] // F49 / WOM-34-AC3 separation: the creator and the requester cannot approve, also not as a delegate standing in for them; another approver can
    public void WOM34_AC3_GivenCreatorRequesterOrDelegateOfThem_WhenApproving_ThenApproveOwnOrder()
    {
        Assert.Equal(WorkOrderCodes.ApproveOwnOrder, WorkOrderApprovalRules.SeparationRefusal(Creator, null, Creator, null));
        Assert.Equal(WorkOrderCodes.ApproveOwnOrder, WorkOrderApprovalRules.SeparationRefusal(Requester, null, Creator, Requester));
        Assert.Equal(WorkOrderCodes.ApproveOwnOrder, WorkOrderApprovalRules.SeparationRefusal(Approver, Creator, Creator, null));
        Assert.Null(WorkOrderApprovalRules.SeparationRefusal(Approver, null, Creator, Requester));
        Assert.Null(WorkOrderApprovalRules.SeparationRefusal(Approver, Guid.CreateVersion7(), Creator, null));
    }

    [Fact] // AP7 rounds: the first round is 1, each re-approval adds one
    public void WOM34_AP7_GivenRounds_WhenNumbered_ThenSequential()
    {
        Assert.Equal(1, WorkOrderApprovalRules.NextRound(null));
        Assert.Equal(2, WorkOrderApprovalRules.NextRound(1));
    }
}
