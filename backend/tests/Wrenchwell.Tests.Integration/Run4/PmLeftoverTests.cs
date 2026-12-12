using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R3Pm;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R4, the R3 leftovers (forks K47-K56): reopen of a completed PM cycle (K47, spec 14 E22), retire "convert" (K48), reminder rule
/// data version 3 (K49: reminder_max_attempts, escalation_repeat_hours, digest_hour_local; CO-4, PMS-22 AC5), corrected completion by addendum
/// (K50, PMS-12 AC6), the parts port (K51, spec 12), parent and exclusion roll on the PM API (K52, PMS-08, PLN-08), the skipped task group
/// (K53, PMS-08 AC3), resume gap rows (K54, PMS-14 AC3), the change notice (K55, PMS-13 AC6) and 200-asset scale (K56, PMS-09 AC1).
/// Assumptions G1-G6 (R3Support), B1-B5 (R2Support) and R1-R5 (R4Support); also:
/// L1. A completed PM order is closed by the second administrator (a different person than the completer) before a reopen or an addendum
///     (both need a Closed order, Run 3 R6b); its asset is low-risk so no verification is asked.
/// L2. K47 reopen is POST /work-orders/{id}/reopen (Run 3 R6b) on the PM order; the PM order's type (routine PM) is not a regulated
///     work-order type, so the regulated branch is about the PM's regulated flag only.
/// L3. K51 one release per order: a skip (which cancels the order through the order's own cancel path) fires exactly one OrderReleased with
///     cause "skipped", never a second one with "cancelled" for the same order.
/// L4. K53 the skip-group response is 200; the audit of a group skip carries "group": true in its payload.
/// L5. K54 the suspension window is pm_instance.suspended_at (set-up moves it back, G3) to the resume date; the gap rows carry
///     source 'resume' and the cycle key of each skipped due (the local date as text, the calendar key).
/// Red until the round exists.
/// </summary>
public sealed class PmLeftoverTests(TestDatabase fx)
{
    private static DateOnly T => TodayIn(Chicago);

    private static DateTimeOffset NextMorning => Morning(T.AddDays(1));

    /// <summary>Activates the PM, sweeps now (recorded) and returns the PM, its instance and the one generated order.</summary>
    private async Task<(Guid Pm, Guid Instance, Guid Wo)> GeneratedAsync(R2Pm.Ctx c, Dictionary<string, object?> body)
    {
        var view = await ActivateAsync(fx, c, body);
        var pm = R1b.Id(view);
        await R4Pm.SweepAsync(c.Org);
        var order = Assert.Single(await OrdersAsync(fx, c.Org, pm));
        return (pm, InstanceId(view), Gid(order, "id"));
    }

    /// <summary>L1: closes a completed order as the second administrator (no-op when already Closed).</summary>
    private async Task CloseAsync(R2Pm.Ctx c, Guid wo)
    {
        if (await fx.DbStatusAsync(c.Org, wo) == "closed") return;
        var admin2 = await R2Pm.Admin2Async(fx, c);
        await WoQa.OkAsync(await R6aQa.CloseAsync(admin2, wo), "close the PM order");
        Assert.Equal("closed", await fx.DbStatusAsync(c.Org, wo));
    }

    private Task<Guid> LowRiskAsync(R2Pm.Ctx c) => R6aQa.LowRiskAssetAsync(fx, c.X, "PM low-risk fan");

    private Task<JsonObject> InstanceAsync(R2Pm.Ctx c, Guid instance) => InstanceRowAsync(fx, c.Org, instance);

    private static int I(JsonObject o, string key) => (int?)o[key] ?? 0;

    private static JsonObject[] Mine(IEnumerable<JsonObject> rows, Guid user) => [.. rows.Where(r => S(r, "recipient_user_id") == user.ToString())];

    // ============================================================================ K47 reopen of a completed cycle

    [Fact] // K47 / E22 (non-regulated): a completed, closed PM order reopened: the cycle goes back to open (reopen_count 1, last_reopened_at set), the instance's next due is restored to the pre-completion due, rebased audited with cause order_reopened; the re-completion advances again (+1 month) and pminstance.completed is written a second time
    public async Task K47_GivenNonRegulatedCompletedCycle_WhenOrderReopenedAndRecompleted_ThenCycleReopenedProgressRestoredThenAdvancedAgain()
    {
        var c = await CtxAsync(fx, "r4r4-k47-reopen");
        var due = T.AddDays(5);
        var (pm, instance, wo) = await GeneratedAsync(c, Body(c, await LowRiskAsync(c), R2Pm.Monthly(due), lead: 14));
        var counter = I(await InstanceAsync(c, instance), "cycle_counter");
        await CompleteOkAsync(c.Admin, wo);
        Assert.Equal(due.AddMonths(1), D(await InstanceAsync(c, instance), "next_due_local_date"));
        await CloseAsync(c, wo);

        await R6bQa.ReopenOkAsync(c.Admin, wo, "Belt squeal returned after restart (synthetic)");

        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(PmCycleOutcomes.Open, S(cycle, "outcome"));
        Assert.Equal(1, I(cycle, "reopen_count"));
        Assert.NotNull(cycle["last_reopened_at"]);
        var restored = await InstanceAsync(c, instance);
        Assert.Equal(due, D(restored, "next_due_local_date"));
        Assert.Equal(counter, I(restored, "cycle_counter"));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceRebased, pm));
        Assert.Contains("order_reopened", await AuditTextAsync(fx, c.Org, SchedulingEvents.InstanceRebased, pm), StringComparison.Ordinal);
        Assert.DoesNotContain("order_reopened_regulated_kept", await AuditTextAsync(fx, c.Org, SchedulingEvents.InstanceRebased, pm), StringComparison.Ordinal);

        await CompleteOkAsync(c.Admin, wo);

        var again = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(PmCycleOutcomes.Completed, S(again, "outcome"));
        Assert.Equal(1, I(again, "reopen_count"));
        Assert.Equal(due.AddMonths(1), D(await InstanceAsync(c, instance), "next_due_local_date"));
        Assert.Equal(2L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceCompleted, pm));
    }

    [Fact] // K47 / E22 / RS (regulated): the completed cycle stays completed (its completion date kept), reopen_count 1 and last_reopened_at are recorded on it, the instance is NOT rolled back; rebased audited with cause order_reopened_regulated_kept; the re-completion records nothing new on the cycle and does not advance the instance again
    public async Task K47_GivenRegulatedCompletedCycle_WhenOrderReopenedAndRecompleted_ThenCompletionStandsAndReopenRecorded()
    {
        var c = await CtxAsync(fx, "r4r4-k47-reopen-reg");
        var due = T.AddDays(5);
        var (pm, instance, wo) = await GeneratedAsync(c, Body(c, await LowRiskAsync(c), R2Pm.Monthly(due), lead: 14, regulated: true));
        await CompleteOkAsync(c.Admin, wo);
        var completed = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        var advanced = D(await InstanceAsync(c, instance), "next_due_local_date");
        Assert.Equal(due.AddMonths(1), advanced);
        await CloseAsync(c, wo);

        await R6bQa.ReopenOkAsync(c.Admin, wo, "Inspector asked for a second look (synthetic)");

        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(PmCycleOutcomes.Completed, S(cycle, "outcome"));
        Assert.Equal(1, I(cycle, "reopen_count"));
        Assert.NotNull(cycle["last_reopened_at"]);
        Assert.Equal(S(completed, "completed_local_date"), S(cycle, "completed_local_date"));
        Assert.Equal(S(completed, "completed_at"), S(cycle, "completed_at"));
        Assert.Equal(advanced, D(await InstanceAsync(c, instance), "next_due_local_date"));
        Assert.Contains("order_reopened_regulated_kept", await AuditTextAsync(fx, c.Org, SchedulingEvents.InstanceRebased, pm), StringComparison.Ordinal);

        await CompleteOkAsync(c.Admin, wo);

        var after = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(PmCycleOutcomes.Completed, S(after, "outcome"));
        Assert.Equal(S(completed, "completed_at"), S(after, "completed_at"));
        Assert.Equal(advanced, D(await InstanceAsync(c, instance), "next_due_local_date"));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceCompleted, pm));
    }

    // ============================================================================ K48 retire convert / cancel causes

    [Fact] // K48: a class PM with two open orders retired with "convert" for one and "cancel" for the other: the converted order stays live with its pm_cycle_id, its cycle is cancelled with cancel_cause retired_converted; the cancelled one is cancelled with retired_cancelled; completing the converted order later advances nothing (no pminstance.completed, the cycle stays cancelled)
    public async Task K48_GivenOpenOrders_WhenRetiredWithConvertAndCancel_ThenCancelCausesRecordedAndConvertedCompletionAdvancesNothing()
    {
        var c = await CtxAsync(fx, "r4r4-k48-convert");
        var (cls, assets) = await R2Pm.ClassWithAssetsAsync(fx, c, 2, c.X.S.Room1);
        var body = R2Pm.Input(c, targets: [R2Pm.ClassTarget(cls, c.Site)], triggers: [R2Pm.Trigger(R2Pm.Monthly(T.AddDays(5)))]);
        body["leadTimeDays"] = 14;
        var pm = R1b.Id(await R2Pm.ActiveAsync(c, body));
        await R4Pm.SweepAsync(c.Org);
        var keep = Gid(Assert.Single(await OrdersOnAssetAsync(fx, c.Org, assets[0])), "id");
        var drop = Gid(Assert.Single(await OrdersOnAssetAsync(fx, c.Org, assets[1])), "id");
        var items = R1b.Items(await R1b.OkAsync(await R2Pm.RetireCheckAsync(c.Admin, pm), "retire-check"));
        string TypeOf(Guid item) => (string)items.Single(i => (string?)i["itemId"] == item.ToString())["itemType"]!;

        await R1b.OkAsync(await R2Pm.RetireAsync(c.Admin, pm, "Line decommissioned (synthetic)",
            [R2Pm.Decision(TypeOf(keep), keep, PmRetireDecisions.Convert), R2Pm.Decision(TypeOf(drop), drop, PmRetireDecisions.Cancel)]), "retire");

        var cycles = await CyclesAsync(fx, c.Org, pm);
        var converted = cycles.Single(x => S(x, "work_order_id") == keep.ToString());
        var cancelled = cycles.Single(x => S(x, "work_order_id") == drop.ToString());
        Assert.Equal(PmCycleOutcomes.Cancelled, S(converted, "outcome"));
        Assert.Equal(PmCancelCauses.RetiredConverted, S(converted, "cancel_cause"));
        Assert.Equal(PmCycleOutcomes.Cancelled, S(cancelled, "outcome"));
        Assert.Equal(PmCancelCauses.RetiredCancelled, S(cancelled, "cancel_cause"));
        Assert.NotEqual("cancelled", await fx.DbStatusAsync(c.Org, keep));
        Assert.Equal("cancelled", await fx.DbStatusAsync(c.Org, drop));
        Assert.Equal(S(converted, "id"), S(await OrderRowAsync(fx, c.Org, keep), "pm_cycle_id"));
        var instance = (await InstancesAsync(fx, c.Org, pm)).Single(i => S(i, "asset_id") == assets[0].ToString());
        var dueBefore = S(instance, "next_due_local_date");

        await CompleteOkAsync(c.Admin, keep);

        Assert.Contains(await fx.DbStatusAsync(c.Org, keep), new[] { "completed", "closed" });
        var after = (await CyclesAsync(fx, c.Org, pm)).Single(x => S(x, "work_order_id") == keep.ToString());
        Assert.Equal(PmCycleOutcomes.Cancelled, S(after, "outcome"));
        Assert.Null(after["completed_local_date"]);
        var inst = await InstanceAsync(c, Gid(instance, "id"));
        Assert.Equal(PmInstanceStates.Retired, S(inst, "state"));
        Assert.Equal(dueBefore, S(inst, "next_due_local_date"));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceCompleted, pm));
    }

    [Fact] // K48 (sibling path): a PM order cancelled through the ordinary work order cancel route records cancel_cause order_cancelled on its cycle
    public async Task K48_GivenPmOrder_WhenCancelledByPlanner_ThenCancelCauseOrderCancelled()
    {
        var c = await CtxAsync(fx, "r4r4-k48-cancel");
        var (pm, _, wo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(5)), lead: 14));
        var reason = await fx.ListValueAsync(c.Org, WoQa.ListCancel, "duplicate");

        await WoQa.StepAsync(c.Admin, wo, "cancel", reasonId: reason);

        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(PmCycleOutcomes.Cancelled, S(cycle, "outcome"));
        Assert.Equal(PmCancelCauses.OrderCancelled, S(cycle, "cancel_cause"));
    }

    // ============================================================================ K49 reminder rule data version 3

    [Fact] // K49 / CO-4 (max attempts): the notifier fails reminder_max_attempts times (rule data, never a literal): the row ends failed with attempt = max; the next normal run does not re-claim it: it stays failed with failure_code max_attempts and no notification is created; a later run changes nothing
    public async Task K49_GivenNotifierFailsMaxAttemptsTimes_WhenNextRunsComeIn_ThenRowStaysFailedMaxAttemptsAndIsNeverReclaimed()
    {
        var c = await CtxAsync(fx, "r4r4-k49-max");
        var tech = await R2Pm.UserAsync(fx, c, "TEC", "k49max", c.Site);
        var team = await Rb.TeamAsync(c.Admin, "PM crew", c.Site, tech.Id);
        var pm = R1b.Id(await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(10)), lead: 14, team: team)));
        await SweepAsync(c.Org);
        var max = await R4Pm.RuleIntAsync(fx, c.Org, PmRuleKeys.ReminderMaxAttempts);
        Assert.True(max is >= 2 and <= 20, $"reminder_max_attempts {max} is a small retry count (rule data scheduling.pm v3)");
        var t = NextMorning;

        for (var i = 0; i < max; i++) await RemindAsync(c.Org, t.AddMinutes(i * 5), failing: true);

        var failed = Assert.Single(Mine(await PmReminderRowsAsync(fx, c.Org, pm), tech.Id));
        Assert.Equal("failed", S(failed, "state"));
        Assert.Equal(max, I(failed, "attempt"));

        await RemindAsync(c.Org, t.AddMinutes(max * 5 + 5));

        var row = Assert.Single(Mine(await PmReminderRowsAsync(fx, c.Org, pm), tech.Id));
        Assert.Equal("failed", S(row, "state"));
        Assert.Equal("max_attempts", S(row, "failure_code"));
        Assert.Equal(max, I(row, "attempt"));
        Assert.Empty(await NotificationsAsync(fx, c.Org, tech.Id, "pm_due_digest"));

        await RemindAsync(c.Org, t.AddMinutes(max * 5 + 30));

        var still = Assert.Single(Mine(await PmReminderRowsAsync(fx, c.Org, pm), tech.Id));
        Assert.Equal(I(row, "row_version"), I(still, "row_version"));
        Assert.Empty(await NotificationsAsync(fx, c.Org, tech.Id, "pm_due_digest"));
    }

    [Fact] // K49 / PMS-22-AC5 (escalation repeat): a regulated overdue PM: the immediate notice (threshold overdue) is sent once in the first escalation_repeat_hours window (two runs); after one window a second notice (overdue-r1) is claimed exactly once (two runs); after two windows overdue-r2; each a separate pm_overdue_regulated notification
    public async Task K49_GivenRegulatedOverdue_WhenRunsSpanEscalationWindows_ThenOneNoticePerWindow()
    {
        var c = await CtxAsync(fx, "r4r4-k49-repeat");
        var sup = await R2Pm.UserAsync(fx, c, "SUP", "k49rep", c.Site);
        var due = T.AddDays(-3);
        var pm = R1b.Id(await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 14, regulated: true)));
        await BackdateAsync(fx, pm, due, due.AddDays(-40));
        await SweepAsync(c.Org);
        var repeat = await R4Pm.RuleIntAsync(fx, c.Org, PmRuleKeys.EscalationRepeatHours);
        Assert.True(repeat is >= 2 and <= 72, $"escalation_repeat_hours {repeat} (rule data scheduling.pm v3)");
        var t0 = NextMorning;

        await RemindAsync(c.Org, t0);
        await RemindAsync(c.Org, t0.AddHours(1));

        var first = Mine(await PmReminderRowsAsync(fx, c.Org, pm), sup.Id).Where(r => S(r, "channel") == "immediate").ToArray();
        Assert.Equal(new[] { "overdue" }, first.Select(r => S(r, "threshold")!).ToArray());

        await RemindAsync(c.Org, t0.AddHours(repeat).AddMinutes(30));
        await RemindAsync(c.Org, t0.AddHours(repeat).AddMinutes(90));

        var second = Mine(await PmReminderRowsAsync(fx, c.Org, pm), sup.Id).Where(r => S(r, "channel") == "immediate").Select(r => S(r, "threshold")!).Order().ToArray();
        Assert.Equal(new[] { "overdue", "overdue-r1" }, second);
        Assert.Equal(2, (await NotificationsAsync(fx, c.Org, sup.Id, "pm_overdue_regulated")).Length);

        await RemindAsync(c.Org, t0.AddHours(2 * repeat).AddMinutes(30));

        var third = Mine(await PmReminderRowsAsync(fx, c.Org, pm), sup.Id).Where(r => S(r, "channel") == "immediate").Select(r => S(r, "threshold")!).Order().ToArray();
        Assert.Equal(new[] { "overdue", "overdue-r1", "overdue-r2" }, third);
        Assert.Equal(3, (await NotificationsAsync(fx, c.Org, sup.Id, "pm_overdue_regulated")).Length);
    }

    [Fact] // K49 (digest hour): before digest_hour_local (site time) the due digest is not claimed while the immediate regulated overdue notice is; at the digest hour the digest is claimed and sent once
    public async Task K49_GivenDigestAndImmediateItems_WhenRunBeforeAndAtDigestHour_ThenDigestWaitsImmediateDoesNot()
    {
        var c = await CtxAsync(fx, "r4r4-k49-digesthour");
        var tech = await R2Pm.UserAsync(fx, c, "TEC", "k49dig", c.Site);
        var sup = await R2Pm.UserAsync(fx, c, "SUP", "k49digsup", c.Site);
        var team = await Rb.TeamAsync(c.Admin, "PM crew", c.Site, tech.Id);
        var digestPm = R1b.Id(await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(10)), lead: 14, team: team)));
        var due = T.AddDays(-3);
        var overduePm = R1b.Id(await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 14, regulated: true)));
        await BackdateAsync(fx, overduePm, due, due.AddDays(-40));
        await SweepAsync(c.Org);
        var hour = await R4Pm.RuleIntAsync(fx, c.Org, PmRuleKeys.DigestHourLocal);
        Assert.True(hour is >= 1 and <= 22, $"digest_hour_local {hour} (rule data scheduling.pm v3)");
        var day = T.AddDays(1);

        await RemindAsync(c.Org, At(Chicago, day, hour - 1, 30));

        Assert.Empty(Mine(await PmReminderRowsAsync(fx, c.Org, digestPm), tech.Id));
        Assert.Empty(await NotificationsAsync(fx, c.Org, tech.Id, "pm_due_digest"));
        Assert.Single(Mine(await PmReminderRowsAsync(fx, c.Org, overduePm), sup.Id));
        Assert.Single(await NotificationsAsync(fx, c.Org, sup.Id, "pm_overdue_regulated"));

        await RemindAsync(c.Org, At(Chicago, day, hour, 5));

        var digest = Assert.Single(Mine(await PmReminderRowsAsync(fx, c.Org, digestPm), tech.Id));
        Assert.Equal("sent", S(digest, "state"));
        Assert.Single(await NotificationsAsync(fx, c.Org, tech.Id, "pm_due_digest"));
        Assert.Single(await NotificationsAsync(fx, c.Org, sup.Id, "pm_overdue_regulated"));
    }

    // ============================================================================ K50 corrected completion (PMS-12 AC6)

    private static Dictionary<string, object?> CorrectionAddendum(DateTimeOffset correctedAt) =>
        R6bQa.Addendum(reason: "Completion was recorded on the wrong day (synthetic)", targetKind: "field", fieldName: R4Pm.CompletionField,
            newValue: correctedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture), body: null);

    [Fact] // PMS-12-AC6 / K50 (floating): a closed floating PM order whose completion is corrected two days earlier by addendum: corrected_completed_local_date set, the original completed_local_date kept, corrections holds ONE entry; next due recomputed from the corrected date; rebased audited with cause completion_corrected and both dates; the parts port hears PmRescheduled; another organization gets 404 on the PM and on the addendum
    public async Task PMS12_AC6_GivenFloatingClosedOrder_WhenCompletionCorrectedByAddendum_ThenNextDueFromCorrectedDateAndOriginalKept()
    {
        var c = await CtxAsync(fx, "r4r4-k50-floating");
        var first = T.AddDays(5);
        var (pm, instance, wo) = await GeneratedAsync(c, Body(c, await LowRiskAsync(c), R2Pm.Cal(30, "days", "floating", first, windowMin: 25, windowMax: 35), lead: 14));
        await CompleteOkAsync(c.Admin, wo);
        Assert.Equal(T.AddDays(30), D(await InstanceAsync(c, instance), "next_due_local_date"));
        await CloseAsync(c, wo);
        await RF1.BackdateCreatedAndStartAsync(fx, wo, 10); // review fix round 1 F5 (disclosed edit, set-up only): the corrected instant must lie after the creation and the first start
        var adm = await R4Pm.PartsUserAsync(fx, c, "ADM", "k50adm");
        var corrected = T.AddDays(-2);

        await R6bQa.AddAddendumOkAsync(adm.Client, wo, CorrectionAddendum(At(Chicago, corrected, 10)));

        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(PmCycleOutcomes.Completed, S(cycle, "outcome"));
        Assert.Equal(T, D(cycle, "completed_local_date"));
        Assert.Equal(corrected, D(cycle, "corrected_completed_local_date"));
        Assert.Single(cycle["corrections"]!.AsArray());
        Assert.Equal(corrected.AddDays(30), D(await InstanceAsync(c, instance), "next_due_local_date"));
        var text = await AuditTextAsync(fx, c.Org, SchedulingEvents.InstanceRebased, pm);
        Assert.Contains("completion_corrected", text, StringComparison.Ordinal);
        Assert.Contains(R1b.Day(T.AddDays(30)), text, StringComparison.Ordinal);
        Assert.Contains(R1b.Day(corrected.AddDays(30)), text, StringComparison.Ordinal);
        var moved = Assert.Single(R4Pm.Rescheduled(pm));
        Assert.Equal(instance, moved.InstanceId);
        Assert.Equal(T.AddDays(30), moved.OldDue);
        Assert.Equal(corrected.AddDays(30), moved.NewDue);
        Assert.Contains("completion_corrected", moved.Cause, StringComparison.Ordinal);

        var other = await CtxAsync(fx, "r4r4-k50-other");
        await R2Pm.NotFoundAsync(await R2Pm.GetAsync(other.Admin, pm), "other organization reads the PM");
        await R2Pm.NotFoundAsync(await R6bQa.AddAddendumAsync(other.Admin, wo, CorrectionAddendum(At(Chicago, T.AddDays(-5), 10))), "other organization corrects the completion");
        Assert.Single(Assert.Single(await CyclesAsync(fx, c.Org, pm))["corrections"]!.AsArray());
    }

    [Fact] // PMS-12-AC6 / K50 (fixed): a fixed monthly PM keeps its anchor when the completion is corrected (next due unchanged); a second correction appends to corrections (2 entries, earlier entry unchanged) and the original completed_local_date never changes
    public async Task PMS12_AC6_GivenFixedClosedOrder_WhenCorrectedTwice_ThenAnchorKeptAndHistoryAppended()
    {
        var c = await CtxAsync(fx, "r4r4-k50-fixed");
        var due = T.AddDays(10);
        var (pm, instance, wo) = await GeneratedAsync(c, Body(c, await LowRiskAsync(c), R2Pm.Monthly(due), lead: 14));
        await CompleteOkAsync(c.Admin, wo);
        await CloseAsync(c, wo);
        await RF1.BackdateCreatedAndStartAsync(fx, wo, 10); // review fix round 1 F5 (disclosed edit, set-up only): the corrected instants must lie after the creation and the first start

        await R6bQa.AddAddendumOkAsync(c.Admin, wo, CorrectionAddendum(At(Chicago, T.AddDays(-1), 9)));

        var once = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(T.AddDays(-1), D(once, "corrected_completed_local_date"));
        Assert.Equal(due.AddMonths(1), D(await InstanceAsync(c, instance), "next_due_local_date"));
        var firstEntry = once["corrections"]!.AsArray()[0]!.ToJsonString();

        await R6bQa.AddAddendumOkAsync(c.Admin, wo, CorrectionAddendum(At(Chicago, T.AddDays(-3), 9)));

        var twice = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(T, D(twice, "completed_local_date"));
        Assert.Equal(T.AddDays(-3), D(twice, "corrected_completed_local_date"));
        var history = twice["corrections"]!.AsArray();
        Assert.Equal(2, history.Count);
        Assert.Equal(firstEntry, history[0]!.ToJsonString());
        Assert.Equal(due.AddMonths(1), D(await InstanceAsync(c, instance), "next_due_local_date"));
    }

    // ============================================================================ K51 the parts port

    [Fact] // K51 / spec 12 / PMS-17-AC4: generation of a PM with a part line fires PartsPlanned ONCE (order id, cycle id, the line); a second sweep fires nothing more; a skip of that order releases it once (OrderReleased cause skipped, L3); the order of another PM cancelled through the work order route releases it once (cause cancelled)
    public async Task K51_GivenPmWithPartLines_WhenGeneratedSkippedOrCancelled_ThenPlannedAndReleasedFireOnceWithPayload()
    {
        var c = await CtxAsync(fx, "r4r4-k51-gen");
        var code = "BLT-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var body = Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(5)), lead: 14);
        body["partLines"] = new List<Dictionary<string, object?>> { R4Pm.PartLine("Drive belt B-88", 2m, "each", code) };
        var (pm, instance, wo) = await GeneratedAsync(c, body);
        var cycle = Gid(Assert.Single(await CyclesAsync(fx, c.Org, pm)), "id");

        var planned = Assert.Single(R4Pm.Planned(pm));
        Assert.Equal(wo, planned.WorkOrderId);
        Assert.Equal(cycle, planned.CycleId);
        Assert.Equal(instance, planned.InstanceId);
        Assert.Equal(c.Org, planned.OrgId);
        var line = Assert.Single(planned.Lines);
        Assert.Equal(code, line.ItemCode);
        Assert.Equal("Drive belt B-88", line.Description);
        Assert.Equal(2m, line.Quantity);
        Assert.Equal("each", line.Unit);

        await R4Pm.SweepAsync(c.Org);
        Assert.Single(R4Pm.Planned(pm));

        var planner = await R4Pm.PartsUserAsync(fx, c, "PLN", "k51pln", c.Site);
        await R1b.OkAsync(await SkipAsync(planner.Client, instance, "Line idle for the month (synthetic)"), "skip");

        var released = Assert.Single(R4Pm.Released(pm));
        Assert.Equal((wo, cycle, "skipped"), (released.WorkOrderId, released.CycleId, released.Cause));

        var (pm2, _, wo2) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(6)), lead: 14));
        var adm = await R4Pm.PartsUserAsync(fx, c, "ADM", "k51adm");
        await WoQa.StepAsync(adm.Client, wo2, "cancel", reasonId: await fx.ListValueAsync(c.Org, WoQa.ListCancel, "duplicate"));

        var cancelled = Assert.Single(R4Pm.Released(pm2));
        Assert.Equal((wo2, "cancelled"), (cancelled.WorkOrderId, cancelled.Cause));
        Assert.Empty(R4Pm.Planned(pm2)); // no part lines: nothing planned
    }

    [Fact] // K51 / spec 7.6: manual suspend fires PmSuspended (cause manual, the instance); resume of an instance that sat over its dues fires PmRescheduled (old and new due); retire fires PmRetired; an asset out of service suspends the non-regulated instance at the sweep and fires PmSuspended (cause asset_status)
    public async Task K51_GivenLifecycleChanges_WhenSuspendedResumedRetiredOrAutoSuspended_ThenPortHearsEachWithPayload()
    {
        var c = await CtxAsync(fx, "r4r4-k51-life");
        var adm = await R4Pm.PartsUserAsync(fx, c, "ADM", "k51life");
        var sup = await R4Pm.PartsUserAsync(fx, c, "SUP", "k51lifesup", c.Site);
        var anchor = T.AddDays(-100);
        var view = await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(anchor), lead: 14));
        var (pm, instance) = (R1b.Id(view), InstanceId(view));

        await R1b.OkAsync(await R2Pm.SuspendAsync(adm.Client, pm), "suspend");

        var suspended = Assert.Single(R4Pm.Suspended(pm));
        Assert.Contains(instance, suspended.InstanceIds);
        Assert.Equal("manual", suspended.Cause);

        await R2Pm.BackdateInstancesAsync(fx, pm, anchor.AddMonths(1));
        await R1b.OkAsync(await R2Pm.ResumeAsync(sup.Client, pm), "resume");

        var moved = Assert.Single(R4Pm.Rescheduled(pm));
        Assert.Equal(instance, moved.InstanceId);
        Assert.Equal(anchor.AddMonths(1), moved.OldDue);
        Assert.Equal(R2Pm.NextMonthly(anchor, T), moved.NewDue);
        Assert.Contains("resum", moved.Cause, StringComparison.OrdinalIgnoreCase);

        await R1b.OkAsync(await R2Pm.RetireAsync(adm.Client, pm), "retire");

        var retired = Assert.Single(R4Pm.Retired(pm));
        Assert.Contains(instance, retired.InstanceIds);

        var asset = await NewAssetAsync(c);
        var auto = R1b.Id(await ActivateAsync(fx, c, Body(c, asset, R2Pm.Monthly(T.AddDays(40)), lead: 14)));
        var reason = await fx.ListValueAsync(c.Org, "Out-of-service reason", "breakdown");
        await R1b.OkAsync(await c.Admin.PostAsync($"/api/v1/assets/{asset}/status",
            new { status = "out_of_service", reasonValueId = reason, rowVersion = await R4Assets.RowVersionAsync(c.Admin, asset) }), "asset out of service");

        await R4Pm.SweepAsync(c.Org);

        var autoSuspended = Assert.Single(R4Pm.Suspended(auto));
        Assert.Equal("asset_status", autoSuspended.Cause);
    }

    // ============================================================================ K52 parent and exclusion roll on the API

    [Fact] // K52 / PMS-08 / PLN-08: a child saved with parentPmScheduleId (same asset) and exclusionRoll back reads both back (parentPmNumber too) and stores them; omitted roll defaults to forward; a child on one asset of a class parent is a valid subset; on an Active child, clearing the parent is an ordinary edit (200, edited audited, no proposal)
    public async Task K52_GivenValidParentAndRoll_WhenSaved_ThenReadBackAndStored()
    {
        var c = await CtxAsync(fx, "r4r4-k52-valid");
        var asset = await NewAssetAsync(c);
        var parent = await R2Pm.CreateOkAsync(c.Admin, Body(c, asset, R2Pm.Monthly(T.AddDays(5)), lead: 14));
        var parentId = R1b.Id(parent);
        var childBody = Body(c, asset, R2Pm.Cal(3, "months", "fixed", T.AddDays(5)), lead: 14);
        childBody["parentPmScheduleId"] = parentId;
        childBody["exclusionRoll"] = PmExclusionRolls.Back;

        var child = await R2Pm.CreateOkAsync(c.Admin, childBody);

        Assert.Equal(parentId.ToString(), (string?)child["parentPmScheduleId"]);
        Assert.Equal((string?)parent["number"], (string?)child["parentPmNumber"]);
        Assert.Equal(PmExclusionRolls.Back, (string?)child["exclusionRoll"]);
        var row = await R2Pm.PmRowAsync(fx, c.Org, R1b.Id(child));
        Assert.Equal(parentId.ToString(), S(row, "parent_pm_schedule_id"));
        Assert.Equal(PmExclusionRolls.Back, S(row, "exclusion_roll"));

        var plain = await R2Pm.CreateOkAsync(c.Admin, Body(c, asset, R2Pm.Monthly(T.AddDays(7)), lead: 14));
        Assert.Equal(PmExclusionRolls.Forward, (string?)plain["exclusionRoll"]);
        Assert.Null(plain["parentPmScheduleId"]);

        var (cls, members) = await R2Pm.ClassWithAssetsAsync(fx, c, 2, c.X.S.Room1);
        var classBody = R2Pm.Input(c, targets: [R2Pm.ClassTarget(cls, c.Site)], triggers: [R2Pm.Trigger(R2Pm.Monthly(T.AddDays(5)))]);
        var classParent = R1b.Id(await R2Pm.CreateOkAsync(c.Admin, classBody));
        var subsetBody = Body(c, members[0], R2Pm.Cal(2, "months", "fixed", T.AddDays(5)), lead: 14);
        subsetBody["parentPmScheduleId"] = classParent;
        var subset = await R2Pm.CreateOkAsync(c.Admin, subsetBody);
        Assert.Equal(classParent.ToString(), (string?)subset["parentPmScheduleId"]);

        var active = await R2Pm.ActivateOkAsync(c.Admin, R1b.Id(child));
        var version = (int)active["version"]!;
        var edited = await R1b.OkAsync(await R2Pm.EditAsync(c.Admin, R1b.Id(child), i => { i["parentPmScheduleId"] = null; i["exclusionRoll"] = PmExclusionRolls.None; }), "clear parent");
        Assert.Null(edited["parentPmScheduleId"]);
        Assert.Equal(PmExclusionRolls.None, (string?)edited["exclusionRoll"]);
        Assert.Equal(version, (int)edited["version"]!);
        Assert.Equal(0L, await R2Pm.ProposalRowsAsync(fx, c.Org, R1b.Id(child)));
        Assert.True(await R2Pm.AuditAsync(fx, c.Org, SchedulingEvents.PmEdited, R1b.Id(child)) >= 1);
    }

    [Fact] // K52 negative: 422 on parentPmScheduleId for a regulated parent, a regulated child, itself, a cycle (A under B under A), a child whose asset is not in the parent's targets, a retired parent, an unknown id and another organization's PM; 422 on exclusionRoll for a value outside forward/back/none; nothing saved
    public async Task K52_GivenInvalidParentOrRoll_WhenSaved_Then422AndNothingStored()
    {
        var c = await CtxAsync(fx, "r4r4-k52-invalid");
        var asset = await NewAssetAsync(c);
        var otherAsset = await NewAssetAsync(c);
        var parent = R1b.Id(await R2Pm.CreateOkAsync(c.Admin, Body(c, asset, R2Pm.Monthly(T.AddDays(5)), lead: 14)));
        var regulatedParent = R1b.Id(await R2Pm.CreateOkAsync(c.Admin, Body(c, asset, R2Pm.Monthly(T.AddDays(5)), lead: 14, regulated: true)));
        var retiredParent = R1b.Id(await R2Pm.ActiveAsync(c, Body(c, asset, R2Pm.Monthly(T.AddDays(5)), lead: 14)));
        await R1b.OkAsync(await R2Pm.RetireAsync(c.Admin, retiredParent), "retire the would-be parent");
        var other = await CtxAsync(fx, "r4r4-k52-invalid-b");
        var foreign = R1b.Id(await R2Pm.CreateOkAsync(other.Admin, Body(other, await NewAssetAsync(other), R2Pm.Monthly(T.AddDays(5)), lead: 14)));

        async Task RefusedAsync(string what, Dictionary<string, object?> body, string field = "parentPmScheduleId")
        {
            var name = (string)body["name"]!;
            await R1b.FieldErrorAsync(await R2Pm.CreateAsync(c.Admin, body), what, field);
            Assert.Equal(0L, await R2Pm.PmRowsByNameAsync(fx, c.Org, name));
        }

        Dictionary<string, object?> Child(Guid? parentId, Guid? on = null, bool regulated = false)
        {
            var b = Body(c, on ?? asset, R2Pm.Cal(3, "months", "fixed", T.AddDays(5)), lead: 14, regulated: regulated);
            b["parentPmScheduleId"] = parentId;
            return b;
        }

        await RefusedAsync("regulated parent", Child(regulatedParent));
        await RefusedAsync("regulated child", Child(parent, regulated: true));
        await RefusedAsync("asset outside the parent's targets", Child(parent, on: otherAsset));
        await RefusedAsync("retired parent", Child(retiredParent));
        await RefusedAsync("unknown parent", Child(R3.NewId()));
        await RefusedAsync("another organization's PM", Child(foreign));
        var badRoll = Child(null);
        badRoll["exclusionRoll"] = "sideways";
        await RefusedAsync("unknown exclusion roll", badRoll, "exclusionRoll");

        var a = R1b.Id(await R2Pm.CreateOkAsync(c.Admin, Child(parent)));
        await R1b.FieldErrorAsync(await R2Pm.EditAsync(c.Admin, a, i => i["parentPmScheduleId"] = a), "itself as parent", "parentPmScheduleId");
        await R1b.FieldErrorAsync(await R2Pm.EditAsync(c.Admin, parent, i => i["parentPmScheduleId"] = a), "a cycle (parent under its own child)", "parentPmScheduleId");
        Assert.Null((await R2Pm.PmRowAsync(fx, c.Org, parent))["parent_pm_schedule_id"]);
        Assert.Equal(parent.ToString(), S(await R2Pm.PmRowAsync(fx, c.Org, a), "parent_pm_schedule_id"));
    }

    // ============================================================================ K53 skipped task group (PMS-08 AC3)

    /// <summary>A monthly parent and a quarterly child (own job plan) nested through the API on one asset, both due in 5 days, swept: the one order and the child's consolidated cycle.</summary>
    private async Task<(Guid Parent, Guid Child, Guid ParentInstance, Guid ChildInstance, Guid Wo, Guid ChildCycle, Guid ParentCycle, Guid ChildPlan, DateOnly Due)> NestedAsync(R2Pm.Ctx c)
    {
        var asset = await NewAssetAsync(c);
        var due = T.AddDays(5);
        var childPlan = await JobPlanAsync(c, "Quarterly lubrication");
        var parentView = await ActivateAsync(fx, c, Body(c, asset, R2Pm.Monthly(due), lead: 14));
        var childBody = Body(c, asset, R2Pm.Cal(3, "months", "fixed", due), lead: 14, jobPlan: childPlan);
        childBody["parentPmScheduleId"] = R1b.Id(parentView);
        var childView = await ActivateAsync(fx, c, childBody);
        await R4Pm.SweepAsync(c.Org);
        var wo = Gid(Assert.Single(await OrdersOnAssetAsync(fx, c.Org, asset)), "id");
        var childCycle = Assert.Single(await CyclesAsync(fx, c.Org, R1b.Id(childView)));
        Assert.Equal(PmCycleOutcomes.Consolidated, S(childCycle, "outcome"));
        var parentCycle = Gid(Assert.Single(await CyclesAsync(fx, c.Org, R1b.Id(parentView))), "id");
        return (R1b.Id(parentView), R1b.Id(childView), InstanceId(parentView), InstanceId(childView), wo, Gid(childCycle, "id"), parentCycle, childPlan, due);
    }

    [Fact] // PMS-08-AC3 / K53: a Planner skips the child's task group with a reason: the child cycle is skipped (cancel_cause skipped_group, reason kept), the child's next due is UNCHANGED, pminstance.skipped audited with group true; the parent order keeps the group's steps and stays live; completing the parent order advances the parent only
    public async Task PMS08_AC3_GivenChildConsolidatedIntoParentOrder_WhenTaskGroupSkipped_ThenChildSkippedNextDueUnchangedParentAdvances()
    {
        var c = await CtxAsync(fx, "r4r4-k53-group");
        var n = await NestedAsync(c);
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "k53pln", c.Site);

        await R1b.OkAsync(await R4Pm.SkipGroupAsync(planner.Client, n.ChildCycle, "Lubrication done last week on a breakdown job (synthetic)"), "skip task group");

        var child = Assert.Single(await CyclesAsync(fx, c.Org, n.Child));
        Assert.Equal(PmCycleOutcomes.Skipped, S(child, "outcome"));
        Assert.Equal(PmCancelCauses.SkippedGroup, S(child, "cancel_cause"));
        Assert.Equal("Lubrication done last week on a breakdown job (synthetic)", S(child, "skip_reason"));
        Assert.Equal(n.Due, D(await InstanceRowAsync(fx, c.Org, n.ChildInstance), "next_due_local_date"));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceSkipped, n.Child));
        Assert.Matches(new Regex("\"group\"\\s*:\\s*true"), await AuditTextAsync(fx, c.Org, SchedulingEvents.InstanceSkipped, n.Child));
        Assert.Equal(2L, await StepsFromTemplateAsync(fx, c.Org, n.Wo, n.ChildPlan));
        Assert.NotEqual("cancelled", await fx.DbStatusAsync(c.Org, n.Wo));

        await CompleteOkAsync(c.Admin, n.Wo);

        Assert.Equal(n.Due.AddMonths(1), D(await InstanceRowAsync(fx, c.Org, n.ParentInstance), "next_due_local_date"));
        Assert.Equal(n.Due, D(await InstanceRowAsync(fx, c.Org, n.ChildInstance), "next_due_local_date"));
        Assert.Equal(PmCycleOutcomes.Skipped, S(Assert.Single(await CyclesAsync(fx, c.Org, n.Child)), "outcome"));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceCompleted, n.Child));
    }

    [Fact] // PMS-08-AC3 / K53 negative: missing or blank reason 422 reason; a view-only Auditor 403; the PARENT's cycle (not a consolidated child) 409 pm_invalid_transition; a Planner of the other site, another organization and an unknown cycle id 404; the child cycle stays consolidated
    public async Task PMS08_AC3_GivenSkipGroupRefusals_WhenAsked_ThenReasonPermissionStateAndScopeChecked()
    {
        var c = await CtxAsync(fx, "r4r4-k53-group-neg");
        var n = await NestedAsync(c);
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "k53negpln", c.Site);
        var auditor = await R2Pm.UserAsync(fx, c, "AUD", "k53negaud", c.Site);
        var elsewhere = await R2Pm.UserAsync(fx, c, "PLN", "k53negsite", c.Site2);
        var other = await CtxAsync(fx, "r4r4-k53-group-neg-b");

        await R1b.FieldErrorAsync(await R4Pm.SkipGroupAsync(planner.Client, n.ChildCycle, null), "skip group without a reason", "reason");
        await R1b.FieldErrorAsync(await R4Pm.SkipGroupAsync(planner.Client, n.ChildCycle, "   "), "skip group with a blank reason", "reason");
        await R2Pm.ForbiddenAsync(await R4Pm.SkipGroupAsync(auditor.Client, n.ChildCycle, "No time (synthetic)"), "view-only skip group");
        await R1b.CodeAsync(await R4Pm.SkipGroupAsync(planner.Client, n.ParentCycle, "Not a group (synthetic)"), HttpStatusCode.Conflict, SchedulingCodes.InvalidTransition,
            "skip group on the parent's own cycle");
        await R2Pm.NotFoundAsync(await R4Pm.SkipGroupAsync(elsewhere.Client, n.ChildCycle, "Other site (synthetic)"), "other site skip group");
        await R2Pm.NotFoundAsync(await R4Pm.SkipGroupAsync(other.Admin, n.ChildCycle, "Other org (synthetic)"), "other organization skip group");
        await R2Pm.NotFoundAsync(await R4Pm.SkipGroupAsync(planner.Client, R3.NewId(), "Unknown (synthetic)"), "unknown cycle");

        Assert.Equal(PmCycleOutcomes.Consolidated, S(Assert.Single(await CyclesAsync(fx, c.Org, n.Child)), "outcome"));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceSkipped, n.Child));
    }

    // ============================================================================ K54 resume gap rows (PMS-14 AC3)

    [Fact] // PMS-14-AC3 / K54: a fixed monthly PM suspended over three of its dues resumes: one pm_cycle row per skipped due with outcome suspended_excluded, source resume, no order, keyed on each due; next due = the next anchor on or after the resume date; a sweep after the resume adds nothing for those keys
    public async Task PMS14_AC3_GivenSuspendedOverThreeDues_WhenResumed_ThenThreeSuspendedExcludedRowsAndNoOrders()
    {
        var c = await CtxAsync(fx, "r4r4-k54-gap");
        var sup = await R2Pm.UserAsync(fx, c, "SUP", "k54sup", c.Site);
        var anchor = T.AddDays(-100);
        var pm = R1b.Id(await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(anchor), lead: 14)));
        await R1b.OkAsync(await R2Pm.SuspendAsync(c.Admin, pm), "suspend");
        var firstMissed = anchor.AddMonths(1);
        Assert.True(await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.pm_instance SET next_due_local_date = @d, effective_due_local_date = @d, suspended_at = @s WHERE pm_schedule_id = @p
            """, ("d", firstMissed), ("s", At(Chicago, firstMissed.AddDays(-5), 12).ToUniversalTime()), ("p", pm)) > 0); // set-up (L5)
        var expected = Enumerable.Range(1, 12).Select(k => anchor.AddMonths(k)).Where(d => d < T).ToArray();
        Assert.Equal(3, expected.Length);

        await R1b.OkAsync(await R2Pm.ResumeAsync(sup.Client, pm), "resume");

        var cycles = await CyclesAsync(fx, c.Org, pm);
        Assert.Equal(expected.Select(R1b.Day).ToArray(), cycles.Select(x => S(x, "cycle_key")!).Order(StringComparer.Ordinal).ToArray());
        Assert.All(cycles, x =>
        {
            Assert.Equal(PmCycleOutcomes.SuspendedExcluded, S(x, "outcome"));
            Assert.Equal("resume", S(x, "source"));
            Assert.Null(x["work_order_id"]);
        });
        Assert.Empty(await OrdersAsync(fx, c.Org, pm));
        Assert.Equal(R2Pm.NextMonthly(anchor, T), D(Assert.Single(await InstancesAsync(fx, c.Org, pm)), "next_due_local_date"));

        await SweepAsync(c.Org);

        Assert.Equal(3, (await CyclesAsync(fx, c.Org, pm)).Length);
        Assert.Empty(await OrdersAsync(fx, c.Org, pm));
    }

    // ============================================================================ K55 change notice (PMS-13 AC6)

    [Fact] // PMS-13-AC6 / K55: a PM with an open generated order assigned to a team: a non-regulated edit gives each team member with work_orders.view at the site ONE pm_change_notice (a member limited to the other site gets none); a regulated proposal approved by another person gives one more; deciding it again (409) adds nothing
    public async Task PMS13_AC6_GivenOpenGeneratedOrders_WhenChangeAppliedOrApproved_ThenOneChangeNoticePerAssigneePerChange()
    {
        var c = await CtxAsync(fx, "r4r4-k55-notice");
        var tech = await R2Pm.UserAsync(fx, c, "TEC", "k55tec", c.Site);
        var away = await R2Pm.UserAsync(fx, c, "TEC", "k55away", c.Site2);
        var team = await Rb.TeamAsync(c.Admin, "PM crew", c.Site, tech.Id, away.Id); // Developer data fix (R4): the Run 1 team API needs the team's site
        var plain = R1b.Id(await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(5)), lead: 14, team: team)));
        var regulated = R1b.Id(await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(5)), lead: 14, team: team, regulated: true)));
        await SweepAsync(c.Org);
        Assert.Single(await OrdersAsync(fx, c.Org, plain));
        Assert.Single(await OrdersAsync(fx, c.Org, regulated));

        await R1b.OkAsync(await R2Pm.EditAsync(c.Admin, plain, i => i["estimatedHours"] = 2.5m), "non-regulated edit");

        Assert.Single(await NotificationsAsync(fx, c.Org, tech.Id, "pm_change_notice"));
        Assert.Empty(await NotificationsAsync(fx, c.Org, away.Id, "pm_change_notice"));

        var proposal = R1b.Id(await R2Pm.ProposeOkAsync(c.Admin, regulated, i => i["hardMaxValue"] = 13));
        var admin2 = await R2Pm.Admin2Async(fx, c);
        await R1b.OkAsync(await R2Pm.DecideAsync(admin2, proposal, true), "approve");

        Assert.Equal(2, (await NotificationsAsync(fx, c.Org, tech.Id, "pm_change_notice")).Length);

        Assert.Equal(HttpStatusCode.Conflict, (await R2Pm.DecideAsync(admin2, proposal, true)).StatusCode);
        Assert.Equal(2, (await NotificationsAsync(fx, c.Org, tech.Id, "pm_change_notice")).Length);
        Assert.Empty(await NotificationsAsync(fx, c.Org, away.Id, "pm_change_notice"));
    }

    // ============================================================================ K56 scale (PMS-09 AC1)

    [Fact] // PMS-09-AC1 / K56 / spec 7.8: a class PM over 200 assets (set-up rows): one sweep makes 200 independent orders (within generation_cap_per_cycle), a second sweep makes none; completing 2 orders advances only those 2 instances
    public async Task PMS09_AC1_GivenClassOf200Assets_WhenSwept_Then200OrdersOnceAndEachCompletesIndependently()
    {
        var c = await CtxAsync(fx, "r4r4-k56-scale");
        var cap = await R4Pm.RuleIntAsync(fx, c.Org, PmRuleKeys.GenerationCapPerCycle);
        Assert.True(cap >= 200, $"generation_cap_per_cycle {cap} admits 200 orders in one sweep");
        var cls = await fx.ClassAsync(c.Org, R2Pm.Unique("Scale class"));
        var stamp = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        for (var i = 0; i < 200; i++) await fx.AssetAsync(c.Org, cls, c.X.S.Room1, $"SC-{stamp}-{i:D3}");
        var due = T.AddDays(5);
        var body = R2Pm.Input(c, targets: [R2Pm.ClassTarget(cls, c.Site)], triggers: [R2Pm.Trigger(R2Pm.Monthly(due))]);
        body["leadTimeDays"] = 14;
        var pm = R1b.Id(await R2Pm.ActiveAsync(c, body));

        await R4Pm.SweepAsync(c.Org);

        var orders = await OrdersAsync(fx, c.Org, pm);
        Assert.Equal(200, orders.Length);
        Assert.Equal(200, orders.Select(o => S(o, "pm_cycle_id")).Distinct().Count());

        var second = await R4Pm.SweepAsync(c.Org);

        Assert.Equal(200, (await OrdersAsync(fx, c.Org, pm)).Length);
        if (second is not null) Assert.Equal(0, second.Generated);
        var done = orders.Take(2).Select(o => Gid(o, "id")).ToArray();
        foreach (var wo in done) await CompleteOkAsync(c.Admin, wo);
        var instances = await InstancesAsync(fx, c.Org, pm);
        var cycles = await CyclesAsync(fx, c.Org, pm);
        var doneInstances = cycles.Where(x => done.Select(d => d.ToString()).Contains(S(x, "work_order_id") ?? string.Empty)).Select(x => S(x, "instance_id")).ToHashSet();
        Assert.Equal(2, doneInstances.Count);
        Assert.All(instances.Where(i => doneInstances.Contains(S(i, "id"))), i => Assert.Equal(due.AddMonths(1), D(i, "next_due_local_date")));
        Assert.All(instances.Where(i => !doneInstances.Contains(S(i, "id"))), i => Assert.Equal(due, D(i, "next_due_local_date")));
    }
}
