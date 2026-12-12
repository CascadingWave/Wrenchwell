using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 Gate 4 final review at cc82047a (Runs/Run16/work/reviews/final_review_cc82047a.md), findings OR47 to OR50 (FIFO costing). Red first
/// (QA Engineer), tests only; every finding grounded against `git show HEAD:` at cc82047a. Synthetic data; no date or clock enters any assertion.
/// OR47 (FifoCosting.cs:77 TransferOut/TransferIn layer neutral; TransferService.ReceiveAsync:206-270 posts transfer_in of the received quantity
///      only and records the shortfall on the line, nothing posted for it): a short receipt closes the transfer (state received, in transit 0) but
///      no layer gives the lost units up, so the open layers exceed on hand. CONTRACT (review disposition): the lost quantity is consumed from the
///      head layers; the invariant holds after ship, after the short receipt, and (control) after a full receipt.
/// OR48 (CostingReads.cs:44 `valuation?.ValuationUnitCostUsd ?? cost?.AverageUnitCostUsd`): when M292 answers valuation_unit_cost_usd NULL (FIFO
///      active, every open layer unpriced) the cost-layers view shows the average instead. CONTRACT: valuationUnitCostUsd null; the average only
///      when the part has no app.part_valuation row.
/// OR49 (FifoCosting.cs:131 FifoMath.Consume(..., cost.LastLayerUnitCostUsd ?? average) is read BEFORE the plan's slices are consumed): the
///      uncovered shortfall is costed at the last layer cost of an EARLIER post. CONTRACT: the shortfall slice is costed at the unit cost of the
///      last layer consumed by THIS issue (else, when it consumed no layer, the existing rule).
/// OR50 (PartService.cs:625-628 ViewAsync and :133-134 the list: access.CanSeeCostsAsync = work_orders.view_costs on ANY site): the FIFO next-issue
///      and valuation costs (organization-wide layer figures) show to a one-site view_costs holder. CONTRACT (same gate as the cost-layers route,
///      CSE16-1): nextIssueUnitCostUsd and valuationUnitCostUsd absent or null unless work_orders.view_costs on ALL sites.
/// Invariant form (QA ruling restated): R16.AssertInvariantAsync asserts the H5 form (open layers - uncovered = on hand + in transit); the brief's
/// "+ uncovered" form reads the same whenever uncovered = 0, so <see cref="AssertPoolAsync"/> also asserts uncovered = 0 (no step of OR47 creates a
/// shortfall), which makes both forms hold at once.
/// </summary>
public sealed class Run16RoundFix4CostingTests(TestDatabase fx)
{
    /// <summary>OR47 reusable assertion: uncovered 0 and open layers (current cut-over, state open) = on hand of every bin + in transit.</summary>
    private async Task AssertPoolAsync(Guid org, Guid part, string step)
    {
        Assert.Equal("0.0000", (await PartCostAsync(fx, org, part)).Split('|')[0]);
        await AssertInvariantAsync(fx, org, part, step);
    }

    private static async Task<Guid> RoleAsync(Ctx x, string key, params string[] permissions) =>
        Id(await OkAsync(await x.Admin.PostAsync($"{V1}/roles",
            new { name = $"QA OR50 {key} {Guid.NewGuid():N}"[..28], description = "OR50 QA role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null }), "create role"));

    /// <summary>inventory.view on all sites, plus work_orders.view_costs at <paramref name="costSites"/> (empty: all sites) through a second role (CSE16-1 pattern).</summary>
    private async Task<U> CostViewerAsync(Ctx x, string key, Guid[] costSites)
    {
        var u = await SiteRoleUserAsync(fx, x, key, [], "inventory.view");
        var costs = await RoleAsync(x, key + "c", "work_orders.view_costs");
        await OkAsync(await x.Admin.PostAsync($"{V1}/users/{u.Id}/role-assignments",
            new { roleId = costs, allSites = costSites.Length == 0, siteIds = costSites.Length == 0 ? null : costSites, reason = "QA OR50 cost visibility" }), "assign the view_costs role");
        return u;
    }

    // ============================================================================ OR47

    /// <summary>FIFO, a part with layers 6 at 2.00 then 4 at 3.00 in a Site A storeroom, a second storeroom at Site A, and a transfer of 4 shipped.</summary>
    private async Task<(Ctx X, Guid Part, Guid Transfer, Guid Line, Guid Main1, Guid Main2)> ShippedAsync(string key)
    {
        var x = await CtxAsync(fx, key);
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (room1, main1) = await StoreroomAsync(fx, x, x.SiteA);
        var (room2, main2) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main1, 6m, x.Each, 2.00m);
        await ReceiveOkAsync(x.Admin, part, main1, 4m, x.Each, 3.00m);
        await AssertPoolAsync(x.Org, part, "before the transfer (10 on hand)");
        var t = await CreateTransferOkAsync(x.Admin, room1, room2, TransferLine(part, main1, main2, 4m));
        await OkAsync(await ShipAsync(x.Admin, Id(t)), "ship 4");
        return (x, part, Id(t), FirstLineId(t), main1, main2);
    }

    // Expected red (cc82047a): after the short receipt the open layers still hold 10 (receive 6@2.0000, receive 4@3.0000: the transfer legs are
    // layer neutral and the shortfall posts nothing), on hand is 6 + 1 = 7 and in transit 0 (the transfer is received): "10.0000 | 7.0000".
    [Fact] // OR47: ship 4 then receive 1 with a shortfall reason (3 lost): the invariant holds after the ship and after the short receipt; the 3 lost units leave the head layer (receive 3@2.0000, receive 4@3.0000 open)
    public async Task OR47_GivenTransferReceivedShort_WhenClosed_ThenLostUnitsLeaveTheLayersAndInvariantHolds()
    {
        var (x, part, transfer, line, main1, main2) = await ShippedAsync("r16-fix4-or47");
        await AssertPoolAsync(x.Org, part, "after the ship (6 on hand + 4 in transit)");

        await OkAsync(await ReceiveTransferAsync(x.Admin, transfer, line, 1m, await ReasonAsync(fx, x.Org)), "receive 1 of 4 with a shortfall reason");

        Assert.Equal(6m, await OnHandAsync(fx, x.Org, part, main1)); // premise: the source kept 6, 1 landed, 3 were lost, nothing is in transit
        Assert.Equal(1m, await OnHandAsync(fx, x.Org, part, main2));
        Assert.Equal("received", await TransferStateAsync(fx, x.Org, transfer));
        await AssertPoolAsync(x.Org, part, "after the short receipt (7 on hand, 3 lost, 0 in transit)");
        // review disposition: the shortfall is consumed from the head layers (oldest first), so the lost units take the 2.00 layer's cost
        Assert.Equal(["receive 3.0000@2.0000", "receive 4.0000@3.0000"], await OpenLayersAsync(fx, x.Org, part));
    }

    // Control (green at cc82047a): a full receipt is layer neutral and the invariant holds at every step.
    [Fact] // OR47 control: ship 4 and receive all 4: the layers are unchanged (receive 6@2.0000, receive 4@3.0000) and the invariant holds
    public async Task OR47_Control_GivenTransferReceivedInFull_WhenClosed_ThenLayersUnchangedAndInvariantHolds()
    {
        var (x, part, transfer, line, _, main2) = await ShippedAsync("r16-fix4-or47");
        await AssertPoolAsync(x.Org, part, "after the ship (6 on hand + 4 in transit)");

        await OkAsync(await ReceiveTransferAsync(x.Admin, transfer, line, 4m), "receive 4 of 4");

        Assert.Equal(4m, await OnHandAsync(fx, x.Org, part, main2));
        await AssertPoolAsync(x.Org, part, "after the full receipt (10 on hand, 0 in transit)");
        Assert.Equal(["receive 6.0000@2.0000", "receive 4.0000@3.0000"], await OpenLayersAsync(fx, x.Org, part));
    }

    // ============================================================================ OR48

    // Expected red (cc82047a): valuationUnitCostUsd is 4.0 (the average; CostingReads.cs:44 coalesces the view's NULL to the average).
    [Fact] // OR48: FIFO, 3 received unpriced (layer 3@null) then 5 at 4.00 (average 4.0000) and that receipt reversed: the only open layer is unpriced, part_valuation answers NULL: cost-layers valuationUnitCostUsd null, averageUnitCostUsd 4.0000
    public async Task OR48_GivenEveryOpenLayerUnpriced_WhenCostLayersRead_ThenValuationIsNullNotTheAverage()
    {
        var x = await CtxAsync(fx, "r16-fix4-or48");
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        // F1874: an unpriced layer exists only while the part has no average, so the unpriced receipt comes first; the priced receipt then sets the
        // average (MovingAverage with no average before = the price) and its reversal shrinks its own layer without moving the average
        await ReceiveOkAsync(x.Admin, part, main, 3m, x.Each);
        var priced = await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each, 4.00m);
        await StatusAsync(await ReverseAsync(x.Admin, priced, await ReasonAsync(fx, x.Org)), HttpStatusCode.Created, "reverse the priced receipt");
        Assert.Equal(["receive 3.0000@null"], await OpenLayersAsync(fx, x.Org, part)); // premise: every open layer is unpriced
        Assert.Equal("4.0000", (await PartCostAsync(fx, x.Org, part)).Split('|')[2]); // premise: the part has an average
        Assert.Equal("fifo|null|3.0000", await ValuationAsync(fx, x.Org, part)); // premise: M292 answers the part unpriced

        var view = await StatusAsync(await x.Admin.GetAsync(CostLayers(part)), HttpStatusCode.OK, "GET cost layers (administrator: inventory.view and work_orders.view_costs on all sites)");
        Assert.True(view["valuationUnitCostUsd"] is null, $"the unpriced FIFO valuation is shown as null, never the average; got {view["valuationUnitCostUsd"]?.ToJsonString()}");
        Assert.Equal(4.0000m, Num(view, "averageUnitCostUsd"));
        Assert.Equal("fifo", S(view, "method"));
    }

    // Control (green at cc82047a): a part not posted since the switch has a part_valuation row on the average branch (M292: not fifo_active), so
    // the valuation equals the average; a part with no part_cost row has no part_valuation row and no average, so it answers null for both.
    [Fact] // OR48 control: received 2 at 7.00 on average, then the switch to FIFO, no post since: cost-layers valuationUnitCostUsd 7.0000 (= the average); a never-received part: 200 with both null
    public async Task OR48_Control_GivenPartNotPostedSinceSwitch_WhenCostLayersRead_ThenValuationIsTheAverage()
    {
        var x = await CtxAsync(fx, "r16-fix4-or48c");
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 2m, x.Each, 7.00m);
        await SwitchAsync(x, "fifo");
        Assert.Equal("fifo|7.0000", string.Join('|', (await ValuationAsync(fx, x.Org, part))!.Split('|')[..2])); // premise: the view's average branch

        var view = await StatusAsync(await x.Admin.GetAsync(CostLayers(part)), HttpStatusCode.OK, "GET cost layers");
        Assert.Equal(7.0000m, Num(view, "valuationUnitCostUsd"));
        Assert.Equal(7.0000m, Num(view, "averageUnitCostUsd"));

        var bare = await PartAsync(x);
        Assert.Null(await ValuationAsync(fx, x.Org, bare)); // premise: no part_cost row, so no part_valuation row
        var none = await StatusAsync(await x.Admin.GetAsync(CostLayers(bare)), HttpStatusCode.OK, "GET cost layers of a never-received part");
        Assert.True(none["valuationUnitCostUsd"] is null && none["averageUnitCostUsd"] is null, $"no cost source: both null; got {none.ToJsonString()}");
    }

    // ============================================================================ OR49

    private async Task<Wo> NegativeFifoAsync(string key)
    {
        var w = await WoAsync(fx, key);
        await SwitchAsync(w.I, "fifo");
        if ((bool?)(await SettingsAsync(w.Admin))["allowNegativeStock"] != true) await SetNegativeStockAsync(w.I, true);
        Assert.Equal("fifo", (string?)(await SettingsAsync(w.Admin))["costingMethod"]); // the negative-stock draft (costingMethod null) kept the method
        return w;
    }

    private static async Task<Guid> OverrideIssueAsync(TestDatabase fx, Wo w, Guid part, Guid room, Guid main, decimal qty)
    {
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, qty, room);
        await OkAsync(await LineActionAsync(w.Admin, wo, line, "issue", IssueBody(main, qty, overrideReason: "Breakdown on line 2, stock in transit (QA)", withOverride: true)), $"override issue of {qty}");
        return await IssueRowAsync(fx, w.Org, line);
    }

    // Expected red (cc82047a): the shortfall slice is costed at 2.0000 (part_cost.last_layer_unit_cost_usd read before this issue, set by the
    // earlier scrap from the 2.00 layer): consumptions [... "uncovered|2.0000|2.0000"], row 2.4545 (27.00 / 11) instead of 2.6364 (29.00 / 11).
    // NOTE: the brief's literal example (5 at 2.00, 5 at 3.00, issue 12) does NOT reproduce at cc82047a: the last post before the issue is the
    // 3.00 receipt, so LastLayerUnitCostUsd is already 3.00 (it is the control below); the earlier scrap makes the stale value differ.
    [Fact] // OR49: layers 5 at 2.00 and 5 at 3.00, a scrap of 1 (from the 2.00 layer; last layer cost 2.0000), then an override issue of 11: 4 x 2.00 + 5 x 3.00 + 2 uncovered x 3.00 (the last layer this issue consumed) = 29.00, row 2.6364
    public async Task OR49_GivenEarlierConsumptionFromHead_WhenIssueExceedsLayers_ThenShortfallAtLastLayerConsumedByThisIssue()
    {
        var w = await NegativeFifoAsync("r16-fix4-or49");
        var part = await PartAsync(w.I);
        var (room, main) = await StoreroomAsync(fx, w.I, w.I.SiteA);
        await ReceiveOkAsync(w.Admin, part, main, 5m, w.I.Each, 2.00m);
        await ReceiveOkAsync(w.Admin, part, main, 5m, w.I.Each, 3.00m);
        await ScrapOkAsync(fx, w.I, part, main, 1m);
        Assert.Equal("2.0000", (await PartCostAsync(fx, w.Org, part)).Split('|')[1]); // premise: the stale last layer cost differs from the newest layer's
        Assert.Equal(["receive 4.0000@2.0000", "receive 5.0000@3.0000"], await OpenLayersAsync(fx, w.Org, part));

        var issue = await OverrideIssueAsync(fx, w, part, room, main, 11m);

        Assert.Equal(["receive#1|4.0000|2.0000", "receive#2|5.0000|3.0000", "uncovered|2.0000|3.0000"], await ConsumptionsAsync(fx, w.Org, issue));
        Assert.Equal("2.6364|fifo", await RowCostAsync(fx, w.Org, issue)); // round(29.00 / 11, 4) half away = 2.6364 (2.636363...)
        Assert.Equal("2.0000|3.0000", string.Join('|', (await PartCostAsync(fx, w.Org, part)).Split('|')[..2])); // uncovered 2, last layer cost 3.00
        Assert.Equal(-2m, await OnHandAsync(fx, w.Org, part, main));
        await AssertInvariantAsync(fx, w.Org, part, "after the shortfall issue");
    }

    // Control (green at cc82047a): the brief's example; the shortfall cost equals the last consumed layer's cost either way.
    [Fact] // OR49 control (the brief's example): layers 5 at 2.00 then 5 at 3.00, an override issue of 12: 5 x 2.00 + 5 x 3.00 + 2 x 3.00 = 31.00, row round(31/12, 4) = 2.5833
    public async Task OR49_Control_GivenTwoLayers_WhenTwelveIssued_ThenShortfallAtThreeAndRow2_5833()
    {
        var w = await NegativeFifoAsync("r16-fix4-or49");
        var part = await PartAsync(w.I);
        var (room, main) = await StoreroomAsync(fx, w.I, w.I.SiteA);
        await ReceiveOkAsync(w.Admin, part, main, 5m, w.I.Each, 2.00m);
        await ReceiveOkAsync(w.Admin, part, main, 5m, w.I.Each, 3.00m);

        var issue = await OverrideIssueAsync(fx, w, part, room, main, 12m);

        Assert.Equal(["receive#1|5.0000|2.0000", "receive#2|5.0000|3.0000", "uncovered|2.0000|3.0000"], await ConsumptionsAsync(fx, w.Org, issue));
        Assert.Equal("2.5833|fifo", await RowCostAsync(fx, w.Org, issue));
        await AssertInvariantAsync(fx, w.Org, part, "after the shortfall issue");
    }

    // ============================================================================ OR50

    // Expected red (cc82047a): the one-site view_costs holder gets nextIssueUnitCostUsd 2.0 and valuationUnitCostUsd 2.0 on the detail and the list
    // (CanSeeCostsAsync passes on Site A's work_orders.view_costs).
    [Fact] // OR50 (with a control): FIFO, 5 at 2.00 at Site A: inventory.view on all sites + work_orders.view_costs at Site A only: part detail and part list carry no nextIssueUnitCostUsd and no valuationUnitCostUsd; view_costs on all sites: both 2.0000 on both reads
    public async Task OR50_GivenViewCostsAtOneSite_WhenPartRead_ThenNoFifoCostsAndAllSitesControlSeesThem()
    {
        var x = await CtxAsync(fx, "r16-fix4-or50");
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (_, mainA) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, mainA, 5m, x.Each, 2.00m);
        Assert.Equal("fifo|2.0000|5.0000", await ValuationAsync(fx, x.Org, part)); // premise: the FIFO figures exist

        var oneSite = await CostViewerAsync(x, "or50a", [x.SiteA]);
        var allSites = await CostViewerAsync(x, "or50all", []);

        var detail = await GetPartAsync(oneSite.Client, part);
        Assert.True(detail["nextIssueUnitCostUsd"] is null, $"part detail: no next-issue cost for view_costs at one site; got {detail["nextIssueUnitCostUsd"]?.ToJsonString()}");
        Assert.True(detail["valuationUnitCostUsd"] is null, $"part detail: no valuation cost for view_costs at one site; got {detail["valuationUnitCostUsd"]?.ToJsonString()}");
        var row = (await ListAsync(oneSite.Client, Parts)).Single(p => Id(p) == part);
        Assert.True(row["nextIssueUnitCostUsd"] is null, $"part list: no next-issue cost for view_costs at one site; got {row["nextIssueUnitCostUsd"]?.ToJsonString()}");
        Assert.True(row["valuationUnitCostUsd"] is null, $"part list: no valuation cost for view_costs at one site; got {row["valuationUnitCostUsd"]?.ToJsonString()}");

        var seen = await GetPartAsync(allSites.Client, part);
        Assert.Equal(2.0000m, Num(seen, "nextIssueUnitCostUsd"));
        Assert.Equal(2.0000m, Num(seen, "valuationUnitCostUsd"));
        var seenRow = (await ListAsync(allSites.Client, Parts)).Single(p => Id(p) == part);
        Assert.Equal(2.0000m, Num(seenRow, "nextIssueUnitCostUsd"));
        Assert.Equal(2.0000m, Num(seenRow, "valuationUnitCostUsd"));
    }
}
