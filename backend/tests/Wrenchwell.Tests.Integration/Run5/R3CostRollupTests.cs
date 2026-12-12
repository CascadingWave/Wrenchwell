using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R3a, parts cost in the order cost and the project roll-up (WOM-62-R5-AC1, AC3, AC4, AC5, INV-18-AC7 partly; r3_design.md section 4 "Work",
/// RS11, K219): an order closed now (after the inventory.costing parts_cost_cutover) whose used / issued lines all carry a cost has a parts cost;
/// a text line without a cost keeps the order at "Not available" (never 0); the project roll-up sums the known orders (100 + 50) and counts the
/// order closed before the cutover (frozen parts cost NULL, as a Run 4 order) as "not available for 1 order"; a caller without
/// work_orders.view_costs gets no money key. The order closed "before the cutover" is set up after its close as the superuser with triggers
/// off (closeout and order parts_cost NULL, last_closed_at back-dated): persisted edge state the API cannot express (the R8 set-up pattern).
/// Parts are issued at 10.0000 per unit. Red until R3a exists.
/// </summary>
public sealed class R3CostRollupTests(TestDatabase fx)
{
    private static async Task<JsonObject> CostAsync(ApiClient c, Guid wo) => await StatusAsync(await c.GetAsync($"{WorkOrders}/{wo}/cost"), HttpStatusCode.OK, "GET order cost");

    /// <summary>An order closed through the closeout with one catalogue line of <paramref name="quantity"/> issued at 10.0000 (optionally linked to a project first).</summary>
    private async Task<Guid> ClosedWithIssueAsync(Wo w, decimal quantity, Guid? project = null)
    {
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, quantity, cost: 10m);
        return await ClosedOrderAsync(fx, w, async o =>
        {
            if (project is { } p) await R8.LinkOkAsync(w.Admin, p, o);
            var line = await CatalogueLineAsync(w.Admin, o, part, quantity, room);
            await OkAsync(await IssueAsync(w.Admin, o, line, main, quantity), "issue");
        });
    }

    [Fact] // WOM-62-R5-AC1 / INV-18-AC7: an order closed now with 10 issued at 10.0000 carries parts cost 100.00 in its cost view
    public async Task WOM62_R5_AC1_GivenOrderClosedNowWithIssuedParts_WhenCostRead_ThenPartsCost()
    {
        var w = await WoAsync(fx, "r3-cost-known");

        var wo = await ClosedWithIssueAsync(w, 10m);

        var cost = await CostAsync(w.Admin, wo);
        Assert.Equal(100.00m, Num(cost, "partsCost"));
    }

    [Fact] // WOM-62-R5-AC4: an order closed now with a used text line that has no unit cost keeps parts "Not available" (null or absent, never 0) and partsIncluded false
    public async Task WOM62_R5_AC4_GivenUsedTextLineWithoutCost_WhenCostRead_ThenNotAvailable()
    {
        var w = await WoAsync(fx, "r3-cost-unknown");

        var wo = await ClosedOrderAsync(fx, w, async o =>
        {
            var view = await OkAsync(await AddLineAsync(w.Admin, o, LineBody(null, 1m, description: "Teflon tape 1/2 in (synthetic R3)", nonCatalogue: true)), "text line");
            await OkAsync(await w.Admin.PutAsync($"{WorkOrders}/{o}/part-lines/{Id(view)}",
                new Dictionary<string, object?> { ["state"] = "used", ["quantity"] = null, ["rowVersion"] = (int?)view["rowVersion"] ?? 1 }), "mark used");
        });

        var cost = await CostAsync(w.Admin, wo);
        Assert.Null(Num(cost, "partsCost"));
        Assert.NotEqual(true, (bool?)cost["partsIncluded"]);
    }

    [Fact] // WOM-62-R5-AC1 / AC3: a project with orders closed now at 100.00 and 50.00 parts and one order closed before the cutover (parts NULL) reads parts 150.00 and "not available for 1 order"
    public async Task WOM62_R5_AC3_GivenKnownAndPreCutoverOrders_WhenRollupRead_Then150AndNotAvailableForOne()
    {
        var c = await R8.CtxAsync(fx, "r5r3-rollup");
        var w = new Wo(await ForWoAsync(fx, c.X), c.X);
        var p = await R8.ProjectAsync(c);
        await ClosedWithIssueAsync(w, 10m, p);
        await ClosedWithIssueAsync(w, 5m, p);
        var old = await ClosedWithIssueAsync(w, 2m, p);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order_closeout SET parts_cost = NULL, total_cost = labor_cost + other_cost WHERE work_order_id = @w", ("w", old));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET parts_cost = NULL, first_closed_at = TIMESTAMPTZ '2026-10-15 12:00:00+00', last_closed_at = TIMESTAMPTZ '2026-10-15 12:00:00+00' WHERE id = @w", ("w", old));

        var r = await R8.RollupOkAsync(c.Admin, p);

        Assert.Equal(150.00m, R8.Num(r, "partsCost", "partsCostUsd"));
        Assert.Equal(1m, R8.Num(r, "partsNotAvailableCount"));
        Assert.Contains("not available for 1 order", ((string?)r["partsNote"] ?? string.Empty).ToLowerInvariant(), StringComparison.Ordinal);
    }

    [Fact] // WOM-62-R5-AC5: a caller with projects.view and work_orders.view but without view_costs gets no money key at all (parts included), while part counts still show
    public async Task WOM62_R5_AC5_GivenNoViewCosts_WhenRollupRead_ThenNoMoneyKeys()
    {
        var c = await R8.CtxAsync(fx, "r5r3-rollup-nocost");
        var w = new Wo(await ForWoAsync(fx, c.X), c.X);
        var p = await R8.ProjectAsync(c);
        await ClosedWithIssueAsync(w, 3m, p);
        var viewer = await R8.RoleUserAsync(fx, c, "r3nocost", [], "projects.view", "work_orders.view");

        var r = await R8.RollupOkAsync(viewer.Client, p);

        var keys = R8.AllKeys(r).ToHashSet(StringComparer.Ordinal);
        Assert.Empty(keys.Intersect(R8.MoneyKeys.Append("partsCost").Append("unitCostUsd").Append("lineCostUsd")));
        Assert.Equal(1m, R8.Num(r, "partLineCount"));
        Assert.Equal(30.00m, R8.Num(await R8.RollupOkAsync(c.Admin, p), "partsCost", "partsCostUsd")); // control: the cost holder sees it
    }
}
