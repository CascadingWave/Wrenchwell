using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R1bQa;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R1b, WOM-06 priority levels and response clock (WorkOrders spec 5 and 6.5 CL1-CL5; D13; R1b contract section 1).
/// Seeds (baseline-config.json): Emergency 60 min, Urgent 240, Routine 2880, Low none; wall basis; notify_supervisor; no seeded
/// type needs approval, so Corrective orders start their clock at creation.
/// Time: the breach job runs on a service provider whose IClock is <see cref="R1bQa.Shifted"/> (real time plus a shift); the
/// pause/resume test drives the API host with the same clock (CustodyTests CR-09 pattern), in steps shorter than the 30-minute
/// idle timeout so the session stays alive.
/// Assumptions encoded (contract silent): a clock that has not started yet shows state "none"; breach notices go to users holding
/// the Supervisor/Approver baseline role at the order's site (not to a supervisor of another site, not to technicians); a hold
/// after the clock stopped neither pauses nor resumes it; the paused audit carries the hold reason (code or id).
/// Red until the clock, the priority settings endpoints and WorkOrderClockJobs exist.
/// </summary>
public sealed class WorkOrderClockTests(TestDatabase fx)
{
    private static readonly TimeSpan Min = TimeSpan.FromMinutes(1);

    private Task<Guid> HoldReasonAsync(Ctx x) => R4Assets.ListValueAsync(fx, x.Org, ListHold, "parts");

    private Task<Guid> CancelReasonAsync(Ctx x) => R4Assets.ListValueAsync(fx, x.Org, ListCancel, "duplicate");

    // ============================================================================ AC1 start and stop

    [Fact] // WOM-06-AC1: Emergency (60) on an order needing no approval: the clock starts at creation (audited with the create, same request), stops at the first In progress (audited, response met stored)
    public async Task WOM06_AC1_GivenEmergencyNoApproval_WhenCreatedThenStarted_ThenClockStartsAtCreationAndStopsAtFirstInProgress()
    {
        var x = await SetupAsync(fx, "r3b-clk-ac1");
        var before = DateTimeOffset.UtcNow;
        var view = await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioEmergency));
        var id = Id(view);

        var clock = Clock(view);
        Assert.Equal("running", (string?)clock["state"]);
        Assert.Equal(60, (int)clock["targetMinutes"]!);
        Assert.Equal("wall", (string?)clock["basis"]);
        Assert.InRange((DateTimeOffset)clock["startedAt"]!, before - Slack, DateTimeOffset.UtcNow + Slack);
        Assert.InRange((decimal)clock["remainingMinutes"]!, 57m, 60m);
        Assert.Null((string?)clock["breachedAt"]);
        Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.started", id));
        Assert.True(await fx.SameRequestAsync(x.Org, "workorders.workorder.created", "workorders.clock.started", id) >= 1, "clock.started is written with the create (same request)");
        Assert.StartsWith("running|", await fx.ClockRowAsync(x.Org, id));

        // approve does not restart or duplicate it
        await StepAsync(x.Admin, id, "approve");
        Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.started", id));

        // first In progress stops it
        var started = await StepAsync(x.Admin, id, "start");
        Assert.Equal("stopped", ClockState(started));
        Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.stopped", id));
        Assert.True(await fx.SameRequestAsync(x.Org, "workorders.workorder.started", "workorders.clock.stopped", id) >= 1, "clock.stopped is written with the start transition");
        var row = (await fx.ClockRowAsync(x.Org, id)).Split('|');
        Assert.Equal("stopped", row[0]);
        Assert.NotEqual("", row[2]); // stopped_at
        Assert.NotEqual("", row[4]); // response_met_at (spec 6.5 CL4)

        // a hold and release after work started neither pauses nor resumes the stopped clock
        await StepAsync(x.Admin, id, "hold", reasonId: await HoldReasonAsync(x));
        var released = await StepAsync(x.Admin, id, "release");
        Assert.Equal("stopped", ClockState(released));
        Assert.Equal(0L, await fx.ClockAuditAsync(x.Org, "workorders.clock.paused", id));
        Assert.Equal(0L, await fx.ClockAuditAsync(x.Org, "workorders.clock.resumed", id));

        // a stopped clock never breaches
        await RunClockJobAsync(x.Org, TimeSpan.FromHours(3));
        Assert.Equal(0L, await fx.ClockAuditAsync(x.Org, "workorders.clock.breached", id));
        Assert.Equal("stopped", ClockState(await ViewAsync(x.Admin, id)));
    }

    [Fact] // WOM-06-AC1 (approval applies): no clock while Draft and Pending approval; it starts at Approved (WO4), audited once
    public async Task WOM06_AC1_GivenTypeNeedingApproval_WhenSubmittedThenApproved_ThenClockStartsAtApproved()
    {
        var x = await SetupAsync(fx, "r3b-clk-appr");
        await SetTypeAsync(x.Admin, x.TypeCorrective, approvalRequired: true);
        var view = await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioEmergency));
        var id = Id(view);

        Assert.Equal("none", ClockState(view));
        Assert.Null((string?)Clock(view)["startedAt"]);
        Assert.Equal(0L, await fx.ClockAuditAsync(x.Org, "workorders.clock.started", id));

        var pending = await StepAsync(x.Admin, id, "submit");
        Assert.Equal("pending_approval", (string?)pending["status"]);
        Assert.Equal("none", ClockState(pending));

        var before = DateTimeOffset.UtcNow;
        // R3b separation (F49): the creator may not approve their own order - a Supervisor approves (disclosed test edit R3b)
        var approver = await fx.WoUserAsync(x.O, BaselineRoles.Supervisor, "clkappr", x.O.Org.SiteId);
        var approved = await StepAsync(approver.Client, id, "approve");
        Assert.Equal("running", ClockState(approved));
        Assert.InRange((DateTimeOffset)Clock(approved)["startedAt"]!, before - Slack, DateTimeOffset.UtcNow + Slack);
        Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.started", id));
        Assert.True(await fx.SameRequestAsync(x.Org, "workorders.workorder.approved", "workorders.clock.started", id) >= 1, "clock.started is written with the approval");
    }

    [Fact] // spec 6.5 CL1 guard: a priority without a target (Low) has no clock - state none, nothing audited, the job never breaches it
    public async Task WOM06_GivenPriorityWithoutTarget_WhenCreated_ThenNoClockAndNoBreach()
    {
        var x = await SetupAsync(fx, "r3b-clk-low");
        var view = await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioLow));
        var id = Id(view);

        Assert.Equal("none", ClockState(view));
        Assert.Null((int?)Clock(view)["targetMinutes"]);
        Assert.Null((decimal?)Clock(view)["remainingMinutes"]);
        Assert.Equal(0L, await fx.ClockAuditTotalAsync(x.Org, id));

        await RunClockJobAsync(x.Org, TimeSpan.FromDays(30));
        Assert.Equal(0L, await fx.ClockAuditTotalAsync(x.Org, id));
        Assert.Equal(0L, await fx.AllBreachNotesAsync(x.Org, id));
    }

    [Fact] // contract 1: cancel stops the clock (CL4 on WO16), audited; the cancelled order is never breached
    public async Task WOM06_GivenRunningClock_WhenOrderCancelled_ThenClockStoppedAndNeverBreached()
    {
        var x = await SetupAsync(fx, "r3b-clk-cancel");
        var view = await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioEmergency));
        var id = Id(view);

        var cancelled = await StepAsync(x.Admin, id, "cancel", reasonId: await CancelReasonAsync(x));

        Assert.Equal("stopped", ClockState(cancelled));
        Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.stopped", id));
        Assert.True(await fx.SameRequestAsync(x.Org, "workorders.workorder.cancelled", "workorders.clock.stopped", id) >= 1, "clock.stopped is written with the cancel");
        await RunClockJobAsync(x.Org, TimeSpan.FromHours(2));
        Assert.Equal(0L, await fx.ClockAuditAsync(x.Org, "workorders.clock.breached", id));
    }

    // ============================================================================ AC2 hold pauses, release resumes

    [Fact] // WOM-06-AC2: on hold at +5 (reason recorded), released at +35: the 30 paused minutes are not counted and the remaining target resumes (60 - 5 - 10 = 45 at +45)
    public async Task WOM06_AC2_GivenRunningClock_WhenHeldThirtyMinutesAndReleased_ThenPausedMinutesNotCounted()
    {
        var x = await SetupAsync(fx, "r3b-clk-ac2");
        var (_, c) = await fx.ShiftUserAsync(x.O, BaselineRoles.Administrator, "clkadm");
        var hold = await HoldReasonAsync(x);
        try
        {
            Shifted.Shift = TimeSpan.Zero;
            var id = Id(await CreateOkAsync(c, NewWo(x, priority: x.PrioEmergency)));
            Shifted.Shift = 1 * Min;
            await StepAsync(c, id, "approve");

            Shifted.Shift = 5 * Min;
            var held = await StepAsync(c, id, "hold", reasonId: hold);
            Assert.Equal("paused", ClockState(held));
            Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.paused", id));
            Assert.True(await fx.SameRequestAsync(x.Org, "workorders.workorder.held", "workorders.clock.paused", id) >= 1, "clock.paused is written with the hold");
            var pausedText = await fx.ClockAuditTextAsync(x.Org, "workorders.clock.paused", id);
            Assert.True(pausedText.Contains("parts", StringComparison.OrdinalIgnoreCase) || pausedText.Contains(hold.ToString(), StringComparison.OrdinalIgnoreCase),
                $"the pause records the hold reason: {pausedText}");

            Shifted.Shift = 20 * Min;
            var whilePaused = await ViewAsync(c, id);
            Assert.Equal("paused", ClockState(whilePaused));
            Assert.InRange(Remaining(whilePaused), 54m, 56m); // frozen at 60 - 5

            Shifted.Shift = 35 * Min;
            var released = await StepAsync(c, id, "release");
            Assert.Equal("running", ClockState(released));
            Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.resumed", id));
            Assert.True(await fx.SameRequestAsync(x.Org, "workorders.workorder.released", "workorders.clock.resumed", id) >= 1, "clock.resumed is written with the release");

            Shifted.Shift = 45 * Min;
            var after = await ViewAsync(c, id);
            Assert.Equal("running", ClockState(after));
            Assert.InRange(Remaining(after), 44m, 46m);
            Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.started", id)); // resume is not a second start
        }
        finally
        {
            Shifted.Shift = TimeSpan.Zero;
        }
    }

    [Fact] // WOM-06-AC2 negative: a paused clock is not breached by the job however long it waits
    public async Task WOM06_AC2_GivenPausedClock_WhenJobRunsLongAfterTheTarget_ThenNotBreached()
    {
        var x = await SetupAsync(fx, "r3b-clk-pausejob");
        var (id, _) = await OrderInAsync(fx, x, "approved", NewWo(x, priority: x.PrioEmergency));
        await StepAsync(x.Admin, id, "hold", reasonId: await HoldReasonAsync(x));

        await RunClockJobAsync(x.Org, TimeSpan.FromHours(6));

        Assert.Equal(0L, await fx.ClockAuditAsync(x.Org, "workorders.clock.breached", id));
        Assert.Equal("paused", ClockState(await ViewAsync(x.Admin, id)));
        Assert.Equal(0L, await fx.AllBreachNotesAsync(x.Org, id));
    }

    // ============================================================================ AC3 breach

    [Fact] // WOM-06-AC3: not breached before the target; at the target the job sets breached once, audits workorders.clock.breached once (system job), notifies the site supervisor once; re-runs add nothing; the order shows breached
    public async Task WOM06_AC3_GivenTargetElapsed_WhenJobRunsRepeatedly_ThenBreachedAuditedAndSupervisorNotifiedOnce()
    {
        var x = await SetupAsync(fx, "r3b-clk-ac3");
        var sup = await fx.WoUserAsync(x.O, BaselineRoles.Supervisor, "clksup", x.O.Org.SiteId);
        var sup2 = await fx.WoUserAsync(x.O, BaselineRoles.Supervisor, "clksup2", x.S.Site2);
        var tec = await fx.WoUserAsync(x.O, BaselineRoles.Technician, "clktec", x.O.Org.SiteId);
        var view = await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioEmergency));
        var id = Id(view);

        await RunClockJobAsync(x.Org, TimeSpan.FromMinutes(30)); // control: half way
        Assert.Equal(0L, await fx.ClockAuditAsync(x.Org, "workorders.clock.breached", id));
        Assert.Equal(0L, await fx.BreachNotesAsync(x.Org, sup.Id, id));

        await RunClockJobAsync(x.Org, TimeSpan.FromMinutes(61));

        Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.breached", id));
        Assert.EndsWith("system_job", await fx.ClockAuditTextAsync(x.Org, "workorders.clock.breached", id));
        Assert.Equal(1L, await fx.BreachNotesAsync(x.Org, sup.Id, id));
        Assert.Equal(0L, await fx.BreachNotesAsync(x.Org, sup2.Id, id)); // another site's supervisor is not told
        Assert.Equal(0L, await fx.BreachNotesAsync(x.Org, tec.Id, id));
        var row = (await fx.ClockRowAsync(x.Org, id)).Split('|');
        Assert.Equal("breached", row[0]);
        Assert.NotEqual("", row[3]); // breached_at

        var shown = await ViewAsync(x.Admin, id);
        Assert.Equal("breached", ClockState(shown));
        Assert.NotNull((string?)Clock(shown)["breachedAt"]);
        Assert.True(Clock(shown)["remainingMinutes"] is null || (decimal)Clock(shown)["remainingMinutes"]! == 0m, "a breached clock has no time left");

        await RunClockJobAsync(x.Org, TimeSpan.FromMinutes(62)); // re-run: no-op
        await RunClockJobAsync(x.Org, TimeSpan.FromHours(5));
        Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.breached", id));
        Assert.Equal(1L, await fx.BreachNotesAsync(x.Org, sup.Id, id));
    }

    [Fact] // WOM-06-AC3 (contract 1): breach action "escalate" with no escalation rule behaves as notify supervisor (one notice, one breach audit)
    public async Task WOM06_AC3_GivenEscalateActionWithoutRule_WhenBreached_ThenSupervisorNotifiedOnce()
    {
        var x = await SetupAsync(fx, "r3b-clk-esc");
        await SetPriorityAsync(x.Admin, x.PrioEmergency, ("breachAction", "escalate"));
        var sup = await fx.WoUserAsync(x.O, BaselineRoles.Supervisor, "escsup", x.O.Org.SiteId);
        var id = Id(await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioEmergency)));

        await RunClockJobAsync(x.Org, TimeSpan.FromMinutes(61));
        await RunClockJobAsync(x.Org, TimeSpan.FromMinutes(90));

        Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.breached", id));
        Assert.Equal(1L, await fx.BreachNotesAsync(x.Org, sup.Id, id));
    }

    [Fact] // WOM-06-AC3 + tenant scope: the job for organization B never breaches organization A's order
    public async Task WOM06_AC3_GivenJobForAnotherOrganization_WhenRun_ThenOrgAOrderUntouched()
    {
        var a = await SetupAsync(fx, "r3b-clk-isoa");
        var b = await SetupAsync(fx, "r3b-clk-isob");
        var id = Id(await CreateOkAsync(a.Admin, NewWo(a, priority: a.PrioEmergency)));

        await RunClockJobAsync(b.Org, TimeSpan.FromMinutes(61));
        Assert.Equal(0L, await fx.ClockAuditAsync(a.Org, "workorders.clock.breached", id));
        Assert.Equal("running", ClockState(await ViewAsync(a.Admin, id)));

        await RunClockJobAsync(a.Org, TimeSpan.FromMinutes(61)); // control
        Assert.Equal(1L, await fx.ClockAuditAsync(a.Org, "workorders.clock.breached", id));
    }

    // ============================================================================ AC4 permissions, isolation, target changes

    [Fact] // WOM-06-AC4: changing a target never alters a stopped clock, and a running clock keeps the target captured at start; a new order takes the new target
    public async Task WOM06_AC4_GivenRunningAndStoppedClocks_WhenTargetChanged_ThenBothKeepTheirSnapshotAndNewOrdersUseTheNewTarget()
    {
        var x = await SetupAsync(fx, "r3b-clk-snap");
        var running = Id(await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioEmergency)));
        var (stopped, _) = await OrderInAsync(fx, x, "in_progress", NewWo(x, priority: x.PrioEmergency));
        Assert.Equal("stopped", ClockState(await ViewAsync(x.Admin, stopped)));

        await SetPriorityAsync(x.Admin, x.PrioEmergency, ("responseTargetMinutes", 30));

        var r = await ViewAsync(x.Admin, running);
        Assert.Equal(60, (int)Clock(r)["targetMinutes"]!);
        Assert.Equal("running", ClockState(r));
        Assert.EndsWith("|60", await fx.ClockRowAsync(x.Org, running)); // parameters.target_minutes snapshot
        var s = await ViewAsync(x.Admin, stopped);
        Assert.Equal(60, (int)Clock(s)["targetMinutes"]!);
        Assert.Equal("stopped", ClockState(s));
        Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.started", stopped)); // exactly one start, no restart

        var fresh = await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioEmergency));
        Assert.Equal(30, (int)Clock(fresh)["targetMinutes"]!);

        // the running order is still not breached at +31 (its own target is 60)
        await RunClockJobAsync(x.Org, TimeSpan.FromMinutes(31));
        Assert.Equal(0L, await fx.ClockAuditAsync(x.Org, "workorders.clock.breached", running));
        Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.breached", Id(fresh)));
    }

    [Theory] // WOM-06-AC4: a Technician (and a Planner: no administer) editing a priority target gets 403 and nothing changes
    [InlineData("TEC")]
    [InlineData("PLN")]
    [InlineData("SUP")]
    public async Task WOM06_AC4_GivenRoleWithoutAdminister_WhenEditingPriority_Then403AndUnchanged(string role)
    {
        var x = await SetupAsync(fx, "r3b-prio-perm");
        var u = await fx.WoUserAsync(x.O, Roles(role), role.ToLowerInvariant() + "prio");
        var before = await PriorityAsync(x.Admin, x.PrioUrgent);
        var audits = await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'workorders.priority.updated'");

        var body = await PriorityBodyAsync(x.Admin, x.PrioUrgent, ("responseTargetMinutes", 999));
        await RefusedAsync(await PutPriorityAsync(u.Client, x.PrioUrgent, body), HttpStatusCode.Forbidden, null, $"{role} edits a priority");

        var after = await PriorityAsync(x.Admin, x.PrioUrgent);
        Assert.Equal((int?)before["responseTargetMinutes"], (int?)after["responseTargetMinutes"]);
        Assert.Equal((int)before["rowVersion"]!, (int)after["rowVersion"]!);
        Assert.Equal(audits, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'workorders.priority.updated'"));
    }

    [Fact] // WOM-06-AC4: organization B never sees or changes A's priorities (A's value ids are not in B's list; PUT on A's id is 404) and A's order with its clock answers 404 to B
    public async Task WOM06_AC4_GivenOrgB_WhenReadingOrEditingOrgAPriorities_ThenNotListedAnd404()
    {
        var a = await SetupAsync(fx, "r3b-prio-isoa");
        var b = await SetupAsync(fx, "r3b-prio-isob");
        var aIds = (await PrioritiesAsync(a.Admin)).Select(p => (string)p["valueId"]!).ToHashSet();
        var bList = await PrioritiesAsync(b.Admin);
        Assert.Equal(4, bList.Length); // control: B reads its own four
        Assert.DoesNotContain(bList, p => aIds.Contains((string)p["valueId"]!));

        var body = await PriorityBodyAsync(a.Admin, a.PrioEmergency, ("responseTargetMinutes", 5));
        await RefusedAsync(await PutPriorityAsync(b.Admin, a.PrioEmergency, body), HttpStatusCode.NotFound, null, "B edits A's priority");
        Assert.Equal(60, (int)(await PriorityAsync(a.Admin, a.PrioEmergency))["responseTargetMinutes"]!);

        var id = Id(await CreateOkAsync(a.Admin, NewWo(a, priority: a.PrioEmergency)));
        var res = await GetAsync(b.Admin, id);
        await RefusedAsync(res, HttpStatusCode.NotFound, null, "B reads A's order");
    }

    // ============================================================================ priority settings list (scr-wom-priority-list)

    [Fact] // WOM-06 (contract 1): GET priorities answers the four seeded levels with targets, basis, breach action, rank and the emergency flag
    public async Task WOM06_GivenSeededOrganization_WhenListingPriorities_ThenFourLevelsWithTargetsAndActions()
    {
        var x = await SetupAsync(fx, "r3b-prio-list");
        var list = await PrioritiesAsync(x.Admin);

        Assert.Equal(4, list.Length);
        var byCode = list.ToDictionary(p => (string)p["code"]!);
        Assert.Equal(["emergency", "low", "routine", "urgent"], byCode.Keys.Order().ToArray());
        Assert.Equal(60, (int?)byCode["emergency"]["responseTargetMinutes"]);
        Assert.Equal(240, (int?)byCode["urgent"]["responseTargetMinutes"]);
        Assert.Equal(2880, (int?)byCode["routine"]["responseTargetMinutes"]);
        Assert.Null((int?)byCode["low"]["responseTargetMinutes"]);
        Assert.True((bool)byCode["emergency"]["emergency"]!);
        Assert.False((bool)byCode["urgent"]["emergency"]!);
        Assert.Equal([1, 2, 3, 4], new[] { "emergency", "urgent", "routine", "low" }.Select(c => (int)byCode[c]["rank"]!).ToArray());
        foreach (var p in list)
        {
            Assert.Equal("wall", (string?)p["clockBasis"]);
            Assert.Equal("notify_supervisor", (string?)p["breachAction"]);
            Assert.False(string.IsNullOrWhiteSpace((string?)p["label"]));
            Assert.True((bool)p["active"]!);
            Assert.NotNull(p["inUse"]);
            Assert.True((int)p["rowVersion"]! >= 1);
        }

        Assert.Equal(x.PrioEmergency, Guid.Parse((string)byCode["emergency"]["valueId"]!));
    }

    [Fact] // WOM-06 (contract 1): an administrator changes Urgent's target, basis and action: 200, served back, workorders.priority.updated audited with old and new; a stale rowVersion -> 412 and nothing changes
    public async Task WOM06_GivenAdministrator_WhenEditingPriority_ThenSavedAuditedOldNewAndStale412()
    {
        var x = await SetupAsync(fx, "r3b-prio-edit");
        var before = await PriorityAsync(x.Admin, x.PrioUrgent);
        var setting = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.work_order_priority_setting WHERE priority_value_id = @v", ("v", x.PrioUrgent)));

        var saved = await SetPriorityAsync(x.Admin, x.PrioUrgent, ("responseTargetMinutes", 300), ("clockBasis", "business"), ("breachAction", "escalate"));

        Assert.Equal(300, (int)saved["responseTargetMinutes"]!);
        Assert.Equal("business", (string?)saved["clockBasis"]);
        Assert.Equal("escalate", (string?)saved["breachAction"]);
        Assert.True((int)saved["rowVersion"]! > (int)before["rowVersion"]!);
        var served = await PriorityAsync(x.Admin, x.PrioUrgent);
        Assert.Equal(300, (int)served["responseTargetMinutes"]!);
        var audit = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(old_value::text, '') || ' | ' || coalesce(new_value::text, '') FROM audit.audit_event
            WHERE action = 'workorders.priority.updated' AND entity_id IN (@v, @s) ORDER BY seq DESC LIMIT 1
            """, ("v", x.PrioUrgent), ("s", setting)));
        Assert.Contains("240", audit.Split(" | ")[0], StringComparison.Ordinal);
        Assert.Contains("300", audit.Split(" | ")[1], StringComparison.Ordinal);

        var stale = new Dictionary<string, object?>(await PriorityBodyAsync(x.Admin, x.PrioUrgent, ("responseTargetMinutes", 120))) { ["rowVersion"] = (int)before["rowVersion"]! };
        await RefusedAsync(await PutPriorityAsync(x.Admin, x.PrioUrgent, stale), HttpStatusCode.PreconditionFailed, null, "stale priority edit");
        Assert.Equal(300, (int)(await PriorityAsync(x.Admin, x.PrioUrgent))["responseTargetMinutes"]!);
    }

    [Theory] // WOM-06 validation checklist: target zero / negative, unknown basis, unknown breach action, blank name, missing rowVersion -> 422 field error, nothing saved
    [InlineData("responseTargetMinutes", 0)]
    [InlineData("responseTargetMinutes", -5)]
    [InlineData("clockBasis", "fortnight")]
    [InlineData("clockBasis", "")]
    [InlineData("breachAction", "shout")]
    [InlineData("label", "   ")]
    [InlineData("rowVersion", null)]
    public async Task WOM06_GivenInvalidPriorityEdit_WhenSaved_Then422FieldErrorAndUnchanged(string field, object? value)
    {
        var x = await SetupAsync(fx, "r3b-prio-valid");
        var before = await PriorityAsync(x.Admin, x.PrioRoutine);
        var body = await PriorityBodyAsync(x.Admin, x.PrioRoutine, (field, value));

        await FieldErrorAsync(await PutPriorityAsync(x.Admin, x.PrioRoutine, body), field, $"{field}={value}");

        var after = await PriorityAsync(x.Admin, x.PrioRoutine);
        Assert.Equal((int)before["rowVersion"]!, (int)after["rowVersion"]!);
        Assert.Equal(2880, (int)after["responseTargetMinutes"]!);
    }

    [Fact] // WOM-06 boundary: no target (null) is a valid setting - Low stays without a clock; the largest whole target is accepted
    public async Task WOM06_GivenBoundaryTargets_WhenSaved_ThenNullAndLargeAccepted()
    {
        var x = await SetupAsync(fx, "r3b-prio-bound");
        var low = await SetPriorityAsync(x.Admin, x.PrioLow, ("responseTargetMinutes", null));
        Assert.Null((int?)low["responseTargetMinutes"]);
        var big = await SetPriorityAsync(x.Admin, x.PrioLow, ("responseTargetMinutes", int.MaxValue));
        Assert.Equal(int.MaxValue, (int)big["responseTargetMinutes"]!);
        var one = await SetPriorityAsync(x.Admin, x.PrioLow, ("responseTargetMinutes", 1));
        Assert.Equal(1, (int)one["responseTargetMinutes"]!);
    }

    [Fact] // WOM-06 negatives: an unknown value id and a value of another list (a type) answer 404; a malformed body 400/422; no session 401
    public async Task WOM06_GivenWrongTargetsOrNoSession_WhenEditingPriority_Then404Or400Or401()
    {
        var x = await SetupAsync(fx, "r3b-prio-neg");
        var body = await PriorityBodyAsync(x.Admin, x.PrioRoutine);
        await RefusedAsync(await PutPriorityAsync(x.Admin, Guid.CreateVersion7(), body), HttpStatusCode.NotFound, null, "unknown value");
        await RefusedAsync(await PutPriorityAsync(x.Admin, x.TypeCorrective, body), HttpStatusCode.NotFound, null, "a type value is not a priority");

        var malformed = await x.Admin.SendAsync(HttpMethod.Put, $"{Priorities}/{x.PrioRoutine}", "not an object");
        Assert.True(malformed.StatusCode is HttpStatusCode.BadRequest or (HttpStatusCode)422, $"malformed body: {(int)malformed.StatusCode}");

        var anonymous = new ApiClient(fx.Api);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Priorities)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsync($"{Priorities}/{x.PrioRoutine}", body)).StatusCode);
    }

    [Fact] // performance floor (list endpoint): the priority list answers within 2 seconds with in-use counts after 40 orders exist
    public async Task WOM06_GivenFortyOrders_WhenListingPriorities_ThenAnswersQuicklyWithInUse()
    {
        var x = await SetupAsync(fx, "r3b-prio-perf");
        for (var i = 0; i < 40; i++) await CreateOkAsync(x.Admin, NewWo(x, priority: i % 2 == 0 ? x.PrioUrgent : x.PrioRoutine, title: $"Load order {i:00}"));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var list = await PrioritiesAsync(x.Admin);
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"priority list took {sw.Elapsed}");
        var urgent = list.Single(p => (string)p["code"]! == "urgent");
        Assert.True(urgent["inUse"] is JsonValue v && (v.TryGetValue<bool>(out var used) ? used : (int)urgent["inUse"]! > 0), "Urgent is in use");
    }
}
