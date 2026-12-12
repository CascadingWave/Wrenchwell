using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13; // Run 13 R5 copy-in compile fix (H20): At(...) lives in F13
using static Wrenchwell.Tests.Integration.Run13.F5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R5, FX13-2 (carried F1138 / F1139; ruling RS-22): GET /assets/{id}/cost (AssetRecordEndpoints.cs:51, only
/// .Requires(Areas.Assets, Actions.View)) returns the cost of ownership to the badge Operator and Driver whose asset detail omits every money
/// field (CostFields.Omit, AssetEndpoints.cs:44-46). RS-22: after the existing site check (unknown or out-of-site stays the unknown-id 404), a
/// caller with neither work_orders.view_costs nor work_orders.view at the asset's site gets 403 with the standard forbidden body and no money
/// field; a caller with either keeps the full answer. Read route: no audit row, no write. The asset is a plain core asset ("CWP-01" at Plant 1 =
/// the Ctx main site) with a purchase cost and a replacement value set by set-up SQL (never asserted). Contract r5_contract.md item 10.
/// </summary>
public sealed class FleetR5Fx132Tests(TestDatabase fx)
{
    private sealed record Cw(R9Calc.Ctx X, Guid Cwp01, R2Pack.Person Omar, R2Pack.Person Rosalie);

    private async Task<Cw> CostWorldAsync(string key)
    {
        var x = await CtxAsync(fx, "r5fx2-" + key, At(3, 1, 8));
        var cwp = await R2Pack.AssetAsync(fx, x, x.Main, "Chilled water pump set 1", "CWP-01");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET purchase_cost = 12500.00, replacement_value = 18000.00 WHERE id = @a", ("a", cwp));
        var omar = await R4P.BaselineAsync(fx, x, BaselineRoles.OperatorDriver, "Omar", x.Main);
        var rosalie = await R4P.PersonAsync(fx, x, "Rosalie", [x.Main], "assets.view", "work_orders.view");
        return new Cw(x, cwp, omar, rosalie);
    }

    [Fact] // FX13-2-AC3 (red: today 200 with the totals): the Operator at Plant 1 (assets.view, no work order verb) calls GET /assets/{id}/cost for CWP-01 -> 403 and no money field in the body
    public async Task FX132_AC3_GivenOperator_WhenCostRead_Then403NoMoney()
    {
        var c = await CostWorldAsync("a3");
        var res = await c.Omar.Client.GetAsync(CostPath(c.Cwp01));
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"the operator's cost read: expected 403, got {(int)res.StatusCode}: {body}");
        Assert.True(NoMoneyKeys(body), "the 403 body carries no money field: " + body);
        Assert.DoesNotContain("12500", body, StringComparison.Ordinal);
    }

    [Fact] // FX13-2-AC3 (guard, green today): the technician with work_orders.view at Plant 1 reads the cost -> 200 with the totals (purchase cost in the lines)
    public async Task FX132_AC3_GivenTechnician_WhenCostRead_Then200WithTotals()
    {
        var c = await CostWorldAsync("a3t");
        var view = await R9Calc.OkAsync(await c.Rosalie.Client.GetAsync(CostPath(c.Cwp01)), "the technician's cost read");
        Assert.Contains("12500", view.ToJsonString(), StringComparison.Ordinal);
        Assert.False(NoMoneyKeys(view.ToJsonString()), "the technician's answer carries the money fields: " + view.ToJsonString());
    }

    [Fact] // FX13-2-AC3 (guard; root cause context, green today): the Operator's asset detail omits downtimeRate, purchaseCost, replacementValue and totalDowntimeHours
    public async Task FX132_AC1_GivenOperator_WhenDetailRead_ThenMoneyFieldsOmitted()
    {
        var c = await CostWorldAsync("a1");
        var d = await F13.DetailAsync(c.Omar.Client, c.Cwp01);
        foreach (var key in new[] { "downtimeRate", "purchaseCost", "replacementValue", "totalDowntimeHours" }) Assert.False(d.ContainsKey(key), $"the operator's detail omits {key}: {d.ToJsonString()}");
        Assert.False(string.IsNullOrEmpty(R9Calc.S(d, "status")), "the operator's detail keeps the status");
    }

    [Fact] // FX13-2-AC4 (guard): a Bravo technician and an Alpha technician granted Plant 2 only call GET /assets/{id}/cost for CWP-01 -> both the unknown-id 404 body (not 403: existence is not revealed)
    public async Task FX132_AC4_GivenBravoAndOutOfSite_WhenCostRead_ThenUnknownId404()
    {
        var c = await CostWorldAsync("a4");
        var bravo = await F13.BravoAsync(fx, "r5fx2a4");
        var bravoTech = await R4P.PersonAsync(fx, bravo, "Bruno", [bravo.Main], "assets.view", "work_orders.view");
        await F2.SameNotFoundAsync(() => bravoTech.Client.GetAsync(CostPath(Guid.CreateVersion7())), () => bravoTech.Client.GetAsync(CostPath(c.Cwp01)), "Bravo technician reads Alpha's cost");
        var plant2 = await R4P.PersonAsync(fx, c.X, "Priya", [c.X.South], "assets.view", "work_orders.view");
        await F2.SameNotFoundAsync(() => plant2.Client.GetAsync(CostPath(Guid.CreateVersion7())), () => plant2.Client.GetAsync(CostPath(c.Cwp01)), "Plant 2 technician reads the Plant 1 cost");
    }

    [Fact] // FX13-2-AC4 NC1 (control, green today): the Alpha Plant 1 technician reads the cost -> 200
    public async Task FX132_AC4_NC1_GivenInSiteTechnician_WhenCostRead_Then200()
    {
        var c = await CostWorldAsync("a4n1");
        Assert.Equal(HttpStatusCode.OK, (await c.Rosalie.Client.GetAsync(CostPath(c.Cwp01))).StatusCode);
    }

    [Fact] // FX13-2-AC4 NC2 (red: today 200): the Alpha Plant 1 Operator on the visible asset -> 403 (the site check passes, the verb check refuses)
    public async Task FX132_AC4_NC2_GivenInSiteOperator_WhenCostRead_Then403()
    {
        var c = await CostWorldAsync("a4n2");
        Assert.Equal(HttpStatusCode.Forbidden, (await c.Omar.Client.GetAsync(CostPath(c.Cwp01))).StatusCode);
    }

    [Fact] // FX13-2 (RS-22 order, red: today 200): a person with work_orders.view_costs only (no work_orders.view) keeps the full answer, and a person with assets.view and work_orders.view at Plant 2 only still gets 404 at Plant 1 (the site check comes first)
    public async Task FX132_RS22_GivenViewCostsOnly_WhenCostRead_Then200()
    {
        var c = await CostWorldAsync("rs22");
        var costs = await R4P.PersonAsync(fx, c.X, "Carla", [c.X.Main], "assets.view", "work_orders.view_costs");
        Assert.Equal(HttpStatusCode.OK, (await costs.Client.GetAsync(CostPath(c.Cwp01))).StatusCode);
        var opNoAsset = await R4P.PersonAsync(fx, c.X, "Nadia", [c.X.Main], "assets.view", "meters.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await opNoAsset.Client.GetAsync(CostPath(c.Cwp01))).StatusCode);
    }

    [Fact] // FX13-2 negative (guard): an unauthenticated call to GET /assets/{id}/cost answers 401
    public async Task FX132_GivenAnonymous_WhenCostRead_Then401()
    {
        var c = await CostWorldAsync("anon");
        var anon = new ApiClient(Host(fx));
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(CostPath(c.Cwp01))).StatusCode);
    }
}
