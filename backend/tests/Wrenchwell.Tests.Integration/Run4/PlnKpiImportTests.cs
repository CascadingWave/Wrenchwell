using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R3Pm;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 PLN-14 AC4, imported half (the cancelled half is PmR3GapTests.PLN14_AC4): an imported historic order is excluded from the PM cycle
/// facts (KPI rows) by default and no row is ever deleted. The import goes through the Run 3 WOM-44 work order import (POST /api/v1/imports,
/// kind work_orders, staged then committed; R7aQa / R5Imports helpers). Assumptions (QA; the Developer rules at Gate 4 if they differ):
/// I1. "KPI rows" are the items of GET /api/v1/scheduling/pm/cycles (scheduling.view, no filters = the default view); an order is "in" the
///     facts when an item carries its id as workOrderId.
/// I2. The imported order sits on the same asset as an active PM whose one cycle was generated and completed, so the exclusion is not an
///     accident of an empty asset; the import runs after the completion so the sweep never sees it.
/// I3. The reader is a Planner of the PM's site (holds scheduling.view); the organization admin does the set-up and the import.
/// </summary>
public sealed class PlnKpiImportTests(TestDatabase fx)
{
    private static DateOnly T => TodayIn(Chicago);

    [Fact] // PLN-14-AC4 (imported half): an imported Closed historic order on an asset with a completed PM cycle: GET cycles lists the PM's cycle but no row for the imported order; the order exists with source import, kpi excluded; no pm_cycle references it; nothing deleted
    public async Task PLN14_AC4_GivenImportedHistoricOrder_WhenFactsRead_ThenExcludedByDefault()
    {
        var c = await CtxAsync(fx, "r4-pln14-imported");
        var asset = await NewAssetAsync(c);
        var pm = R1b.Id(await ActivateAsync(fx, c, Body(c, asset, R2Pm.Monthly(T.AddDays(5)), lead: 14)));
        await SweepAsync(c.Org);
        var pmWo = Gid(Assert.Single(await OrdersAsync(fx, c.Org, pm)), "id");
        var cycle = Gid(Assert.Single(await CyclesAsync(fx, c.Org, pm)), "id");
        await CompleteOkAsync(c.Admin, pmWo);
        Assert.Equal(PmCycleOutcomes.Completed, S(Assert.Single(await CyclesAsync(fx, c.Org, pm)), "outcome"));

        var legacy = "K" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        var code = await R7aQa.ShortCodeAsync(c.Admin, asset);
        var row = new R7aQa.ImportRow($"{legacy}-001", $"Historic belt change {legacy}", "Belt replaced (synthetic)", code, "corrective", "routine");
        var batch = await R5Imports.StageAsync(c.Admin, R7aQa.ImportKind, R7aQa.ImportCsv([row]), $"history-{legacy}.csv");
        var done = await R5Imports.CommitAsync(c.Admin, R5Imports.Id(batch));
        Assert.Equal(1, R5Imports.Count(done, "created"));
        var imported = await R7aQa.LegacyIdAsync(fx, c.Org, $"{legacy}-001");
        Assert.NotEqual(Guid.Empty, imported);

        // the imported order exists, Closed, source import, KPI-excluded, on the PM's asset, with no PM link
        var v = await WoQa.ViewAsync(c.Admin, imported);
        Assert.Equal("import", (string?)v["source"]);
        Assert.True((bool)v["imported"]!);
        Assert.True((bool)v["kpiExcluded"]!);
        Assert.Equal("closed", (string?)v["status"]);
        Assert.Contains(await OrdersOnAssetAsync(fx, c.Org, asset), o => Gid(o, "id") == imported);
        var dbRow = await OrderRowAsync(fx, c.Org, imported);
        Assert.Equal("import", S(dbRow, "source"));
        Assert.Null(dbRow["pm_schedule_id"]);
        Assert.Null(dbRow["pm_cycle_id"]);
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.pm_cycle WHERE work_order_id = @w", ("w", imported)));

        // the default cycle view (no filters) as a Planner holding scheduling.view: the PM's completed cycle is listed, the imported order is not
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "pln14imp", c.Site);
        var facts = await FactsOkAsync(planner.Client);
        var fact = Assert.Single(facts, f => (string?)f["id"] == cycle.ToString());
        Assert.Equal(pmWo.ToString(), (string?)fact["workOrderId"]);
        Assert.Equal(PmCycleOutcomes.Completed, (string?)fact["outcome"]);
        Assert.DoesNotContain(facts, f => (string?)f["workOrderId"] == imported.ToString());
        Assert.DoesNotContain(await FactsOkAsync(planner.Client, pm), f => (string?)f["workOrderId"] == imported.ToString());

        // no row is ever deleted: the imported order, the PM order and the cycle are all still there after the read
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.work_order WHERE id = @w", ("w", imported)));
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.work_order WHERE id = @w", ("w", pmWo)));
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.pm_cycle WHERE id = @id", ("id", cycle)));
    }
}
