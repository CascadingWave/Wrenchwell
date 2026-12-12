using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R1b;
using static Wrenchwell.Tests.Integration.Run4.R2Pm;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R2b, the PM origin chip of scr-wom-detail (PMS-01; PM spec 10.1 "PM origin chip (number, cycle due date, link to scr-pm-detail)").
/// GET /api/v1/work-orders/{id} carries pmScheduleNumber and pmScheduleName (and pmCycleDueDate) next to the existing pmScheduleId.
/// The order is linked the way the R3 generator will link it: an ordinary order through the API, then pm_schedule_id set by superuser SQL
/// with triggers off (R2Pm.LinkOrderAsync, A4). No pm_cycle row exists in R2 (the generator is R3), so pmCycleDueDate stays null here.
/// </summary>
public sealed class PmOriginViewTests(TestDatabase fx)
{
    private const string Key = "r4pm-origin";

    private Task<Ctx> CtxAsync() => SetupAsync(fx, Key);

    private static async Task<JsonObject> OrderViewAsync(ApiClient c, Guid wo) => await R1b.OkAsync(await c.GetAsync($"/api/v1/work-orders/{wo}"), "GET work order");

    [Fact] // PMS-01 origin chip: an order linked to a PM shows the PM's number and name in the work order view (PmScheduleId already there)
    public async Task PMS01_Origin_GivenAnOrderLinkedToAPm_WhenTheOrderIsRead_ThenItCarriesThePmNumberAndName()
    {
        var c = await CtxAsync();
        var asset = await AssetAsync(c, c.X.S.PumpClass, c.X.S.Room1);
        var name = R2Pm.Unique("Origin PM");
        var pm = await ActiveAsync(c, Input(c, name, targets: [AssetTarget(asset, c.Site)]));
        var pmId = R1b.Id(pm);
        var number = (string?)pm["number"];
        Assert.False(string.IsNullOrWhiteSpace(number), "the PM has a number");
        var wo = WoQa.Id(await WoQa.CreateOkAsync(c.Admin, WoQa.NewWo(c.X, "Origin chip order (synthetic)", type: c.X.TypeRoutinePm, assets: [asset])));
        Assert.Equal(1, await LinkOrderAsync(fx, wo, pmId));

        var view = await OrderViewAsync(c.Admin, wo);

        Assert.Equal(pmId.ToString(), (string?)view["pmScheduleId"]);
        Assert.Equal(number, (string?)view["pmScheduleNumber"]);
        Assert.Equal(name, (string?)view["pmScheduleName"]);
        Assert.Null(view["pmCycleDueDate"]); // null until the R3 generator records a cycle
    }

    [Fact] // negative control: a manual order (no PM) answers the three fields as null, so the screen shows no chip
    public async Task PMS01_Origin_GivenAManualOrder_WhenRead_ThenThePmFieldsAreNull()
    {
        var c = await CtxAsync();
        var wo = WoQa.Id(await WoQa.CreateOkAsync(c.Admin, WoQa.NewWo(c.X, "Manual order without PM (synthetic)")));

        var view = await OrderViewAsync(c.Admin, wo);

        Assert.Null(view["pmScheduleId"]);
        Assert.Null(view["pmScheduleNumber"]);
        Assert.Null(view["pmScheduleName"]);
        Assert.Null(view["pmCycleDueDate"]);
    }
}
