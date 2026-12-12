using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R6Q;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R6 PEN-47 (repeating timed entries inside one record, missed-entry reminder, addenda only after close; D6, SAF-47a/b), red first.
/// Contract: R6Support.cs T1, T8. Hot-work order HW-2231 at South (America/Chicago); 2026-03-10 runs on 2027-03-10 (CST, UTC-6); the DST case
/// (2026-03-08) runs on the change night of 2027 (2027-03-14). The closed-parent cases use a pack record parent (its closing status is the API path
/// that ends the plan) and a work order closed by superuser set-up (the database rule app.record_is_closed reads the parent's status). Isolation
/// (AC5) is in Run9R6IsolationTests. Synthetic data only.
/// </summary>
public sealed class R6TimedEntryTests(TestDatabase fx)
{
    private const string WoKind = "work_order";
    private const string PackKind = "pack_record";

    private async Task<(R9Calc.Ctx X, Guid Wo, Guid Plan)> SetupAsync(string key, int slots = 4)
    {
        var x = await R2Pack.OrgAsync(fx, "r6t-" + key);
        Now = Mar(10, 12, 50);
        var site = await AssetAsync(fx, x, x.South, "Dock crane HW", "HW");
        var wo = await OrderOnAsync(fx, x, [site], title: "HW-2231 hot work at the west dock");
        var plan = await PlanOkAsync(x.AdminA, WoKind, wo, PlanBody(Mar(10, 13), 30, slots));
        return (x, wo, R9Calc.Id(plan));
    }

    [Fact] // PEN-47-AC1: a fire_watch plan from 13:00 local, 30 minutes, 4 slots, grace 5: slots due 13:30, 14:00, 14:30, 15:00; entries at 13:31, 14:02 and 14:29 are on_time with recorded_at the server time; slot 4 stays open
    public async Task PEN47_AC1_GivenPlan_WhenEntriesRecorded_ThenSlotsAndTimeliness()
    {
        var (x, wo, plan) = await SetupAsync("ac1");
        var view = PlanOf(await EntriesAsync(x.AdminA, WoKind, wo), plan);
        Assert.Equal(["13:30", "14:00", "14:30", "15:00"], R9Calc.Items(view["slots"]).Select(s => R9Calc.S(s, "dueLocal")!).ToArray());
        foreach (var (at, slot) in new[] { (Mar(10, 13, 31), 1), (Mar(10, 14, 2), 2), (Mar(10, 14, 29), 3) })
        {
            Now = at;
            var entry = await R9Calc.OkAsync(await EntryAsync(x.AdminA, WoKind, wo, plan, null), $"entry at {at:HH:mm}Z");
            Assert.Equal(slot, (int?)entry["slotNo"]);
            Assert.Equal("on_time", R9Calc.S(entry, "timeliness"));
            Assert.Equal(at, R5.At(entry["recordedAt"]));
        }

        Assert.Equal(["1|on_time|false", "2|on_time|false", "3|on_time|false"], await EntryRowsAsync(fx, x.Org, plan));
        var slots = R9Calc.Items(PlanOf(await EntriesAsync(x.AdminA, WoKind, wo), plan)["slots"]);
        Assert.Equal("open", R9Calc.S(slots.Single(s => (int?)s["slotNo"] == 4), "status"));
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, PlanStarted, plan));
        Assert.Equal(3L, await AuditNamingAsync(fx, x.Org, EntryRecorded, plan));
    }

    [Fact] // PEN-47-AC2: no entry for slot 4 by 15:05: the job at 15:06 claims timed_entry slot-4 (due 2027-03-10), notifies the South supervisor once and writes missed; at 15:10 nothing more; slot 4 recorded at 15:20 is late (never refused or backdated) and the plan completes
    public async Task PEN47_AC2_GivenMissedSlot_WhenJobRunsAndLateEntry_ThenOneReminderAndLate()
    {
        var (x, wo, plan) = await SetupAsync("ac2");
        var (sup, _) = await SupervisorAsync(fx, x, x.South);
        foreach (var at in new[] { Mar(10, 13, 31), Mar(10, 14, 2), Mar(10, 14, 29) })
        {
            Now = at;
            await R9Calc.OkAsync(await EntryAsync(x.AdminA, WoKind, wo, plan, null), "entry");
        }

        await TimedEntryJobAsync(x.Org, Mar(10, 15, 6));
        Assert.Equal(["slot-4|2027-03-10"], await ClaimsAsync(fx, x.Org, "timed_entry"));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, MissedNotice, sup));
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, EntryMissed, plan));
        await TimedEntryJobAsync(x.Org, Mar(10, 15, 10));
        Assert.Equal(["slot-4|2027-03-10"], await ClaimsAsync(fx, x.Org, "timed_entry"));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, MissedNotice, sup));
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, EntryMissed, plan));

        Now = Mar(10, 15, 20);
        var late = await R9Calc.OkAsync(await EntryAsync(x.AdminA, WoKind, wo, plan, 4), "slot 4 late");
        Assert.Equal("late", R9Calc.S(late, "timeliness"));
        Assert.Equal(Mar(10, 15, 20), R5.At(late["recordedAt"]));
        Assert.Equal("completed", await PlanStateAsync(fx, x.Org, plan));
    }

    [Fact] // PEN-47-AC2 boundary: an entry recorded exactly at due + grace (13:35) is on_time; one second later (13:35:01) on the next slot's equivalent is late
    public async Task PEN47_AC2_GivenGraceBoundary_WhenRecorded_ThenInclusiveOnTime()
    {
        var (x, wo, plan) = await SetupAsync("grace");
        Now = Mar(10, 13, 35);
        Assert.Equal("on_time", R9Calc.S(await R9Calc.OkAsync(await EntryAsync(x.AdminA, WoKind, wo, plan, 1), "slot 1 at 13:35"), "timeliness"));
        Now = Mar(10, 14, 5).AddSeconds(1);
        Assert.Equal("late", R9Calc.S(await R9Calc.OkAsync(await EntryAsync(x.AdminA, WoKind, wo, plan, 2), "slot 2 at 14:05:01"), "timeliness"));
    }

    [Fact] // PEN-47-AC3 (pack record parent): closed at 14:45 with slot 4 unmet the plan is ended_early; a normal entry after close is 422 record_closed_addendum_only, an addendum without a reason 422 addendum_reason_required, with the reason stored as an addendum and addended written; the record text is unchanged; an addendum on an open record is 422 record_open_no_addendum
    public async Task PEN47_AC3_GivenClosedRecord_WhenEntriesPosted_ThenAddendaOnly()
    {
        var x = await R2Pack.OrgAsync(fx, "r6t-ac3");
        Now = Mar(10, 12, 50);
        var log = await LogRecordAsync(x, x.South);
        var plan = R9Calc.Id(await PlanOkAsync(x.AdminA, PackKind, log, PlanBody(Mar(10, 13), 30, 4)));
        Now = Mar(10, 13, 31);
        await R9Calc.OkAsync(await EntryAsync(x.AdminA, PackKind, log, plan, 1), "slot 1");
        Now = Mar(10, 13, 40);
        await R9Calc.RefusedAsync(await AddendumAsync(x.AdminA, PackKind, log, plan, 2, "fire watch log sheet found, entry omitted from the system"), 422, OpenNoAddendum, null, "addendum while open");
        var before = (await R2Pack.GetAsync(x.AdminA, log))["fields"]!.ToJsonString();
        Now = Mar(10, 14, 45);
        await R2Pack.StatusOkAsync(x.AdminA, log, "closed");
        Assert.Equal("ended_early", await PlanStateAsync(fx, x.Org, plan));

        Now = Mar(10, 15, 10);
        await R9Calc.RefusedAsync(await EntryAsync(x.AdminA, PackKind, log, plan, 4), 422, ClosedAddendumOnly, ClosedText, "normal entry after close");
        await R9Calc.RefusedAsync(await AddendumAsync(x.AdminA, PackKind, log, plan, 4, null), 422, AddendumReasonRequired, AddendumReasonText, "addendum without a reason");
        await R9Calc.RefusedAsync(await AddendumAsync(x.AdminA, PackKind, log, plan, 4, "ok"), 422, AddendumReasonRequired, AddendumReasonText, "a reason under 3 characters");
        var added = await R9Calc.OkAsync(await AddendumAsync(x.AdminA, PackKind, log, plan, 4, "fire watch log sheet found, entry omitted from the system"), "addendum with a reason");
        Assert.Equal("true", R9Calc.S(added, "isAddendum"));
        Assert.Equal("fire watch log sheet found, entry omitted from the system", R9Calc.S(added, "addendumReason"));
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, EntryAddended, plan));
        Assert.Equal(before, (await R2Pack.GetAsync(x.AdminA, log))["fields"]!.ToJsonString());

        await TimedEntryJobAsync(x.Org, Mar(10, 15, 30)); // unmet slots of an ended plan are never reminded after close
        Assert.Empty(await ClaimsAsync(fx, x.Org, "timed_entry"));
    }

    [Fact] // PEN-47-AC3 (work order parent, HW-2231 closed): a normal entry is refused 422 record_closed_addendum_only; an addendum with a reason is accepted
    public async Task PEN47_AC3_GivenClosedWorkOrder_WhenEntryPosted_ThenAddendumOnly()
    {
        var (x, wo, plan) = await SetupAsync("ac3w");
        Now = Mar(10, 13, 31);
        await R9Calc.OkAsync(await EntryAsync(x.AdminA, WoKind, wo, plan, 1), "slot 1");
        await CloseBySqlAsync(fx, wo);
        Now = Mar(10, 15, 10);
        await R9Calc.RefusedAsync(await EntryAsync(x.AdminA, WoKind, wo, plan, 2), 422, ClosedAddendumOnly, ClosedText, "normal entry on a closed order");
        await R9Calc.OkAsync(await AddendumAsync(x.AdminA, WoKind, wo, plan, 2, "fire watch log sheet found, entry omitted from the system"), "addendum on a closed order");
        Assert.Equal(["1|on_time|false", "2|late|true"], await EntryRowsAsync(fx, x.Org, plan));
    }

    [Fact] // PEN-47-AC3 (database floor): a non-addendum row inserted as ww_app for a closed parent is refused by tg_record_timed_entry_guard (WW001); a row with is_addendum true and no reason is refused by ck_record_timed_entry_addendum
    public async Task PEN47_AC3_GivenClosedParent_WhenInsertedDirectly_ThenGuardRefuses()
    {
        var (x, wo, plan) = await SetupAsync("ac3db");
        Now = Mar(10, 13, 31);
        await R9Calc.OkAsync(await EntryAsync(x.AdminA, WoKind, wo, plan, 1), "slot 1");
        await CloseBySqlAsync(fx, wo);
        var sql = await R9Calc.InsertCopySqlAsync(fx, "record_timed_entry");
        var normal = await R9Calc.RowCopyAsync(fx, x.Org, "record_timed_entry", o => o["slot_no"] = 2);
        var ex = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, sql, ("j", normal)));
        Assert.True(ex is not null && (ex.SqlState == "WW001" || ex.MessageText.Contains("WW001", StringComparison.Ordinal)), $"a normal entry on a closed parent: WW001, got {ex?.SqlState} {ex?.MessageText}");
        var noReason = await R9Calc.RowCopyAsync(fx, x.Org, "record_timed_entry", o => { o["slot_no"] = 3; o["is_addendum"] = true; o["addendum_reason"] = null; });
        Assert.NotNull(await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, sql, ("j", noReason))));
    }

    [Fact] // PEN-47-AC4: a plan from 2027-03-14 01:30 Chicago (the clock jumps 02:00 to 03:00), 60 minutes, 2 slots: slot 1 due 03:30 CDT and slot 2 04:30, exactly 60 real minutes apart; no slot at the nonexistent 02:30
    public async Task PEN47_AC4_GivenDstNight_WhenSlotsComputed_ThenRealIntervals()
    {
        var x = await R2Pack.OrgAsync(fx, "r6t-ac4");
        Now = Chi(2027, 3, 14, 1);
        var log = await LogRecordAsync(x, x.South);
        var start = new DateTimeOffset(2027, 3, 14, 7, 30, 0, TimeSpan.Zero); // 01:30 CST
        var made = await PlanOkAsync(x.AdminA, PackKind, log, PlanBody(start, 60, 2));
        var slots = R9Calc.Items(made["slots"]);
        Assert.Equal(["03:30", "04:30"], slots.Select(s => R9Calc.S(s, "dueLocal")!).ToArray());
        Assert.Equal(start.AddMinutes(60), R5.At(slots[0]["dueAt"]));
        Assert.Equal(start.AddMinutes(120), R5.At(slots[1]["dueAt"]));
    }

    [Fact] // PEN-47-AC6: with records.timedentry.recorded refused no entry row exists; on success the event carries the plan, slot, actor and timeliness; the started plan wrote records.timedentryplan.started with the plan row
    public async Task PEN47_AC6_GivenAuditFailure_WhenEntryRecorded_ThenNoRow()
    {
        var (x, wo, plan) = await SetupAsync("ac6");
        Now = Mar(10, 13, 31);
        var failed = await R9Calc.WithAuditRefusedAsync(fx, x.Org, EntryRecorded, () => EntryAsync(x.AdminA, WoKind, wo, plan, null));
        Assert.False(failed.IsSuccessStatusCode, $"the entry fails with the audit refused: {(int)failed.StatusCode}");
        Assert.Empty(await EntryRowsAsync(fx, x.Org, plan));
        await R9Calc.OkAsync(await EntryAsync(x.AdminA, WoKind, wo, plan, null), "entry");
        var text = await AuditTextAsync(fx, x.Org, EntryRecorded, plan);
        Assert.Contains("on_time", text, StringComparison.Ordinal);
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, PlanStarted, plan));

        var title = "HW-2232 " + Hex(4);
        var asset = await AssetAsync(fx, x, x.South, "Dock crane HW2", "HW2");
        var wo2 = await OrderOnAsync(fx, x, [asset], title: title);
        var refusedPlan = await R9Calc.WithAuditRefusedAsync(fx, x.Org, PlanStarted, () => StartPlanAsync(x.AdminA, WoKind, wo2, PlanBody(Mar(10, 13), 30, 4)));
        Assert.False(refusedPlan.IsSuccessStatusCode);
        Assert.Equal(0L, await RowsAsync(fx, x.Org, "timed_entry_plan", "parent_id = @w", ("w", wo2)));
    }

    [Fact] // PEN-47-AC7: two devices submit slot 2 at once: one primary entry, the other 409 timed_entry_slot_taken with the stored entry; two Worker runs claim a missed slot once; a second running plan with the same key is 409 timed_plan_running
    public async Task PEN47_AC7_GivenConcurrency_WhenSlotAndJobsRace_ThenOneEachAnd409s()
    {
        var (x, wo, plan) = await SetupAsync("ac7");
        var (sup, _) = await SupervisorAsync(fx, x, x.South);
        Now = Mar(10, 13, 31);
        await R9Calc.OkAsync(await EntryAsync(x.AdminA, WoKind, wo, plan, 1), "slot 1");
        Now = Mar(10, 14, 1);
        var answers = await Task.WhenAll(EntryAsync(x.AdminA, WoKind, wo, plan, 2, "device A"), EntryAsync(x.AdminB, WoKind, wo, plan, 2, "device B"));
        Assert.Equal(1, answers.Count(r => r.IsSuccessStatusCode));
        var refused = answers.Single(r => !r.IsSuccessStatusCode);
        var body = await R9Calc.RefusedAsync(refused, 409, SlotTaken, null, "the second device");
        var stored = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.record_timed_entry WHERE plan_id = @p AND slot_no = 2", ("p", plan)));
        Assert.Contains(stored.ToString(), body, StringComparison.OrdinalIgnoreCase);

        await TimedEntryJobAsync(x.Org, Mar(10, 14, 40), times: 2); // slot 3 (due 14:30, grace to 14:35) missed
        Assert.Equal(["slot-3|2027-03-10"], await ClaimsAsync(fx, x.Org, "timed_entry"));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, MissedNotice, sup));

        await R9Calc.RefusedAsync(await StartPlanAsync(x.AdminA, WoKind, wo, PlanBody(Mar(10, 14, 40), 30, 2)), 409, PlanRunning, null, "a second running fire_watch plan");
        Assert.Equal(HttpStatusCode.Created, (await StartPlanAsync(x.AdminA, WoKind, wo, PlanBody(Mar(10, 14, 40), 30, 2, key: "gas_test"))).StatusCode);
    }

    [Fact] // PEN-47 validation: interval 0 and 1441, slot count 0 and 501, grace 121 are refused 422 and store nothing (CHECK ranges 1..1440, 1..500, 0..120)
    public async Task PEN47_GivenOutOfRangePlan_WhenStarted_Then422()
    {
        var x = await R2Pack.OrgAsync(fx, "r6t-val");
        Now = Mar(10, 12, 50);
        var log = await LogRecordAsync(x, x.South);
        foreach (var (interval, slots, grace) in new[] { (0, 4, 5), (1441, 4, 5), (30, 0, 5), (30, 501, 5), (30, 4, 121) })
            await R9Calc.RefusedAsync(await StartPlanAsync(x.AdminA, PackKind, log, PlanBody(Mar(10, 13), interval, slots, grace)), 422, null, null, $"interval {interval}, slots {slots}, grace {grace}");
        Assert.Equal(0L, await RowsAsync(fx, x.Org, "timed_entry_plan"));
        Assert.Equal(HttpStatusCode.Created, (await StartPlanAsync(x.AdminA, PackKind, log, PlanBody(Mar(10, 13), 1440, 500, 120))).StatusCode); // the upper bounds are accepted
    }
}
