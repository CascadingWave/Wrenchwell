using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// FX13-3 (complete security read, red first; STAGED, not in the repo): service-level right checks behind routes whose route guard is View or a
/// single verb. Defects FX13-3-R1, R2 and R3 of docs/security/FX13-3_security_read.md. Synthetic data only.
/// R1 (red; owned by FX13-2, RS-22, still Open at 38f536c8): GET /assets/{id}/cost checks only assets.view at the site
///     (CostOfOwnership.cs:85); the asset detail omits the same cost fields unless the caller holds work_orders.view_costs or work_orders.view
///     (CostFields.Omit). An assets.view-only person reads purchase cost and replacement value.
/// R2 (red): GET /fleet/dvir/{id} and GET /fleet/dvir?siteId= (FleetDriverService.ReportAsync :218-224, ShopListAsync :289-296) check only
///     pack_records.view at the site and never go through PackRecordService.VisibleAsync: a record type hidden from the caller by a visibility
///     rule (and an external_read or sign-only scope) is read in full. Here a visible_only rule on record type dvir names a role Vic does not hold:
///     GET /pack-records/{id} answers the unknown 404 to Vic (premise), the DVIR route answers 200.
/// R3 (red; spec deviation, Orchestrator ruling): POST /requests/{id}/convert-to-record needs requests.triage only
///     (RequestRecordConversion.cs:33); it creates a closed regulated DVIR record, holds and work orders without pack_records.create (the incident
///     conversion it mirrors needs triage plus pack_records.create, RequestConversion.cs:153; spec Fleet R2 v1 line 117).
/// NC controls: Dana (administrator) reads the cost and the DVIR (200); Sofia (reviewer, FLT-34) converts (201).
/// </summary>
public sealed class FX13_3RouteRightsTests(TestDatabase fx)
{
    // ================================================================================= R1: GET /assets/{id}/cost

    [Fact] // FX13-3-R1 (red, FX13-2 AC3): Vic (assets.view only at Depot North) reads GET /assets/{T-102}/cost: 403 (today 200 with purchase cost and replacement value)
    public async Task FX13_3_R1_GivenAssetsViewOnly_WhenCostRead_Then403()
    {
        var w = await WorldAsync(fx, "fx3r1", At(2, 20, 9));
        var t102 = await VehicleAsync(fx, w, "T-102");
        var vic = await R4P.PersonAsync(fx, w.X, "Vic", [w.North], "assets.view");
        await R9Calc.OkAsync(await w.Dana.GetAsync($"{F13.Assets}/{t102}/cost"), "NC1: Dana reads the cost");
        var res = await vic.Client.GetAsync($"{F13.Assets}/{t102}/cost");
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"cost needs work_orders.view_costs or work_orders.view at the site (RS-22): {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    // ================================================================================= R2: DVIR shop reads and the visibility rules

    [Fact] // FX13-3-R2 (red): dvir is visible_only to a role Vic does not hold; Vic (pack_records.view + checklists.execute at Depot North) gets the unknown 404 on GET /fleet/dvir/{id} and no row in GET /fleet/dvir?siteId= (today 200 and the report listed)
    public async Task FX13_3_R2_GivenDvirHiddenFromRole_WhenShopRoutesRead_ThenUnknown404AndNotListed()
    {
        var d = await DvirWorldAsync(fx, "fx3r2");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var report = IdOf(await DefectReportAsync(d.Jamal, d.T114, MarkerLamp));
        var vic = await R4P.PersonAsync(fx, d.W.X, "Vic", [d.North], "pack_records.view", "checklists.execute");
        await R9Calc.OkAsync(await d.Dana.GetAsync(ReportPath(report)), "NC1: Dana reads the report before the rule");
        var other = await R4P.RoleAsync(d.W.X, "pack_records.view");
        await R4P.RuleOkAsync(d.Dana, "record_type", "dvir", null, other, "visible_only");
        await R12R6.SameAsUnknownAsync(vic.Client, await R12R6.GetAsync(vic.Client, report), "set-up premise: the dvir type is hidden from Vic on the pack record route");

        await SameNotFoundAsync(() => vic.Client.GetAsync(ReportPath(Guid.CreateVersion7())), () => vic.Client.GetAsync(ReportPath(report)), "Vic reads the hidden DVIR");
        var list = await vic.Client.GetAsync(ShopListPath(d.North));
        var text = await list.Content.ReadAsStringAsync();
        Assert.False(list.StatusCode == HttpStatusCode.OK && text.Contains(report.ToString(), StringComparison.OrdinalIgnoreCase),
            $"the shop list omits a DVIR whose type is hidden from the caller: {(int)list.StatusCode} {text}");
    }

    // ================================================================================= R3: convert-to-record without pack_records.create

    [Fact] // FX13-3-R3 (red, ruling): Tia (requests.view + requests.triage at Depot North, no pack_records.create) converts Priya's request on T-114: 403 and no DVIR record (today 201 and a closed record, hold and work order)
    public async Task FX13_3_R3_GivenTriageOnly_WhenConvertToRecord_Then403AndNoRecord()
    {
        var d = await DvirWorldAsync(fx, "fx3r3");
        var priya = await R4P.BaselineAsync(fx, d.W.X, BaselineRoles.OperatorDriver, "Priya", d.North);
        var tia = await R4P.PersonAsync(fx, d.W.X, "Tia", [d.North], "requests.view", "requests.triage");
        await MoveAsync(fx, d.W, At(3, 8, 11, 15));
        var request = R9Calc.Id(await R12Rec.CreatedAsync(await RequestAsync(fx, priya.Client, d.Org, d.North, d.T114, "Fifth wheel lock looks cracked", defectReport: false), "Priya's request"));
        var before = await DvirCountAsync(fx, d.Org);
        await MoveAsync(fx, d.W, At(3, 8, 13));
        var res = await ConvertAsync(tia.Client, request, ConvertBody(FifthWheel));
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden, $"creating a regulated DVIR record from a request needs pack_records.create at the site: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(before, await DvirCountAsync(fx, d.Org));
    }
}
