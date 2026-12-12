using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1-FIX (QA, red first): one test per clock-engine review fix item (CR2, CR3, CR4, CR8, CR9, CR10, and the event-starter half of S1)
/// from the orchestrator's independent reviews, on the mutable-clock host (R9Clk K1). Work-order events are planted as chained audit rows
/// (ClockEventStarterTests.EventAsync); calculation runs go through POST /calculations/runs (R9Calc). Synthetic data. QA readings (stated):
/// Q1. CR4: "the due still includes the pause" = the recomputed due is the new rule's due plus the days (or hours) the clock was paused.
/// Q2. CR10 (shortens at approval): version 2 is capped at 33 days so a 10-day pause on version 1 (cap 45) puts the current due past version
///     2's due: the approval is either refused 422 acceptShortening or, if approved without it, never leaves the clock with an earlier due.
/// Q3. CR2: the review-task insert conflict (another worker's open task between the check and the insert) is forced deterministically by a
///     temporary unique index on app.review_task for this organization alone (superuser set-up, dropped in finally), with one task already open.
/// Q4. S1 (starter): an emitted calculation event whose audit row is at South naming a Main Plant work order starts no clock on that order.
/// </summary>
public sealed class R1FixClockTests(TestDatabase fx)
{
    private const string WoCompleted = "workorders.workorder.completed";
    private const string Emitted = "calculations.event.emitted";

    private static DateTimeOffset At => Utc(2027, 4, 10);

    private static Task<HttpResponseMessage> DecideApproveAsync(ApiClient c, Guid change, bool? acceptShortening = null, string? note = "Checked against the pack bulletin") =>
        ApproveChangeAsync(c, change, note, acceptShortening);

    private static async Task<Guid> OnlyClockAsync(ApiClient c, Guid wo) => R1b.Id(Assert.Single(R1b.Deadlines(await R1b.ClocksAsync(c, wo))));

    private static Task<JsonObject[]> ClocksOfRunAsync(ApiClient c, Guid run) => InstancesAsync(c, $"?sourceRunId={run}");

    private static Task<JsonObject> LeakRunAsync(R9Calc.Ctx x, string added = "6.000", DateTimeOffset? occurred = null) =>
        R9Calc.RunOkAsync(x.AdminA, R9Calc.RunBody(R9Calc.Ratio, R9Calc.LeakInputs(added: added), occurred ?? Utc(2027, 3, 15), x.South, R9Calc.LeakCode), $"leak run {added}");

    /// <summary>A review template (V1 body of ReviewTaskTests) on a 3-day clock template, assigned to the Supervisor role.</summary>
    private async Task<Guid> ReviewTemplateAsync(R9Calc.Ctx x, string createOnEvent, string[] kinds)
    {
        var clockCode = Code();
        await TemplateAsync(x.AdminA, Version(3), code: clockCode);
        var role = await fx.RoleIdAsync(x.Org, BaselineRoles.Supervisor);
        var body = new Dictionary<string, object?>
        {
            ["code"] = Code(), ["name"] = "Leak review " + Hex(4), ["assigneeRoleId"] = role, ["clockTemplateCode"] = clockCode, ["subjectKinds"] = kinds,
            ["batchAllowed"] = false, ["signatureRequired"] = false, ["justificationMinLength"] = 10, ["createOnEventCode"] = createOnEvent,
        };
        return R9Calc.Id(await R9Calc.OkAsync(await x.AdminA.PostAsync(ReviewTemplates, body), "create review template"));
    }

    // ============================================================================ CR4 (High, RS): a recomputed due keeps the pause

    [Fact] // R1FIX CR4 (a): a 30-day clock started by work_order_completed (earliest_wins) on 03-01, paused 03-11 to 03-16 (due 04-05); an earlier event (02-27) recorded late corrects the start: the due is 03-29 plus the 5 paused days = 2027-04-03
    public async Task R1FIX_CR4_GivenPausedClock_WhenEarliestWinsCorrection_ThenDueKeepsThePauseDays()
    {
        var x = await CtxAsync(fx, "cr4-ew", Utc(2027, 1, 1, 16));
        await TemplateAsync(x.AdminA, Version(30, pauseAllowed: true), startEventCode: "work_order_completed", repeatEventPolicy: "earliest_wins");
        var wo = await OrderAsync(fx, x);
        Now = Utc(2027, 3, 1, 16, 5);
        await ClockEventStarterTests.EventAsync(x.Org, x.AdminAId, WoCompleted, "work_order", wo, new { occurred_at = Utc(2027, 3, 1, 16), status = "completed" }, x.South);
        await StarterAsync(x.Org, Utc(2027, 3, 1, 16, 10));
        var clock = await OnlyClockAsync(x.AdminA, wo);
        Now = Utc(2027, 3, 11, 16);
        await R9Calc.OkAsync(await PauseAsync(x.AdminA, wo, clock, "Appliance mothballed"), "pause");
        Now = Utc(2027, 3, 16, 16);
        await R9Calc.OkAsync(await ResumeAsync(x.AdminA, wo, clock), "resume");
        Assert.Equal(D(2027, 4, 5), LocalDate((await DeadlineAsync(x.AdminA, wo, clock))["dueLocalDate"])); // control: 03-31 + 5

        Now = Utc(2027, 3, 20, 16);
        await ClockEventStarterTests.EventAsync(x.Org, x.AdminAId, WoCompleted, "work_order", wo, new { occurred_at = Utc(2027, 2, 27, 16), status = "completed" }, x.South);
        await StarterAsync(x.Org, Utc(2027, 3, 20, 16, 5));

        var view = await DeadlineAsync(x.AdminA, wo, clock);
        Assert.Equal(D(2027, 2, 27), LocalDate(view["startLocalDate"])); // control: the earliest event won
        Assert.True(LocalDate(view["dueLocalDate"]) == D(2027, 4, 3), $"the corrected due keeps the 5 paused days (03-29 + 5): {view["dueLocalDate"]}");
    }

    [Fact] // R1FIX CR4 (b): v1 30 days, v2 45 days (from 03-15); started 03-12 (due 04-11), paused 03-13 to 03-18 (due 04-16); an approved move to v2: due 04-26 plus the 5 paused days = 2027-05-01
    public async Task R1FIX_CR4_GivenPausedClock_WhenVersionChangeApproved_ThenDueKeepsThePauseDays()
    {
        var x = await CtxAsync(fx, "cr4-vc", Utc(2027, 1, 1, 16));
        var t = R1b.Id(await TemplateAsync(x.AdminA, Version(30, pauseAllowed: true)));
        Now = Utc(2027, 3, 10, 16);
        await R9Calc.OkAsync(await PublishAsync(x.AdminA, t, Version(45, effectiveFrom: D(2027, 3, 15), pauseAllowed: true)), "publish version 2");
        var v2 = await VersionIdAsync(x.AdminA, t, 2);
        var wo = await OrderAsync(fx, x);
        Now = Utc(2027, 3, 12, 16, 5);
        var clock = R1b.Id(await StartOkAsync(x.AdminA, wo, t, Utc(2027, 3, 12, 16)));
        Now = Utc(2027, 3, 13, 16);
        await R9Calc.OkAsync(await PauseAsync(x.AdminA, wo, clock, "Appliance mothballed"), "pause");
        Now = Utc(2027, 3, 18, 16);
        await R9Calc.OkAsync(await ResumeAsync(x.AdminA, wo, clock), "resume");
        Assert.Equal(D(2027, 4, 16), LocalDate((await DeadlineAsync(x.AdminA, wo, clock))["dueLocalDate"]));

        Now = Utc(2027, 3, 20, 16);
        var change = R9Calc.Id(await R9Calc.OkAsync(await ProposeAsync(x.AdminA, clock, v2), "propose v2"));
        await R9Calc.OkAsync(await DecideApproveAsync(x.AdminB, change), "another administrator approves");

        var view = await DeadlineAsync(x.AdminA, wo, clock);
        Assert.Equal(2, (int)view["version"]!);
        Assert.True(LocalDate(view["dueLocalDate"]) == D(2027, 5, 1), $"the migrated due keeps the 5 paused days (04-26 + 5): {view["dueLocalDate"]}");
    }

    [Fact] // R1FIX CR4 (hour variant): a 10-hour clock from 06-01 14:00Z paused 8 hours (due 06-02 08:00Z); a person corrects the start to 13:00Z: due 23:00Z plus 8 hours = 2027-06-02 07:00Z
    public async Task R1FIX_CR4_GivenPausedHourClock_WhenStartCorrected_ThenDueKeepsThePausedHours()
    {
        var x = await CtxAsync(fx, "cr4-hr", Utc(2027, 6, 1, 14, 1));
        var t = R1b.Id(await TemplateAsync(x.AdminA, Version(10, unit: "hours", pauseAllowed: true)));
        var wo = await OrderAsync(fx, x);
        var clock = R1b.Id(await StartOkAsync(x.AdminA, wo, t, Utc(2027, 6, 1, 14)));
        Now = Utc(2027, 6, 1, 18);
        await R9Calc.OkAsync(await PauseAsync(x.AdminA, wo, clock, "Crew stood down for weather"), "pause");
        Now = Utc(2027, 6, 2, 2);
        await R9Calc.OkAsync(await ResumeAsync(x.AdminA, wo, clock), "resume");
        Assert.Equal(Utc(2027, 6, 2, 8), Instant((await InstanceAsync(x.AdminA, clock))["dueAt"]));

        Now = Utc(2027, 6, 2, 3);
        await R9Calc.OkAsync(await R1b.CorrectAsync(x.AdminA, wo, clock, Utc(2027, 6, 1, 13), "Crew log shows an earlier start"), "correct the start");

        var due = Instant((await InstanceAsync(x.AdminA, clock))["dueAt"]);
        Assert.True(due == Utc(2027, 6, 2, 7), $"the corrected hour due keeps the 8 paused hours: {due:o}");
    }

    // ============================================================================ CR10: the approval repeats the guards

    private sealed record Change(R9Calc.Ctx X, Guid Wo, Guid Clock, Guid ChangeId);

    /// <summary>v1 and v2 (from 03-15) of one template; a clock started 03-12 under v1; the move to v2 proposed on 03-20 by administrator A.</summary>
    private static async Task<Change> ProposedAsync(TestDatabase fx, string key, Dictionary<string, object?> v1, Dictionary<string, object?> v2)
    {
        var x = await CtxAsync(fx, key, Utc(2027, 1, 1, 16));
        var t = R1b.Id(await TemplateAsync(x.AdminA, v1));
        Now = Utc(2027, 3, 10, 16);
        await R9Calc.OkAsync(await PublishAsync(x.AdminA, t, v2), "publish version 2");
        var target = await VersionIdAsync(x.AdminA, t, 2);
        var wo = await OrderAsync(fx, x);
        Now = Utc(2027, 3, 12, 16, 5);
        var clock = R1b.Id(await StartOkAsync(x.AdminA, wo, t, Utc(2027, 3, 12, 16)));
        Now = Utc(2027, 3, 20, 16);
        var p = await R9Calc.OkAsync(await ProposeAsync(x.AdminA, clock, target), "propose v2");
        return new Change(x, wo, clock, R9Calc.Id(p));
    }

    [Fact] // R1FIX CR10 (extension guard): an extension requested after the proposal: the approval is refused 409 (an approved or pending extension keeps the version); the clock stays on v1 and the change stays proposed
    public async Task R1FIX_CR10_GivenExtensionRequestedAfterProposal_WhenApproved_Then409AndVersionKept()
    {
        var c = await ProposedAsync(fx, "cr10-ext", Version(30, extensionMaxCount: 1, extensionCapDays: 60),
            Version(45, effectiveFrom: D(2027, 3, 15), extensionMaxCount: 1, extensionCapDays: 60));
        await R9Calc.OkAsync(await R1b.ExtendAsync(c.X.AdminA, c.Wo, c.Clock, D(2027, 4, 20), "Parts on back order; verified with the vendor"), "request an extension after the proposal");

        var res = await DecideApproveAsync(c.X.AdminB, c.ChangeId);
        Assert.True(res.StatusCode == HttpStatusCode.Conflict, $"the approval re-checks the extension guard: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        var view = await DeadlineAsync(c.X.AdminA, c.Wo, c.Clock);
        Assert.Equal(1, (int)view["version"]!);
        Assert.Equal(D(2027, 4, 11), LocalDate(view["dueLocalDate"]));
        Assert.Equal(["proposed"], await fx.AsAppAsync(c.X.Org, conn => Sql.RowsAsync(conn, "SELECT state FROM app.work_order_clock_version_change WHERE id = @i", ("i", c.ChangeId))));
    }

    [Fact] // R1FIX CR10 (shortens at approval): proposed v1 (cap 45) -> v2 (32 days, cap 33) does not shorten (04-11 -> 04-13); a 10-day pause then moves the due to 04-21: the approval needs accept_shortening (422) or never leaves an earlier due; with accept_shortening and a note it is approved (control)
    public async Task R1FIX_CR10_GivenDueMovedAfterProposal_WhenApprovedWithoutAcceptShortening_ThenRefusedOrNotShortened()
    {
        var c = await ProposedAsync(fx, "cr10-short", Version(30, kind: "capped", capDays: 45, pauseAllowed: true),
            Version(32, kind: "capped", capDays: 33, effectiveFrom: D(2027, 3, 15), pauseAllowed: true));
        var listed = (await R9Calc.ListAsync(c.X.AdminB, $"{VersionChanges}?state=proposed")).Single(v => R9Calc.G(v, "id") == c.ChangeId);
        Assert.Equal(false, (bool?)listed["shortens"]); // at proposal: 04-11 -> 04-13
        Now = Utc(2027, 3, 21, 16);
        await R9Calc.OkAsync(await PauseAsync(c.X.AdminA, c.Wo, c.Clock, "Appliance mothballed"), "pause");
        Now = Utc(2027, 3, 31, 16);
        await R9Calc.OkAsync(await ResumeAsync(c.X.AdminA, c.Wo, c.Clock), "resume");
        var current = LocalDate((await DeadlineAsync(c.X.AdminA, c.Wo, c.Clock))["dueLocalDate"]);
        Assert.Equal(D(2027, 4, 21), current);

        var res = await DecideApproveAsync(c.X.AdminB, c.ChangeId);
        if (res.IsSuccessStatusCode)
        {
            var after = LocalDate((await DeadlineAsync(c.X.AdminA, c.Wo, c.Clock))["dueLocalDate"]);
            Assert.True(after >= current, $"approved without accept_shortening, so the due must not move earlier than the current {current:yyyy-MM-dd}: now {after:yyyy-MM-dd}");
            return;
        }

        await R9Calc.RefusedAsync(res, 422, null, "accept_shortening", "approval of a change that now shortens the due");
        Assert.Equal(1, (int)(await DeadlineAsync(c.X.AdminA, c.Wo, c.Clock))["version"]!);
        await R9Calc.OkAsync(await DecideApproveAsync(c.X.AdminB, c.ChangeId, acceptShortening: true, note: "Counsel confirmed the shorter window applies"), "confirmed shortening (control)");
        Assert.Equal(2, (int)(await DeadlineAsync(c.X.AdminA, c.Wo, c.Clock))["version"]!);
    }

    // ============================================================================ CR8: paused total days are the real shift

    [Fact] // R1FIX CR8: a calc_run subject clock (capped 30 days, cap 32; start 03-15, due 04-14, cap 04-16) paused 04-10 to 04-20: the due moves to the cap (2 days), so paused_total_days is 2, not the 10-day span
    public async Task R1FIX_CR8_GivenCappedSubjectClock_WhenPauseLimitedByCap_ThenPausedTotalDaysIsTheShift()
    {
        var x = await CtxAsync(fx, "cr8-cap", Utc(2027, 1, 1));
        await TemplateAsync(x.AdminA, Version(30, kind: "capped", capDays: 32, pauseAllowed: true), startEventCode: "calc.limit_exceeded", repeatEventPolicy: "earliest_wins");
        Now = At;
        await R9Calc.LeakSetAsync(x);
        var run = R9Calc.Id(await LeakRunAsync(x));
        await StarterAsync(x.Org, At.AddMinutes(5));
        var clock = R9Calc.Id(Assert.Single(await ClocksOfRunAsync(x.AdminA, run)));
        Assert.Equal(D(2027, 4, 14), LocalDate((await InstanceAsync(x.AdminA, clock))["dueLocalDate"]));

        Now = Utc(2027, 4, 10, 16);
        await R9Calc.OkAsync(await SubjectPauseAsync(x.AdminA, clock, "Unit isolated for repair"), "pause the subject clock");
        Now = Utc(2027, 4, 20, 16);
        await R9Calc.OkAsync(await SubjectPauseAsync(x.AdminA, clock, "Unit back in service", "resume"), "resume the subject clock");

        var view = await InstanceAsync(x.AdminA, clock);
        Assert.Equal(D(2027, 4, 16), LocalDate(view["dueLocalDate"])); // control: the cap won
        Assert.Equal(2, (int)R1b.Items(view, "pauses").Single()["daysShifted"]!);
        Assert.True((int)view["pausedTotalDays"]! == 2, $"paused_total_days adds the real shift (2), not the paused span (10): {view["pausedTotalDays"]}");
    }

    // ============================================================================ CR9: an hour warning per due instant

    [Fact] // R1FIX CR9: a 10-hour clock due 06-01 22:00Z (warn 2 h) warned at 20:30Z; an approved extension to 06-02 01:00Z (still 06-01 local): the hour job at 23:30Z warns again for the new due
    public async Task R1FIX_CR9_GivenWarnedHourClockExtendedSameLocalDay_WhenHourJobRuns_ThenSecondWarning()
    {
        var x = await CtxAsync(fx, "cr9-warn", Utc(2027, 6, 1, 12, 1));
        var t = R1b.Id(await TemplateAsync(x.AdminA, Version(10, unit: "hours", warnLeadHours: [2], extensionMaxCount: 2, extensionCapDays: 1)));
        var wo = await OrderAsync(fx, x);
        var clock = R1b.Id(await StartOkAsync(x.AdminA, wo, t, Utc(2027, 6, 1, 12)));
        Task<long> WarningsAsync() => fx.CountAsync(x.Org, "SELECT count(*) FROM app.reminder_log WHERE item_id = @c AND item_type = 'clock_hours_warning'", ("c", clock));

        await HourJobAsync(x.Org, Utc(2027, 6, 1, 20, 30));
        var first = await WarningsAsync();
        Assert.True(first > 0, "control: the 2-hour warning before the first due");

        Now = Utc(2027, 6, 1, 20, 40);
        var ext = await R9Calc.OkAsync(await ExtendAtAsync(x.AdminA, wo, clock, Utc(2027, 6, 2, 1), "Fire watch crew delayed by the permit office"), "request the extension");
        var extId = R1b.Id(R1b.Items(ext, "extensions").Single(e => (string?)e["status"] == "requested"));
        await R9Calc.OkAsync(await R1b.DecideAsync(x.AdminB, wo, clock, extId, approve: true), "another administrator approves");
        var view = await InstanceAsync(x.AdminA, clock);
        Assert.Equal(Utc(2027, 6, 2, 1), Instant(view["dueAt"]));
        Assert.Equal(D(2027, 6, 1), LocalDate(view["dueLocalDate"])); // the same local due date (20:00 CDT)

        await HourJobAsync(x.Org, Utc(2027, 6, 1, 23, 30));
        Assert.True(await WarningsAsync() > first, "the new due instant gets its own warning, although the local due date did not change");
    }

    // ============================================================================ CR3: calculation_event review templates

    [Fact] // R1FIX CR3: a review template with create_on_event_code calculation_event (calc_run subjects): a run crossing its limit creates one review task for the run
    public async Task R1FIX_CR3_GivenReviewTemplateOnCalculationEvent_WhenRunCrossesLimit_ThenOneTask()
    {
        var x = await CtxAsync(fx, "cr3-rev", Utc(2027, 1, 1));
        await ReviewTemplateAsync(x, "calculation_event", ["calc_run"]);
        Now = At;
        await R9Calc.LeakSetAsync(x);
        var run = R9Calc.Id(await LeakRunAsync(x));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, x.Org, Emitted, run));

        await StarterAsync(x.Org, At.AddMinutes(5));

        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.review_task WHERE subject_kind = 'calc_run' AND subject_id = @r", ("r", run)));
    }

    // ============================================================================ CR2: one sub-handler's conflict does not lose the clock

    [Fact] // R1FIX CR2: the review-task insert of an emitted event hits 23505 (forced); the same event still starts its listening clock (the other effect of the row is kept)
    public async Task R1FIX_CR2_GivenReviewTaskConflict_WhenStarterReadsEvent_ThenClockStillStarted()
    {
        var x = await CtxAsync(fx, "cr2-23505", Utc(2027, 1, 1));
        await TemplateAsync(x.AdminA, Version(30), startEventCode: "calc.limit_exceeded", repeatEventPolicy: "earliest_wins");
        var review = await ReviewTemplateAsync(x, "calc.limit_exceeded", ["calc_run", "location"]);
        Now = At;
        await R9Calc.LeakSetAsync(x);
        var bay = await fx.LocationAsync(x.Org, x.South, "Review bay " + Hex(4));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, ReviewTasks, new Dictionary<string, object?>
        {
            ["templateId"] = review, ["siteId"] = x.South, ["subjectKind"] = "location", ["subjectId"] = bay, ["batchRef"] = null, ["batchItems"] = null,
        }), "the one open task of this organization");

        var index = "qa_r1fix_cr2_" + Hex(8);
        await fx.SuperExecAsync($"CREATE UNIQUE INDEX {index} ON app.review_task (org_id) WHERE org_id = '{x.Org}'::uuid");
        Guid run;
        try
        {
            run = R9Calc.Id(await LeakRunAsync(x));
            await StarterAsync(x.Org, At.AddMinutes(5));
        }
        finally
        {
            await fx.SuperExecAsync($"DROP INDEX IF EXISTS app.{index}");
        }

        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.review_task WHERE subject_id = @r", ("r", run))); // the forced conflict
        var clocks = await ClocksOfRunAsync(x.AdminA, run);
        Assert.True(clocks.Length == 1, $"the emitted event still starts its clock although the review-task insert conflicted: {clocks.Length} clock(s)");
    }

    // ============================================================================ S1 (starter half): the event's site is the subject's site

    [Fact] // R1FIX S1 (starter): an emitted event audited at South that names a Main Plant work order starts no clock on that order; control: the same event naming a South order starts one
    public async Task R1FIX_S1_GivenEventSiteDiffersFromSubjectSite_WhenStarterReads_ThenNoClock()
    {
        var x = await CtxAsync(fx, "s1-starter", Utc(2027, 1, 1));
        await TemplateAsync(x.AdminA, Version(30), startEventCode: "calc.limit_exceeded", repeatEventPolicy: "earliest_wins");
        var mainOrder = await OrderAsync(fx, x, x.Main, "Main plant chiller leak check");
        var southOrder = await OrderAsync(fx, x, x.South, "South chiller leak check");
        Now = At;
        await R9Calc.LeakSetAsync(x);
        var rootA = R9Calc.Id(await LeakRunAsync(x, added: "4.000")); // real runs (below the limit, no own event) that the planted events name
        var rootB = R9Calc.Id(await LeakRunAsync(x, added: "4.000"));
        object Payload(Guid root, Guid order) => new
        {
            event_name = "limit_exceeded", event_code = "calc.limit_exceeded", run_id = root, root_run_id = root, calculation = R9Calc.Ratio, version = 1,
            result = "25.00", limit = "20.00", occurred_at = Utc(2027, 3, 15), chain_depth = 0, subject_kind = "work_order", subject_id = order,
        };
        await ClockEventStarterTests.EventAsync(x.Org, x.AdminAId, Emitted, "calc_run", rootA, Payload(rootA, mainOrder), x.South);
        await ClockEventStarterTests.EventAsync(x.Org, x.AdminAId, Emitted, "calc_run", rootB, Payload(rootB, southOrder), x.South);

        await StarterAsync(x.Org, At.AddMinutes(5));

        Assert.Single(R1b.Deadlines(await R1b.ClocksAsync(x.AdminA, southOrder))); // control
        Assert.True(R1b.Deadlines(await R1b.ClocksAsync(x.AdminA, mainOrder)).Length == 0, "an event audited at South starts no clock on a Main Plant order");
    }
}
