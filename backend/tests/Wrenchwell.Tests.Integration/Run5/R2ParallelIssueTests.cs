using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R2a, the issue of the last unit under parallel requests and the idempotent retry of an issue (INV-15-AC6, INV-15-AC7, WOM-21-R5-AC3,
/// INV-11-AC7 carried to the work order route as the coordinator ruled in R1). The lines are catalogue lines that are NOT reserved, so both
/// orders compete for the same on-hand unit (assumption Q9: issue is allowed from Planned). Deterministic: the outcome is counted, not timed.
/// Red until R2a exists.
/// </summary>
public sealed class R2ParallelIssueTests(TestDatabase fx)
{
    private Task<Wo> WAsync() => WoAsync(fx, "parallel");

    [Fact] // INV-15-AC6 / INV-11-AC7: 1 on hand, a line of 1 on each of two orders, 8 parallel issues (4 per order, different keys): exactly one succeeds, the rest are 409 or 422 (the same line already issued); on hand 0, never negative; one issue row; the two lines hold 1 issued in total
    public async Task INV15_AC6_GivenLastUnit_WhenEightParallelIssuesOnTwoOrders_ThenExactlyOneSucceeds()
    {
        var w = await WAsync();
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 1m);
        var woA = await OrderAsync(fx, w, title: "Parallel order A (R5 R2)");
        var woB = await OrderAsync(fx, w, title: "Parallel order B (R5 R2)");
        var lineA = await CatalogueLineAsync(w.Admin, woA, part, 1m, room);
        var lineB = await CatalogueLineAsync(w.Admin, woB, part, 1m, room);
        var targets = Enumerable.Range(0, 8).Select(i => i % 2 == 0 ? (Wo: woA, Line: lineA) : (Wo: woB, Line: lineB)).ToList();
        var clients = targets.Select(_ => w.Admin.Clone(fx.Api)).ToList();
        using var start = new ManualResetEventSlim(false);

        var tasks = targets.Select((t, i) => Task.Run(async () =>
        {
            start.Wait();
            var res = await IssueAsync(clients[i], t.Wo, t.Line, main, 1m);
            return (res.StatusCode, Text: await res.Content.ReadAsStringAsync());
        })).ToList();
        start.Set();
        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, results.Count(r => (int)r.StatusCode is >= 200 and < 300));
        var refused = results.Where(r => (int)r.StatusCode is < 200 or >= 300).ToList();
        Assert.Equal(7, refused.Count);
        Assert.All(refused, r => Assert.True(r.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity, $"refusal: {(int)r.StatusCode} {r.Text}"));
        Assert.Equal(0m, await OnHandAsync(fx, w.Org, part, main));
        Assert.Equal(1L, await LedgerRowsAsync(fx, w.Org, part, "issue"));
        Assert.Equal(1m, await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<decimal>(c,
            "SELECT sum(issued_quantity) FROM app.work_order_part_line WHERE id = ANY(@l)", ("l", new[] { lineA, lineB }))));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.stock_balance WHERE part_id = @p AND on_hand < 0", ("p", part)));
    }

    [Fact] // INV-15-AC7 / WOM-21-R5-AC3: an issue retried with the same X-Client-Operation-Id answers the first status and body (Idempotent-Replayed), posts ONE ledger row and ONE stock.issued audit, the line holds 1 issued; the same key with another body is 422
    public async Task INV15_AC7_GivenSameOperationId_WhenIssueRetried_ThenFirstAnswerAndOneRow()
    {
        var w = await WAsync();
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 3m, room);
        var op = Guid.NewGuid().ToString();
        var seq = await MaxSeqAsync(fx, w.Org);

        var first = await IssueAsync(w.Admin, wo, line, main, 1m, op);
        var firstText = await first.Content.ReadAsStringAsync();
        var second = await IssueAsync(w.Admin, wo, line, main, 1m, op);
        var secondText = await second.Content.ReadAsStringAsync();

        Assert.True(first.IsSuccessStatusCode, $"first issue: {(int)first.StatusCode} {firstText}");
        Assert.Equal(first.StatusCode, second.StatusCode);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(firstText), JsonNode.Parse(secondText)), $"same body: {firstText} vs {secondText}");
        Assert.True(second.Headers.Contains("Idempotent-Replayed"), "the replay is marked");
        Assert.Equal(1L, await LedgerRowsAsync(fx, w.Org, part, "issue"));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, Issued, seq));
        Assert.Equal(1m, Dec(await LineRowAsync(fx, w.Org, line), "issued_quantity"));
        Assert.Equal(4m, await OnHandAsync(fx, w.Org, part, main));

        await StatusAsync(await IssueAsync(w.Admin, wo, line, main, 2m, op), HttpStatusCode.UnprocessableEntity, "same key, other body");
        Assert.Equal(1L, await LedgerRowsAsync(fx, w.Org, part, "issue"));
    }
}
