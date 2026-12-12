using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R3 close, Developer decision F1280 (R3-Q1, RS roles; red first): the fleet_periodic_inspector role template (fleet.pack.json 1.0.3,
/// unreleased on the branch) grants pack_records.edit, so a person whose pack record rights come from the template alone records the
/// components of a periodic inspection report (POST /pack-records/{id}/entries, which requires pack_records.edit). Before F1280 the template
/// granted view, create and sign only, and the R3 support gave the inspector edit directly (F3.InspectorVerbs, now InspectorPersonVerbs).
/// Control: a Supervisor/Approver at the same site without the template is refused 403 (the baseline role does not carry pack_records.edit),
/// and no entry is written.
/// </summary>
public sealed class FleetR3TemplateTests(TestDatabase fx)
{
    private async Task<(Pi P, Guid Rec)> OpenReportAsync(string key)
    {
        var p = await InspectionWorldAsync(fx, key);
        await MoveAsync(fx, p.W, At(3, 2, 14));
        var rec = await ReportAsync(p.Luis.Client, p.North, p.Trk101, ReportFields(p.Luis.Id, Date(3, 2), p.Trk101));
        return (p, rec);
    }

    private static async Task<int> ComponentCountAsync(ApiClient c, Guid rec)
    {
        var items = (await R9Calc.OkAsync(await c.GetAsync(R12Rec.EntriesPath(rec)), "GET entries"))["items"]!.AsArray();
        return items.Count(e => (string?)e!["entryKind"] == "component");
    }

    [Fact] // F1280 (R3-Q1): Ines holds pack_records only through the fleet_periodic_inspector template at Depot North (her one person verb is assets.view): she adds a component to the open report (2xx), and the entry is listed. Red before F1280: 403 (the template had no pack_records.edit)
    public async Task F1280_GivenTemplateOnly_WhenAddingComponent_Then2xx()
    {
        var (p, rec) = await OpenReportAsync("tpl1");
        var ines = await F2.TemplatePersonAsync(fx, p.W, "Ines", InspectorTemplate, p.North, "assets.view");
        var res = await ComponentAsync(ines.Client, rec, "Service brakes", "pass");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode is >= 200 and < 300, $"the template holder adds a component: expected 2xx, got {(int)res.StatusCode}: {text}");
        Assert.Equal(1, await ComponentCountAsync(p.Luis.Client, rec));
    }

    [Fact] // F1280 (R3-Q1), the E2E's person: a Supervisor/Approver at Depot North given the template adds a component (2xx); the control, a Supervisor/Approver at Depot North without the template, is refused 403 and writes nothing. Red before F1280: the template holder is 403 too
    public async Task F1280_GivenSupervisorWithAndWithoutTemplate_WhenAddingComponent_ThenTemplateHolder2xxOther403()
    {
        var (p, rec) = await OpenReportAsync("tpl2");
        var plain = await R2Pack.BaselinePersonAsync(fx, p.X, BaselineRoles.Supervisor, "Sam", p.North);
        var refused = await ComponentAsync(plain.Client, rec, "Steering", "pass");
        Assert.True((int)refused.StatusCode == 403, $"the Supervisor/Approver without the template: expected 403, got {(int)refused.StatusCode}: {await refused.Content.ReadAsStringAsync()}");
        Assert.Equal(0, await ComponentCountAsync(p.Luis.Client, rec));

        var sofia = await R2Pack.BaselinePersonAsync(fx, p.X, BaselineRoles.Supervisor, "Sofia", p.North);
        await R12Rec.CreatedAsync(await InstantiateAsync(p.Dana, InspectorTemplate, sofia.Id, p.North, "Periodic inspections at the depot"), "Sofia: the template");
        var res = await ComponentAsync(sofia.Client, rec, "Steering", "pass");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode is >= 200 and < 300, $"the Supervisor/Approver with the template adds a component: expected 2xx, got {(int)res.StatusCode}: {text}");
        Assert.Equal(1, await ComponentCountAsync(p.Luis.Client, rec));
    }

    [Fact] // F1281 (R3-Q2): the vehicle class's rules read by the asset page (GET /asset-classes/{id}/pack-config, assets.view) name the record types started from a vehicle (packConfig.asset_record_types = periodic_inspection_report, copied at switch-on). Red before F1281: the key is absent
    public async Task F1281_GivenVehicleClass_WhenPackConfigRead_ThenPeriodicReportIsStartedFromTheVehicle()
    {
        var p = await InspectionWorldAsync(fx, "tpl3");
        var answer = await R9Calc.OkAsync(await p.Luis.Client.GetAsync($"{F13.V1}/asset-classes/{p.W.VehicleClass}/pack-config"), "GET the vehicle class pack-config");
        var listed = answer["packConfig"]?["asset_record_types"] as System.Text.Json.Nodes.JsonArray;
        Assert.True(listed is not null, $"packConfig.asset_record_types is in the answer: {answer.ToJsonString()}");
        Assert.Equal([Report], listed!.Select(x => (string?)x).ToArray());
    }
}
