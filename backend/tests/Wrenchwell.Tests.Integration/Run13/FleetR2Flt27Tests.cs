using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R2, FLT-27 (red first): a work order from the defects through the internal corrective-order path (the driver holds no work-order
/// right). Mode fleet.dvir.work_order_mode per_report (default: one order, a step per defect) or per_defect; type from the pack list, the type's
/// default priority, never from the driver; review-first as a display aid from group data; all or nothing in one transaction.
/// </summary>
public sealed class FleetR2Flt27Tests(TestDatabase fx)
{
    [Fact] // FLT-27-AC1: per_report, T-114 safety-critical, two defects (tires, lighting): one work order on T-114 linked to the report with two steps, safety flag from the vehicle, status draft, the type's default priority; records.dvirdefect.work_order_created names both defect entries
    public async Task FLT27_AC1_GivenPerReport_WhenTwoDefects_ThenOneOrderTwoStepsSafetyDraft()
    {
        var d = await DvirWorldAsync(fx, "27a1", safety: true);
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var answer = await DefectReportAsync(d.Jamal, d.T114, TireBulge, MarkerLamp);
        var id = IdOf(answer);
        var orders = await WorkOrdersOfAsync(fx, d.Org, id);
        var wo = Assert.Single(orders);
        Assert.Equal(1L, await WorkOrdersOnAssetAsync(fx, d.Org, d.T114));
        Assert.Equal(2L, await OrderStepsAsync(fx, d.Org, wo));
        var row = (await WorkOrderRowAsync(fx, d.Org, wo)).Split('|');
        Assert.Equal(("draft", "true"), (row[0], row[1]));
        Assert.Contains(row[2], new[] { "failed_step", "dvir_defect" });
        var defects = await DefectIdsAsync(fx, d.Org, id);
        var created = await PayloadAsync(fx, d.Org, WorkOrderCreated, id);
        foreach (var e in defects) Assert.Contains(e.ToString(), created, StringComparison.Ordinal);
        Assert.Contains("per_report", created, StringComparison.Ordinal);
        Assert.Equal(1L, await AuditAboutAsync(fx, d.Org, WorkOrderCreated, id));
    }

    [Fact] // FLT-27-AC2: per_defect approved for Depot North from 1 March: the same two-defect report on 9 March makes two work orders, each linked to the report and to one defect entry, and the answer shows both order numbers
    public async Task FLT27_AC2_GivenPerDefect_WhenTwoDefects_ThenTwoOrdersEachLinked()
    {
        var d = await DvirWorldAsync(fx, "27a2");
        await SettingAsync(d.W, WorkOrderMode, "per_defect", d.North, D(3, 1));
        await MoveAsync(fx, d.W, At(3, 9, 7));
        var answer = await DefectReportAsync(d.Jamal, d.T114, TireBulge, MarkerLamp);
        var id = IdOf(answer);
        var orders = await WorkOrdersOfAsync(fx, d.Org, id);
        Assert.Equal(2, orders.Length);
        var refs = (await fx.AsAppAsync(d.Org, c => Sql.RowsAsync(c,
            "SELECT coalesce(fields->>'work_order_ref', '') FROM app.pack_record_entry WHERE pack_record_id = @r AND entry_kind = 'defect' ORDER BY seq", ("r", id)))).ToList();
        Assert.Equal(2, refs.Distinct().Count());
        Assert.All(orders, o => Assert.Contains(refs, r => r.Contains(o.ToString(), StringComparison.OrdinalIgnoreCase)));
        var numbers = R9Calc.Items(answer["workOrders"]).Select(o => R9Calc.S(o, "number")).ToList();
        Assert.Equal(2, numbers.Count(n => !string.IsNullOrEmpty(n)));
    }

    [Fact] // FLT-27-AC3 (negative): a body with priority "High" and another workOrderTypeId: refused 422, or accepted with the type default and the default priority (nothing from the body is stored)
    public async Task FLT27_AC3_GivenPriorityAndTypeInBody_WhenPosted_ThenRefusedOrDefaultsOnly()
    {
        var d = await DvirWorldAsync(fx, "27a3");
        var urgent = await fx.ListValueAsync(d.Org, "Work order priority", "urgent");
        var project = await fx.ListValueAsync(d.Org, "Work order type", "project");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var res = await PostAsync(d.Jamal.Client, DvirBody(d.T114, Now, [TireBulge], d.Jamal.Pin, change: b =>
        {
            b["priority"] = "High";
            b["priorityId"] = urgent;
            b["workOrderTypeId"] = project;
        }));
        if ((int)res.StatusCode == 422)
        {
            Assert.Equal(0L, await DvirCountAsync(fx, d.Org));
            return;
        }

        var id = IdOf(await R12Rec.CreatedAsync(res, "post with priority and type in the body"));
        var row = (await WorkOrderRowAsync(fx, d.Org, (await WorkOrdersOfAsync(fx, d.Org, id)).Single())).Split('|');
        Assert.NotEqual(project.ToString(), row[3]);
        Assert.NotEqual(urgent.ToString(), row[4]);
    }

    [Fact] // FLT-27-AC4: review_first is on for tires and off for horn: the tires defect carries reviewFirst on the answer, the stored entry and the shop list; the horn defect does not
    public async Task FLT27_AC4_GivenTiresAndHorn_WhenReported_ThenReviewFirstOnTiresOnly()
    {
        var d = await DvirWorldAsync(fx, "27a4");
        var sofia = await ShopLeadAsync(fx, d.W, "SofiaLead");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var answer = await DefectReportAsync(d.Jamal, d.T114, TireBulge, HornDead);
        var flags = R9Calc.Items(answer["defects"]).ToDictionary(x => R9Calc.S(x, "groupCode") ?? string.Empty, x => (bool?)x["reviewFirst"] ?? false);
        Assert.True(flags["tires"]);
        Assert.False(flags["horn"]);
        var stored = (await DefectRowsAsync(fx, d.Org, IdOf(answer))).Select(r => r.Split('|')).ToDictionary(p => p[2], p => p[3]);
        Assert.Equal(("true", "false"), (stored["tires"], stored["horn"]));
        Assert.Contains("reviewFirst", (await (await sofia.Client.GetAsync(ShopListPath(d.North))).Content.ReadAsStringAsync()), StringComparison.Ordinal);
        var groups = R9Calc.Items((await StartAsync(d.Jamal.Client, d.T114))["groups"]).ToDictionary(g => R9Calc.S(g, "code") ?? string.Empty, g => (bool?)g["reviewFirst"] ?? false);
        foreach (var g in GroupCodes) Assert.Equal(ReviewFirstGroups.Contains(g), groups[g]);
    }

    [Fact] // FLT-27-AC5: Bravo's user and an Alpha user at Depot South only reading GET /work-orders/{id} and the report's links get the unknown-id 404 body
    public async Task FLT27_AC5_GivenOrderFromReport_WhenBravoOrOutOfSiteReads_ThenSame404()
    {
        var d = await DvirWorldAsync(fx, "27a5");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var id = IdOf(await DefectReportAsync(d.Jamal, d.T114, TireBulge));
        var wo = (await WorkOrdersOfAsync(fx, d.Org, id)).Single();
        var bravo = await BravoFleetAsync(fx, d.W, "27a5");
        var bravoShop = await R4P.PersonAsync(fx, bravo, "BravoShop", [], "work_orders.view", "pack_records.view", "assets.view");
        var southShop = await R4P.PersonAsync(fx, d.W.X, "SouthShop", [d.South], "work_orders.view", "pack_records.view", "assets.view");
        foreach (var c in new[] { bravoShop.Client, southShop.Client })
        {
            await SameNotFoundAsync(() => c.GetAsync($"{Wo}/{Guid.CreateVersion7()}"), () => c.GetAsync($"{Wo}/{wo}"), "read the work order");
            await SameNotFoundAsync(() => c.GetAsync(R12Rec.LinksPath(Guid.CreateVersion7())), () => c.GetAsync(R12Rec.LinksPath(id)), "read the report links");
        }
    }

    [Fact] // FLT-27-AC5 NC1/NC2: the Alpha shop lead at Depot North reads the work order (200) and the report links list it
    public async Task NC1_FLT27_AC5_GivenShopLead_WhenReadingOrderAndLinks_ThenServed()
    {
        var d = await DvirWorldAsync(fx, "27a5n");
        var sofia = await ShopLeadAsync(fx, d.W, "SofiaLead");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var id = IdOf(await DefectReportAsync(d.Jamal, d.T114, TireBulge));
        var wo = (await WorkOrdersOfAsync(fx, d.Org, id)).Single();
        await R9Calc.OkAsync(await sofia.Client.GetAsync($"{Wo}/{wo}"), "NC1: the shop lead reads the order");
        Assert.Contains(await R12Rec.LinksAsync(sofia.Client, id), l => R9Calc.G(l, "targetId") == wo); // NC2
    }

    [Fact] // FLT-27-AC6: with the work-order writer failing after the report row is written, the post fails with a retry message and nothing is stored (report, entry, hold, link, order); the same X-Client-Operation-Id retried succeeds with exactly one order
    public async Task FLT27_AC6_GivenWorkOrderWriterFails_WhenPosted_ThenNothingThenRetryOneOrder()
    {
        var d = await DvirWorldAsync(fx, "27a6");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var op = Guid.NewGuid().ToString();
        var body = DvirBody(d.T114, Now, [TireBulge], d.Jamal.Pin);
        var failed = await WithInsertRefusedAsync(fx, "work_order", d.Org, () => PostAsync(d.Jamal.Client, body, op));
        Assert.False(failed.IsSuccessStatusCode, $"the post fails with its work order: {(int)failed.StatusCode}");
        Assert.True((int)failed.StatusCode >= 500 || failed.StatusCode == HttpStatusCode.Conflict, $"a retry answer (5xx or 409), not a validation error: {(int)failed.StatusCode}");
        Assert.Equal(0L, await DvirCountAsync(fx, d.Org));
        Assert.Equal(0L, await fx.CountAsync(d.Org, "SELECT count(*) FROM app.pack_record_entry"));
        Assert.Equal(0L, await fx.CountAsync(d.Org, "SELECT count(*) FROM app.pack_record_link"));
        Assert.Empty(await HoldRowsAsync(fx, d.Org, d.T114));
        Assert.Equal(0L, await WorkOrdersOnAssetAsync(fx, d.Org, d.T114));

        var id = IdOf(await PostedAsync(d.Jamal.Client, body, "the retry", op));
        Assert.Single(await WorkOrdersOfAsync(fx, d.Org, id));
        Assert.Equal(1L, await DvirCountAsync(fx, d.Org));
    }
}
