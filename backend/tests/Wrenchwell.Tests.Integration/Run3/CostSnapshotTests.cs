using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R6aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R6a, cost roll-up and the snapshot at close (WOM-18 AC1, AC3, AC4, AC5 data; contract F96; Closeout spec 9.1 as overruled for
/// parts): labour = sum of time entry rate snapshots x hours; entries without a rate counted and incomplete_cost set; parts "Not
/// available" (never 0) and excluded from the total ("Parts not included"); other = sum of other cost lines; snapshot per closeout round;
/// the order's cost columns keep the FIRST close. GET /work-orders/{id}/cost needs work_orders.view_costs. Shapes: <see cref="R6aQa"/> H11.
/// </summary>
public sealed class CostSnapshotTests(TestDatabase fx)
{
    private static decimal? Labor(JsonObject o) => Num(o, "laborCost", "laborUsd", "labor", "laborCostUsd");

    private static decimal? Other(JsonObject o) => Num(o, "otherCost", "otherUsd", "other", "otherCostUsd");

    private static decimal? Total(JsonObject o) => Num(o, "totalCost", "totalUsd", "total", "totalCostUsd");

    private static decimal? Parts(JsonObject o) => Num(o, "partsCost", "partsUsd", "parts", "partsCostUsd");

    [Fact] // WOM-18-AC1 / F96: a role rate of 40 USD/h and 2 h logged by the technician: a planner sees labour 80.00 with the path to the entry and its 40.00 rate snapshot
    public async Task WOM18_AC1_GivenRateAndTwoHours_WhenPlannerOpensCost_ThenLabor80WithPath()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-cost-labor");
        await LaborRateAsync(fx, x, WoQa.Roles("TEC"), 40m);
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "lab", x.O.Org.SiteId);
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "pln");
        var wo = await R5aQa.InProgressAsync(fx, x, tec);
        var entry = await R5aQa.AddTimeOkAsync(tec.Client, wo, 2m);

        var cost = await CostAsync(pln.Client, wo);

        Assert.Equal(80.00m, Labor(cost));
        Assert.Equal("USD", (string?)cost["currency"]);
        var lines = R5aQa.Items(new JsonObject { ["items"] = (cost["lines"] ?? cost["laborLines"] ?? cost["entries"])?.DeepClone() });
        var line = Assert.Single(lines, l => (string?)(l["timeEntryId"] ?? l["id"]) == entry.ToString());
        Assert.Equal(40.00m, Num(line, "rateSnapshotUsd", "rate", "rateUsd"));
        Assert.Equal(2m, Num(line, "hours"));
    }

    [Fact] // WOM-18-AC3 / F96 / D13: placeholder part lines (even with an entered unit cost) give parts "Not available", never 0; the total is labour + other and says parts are not included
    public async Task WOM18_AC3_GivenPartLinesWithUnitCost_WhenCostShown_ThenPartsNotAvailableAndExcludedFromTotal()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-cost-parts");
        await LaborRateAsync(fx, x, WoQa.Roles("TEC"), 40m);
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "prt", x.O.Org.SiteId);
        var wo = await R5aQa.InProgressAsync(fx, x, tec);
        await R5aQa.AddTimeOkAsync(tec.Client, wo, 1m);
        await R5aQa.CreatedOrOkAsync(await R5aQa.AddPartAsync(x.Admin, wo, R5aQa.PartBody("Mechanical seal 35 mm", 1m, unitCostUsd: 120m)), "part line with a unit cost");
        var category = await R4Assets.ListValueAsync(fx, x.Org, R5aQa.OtherCostCategory, (string)(await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT v.code FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id WHERE l.name_normalized = 'other cost category' ORDER BY v.code LIMIT 1
            """))));
        await R5aQa.CreatedOrOkAsync(await R5aQa.AddOtherCostAsync(x.Admin, wo, "Crane hire", category, 15.50m), "other cost");

        var cost = await CostAsync(x.Admin, wo);
        var text = cost.ToJsonString();

        Assert.Null(Parts(cost));
        Assert.Contains("Not available", text, StringComparison.Ordinal);
        Assert.Equal(40.00m, Labor(cost));
        Assert.Equal(15.50m, Other(cost));
        Assert.Equal(55.50m, Total(cost)); // parts excluded, no price invented
        Assert.Contains("Parts not included", text, StringComparison.Ordinal);
        Assert.DoesNotMatch("\"parts[A-Za-z]*\"\\s*:\\s*0(\\.0+)?[,}]", text);
    }

    [Fact] // F96 / spec 9.1: a time entry without a rate is counted ("n entries without a rate") and the cost marked incomplete; it never counts as 0 silently
    public async Task WOM18_GivenEntryWithoutRate_WhenCostShown_ThenCountedAndIncomplete()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-cost-norate");
        await LaborRateAsync(fx, x, WoQa.Roles("TEC"), 40m);
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "nr", x.O.Org.SiteId);
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "nr");
        var wo = await R5aQa.InProgressAsync(fx, x, tec);
        await R5aQa.AddTimeOkAsync(tec.Client, wo, 2m);
        await R5aQa.AddTimeOkAsync(sup.Client, wo, 1m); // no supervisor rate

        var cost = await CostAsync(x.Admin, wo);

        Assert.Equal(80.00m, Labor(cost));
        Assert.Equal(1m, Num(cost, "entriesWithoutRate", "missingRateCount"));
        Assert.True((bool?)cost["incompleteCost"] ?? false, "incomplete cost flagged");
    }

    [Fact] // WOM-18-AC4: a technician, an Operator and a Requester get 403 on the cost (the order view stays readable to the technician, with no cost field); organization B gets 404
    public async Task WOM18_AC4_GivenTechOperatorRequesterAndOrgB_WhenRequestingCost_Then403And404()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-cost-perm");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "cp", x.O.Org.SiteId);
        var opr = await R3bQa.UserAsync(fx, x, "OPR", "cp");
        var req = await R3bQa.UserAsync(fx, x, "REQ", "cp");
        var wo = await R5aQa.InProgressAsync(fx, x, tec);
        var b = await WoQa.SetupAsync(fx, "r6a-cost-perm-b");

        foreach (var (who, c) in new[] { ("technician", tec.Client), ("operator", opr.Client), ("requester", req.Client) })
        {
            await WoQa.RefusedAsync(await CostViewAsync(c, wo), HttpStatusCode.Forbidden, null, $"{who} reads the cost");
        }

        var view = await WoQa.ViewAsync(tec.Client, wo);
        Assert.Empty(R4bQa.MoneyKeys(view));
        await WoQa.RefusedAsync(await CostViewAsync(b.Admin, wo), HttpStatusCode.NotFound, null, "org B reads the cost");
    }

    [Fact] // F96 / F102 / WOM-18-AC5 data: at close the round's snapshot is written (labour, parts NULL, other, total, USD, incomplete flag, frozen time) and the order's cost columns carry it; the cost view then answers the frozen snapshot, never a zero total
    public async Task WOM18_GivenClose_WhenSnapshotWritten_ThenRoundAndOrderCarryFrozenCost()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-cost-snap");
        await LaborRateAsync(fx, x, WoQa.Roles("TEC"), 40m);
        var tec = await SignerAsync(fx, x, "TEC", "snap", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec, x.TypeRoutinePm, [await LowRiskAssetAsync(fx, x)]);
        await R5aQa.AddTimeOkAsync(tec.Client, wo, 2m);
        await CompleteOkAsync(tec.Client, wo, Closeout("nothing_found", whatWasDone: null));
        await WoQa.OkAsync(await CloseAsync(x.Admin, wo), "close");

        var round = await CloseoutRowAsync(fx, x.Org, wo);
        Assert.Equal(80.00m, (decimal?)round["labor_cost"]);
        Assert.Null(round["parts_cost"]);
        Assert.Equal(0m, (decimal?)round["other_cost"]);
        Assert.Equal(80.00m, (decimal?)round["total_cost"]);
        Assert.Equal("USD", (string?)round["currency"]);
        Assert.False((bool?)round["incomplete_cost"] ?? true);
        Assert.NotNull((string?)round["cost_frozen_at"]);
        var order = await OrderRowAsync(fx, x.Org, wo);
        Assert.Equal(80.00m, (decimal?)order["labor_cost"]);
        Assert.Equal(80.00m, (decimal?)order["total_cost"]);
        Assert.Null(order["parts_cost"]);
        Assert.NotNull((string?)order["cost_frozen_at"]);

        var cost = await CostAsync(x.Admin, wo);
        Assert.Equal(80.00m, Total(cost));
        Assert.True((bool?)cost["frozen"] ?? cost["frozenAt"] is not null, "the closed order answers the frozen snapshot");
    }

    [Fact] // F96 / INV-14 (WOM-31 AC4 groundwork): after a reopen (simulated in SQL; reopen is R6b) more time and a second close write a round-2 snapshot, but the order's cost columns keep the first close's figures
    public async Task WOM18_GivenSecondClose_WhenSnapshotWritten_ThenOrderKeepsFirstSnapshot()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-cost-first");
        await LaborRateAsync(fx, x, WoQa.Roles("TEC"), 40m);
        var tec = await SignerAsync(fx, x, "TEC", "first", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec, x.TypeRoutinePm, [await LowRiskAssetAsync(fx, x)]);
        await R5aQa.AddTimeOkAsync(tec.Client, wo, 2m);
        await CompleteOkAsync(tec.Client, wo, Closeout("nothing_found", whatWasDone: null));
        await WoQa.OkAsync(await CloseAsync(x.Admin, wo), "first close");
        await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c,
            "UPDATE app.work_order SET status = 'in_progress', reopen_count = reopen_count + 1, row_version = row_version + 1 WHERE id = @w", ("w", wo)), commit: true);

        await R5aQa.AddTimeOkAsync(tec.Client, wo, 1m);
        await CompleteOkAsync(tec.Client, wo, Closeout("found"));
        await WoQa.OkAsync(await CloseAsync(x.Admin, wo), "second close");

        Assert.Equal(120.00m, (decimal?)(await CloseoutRowAsync(fx, x.Org, wo))["labor_cost"]);
        var order = await OrderRowAsync(fx, x.Org, wo);
        Assert.Equal(80.00m, (decimal?)order["labor_cost"]);
        Assert.Equal(80.00m, (decimal?)order["total_cost"]);
    }
}
