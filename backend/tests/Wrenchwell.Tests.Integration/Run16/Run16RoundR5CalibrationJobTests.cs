using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5, FX16-45 (R6 frontend not built; spec R5 4.14; grounding correction SA-R16-26: no Work.Contracts port is needed): the work order view
/// (GET /api/v1/work-orders/{id}) gains the additive member
///     calibrationJob: { kind, procedureText, instruments: [{ assetId, tag }] } | null
/// computed from the order's PM schedule (completes_calibration_kind = kind, procedure_revision = procedureText) and the order's assets that are
/// measuring instruments. Null when the order has no PM, the PM has no kind, no asset of the order is an instrument, or the caller lacks
/// inventory.view at the order's site. The frontend shows "Record calibration" per instrument on open orders for inventory.create holders (the
/// button is a frontend rule, wo-detail-r16.spec.ts). World: R15f.CalWorldAsync (Alpha 2027-03-02, food on at Plant 1), TH-12 an instrument at
/// Plant 1, a PM "TH-12 calibration" (kind calibration, procedure revision "SOP-12 rev 3") whose instance due 2027-03-01 is swept into an order.
/// Red first: AC1 (no calibrationJob member today). AC2 null cases pass trivially today (absent member reads null) and pin the rule after; AC3 pin.
/// </summary>
public sealed class Run16RoundR5CalibrationJobTests(TestDatabase fx)
{
    private const string Procedure = "SOP-12 rev 3";

    private async Task<Guid> SweptOrderAsync(E.W w, Guid pm, Guid asset)
    {
        var inst = await F6.InstanceAsync(fx, w, pm, asset, new DateOnly(2027, 3, 1));
        await R4Pm.SweepAsync(w.Org, Now);
        var ids = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT work_order_id::text FROM app.pm_cycle WHERE instance_id = @i AND work_order_id IS NOT NULL", ("i", inst)));
        Assert.True(ids.Count == 1, $"set-up: the sweep generated the PM's order, found {ids.Count}");
        return Guid.Parse(ids[0]);
    }

    private async Task<(E.W W, R6Q.AssetRef Th12, Guid Wo)> CalibrationOrderAsync(string key, string? kind = "calibration")
    {
        var (w, _) = await F6.CalWorldAsync(fx, key);
        var th12 = await F6.InstrumentAsync(fx, w, "TH-12");
        var input = await F6.PmInputAsync(fx, w, await F6.JobPlanAsync(w), [th12.Id], kind);
        input["procedureRevision"] = Procedure;
        var pm = await F6.ActivePmAsync(w, input);
        return (w, th12, await SweptOrderAsync(w, pm, th12.Id));
    }

    private static async Task<JsonNode?> JobAsync(ApiClient c, Guid wo) =>
        (await R9Calc.OkAsync(await R5Cal.OrderAsync(c, wo), "GET the work order"))["calibrationJob"];

    [Fact] // FX16-45-AC1 (red first): the order of a calibration PM on TH-12 read by Priya: calibrationJob {kind calibration, procedureText "SOP-12 rev 3", instruments [{assetId TH-12, tag TH-12's tag}]}
    public async Task FX16_45_AC1_GivenCalibrationPmOrder_WhenRead_ThenCalibrationJob()
    {
        var (w, th12, wo) = await CalibrationOrderAsync("r16-r5-cj1");
        var job = await JobAsync(w.Priya, wo);
        Assert.True(job is JsonObject, $"calibrationJob is an object on a calibration PM's order: {job?.ToJsonString() ?? "(absent or null)"}");
        Assert.Equal("calibration", R9Calc.S(job, "kind"));
        Assert.Equal(Procedure, R9Calc.S(job, "procedureText"));
        var instruments = R5Cal.Arr(job, "instruments");
        var one = Assert.Single(instruments);
        Assert.Equal(th12.Id.ToString(), R9Calc.S(one, "assetId"));
        Assert.Equal(th12.Tag, R9Calc.S(one, "tag"));
    }

    [Fact] // FX16-45-AC1 (kind accuracy_check): the kind is the PM's own value, not a literal
    public async Task FX16_45_AC1_GivenAccuracyCheckPm_WhenRead_ThenKindFollowsPm()
    {
        var (w, _, wo) = await CalibrationOrderAsync("r16-r5-cj1k", "accuracy_check");
        Assert.Equal("accuracy_check", R9Calc.S(await JobAsync(w.Priya, wo), "kind"));
    }

    [Fact] // FX16-45-AC2: an ordinary PM order on TH-12 (no kind), a corrective order on TH-12 (no PM) and a corrective order on a non-instrument asset: calibrationJob null in each
    public async Task FX16_45_AC2_GivenNoKindNoPmOrNoInstrument_WhenRead_ThenNull()
    {
        var (w, th12, plain) = await CalibrationOrderAsync("r16-r5-cj2", kind: null);
        Assert.Null(await JobAsync(w.Priya, plain));
        Assert.Null(await JobAsync(w.Priya, await E.OrderAsync(fx, w, th12)));
        var mixer = await E.AssetAsync(fx, w, "Mixer", "MIX-02");
        Assert.Null(await JobAsync(w.Priya, await E.OrderAsync(fx, w, mixer)));
    }

    [Fact] // FX16-45-AC2 (permission): Wes reads the calibration PM's order with work_orders.view and assets.view at Plant 1 but no inventory.view: 200 and calibrationJob null; control: Ivy (plus inventory.view) gets it
    public async Task FX16_45_AC2_GivenNoInventoryView_WhenRead_ThenNullAndControl()
    {
        var (w, _, wo) = await CalibrationOrderAsync("r16-r5-cj2p");
        var wes = await R4P.PersonAsync(fx, w.X, "Wes", [w.Plant1], "work_orders.view", "assets.view");
        Assert.Null(await JobAsync(wes.Client, wo));
        var ivy = await R4P.PersonAsync(fx, w.X, "Ivy", [w.Plant1], "work_orders.view", "assets.view", "inventory.view");
        Assert.True(await JobAsync(ivy.Client, wo) is JsonObject, "control: inventory.view at the site gives the calibration job");
    }

    [Fact] // FX16-45-AC3 (isolation, pin): Nadia (Bravo) reads Alpha's order id: the unknown-id 404 body (the same as a random id); control: Priya 200
    public async Task FX16_45_AC3_GivenBravo_WhenReadingAlphaOrder_Then404()
    {
        var (w, _, wo) = await CalibrationOrderAsync("r16-r5-cj3");
        var nadia = await E.BravoAsync(fx, "r16-r5-cj3");
        await E.SameNotFoundAsync(() => R5Cal.OrderAsync(nadia.Priya, Guid.CreateVersion7()), () => R5Cal.OrderAsync(nadia.Priya, wo), "Nadia reads Alpha's calibration order");
        await R9Calc.OkAsync(await R5Cal.OrderAsync(w.Priya, wo), "control: Priya reads it");
    }
}
