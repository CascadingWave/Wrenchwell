using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 review fix round 2 (head 92c35e7; Runs/Run5/work/reviews/verify_92c35e7.md findings 1 and 4, called D1 and D4 by the Developer). Each
/// finding has a test that is red at 92c35e7 and green after the fix, plus a sibling-path test:
/// D1 a SCRAP-mode return (return row then scrap row) must not move the organization's moving average: scrapped goods never became usable
///    stock; a RESTOCK-mode return keeps the C6 weighted-average credit. Run 6 (CO-R6-1, K272, ruling 5.1) amends D1: the scrap leg of a
///    scrap-mode return books the RETURN's cost (not the current average), so the pair nets to zero; a manual scrap still books the average.
/// D4 GET /inventory/calibration is capped at 2000 rows for the screen (literal Take(2000) in CalibrationService.ListAsync; the export is not
///    capped there, it is refused above the export cap rule, so it is not tested here): failed / overdue instruments come first and survive the
///    cap. The bulk rows are approved pass records inserted as the superuser with triggers off (persisted fixture state the API would take
///    minutes to build), all on ONE instrument; the urgent instruments are made through the API.
/// Inv.Api is written qualified (a Wrenchwell.Tests.Integration.Api namespace exists). Synthetic data only.
/// </summary>
public sealed class RF2ReviewFixTests(TestDatabase fx)
{
    private static DateOnly T => R3Pm.TodayIn(R1b.Chicago);

    // ============================================================================ D1

    private Task<long> LedgerBalanceMismatchesAsync(Guid org, Guid part) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM (SELECT bin_id, sum(quantity_base) AS s FROM app.stock_transaction WHERE part_id = @p GROUP BY bin_id) t
            FULL JOIN (SELECT bin_id, on_hand FROM app.stock_balance WHERE part_id = @p) b ON b.bin_id = t.bin_id
            WHERE coalesce(t.s, 0) <> coalesce(b.on_hand, 0)
            """, ("p", part));

    private Task<string[]> KindRowsAsync(Guid org, Guid part, string kind) =>
        fx.AsAppAsync(org, async cn => (await Sql.RowsAsync(cn,
            "SELECT quantity_base::text || '|' || coalesce(unit_cost_usd::text, '') FROM app.stock_transaction WHERE part_id = @p AND kind = @k ORDER BY recorded_at", ("p", part), ("k", kind))).ToArray());

    private Task<decimal> PairSumAsync(Guid org, Guid part) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<decimal>(c,
            "SELECT coalesce(sum(quantity_base * unit_cost_usd), 0) FROM app.stock_transaction WHERE part_id = @p AND kind IN ('return', 'scrap')", ("p", part)));

    // D1 as amended in Run 6 (CO-R6-1-AC1, register entry K272, Overseer ruling 5.1): the scrap leg of a scrap-mode return is booked at the
    // RETURN's cost (the line's weighted average issued cost), not at the part's current average, so the pair nets to zero value and the work
    // order line credit (20.00) equals the scrap cost the ledger books; the moving average and the remaining stock value are untouched.
    // Arithmetic: receive 1 at 20 (avg 20), issue it to the order (line cost 20.00), receive 10 at 10 (avg (0 x 20 + 10 x 10) / 10 = 10.0000,
    // 10 units valued 100.00), return the unit in SCRAP mode: return +1 at 20.0000, scrap -1 at 20.0000 (sum 0), average 10.0000, on hand 10
    // valued 100.00, line cost 20.00 - 20.00 = 0.00; the ledger sum per bin equals stock_balance. Red on main 04482a9 (scrap row -1.0000|10.0000).
    [Fact]
    public async Task D1_GivenScrapModeReturn_WhenPosted_ThenAverageAndValuationUnchanged()
    {
        var w = await WoAsync(fx, "rf2-d1-scrap");
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 1m, cost: 20m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 1m, room);
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 1m), "issue 1 at 20");
        await ReceiveOkAsync(w.Admin, part, main, 10m, w.I.Each, 10m);
        Assert.Equal(10.0000m, await AverageCostAsync(fx, w.Org, part));

        await OkAsync(await ReturnAsync(w.Admin, wo, line, ReturnBody(1m, "scrap", main, reasonText: "Seal damaged on removal (QA)")), "return in scrap mode");

        var average = await AverageCostAsync(fx, w.Org, part);
        Assert.Equal(10.0000m, average);
        Assert.Equal(10m, await OnHandAsync(fx, w.Org, part, main));
        Assert.Equal(100.00m, decimal.Round(10m * average!.Value, 2, MidpointRounding.AwayFromZero));
        Assert.Equal(["1.0000|20.0000"], await KindRowsAsync(w.Org, part, "return"));
        Assert.Equal(["-1.0000|20.0000"], await KindRowsAsync(w.Org, part, "scrap"));
        Assert.Equal(0m, await PairSumAsync(w.Org, part));
        Assert.Equal(0.00m, Dec(await LineRowAsync(fx, w.Org, line), "line_cost_usd"));
        Assert.Equal(0L, await LedgerBalanceMismatchesAsync(w.Org, part));
    }

    // D1 sibling, Run 6 CO-R6-1-AC4 (partial scrap of a two-issue line). Arithmetic: stock 1 at 10 (avg 10), line of 2: issue 1 at 10, receive 1
    // at 20 (on hand 0 before it, so avg 20), issue 1 at 20 (line cost 30.00, weighted average issued cost 30.00 / 2 = 15.0000); receive 10 at 12
    // (on hand 0 before it, so avg 12.0000, the unrelated average). Scrap-return 1: return +1 at 15.0000 and scrap -1 at 15.0000 (the pair nets
    // 0 value and 0 quantity, so the average stays exactly 12.0000: (10 x 12 + 1 x 15 - 1 x 15) / 10 = 12), line cost 30.00 - 15.00 = 15.00.
    // Scrap-return the second: outstanding 1, line cost 15.00 -> 15.0000 again; the pair books +1 / -1 at 15.0000 and the line cost is 0.00.
    [Fact]
    public async Task D1_Sibling_GivenPartialScrapOfTwoIssueLine_WhenReturned_ThenPairAtWeightedIssuedCostAndAverageUnchanged()
    {
        var w = await WoAsync(fx, "rf2-d1-scrap-two");
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 1m, cost: 10m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, room);
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 1m), "issue 1 at 10");
        await ReceiveOkAsync(w.Admin, part, main, 1m, w.I.Each, 20m);
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 1m), "issue 1 at 20");
        await ReceiveOkAsync(w.Admin, part, main, 10m, w.I.Each, 12m);
        Assert.Equal(12.0000m, await AverageCostAsync(fx, w.Org, part));
        Assert.Equal(30.00m, Dec(await LineRowAsync(fx, w.Org, line), "line_cost_usd"));

        await OkAsync(await ReturnAsync(w.Admin, wo, line, ReturnBody(1m, "scrap", main, reasonText: "Bearing cracked on fitting (QA)")), "first scrap return");

        Assert.Equal(["1.0000|15.0000"], await KindRowsAsync(w.Org, part, "return"));
        Assert.Equal(["-1.0000|15.0000"], await KindRowsAsync(w.Org, part, "scrap"));
        Assert.Equal(12.0000m, await AverageCostAsync(fx, w.Org, part));
        Assert.Equal(15.00m, Dec(await LineRowAsync(fx, w.Org, line), "line_cost_usd"));
        Assert.Equal(10m, await OnHandAsync(fx, w.Org, part, main));

        await OkAsync(await ReturnAsync(w.Admin, wo, line, ReturnBody(1m, "scrap", main, reasonText: "Second bearing cracked too (QA)")), "second scrap return");

        Assert.Equal(["1.0000|15.0000", "1.0000|15.0000"], await KindRowsAsync(w.Org, part, "return"));
        Assert.Equal(["-1.0000|15.0000", "-1.0000|15.0000"], await KindRowsAsync(w.Org, part, "scrap"));
        Assert.Equal(12.0000m, await AverageCostAsync(fx, w.Org, part));
        Assert.Equal(0.00m, Dec(await LineRowAsync(fx, w.Org, line), "line_cost_usd"));
        Assert.Equal(0m, await PairSumAsync(w.Org, part));
        Assert.Equal(0L, await LedgerBalanceMismatchesAsync(w.Org, part));
    }

    // D1 sibling, Run 6 CO-R6-1-AC5 (manual scrap keeps the spec 7.5 rule): 5 on hand at 10 (avg 10.0000); a manual scrap of 1 through
    // POST /inventory/stock/scrap (StockService.ScrapAsync) books -1 at the current average 10.0000, and a second one whose body supplies
    // unitCostUsd 99 books at 10.0000 too (a supplied cost is ignored on the manual route); the average stays 10.0000; scrapped audited twice.
    [Fact]
    public async Task D1_Sibling_GivenManualScrap_WhenPosted_ThenBookedAtAverageAndSuppliedCostIgnored()
    {
        var x = await CtxAsync(fx, "rf2-d1-manual");
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each, 10m);
        var reason = await ReasonAsync(fx, x.Org);
        var seq = await MaxSeqAsync(fx, x.Org);

        await StatusAsync(await ScrapAsync(x.Admin, AdjustBody(part, main, 1m, x.Each, reason, "Dropped on the floor (QA)")), HttpStatusCode.Created, "manual scrap");
        var forged = AdjustBody(part, main, 1m, x.Each, reason, "Dropped again (QA)");
        forged["unitCostUsd"] = 99m;
        await StatusAsync(await ScrapAsync(x.Admin, forged), HttpStatusCode.Created, "manual scrap with a supplied cost");

        Assert.Equal(["-1.0000|10.0000", "-1.0000|10.0000"], await KindRowsAsync(x.Org, part, "scrap"));
        Assert.Equal(10.0000m, await AverageCostAsync(fx, x.Org, part));
        Assert.Equal(3m, await OnHandAsync(fx, x.Org, part, main));
        Assert.Equal(2L, await AuditSinceAsync(fx, x.Org, Scrapped, seq));
        Assert.Equal(0L, await LedgerBalanceMismatchesAsync(x.Org, part));
    }

    [Fact] // D1 sibling (C6 rule kept): stock 1 at 10, line of 2: issue 1 at 10, receive 1 at 20 (avg 20), issue 1 at 20, RESTOCK-mode return of 1: credited at the line's weighted average 15.0000, line cost 15.00, average (0 x 20 + 1 x 15) / 1 = 15.0000; the ledger sum per bin equals stock_balance
    public async Task D1_Sibling_GivenRestockModeReturn_WhenPosted_ThenWeightedAverageCredit()
    {
        var w = await WoAsync(fx, "rf2-d1-restock");
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 1m, cost: 10m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, room);
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 1m), "issue 1 at 10");
        await ReceiveOkAsync(w.Admin, part, main, 1m, w.I.Each, 20m);
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 1m), "issue 1 at 20");

        await OkAsync(await ReturnAsync(w.Admin, wo, line, ReturnBody(1m, "restock", main)), "return in restock mode");

        Assert.Equal(["1.0000|15.0000"], await KindRowsAsync(w.Org, part, "return"));
        Assert.Empty(await KindRowsAsync(w.Org, part, "scrap"));
        Assert.Equal(15.00m, Dec(await LineRowAsync(fx, w.Org, line), "line_cost_usd"));
        Assert.Equal(15.0000m, await AverageCostAsync(fx, w.Org, part));
        Assert.Equal(1m, await OnHandAsync(fx, w.Org, part, main));
        Assert.Equal(0L, await LedgerBalanceMismatchesAsync(w.Org, part));
    }

    // ============================================================================ D4

    private const int ListCap = 2000; // CalibrationService.ListAsync: ordered.Take(2000) for the View action (the screen list)

    private sealed record Cal(R2Pm.Ctx C, Ctx I, U Performer);

    private async Task<Cal> CalCtxAsync(string key)
    {
        var c = await R3Pm.CtxAsync(fx, key);
        var inv = await ForWoAsync(fx, c.X);
        return new Cal(c, inv, await inv.RoleUserAsync(fx, "rf2perf", "inventory.view", "inventory.create", "inventory.edit", "assets.view"));
    }

    private async Task<Guid> InstrumentAsync(Cal k, string name)
    {
        var asset = await R3Pm.NewAssetAsync(k.C, name: name);
        await OkAsync(await SetInstrumentAsync(k.C.Admin, asset), "flag the instrument");
        return asset;
    }

    /// <summary>An approved record through the API: performed on <paramref name="performedOn"/>, next due <paramref name="nextDue"/> (null = none, required for a fail).</summary>
    private static async Task ApprovedAsync(Cal k, Guid asset, DateOnly performedOn, DateOnly? nextDue, bool fail)
    {
        var body = CalBody(asset, k.Performer.Id, performedOn, nextDue, noNextDue: nextDue is null, points: fail ? CalPoint(10.08m, 10.07m) : CalPoint(10.01m));
        var rec = Id(await RecordCalOkAsync(k.C.Admin, body));
        await OkAsync(await ApproveCalAsync(k.I.Admin2, rec), "approve");
    }

    /// <summary>A failed instrument (latest approved FAIL, no next due) and an overdue one (approved pass, next due 10 days ago).</summary>
    private async Task<(Guid Failed, Guid Overdue)> UrgentAsync(Cal k)
    {
        var failed = await InstrumentAsync(k, "RF2 failed gauge");
        await ApprovedAsync(k, failed, T.AddDays(-1), null, fail: true);
        var overdue = await InstrumentAsync(k, "RF2 overdue gauge");
        await ApprovedAsync(k, overdue, T.AddDays(-400), T.AddDays(-10), fail: false);
        return (failed, overdue);
    }

    private static bool Urgent(JsonObject r) => S(r, "status") is "overdue" or "failed";

    [Fact] // D4: 2001 approved pass rows (future next due) on one instrument push the list over the 2000 cap: the failed instrument (latest FAIL, null next due) and the overdue one are both within the cap, and every urgent row comes before every other row
    public async Task D4_GivenListOverCap_WhenRead_ThenFailedAndOverdueFirstAndPresent()
    {
        var k = await CalCtxAsync("rf2-d4-cap");
        var (failed, overdue) = await UrgentAsync(k);
        var bulk = await InstrumentAsync(k, "RF2 bulk gauge");
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.calibration_record (org_id, id, number, asset_id, performed_on, provider, standard_used, result, next_due, state, approved_by, approved_at,
                                                created_by, updated_by)
            SELECT @o, uuidv7(), 'RF2B-' || g, @a, current_date - 1, 'QA bulk lab (synthetic)', 'Bulk standard (synthetic)', 'pass', current_date + 100 + (g % 50),
                   'approved', @ap, now(), @c, @c
            FROM generate_series(1, 2001) g
            """, ("o", k.C.Org), ("a", bulk), ("ap", k.C.X.O.Admin2Id), ("c", k.C.X.O.Org.AdminId));

        var rows = await ListAsync(k.C.Admin, Calibration);

        Assert.Equal(ListCap, rows.Length);
        Assert.Contains(rows, r => S(r, "assetId") == failed.ToString());
        Assert.Contains(rows, r => S(r, "assetId") == overdue.ToString());
        var lastUrgent = Array.FindLastIndex(rows, Urgent);
        var firstOther = Array.FindIndex(rows, r => !Urgent(r));
        Assert.True(lastUrgent >= 0 && (firstOther < 0 || lastUrgent < firstOther), $"urgent rows first: last urgent at {lastUrgent}, first other at {firstOther}");
    }

    [Fact] // D4 sibling (under the cap): failed and overdue rows first, then the rest by next due ascending
    public async Task D4_Sibling_GivenListUnderCap_WhenRead_ThenUrgentFirstThenNextDueAscending()
    {
        var k = await CalCtxAsync("rf2-d4-small");
        var (failed, overdue) = await UrgentAsync(k);
        var later = await InstrumentAsync(k, "RF2 later gauge");
        await ApprovedAsync(k, later, T.AddDays(-1), T.AddDays(200), fail: false);
        var sooner = await InstrumentAsync(k, "RF2 sooner gauge");
        await ApprovedAsync(k, sooner, T.AddDays(-1), T.AddDays(20), fail: false);

        var rows = await ListAsync(k.C.Admin, Calibration);

        Assert.True(rows.Length < ListCap);
        var urgentCount = rows.TakeWhile(Urgent).Count();
        Assert.Equal(rows.Count(Urgent), urgentCount);
        var urgentAssets = rows.Take(urgentCount).Select(r => S(r, "assetId")).ToList();
        Assert.Contains(failed.ToString(), urgentAssets);
        Assert.Contains(overdue.ToString(), urgentAssets);
        var rest = rows.Skip(urgentCount).Where(r => S(r, "nextDue") is not null).Select(r => DateOnly.Parse(S(r, "nextDue")!, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(rest.Order().ToList(), rest);
        Assert.True(rows.ToList().FindIndex(r => S(r, "assetId") == sooner.ToString()) < rows.ToList().FindIndex(r => S(r, "assetId") == later.ToString()),
            "the sooner next due comes before the later one");
        Assert.Equal(HttpStatusCode.OK, (await k.C.Admin.GetAsync($"{Inv.Api}/inventory/calibration?status=overdue")).StatusCode);
    }
}
