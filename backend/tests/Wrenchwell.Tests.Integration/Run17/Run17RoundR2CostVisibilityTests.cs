using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16;
using static Wrenchwell.Tests.Integration.Run17.R17C;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R2 (FX17-12, OR53, RS): FIFO-derived costs (organization-wide layer figures) shown to a work_orders.view_costs holder at ONE site.
/// Grounded at 2fcf0ee9: CountService.cs:124/129 (review variance value), StockService.cs:188/192/199 (ledger unit cost and costing method),
/// TransferService.cs:494/518 (transfer line unit cost), StockLedger.cs:265 (StockPostResult.UnitCost) use InventoryAccess.CanSeeCostsAsync (any
/// site) instead of CanSeeCostsEverywhereAsync (InventoryAccess.cs:59). CONTRACT (the CSE16-1 / OR50 gate): under FIFO a one-site holder gets no
/// FIFO-derived unit cost or variance value (absent or null) on the count review line, the ledger rows posted under FIFO, the transfer line and
/// a post result; an all-sites holder sees them; average-method figures are unchanged for the one-site holder (control). The person holds
/// inventory.view on all sites and, through a second assignment, work_orders.view_costs + inventory.adjust at Site A (or all sites).
/// </summary>
public sealed class Run17RoundR2CostVisibilityTests(TestDatabase fx)
{
    private sealed record World(Ctx X, Guid Part, Guid Main1, Guid Transfer, Guid Scrap, Guid OutRow, Guid Sheet);

    /// <summary>10 at 2.00 in Site A storeroom 1; 2 shipped to storeroom 2; a scrap of 1; a count of storeroom 1 at 6 against 7 (variance -1), submitted.</summary>
    private async Task<World> WorldAsync(string key, bool fifo)
    {
        var x = await CtxAsync(fx, key);
        if (fifo) await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (room1, main1) = await StoreroomAsync(fx, x, x.SiteA);
        var (room2, main2) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main1, 10m, x.Each, 2.00m);
        var t = await CreateTransferOkAsync(x.Admin, room1, room2, TransferLine(part, main1, main2, 2m));
        await OkAsync(await ShipAsync(x.Admin, Id(t)), "ship 2");
        var scrap = await ScrapOkAsync(fx, x, part, main1, 1m);
        var (sheet, _) = await SubmittedCountAsync(x.Admin, room1, _ => 6m, part);
        var outRow = await OutRowAsync(fx, x.Org, FirstLineId(t));
        Assert.Equal(fifo ? "2.0000|fifo" : "2.0000|average", await RowCostAsync(fx, x.Org, scrap)); // premise: the method of the rows
        return new World(x, part, main1, Id(t), scrap, outRow, sheet);
    }

    /// <summary>The four reads: review variance value, the scrap and shipping ledger rows' unit cost, the transfer line unit cost; "null" when absent.</summary>
    private async Task<string[]> ReadsAsync(ApiClient c, World w)
    {
        var review = await StatusAsync(await CountReviewAsync(c, w.Sheet), HttpStatusCode.OK, "GET count review");
        var line = ReviewLines(review).Single(l => S(l, "partId") == w.Part.ToString());
        var rows = await ListAsync(c, $"{Transactions}?partId={w.Part}");
        var transfer = await StatusAsync(await c.GetAsync($"{Transfers}/{w.Transfer}"), HttpStatusCode.OK, "GET transfer");
        static string T(JsonNode? n) => n?.ToJsonString() ?? "null";
        return
        [
            "review varianceValueUsd=" + T(line["varianceValueUsd"]),
            "ledger scrap unitCostUsd=" + T(rows.Single(r => Id(r) == w.Scrap)["unitCostUsd"]),
            "ledger transfer_out unitCostUsd=" + T(rows.Single(r => Id(r) == w.OutRow)["unitCostUsd"]),
            "transfer line unitCostUsd=" + T(Items(transfer["lines"]).Single()["unitCostUsd"]),
        ];
    }

    private async Task<JsonObject> PostScrapAsync(U who, World w, string? op = null) =>
        await StatusAsync(await ScrapAsync(who.Client, AdjustBody(w.Part, w.Main1, 1m, w.X.Each, await ReasonAsync(fx, w.X.Org)), op), HttpStatusCode.Created, "scrap 1 (post result)");

    private static JsonNode? PostedCost(JsonObject posted) => (posted["transaction"] as JsonObject)?["unitCostUsd"];

    // Expected red (2fcf0ee9): the one-site holder reads every figure (CanSeeCostsAsync passes on Site A's view_costs).
    [Fact] // OR53 (with the all-sites control): FIFO; view_costs at Site A only: no variance value on the review line, no unit cost on the FIFO scrap and shipping rows, on the transfer line or on the holder's own scrap post result; view_costs on all sites: every figure shown
    public async Task OR53_GivenViewCostsAtOneSite_WhenFifoFiguresRead_ThenAbsentAndAllSitesHolderSeesThem()
    {
        var w = await WorldAsync("r17-r2-or53", fifo: true);
        var oneSite = await CostViewerAsync(fx, w.X, "r17or53a", [w.X.SiteA]);
        var allSites = await CostViewerAsync(fx, w.X, "r17or53all", []);

        var seen = await ReadsAsync(allSites.Client, w);
        Assert.All(seen, r => Assert.DoesNotContain("=null", r, StringComparison.Ordinal)); // control first: the figures exist
        Assert.NotNull(PostedCost(await PostScrapAsync(allSites, w)));

        var hidden = await ReadsAsync(oneSite.Client, w);
        Assert.All(hidden, r => Assert.EndsWith("=null", r, StringComparison.Ordinal));
        var posted = await PostScrapAsync(oneSite, w);
        Assert.True(PostedCost(posted) is null, $"post result: no FIFO unit cost for view_costs at one site; got {posted.ToJsonString()}");
    }

    // Control (green at 2fcf0ee9 and after the fix): average-method figures are unchanged for the one-site holder.
    [Fact] // OR53 control: average method; view_costs at Site A only: the review variance value, the scrap and shipping rows' unit cost, the transfer line cost and the post result cost are shown as today
    public async Task OR53_Control_GivenAverageMethod_WhenOneSiteHolderReads_ThenCostsShown()
    {
        var w = await WorldAsync("r17-r2-or53avg", fifo: false);
        var oneSite = await CostViewerAsync(fx, w.X, "r17or53avg", [w.X.SiteA]);

        var reads = await ReadsAsync(oneSite.Client, w);

        static decimal? V(string r) => r.Split('=')[1] is var v && v != "null" ? decimal.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : null;
        Assert.Equal([-2.00m, 2.0000m, 2.0000m, 2.0000m], reads.Select(V).ToArray());
        Assert.Equal(2.0000m, PostedCost(await PostScrapAsync(oneSite, w))!.GetValue<decimal>());
    }

    [Fact] // OR53 cross-org: A's one-site cost holder asking for organization B's count review, transfer or posting a scrap of B's part answers 404; B's ledger unchanged
    public async Task OR53_CrossOrg_GivenOtherOrgRecords_WhenOneSiteHolderReadsOrPosts_Then404()
    {
        var a = await CtxAsync(fx, "r17-r2-or53x");
        var holder = await CostViewerAsync(fx, a, "r17or53x", [a.SiteA]);
        var b = await WorldAsync("r17-r2-or53x-beta", fifo: true);
        var rows = await LedgerRowsAsync(fx, b.X.Org, b.Part);

        Assert.Equal(HttpStatusCode.NotFound, (await CountReviewAsync(holder.Client, b.Sheet)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await holder.Client.GetAsync($"{Transfers}/{b.Transfer}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ScrapAsync(holder.Client, AdjustBody(b.Part, b.Main1, 1m, a.Each, await ReasonAsync(fx, a.Org)))).StatusCode);
        Assert.DoesNotContain(await ListAsync(holder.Client, $"{Transactions}?partId={b.Part}"), r => Id(r) == b.Scrap);
        Assert.Equal(rows, await LedgerRowsAsync(fx, b.X.Org, b.Part));
    }

    // Expected red (2fcf0ee9) on the cost only: the replay answers the first body, which carries the FIFO unit cost.
    [Fact] // OR53 replay: the one-site holder's scrap sent twice with one operation id answers the first result (one row) and neither answer carries a FIFO unit cost
    public async Task OR53_Replay_GivenSameOperationId_WhenOneSiteHolderScrapsTwice_ThenOneRowAndNoFifoCost()
    {
        var w = await WorldAsync("r17-r2-or53r", fifo: true);
        var oneSite = await CostViewerAsync(fx, w.X, "r17or53r", [w.X.SiteA]);
        var scraps = await LedgerRowsAsync(fx, w.X.Org, w.Part, "scrap");
        var op = Guid.NewGuid().ToString();

        var first = await PostScrapAsync(oneSite, w, op);
        var second = await PostScrapAsync(oneSite, w, op);

        Assert.Equal(TxId(first), TxId(second));
        Assert.Equal(scraps + 1, await LedgerRowsAsync(fx, w.X.Org, w.Part, "scrap"));
        Assert.True(PostedCost(first) is null && PostedCost(second) is null, $"no FIFO unit cost in either answer; got {first.ToJsonString()} / {second.ToJsonString()}");
    }
}
