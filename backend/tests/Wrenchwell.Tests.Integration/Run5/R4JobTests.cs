using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R4, the worker jobs, reminders and the expected date (INV-10-AC7, INV-15-AC14, INV-01 shelf life, INV-30-AC6, INV-28-AC1, INV-16-AC4;
/// r4_design.md K232, K235-K237): the balance check (job and GET /inventory/consistency) reports drift and never rewrites a balance; the daily
/// sweep flags aged reservations without releasing them, once; stock_expiring and calibration_due reminders ride the PMS-22 job and dedupe
/// on a second run; the count plan job plans one sheet per (storeroom, tier, period key) at period start, idempotent and under the per-org
/// lock; availability rows carry onOrderExpected. Jobs are found by name (Q28); the PMS-22 job runs through R3Pm.RemindAsync at 09:00 Chicago.
/// Each job test owns its organization. Red until R4 exists.
/// </summary>
public sealed class R4JobTests(TestDatabase fx)
{
    private static DateOnly T => R3Pm.TodayIn(R1b.Chicago);

    /// <summary>
    /// Gate 4 (F1): the reminder run's moment. 09:00 Chicago today, unless that is already past: the recipients' role assignments are
    /// effective from when the test created them, so a job clock set back to 09:00 after that would see nobody holding a verb yet (the
    /// test was red after 09:00 Chicago only). The stock_lot and calibration_record sources do not depend on the hour.
    /// </summary>
    private static DateTimeOffset RemindAt()
    {
        var morning = R3Pm.Morning(T);
        var soon = DateTimeOffset.UtcNow.AddMinutes(1);
        return morning > soon ? morning : soon;
    }

    [Fact] // INV-10-AC7 / K235: a stock_balance changed directly (drift 7 vs ledger 5): GET /inventory/consistency reports the part, both figures; the job notifies administrators; neither rewrites the balance or posts a ledger row; a user without inventory.administer is 403
    public async Task INV10_AC7_GivenDrift_WhenCheckedOnDemandAndByJob_ThenReportedNeverRewritten()
    {
        var x = await CtxAsync(fx, "r4-balance");
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each, 2m);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.stock_balance SET on_hand = 7 WHERE part_id = @p AND bin_id = @b", ("p", part), ("b", main));
        var viewer = await x.RoleUserAsync(fx, "r4consview", "inventory.view", "inventory.edit");

        var report = await OkAsync(await x.Admin.GetAsync(Consistency), "consistency");
        var row = Items(report["mismatches"]).Single(m => S(m, "partId") == part.ToString());
        Assert.Equal(7m, Num(row, "balance"));
        Assert.Equal(5m, Num(row, "ledgerSum"));
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync(Consistency)).StatusCode);

        await RunJobAsync(fx, BalanceCheckJob, x.Org);

        Assert.True(await NoticesAsync(fx, x.Org, "balance_mismatch") >= 1, "administrators are notified of the mismatch");
        Assert.Equal(7m, await OnHandAsync(fx, x.Org, part, main));
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, part));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.stock_balance SET on_hand = 5 WHERE part_id = @p AND bin_id = @b", ("p", part), ("b", main));
        Assert.DoesNotContain(Items((await OkAsync(await x.Admin.GetAsync(Consistency), "consistency again"))["mismatches"]), m => S(m, "partId") == part.ToString());
    }

    [Fact] // INV-15-AC14 / K236: an Active reservation older than reservation_aging_days is flagged_aged once by the daily sweep; it still counts as reserved; nothing is released; the second run writes nothing new
    public async Task INV15_AC14_GivenOldReservation_WhenSweptTwice_ThenFlaggedOnceNotReleased()
    {
        var w = await WoAsync(fx, "r4-aging");
        var (part, room, _) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, room, reserve: true);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.stock_reservation SET created_at = now() - interval '40 days', state_changed_at = now() - interval '40 days' WHERE work_order_part_line_id = @l", ("l", line));
        var seq = await MaxSeqAsync(fx, w.Org);

        await RunJobAsync(fx, DailySweepJob, w.Org);
        await RunJobAsync(fx, DailySweepJob, w.Org);

        var r = Assert.Single(await ReservationsAsync(fx, w.Org, line));
        Assert.Equal("flagged_aged", S(r, "state"));
        Assert.Equal(2m, await HeldAsync(fx, w.Org, part, room));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, ReservationAgedEv, seq));
        Assert.Equal(0L, await AuditSinceAsync(fx, w.Org, ReservationReleased, seq));
    }

    [Fact] // INV-01 shelf life / K236: a lot received expiring in 5 days gives stock_expiring reminders through the PMS-22 job (item type stock_lot); a second run creates none
    public async Task INV01_ShelfLife_GivenExpiringLot_WhenReminderJobRunsTwice_ThenOneSetOfReminders()
    {
        var c = await R3Pm.CtxAsync(fx, "r5r4-expiring");
        var inv = await ForWoAsync(fx, c.X);
        var part = await PartAsync(inv);
        var (_, main) = await StoreroomAsync(fx, inv, c.Site);
        var body = ReceiveBody(part, main, 4m, inv.Each, 2m);
        body["expiresOn"] = Day(T.AddDays(5));
        await StatusAsync(await ReceiveAsync(inv.Admin, body), HttpStatusCode.Created, "receive a lot with an expiry date");

        await R3Pm.RemindAsync(c.Org, RemindAt());
        var first = await NoticesAsync(fx, c.Org, "stock_expiring");
        await R3Pm.RemindAsync(c.Org, RemindAt());

        Assert.True(first >= 1, "a stock_expiring notice is sent");
        Assert.Equal(first, await NoticesAsync(fx, c.Org, "stock_expiring"));
        Assert.True(await fx.CountAsync(c.Org, "SELECT count(*) FROM app.reminder_log WHERE item_type = 'stock_lot'") >= 1, "the reminder is logged for the lot");
    }

    [Fact] // INV-30-AC6 / K236: an approved pass with next due in 14 days gives calibration_due reminders through the PMS-22 job (item type calibration_record); a second run creates none
    public async Task INV30_AC6_GivenNextDueInFourteenDays_WhenReminderJobRunsTwice_ThenOneSetOfReminders()
    {
        var c = await R3Pm.CtxAsync(fx, "r5r4-caldue");
        var inv = await ForWoAsync(fx, c.X);
        var asset = await R3Pm.NewAssetAsync(c);
        await OkAsync(await SetInstrumentAsync(c.Admin, asset), "flag");
        var performer = await inv.RoleUserAsync(fx, "calduep", "inventory.view", "inventory.create");
        var rec = Id(await RecordCalOkAsync(c.Admin, CalBody(asset, performer.Id, T, T.AddDays(14), points: CalPoint(10.01m))));
        await OkAsync(await ApproveCalAsync(inv.Admin2, rec), "approve");

        await R3Pm.RemindAsync(c.Org, RemindAt());
        var first = await NoticesAsync(fx, c.Org, "calibration_due");
        await R3Pm.RemindAsync(c.Org, RemindAt());

        Assert.True(first >= 1, "a calibration_due notice is sent");
        Assert.Equal(first, await NoticesAsync(fx, c.Org, "calibration_due"));
        Assert.True(await fx.CountAsync(c.Org, "SELECT count(*) FROM app.reminder_log WHERE item_type = 'calibration_record'") >= 1, "the reminder is logged for the record");
    }

    [Fact] // INV-28-AC1 / K232: at the start of next month the count plan job plans ONE Planned tier A sheet for the storeroom (period key A:..., not by a person, count.planned audited); a second run and two concurrent runs plan no other
    public async Task INV28_AC1_GivenTierAPart_WhenCountPlanJobRunsAtPeriodStart_ThenOneSheetIdempotent()
    {
        var c = await R3Pm.CtxAsync(fx, "r5r4-countplan");
        var inv = await ForWoAsync(fx, c.X);
        var part = await PartAsync(inv);
        await OkAsync(await EditPartAsync(inv.Admin, part, b => b["countTier"] = "A"), "tier A");
        var (room, main) = await StoreroomAsync(fx, inv, c.Site);
        await ReceiveOkAsync(inv.Admin, part, main, 3m, inv.Each, 2m);
        var next = T.AddMonths(1);
        var at = R3Pm.Morning(new DateOnly(next.Year, next.Month, 1));
        var seq = await MaxSeqAsync(fx, c.Org);

        await RunJobAsync(fx, CountPlanJob, c.Org, at);
        await RunJobAsync(fx, CountPlanJob, c.Org, at);
        await RunJobsAsync(fx, CountPlanJob, c.Org, at, 2);

        var sheets = await fx.AsAppAsync(c.Org, cn => Sql.RowsAsync(cn,
            "SELECT state || '|' || coalesce(period_key, '') || '|' || coalesce(planned_actor_kind, '') FROM app.count_sheet WHERE storeroom_id = @r AND tier = 'A'", ("r", room)));
        var sheet = Assert.Single(sheets).Split('|');
        Assert.Equal("planned", sheet[0]);
        Assert.StartsWith("A:", sheet[1], StringComparison.Ordinal);
        Assert.NotEqual("human", sheet[2]);
        Assert.True(await AuditSinceAsync(fx, c.Org, CountPlannedEv, seq) >= 1);
    }

    [Fact] // INV-16-AC4 / K237: an availability row carries onOrderExpected = the Sent PO line's expected date; a part with nothing on order carries none
    public async Task INV16_AC4_GivenSentPo_WhenAvailabilityRead_ThenOnOrderExpectedDate()
    {
        var x = await CtxAsync(fx, "r4-expected");
        var part = await PartAsync(x);
        var idle = await PartAsync(x);
        var store = await StoreroomAsync(fx, x, x.SiteA);
        await PoChainAsync(fx, x, 4m, 3m, part, store);

        var rows = await fx.RunAsync(x.Org, sp => sp.GetRequiredService<IPartsAvailability>().ForPartsAsync(x.SiteA, [part, idle]));

        object? Expected(Guid p) => rows.Single(r => r.PartId == p).GetType().GetProperty("OnOrderExpected")?.GetValue(rows.Single(r => r.PartId == p));
        Assert.True(typeof(PartAvailabilityRow).GetProperty("OnOrderExpected") is not null, "PartAvailabilityRow carries OnOrderExpected (K237)");
        Assert.Equal(4m, rows.Single(r => r.PartId == part).OnOrder);
        Assert.Equal(Today.AddDays(20), Expected(part) as DateOnly?);
        Assert.Null(Expected(idle));
    }
}
