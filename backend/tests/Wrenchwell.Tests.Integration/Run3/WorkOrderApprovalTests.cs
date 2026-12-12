using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R3b, WOM-34 approval before work (spec 6.1 WO2/WO4/WO5/WO18, 6.3 AP1-AP7, 10.3 ApprovalLapseJobs; contract F49, F6).
/// Threshold and after-the-fact window are rule data (rule set workorders.approval, nothing seeded = no threshold and no
/// exemption); each test that needs them gives its own organization an approved version (<see cref="R3bQa"/> B9).
/// Approval record reads: app.work_order_approval (state, round, threshold_snapshot, estimate_snapshot, decided_by, due_by).
/// Routes: B8. Events: workorders.workorder.submitted/approved/declined, workorders.approval.requested/approved/declined/
/// exempted/lapsed. Notices: work_order_approval_needed (approvers), work_order_after_fact_due (lapse, supervisors).
/// Separation (contract F49, conservative reading of spec 6.3): the creator may not approve their own order (403
/// approve_own_order), also not through a delegation given by the creator; delegated approve rights count, and when two
/// delegations cover the delegate the one with the most recent start is used (F6: deterministic pick).
/// </summary>
public sealed class WorkOrderApprovalTests(TestDatabase fx)
{
    private const decimal Threshold = 500m;

    private async Task<WoQa.Ctx> ThresholdOrgAsync(string key, decimal? afterFactHours = null)
    {
        var x = await WoQa.SetupAsync(fx, key);
        await R3bQa.ApprovalRulesAsync(fx, x.O, Threshold, afterFactHours);
        return x;
    }

    private static async Task<Guid> DraftAsync(WoQa.Ctx x, ApiClient by, decimal? estimate, Guid? priority = null, Guid? type = null) =>
        WoQa.Id(await WoQa.CreateOkAsync(by, WoQa.NewWo(x, type: type ?? x.TypeRoutinePm, priority: priority, estimatedCost: estimate)));

    // ============================================================================ AC1 threshold -> pending -> approved

    [Fact] // WOM-34-AC1 / WO2 / AP1 / AP2 / WO4: estimate above the threshold: submit -> Pending approval with a round-1 record (snapshots), approvers notified; a supervisor approves -> Approved, both approved events
    public async Task WOM34_AC1_GivenEstimateAboveThreshold_WhenSubmittedAndApproved_ThenPendingThenApproved()
    {
        var x = await ThresholdOrgAsync("r3b-apr-ac1");
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "req");
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "apr");
        var wo = await DraftAsync(x, pln.Client, 750m);

        Assert.Equal("pending_approval", (string?)(await WoQa.StepAsync(pln.Client, wo, "submit"))["status"]);
        Assert.Equal("pending|1|500|750||false", await R3bQa.ApprovalAsync(fx, x.Org, wo));
        Assert.Equal(1L, await R3bQa.ApprovalAuditAsync(fx, x.Org, "workorders.approval.requested", wo));
        Assert.Equal(1L, await R3bQa.NoticesAsync(fx, x.Org, "work_order_approval_needed", sup.Id, wo));
        Assert.Equal(0L, await R3bQa.NoticesAsync(fx, x.Org, "work_order_approval_needed", pln.Id, wo)); // the planner cannot approve
        Assert.Contains(wo, await R3bQa.ApprovalQueueAsync(sup.Client, "pending"));

        Assert.Equal("approved", (string?)(await WoQa.StepAsync(sup.Client, wo, "approve"))["status"]);
        Assert.Equal($"approved|1|500|750|{sup.Id}|false", await R3bQa.ApprovalAsync(fx, x.Org, wo));
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.approved", wo));
        Assert.Equal(1L, await R3bQa.ApprovalAuditAsync(fx, x.Org, "workorders.approval.approved", wo));
        Assert.DoesNotContain(wo, await R3bQa.ApprovalQueueAsync(sup.Client, "pending"));
    }

    [Fact] // spec 6.3 "at or above": an estimate equal to the threshold needs approval; one cent below does not (approve from Draft, WO3)
    public async Task WOM34_GivenEstimateAtAndBelowThreshold_WhenSubmitted_ThenAtNeedsApprovalBelowDoesNot()
    {
        var x = await ThresholdOrgAsync("r3b-apr-edge");
        var at = await DraftAsync(x, x.Admin, Threshold);
        var below = await DraftAsync(x, x.Admin, Threshold - 0.01m);

        Assert.Equal("pending_approval", (string?)(await WoQa.StepAsync(x.Admin, at, "submit"))["status"]);
        await WoQa.RefusedAsync(await R3bQa.TransitionAsync(x.Admin, below, "submit", await R3bQa.RvAsync(x.Admin, below)), HttpStatusCode.Conflict, "approval_not_required", "below the threshold");
        Assert.Equal("approved", (string?)(await WoQa.StepAsync(x.Admin, below, "approve"))["status"]);
        Assert.Equal(0L, await R3bQa.ApprovalRowsAsync(fx, x.Org, below));
    }

    [Fact] // WO5 / AP3: a decline needs a reason; with one the order is Declined and the record declined (workorders.approval.declined)
    public async Task WOM34_AP3_GivenPending_WhenDeclined_ThenReasonRequiredThenDeclined()
    {
        var x = await ThresholdOrgAsync("r3b-apr-decline");
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "dec");
        var wo = await DraftAsync(x, x.Admin, 900m);
        await WoQa.StepAsync(x.Admin, wo, "submit");

        var noReason = await R3bQa.DeclineAsync(sup.Client, wo, null, null);
        Assert.True(noReason.StatusCode == (HttpStatusCode)422, $"decline without a reason: {(int)noReason.StatusCode}");
        Assert.Equal("pending_approval", await fx.DbStatusAsync(x.Org, wo));

        var reason = await R4Assets.ListValueAsync(fx, x.Org, WoQa.ListDecline, "over_budget");
        await WoQa.OkAsync(await R3bQa.DeclineAsync(sup.Client, wo, reason, "Not in this year's budget"), "decline");
        Assert.Equal("declined", await fx.DbStatusAsync(x.Org, wo));
        Assert.StartsWith("declined|1|", await R3bQa.ApprovalAsync(fx, x.Org, wo));
        Assert.Equal(1L, await R3bQa.ApprovalAuditAsync(fx, x.Org, "workorders.approval.declined", wo));
    }

    // ============================================================================ AC2 no thresholds

    [Fact] // WOM-34-AC2: no threshold set (the seed has none): any cost needs no approval (submit refused approval_not_required, approve from Draft works) and no approval record exists
    public async Task WOM34_AC2_GivenNoThreshold_WhenAnyCost_ThenNoApprovalAndNoRecord()
    {
        var x = await WoQa.SetupAsync(fx, "r3b-apr-none");
        var wo = await DraftAsync(x, x.Admin, 1_000_000m);

        await WoQa.RefusedAsync(await R3bQa.TransitionAsync(x.Admin, wo, "submit", await R3bQa.RvAsync(x.Admin, wo)), HttpStatusCode.Conflict, "approval_not_required", "submit with no threshold");
        Assert.Equal("approved", (string?)(await WoQa.StepAsync(x.Admin, wo, "approve"))["status"]);
        Assert.Equal(0L, await R3bQa.ApprovalRowsAsync(fx, x.Org, wo));
    }

    [Fact] // spec 6.3 "by type": a type with approval_required needs approval whatever the estimate (no threshold set); the record has no threshold snapshot
    public async Task WOM34_GivenTypeApprovalRequired_WhenSubmitted_ThenPendingWithRecord()
    {
        var x = await WoQa.SetupAsync(fx, "r3b-apr-type");
        await WoQa.SetTypeAsync(x.Admin, x.TypeProject, approvalRequired: true);
        var wo = await DraftAsync(x, x.Admin, null, type: x.TypeProject);

        Assert.Equal("pending_approval", (string?)(await WoQa.StepAsync(x.Admin, wo, "submit"))["status"]);
        Assert.StartsWith("pending|1|||", await R3bQa.ApprovalAsync(fx, x.Org, wo));
    }

    // ============================================================================ AC3 own approval, permission, tenant

    [Fact] // WOM-34-AC3: the creator (a supervisor) is refused 403 approve_own_order; a planner without work_orders.approve 403; organization B 404; no session 401; the status stays Pending approval
    public async Task WOM34_AC3_GivenCreatorUnpermittedOrgBOrAnonymous_WhenApproving_ThenRefusedAndUnchanged()
    {
        var x = await ThresholdOrgAsync("r3b-apr-ac3");
        var b = await WoQa.SetupAsync(fx, "r3b-apr-ac3-b");
        var creator = await R3bQa.UserAsync(fx, x, "SUP", "own");
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "nop");
        var wo = await DraftAsync(x, creator.Client, 800m);
        await WoQa.StepAsync(creator.Client, wo, "submit");

        await WoQa.RefusedAsync(await R3bQa.TransitionAsync(creator.Client, wo, "approve", await R3bQa.RvAsync(creator.Client, wo)), HttpStatusCode.Forbidden, "approve_own_order", "creator approves (transition)");
        await WoQa.RefusedAsync(await R3bQa.ApproveAsync(creator.Client, wo), HttpStatusCode.Forbidden, "approve_own_order", "creator approves (approval route)");
        await WoQa.RefusedAsync(await R3bQa.ApproveAsync(pln.Client, wo), HttpStatusCode.Forbidden, null, "planner approves");
        await WoQa.RefusedAsync(await R3bQa.ApproveAsync(b.Admin, wo, x.Admin), HttpStatusCode.NotFound, null, "organization B approves");
        await WoQa.RefusedAsync(await new ApiClient(fx.Api).PostAsync($"{R3bQa.Base}/{wo}/approval/approve", new { rowVersion = 1 }), HttpStatusCode.Unauthorized, null, "anonymous approves");

        Assert.Equal("pending_approval", await fx.DbStatusAsync(x.Org, wo));
        Assert.StartsWith("pending|1|", await R3bQa.ApprovalAsync(fx, x.Org, wo));
        Assert.Equal(0L, await fx.AuditAsync(x.Org, "workorders.workorder.approved", wo));
    }

    [Fact] // approver scope (WOM-34 SME note): a supervisor of site 2 cannot see or approve a site 1 order (404) and is not notified
    public async Task WOM34_GivenApproverOfOtherSite_WhenApproving_Then404AndNotNotified()
    {
        var x = await ThresholdOrgAsync("r3b-apr-site");
        var far = await R3bQa.UserAsync(fx, x, "SUP", "far", x.S.Site2);
        var wo = await DraftAsync(x, x.Admin, 900m);
        await WoQa.StepAsync(x.Admin, wo, "submit");

        await WoQa.RefusedAsync(await R3bQa.ApproveAsync(far.Client, wo, x.Admin), HttpStatusCode.NotFound, null, "site 2 approver");
        Assert.Equal(0L, await R3bQa.NoticesAsync(fx, x.Org, "work_order_approval_needed", far.Id, wo));
        Assert.DoesNotContain(wo, await R3bQa.ApprovalQueueAsync(far.Client, "pending"));
    }

    // ============================================================================ AP7 re-approval round

    [Fact] // AP7: after approval the estimate is raised from below to above the threshold: round 2 pending, status stays Approved, start refused 409 reapproval_pending; approving round 2 lets work start
    public async Task WOM34_AP7_GivenApprovedThenEstimateRaised_WhenStarting_ThenReapprovalPendingThenStartAfterApproval()
    {
        var x = await ThresholdOrgAsync("r3b-apr-ap7");
        await WoQa.SetTypeAsync(x.Admin, x.TypeProject, approvalRequired: true);
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "re");
        var wo = await DraftAsync(x, x.Admin, 100m, type: x.TypeProject);
        await WoQa.StepAsync(x.Admin, wo, "submit");
        await WoQa.StepAsync(sup.Client, wo, "approve");
        Assert.StartsWith("approved|1|", await R3bQa.ApprovalAsync(fx, x.Org, wo));

        var view = await WoQa.ViewAsync(x.Admin, wo);
        await WoQa.OkAsync(await WoQa.PatchAsync(x.Admin, wo, new { rowVersion = WoQa.Rv(view), estimatedCost = 2_400m }), "raise the estimate");

        Assert.Equal("approved", await fx.DbStatusAsync(x.Org, wo));
        Assert.Equal("pending|2|500|2400||false", await R3bQa.ApprovalAsync(fx, x.Org, wo));
        Assert.Equal(2L, await R3bQa.ApprovalAuditAsync(fx, x.Org, "workorders.approval.requested", wo));
        Assert.Contains(wo, await R3bQa.ApprovalQueueAsync(sup.Client, "reapproval"));
        await WoQa.RefusedAsync(await R3bQa.TransitionAsync(x.Admin, wo, "start", await R3bQa.RvAsync(x.Admin, wo)), HttpStatusCode.Conflict, "reapproval_pending", "start while re-approval is pending");

        await WoQa.OkAsync(await R3bQa.ApproveAsync(sup.Client, wo), "approve round 2");
        Assert.StartsWith("approved|2|", await R3bQa.ApprovalAsync(fx, x.Org, wo));
        Assert.Equal("in_progress", (string?)(await WoQa.StepAsync(x.Admin, wo, "start"))["status"]);
    }

    [Fact] // AP7 boundary: lowering the estimate after approval opens no round
    public async Task WOM34_AP7_GivenApproved_WhenEstimateLowered_ThenNoNewRound()
    {
        var x = await ThresholdOrgAsync("r3b-apr-ap7low");
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "lo");
        var wo = await DraftAsync(x, x.Admin, 900m);
        await WoQa.StepAsync(x.Admin, wo, "submit");
        await WoQa.StepAsync(sup.Client, wo, "approve");

        var view = await WoQa.ViewAsync(x.Admin, wo);
        await WoQa.OkAsync(await WoQa.PatchAsync(x.Admin, wo, new { rowVersion = WoQa.Rv(view), estimatedCost = 300m }), "lower the estimate");
        Assert.Equal(1L, await R3bQa.ApprovalRowsAsync(fx, x.Org, wo));
        Assert.Equal("in_progress", (string?)(await WoQa.StepAsync(x.Admin, wo, "start"))["status"]);
    }

    // ============================================================================ AC4 emergency exemption, after the fact, lapse

    [Fact] // WOM-34-AC4 / WO18 / AP4 / AP6: an Emergency order is approved with exemption (exempt_pending, due in the window) and may start; when the window passes the lapse job marks it exempt_lapsed once, lists it as lapsed, notifies the site supervisor once
    public async Task WOM34_AC4_GivenEmergencyExemption_WhenWindowPasses_ThenLapsedListedNotifiedOnce()
    {
        var x = await ThresholdOrgAsync("r3b-apr-ac4", afterFactHours: 4m);
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "lap", x.O.Org.SiteId);
        var wo = await DraftAsync(x, x.Admin, 5_000m, priority: x.PrioEmergency);

        await WoQa.OkAsync(await R3bQa.ExemptAsync(x.Admin, wo), "approve with exemption");
        Assert.Equal("approved", await fx.DbStatusAsync(x.Org, wo));
        Assert.StartsWith("exempt_pending|1|", await R3bQa.ApprovalAsync(fx, x.Org, wo));
        var due = await R3bQa.DueInHoursAsync(fx, x.Org, wo);
        Assert.True(due is > 3.9 and <= 4.0, $"due by now + 4 hours: {due:0.00}");
        Assert.Equal(1L, await R3bQa.ApprovalAuditAsync(fx, x.Org, "workorders.approval.exempted", wo));
        Assert.Contains("exempt", await fx.AuditTextAsync(x.Org, "workorders.workorder.approved", wo), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(wo, await R3bQa.ApprovalQueueAsync(sup.Client, "after_fact"));
        Assert.Equal("in_progress", (string?)(await WoQa.StepAsync(x.Admin, wo, "start"))["status"]); // work may start

        await R3bQa.RunJobAsync(R3bQa.LapseJob, x.Org, TimeSpan.FromHours(3)); // inside the window: nothing
        Assert.StartsWith("exempt_pending|", await R3bQa.ApprovalAsync(fx, x.Org, wo));

        await R3bQa.RunJobAsync(R3bQa.LapseJob, x.Org, TimeSpan.FromHours(5));
        await R3bQa.RunJobAsync(R3bQa.LapseJob, x.Org, TimeSpan.FromHours(6)); // idempotent

        Assert.StartsWith("exempt_lapsed|1|", await R3bQa.ApprovalAsync(fx, x.Org, wo));
        Assert.Equal(1L, await R3bQa.ApprovalAuditAsync(fx, x.Org, "workorders.approval.lapsed", wo));
        Assert.Equal(1L, await R3bQa.NoticesAsync(fx, x.Org, "work_order_after_fact_due", sup.Id, wo));
        Assert.Contains(wo, await R3bQa.ApprovalQueueAsync(sup.Client, "lapsed"));
    }

    [Fact] // AP5: an exempt_pending order approved after the fact by a supervisor becomes exempt_approved and never lapses
    public async Task WOM34_AP5_GivenExemptPending_WhenApprovedAfterFact_ThenExemptApprovedAndNoLapse()
    {
        var x = await ThresholdOrgAsync("r3b-apr-ap5", afterFactHours: 4m);
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "aft");
        var wo = await DraftAsync(x, x.Admin, 5_000m, priority: x.PrioEmergency);
        await WoQa.OkAsync(await R3bQa.ExemptAsync(x.Admin, wo), "exempt");

        await WoQa.OkAsync(await R3bQa.ApproveAsync(sup.Client, wo), "approve after the fact");
        Assert.StartsWith("exempt_approved|1|", await R3bQa.ApprovalAsync(fx, x.Org, wo));
        Assert.Equal(1L, await R3bQa.ApprovalAuditAsync(fx, x.Org, "workorders.approval.approved", wo));

        await R3bQa.RunJobAsync(R3bQa.LapseJob, x.Org, TimeSpan.FromHours(10));
        Assert.StartsWith("exempt_approved|", await R3bQa.ApprovalAsync(fx, x.Org, wo));
        Assert.Equal(0L, await R3bQa.ApprovalAuditAsync(fx, x.Org, "workorders.approval.lapsed", wo));
    }

    [Fact] // WO18 guards: no after-the-fact window configured (seed default) 409 exemption_not_configured; a Routine priority order is refused (409); nothing changes
    public async Task WOM34_WO18_GivenNoWindowOrNotEmergency_WhenExempting_ThenRefused()
    {
        var unset = await WoQa.SetupAsync(fx, "r3b-apr-wo18-unset");
        var emergency = await DraftAsync(unset, unset.Admin, 5_000m, priority: unset.PrioEmergency);
        await WoQa.RefusedAsync(await R3bQa.ExemptAsync(unset.Admin, emergency), HttpStatusCode.Conflict, "exemption_not_configured", "no window configured");
        Assert.Equal("draft", await fx.DbStatusAsync(unset.Org, emergency));

        var x = await ThresholdOrgAsync("r3b-apr-wo18", afterFactHours: 4m);
        var routine = await DraftAsync(x, x.Admin, 5_000m, priority: x.PrioRoutine);
        var res = await R3bQa.ExemptAsync(x.Admin, routine);
        Assert.True(res.StatusCode is HttpStatusCode.Conflict or (HttpStatusCode)422, $"exemption for a routine order: {(int)res.StatusCode}");
        Assert.Equal("draft", await fx.DbStatusAsync(x.Org, routine));
        Assert.Equal(0L, await R3bQa.ApprovalRowsAsync(fx, x.Org, routine));
    }

    // ============================================================================ delegation (F6)

    [Fact] // F6 / PLT-17: two supervisors delegate work order approvals to the same technician over overlapping periods; the delegate approves on behalf of the delegation that started most recently (deterministic); an order created by that delegator is refused approve_own_order
    public async Task WOM34_F6_GivenTwoOverlappingDelegations_WhenDelegateApproves_ThenMostRecentDelegatorAndSeparationApplied()
    {
        var x = await ThresholdOrgAsync("r3b-apr-deleg");
        var older = await R3bQa.UserAsync(fx, x, "SUP", "older");
        var newer = await R3bQa.UserAsync(fx, x, "SUP", "newer");
        var dlg = await R3bQa.UserAsync(fx, x, "TEC", "dlg");
        var today = await fx.TodayAsync(x.Org);
        var d1 = await R3bQa.DelegateAsync(older.Client, dlg.Id, today, today.AddDays(5));
        await R3bQa.DelegateAsync(newer.Client, dlg.Id, today, today.AddDays(5));
        // the older delegation started three days ago (moved by a setup statement: the API refuses periods starting in the past)
        await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, "UPDATE app.delegation SET starts_on = @s, row_version = row_version + 1 WHERE id = @id",
            ("s", today.AddDays(-3)), ("id", d1)), commit: true);

        var byAdmin = await DraftAsync(x, x.Admin, 900m);
        await WoQa.StepAsync(x.Admin, byAdmin, "submit");
        await WoQa.OkAsync(await R3bQa.ApproveAsync(dlg.Client, byAdmin, x.Admin), "delegate approves");
        Assert.Contains($"delegate on behalf of {newer.Name}", await R3bQa.ApprovalActorAsync(fx, x.Org, "workorders.approval.approved", byAdmin), StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_approval WHERE work_order_id = @w AND decided_by = @d AND decided_for_user_id = @f",
            ("w", byAdmin), ("d", dlg.Id), ("f", newer.Id)));

        var byNewer = await DraftAsync(x, newer.Client, 900m);
        await WoQa.StepAsync(newer.Client, byNewer, "submit");
        await WoQa.RefusedAsync(await R3bQa.ApproveAsync(dlg.Client, byNewer, x.Admin), HttpStatusCode.Forbidden, "approve_own_order", "delegate of the creator approves");
        Assert.Equal("pending_approval", await fx.DbStatusAsync(x.Org, byNewer));
    }
}
