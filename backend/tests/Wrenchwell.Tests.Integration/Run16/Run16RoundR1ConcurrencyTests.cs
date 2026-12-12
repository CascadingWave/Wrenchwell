using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R1, spec 9 (concurrency and replay; INV-14a-AC3, INV-14-AC3): layers are organization-wide per part while the advisory lock is per
/// storeroom, so the part_cost row lock serializes them: two issues of the last units from two storerooms never consume the same layer quantity;
/// eight parallel issues of one unit against six layered units post exactly six and never take a layer below zero; five retries of one issue with
/// one client operation id consume once (one ledger row, one consumption row); two administrators approving one draft at the same moment give
/// exactly one cut-over (the other 409 draft_not_pending). Deterministic outcomes only (counts and sums), never an ordering of winners.
/// </summary>
public sealed class Run16RoundR1ConcurrencyTests(TestDatabase fx)
{
    private async Task<Wo> FifoAsync(string key)
    {
        var w = await WoAsync(fx, key);
        await SwitchAsync(w.I, "fifo");
        return w;
    }

    /// <summary>Sends every request at the same moment, each on its own client (the R2ParallelIssueTests pattern); returns status and body.</summary>
    private async Task<(HttpStatusCode Status, string Text)[]> TogetherAsync(ApiClient template, params Func<ApiClient, Task<HttpResponseMessage>>[] sends)
    {
        var clients = sends.Select(_ => template.Clone(fx.Api)).ToList();
        using var start = new ManualResetEventSlim(false);
        var tasks = sends.Select((send, i) => Task.Run(async () =>
        {
            start.Wait();
            var res = await send(clients[i]);
            return (res.StatusCode, await res.Content.ReadAsStringAsync());
        })).ToList();
        start.Set();
        return await Task.WhenAll(tasks);
    }

    /// <summary>Per layer: original - remaining equals the sum of its consumption rows, and remaining never below zero.</summary>
    private async Task AssertLayersBalancedAsync(Guid org, Guid part)
    {
        Assert.Equal(0L, await fx.CountAsync(org, """
            SELECT count(*) FROM app.part_cost_layer l
            WHERE l.part_id = @p AND (l.remaining_qty < 0 OR l.original_qty - l.remaining_qty <>
                (SELECT coalesce(sum(k.quantity_base), 0) FROM app.part_cost_layer_consumption k WHERE k.org_id = l.org_id AND k.layer_id = l.id))
            """, ("p", part)));
    }

    [Fact] // spec 9.1 / INV-14a-AC3: storeroom 1 holds 1 (layer at 2.00), storeroom 2 holds 1 (layer at 3.00); two simultaneous issues, one from each: both post, the two rows cost 2.0000 and 3.0000 (never both the head layer), both layers exhausted
    public async Task Spec9_GivenLastUnitsInTwoStorerooms_WhenIssuedTogether_ThenEachLayerConsumedOnce()
    {
        var w = await FifoAsync("r16-conc-rooms");
        var part = await PartAsync(w.I);
        var (room1, main1) = await StoreroomAsync(fx, w.I, w.I.SiteA);
        var (room2, main2) = await StoreroomAsync(fx, w.I, w.I.SiteA);
        await ReceiveOkAsync(w.Admin, part, main1, 1m, w.I.Each, 2.00m);
        await ReceiveOkAsync(w.Admin, part, main2, 1m, w.I.Each, 3.00m);
        var woA = await OrderAsync(fx, w, title: "Parallel order A (R16 QA)");
        var woB = await OrderAsync(fx, w, title: "Parallel order B (R16 QA)");
        var lineA = await CatalogueLineAsync(w.Admin, woA, part, 1m, room1);
        var lineB = await CatalogueLineAsync(w.Admin, woB, part, 1m, room2);

        var answers = await TogetherAsync(w.Admin, c => IssueAsync(c, woA, lineA, main1, 1m), c => IssueAsync(c, woB, lineB, main2, 1m));

        Assert.All(answers, a => Assert.True((int)a.Status is >= 200 and < 300, $"each storeroom issues its own last unit: {(int)a.Status} {a.Text}"));
        var costs = new[] { await RowCostAsync(fx, w.Org, await IssueRowAsync(fx, w.Org, lineA)), await RowCostAsync(fx, w.Org, await IssueRowAsync(fx, w.Org, lineB)) }
            .Select(c => c.Split('|')[0]).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["2.0000", "3.0000"], costs);
        Assert.Empty(await OpenLayersAsync(fx, w.Org, part));
        await AssertLayersBalancedAsync(w.Org, part);
        await AssertInvariantAsync(fx, w.Org, part, "after both issues");
    }

    [Fact] // spec 9.1, 9.2: layers 3 at 2.00 and 3 at 3.00 in one bin; eight parallel issues of 1 (distinct operation ids): exactly six post, two are refused 409, consumption totals 6, no layer below zero, every layer balanced
    public async Task Spec9_GivenSixLayeredUnits_WhenEightParallelIssues_ThenNeverOverConsumed()
    {
        var w = await FifoAsync("r16-conc-eight");
        var part = await PartAsync(w.I);
        var (room, main) = await StoreroomAsync(fx, w.I, w.I.SiteA);
        await ReceiveOkAsync(w.Admin, part, main, 3m, w.I.Each, 2.00m);
        await ReceiveOkAsync(w.Admin, part, main, 3m, w.I.Each, 3.00m);
        var targets = new List<(Guid Wo, Guid Line)>();
        for (var i = 0; i < 8; i++)
        {
            var wo = await OrderAsync(fx, w, title: $"Parallel order {i + 1} (R16 QA)");
            targets.Add((wo, await CatalogueLineAsync(w.Admin, wo, part, 1m, room)));
        }

        var answers = await TogetherAsync(w.Admin, [.. targets.Select(t => (Func<ApiClient, Task<HttpResponseMessage>>)(c => IssueAsync(c, t.Wo, t.Line, main, 1m)))]);

        Assert.Equal(6, answers.Count(a => (int)a.Status is >= 200 and < 300));
        var refused = answers.Where(a => (int)a.Status is < 200 or >= 300).ToList();
        Assert.Equal(2, refused.Count);
        Assert.All(refused, r => Assert.True(r.Status is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity, $"refusal: {(int)r.Status} {r.Text}"));
        Assert.Equal(6m, await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<decimal>(c, "SELECT coalesce(sum(quantity_base), 0) FROM app.part_cost_layer_consumption WHERE part_id = @p", ("p", part))));
        Assert.Empty(await OpenLayersAsync(fx, w.Org, part));
        Assert.Equal(0m, await OnHandAsync(fx, w.Org, part, main));
        await AssertLayersBalancedAsync(w.Org, part);
        await AssertInvariantAsync(fx, w.Org, part, "after the parallel issues");
    }

    [Fact] // spec 9.3 / INV-14a-AC3: the same issue of 1 sent five times with ONE operation id consumes once: one ledger row, one consumption row, remaining 4 of 5
    public async Task Spec9_GivenOneOperationId_WhenIssueReplayedFiveTimes_ThenConsumedOnce()
    {
        var w = await FifoAsync("r16-conc-replay");
        var part = await PartAsync(w.I);
        var (room, main) = await StoreroomAsync(fx, w.I, w.I.SiteA);
        await ReceiveOkAsync(w.Admin, part, main, 5m, w.I.Each, 2.00m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 1m, room);
        var op = Guid.NewGuid().ToString();

        for (var i = 0; i < 5; i++)
            await OkAsync(await IssueAsync(w.Admin, wo, line, main, 1m, op), $"replay {i + 1}");

        Assert.Equal(1L, await LedgerRowsAsync(fx, w.Org, part, "issue"));
        Assert.Equal(1L, await ConsumptionCountAsync(fx, w.Org, part));
        Assert.Equal(["receive 4.0000@2.0000"], await OpenLayersAsync(fx, w.Org, part));
        await AssertLayersBalancedAsync(w.Org, part);
    }

    [Fact] // spec 9.3 (receive replay): a manual receipt sent three times with one operation id creates one ledger row and one layer
    public async Task Spec9_GivenOneOperationId_WhenReceiptReplayed_ThenOneLayer()
    {
        var w = await FifoAsync("r16-conc-replay");
        var part = await PartAsync(w.I);
        var (_, main) = await StoreroomAsync(fx, w.I, w.I.SiteA);
        var op = Guid.NewGuid().ToString();

        for (var i = 0; i < 3; i++)
            Assert.True((await ReceiveAsync(w.Admin, ReceiveBody(part, main, 4m, w.I.Each, 2.25m), op)).IsSuccessStatusCode, $"receipt replay {i + 1}");

        Assert.Equal(1L, await LedgerRowsAsync(fx, w.Org, part, "receive"));
        Assert.Equal(["1|receive|4.0000|4.0000|2.2500|open"], await LayersAsync(fx, w.Org, part));
    }

    [Fact] // spec 9.4 / INV-14-AC3: two administrators (neither the drafter) approve one draft at the same moment: exactly one 200, the other 409 draft_not_pending; exactly one cut-over and one cutover audit row
    public async Task Spec9_GivenOneDraft_WhenTwoApproversRace_ThenOneCutover()
    {
        var x = await CtxAsync(fx, "r16-conc-approve");
        var third = await x.UserAsync(fx, "r16admin3", BaselineRoles.Administrator);
        var draft = await DraftOkAsync(x.Admin, "fifo");
        var seq = await MaxSeqAsync(fx, x.Org);

        var clients = new[] { x.Admin2.Clone(fx.Api), third.Client.Clone(fx.Api) };
        using var start = new ManualResetEventSlim(false);
        var tasks = clients.Select(c => Task.Run(async () =>
        {
            start.Wait();
            var res = await ApproveAsync(c, draft);
            return (res.StatusCode, Text: await res.Content.ReadAsStringAsync());
        })).ToList();
        start.Set();
        var answers = await Task.WhenAll(tasks);

        Assert.Equal(1, answers.Count(a => a.StatusCode == HttpStatusCode.OK));
        var loser = Assert.Single(answers, a => a.StatusCode != HttpStatusCode.OK);
        Assert.True(loser.StatusCode == HttpStatusCode.Conflict && loser.Text.Contains("draft_not_pending", StringComparison.Ordinal), $"the second approver: 409 draft_not_pending, got {(int)loser.StatusCode} {loser.Text}");
        Assert.Single(await CutoverRowsAsync(fx, x.Org));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, CutoverEvent, seq));
        Assert.Equal("fifo", (string?)(await SettingsAsync(x.Admin))["costingMethod"]);
    }
}
