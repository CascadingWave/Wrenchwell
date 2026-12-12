using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R2Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R2, RPT-12 (inventory KPIs; contract 0 and 1; A3 reservation-based fill rate and stockouts). Stock value = on hand x average
/// (125.00 + 13.00 = 138.00; the unpriced part counted, closed-bin stock included); turns = net issue cost 31.50 (issues 37.50 + 6.50 minus the
/// restock return 12.50; scrap and transfers excluded) over the average of the stored opening and closing stock-value snapshots 134.00
/// (2.86 annualised); no opening snapshot is not_available; fill rate 8 / 10 = 80.0 percent and 2 stockouts from reservations; slow movers by
/// the no-issue days setting; quantity KPIs without view_costs, value KPIs restricted. Months moved to 2025 where a closed period is read (R2Q2);
/// the live stock and slow-mover reads use today as the entry does. Red until R2 exists.
/// </summary>
public sealed class R2InventoryKpiTests(TestDatabase fx)
{
    private sealed record Store(Ctx C, Inv.Ctx X, Guid Room, Guid Main);

    private async Task<Store> StoreAsync(string key)
    {
        var c = await CtxAsync(fx, "r2-" + key);
        var (room, main) = await Inv.StoreroomAsync(fx, c.I, c.SiteA);
        return new Store(c, c.I, room, main);
    }

    private async Task<Guid> PartAsync(Store s, decimal? average)
    {
        var part = await Inv.PartAsync(s.X);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.part SET created_at = TIMESTAMPTZ '2025-01-01 06:00:00+00' WHERE org_id = @o AND id = @p", ("o", s.C.Org), ("p", part));
        await fx.SuperExecWithoutTriggersAsync("DELETE FROM app.part_cost WHERE org_id = @o AND part_id = @p", ("o", s.C.Org), ("p", part));
        if (average is { } avg)
            await InsertAsync(fx, "part_cost", new JsonObject
            {
                ["org_id"] = s.C.Org, ["id"] = Guid.CreateVersion7(), ["part_id"] = part, ["average_unit_cost_usd"] = avg, ["created_by"] = s.C.AdminId, ["updated_by"] = s.C.AdminId,
            });
        return part;
    }

    private Task BalanceAsync(Store s, Guid part, Guid bin, decimal onHand) =>
        InsertAsync(fx, "stock_balance", new JsonObject
        {
            ["org_id"] = s.C.Org, ["id"] = Guid.CreateVersion7(), ["part_id"] = part, ["bin_id"] = bin, ["on_hand"] = onHand, ["created_by"] = s.C.AdminId, ["updated_by"] = s.C.AdminId,
        });

    private Task LedgerAsync(Store s, string kind, Guid part, decimal quantityBase, decimal? unitCost, DateTimeOffset at) =>
        InsertAsync(fx, "stock_transaction", new JsonObject
        {
            ["org_id"] = s.C.Org, ["id"] = Guid.CreateVersion7(), ["kind"] = kind, ["part_id"] = part, ["bin_id"] = s.Main, ["site_id"] = s.C.SiteA,
            ["quantity_base"] = quantityBase, ["entered_quantity"] = Math.Abs(quantityBase), ["entered_unit_id"] = s.X.Each, ["unit_cost_usd"] = unitCost,
            ["source_type"] = "manual", ["idempotency_key"] = "qa-r2-" + Hex(16), ["recorded_at"] = at, ["actor_user_id"] = s.C.AdminId, ["actor_kind"] = "human",
            ["created_at"] = at, ["created_by"] = s.C.AdminId, ["reason_text"] = kind == "scrap" ? "Damaged in store (QA)" : null,
        });

    private static async Task<JsonObject> LiveOkAsync(ApiClient c, string code, Guid site) => await Inv.StatusAsync(await LiveAsync(c, code, site), HttpStatusCode.OK, $"live {code}");

    // ================================================================================================ AC1 stock value

    [Fact] // RPT-12-AC1: P1 10 on hand (6 in an active bin, 4 in a closed bin) at 12.5000, P2 4 at 3.2500, P3 3 with no cost row: 125.00 + 13.00 = 138.00 (on hand x average, closed-bin stock included), the unpriced part left out and counted
    public async Task RPT12_AC1_GivenPricedUnpricedAndClosedBinStock_WhenStockValueLive_ThenOneThirtyEightAndUnpricedCounted()
    {
        var s = await StoreAsync("inv-value");
        var closed = await Inv.BinAsync(s.X, s.Room);
        await Inv.OkAsync(await Inv.CloseAsync(s.C.Admin, closed), "close the bin");
        var p1 = await PartAsync(s, 12.5000m);
        var p2 = await PartAsync(s, 3.2500m);
        var p3 = await PartAsync(s, null);
        await BalanceAsync(s, p1, s.Main, 6m);
        await BalanceAsync(s, p1, closed, 4m);
        await BalanceAsync(s, p2, s.Main, 4m);
        await BalanceAsync(s, p3, s.Main, 3m);

        var live = await LiveOkAsync(s.C.Admin, StockValue, s.C.SiteA);

        Assert.True(N(live, "value") == 138.00m, $"stock value 138.00: {live.ToJsonString()}");
        Assert.True(live["excluded"] is JsonObject ex && ex.Sum(kv => (int?)kv.Value ?? 0) >= 1, $"the unpriced part is counted: {live.ToJsonString()}");
    }

    // ================================================================================================ AC2 / AC3 turns

    [Fact] // RPT-12-AC2: November (30 days): issues 3 x 12.50 and 2 x 3.25, a restock return 1 x 12.50, a scrap 1 x 3.25 and a transfer; stored stock-value snapshots 130.00 (opening) and 138.00 (closing): net issue cost 31.50, average 134.00, turns 2.86 annualised; scrap and the transfer are not in the numerator
    public async Task RPT12_AC2_GivenIssuesReturnScrapTransferAndSnapshots_WhenTurnsComputed_ThenNetIssueCostOverAverageValue()
    {
        var s = await StoreAsync("inv-turns");
        var p1 = await PartAsync(s, 12.5000m);
        var p2 = await PartAsync(s, 3.2500m);
        await LedgerAsync(s, "issue", p1, -3m, 12.5000m, Chi(2025, 11, 4, 10));
        await LedgerAsync(s, "issue", p2, -2m, 3.2500m, Chi(2025, 11, 5, 10));
        await LedgerAsync(s, "return", p1, 1m, 12.5000m, Chi(2025, 11, 6, 10));
        await LedgerAsync(s, "scrap", p2, -1m, 3.2500m, Chi(2025, 11, 7, 10));
        await LedgerAsync(s, "transfer_out", p1, -2m, 12.5000m, Chi(2025, 11, 8, 10));
        foreach (var (day, value) in new[] { (new DateOnly(2025, 10, 31), 130.00m), (Nov, 130.00m), (new DateOnly(2025, 11, 30), 138.00m) })
            await PlantSnapshotAsync(fx, s.C.Org, StockValue, s.C.SiteA, day, value);

        var snap = await ComputeAsync(s.C.Admin, Turns, s.C.SiteA, Nov);

        Assert.True(N(snap, "numerator") == 31.50m && N(snap, "denominator") == 134.00m, $"net issue cost 31.50 over average 134.00: {snap.ToJsonString()}");
        Assert.True(Math.Round(N(snap, "value") ?? -1m, 2, MidpointRounding.AwayFromZero) == 2.86m, $"turns 2.86 annualised: {snap.ToJsonString()}");
    }

    [Fact] // RPT-12-AC3: a site with no stored opening stock-value snapshot reads turns not_available (never 0, never an estimate)
    public async Task RPT12_AC3_GivenNoOpeningSnapshot_WhenTurnsComputed_ThenNotAvailable()
    {
        var s = await StoreAsync("inv-turns-none");
        var p1 = await PartAsync(s, 12.5000m);
        await LedgerAsync(s, "issue", p1, -3m, 12.5000m, Chi(2025, 11, 4, 10));

        NoFigure(await ComputeAsync(s.C.Admin, Turns, s.C.SiteA, Nov), "not_available", "turns without an opening snapshot");
    }

    // ================================================================================================ AC4 fill rate and stockouts

    [Fact] // RPT-12-AC4: 10 reservations created in November, 8 with backorder 0 and 2 with a backorder for two parts: fill rate 8 / 10 = 80.0 percent, stockout count 2; October (none) reads no_data
    public async Task RPT12_AC4_GivenTenReservations_WhenFillRateAndStockoutsComputed_ThenEightyPercentAndTwo()
    {
        var s = await StoreAsync("inv-fill");
        var parts = new List<Guid>();
        for (var i = 0; i < 3; i++) parts.Add(await PartAsync(s, 5.0000m));
        for (var i = 0; i < 10; i++)
        {
            var backorder = i switch { 8 => 2m, 9 => 1m, _ => 0m };
            var part = i switch { 8 => parts[1], 9 => parts[2], _ => parts[0] };
            var at = Chi(2025, 11, 3 + i, 9);
            await InsertAsync(fx, "stock_reservation", new JsonObject
            {
                ["org_id"] = s.C.Org, ["id"] = Guid.CreateVersion7(), ["part_id"] = part, ["storeroom_id"] = s.Room, ["quantity"] = 3m, ["fulfilled_quantity"] = 0m,
                ["backorder_quantity"] = backorder, ["state"] = "active", ["state_changed_at"] = at, ["created_at"] = at, ["created_by"] = s.C.AdminId, ["updated_by"] = s.C.AdminId,
            });
        }

        Value(await ComputeAsync(s.C.Admin, FillRate, s.C.SiteA, Nov), 8m, 10m, 80.0m, 1, "reservation fill rate");
        Value(await ComputeAsync(s.C.Admin, StockoutCount, s.C.SiteA, Nov), null, null, 2m, 0, "stockout count");
        NoFigure(await ComputeAsync(s.C.Admin, FillRate, s.C.SiteA, Oct), "no_data", "fill rate of a month without reservations");
    }

    // ================================================================================================ AC5 slow movers

    [Fact] // RPT-12-AC5: N = 180 (version 1): P4 (on hand 5, last issue 222 days ago) and P6 (on hand 3, never issued, first transaction 281 days ago) are slow; P5 (issued 39 days ago) and P7 (nothing on hand) are not: count 2 for a viewer with and without view_costs
    public async Task RPT12_AC5_GivenIssueHistory_WhenSlowMoversLive_ThenTwoForBothViewers()
    {
        var s = await StoreAsync("inv-slow");
        var now = DateTimeOffset.UtcNow;
        var p4 = await PartAsync(s, 10.0000m);
        var p5 = await PartAsync(s, 10.0000m);
        var p6 = await PartAsync(s, 4.0000m);
        var p7 = await PartAsync(s, 10.0000m);
        await BalanceAsync(s, p4, s.Main, 5m);
        await BalanceAsync(s, p5, s.Main, 5m);
        await BalanceAsync(s, p6, s.Main, 3m);
        await BalanceAsync(s, p7, s.Main, 0m);
        await LedgerAsync(s, "issue", p4, -1m, 10.0000m, now.AddDays(-222));
        await LedgerAsync(s, "issue", p5, -1m, 10.0000m, now.AddDays(-39));
        await LedgerAsync(s, "issue", p7, -1m, 10.0000m, now.AddDays(-300));
        foreach (var (p, days) in new[] { (p4, 300), (p5, 300), (p6, 281), (p7, 300) })
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.part SET first_transaction_at = @t WHERE org_id = @o AND id = @p", ("t", now.AddDays(-days)), ("o", s.C.Org), ("p", p));
        var store = await s.C.PermsAsync(fx, "slowstore", [s.C.SiteA], "reports.view", "reports.export", "inventory.view");

        Assert.Equal(2m, N(await LiveOkAsync(s.C.Admin, Rpt.SlowMovers, s.C.SiteA), "value"));
        Assert.Equal(2m, N(await LiveOkAsync(store.Client, Rpt.SlowMovers, s.C.SiteA), "value"));
    }

    // ================================================================================================ AC7 scope and cost

    [Fact] // RPT-12-AC7: a Storeroom-like user with inventory.view at Site A only (no view_costs) reads fill rate and stockouts for Site A, stock value restricted (no figure, never 0), and 404 for Site B; a user without inventory.view is refused (403 report_source_forbidden)
    public async Task RPT12_AC7_GivenSiteAStoreUserWithoutCosts_WhenInventoryKpisRead_ThenQuantitiesOnlyAnd404ForSiteB()
    {
        var s = await StoreAsync("inv-scope");
        var store = await s.C.PermsAsync(fx, "invstore", [s.C.SiteA], "reports.view", "reports.export", "inventory.view");
        var none = await s.C.PermsAsync(fx, "invnone", [], "reports.view", "reports.export", "work_orders.view");

        Assert.Equal(HttpStatusCode.OK, (await LiveAsync(store.Client, FillRate, s.C.SiteA)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LiveAsync(store.Client, StockoutCount, s.C.SiteA)).StatusCode);
        var value = await LiveOkAsync(store.Client, StockValue, s.C.SiteA);
        Assert.True(value["value"] is null && S(value, "reasonCode") == "restricted", $"stock value restricted without view_costs: {value.ToJsonString()}");
        Assert.Equal(HttpStatusCode.NotFound, (await LiveAsync(store.Client, FillRate, s.C.SiteB)).StatusCode);
        await Inv.RefusedAsync(await TrendAsync(none.Client, FillRate), 403, SourceForbidden, "no inventory.view");
    }
}
