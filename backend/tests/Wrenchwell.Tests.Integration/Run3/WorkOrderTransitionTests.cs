using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R1a: POST /work-orders/{id}/transitions and GET /work-orders/{id}/history (WOM-04, WOM-05, WOM-42; spec 6.1).
/// Each transition writes one status event row (occurred_at, recorded_at, actor, reason) and one audit event of the catalog
/// name carrying old and new status, in the same transaction: every success asserts one of each, every refusal asserts none.
/// Order of checks encoded (contract 4): a pair not in the matrix answers 409 wo_invalid_transition with "allowed" for every
/// caller; a legal pair the caller may not take answers 403. return/close/reopen/import answer 409 wo_invalid_transition in R1a.
/// Red until the Work module exists.
/// </summary>
public sealed class WorkOrderTransitionTests(TestDatabase fx)
{
    private async Task<Guid> HoldReasonAsync(Ctx x, string code = "parts") => await R4Assets.ListValueAsync(fx, x.Org, ListHold, code);

    private async Task<Guid> CancelReasonAsync(Ctx x, string code = "duplicate") => await R4Assets.ListValueAsync(fx, x.Org, ListCancel, code);

    // ============================================================================ WOM-04 matrix

    [Fact] // WOM-04-AC1: Approved -> Scheduled by a planner with edit: status Scheduled, the status time recorded, one scheduled audit event with old and new status, one status event row
    public async Task WOM04_AC1_GivenApprovedOrderAndPlanner_WhenScheduling_ThenScheduledWithStatusEventAndOneAuditEvent()
    {
        var x = await SetupAsync(fx, "r3-tr-ac1");
        var planner = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "plnsched");
        var (id, view) = await OrderInAsync(fx, x, "approved");
        var start = DateTimeOffset.UtcNow.AddDays(2);
        var before = DateTimeOffset.UtcNow;

        var after = await MoveOkAsync(planner.Client, id, Transition("schedule", Rv(view), scheduledStart: start), "schedule");

        Assert.Equal("scheduled", (string?)after["status"]);
        Assert.InRange((DateTimeOffset)after["scheduledStart"]!, start - TimeSpan.FromSeconds(1), start + TimeSpan.FromSeconds(1));
        Assert.True(Rv(after) > Rv(view));
        Assert.Equal("scheduled", await fx.DbStatusAsync(x.Org, id));
        Assert.Equal(1L, await fx.StatusEventsAsync(x.Org, id, "schedule"));
        var ev = await fx.LastEventAsync(x.Org, id, "schedule");
        Assert.InRange(ev.Recorded, before - Slack, DateTimeOffset.UtcNow + Slack);
        Assert.InRange(ev.Occurred, before - Slack, DateTimeOffset.UtcNow + Slack); // occurred-at defaults to now
        Assert.False(ev.Late);
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.scheduled", id));
        var text = await fx.AuditTextAsync(x.Org, "workorders.workorder.scheduled", id);
        Assert.Contains("approved", text, StringComparison.Ordinal);
        Assert.Contains("scheduled", text, StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'workorders.workorder.scheduled' AND entity_id = @e AND actor_id = @u", ("e", id), ("u", planner.Id)));
    }

    [Theory] // spec 6.1 WO2..WO16 executed in R1a: each legal step moves the order, writes one status event and one audit event of the catalog name
    [InlineData("draft", "approve", "approved", "workorders.workorder.approved")]
    [InlineData("approved", "plan", "planned", "workorders.workorder.planned")]
    [InlineData("planned", "schedule", "scheduled", "workorders.workorder.scheduled")]
    [InlineData("scheduled", "unschedule", "planned", "workorders.workorder.unscheduled")]
    [InlineData("approved", "start", "in_progress", "workorders.workorder.started")]
    [InlineData("planned", "start", "in_progress", "workorders.workorder.started")]
    [InlineData("scheduled", "start", "in_progress", "workorders.workorder.started")]
    [InlineData("draft", "cancel", "cancelled", "workorders.workorder.cancelled")]
    [InlineData("approved", "cancel", "cancelled", "workorders.workorder.cancelled")]
    [InlineData("in_progress", "cancel", "cancelled", "workorders.workorder.cancelled")]
    [InlineData("on_hold", "cancel", "cancelled", "workorders.workorder.cancelled")]
    [InlineData("approved", "hold", "on_hold", "workorders.workorder.held")]
    [InlineData("in_progress", "hold", "on_hold", "workorders.workorder.held")]
    public async Task WOM04_Matrix_GivenLegalPair_WhenTaken_ThenMovesWithOneStatusEventAndOneAuditEvent(string from, string transition, string to, string action)
    {
        var x = await SetupAsync(fx, "r3-tr-matrix");
        string[] setup = from switch { "planned" => ["approve", "plan"], "scheduled" => ["approve", "schedule"], _ => [] };
        var (id, view) = setup.Length > 0 ? await PlainAsync(x, setup) : await OrderInAsync(fx, x, from);
        var events = await fx.StatusEventsAsync(x.Org, id);
        var ofTransition = await fx.StatusEventsAsync(x.Org, id, transition);
        var audits = await fx.AuditAsync(x.Org, action, id);
        Guid? reason = transition switch { "hold" => await HoldReasonAsync(x), "cancel" => await CancelReasonAsync(x), _ => null };

        var after = await MoveOkAsync(x.Admin, id, Transition(transition, Rv(view), reasonId: reason, scheduledStart: transition == "schedule" ? DateTimeOffset.UtcNow.AddDays(1) : null), transition);

        Assert.Equal(to, (string?)after["status"]);
        Assert.Equal(to, await fx.DbStatusAsync(x.Org, id));
        Assert.Equal(events + 1, await fx.StatusEventsAsync(x.Org, id));
        Assert.Equal(ofTransition + 1, await fx.StatusEventsAsync(x.Org, id, transition));
        Assert.Equal(audits + 1, await fx.AuditAsync(x.Org, action, id));
        Assert.Equal(from, await PriorFromHistoryAsync(x, id));
    }

    [Fact] // R6a F103 (disclosed edit; was the matrix row in_progress -> complete): the transition route answers 409 use_closeout and writes nothing; completing through POST /closeout moves In progress -> Completed with one complete status event and one completed audit event
    public async Task WOM04_Matrix_GivenInProgress_WhenCompleted_ThenOnlyThroughCloseoutWithOneStatusEventAndOneAuditEvent()
    {
        var x = await SetupAsync(fx, "r3-tr-matrix");
        var (id, view) = await OrderInAsync(fx, x, "in_progress");
        var events = await fx.StatusEventsAsync(x.Org, id);
        var audits = await fx.AuditAsync(x.Org, "workorders.workorder.completed", id);

        await RefusedAsync(await MoveAsync(x.Admin, id, Transition("complete", Rv(view))), HttpStatusCode.Conflict, R6aQa.UseCloseoutCode, "complete through /transitions");
        Assert.Equal(events, await fx.StatusEventsAsync(x.Org, id));

        await OkAsync(await R6aQa.CompleteViaCloseoutAsync(x.Admin, id), "complete through /closeout");

        Assert.Equal("completed", await fx.DbStatusAsync(x.Org, id));
        Assert.Equal(events + 1, await fx.StatusEventsAsync(x.Org, id));
        Assert.Equal(1L, await fx.StatusEventsAsync(x.Org, id, "complete"));
        Assert.Equal(audits + 1, await fx.AuditAsync(x.Org, "workorders.workorder.completed", id));
        Assert.Equal("in_progress", await PriorFromHistoryAsync(x, id));
    }

    private async Task<(Guid, JsonObject)> PlainAsync(Ctx x, string[] steps)
    {
        var view = await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeRoutinePm));
        foreach (var s in steps) view = await StepAsync(x.Admin, Id(view), s);
        return (Id(view), view);
    }

    /// <summary>The newest history entry's fromStatus (GET /history is newest first).</summary>
    private async Task<string?> PriorFromHistoryAsync(Ctx x, Guid id)
    {
        var history = await OkArrayAsync(await x.Admin.GetAsync($"{Base}/{id}/history"), "history");
        return (string?)history[0]!["fromStatus"];
    }

    [Fact] // WOM-04-AC2: In progress -> Closed is refused (409 wo_invalid_transition with the allowed list: Completed comes first); nothing changes, no audit event, no status event
    public async Task WOM04_AC2_GivenInProgressOrder_WhenClosing_Then409InvalidTransitionWithAllowedAndNothingWritten()
    {
        var x = await SetupAsync(fx, "r3-tr-ac2");
        var (id, view) = await OrderInAsync(fx, x, "in_progress");
        var events = await fx.StatusEventsAsync(x.Org, id);
        var audits = await fx.WoAuditTotalAsync(x.Org, id);

        var problem = await RefusedAsync(await MoveAsync(x.Admin, id, Transition("close", Rv(view))), HttpStatusCode.Conflict, "wo_invalid_transition", "in progress -> close");

        var allowed = problem!["allowed"]!.AsArray().Select(n => (string)n!).ToList();
        Assert.Contains("complete", allowed);
        Assert.Contains("hold", allowed);
        Assert.Contains("cancel", allowed);
        Assert.DoesNotContain("close", allowed);
        Assert.DoesNotContain("start", allowed);
        Assert.Equal("in_progress", await fx.DbStatusAsync(x.Org, id));
        Assert.Equal(Rv(view), Rv(await ViewAsync(x.Admin, id)));
        Assert.Equal(events, await fx.StatusEventsAsync(x.Org, id));
        Assert.Equal(audits, await fx.WoAuditTotalAsync(x.Org, id));
    }

    [Theory] // spec 6.1 "Not permitted: any other pair": a sample of illegal pairs and the R1a-deferred transitions (return/close/reopen/import) answer 409 wo_invalid_transition
    [InlineData("draft", "start")]
    [InlineData("draft", "complete")]
    [InlineData("draft", "release")]
    [InlineData("draft", "decline")]
    [InlineData("approved", "submit")]
    [InlineData("approved", "unschedule")]
    [InlineData("approved", "release")]
    [InlineData("in_progress", "approve")]
    [InlineData("in_progress", "schedule")]
    [InlineData("on_hold", "start")]
    [InlineData("on_hold", "hold")]
    [InlineData("completed", "cancel")]
    [InlineData("completed", "hold")]
    [InlineData("completed", "return")]
    [InlineData("completed", "close")]
    [InlineData("cancelled", "approve")]
    [InlineData("cancelled", "reopen")]
    [InlineData("draft", "import")]
    [InlineData("draft", "teleport")]
    public async Task WOM04_Matrix_GivenIllegalOrDeferredPair_WhenTaken_Then409InvalidTransitionAndNothingWritten(string from, string transition)
    {
        var x = await SetupAsync(fx, "r3-tr-illegal");
        var (id, view) = await OrderInAsync(fx, x, from);
        var events = await fx.StatusEventsAsync(x.Org, id);
        var audits = await fx.WoAuditTotalAsync(x.Org, id);
        Guid? reason = transition == "hold" ? await HoldReasonAsync(x) : transition == "cancel" ? await CancelReasonAsync(x) : null;

        var problem = await RefusedAsync(await MoveAsync(x.Admin, id, Transition(transition, Rv(view), reasonId: reason, scheduledStart: DateTimeOffset.UtcNow.AddDays(1))),
            HttpStatusCode.Conflict, "wo_invalid_transition", $"{from} -> {transition}");

        Assert.NotNull(problem!["allowed"]);
        Assert.Equal(from, await fx.DbStatusAsync(x.Org, id));
        Assert.Equal(events, await fx.StatusEventsAsync(x.Org, id));
        Assert.Equal(audits, await fx.WoAuditTotalAsync(x.Org, id));
    }

    [Fact] // spec 6.1: Cancelled and Declined are terminal: allowed is empty in the 409 body and allowedTransitions is empty in the view
    public async Task WOM04_GivenCancelledOrder_WhenAnyTransition_Then409WithEmptyAllowedList()
    {
        var x = await SetupAsync(fx, "r3-tr-term");
        var (id, view) = await OrderInAsync(fx, x, "cancelled");
        Assert.Empty(Allowed(view));
        var problem = await RefusedAsync(await MoveAsync(x.Admin, id, Transition("start", Rv(view))), HttpStatusCode.Conflict, "wo_invalid_transition", "cancelled -> start");
        Assert.Empty(problem!["allowed"]!.AsArray());
    }

    [Fact] // contract: allowedTransitions are the codes the CALLER may take now: the administrator on Draft (no approval applies) gets approve and cancel, never start/complete/submit; on In progress gets hold, complete, cancel, never close; Storeroom gets none
    public async Task WOM04_GivenCallers_WhenReadingView_ThenAllowedTransitionsAreTheCallersOwn()
    {
        var x = await SetupAsync(fx, "r3-tr-allowed");
        var (draftId, draft) = await OrderInAsync(fx, x, "draft");
        var allowed = Allowed(draft);
        Assert.Contains("approve", allowed);
        Assert.Contains("cancel", allowed);
        Assert.DoesNotContain("start", allowed);
        Assert.DoesNotContain("complete", allowed);
        Assert.DoesNotContain("submit", allowed); // approval does not apply to routine PM by default

        var (inProgressId, inProgress) = await OrderInAsync(fx, x, "in_progress");
        var ip = Allowed(inProgress);
        Assert.Contains("hold", ip);
        Assert.Contains("complete", ip);
        Assert.Contains("cancel", ip);
        Assert.DoesNotContain("close", ip);

        var str = await fx.WoUserAsync(x.O, BaselineRoles.Storeroom, "strallowed");
        Assert.Empty(Allowed(await ViewAsync(str.Client, inProgressId)));
        Assert.Empty(Allowed(await ViewAsync(str.Client, draftId)));
    }

    [Fact] // WOM-04-AC2 (permission half) / spec 6.1 WO16: a Technician (no work_orders.edit) cancelling an In progress order gets 403; the order is unchanged and no audit event is written
    public async Task WOM04_AC2_GivenTechnicianWithoutEdit_WhenCancellingInProgressOrder_Then403AndNothingWritten()
    {
        var x = await SetupAsync(fx, "r3-tr-403");
        var tec = await fx.WoUserAsync(x.O, BaselineRoles.Technician, "tec403");
        // the technician creates the order (TEC create: yes), so it is in the technician's scope; the administrator approves and starts it
        var view = await CreateOkAsync(tec.Client, NewWo(x, type: x.TypeRoutinePm));
        var id = Id(view);
        await StepAsync(x.Admin, id, "approve");
        view = await StepAsync(x.Admin, id, "start");
        var audits = await fx.WoAuditTotalAsync(x.Org, id);
        var events = await fx.StatusEventsAsync(x.Org, id);

        await RefusedAsync(await MoveAsync(tec.Client, id, Transition("cancel", Rv(view), reasonId: await CancelReasonAsync(x))), HttpStatusCode.Forbidden, null, "technician cancel");

        Assert.Equal("in_progress", await fx.DbStatusAsync(x.Org, id));
        Assert.Equal(audits, await fx.WoAuditTotalAsync(x.Org, id));
        Assert.Equal(events, await fx.StatusEventsAsync(x.Org, id));
    }

    [Fact] // spec 6.1 WO16: the creator may cancel their own Draft without work_orders.edit (a Technician creator)
    public async Task WOM04_GivenTechnicianCreator_WhenCancellingOwnDraft_ThenCancelled()
    {
        var x = await SetupAsync(fx, "r3-tr-owncancel");
        var tec = await fx.WoUserAsync(x.O, BaselineRoles.Technician, "tecown");
        var view = await CreateOkAsync(tec.Client, NewWo(x, type: x.TypeRoutinePm));

        var after = await MoveOkAsync(tec.Client, Id(view), Transition("cancel", Rv(view), reasonId: await CancelReasonAsync(x, "entered_in_error")), "own draft cancel");

        Assert.Equal("cancelled", (string?)after["status"]);
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.cancelled", Id(view)));
    }

    [Fact] // WOM-04-AC5: two planners with the same row version both approve: the second gets 412 with the current status, no double transition (one status event, one audit event); organization B gets 404
    public async Task WOM04_AC5_GivenTwoPlannersSameRowVersion_WhenBothApprove_ThenSecond412AndOrgB404()
    {
        var x = await SetupAsync(fx, "r3-tr-412");
        var b = await SetupAsync(fx, "r3-tr-412b");
        var p1 = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "pln1");
        var p2 = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "pln2");
        var (id, view) = await OrderInAsync(fx, x, "draft");

        await MoveOkAsync(p1.Client, id, Transition("approve", Rv(view)), "first approve");
        var stale = await RefusedAsync(await MoveAsync(p2.Client, id, Transition("approve", Rv(view))), HttpStatusCode.PreconditionFailed, null, "second approve");

        Assert.Contains("approved", stale!.ToJsonString(), StringComparison.Ordinal); // the current status is shown
        Assert.Equal(1L, await fx.StatusEventsAsync(x.Org, id, "approve"));
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.approved", id));
        await RefusedAsync(await GetAsync(b.Admin, id), HttpStatusCode.NotFound, null, "org B");
    }

    [Fact] // negative checklist: missing transition code -> 422; unauthenticated -> 401; an unknown order id -> 404
    public async Task WOM04_Negative_GivenMissingCodeOrNoSessionOrUnknownId_WhenPosting_ThenRefused()
    {
        var x = await SetupAsync(fx, "r3-tr-neg");
        var (id, view) = await OrderInAsync(fx, x, "draft");

        await RefusedAsync(await x.Admin.PostAsync($"{Base}/{id}/transitions", new { rowVersion = Rv(view) }), (HttpStatusCode)422, null, "no transition");
        Assert.Equal(HttpStatusCode.Unauthorized, (await MoveAsync(new ApiClient(fx.Api), id, Transition("approve", Rv(view)))).StatusCode);
        await RefusedAsync(await MoveAsync(x.Admin, Guid.CreateVersion7(), Transition("approve", 1)), HttpStatusCode.NotFound, null, "unknown id");
        Assert.Equal("draft", await fx.DbStatusAsync(x.Org, id));
    }

    // ============================================================================ approval (WO2..WO5)

    [Fact] // spec WO2/WO3: submit when approval does not apply -> 409 approval_not_required; with a type requiring approval: approve from Draft -> 409 approval_required, submit -> Pending approval
    public async Task WOM04_Approval_GivenTypeApprovalSetting_WhenSubmittingOrApprovingFromDraft_ThenGuardsApply()
    {
        var x = await SetupAsync(fx, "r3-tr-appr");
        var (plainId, plain) = await OrderInAsync(fx, x, "draft"); // routine PM: approval_required false
        await RefusedAsync(await MoveAsync(x.Admin, plainId, Transition("submit", Rv(plain))), HttpStatusCode.Conflict, "approval_not_required", "submit without approval");
        Assert.Equal("draft", await fx.DbStatusAsync(x.Org, plainId));

        await SetTypeAsync(x.Admin, x.TypeProject, approvalRequired: true);
        var view = await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeProject));
        var id = Id(view);
        await RefusedAsync(await MoveAsync(x.Admin, id, Transition("approve", Rv(view))), HttpStatusCode.Conflict, "approval_required", "approve from draft when approval applies");
        Assert.Equal(0L, await fx.AuditAsync(x.Org, "workorders.workorder.approved", id));

        var submitted = await MoveOkAsync(x.Admin, id, Transition("submit", Rv(view)), "submit");
        Assert.Equal("pending_approval", (string?)submitted["status"]);
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.submitted", id));
    }

    [Fact] // spec WO4/WO5: from Pending approval a Planner (no work_orders.approve) gets 403 on approve and decline; decline without a reason -> 422 reason_required; a Supervisor declines with a decline reason -> Declined (terminal), reason stored and audited
    public async Task WOM04_Approval_GivenPendingOrder_WhenPlannerApprovesOrSupervisorDeclines_Then403ThenDeclinedWithReason()
    {
        var x = await SetupAsync(fx, "r3-tr-decl");
        await SetTypeAsync(x.Admin, x.TypeProject, approvalRequired: true);
        var planner = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "plnappr");
        var sup = await fx.WoUserAsync(x.O, BaselineRoles.Supervisor, "supappr");
        var view = await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeProject));
        var id = Id(view);
        view = await StepAsync(x.Admin, id, "submit");
        var decline = await R4Assets.ListValueAsync(fx, x.Org, ListDecline, "over_budget");

        await RefusedAsync(await MoveAsync(planner.Client, id, Transition("approve", Rv(view))), HttpStatusCode.Forbidden, null, "planner approve");
        await RefusedAsync(await MoveAsync(planner.Client, id, Transition("decline", Rv(view), reasonId: decline)), HttpStatusCode.Forbidden, null, "planner decline");
        await RefusedAsync(await MoveAsync(sup.Client, id, Transition("decline", Rv(view))), (HttpStatusCode)422, "reason_required", "decline without reason");
        Assert.Equal("pending_approval", await fx.DbStatusAsync(x.Org, id));

        var declined = await MoveOkAsync(sup.Client, id, Transition("decline", Rv(view), reasonId: decline), "decline");
        Assert.Equal("declined", (string?)declined["status"]);
        Assert.Empty(Allowed(declined));
        Assert.Equal(decline, (await fx.LastEventAsync(x.Org, id, "decline")).ReasonId);
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.declined", id));
        Assert.Contains("over_budget", await fx.AuditTextAsync(x.Org, "workorders.workorder.declined", id), StringComparison.Ordinal);
    }

    [Fact] // spec WO4: a Supervisor approves a Pending approval order -> Approved
    public async Task WOM04_Approval_GivenPendingOrder_WhenSupervisorApproves_ThenApproved()
    {
        var x = await SetupAsync(fx, "r3-tr-sapp");
        await SetTypeAsync(x.Admin, x.TypeProject, approvalRequired: true);
        var sup = await fx.WoUserAsync(x.O, BaselineRoles.Supervisor, "supok");
        var view = await CreateOkAsync(x.Admin, NewWo(x, type: x.TypeProject));
        view = await StepAsync(x.Admin, Id(view), "submit");

        var approved = await MoveOkAsync(sup.Client, Id(view), Transition("approve", Rv(view)), "supervisor approve");
        Assert.Equal("approved", (string?)approved["status"]);
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.approved", Id(view)));
    }

    [Fact] // spec WO7: schedule without scheduledStart -> 422 scheduled_start_required
    public async Task WOM04_GivenApprovedOrder_WhenSchedulingWithoutStart_Then422ScheduledStartRequired()
    {
        var x = await SetupAsync(fx, "r3-tr-nostart");
        var (id, view) = await OrderInAsync(fx, x, "approved");
        await RefusedAsync(await MoveAsync(x.Admin, id, Transition("schedule", Rv(view))), (HttpStatusCode)422, "scheduled_start_required", "no start");
        Assert.Equal("approved", await fx.DbStatusAsync(x.Org, id));
    }

    // ============================================================================ hold and release (WOM-04-AC3, WOM-05)

    [Fact] // WOM-04-AC3: a Scheduled order put On hold with a reason, then released, returns to Scheduled; prior status stored; released names both statuses
    public async Task WOM04_AC3_GivenScheduledOrderOnHold_WhenReleased_ThenReturnsToScheduledAndReleasedNamesBoth()
    {
        var x = await SetupAsync(fx, "r3-tr-ac3");
        var (id, _) = await PlainAsync(x, ["approve", "schedule"]);

        var held = await StepAsync(x.Admin, id, "hold", reasonId: await HoldReasonAsync(x));
        Assert.Equal("on_hold", (string?)held["status"]);
        Assert.Equal("scheduled", (string?)held["priorStatus"]);
        Assert.Contains("release", Allowed(held));

        var released = await StepAsync(x.Admin, id, "release");
        Assert.Equal("scheduled", (string?)released["status"]);
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.released", id));
        var text = await fx.AuditTextAsync(x.Org, "workorders.workorder.released", id);
        Assert.Contains("on_hold", text, StringComparison.Ordinal);
        Assert.Contains("scheduled", text, StringComparison.Ordinal);
        Assert.Equal(0L, await fx.AuditAsync(x.Org, "workorders.workorder.resumed", id)); // spec name wins: "released", never "resumed"

        // a second hold in a row from the same status resolves the same way
        await StepAsync(x.Admin, id, "hold", reasonId: await HoldReasonAsync(x, "access"));
        Assert.Equal("scheduled", (string?)(await StepAsync(x.Admin, id, "release"))["status"]);
        Assert.Equal(2L, await fx.AuditAsync(x.Org, "workorders.workorder.held", id));
    }

    [Fact] // WOM-04-AC3 from In progress: hold then release returns to In progress
    public async Task WOM04_AC3_GivenInProgressOrderOnHold_WhenReleased_ThenReturnsToInProgress()
    {
        var x = await SetupAsync(fx, "r3-tr-ac3b");
        var (id, _) = await OrderInAsync(fx, x, "on_hold");
        Assert.Equal("in_progress", (string?)(await ViewAsync(x.Admin, id))["priorStatus"]);
        Assert.Equal("in_progress", (string?)(await StepAsync(x.Admin, id, "release"))["status"]);
    }

    [Fact] // WOM-05-AC1: In progress -> On hold picking "waiting for parts": reason code stored on the status event, held audited with the reason (clock pause: R1b)
    public async Task WOM05_AC1_GivenInProgressOrder_WhenHeldWithPartsReason_ThenReasonStoredAndHeldAuditedWithReason()
    {
        var x = await SetupAsync(fx, "r3-tr-w5a");
        var editor = await fx.WoUserAsync(x.O, BaselineRoles.Supervisor, "suphold");
        var (id, view) = await OrderInAsync(fx, x, "in_progress");
        var parts = await HoldReasonAsync(x);

        var held = await MoveOkAsync(editor.Client, id, Transition("hold", Rv(view), reasonId: parts), "hold");

        Assert.Equal("on_hold", (string?)held["status"]);
        Assert.Equal(parts, (await fx.LastEventAsync(x.Org, id, "hold")).ReasonId);
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.held", id));
        Assert.Contains("parts", await fx.AuditTextAsync(x.Org, "workorders.workorder.held", id), StringComparison.Ordinal);
        var history = await OkArrayAsync(await x.Admin.GetAsync($"{Base}/{id}/history"), "history");
        Assert.Equal("hold", (string?)history[0]!["transition"]);
        Assert.False(string.IsNullOrEmpty((string?)history[0]!["reasonLabel"]));
    }

    [Theory] // WOM-05-AC2: hold or cancel with no reason -> 422 reason_required; with a reason of another org, of the wrong list, or random -> 422; status unchanged, nothing written
    [InlineData("hold", "none")]
    [InlineData("cancel", "none")]
    [InlineData("hold", "other_org")]
    [InlineData("hold", "wrong_list")]
    [InlineData("cancel", "wrong_list")]
    [InlineData("hold", "random")]
    public async Task WOM05_AC2_GivenMissingOrForeignReason_WhenHoldingOrCancelling_Then422AndStatusUnchanged(string transition, string reasonCase)
    {
        var x = await SetupAsync(fx, "r3-tr-w5b");
        var b = await SetupAsync(fx, "r3-tr-w5b-b");
        var (id, view) = await OrderInAsync(fx, x, "in_progress");
        Guid? reason = reasonCase switch
        {
            "none" => null,
            "other_org" => await R4Assets.ListValueAsync(fx, b.Org, ListHold, "parts"),
            "wrong_list" => transition == "hold" ? await CancelReasonAsync(x) : await HoldReasonAsync(x),
            _ => Guid.CreateVersion7(),
        };
        var events = await fx.StatusEventsAsync(x.Org, id);
        var audits = await fx.WoAuditTotalAsync(x.Org, id);

        var res = await MoveAsync(x.Admin, id, Transition(transition, Rv(view), reasonId: reason));
        await RefusedAsync(res, (HttpStatusCode)422, reasonCase == "none" ? "reason_required" : null, $"{transition} {reasonCase}");

        Assert.Equal("in_progress", await fx.DbStatusAsync(x.Org, id));
        Assert.Equal(events, await fx.StatusEventsAsync(x.Org, id));
        Assert.Equal(audits, await fx.WoAuditTotalAsync(x.Org, id));
    }

    [Theory] // spec 5: reason "other" needs free text (422 reason_text_required), capped at 200 characters (201 refused, 200 accepted)
    [InlineData(null, "reason_text_required")]
    [InlineData("   ", "reason_text_required")]
    [InlineData(201, null)]
    [InlineData(200, "ok")]
    public async Task WOM05_GivenOtherReason_WhenHolding_ThenTextRequiredAndCapped(object? text, string? outcome)
    {
        var x = await SetupAsync(fx, "r3-tr-other");
        var (id, view) = await OrderInAsync(fx, x, "in_progress");
        var other = await HoldReasonAsync(x, "other");
        var reasonText = text switch { int n => new string('r', n), string s => s, _ => null };

        var res = await MoveAsync(x.Admin, id, Transition("hold", Rv(view), reasonId: other, reasonText: reasonText));

        if (outcome == "ok")
        {
            await OkAsync(res, "200-char other");
            Assert.Equal(reasonText, (await fx.LastEventAsync(x.Org, id, "hold")).ReasonText);
            return;
        }

        await RefusedAsync(res, (HttpStatusCode)422, outcome, $"other text {text}");
        Assert.Equal("in_progress", await fx.DbStatusAsync(x.Org, id));
    }

    // ============================================================================ timestamps (WOM-42)

    [Fact] // WOM-42-AC1: a start entered 10 minutes earlier (inside the 15-minute margin): occurred-at is the entered time, recorded-at is the server time, no late flag
    public async Task WOM42_AC1_GivenStartInsideMargin_WhenSaved_ThenOccurredAtEnteredRecordedAtServerNoLateFlag()
    {
        var x = await SetupAsync(fx, "r3-ts1");
        var (id, view) = await OrderInAsync(fx, x, "approved");
        var occurred = DateTimeOffset.UtcNow.AddMinutes(-10);
        var before = DateTimeOffset.UtcNow;

        await MoveOkAsync(x.Admin, id, Transition("start", Rv(view), occurredAt: occurred), "start");

        var ev = await fx.LastEventAsync(x.Org, id, "start");
        Assert.InRange(ev.Occurred, occurred - TimeSpan.FromSeconds(1), occurred + TimeSpan.FromSeconds(1));
        Assert.InRange(ev.Recorded, before - Slack, DateTimeOffset.UtcNow + Slack);
        Assert.False(ev.Late);
        var history = await OkArrayAsync(await x.Admin.GetAsync($"{Base}/{id}/history"), "history");
        var h = history[0]!.AsObject();
        Assert.Equal("start", (string?)h["transition"]);
        Assert.Equal("approved", (string?)h["fromStatus"]);
        Assert.Equal("in_progress", (string?)h["toStatus"]);
        Assert.False((bool)h["lateEntry"]!);
        Assert.Equal("Ada Admin", (string?)h["actorName"]);
        Assert.InRange((DateTimeOffset)h["occurredAt"]!, occurred - TimeSpan.FromSeconds(1), occurred + TimeSpan.FromSeconds(1));
        Assert.True((DateTimeOffset)h["recordedAt"]! > (DateTimeOffset)h["occurredAt"]!);
    }

    [Fact] // WOM-42-AC2: occurred-at earlier than now by more than the margin: without a late reason -> 422 late_reason_required and no change; with one -> saved with late_entry true and the reason
    public async Task WOM42_AC2_GivenLateEntry_WhenSavedWithoutAndWithReason_ThenRefusedThenFlagged()
    {
        var x = await SetupAsync(fx, "r3-ts2");
        var (id, view) = await OrderInAsync(fx, x, "approved");
        var occurred = DateTimeOffset.UtcNow.AddHours(-2);

        await RefusedAsync(await MoveAsync(x.Admin, id, Transition("start", Rv(view), occurredAt: occurred)), (HttpStatusCode)422, "late_reason_required", "late without reason");
        Assert.Equal("approved", await fx.DbStatusAsync(x.Org, id));
        Assert.Equal(0L, await fx.StatusEventsAsync(x.Org, id, "start"));
        Assert.Equal(0L, await fx.AuditAsync(x.Org, "workorders.workorder.started", id));

        await MoveOkAsync(x.Admin, id, Transition("start", Rv(view), occurredAt: occurred, lateReason: "Paper job card entered at shift end"), "late with reason");

        var ev = await fx.LastEventAsync(x.Org, id, "start");
        Assert.True(ev.Late);
        Assert.Equal("Paper job card entered at shift end", ev.LateReason);
        Assert.InRange(ev.Occurred, occurred - TimeSpan.FromSeconds(1), occurred + TimeSpan.FromSeconds(1));
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.started", id));
        var h = (await OkArrayAsync(await x.Admin.GetAsync($"{Base}/{id}/history"), "history"))[0]!.AsObject();
        Assert.True((bool)h["lateEntry"]!);
        Assert.Equal("Paper job card entered at shift end", (string?)h["lateReason"]);
    }

    [Theory] // WOM-42 margin boundary (rule workorders.timestamps.late_margin_minutes = 15): 14 minutes back is not late; 16 minutes back without reason is refused
    [InlineData(-14, true)]
    [InlineData(-16, false)]
    public async Task WOM42_GivenOccurredAtNearMargin_WhenSavedWithoutReason_ThenBoundaryHolds(int minutes, bool ok)
    {
        var x = await SetupAsync(fx, "r3-ts-margin");
        var (id, view) = await OrderInAsync(fx, x, "approved");
        var res = await MoveAsync(x.Admin, id, Transition("start", Rv(view), occurredAt: DateTimeOffset.UtcNow.AddMinutes(minutes)));
        if (ok)
        {
            await OkAsync(res, $"{minutes} min");
            Assert.False((await fx.LastEventAsync(x.Org, id, "start")).Late);
        }
        else
        {
            await RefusedAsync(res, (HttpStatusCode)422, "late_reason_required", $"{minutes} min");
        }
    }

    [Theory] // WOM-42-AC3: an occurred-at in the future (more than 2 minutes) -> 422 occurred_in_future; 1 minute ahead (clock skew) is accepted
    [InlineData(10, false)]
    [InlineData(1, true)]
    public async Task WOM42_AC3_GivenFutureOccurredAt_WhenSaved_ThenRefusedBeyondTolerance(int minutes, bool ok)
    {
        var x = await SetupAsync(fx, "r3-ts-future");
        var (id, view) = await OrderInAsync(fx, x, "approved");
        var res = await MoveAsync(x.Admin, id, Transition("start", Rv(view), occurredAt: DateTimeOffset.UtcNow.AddMinutes(minutes)));
        if (ok) await OkAsync(res, $"+{minutes} min");
        else
        {
            await RefusedAsync(res, (HttpStatusCode)422, "occurred_in_future", $"+{minutes} min");
            Assert.Equal("approved", await fx.DbStatusAsync(x.Org, id));
        }
    }

    [Fact] // WOM-42-AC3: a recordedAt sent in the body is ignored (the server clock is used); the database refuses an update of recorded_at by the application role (append-only, no UPDATE grant)
    public async Task WOM42_AC3_GivenRecordedAtInBodyAndDirectUpdate_WhenSubmitted_ThenIgnoredAndRefused()
    {
        var x = await SetupAsync(fx, "r3-ts-rec");
        var (id, view) = await OrderInAsync(fx, x, "approved");
        var forged = DateTimeOffset.UtcNow.AddDays(-30);
        var before = DateTimeOffset.UtcNow;

        await OkAsync(await MoveAsync(x.Admin, id, new { transition = "start", rowVersion = Rv(view), recordedAt = forged }), "start with recordedAt");

        var ev = await fx.LastEventAsync(x.Org, id, "start");
        Assert.InRange(ev.Recorded, before - Slack, DateTimeOffset.UtcNow + Slack);

        var raised = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "UPDATE app.work_order_status_event SET recorded_at = now() - interval '30 days' WHERE work_order_id = @w", ("w", id)));
        Assert.NotNull(raised);
        Assert.InRange((await fx.LastEventAsync(x.Org, id, "start")).Recorded, before - Slack, DateTimeOffset.UtcNow + Slack);
    }

    [Fact] // WOM-42-AC4: each organization reads only its own timeline; B gets 404 on A's history; history is newest first with both times
    public async Task WOM42_AC4_GivenTwoOrganizations_WhenReadingHistory_ThenOwnOnlyAndNewestFirst()
    {
        var x = await SetupAsync(fx, "r3-ts-iso");
        var b = await SetupAsync(fx, "r3-ts-iso-b");
        var (id, _) = await OrderInAsync(fx, x, "in_progress");

        var history = await OkArrayAsync(await x.Admin.GetAsync($"{Base}/{id}/history"), "history");
        Assert.Equal(new[] { "start", "approve" }, history.Take(2).Select(h => (string)h!["transition"]!));
        Assert.All(history.Take(2), h => Assert.NotNull(h!["recordedAt"]));
        await RefusedAsync(await b.Admin.GetAsync($"{Base}/{id}/history"), HttpStatusCode.NotFound, null, "org B history");
    }
}
