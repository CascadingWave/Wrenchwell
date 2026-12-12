using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16;
using static Wrenchwell.Tests.Integration.Run17.R17C;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R2 (carried Run 16 FIFO findings; FX17-10 OR63, FX17-11 OR64, FX17-15 OR58, FX17-16 OR61). Red first (QA Engineer), tests only;
/// grounded at 2fcf0ee9. Synthetic data; no clock enters an assertion. Invariant form: R16.AssertInvariantAsync (open layers - uncovered = on hand
/// + in transit, the Run 16 H5 form).
/// OR63 (CountService.cs:519/:528, :546-553): the count variance is valued at part_valuation.valuation_unit_cost_usd, which M292 dilutes by the
///      unpriced open quantity or answers NULL when every open layer is unpriced; OverThreshold then skips (NULL) or under-reads (diluted) the
///      value rule. CONTRACT: the value test uses the moving average when the valuation is NULL or diluted by unpriced layers; never skipped when
///      an average exists. Assumption (seed): inventory.count variance_percent 2, variance_value_usd 50 (asserted as a premise from the review).
/// OR64 (FifoCosting.cs Receive :183-192 covers UncoveredQty without recording it; the scrap leg :90-97 and ReverseAsync :204-218 take the
///      covered quantity from OTHER head layers). CONTRACT: the reversal of a receipt that covered uncovered quantity, and the scrap leg of a
///      scrap-mode return whose return leg covered it, restore uncovered_qty; other layers unchanged; the invariant holds.
/// OR61 (FifoMath.cs:35, FifoCosting.Consume :178 / Receive :190): an unpriced layer overwrites last_layer_unit_cost_usd with null, so the same
///      shortfall is priced at the last priced layer in one post and at the average in two. CONTRACT: an unpriced layer never overwrites the
///      last priced layer cost; the shortfall after an unpriced last slice takes the last priced layer cost.
/// OR58 (CostingReads.cs:46): the current cut-over's uncovered consumptions are chosen by created_at >= effective_at. CONTRACT: tied to the
///      posting transaction; a consumption of a row posted under an earlier cut-over is never listed, whatever its created_at. The test forges
///      (committed, as ww_app: INSERT is granted, the table is append-only) an uncovered consumption of an earlier cut-over's row after the new
///      cut-over (the Run 16 OR57 forge pattern). The "transaction began before the cut-over committed" race is not reproduced (deterministic
///      only; not done, reported).
/// </summary>
public sealed class Run17RoundR2CostingTests(TestDatabase fx)
{
    // ============================================================================ OR63 count variance value threshold

    private async Task<(JsonObject Review, Guid Sheet)> CountAsync(Ctx x, Guid room, Guid part, decimal counted)
    {
        var (sheet, _) = await SubmittedCountAsync(x.Admin, room, _ => counted, part);
        var review = await StatusAsync(await CountReviewAsync(x.Admin2, sheet), HttpStatusCode.OK, "the approver opens the review");
        Assert.Equal(2m, Num(review, "variancePercentRule")); // premise: the seeded rule (a 3 of 200 variance is 1.5 %, under it)
        Assert.Equal(50m, Num(review, "varianceValueUsdRule")); // premise: the seeded value rule
        return (review, sheet);
    }

    // Expected red (2fcf0ee9): the valuation is (100 x 30.00) / 200 = 15.0000, so -3 is valued -45.00 (under 50) and the line is not over; at the
    // moving average 30.0000 it is -90.00 (over 50).
    [Fact] // OR63: FIFO, 100 received unpriced (no average yet) then 100 at 30.00 (average 30.0000, valuation diluted to 15.0000); a count of 197 against 200 (-3, 1.5 %): over threshold (value at the average 90.00 > 50)
    public async Task OR63_GivenUnpricedLayersBeforeAnAverage_WhenCountVarianceOverValueAtAverage_ThenFlaggedOverThreshold()
    {
        var x = await CtxAsync(fx, "r17-r2-or63a");
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (room, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 100m, x.Each);
        await ReceiveOkAsync(x.Admin, part, main, 100m, x.Each, 30.00m);
        Assert.Equal(["receive 100.0000@null", "receive 100.0000@30.0000"], await OpenLayersAsync(fx, x.Org, part)); // premise
        Assert.Equal("30.0000", (await PartCostAsync(fx, x.Org, part)).Split('|')[2]); // premise: the average exists
        Assert.Equal("fifo|15.0000|200.0000", await ValuationAsync(fx, x.Org, part)); // premise: M292 dilutes the valuation

        var (_, sheet) = await CountAsync(x, room, part, 197m);

        Assert.True(await OverThresholdAsync(fx, x.Org, sheet, part),
            "a -3 variance valued at the moving average (30.0000 x 3 = 90.00) is over the 50.00 value rule; the diluted valuation (15.0000) must not hide it");
    }

    // Expected red (2fcf0ee9): the valuation is NULL (every open layer unpriced), the value rule is skipped and the line is not over.
    [Fact] // OR63: FIFO, 200 received unpriced, 10 at 30.00 (average 30.0000) and that receipt reversed: every open layer unpriced, valuation NULL; a count of 197 (-3, 1.5 %): over threshold at the average (90.00 > 50)
    public async Task OR63_GivenEveryOpenLayerUnpriced_WhenCountVarianceOverValueAtAverage_ThenValueRuleNotSkipped()
    {
        var x = await CtxAsync(fx, "r17-r2-or63b");
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (room, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 200m, x.Each);
        var priced = await ReceiveOkAsync(x.Admin, part, main, 10m, x.Each, 30.00m);
        await StatusAsync(await ReverseAsync(x.Admin, priced, await ReasonAsync(fx, x.Org)), HttpStatusCode.Created, "reverse the priced receipt");
        Assert.Equal(["receive 200.0000@null"], await OpenLayersAsync(fx, x.Org, part)); // premise
        Assert.Equal("30.0000", (await PartCostAsync(fx, x.Org, part)).Split('|')[2]); // premise: the average exists
        Assert.Equal("fifo|null|200.0000", await ValuationAsync(fx, x.Org, part)); // premise: M292 answers NULL

        var (_, sheet) = await CountAsync(x, room, part, 197m);

        Assert.True(await OverThresholdAsync(fx, x.Org, sheet, part),
            "the value rule is never skipped while an average exists: -3 at 30.0000 = 90.00 is over the 50.00 value rule");
    }

    // Control (green at 2fcf0ee9): every layer priced, the valuation is the layer cost.
    [Fact] // OR63 control: FIFO, 200 at 30.00 (valuation 30.0000); a count of 197 (-3): over threshold (90.00 > 50); a count of 199 (-1, 30.00): not over
    public async Task OR63_Control_GivenEveryLayerPriced_WhenCountVarianceReviewed_ThenValueRuleAtValuation()
    {
        var x = await CtxAsync(fx, "r17-r2-or63c");
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (room, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 200m, x.Each, 30.00m);
        Assert.Equal("fifo|30.0000|200.0000", await ValuationAsync(fx, x.Org, part));

        var (_, over) = await CountAsync(x, room, part, 197m);
        Assert.True(await OverThresholdAsync(fx, x.Org, over, part), "-90.00 is over the 50.00 value rule");

        var other = await PartAsync(x);
        var (room2, main2) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, other, main2, 200m, x.Each, 30.00m);
        var (_, under) = await CountAsync(x, room2, other, 199m);
        Assert.False(await OverThresholdAsync(fx, x.Org, under, other), "-30.00 (0.5 %) is under both rules");
    }

    [Fact] // OR63 cross-org: organization B reading the review of, submitting or counting A's sheet answers 404; A's sheet stays submitted with its flag
    public async Task OR63_CrossOrg_GivenOtherOrgSheet_WhenReviewedSubmittedOrCounted_Then404AndUnchanged()
    {
        var x = await CtxAsync(fx, "r17-r2-or63x");
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (room, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 200m, x.Each, 30.00m);
        var (sheet, lines) = await SubmittedCountAsync(x.Admin, room, _ => 197m, part);
        var flag = await OverThresholdAsync(fx, x.Org, sheet, part);
        var beta = await CtxAsync(fx, "r17-r2-or63x-beta");

        Assert.Equal(HttpStatusCode.NotFound, (await CountReviewAsync(beta.Admin, sheet)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CountActionAsync(beta.Admin, sheet, "submit")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CountLineAsync(beta.Admin, sheet, Id(lines[0]), 1m)).StatusCode);

        Assert.Equal("submitted", await CountStateAsync(fx, x.Org, sheet));
        Assert.Equal(flag, await OverThresholdAsync(fx, x.Org, sheet, part));
        Assert.Equal(1L, await CountLineRowsAsync(fx, x.Org, sheet));
    }

    [Fact] // OR63 replay: the submit (the path that values the variance) sent twice with one operation id answers the first result; one submission, one line, the flag unchanged
    public async Task OR63_Replay_GivenSameOperationId_WhenSubmittedTwice_ThenOneEffect()
    {
        var x = await CtxAsync(fx, "r17-r2-or63r");
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (room, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 200m, x.Each, 30.00m);
        var sheet = await PlannedCountAsync(x.Admin, room, part);
        await OkAsync(await CountActionAsync(x.Admin, sheet, "start"), "start count");
        var line = Id((await CountLinesAsync(x.Admin, sheet))[0]);
        await OkAsync(await CountLineAsync(x.Admin, sheet, line, 197m), "count line");
        var op = Guid.NewGuid().ToString();

        var first = await CountActionAsync(x.Admin, sheet, "submit", null, op);
        var firstText = await BodyAsync(first);
        var flag = await OverThresholdAsync(fx, x.Org, sheet, part);
        var second = await CountActionAsync(x.Admin, sheet, "submit", null, op);
        var secondText = await BodyAsync(second);

        Assert.True(first.IsSuccessStatusCode, $"submit: {(int)first.StatusCode} {firstText}");
        Assert.Equal(first.StatusCode, second.StatusCode);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(firstText), JsonNode.Parse(secondText)), $"the replay answers the first body: {firstText} vs {secondText}");
        Assert.Equal("submitted", await CountStateAsync(fx, x.Org, sheet));
        Assert.Equal(1L, await CountLineRowsAsync(fx, x.Org, sheet));
        Assert.Equal(flag, await OverThresholdAsync(fx, x.Org, sheet, part));
    }

    // ============================================================================ OR64 covered uncovered quantity restored

    /// <summary>Negative FIFO: an override scrap of 3 with no layers (uncovered 3), a receipt of 5 at 6.00 (covers 3, layer 2 left), a receipt of 4 at 8.00.</summary>
    private async Task<(Ctx X, Guid Part, Guid Main, Guid Covering)> CoveredAsync(string key)
    {
        var x = await CtxAsync(fx, key);
        await NegativeFifoAsync(x);
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await OverrideScrapAsync(fx, x, part, main, 3m);
        Assert.Equal("3.0000", await UncoveredAsync(fx, x.Org, part)); // premise: the override left 3 uncovered
        var covering = await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each, 6.00m);
        await ReceiveOkAsync(x.Admin, part, main, 4m, x.Each, 8.00m);
        Assert.Equal(["receive 2.0000@6.0000", "receive 4.0000@8.0000"], await OpenLayersAsync(fx, x.Org, part)); // premise: 3 of the 5 covered the shortfall
        Assert.Equal("0.0000", await UncoveredAsync(fx, x.Org, part));
        await AssertInvariantAsync(fx, x.Org, part, "before the reversal");
        return (x, part, main, covering);
    }

    // Expected red (2fcf0ee9): the reversal takes its own 2 and then 3 from the head (the 8.00 layer): open ["receive 1.0000@8.0000"], uncovered 0.
    [Fact] // OR64: uncovered 3 covered by a receipt of 5 at 6.00, then 4 at 8.00; the covering receipt reversed: its own layer gives 2 and the 3 it covered go back to uncovered (3.0000); the 8.00 layer stays 4; invariant holds
    public async Task OR64_GivenReceiptThatCoveredUncovered_WhenReversed_ThenUncoveredRestoredAndOtherLayersUnchanged()
    {
        var (x, part, main, covering) = await CoveredAsync("r17-r2-or64a");

        await StatusAsync(await ReverseAsync(x.Admin, covering, await ReasonAsync(fx, x.Org)), HttpStatusCode.Created, "reverse the covering receipt");

        Assert.Equal(1m, await OnHandAsync(fx, x.Org, part, main)); // -3 + 5 + 4 - 5
        Assert.Equal(["receive 4.0000@8.0000"], await OpenLayersAsync(fx, x.Org, part));
        Assert.Equal("3.0000", await UncoveredAsync(fx, x.Org, part));
        await AssertInvariantAsync(fx, x.Org, part, "after the reversal of the covering receipt");
    }

    // Expected red (2fcf0ee9): the return leg covers 1 of the 3 uncovered (its layer is exhausted at once), the scrap leg then takes 1 from the
    // restored 4.00 layer: open ["receive 1.0000@4.0000"], uncovered 2.
    // Setup note (first run): the scrap leg needs on hand in the line's bin (no override on a return), so the shortfall is made in a SECOND
    // storeroom (override scrap) while the line's bin keeps stock.
    [Fact] // OR64: 4 at 4.00 in MAIN, a manual scrap of 2, a line issued 2 (layer exhausted), an override scrap of 3 in a second storeroom (3 uncovered), the manual scrap reversed (a 4.00 layer of 2 open while 3 are uncovered); 1 returned in scrap mode: net zero, the 4.00 layer stays 2 and uncovered stays 3; invariant holds
    public async Task OR64_GivenScrapModeReturnWhoseReturnCoveredUncovered_WhenPosted_ThenUncoveredRestoredAndOtherLayersUnchanged()
    {
        var w = await WoAsync(fx, "r17-r2-or64b");
        await NegativeFifoAsync(w.I);
        var part = await PartAsync(w.I);
        var (room, main) = await StoreroomAsync(fx, w.I, w.I.SiteA);
        var (_, other) = await StoreroomAsync(fx, w.I, w.I.SiteA);
        var reason = await ReasonAsync(fx, w.Org);
        await ReceiveOkAsync(w.Admin, part, main, 4m, w.I.Each, 4.00m);
        var scrap = await ScrapOkAsync(fx, w.I, part, main, 2m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, room);
        await IssueOkAsync(fx, w, wo, line, main, 2m);
        await OverrideScrapAsync(fx, w.I, part, other, 3m);
        Assert.Equal("3.0000", await UncoveredAsync(fx, w.Org, part)); // premise
        await StatusAsync(await ReverseAsync(w.Admin, scrap, reason), HttpStatusCode.Created, "reverse the manual scrap");
        Assert.Equal(["receive 2.0000@4.0000"], await OpenLayersAsync(fx, w.Org, part)); // premise: a layer is open while 3 are uncovered
        Assert.Equal("3.0000", await UncoveredAsync(fx, w.Org, part));
        await AssertInvariantAsync(fx, w.Org, part, "before the scrap-mode return");

        await OkAsync(await ReturnAsync(w.Admin, wo, line, ReturnBody(1m, "scrap", reasonCodeId: reason, reasonText: "Damaged on fitting (QA R17)")), "return 1 as scrap");

        Assert.Equal(2m, await OnHandAsync(fx, w.Org, part, main)); // net zero on the bin (4 - 2 - 2 + 2)
        Assert.Equal(["receive 2.0000@4.0000"], await OpenLayersAsync(fx, w.Org, part));
        Assert.Equal("3.0000", await UncoveredAsync(fx, w.Org, part));
        await AssertInvariantAsync(fx, w.Org, part, "after the scrap-mode return");
    }

    [Fact] // OR64 cross-org: organization B reversing A's covering receipt answers 404; A's layers, uncovered quantity and ledger are unchanged
    public async Task OR64_CrossOrg_GivenOtherOrgReceipt_WhenReversed_Then404AndNothingChanges()
    {
        var (x, part, _, covering) = await CoveredAsync("r17-r2-or64x");
        var beta = await CtxAsync(fx, "r17-r2-or64x-beta");
        var layers = await LayersAsync(fx, x.Org, part);

        Assert.Equal(HttpStatusCode.NotFound, (await ReverseAsync(beta.Admin, covering, await ReasonAsync(fx, beta.Org))).StatusCode);

        Assert.Equal(layers, await LayersAsync(fx, x.Org, part));
        Assert.Equal("0.0000", await UncoveredAsync(fx, x.Org, part));
        Assert.Equal(0L, await ReversalsOfAsync(fx, x.Org, covering));
    }

    [Fact] // OR64 replay: the reversal of the covering receipt sent twice with one operation id answers the first result: one reversal row, the layers and uncovered quantity as after the first
    public async Task OR64_Replay_GivenSameOperationId_WhenCoveringReceiptReversedTwice_ThenOneEffect()
    {
        var (x, part, _, covering) = await CoveredAsync("r17-r2-or64r");
        var reason = await ReasonAsync(fx, x.Org);
        var op = Guid.NewGuid().ToString();

        var first = await ReverseAsync(x.Admin, covering, reason, op: op);
        var firstText = await BodyAsync(first);
        var layers = await LayersAsync(fx, x.Org, part);
        var uncovered = await UncoveredAsync(fx, x.Org, part);
        var second = await ReverseAsync(x.Admin, covering, reason, op: op);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(first.StatusCode, second.StatusCode);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(firstText), JsonNode.Parse(await BodyAsync(second))), "the replay answers the first body");
        Assert.Equal(1L, await ReversalsOfAsync(fx, x.Org, covering));
        Assert.Equal(layers, await LayersAsync(fx, x.Org, part));
        Assert.Equal(uncovered, await UncoveredAsync(fx, x.Org, part));
    }

    // ============================================================================ OR61 one shortfall price after an unpriced last layer

    /// <summary>
    /// Average era: 2 received unpriced (no average), 1 scrapped (row cost NULL), 1 at 4.00 (average 4.0000); then FIFO: a receipt of 1 at 10.00
    /// opens 2 at 4.0000 and adds 1 at 10.00 (average 6.0000); the average-era scrap reversed: no live layer to go back to, so a tail 'return'
    /// layer of 1 at the original's NULL cost (spec 4.6). Open: cutover_opening 2@4, receive 1@10, return 1@null; on hand 4.
    /// </summary>
    private async Task<(Ctx X, Guid Part, Guid Main)> UnpricedTailAsync(string key)
    {
        var x = await CtxAsync(fx, key);
        if ((bool?)(await SettingsAsync(x.Admin))["allowNegativeStock"] != true) await SetNegativeStockAsync(x, true);
        Assert.NotEqual("fifo", (string?)(await SettingsAsync(x.Admin))["costingMethod"]); // premise: the average era
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 2m, x.Each);
        var oldScrap = await ScrapOkAsync(fx, x, part, main, 1m);
        await ReceiveOkAsync(x.Admin, part, main, 1m, x.Each, 4.00m);
        await SwitchAsync(x, "fifo");
        await ReceiveOkAsync(x.Admin, part, main, 1m, x.Each, 10.00m);
        await StatusAsync(await ReverseAsync(x.Admin, oldScrap, await ReasonAsync(fx, x.Org)), HttpStatusCode.Created, "reverse the average-era scrap");
        Assert.Equal(["cutover_opening 2.0000@4.0000", "receive 1.0000@10.0000", "return 1.0000@null"], await OpenLayersAsync(fx, x.Org, part)); // premise
        Assert.Equal("6.0000", (await PartCostAsync(fx, x.Org, part)).Split('|')[2]); // premise: the average differs from the last priced layer
        Assert.Equal(4m, await OnHandAsync(fx, x.Org, part, main));
        return (x, part, main);
    }

    // Expected red (2fcf0ee9): the shortfall slice is costed at 6.0000 (the last slice is unpriced, so FifoMath falls to the caller's fallback,
    // last_layer_unit_cost_usd NULL after the tail return layer, else the average 6.0000).
    [Fact] // OR61 (one post): layers 2@4, 1@10, 1@null and an override scrap of 5: the 1 uncovered is costed at the last PRICED layer, 10.0000, never the average
    public async Task OR61_GivenUnpricedTailLayer_WhenOneOverrideScrapExceedsLayers_ThenShortfallAtLastPricedLayer()
    {
        var (x, part, main) = await UnpricedTailAsync("r17-r2-or61a");

        var scrap = await OverrideScrapAsync(fx, x, part, main, 5m);

        Assert.Equal(["cutover_opening#1|2.0000|4.0000", "receive#2|1.0000|10.0000", "return#3|1.0000|null", "uncovered|1.0000|10.0000"],
            await ConsumptionsAsync(fx, x.Org, scrap));
        Assert.Equal("10.0000", await LastLayerCostAsync(fx, x.Org, part));
        await AssertInvariantAsync(fx, x.Org, part, "after the shortfall");
    }

    // Expected red (2fcf0ee9): the scrap of 4 ends on the unpriced tail layer, so last_layer_unit_cost_usd is NULL; the later shortfall is costed
    // at the average 6.0000 (the one-post split above gives a different figure for the same unit).
    [Fact] // OR61 (two posts): the same layers, a scrap of 4 (ends on the unpriced layer) keeps the last layer cost 10.0000; an override scrap of 1 then costs the uncovered unit at 10.0000, as the one-post split does
    public async Task OR61_GivenUnpricedTailLayerConsumedEarlier_WhenLaterShortfall_ThenSameLastPricedCost()
    {
        var (x, part, main) = await UnpricedTailAsync("r17-r2-or61b");

        await ScrapOkAsync(fx, x, part, main, 4m);
        Assert.Equal("10.0000", await LastLayerCostAsync(fx, x.Org, part)); // an unpriced layer never overwrites the last priced layer cost
        var shortfall = await OverrideScrapAsync(fx, x, part, main, 1m);

        Assert.Equal(["uncovered|1.0000|10.0000"], await ConsumptionsAsync(fx, x.Org, shortfall));
        Assert.Equal("10.0000|fifo", await RowCostAsync(fx, x.Org, shortfall));
        await AssertInvariantAsync(fx, x.Org, part, "after the later shortfall");
    }

    [Fact] // OR61 cross-org: organization B posting a scrap of A's part from A's bin answers 404; A's layers and part cost unchanged
    public async Task OR61_CrossOrg_GivenOtherOrgPart_WhenScrapped_Then404AndNothingChanges()
    {
        var x = await CtxAsync(fx, "r17-r2-or61x");
        await NegativeFifoAsync(x);
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 1m, x.Each, 4.00m);
        var layers = await LayersAsync(fx, x.Org, part);
        var cost = await PartCostAsync(fx, x.Org, part);
        var beta = await CtxAsync(fx, "r17-r2-or61x-beta");

        var res = await ScrapAsync(beta.Admin, AdjustBody(part, main, 3m, beta.Each, await ReasonAsync(fx, beta.Org), overrideReason: OverrideText, withOverride: true));

        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal(layers, await LayersAsync(fx, x.Org, part));
        Assert.Equal(cost, await PartCostAsync(fx, x.Org, part));
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, part, "scrap"));
    }

    [Fact] // OR61 replay: an override scrap beyond the layers sent twice with one operation id: one row, one set of consumption rows (1 from the layer, 2 uncovered), uncovered 2
    public async Task OR61_Replay_GivenSameOperationId_WhenShortfallScrapPostedTwice_ThenOneEffect()
    {
        var x = await CtxAsync(fx, "r17-r2-or61r");
        await NegativeFifoAsync(x);
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 1m, x.Each, 4.00m);
        var op = Guid.NewGuid().ToString();

        var first = await OverrideScrapAsync(fx, x, part, main, 3m, op);
        var second = await OverrideScrapAsync(fx, x, part, main, 3m, op);

        Assert.Equal(first, second);
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, part, "scrap"));
        Assert.Equal(2L, await ConsumptionCountAsync(fx, x.Org, part));
        Assert.Equal("2.0000", await UncoveredAsync(fx, x.Org, part));
    }

    // ============================================================================ OR58 current cut-over's uncovered consumptions

    // Expected red (2fcf0ee9): the forged uncovered consumption of the first cut-over's scrap has created_at after the third cut-over's
    // effective_at, so CostingReads.cs:46 lists it under the current cut-over.
    [Fact] // OR58: FIFO, an override scrap (2 uncovered) under the first cut-over; average; FIFO again (the part reopened by a receipt); an uncovered consumption row of the FIRST cut-over's scrap written after the new cut-over: the cost-layers consumptions list never shows a row of that scrap
    public async Task OR58_GivenUncoveredConsumptionOfEarlierCutover_WhenCreatedAfterNewCutover_ThenNotInCurrentFigures()
    {
        var x = await CtxAsync(fx, "r17-r2-or58");
        await NegativeFifoAsync(x);
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 1m, x.Each, 4.00m);
        var earlier = await OverrideScrapAsync(fx, x, part, main, 3m);
        Assert.Equal(["receive#1|1.0000|4.0000", "uncovered|2.0000|4.0000"], await ConsumptionsAsync(fx, x.Org, earlier)); // premise
        await SwitchAsync(x, "average", "Back to average for the audit (QA R17)");
        await SwitchAsync(x, "fifo", "FIFO again (QA R17)");
        await ReceiveOkAsync(x.Admin, part, main, 5m, x.Each, 6.00m); // reopens the part under the current cut-over (on hand -2: uncovered 2, then covered)

        var before = await StatusAsync(await x.Admin.GetAsync(CostLayers(part)), HttpStatusCode.OK, "GET cost layers before the forge");
        Assert.DoesNotContain(Items(before["consumptions"]), c => S(c, "transactionId") == earlier.ToString()); // control: by created_at today

        await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, """
            INSERT INTO app.part_cost_layer_consumption (org_id, id, part_id, layer_id, transaction_id, quantity_base, unit_cost_usd, created_by)
            VALUES (@o, uuidv7(), @p, NULL, @t, 1, 4.0000, @u)
            """, ("o", x.Org), ("p", part), ("t", earlier), ("u", x.O.Org.AdminId)), commit: true);

        var view = await StatusAsync(await x.Admin.GetAsync(CostLayers(part)), HttpStatusCode.OK, "GET cost layers after the forge");
        Assert.DoesNotContain(Items(view["consumptions"]), c => S(c, "transactionId") == earlier.ToString());
    }
}
