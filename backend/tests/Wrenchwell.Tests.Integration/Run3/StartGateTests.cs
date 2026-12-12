using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R4bQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R4b, permits and the start gate (WOM-27; Checklists spec 8 "Permits" and "Start gate"; WorkOrders spec 6.1 WO9; D8; contract
/// F61, F65, F67). The gate runs inside WO9 server side: panel acknowledged, required permits current (legally required = hard, no
/// override; internal = start with a reason, supervisor notified), before_start steps passed (hard / warn_reason). It never blocks
/// complete or close (domain rule 5). PermitExpiryJobs notifies once per permit that expires while In progress. Routes and reads:
/// <see cref="R4bQa"/> D6-D10, D12. The fail-closed case (the gate cannot be evaluated) is a unit case (Unit/Run3/StartGateTests):
/// no service fault can be injected deterministically here.
/// </summary>
public sealed class StartGateTests(TestDatabase fx)
{
    private sealed record Gate(WoQa.Ctx X, R3bQa.U Tec, Guid Wo, Guid PermitTemplate, string PermitName);

    /// <summary>An Approved order assigned to a technician whose template requires a permit (hard or soft) and carries the given steps.</summary>
    private async Task<Gate> GateOrderAsync(string key, bool legallyRequired = true, IEnumerable<Dictionary<string, object?>>? steps = null)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "gus", x.O.Org.SiteId);
        var (pt, name) = await PermitTemplateAsync(x.Admin, legallyRequired ? "Hot work permit" : "Internal work permit", legallyRequired);
        var (t, _) = await TemplateAsync(x, "Gate " + key, steps ?? [R4aQa.Step("check", "Seal seated")],
            [R4aQa.Safety("hazard", "Hot surface"), R4aQa.Safety("permit", name, permitTemplate: pt)]);
        var wo = await AssignedOrderAsync(fx, x, t, tec.Id);
        return new Gate(x, tec, wo, pt, name);
    }

    private async Task AssertNotStartedAsync(Gate g) => Assert.Equal("approved", await fx.DbStatusAsync(g.X.Org, g.Wo));

    // ============================================================================ AC1 hard stop

    [Fact] // WOM-27-AC1: a legally required permit missing: start refused 409 wo_gate_blocked naming the permit, a reason never overrides it, status unchanged, start_blocked written; the view's gate lists it
    public async Task WOM27_AC1_GivenLegallyRequiredPermitMissing_WhenTechnicianStarts_ThenHardStopNamingPermitNoOverride()
    {
        var g = await GateOrderAsync("r4b-gate-hard");
        await AckOkAsync(g.Tec.Client, g.Wo);

        var body = await WoQa.RefusedAsync(await StartAsync(g.Tec.Client, g.Wo), HttpStatusCode.Conflict, "wo_gate_blocked", "start without the permit");
        Assert.Contains(g.PermitName, body!.ToJsonString(), StringComparison.Ordinal);
        var overridden = await WoQa.RefusedAsync(await StartAsync(g.Tec.Client, g.Wo, gateReason: "Permit office closed"), HttpStatusCode.Conflict, "wo_gate_blocked",
            "a reason never overrides a legal hard stop");
        Assert.Contains(g.PermitName, overridden!.ToJsonString(), StringComparison.Ordinal);

        await AssertNotStartedAsync(g);
        Assert.True(await AuditAsync(fx, g.X.Org, StartBlocked, g.Wo) >= 1, "workorders.workorder.start_blocked is written");
        Assert.Equal(0L, await AuditAsync(fx, g.X.Org, GateOverridden, g.Wo));
        var gate = Safety(await WoQa.ViewAsync(g.Tec.Client, g.Wo))["gate"]!;
        Assert.False((bool)gate["ready"]!);
        Assert.Contains(g.PermitName, gate["missing"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // WOM-27-AC1: a permit that has expired is not current: start refused naming it; a current permit entered on the order then lets the same start through
    public async Task WOM27_AC1_GivenExpiredPermit_WhenStarting_ThenRefusedUntilCurrentPermitEntered()
    {
        var g = await GateOrderAsync("r4b-gate-expired");
        await AckOkAsync(g.Tec.Client, g.Wo);
        var old = await PermitAsync(g.Tec.Client, g.Wo, g.PermitTemplate, "HW-0001");
        await ExpirePermitInDbAsync(fx, g.X.Org, old);

        var body = await WoQa.RefusedAsync(await StartAsync(g.Tec.Client, g.Wo), HttpStatusCode.Conflict, "wo_gate_blocked", "start with an expired permit");
        Assert.Contains(g.PermitName, body!.ToJsonString(), StringComparison.Ordinal);
        await AssertNotStartedAsync(g);

        await PermitAsync(g.Tec.Client, g.Wo, g.PermitTemplate, "HW-0098");
        Assert.Equal("in_progress", (string?)(await WoQa.OkAsync(await StartAsync(g.Tec.Client, g.Wo), "start with a current permit"))["status"]);
        Assert.Equal(1L, await fx.StatusEventsAsync(g.X.Org, g.Wo, "start"));
    }

    // ============================================================================ AC2 soft (internal permit)

    [Fact] // WOM-27-AC2: an internal permit missing: without a reason the start is refused naming it; with a reason it proceeds, the reason is stored, the override is audited and the supervisor notified
    public async Task WOM27_AC2_GivenInternalPermitMissing_WhenStartingWithReason_ThenStartsReasonStoredSupervisorNotified()
    {
        var g = await GateOrderAsync("r4b-gate-soft", legallyRequired: false);
        await R3bQa.UserAsync(fx, g.X, "SUP", "sam", g.X.O.Org.SiteId);
        await AckOkAsync(g.Tec.Client, g.Wo);

        var res = await StartAsync(g.Tec.Client, g.Wo);
        Assert.True(res.StatusCode is HttpStatusCode.Conflict or (HttpStatusCode)422, $"soft block without a reason: expected 409/422, got {(int)res.StatusCode}");
        Assert.Contains(g.PermitName, await TextAsync(res), StringComparison.Ordinal);
        await AssertNotStartedAsync(g);

        const string Reason = "Permit office closed overnight; supervisor on site";
        Assert.Equal("in_progress", (string?)(await WoQa.OkAsync(await StartAsync(g.Tec.Client, g.Wo, gateReason: Reason), "start with a gate reason"))["status"]);
        Assert.Equal(1L, await AuditAsync(fx, g.X.Org, GateOverridden, g.Wo));
        Assert.Contains(Reason, await AuditTextAsync(fx, g.X.Org, GateOverridden, g.Wo), StringComparison.Ordinal);
        var started = await AuditTextAsync(fx, g.X.Org, "workorders.workorder.started", g.Wo);
        Assert.True(started.Contains(Reason, StringComparison.Ordinal) || started.Contains("override", StringComparison.OrdinalIgnoreCase),
            $"workorders.workorder.started records the override: {started}");
        Assert.True(await OrderNoticesAsync(fx, g.X.Org, NoticeGateOverride, g.Wo) >= 1, "the supervisor is notified (work_order_gate_override)");
    }

    // ============================================================================ acknowledgement and before_start steps

    [Fact] // spec 8 table: the panel acknowledgement is required in both modes; an unacknowledged panel is a hard block naming it, even with a reason and a current permit
    public async Task WOM27_GivenPanelNotAcknowledged_WhenStarting_ThenRefusedNamingAcknowledgement()
    {
        var g = await GateOrderAsync("r4b-gate-ack");
        await PermitAsync(g.Tec.Client, g.Wo, g.PermitTemplate);

        var body = await WoQa.RefusedAsync(await StartAsync(g.Tec.Client, g.Wo, gateReason: "In a hurry"), HttpStatusCode.Conflict, "wo_gate_blocked", "start without acknowledging");
        Assert.Contains("acknowledg", body!.ToJsonString().ToLowerInvariant(), StringComparison.Ordinal);
        await AssertNotStartedAsync(g);

        await AckOkAsync(g.Tec.Client, g.Wo);
        await WoQa.OkAsync(await StartAsync(g.Tec.Client, g.Wo), "start after acknowledging");
    }

    [Fact] // spec 8 table: a before_start step with block mode hard must pass before start (refused naming the step); recorded passed while Approved, the start goes through
    public async Task WOM27_GivenHardBeforeStartStepPending_WhenStarting_ThenRefusedUntilPassed()
    {
        const string Isolate = "Isolate and lock out";
        var g = await GateOrderAsync("r4b-gate-step-hard", steps: [R4aQa.Step("check", Isolate, beforeStart: true, blockMode: "hard"), R4aQa.Step("check", "Seal seated")]);
        await AckOkAsync(g.Tec.Client, g.Wo);
        await PermitAsync(g.Tec.Client, g.Wo, g.PermitTemplate);

        var body = await WoQa.RefusedAsync(await StartAsync(g.Tec.Client, g.Wo, gateReason: "Will do it after"), HttpStatusCode.Conflict, "wo_gate_blocked", "hard before_start step pending");
        Assert.Contains(Isolate, body!.ToJsonString(), StringComparison.Ordinal);
        await AssertNotStartedAsync(g);

        await R4aQa.RecordOkAsync(g.Tec.Client, g.Wo, await R4aQa.StepIdAsync(g.Tec.Client, g.Wo, Isolate), "passed");
        await WoQa.OkAsync(await StartAsync(g.Tec.Client, g.Wo), "start after the before_start step passed");
    }

    [Fact] // spec 8 table: a before_start step with block mode warn_reason lets the start through only with a reason; the supervisor is notified
    public async Task WOM27_GivenWarnBeforeStartStepPending_WhenStartingWithReason_ThenStartsAndNotifies()
    {
        const string Walk = "Walk the area";
        var g = await GateOrderAsync("r4b-gate-step-warn", steps: [R4aQa.Step("check", Walk, beforeStart: true, blockMode: "warn_reason")]);
        await R3bQa.UserAsync(fx, g.X, "SUP", "sid", g.X.O.Org.SiteId);
        await AckOkAsync(g.Tec.Client, g.Wo);
        await PermitAsync(g.Tec.Client, g.Wo, g.PermitTemplate);

        var res = await StartAsync(g.Tec.Client, g.Wo);
        Assert.True(res.StatusCode is HttpStatusCode.Conflict or (HttpStatusCode)422, $"warn step without a reason: expected 409/422, got {(int)res.StatusCode}");
        Assert.Contains(Walk, await TextAsync(res), StringComparison.Ordinal);

        await WoQa.OkAsync(await StartAsync(g.Tec.Client, g.Wo, gateReason: "Area walked yesterday by the shift lead"), "start with a reason");
        Assert.True(await OrderNoticesAsync(fx, g.X.Org, NoticeGateOverride, g.Wo) >= 1, "the supervisor is notified");
    }

    // ============================================================================ AC3 cannot be bypassed

    [Fact] // WOM-27-AC3: the server applies the gate on every caller: without work_orders.execute 403, organization B 404, no session 401; the order is not started
    public async Task WOM27_AC3_GivenNoExecuteOrgBOrAnonymous_WhenStartingBlockedOrder_ThenRefused()
    {
        var g = await GateOrderAsync("r4b-gate-bypass");
        var b = await WoQa.SetupAsync(fx, "r4b-gate-bypass-b");
        var viewer = await R3bQa.RoleUserAsync(fx, g.X, "viewer", "work_orders.view");

        await WoQa.RefusedAsync(await StartAsync(viewer.Client, g.Wo, rvFrom: g.X.Admin), HttpStatusCode.Forbidden, null, "start without execute");
        await WoQa.RefusedAsync(await StartAsync(b.Admin, g.Wo, rvFrom: g.X.Admin), HttpStatusCode.NotFound, null, "start from organization B");
        await WoQa.RefusedAsync(await StartAsync(new ApiClient(fx.Api), g.Wo, rvFrom: g.X.Admin), HttpStatusCode.Unauthorized, null, "start without a session");
        // the administrator (SUP-like starter, R3b B11) is gated like everyone else: no acknowledgement, no permit
        await WoQa.RefusedAsync(await StartAsync(g.X.Admin, g.Wo, gateReason: "Admin override"), HttpStatusCode.Conflict, "wo_gate_blocked", "administrator start");
        await AssertNotStartedAsync(g);
    }

    // ============================================================================ AC4 never blocks complete

    [Fact] // WOM-27-AC4 / domain rule 5: finished work with a skipped step and a permit that expired mid-job completes; the skipped step stays recorded
    public async Task WOM27_AC4_GivenSkippedStepAndExpiredPermit_WhenCompleting_ThenNotBlocked()
    {
        var g = await GateOrderAsync("r4b-gate-complete", steps: [R4aQa.Step("check", "Gas test", required: false), R4aQa.Step("check", "Seal seated")]);
        await AckOkAsync(g.Tec.Client, g.Wo);
        var permit = await PermitAsync(g.Tec.Client, g.Wo, g.PermitTemplate);
        await WoQa.OkAsync(await StartAsync(g.Tec.Client, g.Wo), "start");
        await R4aQa.RecordOkAsync(g.Tec.Client, g.Wo, await R4aQa.StepIdAsync(g.Tec.Client, g.Wo, "Gas test"), "skipped", skipReason: "Detector out for calibration");
        await R4aQa.RecordOkAsync(g.Tec.Client, g.Wo, await R4aQa.StepIdAsync(g.Tec.Client, g.Wo, "Seal seated"), "passed");
        await ExpirePermitInDbAsync(fx, g.X.Org, permit);

        await WoQa.OkAsync(await R4aQa.CompleteAsync(g.Tec.Client, g.Wo), "complete with an expired permit and a skipped step");

        Assert.Equal("completed", await fx.DbStatusAsync(g.X.Org, g.Wo));
        Assert.StartsWith("skipped|", await R4aQa.StepRowAsync(fx, g.X.Org, await R4aQa.StepIdAsync(g.X.Admin, g.Wo, "Gas test")), StringComparison.Ordinal);
    }

    // ============================================================================ PermitExpiryJobs (spec 8)

    [Fact] // spec 8: a permit expiring while the order is In progress does not stop the work; PermitExpiryJobs marks it expired and notifies the supervisor once (a second run adds nothing)
    public async Task WOM27_GivenPermitExpiresWhileInProgress_WhenJobRunsTwice_ThenExpiredNotifiedOnceWorkContinues()
    {
        var g = await GateOrderAsync("r4b-gate-job");
        await R3bQa.UserAsync(fx, g.X, "SUP", "sue", g.X.O.Org.SiteId);
        await AckOkAsync(g.Tec.Client, g.Wo);
        var permit = await PermitAsync(g.Tec.Client, g.Wo, g.PermitTemplate, expiresAt: DateTimeOffset.UtcNow.AddHours(2));
        await WoQa.OkAsync(await StartAsync(g.Tec.Client, g.Wo), "start");
        // Run 9 Gate 4 K765 (disclosed): the sweep judges expiry by the DATABASE clock (H4, K749) and the client expiry is ignored (H1), so the
        // permit is aged past its expiry in the database by set-up SQL (was: the job's host clock run three and four hours later)
        await ExpirePermitInDbAsync(fx, g.X.Org, permit);

        await R3bQa.RunJobAsync(PermitJob, g.X.Org, TimeSpan.FromHours(3));
        await R3bQa.RunJobAsync(PermitJob, g.X.Org, TimeSpan.FromHours(4));

        Assert.Equal("expired", await PermitStatusAsync(fx, g.X.Org, permit));
        Assert.True(await OrderNoticesAsync(fx, g.X.Org, NoticePermitExpired, g.Wo) >= 1, "the supervisor is notified (work_order_permit_expired)");
        Assert.Equal(1L, await DistinctPermitNoticesAsync(g)); // once per recipient, though the job ran twice
        Assert.Equal(1L, await AuditAsync(fx, g.X.Org, PermitExpired, g.Wo));
        Assert.Equal("in_progress", await fx.DbStatusAsync(g.X.Org, g.Wo));
    }

    /// <summary>Recipients of work_order_permit_expired about the order or its permits, each counted once per recipient (the supervisor gets one).</summary>
    private Task<long> DistinctPermitNoticesAsync(Gate g) =>
        fx.CountAsync(g.X.Org, """
            SELECT coalesce(max(c), 0) FROM (
                SELECT count(*) AS c FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
                WHERE t.code = @t AND (n.subject_record_id = @w OR n.subject_record_id IN (SELECT id FROM app.work_order_permit WHERE work_order_id = @w))
                GROUP BY n.recipient_user_id) per_recipient
            """, ("t", NoticePermitExpired), ("w", g.Wo));

    // ============================================================================ permits API (spec 8 "Permits"; F67)

    [Fact] // spec 8 / F67: the assignee enters a permit (audited workorders.permit.added); a missing number when the template requires one, an expiry before issue and an unknown template are 422; organization B 404; nothing added by the refusals
    public async Task WOM27_GivenPermitInput_WhenAdding_ThenValidatedAndAudited()
    {
        var g = await GateOrderAsync("r4b-permit-add");
        var b = await WoQa.SetupAsync(fx, "r4b-permit-add-b");
        var now = DateTimeOffset.UtcNow;

        await WoQa.RefusedAsync(await AddPermitAsync(g.Tec.Client, g.Wo, PermitBody(g.PermitTemplate, number: null)), (HttpStatusCode)422, null, "no number (template requires one)");
        await WoQa.RefusedAsync(await AddPermitAsync(g.Tec.Client, g.Wo, PermitBody(g.PermitTemplate, number: "   ")), (HttpStatusCode)422, null, "blank number");
        // Run 9 Gate 4 K765 (disclosed): "expiry before issue" is no longer a 422 here: H1 ignores the client times (issued at the database clock,
        // expiry = issue + the template's validity hours); the bad client expiry is checked as never stored at the end of this test
        await WoQa.RefusedAsync(await AddPermitAsync(g.Tec.Client, g.Wo, PermitBody(Guid.CreateVersion7())), (HttpStatusCode)422, null, "unknown permit template");
        await WoQa.RefusedAsync(await AddPermitAsync(b.Admin, g.Wo, PermitBody(g.PermitTemplate)), HttpStatusCode.NotFound, null, "organization B adds a permit");
        await WoQa.RefusedAsync(await AddPermitAsync(new ApiClient(fx.Api), g.Wo, PermitBody(g.PermitTemplate)), HttpStatusCode.Unauthorized, null, "no session");
        Assert.Empty(Permits(await WoQa.ViewAsync(g.X.Admin, g.Wo)));

        var id = await PermitAsync(g.Tec.Client, g.Wo, g.PermitTemplate, "HW-0098");
        var permit = Permits(await WoQa.ViewAsync(g.Tec.Client, g.Wo)).Single();
        Assert.Equal(id, WoQa.Id(permit));
        Assert.Equal("HW-0098", (string?)permit["permitNumber"]);
        Assert.Equal("current", (string?)permit["status"]);
        Assert.Equal(1L, await AuditAsync(fx, g.X.Org, PermitAdded, g.Wo));

        // Run 9 Gate 4 K765 (disclosed, replaces the "expiry before issue" 422): a client expiry an hour before the issue is not stored
        var bad = await R3.CreatedJsonAsync(await AddPermitAsync(g.Tec.Client, g.Wo, PermitBody(g.PermitTemplate, "HW-0099", issuedAt: now, expiresAt: now.AddHours(-1))));
        var issuedAt = DateTimeOffset.Parse((string)bad["issuedAt"]!, System.Globalization.CultureInfo.InvariantCulture);
        var expiresAt = DateTimeOffset.Parse((string)bad["expiresAt"]!, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(expiresAt > issuedAt, $"the stored expiry {expiresAt:O} is later than the issue {issuedAt:O}");
        Assert.NotEqual(now.AddHours(-1), expiresAt);
    }

    [Fact] // spec 8: a permit cancelled with a reason (audited workorders.permit.cancelled) is no longer current, so the hard stop applies again; a cancel without a reason is 422
    public async Task WOM27_GivenCancelledPermit_WhenStarting_ThenBlockedAgain()
    {
        var g = await GateOrderAsync("r4b-permit-cancel");
        await AckOkAsync(g.Tec.Client, g.Wo);
        var id = await PermitAsync(g.Tec.Client, g.Wo, g.PermitTemplate);

        await WoQa.RefusedAsync(await CancelPermitAsync(g.Tec.Client, g.Wo, id, reason: null), (HttpStatusCode)422, null, "cancel without a reason");
        await WoQa.OkAsync(await CancelPermitAsync(g.Tec.Client, g.Wo, id), "cancel with a reason");

        Assert.Equal("cancelled", await PermitStatusAsync(fx, g.X.Org, id));
        Assert.Equal(1L, await AuditAsync(fx, g.X.Org, PermitCancelled, g.Wo));
        var body = await WoQa.RefusedAsync(await StartAsync(g.Tec.Client, g.Wo), HttpStatusCode.Conflict, "wo_gate_blocked", "start with only a cancelled permit");
        Assert.Contains(g.PermitName, body!.ToJsonString(), StringComparison.Ordinal);
    }
}
