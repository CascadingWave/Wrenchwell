using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R3Pm;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R3 closing gaps (QA, brief qa_r3c): CO-4 AC2 (a claim left 'claimed' after the send, re-claimed only once it is older than
/// heartbeat_stale_minutes; Developer decision K45), PMS-16 AC4 (safety steps of a PM order never ask for a finding; only completion does),
/// PLN-14 AC4 (a cancelled PM order's cycle is listed with outcome cancelled and its row is kept). Assumptions G1-G6 in R3Support; also:
/// Q1. "Sent then died before record" is set up as the database superuser with triggers off (G3; tg_a_reminder_log_state makes sent final):
///     the sent row is put back to claimed, sent_at and notification_id cleared, claimed_at = the claim instant. Set-up only.
/// Q2. "A fresh claim by another worker" is set up the same way from a failed row (the throwing notifier), so no notification exists yet:
///     state claimed, failure_code cleared, claimed_at = the second run's now.
/// Q3. heartbeat_stale_minutes is read through RuleLookup (rule set scheduling.pm), never a literal; the runs stay on the same site-local day.
/// Q4. A PM order whose job plan has a safety item needs the safety acknowledgement before start (R4b D7/D9); the acknowledgement, start and
///     every step record are ordinary 2xx calls without a finding.
/// Not built here (stated): PLN-14 AC4 imported historic PM order - the import API has asset and location kinds only (no PM or work order
/// import, PMS-18 later), so only the cancelled half is covered.
/// </summary>
public sealed class PmR3GapTests(TestDatabase fx)
{
    private static DateOnly T => TodayIn(Chicago);

    private static DateTimeOffset NextMorning => Morning(T.AddDays(1));

    /// <summary>An active non-regulated PM due in <paramref name="days"/> days assigned to <paramref name="team"/> (the PmReminderTests shape).</summary>
    private async Task<Guid> TeamPmAsync(R2Pm.Ctx c, Guid team, int days = 10) =>
        R1b.Id(await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(days)), lead: 14, team: team)));

    private async Task<int> StaleMinutesAsync(Guid org) =>
        await fx.RunAsync(org, async sp => await sp.GetRequiredService<RuleLookup>().IntAsync(PmRuleKeys.RuleSet, PmRuleKeys.HeartbeatStaleMinutes));

    private static JsonObject[] Mine(IEnumerable<JsonObject> rows, Guid user) => [.. rows.Where(r => S(r, "recipient_user_id") == user.ToString())];

    private static int Attempt(JsonObject row) => (int)row["attempt"]!;

    // ============================================================================ CO-4 AC2 stopped after send, before record

    [Fact] // CO-4-AC2 / K45: a digest is sent, then its row is left 'claimed' (the worker died before the record step): a run inside heartbeat_stale_minutes takes nothing; a run past it re-claims (attempt + 1) and ends sent, the recipient still has ONE notification (the notifier's dedupe) and at most one email outbox row
    public async Task CO4_AC2_GivenClaimStuckAfterSend_WhenJobRunsAfterStaleWindow_ThenRecipientHasOneNoticeAndRowSent()
    {
        var c = await CtxAsync(fx, "r4r3c-rem-stuck");
        var tech = await R2Pm.UserAsync(fx, c, "TEC", "remstuck", c.Site);
        var pm = await TeamPmAsync(c, await Rb.TeamAsync(c.Admin, "PM crew", c.Site, tech.Id));
        await SweepAsync(c.Org);
        var stale = await StaleMinutesAsync(c.Org);
        Assert.True(stale > 5 && stale + 5 < 15 * 60, $"heartbeat_stale_minutes {stale} keeps both later runs on the same site-local day after 09:00");
        var claimAt = NextMorning;

        await RemindAsync(c.Org, claimAt);
        var sent = Assert.Single(Mine(await PmReminderRowsAsync(fx, c.Org, pm), tech.Id));
        Assert.Equal("sent", S(sent, "state"));
        var rowId = Gid(sent, "id");
        var notice = Gid(Assert.Single(await NotificationsAsync(fx, c.Org, tech.Id, "pm_due_digest")), "id");
        Assert.Equal(notice.ToString(), S(sent, "notification_id"));
        var attempt = Attempt(sent);

        // set-up (Q1): the send happened, the record step did not
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.reminder_log SET state = 'claimed', sent_at = NULL, notification_id = NULL, claimed_at = @c WHERE id = @id",
            ("c", claimAt.ToUniversalTime()), ("id", rowId)));

        await RemindAsync(c.Org, claimAt.AddMinutes(stale - 5));

        var early = Assert.Single(Mine(await PmReminderRowsAsync(fx, c.Org, pm), tech.Id));
        Assert.Equal("claimed", S(early, "state"));
        Assert.Equal(attempt, Attempt(early));
        Assert.Null(early["notification_id"]);
        Assert.Equal(notice, Gid(Assert.Single(await NotificationsAsync(fx, c.Org, tech.Id, "pm_due_digest")), "id"));

        await RemindAsync(c.Org, claimAt.AddMinutes(stale + 5));

        var late = Assert.Single(Mine(await PmReminderRowsAsync(fx, c.Org, pm), tech.Id));
        Assert.Equal(rowId, Gid(late, "id"));
        Assert.Equal("sent", S(late, "state"));
        Assert.Equal(attempt + 1, Attempt(late));
        Assert.Equal(notice.ToString(), S(late, "notification_id"));
        Assert.Equal(notice, Gid(Assert.Single(await NotificationsAsync(fx, c.Org, tech.Id, "pm_due_digest")), "id"));
        var emails = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.outbox_message WHERE notification_id = @n AND channel = 'email'", ("n", notice));
        Assert.True(emails <= 1, $"at most one email outbox row for the notice, found {emails}");
    }

    [Fact] // CO-4-AC2 / K45 (sibling): a row claimed just now by another worker is not taken by a second run: it stays claimed with its attempt, and no notification is created
    public async Task CO4_AC2_GivenFreshClaimByAnotherWorker_WhenSecondRunStarts_ThenNotReclaimed()
    {
        var c = await CtxAsync(fx, "r4r3c-rem-fresh");
        var tech = await R2Pm.UserAsync(fx, c, "TEC", "remfresh", c.Site);
        var pm = await TeamPmAsync(c, await Rb.TeamAsync(c.Admin, "PM crew", c.Site, tech.Id));
        await SweepAsync(c.Org);
        var first = NextMorning;

        await RemindAsync(c.Org, first, failing: true);
        var failed = Assert.Single(Mine(await PmReminderRowsAsync(fx, c.Org, pm), tech.Id));
        Assert.Equal("failed", S(failed, "state"));
        var attempt = Attempt(failed);
        var now = first.AddMinutes(2);

        // set-up (Q2): another worker holds a fresh claim on the row
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.reminder_log SET state = 'claimed', failure_code = NULL, claimed_at = @c WHERE id = @id",
            ("c", now.ToUniversalTime()), ("id", Gid(failed, "id"))));

        await RemindAsync(c.Org, now);

        var row = Assert.Single(Mine(await PmReminderRowsAsync(fx, c.Org, pm), tech.Id));
        Assert.Equal("claimed", S(row, "state"));
        Assert.Equal(attempt, Attempt(row));
        Assert.Null(row["notification_id"]);
        Assert.Empty(await NotificationsAsync(fx, c.Org, tech.Id, "pm_due_digest"));
    }

    // ============================================================================ PMS-16 AC4 safety steps without a finding

    [Fact] // PMS-16-AC4 / 7.9: a PM order whose job plan carries a hazard and safety check steps: acknowledge, start and record every step without a finding (all 2xx); only completion asks: without pmFinding 422 pm_finding_required (still In progress), with "nothing" it completes
    public async Task PMS16_AC4_GivenPmOrderInProgressNoFinding_WhenChecklistSafetyStepsCompleted_ThenAllowedAndOnlyCompleteAsksForFinding()
    {
        var c = await CtxAsync(fx, "r4r3c-cmp-safety");
        var (plan, _) = await R4aQa.PublishedAsync(c.Admin, R4aQa.Unique("Pump safety PM"),
            [R4aQa.Step("check", "Coupling guard fitted and locked"), R4aQa.Step("check", "Energy isolated before opening the casing")],
            safety: [R4aQa.Safety("hazard", "Rotating shaft: keep guards on while running")]);
        var pm = R1b.Id(await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(5)), lead: 14, jobPlan: plan)));
        await SweepAsync(c.Org);
        var wo = Gid(Assert.Single(await OrdersAsync(fx, c.Org, pm)), "id");
        Assert.NotEmpty(R4bQa.SafetyItems(await WoQa.ViewAsync(c.Admin, wo)));

        if ((string?)(await WoQa.ViewAsync(c.Admin, wo))["status"] is "draft" or "pending_approval") await WoQa.StepAsync(c.Admin, wo, "approve");
        await R4bQa.AckOkAsync(c.Admin, wo);
        var start = await R4bQa.StartAsync(c.Admin, wo);
        Assert.True(start.IsSuccessStatusCode, $"start: expected 2xx, got {(int)start.StatusCode}: {await start.Content.ReadAsStringAsync()}");
        Assert.Equal("in_progress", await fx.DbStatusAsync(c.Org, wo));
        var steps = await R4aQa.StepsAsync(c.Admin, wo);
        Assert.True(steps.Length >= 2, $"the job plan's steps are on the PM order, found {steps.Length}");
        foreach (var step in steps.Where(s => (string?)s["result"] is "pending" or null))
        {
            var res = await R4aQa.RecordAsync(c.Admin, wo, R1b.Id(step), "passed");
            Assert.True(res.IsSuccessStatusCode, $"record '{(string?)step["label"]}' passed without a finding: expected 2xx, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        }

        Assert.Null(S(Assert.Single(await CyclesAsync(fx, c.Org, pm)), "finding_level"));

        await R1b.CodeAsync(await R6aQa.CompleteAsync(c.Admin, wo, await PmCloseoutAsync(c.Admin, wo, finding: null)), HttpStatusCode.UnprocessableEntity,
            SchedulingCodes.FindingRequired, "PM completion without a finding");
        Assert.Equal("in_progress", await fx.DbStatusAsync(c.Org, wo));

        await R6aQa.CompleteOkAsync(c.Admin, wo, await PmCloseoutAsync(c.Admin, wo, PmFindings.Nothing));

        Assert.Equal("completed", await fx.DbStatusAsync(c.Org, wo));
        Assert.Equal(PmFindings.Nothing, S(Assert.Single(await CyclesAsync(fx, c.Org, pm)), "finding_level"));
    }

    // ============================================================================ PLN-14 AC4 cancelled outcome kept

    [Fact] // PLN-14-AC4 / CY4: a non-regulated PM order cancelled through the work order cancel route: the cycle facts list it with outcome cancelled, and the pm_cycle row is still there (nothing deleted)
    public async Task PLN14_AC4_GivenCancelledPmOrder_WhenFactsRead_ThenCancelledOutcomeListedAndRowKept()
    {
        var c = await CtxAsync(fx, "r4r3c-facts-cancel");
        var pm = R1b.Id(await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(5)), lead: 14)));
        await SweepAsync(c.Org);
        var wo = Gid(Assert.Single(await OrdersAsync(fx, c.Org, pm)), "id");
        var cycle = Gid(Assert.Single(await CyclesAsync(fx, c.Org, pm)), "id");
        var reason = await fx.ListValueAsync(c.Org, WoQa.ListCancel, "duplicate");

        await WoQa.StepAsync(c.Admin, wo, "cancel", reasonId: reason);

        Assert.Equal("cancelled", await fx.DbStatusAsync(c.Org, wo));
        var fact = (await FactsOkAsync(c.Admin, pm)).Single(f => (string?)f["workOrderId"] == wo.ToString());
        Assert.Equal(PmCycleOutcomes.Cancelled, (string?)fact["outcome"]);
        Assert.Equal(cycle.ToString(), (string?)fact["id"]);
        Assert.Equal(wo.ToString(), (string?)Assert.Single(await FactsOkAsync(c.Admin, pm, outcome: PmCycleOutcomes.Cancelled))["workOrderId"]);
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.pm_cycle WHERE id = @id", ("id", cycle)));
        Assert.Equal(PmCycleOutcomes.Cancelled, S(Assert.Single(await CyclesAsync(fx, c.Org, pm)), "outcome"));
    }

    // ============================================================================ PMS-12 K46 skip before any cycle is generated

    [Fact] // PMS-12 / K46: a non-regulated monthly PM whose first due is outside its lead window (no cycle yet) skipped by a Planner with a reason: one pm_cycle row keyed on that due, outcome skipped, no order; pminstance.skipped once; next due moved past it; a sweep inside the lead window of the skipped due generates nothing for that key
    public async Task PMS12_K46_GivenNonRegulatedNextDueOutsideLeadWindow_WhenSkippedWithReason_ThenSkippedCycleRecordedAndSweepGeneratesNothingForIt()
    {
        var c = await CtxAsync(fx, "r4r3c-skip-ungenerated");
        var due = T.AddDays(30);
        var view = await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 7));
        var pm = R1b.Id(view);
        var instance = InstanceId(view);
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "skipungen", c.Site);
        await SweepAsync(c.Org);
        Assert.Equal(due, D(await InstanceRowAsync(fx, c.Org, instance), "next_due_local_date"));
        Assert.Empty(await CyclesOfInstanceAsync(fx, c.Org, instance));
        Assert.Empty(await OrdersAsync(fx, c.Org, pm));

        await R1b.OkAsync(await SkipAsync(planner.Client, instance, "Line shut for the whole month (synthetic)"), "skip of an ungenerated cycle");

        var cycle = Assert.Single(await CyclesOfInstanceAsync(fx, c.Org, instance));
        Assert.Equal(PmCycleOutcomes.Skipped, S(cycle, "outcome"));
        Assert.Equal(R1b.Day(due), S(cycle, "cycle_key"));
        Assert.Null(cycle["work_order_id"]);
        Assert.Equal("Line shut for the whole month (synthetic)", S(cycle, "skip_reason"));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceSkipped, pm));
        var next = D(await InstanceRowAsync(fx, c.Org, instance), "next_due_local_date");
        Assert.True(next > due, $"next due {next} moved past the skipped due {due}");
        Assert.Equal(due.AddMonths(1), next);
        Assert.Empty(await OrdersAsync(fx, c.Org, pm));

        await SweepAsync(c.Org, Morning(due.AddDays(-3))); // inside the 7-day lead window of the skipped due, before the next due's window

        Assert.Empty(await OrdersAsync(fx, c.Org, pm));
        var forKey = (await CyclesOfInstanceAsync(fx, c.Org, instance)).Where(x => S(x, "cycle_key") == R1b.Day(due)).ToArray();
        Assert.Equal(PmCycleOutcomes.Skipped, S(Assert.Single(forKey), "outcome"));
        Assert.Null(Assert.Single(forKey)["work_order_id"]);
        Assert.Single(await CyclesOfInstanceAsync(fx, c.Org, instance));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceSkipped, pm));
    }

    [Fact] // PMS-12 / K46 (regulated): a regulated PM with no generated cycle: a Supervisor (scheduling.suspend) asking to skip gets 409 pm_invalid_transition; no pm_cycle row is created and nothing is audited as skipped
    public async Task PMS12_K46_GivenRegulatedWithNoGeneratedCycle_WhenSkipRequested_Then409AndNothingWritten()
    {
        var c = await CtxAsync(fx, "r4r3c-skip-ungen-reg");
        var due = T.AddDays(30);
        var view = await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 7, regulated: true));
        var pm = R1b.Id(view);
        var instance = InstanceId(view);
        var sup = await R2Pm.UserAsync(fx, c, "SUP", "skipungenreg", c.Site);
        await SweepAsync(c.Org);
        Assert.Empty(await CyclesOfInstanceAsync(fx, c.Org, instance));

        await R1b.CodeAsync(await SkipAsync(sup.Client, instance, "Asset under authority-approved overhaul (synthetic)"), HttpStatusCode.Conflict,
            SchedulingCodes.InvalidTransition, "regulated skip with no generated cycle");

        Assert.Empty(await CyclesOfInstanceAsync(fx, c.Org, instance));
        Assert.Empty(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceSkipped, pm));
        Assert.Equal(due, D(await InstanceRowAsync(fx, c.Org, instance), "next_due_local_date"));
        Assert.Empty(await OrdersAsync(fx, c.Org, pm));
    }
}
