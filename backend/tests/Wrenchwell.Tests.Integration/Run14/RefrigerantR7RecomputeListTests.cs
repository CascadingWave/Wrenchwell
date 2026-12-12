using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R7;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R7 (H32; M256, F1472, written red first): after an accept, GET /calculations/recompute-requests lists the request of the imported
/// history row (triggerRunId null, sourceKind imported_history_row, sourceId the row) instead of failing or leaving it out; the walkthrough
/// waits on this list. Fixed dates, synthetic data.
/// </summary>
public sealed class RefrigerantR7RecomputeListTests(TestDatabase fx)
{
    [Fact] // F1472 / M256: the accept's request is listed with its source and no trigger run
    public async Task F1472_GivenAcceptedImport_WhenRecomputeRequestsListed_ThenSourceRequestShown()
    {
        var l = await LeakWorldAsync(fx, "7r7rl1", method: "rolling_average", charge: "120.000");
        var sam = await WithVerbsAsync(fx, l.W, "SamR", [l.W.Plant1], "refrigerant.view", "refrigerant.create", AcceptVerb, "refrigerant.import", "imports.view", "imports.create");
        Now = T(Date(10, 1), 9);
        var tag = await TagAsync(fx, l.Org, l.A);
        await CommittedAsync(l.Dana, HistoryCsv((tag, Date(3, 10), 18, 0, "R-404A", "leak_service", "list line")));
        var row = RowId((await StagedAsync(fx, l.Org, l.A)).Single());
        await R9Calc.OkAsync(await AcceptAsync(sam.Client, row), "Sam accepts the row");
        var res = await l.Dana.GetAsync(R9Calc.Recompute + "?state=pending");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"the recompute requests list answers: {(int)res.StatusCode} {text}");
        var items = await R9Calc.ListAsync(l.Dana, R9Calc.Recompute + "?state=pending");
        var mine = items.Where(i => R9Calc.S(i, "sourceId") == row.ToString()).ToList();
        Assert.True(mine.Count == 1, $"the accept's request is listed once with its source: {text[..Math.Min(800, text.Length)]}");
        Assert.Equal("imported_history_row", R9Calc.S(mine[0], "sourceKind"));
        Assert.Null(R9Calc.S(mine[0], "triggerRunId"));
    }
}
