using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R6a;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R6a, the schedule command (PLN-01 AC1-AC6 API side, PLN-02 AC1-AC6; Functional Spec Planning v1 sections 4.1, 6.3 decision table
/// SC1-SC10, 7.5, 8, 10, 13 E4/E5/E7/E8/E9/E13/E14/E24; fork K102, CO-5). Assumptions P1-P10 in R6aSupport, G1-G6 (R3Support), B1-B5 (R2Support).
/// Also:
/// S1. The ORIGINAL scheduled date (SC7) is the order's first ever scheduled start; a first scheduling is never "later".
/// S2. SC1 (terminal order) is asserted as 409 wo_not_schedulable with nothing scheduled; whether a refused schedule_change row is written for
///     SC1 is not asserted (K102 names the code only; spec 6.3 lists the refused event: ambiguity reported).
/// S3. The idempotent replay of the same clientOperationId and payload answers the original response text.
/// Red until the round exists.
/// </summary>
public sealed class ScheduleCommandTests(TestDatabase fx)
{
    private static DateOnly Tue => NextWeekday(Today().AddDays(7), DayOfWeek.Tuesday);

    // ============================================================================ PLN-01 AC1 schedule an unscheduled order

    [Fact] // PLN-01-AC1 / K102 / SC: a 3 h unscheduled order scheduled to Tuesday 08:00 site-local for Ana: Scheduled, scheduled_end = start + 3 h, assigned to Ana, one schedule_change (moved, dialog, from null, to the start, zone), one scheduling.schedulechange.moved (actor kind user), the Run 3 workorders.workorder.scheduled event once, Ana notified schedule_changed once
    public async Task PLN01_AC1_GivenUnscheduledOrder_WhenScheduled_ThenScheduledAssignedLoggedAuditedAndNotified()
    {
        var c = await CtxAsync(fx, "r4r6a-cmd");
        var ana = await UserAsync(fx, c, "TEC", "ana");
        var wo = await OrderAsync(c, 3m);
        var start = At(Tue, 8);

        await ScheduleOkAsync(c.Admin, wo, start, assignee: ana.Id);

        var row = await OrderRowAsync(fx, c.Org, wo);
        Assert.Equal("scheduled", S(row, "status"));
        Assert.Equal(start, Instant(row["scheduled_start"]));
        Assert.Equal(start.AddHours(3), Instant(row["scheduled_end"]));
        Assert.Equal(1L, await R3bQa.ActiveRowsAsync(fx, c.Org, wo));
        Assert.NotEqual(Guid.Empty, await R3bQa.RowIdAsync(fx, c.Org, wo, user: ana.Id));

        var change = Assert.Single(await ChangesAsync(fx, c.Org, wo));
        Assert.Equal("moved", S(change, "outcome"));
        Assert.Equal("dialog", S(change, "move_kind"));
        Assert.Null(change["from_start"]);
        Assert.Equal(start, Instant(change["to_start"]));
        Assert.Equal(start.AddHours(3), Instant(change["to_end"]));
        Assert.Equal(Chicago, S(change, "site_tz_id"));
        Assert.Equal(ana.Id.ToString(), S(change, "to_assignee_user_id"));
        Assert.False(B(change, "later_than_original"));
        Assert.Equal("human", S(change, "actor_kind"));

        Assert.Equal(1L, await OrderAuditAsync(fx, c.Org, SchedulingEvents.ScheduleChangeMoved, wo));
        Assert.Equal(1L, await OrderAuditByKindAsync(fx, c.Org, SchedulingEvents.ScheduleChangeMoved, wo, "user"));
        Assert.Equal(1L, await fx.AuditAsync(c.Org, WoScheduled, wo));
        Assert.Equal(1L, await fx.StatusEventsAsync(c.Org, wo, "schedule"));
        Assert.Single(await NoticesAsync(fx, c.Org, ana.Id, NChanged));
    }

    [Fact] // E9 / K102: no estimate -> scheduled_end = start + default_block_hours_no_estimate (rule scheduling.board, 1 h); an explicit durationHours wins over the estimate
    public async Task K102_GivenNoEstimateOrExplicitDuration_WhenScheduled_ThenEndFromRuleBlockOrDuration()
    {
        var c = await CtxAsync(fx, "r4r6a-cmd");
        var none = await OrderAsync(c, hours: null);
        var explicitDuration = await OrderAsync(c, 3m);
        var start = At(Tue, 9);

        await ScheduleOkAsync(c.Admin, none, start);
        await ScheduleOkAsync(c.Admin, explicitDuration, start, duration: 5m);

        var block = await RuleIntAsync(fx, c.Org, "scheduling.board", "default_block_hours_no_estimate"); // K100: orchestrator default 1
        Assert.Equal(start.AddHours(block), Instant((await OrderRowAsync(fx, c.Org, none))["scheduled_end"]));
        Assert.Equal(start.AddHours(5), Instant((await OrderRowAsync(fx, c.Org, explicitDuration))["scheduled_end"]));
    }

    [Fact] // spec 2.6 / K102: the same clientOperationId and payload answers the original result; one schedule_change row, one moved audit, one scheduled event
    public async Task K102_GivenSameClientOperationId_WhenReplayed_ThenOriginalResultAndNothingWrittenTwice()
    {
        var c = await CtxAsync(fx, "r4r6a-cmd");
        var wo = await OrderAsync(c, 2m);
        var body = Body(At(Tue, 10), await RvAsync(c.Admin, wo));

        var first = await ScheduleAsync(c.Admin, wo, body);
        var firstText = await first.Content.ReadAsStringAsync();
        Assert.True(first.IsSuccessStatusCode, $"first: {(int)first.StatusCode} {firstText}");
        var second = await ScheduleAsync(c.Admin, wo, body);
        var secondText = await second.Content.ReadAsStringAsync();

        Assert.Equal(first.StatusCode, second.StatusCode);
        Assert.Equal(firstText, secondText);
        Assert.Equal(1L, await ChangeCountAsync(fx, c.Org, wo));
        Assert.Equal(1L, await OrderAuditAsync(fx, c.Org, SchedulingEvents.ScheduleChangeMoved, wo));
        Assert.Equal(1L, await fx.StatusEventsAsync(c.Org, wo, "schedule"));
    }

    // ============================================================================ PLN-02 AC1 / AC2 reasons (SC7, SC8, SC10)

    [Fact] // PLN-02-AC1 / SC8: an order scheduled on day D moved to D-2 asks no reason; schedule_change keeps both values (from D, to D-2); moved audited twice in all (first scheduling + the move)
    public async Task PLN02_AC1_GivenScheduledOrder_WhenMovedEarlier_ThenNoReasonAndBothValuesKept()
    {
        var c = await CtxAsync(fx, "r4r6a-cmd");
        var wo = await OrderAsync(c, 2m);
        var d = At(Tue.AddDays(7), 9);
        await ScheduleOkAsync(c.Admin, wo, d);

        await ScheduleOkAsync(c.Admin, wo, d.AddDays(-2));

        var changes = await ChangesAsync(fx, c.Org, wo);
        Assert.Equal(2, changes.Length);
        Assert.Equal(d, Instant(changes[1]["from_start"]));
        Assert.Equal(d.AddDays(-2), Instant(changes[1]["to_start"]));
        Assert.False(B(changes[1], "later_than_original"));
        Assert.Null(changes[1]["reason_text"]);
        Assert.Equal(2L, await OrderAuditAsync(fx, c.Org, SchedulingEvents.ScheduleChangeMoved, wo));
        Assert.Equal(d.AddDays(-2), Instant((await OrderRowAsync(fx, c.Org, wo))["scheduled_start"]));
    }

    [Fact] // PLN-02-AC2 / SC7 / S1: a later manual move with no reason is refused (422 on the reason) and nothing changes (no row, no audit, the start kept); with a reason from the list it saves (later_than_original true, reason kept, in the audit payload)
    public async Task PLN02_AC2_GivenScheduledOrder_WhenMovedLaterWithoutThenWithReason_Then422ThenSaved()
    {
        var c = await CtxAsync(fx, "r4r6a-cmd");
        var wo = await OrderAsync(c, 2m);
        var d = At(Tue.AddDays(7), 9);
        await ScheduleOkAsync(c.Admin, wo, d);
        var code = await ReasonCodeAsync(fx, c.Org);

        await ReasonErrorAsync(await ScheduleAtAsync(c.Admin, wo, d.AddDays(2)), "later move without a reason");
        Assert.Equal(1L, await ChangeCountAsync(fx, c.Org, wo));
        Assert.Equal(1L, await OrderAuditAsync(fx, c.Org, SchedulingEvents.ScheduleChangeMoved, wo));
        Assert.Equal(d, Instant((await OrderRowAsync(fx, c.Org, wo))["scheduled_start"]));

        await ScheduleOkAsync(c.Admin, wo, d.AddDays(2), reasonCode: code, reasonText: "Parts arrive Thursday (synthetic)");

        var last = (await ChangesAsync(fx, c.Org, wo))[^1];
        Assert.True(B(last, "later_than_original"));
        Assert.Equal(code, S(last, "reason_code"));
        Assert.Equal("Parts arrive Thursday (synthetic)", S(last, "reason_text"));
        Assert.Contains("Parts arrive Thursday", await OrderAuditTextAsync(fx, c.Org, SchedulingEvents.ScheduleChangeMoved, wo), StringComparison.Ordinal);
    }

    [Fact] // S1: later than the ORIGINAL date, not the current one: moved earlier to D-3 and then to D+1 still needs a reason (D+1 is after the first scheduled start D)
    public async Task SC7_GivenMovedEarlierFirst_WhenMovedPastTheOriginalDate_ThenReasonStillRequired()
    {
        var c = await CtxAsync(fx, "r4r6a-cmd");
        var wo = await OrderAsync(c, 1m);
        var d = At(Tue.AddDays(14), 9);
        await ScheduleOkAsync(c.Admin, wo, d);
        await ScheduleOkAsync(c.Admin, wo, d.AddDays(-3));

        await ReasonErrorAsync(await ScheduleAtAsync(c.Admin, wo, d.AddDays(1)), "past the original date");
        await ScheduleOkAsync(c.Admin, wo, d.AddDays(-1)); // still on or before the original: no reason
        Assert.Equal(3L, await ChangeCountAsync(fx, c.Org, wo, "moved"));
    }

    [Fact] // PLN-02-AC2 last clause / SC10 / E24 / P5: a rule-made move later than the original needs no reason; the decision row and the moved audit record actor kind rule
    public async Task PLN02_AC2_GivenRuleActor_WhenMovedLater_ThenNoReasonAndActorKindRule()
    {
        var c = await CtxAsync(fx, "r4r6a-cmd");
        var wo = await OrderAsync(c, 1m);
        var d = At(Tue.AddDays(7), 9);
        await ScheduleOkAsync(c.Admin, wo, d);

        await ScheduleAsActorAsync(fx, c.Org, wo, Body(d.AddDays(2), await RvAsync(c.Admin, wo), moveKind: "rule"), ActorKind.Rule);

        var last = (await ChangesAsync(fx, c.Org, wo))[^1];
        Assert.Equal("moved", S(last, "outcome"));
        Assert.Equal("rule", S(last, "move_kind"));
        Assert.Equal("rule", S(last, "actor_kind"));
        Assert.Equal(1L, await OrderAuditByKindAsync(fx, c.Org, SchedulingEvents.ScheduleChangeMoved, wo, "rule"));
        Assert.Equal(d.AddDays(2), Instant((await OrderRowAsync(fx, c.Org, wo))["scheduled_start"]));
    }

    // ============================================================================ PLN-02 AC3 / AC4 hard maximum (SC2, SC3)

    [Fact] // PLN-02-AC3 / SC2 / E4: a regulated PM order with latest allowed date M in block mode moved to M+2: 422 schedule_hard_max_blocked citing M, the PM name and the citation; one refused schedule_change (guards hard_max_blocked, hard_max_local M) + scheduling.schedulechange.refused; nothing else written (no moved row or audit, no scheduled event, not scheduled); the PM maximum unchanged
    public async Task PLN02_AC3_GivenBlockMode_WhenMovedPastHardMax_ThenRefusedCitedAndOnlyTheRefusalWritten()
    {
        var c = await CtxAsync(fx, "r4r6a-hm-block");
        var (pm, wo, name) = await PmOrderAsync(fx, c);
        var max = Today().AddDays(20);
        await SetHardMaxAsync(fx, c.Org, wo, max);
        var before = await R6a.AnyScheduleAuditAsync(fx, c.Org, wo);

        var json = await R1b.CodeAsync(await ScheduleAtAsync(c.Admin, wo, At(max.AddDays(2), 9)), HttpStatusCode.UnprocessableEntity, HardMaxBlockedCode, "past the hard maximum (block)");

        var text = json.ToJsonString();
        Assert.True(text.Contains(Day(max), StringComparison.Ordinal), $"the refusal cites the maximum date {Day(max)}: {text}");
        Assert.True(text.Contains(name, StringComparison.Ordinal), $"the refusal names the PM {name}: {text}");
        Assert.True(text.Contains(Citation, StringComparison.Ordinal), $"the refusal quotes the citation: {text}");
        var refused = Assert.Single(await ChangesAsync(fx, c.Org, wo));
        Assert.Equal("refused", S(refused, "outcome"));
        Assert.Contains(GHardMaxBlocked, Guards(refused));
        Assert.Equal(GHardMaxBlocked, S(refused, "guard_result"));
        Assert.Equal(Day(max), S(refused, "hard_max_local"));
        Assert.Equal(1L, await OrderAuditAsync(fx, c.Org, SchedulingEvents.ScheduleChangeRefused, wo));
        Assert.Equal(before + 1, await R6a.AnyScheduleAuditAsync(fx, c.Org, wo));
        Assert.Equal(0L, await OrderAuditAsync(fx, c.Org, SchedulingEvents.ScheduleChangeMoved, wo));
        Assert.Equal(0L, await fx.StatusEventsAsync(c.Org, wo, "schedule"));
        Assert.Null((await OrderRowAsync(fx, c.Org, wo))["scheduled_start"]);
        Assert.Equal(max, await InstanceHardMaxAsync(fx, c.Org, pm));

        await ScheduleOkAsync(c.Admin, wo, At(max, 9)); // control: on the maximum itself is allowed
    }

    [Fact] // PLN-02-AC4 / SC3 / E5: warn mode: without the confirm 409 schedule_confirm_required naming hard_max_warned (nothing written); with the confirm but no reason 422; with confirm + reason: moved, override true, guards hard_max_warned, the audit payload carries the override and the reason; the board card shows the hard maximum (the supervisor sees the flag)
    public async Task PLN02_AC4_GivenWarnMode_WhenMovedPastHardMax_ThenConfirmAndReasonThenMovedWithOverride()
    {
        var c = await CtxAsync(fx, "r4r6a-hm-warn");
        var (pm, wo, _) = await PmOrderAsync(fx, c, warn: true);
        var max = Today().AddDays(20);
        await SetHardMaxAsync(fx, c.Org, wo, max);
        var target = At(max.AddDays(2), 9);

        await ConfirmRequiredAsync(await ScheduleAtAsync(c.Admin, wo, target), "warn without confirm", GHardMaxWarned);
        Assert.Equal(0L, await ChangeCountAsync(fx, c.Org, wo, "moved"));
        await ReasonErrorAsync(await ScheduleAtAsync(c.Admin, wo, target, confirm: [GHardMaxWarned]), "warn confirmed without a reason");
        Assert.Equal(0L, await ChangeCountAsync(fx, c.Org, wo, "moved"));

        await ScheduleOkAsync(c.Admin, wo, target, reasonCode: await ReasonCodeAsync(fx, c.Org), reasonText: "Inspector booked for that day (synthetic)", confirm: [GHardMaxWarned]);

        var moved = Assert.Single(await ChangesAsync(fx, c.Org, wo), x => S(x, "outcome") == "moved");
        Assert.True(B(moved, "override"));
        Assert.Contains(GHardMaxWarned, Guards(moved));
        var audit = await OrderAuditTextAsync(fx, c.Org, SchedulingEvents.ScheduleChangeMoved, wo);
        Assert.Contains("override", audit, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Inspector booked for that day", audit, StringComparison.Ordinal);
        Assert.Equal(max, await InstanceHardMaxAsync(fx, c.Org, pm));

        var sup = await UserAsync(fx, c, "SUP", "sup");
        var card = CardOf(await BoardOkAsync(sup.Client, "week", LocalDate(target), "people", c.Site), wo);
        Assert.True(card is not null, "the moved order is on the supervisor's board");
        Assert.Equal(Day(max), S(card!, "hardMaxLocalDate")?[..10]);
    }

    [Fact] // K102 preview: GET schedule-preview answers the live guards (the hard maximum line with the PM name and citation) and writes nothing (no schedule_change row, no audit, not scheduled)
    public async Task K102_GivenPmOrder_WhenPreviewedPastHardMax_ThenGuardsShownAndNothingWritten()
    {
        var c = await CtxAsync(fx, "r4r6a-hm-preview");
        var (_, wo, name) = await PmOrderAsync(fx, c);
        var max = Today().AddDays(20);
        await SetHardMaxAsync(fx, c.Org, wo, max);
        var before = await R6a.AnyScheduleAuditAsync(fx, c.Org, wo);

        var preview = await R1b.OkAsync(await PreviewAsync(c.Admin, wo, At(max.AddDays(2), 9)), "schedule preview");

        var text = preview.ToJsonString();
        Assert.True(text.Contains(name, StringComparison.Ordinal), $"the preview names the PM: {text}");
        Assert.True(text.Contains(Day(max), StringComparison.Ordinal), $"the preview shows the maximum date: {text}");
        Assert.True(text.Contains(GHardMaxBlocked, StringComparison.Ordinal), $"the preview names the blocking guard: {text}");
        Assert.Equal(0L, await ChangeCountAsync(fx, c.Org, wo));
        Assert.Equal(before, await R6a.AnyScheduleAuditAsync(fx, c.Org, wo));
        Assert.Null((await OrderRowAsync(fx, c.Org, wo))["scheduled_start"]);
    }

    // ============================================================================ SC1, SC9, unschedule

    [Theory] // SC1 / E8 / S2: a Completed or Cancelled order cannot be scheduled: 409 wo_not_schedulable, no moved row, status unchanged
    [InlineData("cancelled")]
    [InlineData("completed")]
    public async Task SC1_GivenTerminalOrder_WhenScheduled_Then409NotSchedulable(string status)
    {
        var c = await CtxAsync(fx, "r4r6a-cmd");
        var (wo, _) = await WoQa.OrderInAsync(fx, c.X, status);

        await R1b.CodeAsync(await ScheduleAtAsync(c.Admin, wo, At(Tue, 9)), HttpStatusCode.Conflict, NotSchedulable, $"schedule a {status} order");

        Assert.Equal(0L, await ChangeCountAsync(fx, c.Org, wo, "moved"));
        Assert.Equal(status, await fx.DbStatusAsync(c.Org, wo));
        Assert.Equal(0L, await OrderAuditAsync(fx, c.Org, SchedulingEvents.ScheduleChangeMoved, wo));
    }

    [Fact] // PLN-01-AC3 / SC9 / E7: a stale rowVersion (another planner moved it first) answers 412 with the current values; nothing written (one row and one moved audit only, the first move's start kept)
    public async Task PLN01_AC3_GivenStaleRowVersion_WhenMoved_Then412AndNothingWritten()
    {
        var c = await CtxAsync(fx, "r4r6a-cmd");
        var first = await UserAsync(fx, c, "PLN", "first");
        var second = await UserAsync(fx, c, "PLN", "second");
        var wo = await OrderAsync(c, 2m);
        var staleRv = await RvAsync(second.Client, wo);
        await ScheduleOkAsync(first.Client, wo, At(Tue, 9));

        var text = await R1b.StatusAsync(await ScheduleAsync(second.Client, wo, Body(At(Tue, 13), staleRv)), HttpStatusCode.PreconditionFailed, "stale move");

        Assert.Contains("rowVersion", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await ChangeCountAsync(fx, c.Org, wo));
        Assert.Equal(1L, await OrderAuditAsync(fx, c.Org, SchedulingEvents.ScheduleChangeMoved, wo));
        Assert.Equal(At(Tue, 9), Instant((await OrderRowAsync(fx, c.Org, wo))["scheduled_start"]));
    }

    [Fact] // K102 unschedule: POST .../unschedule takes the order back out of Scheduled (start and end cleared), writes one moved schedule_change with no to_start and the Run 3 workorders.workorder.unscheduled event
    public async Task K102_GivenScheduledOrder_WhenUnscheduled_ThenBackInTheTrayLoggedAndAudited()
    {
        var c = await CtxAsync(fx, "r4r6a-cmd");
        var wo = await OrderAsync(c, 2m);
        await ScheduleOkAsync(c.Admin, wo, At(Tue, 9));

        await OkAsync(await UnscheduleAsync(c.Admin, wo, "Customer asked to wait (synthetic)"), "unschedule");

        var row = await OrderRowAsync(fx, c.Org, wo);
        Assert.NotEqual("scheduled", S(row, "status"));
        Assert.Null(row["scheduled_start"]);
        Assert.Null(row["scheduled_end"]);
        var last = (await ChangesAsync(fx, c.Org, wo))[^1];
        Assert.Equal("moved", S(last, "outcome"));
        Assert.True(B(last, "unschedule"));
        Assert.Null(last["to_start"]);
        Assert.Equal(At(Tue, 9), Instant(last["from_start"]));
        Assert.Equal(1L, await fx.AuditAsync(c.Org, WoUnscheduled, wo));
    }

    // ============================================================================ PLN-02 AC5 history and the parts seam

    [Fact] // PLN-02-AC5 / K102: an order moved three times: the history lists three rows with from, to, reason, actor and actor kind (user), newest last or first, never another order's row
    public async Task PLN02_AC5_GivenThreeMoves_WhenHistoryRead_ThenThreeRowsWithFromToReasonActorAndKind()
    {
        var c = await CtxAsync(fx, "r4r6a-cmd");
        var planner = await UserAsync(fx, c, "PLN", "hist");
        var wo = await OrderAsync(c, 1m);
        var other = await OrderAsync(c, 1m);
        var d = At(Tue.AddDays(7), 9);
        await ScheduleOkAsync(planner.Client, wo, d);
        await ScheduleOkAsync(planner.Client, wo, d.AddDays(-1));
        await ScheduleOkAsync(planner.Client, wo, d.AddDays(3), reasonCode: await ReasonCodeAsync(fx, c.Org), reasonText: "Crew on another site (synthetic)");
        await ScheduleOkAsync(c.Admin, other, d);

        var rows = await HistoryOkAsync(c.Admin, wo);

        Assert.Equal(3, rows.Length);
        foreach (var r in rows)
        {
            var text = r.ToJsonString();
            Assert.True(r.ContainsKey("from") || r.ContainsKey("fromStart"), $"a history row carries from: {text}");
            Assert.True(r.ContainsKey("to") || r.ContainsKey("toStart"), $"a history row carries to: {text}");
            Assert.True(text.Contains(planner.Name, StringComparison.Ordinal) || text.Contains(planner.Id.ToString(), StringComparison.Ordinal), $"a history row names the actor: {text}");
            Assert.True((string?)r["actorKind"] is "human" or "user", $"a person's move has actor kind human: {text}");
        }

        Assert.Contains(rows, r => r.ToJsonString().Contains("Crew on another site", StringComparison.Ordinal));
    }

    [Fact] // PLN-02-AC5 parts seam / spec 12 / K102: moving a PM order fires IPmPartsEvents.PmRescheduled for its PM (recording adapter, R4 R2)
    public async Task PLN02_AC5_GivenPmOrder_WhenMoved_ThenPmRescheduledFired()
    {
        var c = await CtxAsync(fx, "r4r6a-parts");
        var (pm, wo, _) = await PmOrderAsync(fx, c, regulated: false);
        var adm = await R4Pm.PartsUserAsync(fx, c, "ADM", "partsadm");
        var before = R4Pm.Rescheduled(pm).Length;

        await ScheduleOkAsync(adm.Client, wo, At(Today().AddDays(3), 9));
        await ScheduleOkAsync(adm.Client, wo, At(Today().AddDays(2), 9));

        Assert.True(R4Pm.Rescheduled(pm).Length > before, "PmRescheduled fired for the PM when its order moved");
    }

    // ============================================================================ PLN-01 AC4 / PLN-02 AC6 permission, site scope, isolation; CO-5

    [Fact] // PLN-01-AC4 / spec 8: a Technician and a user holding scheduling.view only are refused the move (403) and the preview stays readable for the viewer; nothing written
    public async Task PLN01_AC4_GivenNoMovePermission_WhenScheduling_Then403AndNothingWritten()
    {
        var c = await CtxAsync(fx, "r4r6a-cmd");
        var tec = await UserAsync(fx, c, "TEC", "tec");
        var viewer = await RoleUserAsync(fx, c, "schedview", "scheduling.view", "work_orders.view");
        var wo = await OrderAsync(c, 1m);

        await R1b.StatusAsync(await ScheduleAtAsync(tec.Client, wo, At(Tue, 9), reader: c.Admin), HttpStatusCode.Forbidden, "technician move");
        await R1b.StatusAsync(await ScheduleAtAsync(viewer.Client, wo, At(Tue, 9), reader: c.Admin), HttpStatusCode.Forbidden, "view-only move");
        await R1b.StatusAsync(await UnscheduleAsync(viewer.Client, wo, rowVersion: await RvAsync(c.Admin, wo)), HttpStatusCode.Forbidden, "view-only unschedule");
        await R1b.OkAsync(await PreviewAsync(viewer.Client, wo, At(Tue, 9)), "view-only preview (scheduling.view)");

        Assert.Equal(0L, await ChangeCountAsync(fx, c.Org, wo));
        Assert.Null((await OrderRowAsync(fx, c.Org, wo))["scheduled_start"]);
    }

    [Fact] // PLN-01-AC6 / PLN-02-AC6 / E13 / E14: another organization's administrator and a planner limited to the main site get 404 on schedule, preview, history and unschedule of a Second Depot / other-organization order; nothing written
    public async Task PLN02_AC6_GivenOtherOrgOrOutOfSite_WhenScheduleRoutesCalled_Then404()
    {
        var c = await CtxAsync(fx, "r4r6a-cmd");
        var other = await CtxAsync(fx, "r4r6a-cmd-other");
        var siteA = await UserAsync(fx, c, "PLN", "sitea", c.Site);
        var depot = await OrderAsync(c, 1m, site2: true);
        var main = await OrderAsync(c, 1m);
        var rv = await RvAsync(c.Admin, depot);

        foreach (var (client, wo, who) in new[] { (other.Admin, main, "other org"), (siteA.Client, depot, "out of site") })
        {
            var orderRv = await RvAsync(c.Admin, wo);
            await R2Pm.NotFoundAsync(await ScheduleAsync(client, wo, Body(At(Tue, 9), orderRv)), $"{who} schedule");
            await R2Pm.NotFoundAsync(await PreviewAsync(client, wo, At(Tue, 9)), $"{who} preview");
            await R2Pm.NotFoundAsync(await HistoryAsync(client, wo), $"{who} history");
            await R2Pm.NotFoundAsync(await UnscheduleAsync(client, wo, rowVersion: orderRv), $"{who} unschedule");
        }

        Assert.Equal(0L, await ChangeCountAsync(fx, c.Org, depot));
        Assert.Equal(0L, await ChangeCountAsync(fx, c.Org, main));
        Assert.Equal(rv, await RvAsync(c.Admin, depot));
        await ScheduleOkAsync(siteA.Client, main, At(Tue, 9)); // control: the in-site order moves
    }

    // K110 (Developer ruling): the K102 CO-5 test was removed - the broke-in override keeps work_orders.override (CO-5, R1); covered by CarryOverR1Tests CO5_AC1.
    // ============================================================================ PLN-01 AC5 DST

    [Fact] // PLN-01-AC5 / spec 2.4 / E10: an order scheduled 10:00 site-local on the Chicago spring-forward Sunday keeps that local time (instant from the zone rules, not +24 h arithmetic) and its board card sits on that local date in the week view
    public async Task PLN01_AC5_GivenSpringForwardSunday_WhenScheduled_ThenLocalTimeKeptAndCardOnThatDate()
    {
        var c = await CtxAsync(fx, "r4r6a-dst");
        var sunday = R3Pm.SpringForwardAfter(Today());
        var start = At(sunday, 10);
        var wo = await OrderAsync(c, 3m);

        await ScheduleOkAsync(c.Admin, wo, start);

        var row = await OrderRowAsync(fx, c.Org, wo);
        Assert.Equal(start, Instant(row["scheduled_start"]));
        Assert.Equal(new TimeOnly(10, 0), TimeOnly.FromTimeSpan(TimeZoneInfo.ConvertTime(Instant(row["scheduled_start"]), Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.ResolveZone(Chicago)).TimeOfDay));
        var board = await BoardOkAsync(c.Admin, "week", sunday, "people", c.Site);
        var card = CardOf(board, wo);
        Assert.True(card is not null, "the order is on the DST week board");
        Assert.Equal(sunday, LocalDate(Instant(card!["start"])));
        Assert.Contains(ColumnKeys(board), k => k.StartsWith(Day(sunday), StringComparison.Ordinal));
    }
}
