using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run13.F4;
using static Wrenchwell.Tests.Integration.Run13.F5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Gate 4 Compliance/Security pass (red first, STAGED: not compiled, not run). Synthetic data only. See docs/security/run13_gate4_compliance_security.md.
/// CS13-1 P3  retire then reactivate puts an out-of-service vehicle under an open order back in service (AssetService.Status.cs:166-172, :258-292).
/// CS13-9     PUT /assets/{id} writes attribute items at their own effectiveFrom (ClassPackRules.cs:217) while the protected check compares today's value
///            (AssetService.cs:288-290): a non-person back-dates a protected attribute.
/// CS13-10    a signed periodic report with a future inspection_date completes the regulated PM as of that date (PmRecordCompletion.cs:60-73).
/// CS13-11    a vehicle correction (FLT-58) leaves the PM completion on the wrong vehicle (PmRecordCompletion.cs:32 no-op, :37/:43 asset_id).
/// CS13-12    one person without work_orders.approve flips LegallyRequired (WorkOrderTemplateService.cs:219-223; FX13-4-AC4 / RS-20 want the approve verb).
/// CS13-13    the out-of-service order acts on fields.vehicle while every clearance gate reads asset_id (FleetR4RecordRules.cs:74-82 vs :91-94).
/// CS13-14    a field_change addendum on a user_ref / document_ref field is checked for UUID format only (PackRecordService.cs:909-936).
/// CS13-15    the generic POST /pack-records creates and signs a DVIR naming another driver (no dedicated-create restriction; ruling needed).
/// </summary>
public sealed class G4CsRecordTests(TestDatabase fx)
{
    private sealed record Ow(Pi P, R2Pack.Person Gina, Guid T114);

    private async Task<Ow> OrderWorldAsync(string key)
    {
        var p = await R4WorldAsync(fx, "g4csr" + key);
        var gina = await GinaAsync(fx, p.W);
        var t114 = await F2.TruckAsync(fx, p.W, "T-114");
        await MoveAsync(fx, p.W, At(3, 10, 8, 15));
        return new Ow(p, gina, t114);
    }

    // ============================================================================ CS13-1 P3

    [Fact] // CS13-1 P3 (Tier 1 candidate): T-114 under an open official order; Dana retires it and reactivates it -> refused (409 official_order_open or the retire refused while out of service); never in service
    public async Task CS13_1_P3_GivenOpenOrder_WhenRetiredThenReactivated_ThenNeverInService()
    {
        var o = await OrderWorldAsync("1p3");
        await OrderWithRepairsAsync(fx, o.P.W, o.Gina.Client, o.T114, At(3, 10, 8, 15), "OOS-G4CSR1");
        await MoveAsync(fx, o.P.W, At(3, 10, 10));
        var retire = await o.P.Dana.PostAsync($"{F13.Assets}/{o.T114}/retire", new Dictionary<string, object?>
        {
            ["reasonText"] = "Sold", ["children"] = "block", ["rowVersion"] = await R4Assets.RowVersionAsync(o.P.Dana, o.T114),
        });
        if (retire.IsSuccessStatusCode)
        {
            var react = await o.P.Dana.PostAsync($"{F13.Assets}/{o.T114}/reactivate", new { reason = "Retired by mistake", rowVersion = await R4Assets.RowVersionAsync(o.P.Dana, o.T114) });
            Assert.False(react.IsSuccessStatusCode, $"reactivation while the order is open is refused: {(int)react.StatusCode} {await react.Content.ReadAsStringAsync()}");
        }

        Assert.NotEqual("in_service", await AssetStatusAsync(fx, o.P.Org, o.T114));
    }

    // ============================================================================ CS13-9

    [Fact] // CS13-9 (red): ownership "leased" from 1 March; an API key with assets.edit sends PUT /assets/{id} with fleet_ownership "leased" dated 20 January: refused (403 person-only or 422 effectiveFrom), no new history row (today 200 and a 20 January row with actor kind system)
    public async Task CS13_9_GivenKey_WhenPutBackdatesProtectedAttribute_ThenRefusedNothingWritten()
    {
        var w = await WorldAsync(fx, "g4cs9", At(1, 10, 9));
        var hannah = await HannahAsync(fx, w);
        var t101 = await VehicleAsync(fx, w, "T-101");
        Now = At(3, 1, 9);
        await R9Calc.OkAsync(await BatchAsync(hannah.Client, t101, BatchBody(D(3, 1), "changed", null, (Ownership, "leased"), (OwnerName, "Delta Lease Co"))), "leased from 1 March");
        Now = At(5, 1, 9);
        var rows = await AttrRowsAsync(fx, w.Org, t101, Ownership);
        var key = await KeyClientAsync(fx, w, "assets.view", "assets.edit");
        var body = await UpdateBodyAsync(w.Dana, t101, b => b["attributes"] = new[] { new Dictionary<string, object?> { ["code"] = Ownership, ["value"] = "leased", ["effectiveFrom"] = D(1, 20) } });
        var res = await KeySendAsync(key, HttpMethod.Put, $"{F13.Assets}/{t101}", body);
        Assert.True(res.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.UnprocessableEntity, $"{(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(rows, await AttrRowsAsync(fx, w.Org, t101, Ownership));
        // G4 copy-in (test premise corrected): the vehicle is created with an ownership value on 10 January, so 25 January reads that value, not
        // null; what must not happen is the back-dated "leased" (was Assert.Null on 25 January)
        Assert.NotEqual("leased", await AttrValueAsync(hannah.Client, t101, Ownership, D(1, 25)));
    }

    // ============================================================================ CS13-10

    [Fact] // CS13-10 (red; Tier 1 candidate: maximum inspection interval): on 1 February Luis signs a periodic report of TRK-101 dated 20 December (future): the PM is not completed as of 20 December (refused at signing, or the completion ignored); today the latest allowed moves to 20 December Y+1 (about 23 months after the last real inspection)
    public async Task CS13_10_GivenFutureInspectionDate_WhenSigned_ThenPmNotAdvanced()
    {
        var p = await InspectionWorldAsync(fx, "g4cs10");
        var pm = await PeriodicPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        var before = await InstanceOkAsync(fx, p.Org, pm, p.Trk101);
        await MoveAsync(fx, p.W, At(2, 1, 10));
        var rec = await ReportAsync(p.Luis.Client, p.North, p.Trk101, ReportFields(p.Luis.Id, Date(12, 20), p.Trk101), "PIR-FUTURE");
        await ComponentsAsync(p.Luis.Client, rec, FourPass);
        var sign = await SignAsync(fx, p.Luis, rec, 1);
        var after = await InstanceOkAsync(fx, p.Org, pm, p.Trk101);
        if (sign.IsSuccessStatusCode)
        {
            Assert.Equal(before.HardMax, after.HardMax);
            Assert.DoesNotContain(R5.Iso(Date(12, 20)), after.LastCompletion, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(422, (int)sign.StatusCode);
        }
    }

    // ============================================================================ CS13-11

    [Fact] // CS13-11 (red; Tier 1 candidate): a signed periodic report of 1 March filed on TRK-101 is corrected by addendum to TRK-102: TRK-102's periodic PM shows the 1 March completion and TRK-101's latest allowed goes back to what it was (today TRK-101 keeps the completion, TRK-102 none)
    public async Task CS13_11_GivenVehicleCorrection_WhenPmRead_ThenCompletionFollowsEffectiveVehicle()
    {
        var p = await InspectionWorldAsync(fx, "g4cs11");
        var trk102 = await VehicleAsync(fx, p.W, "TRK-102", attributes: Complete(marked: true, company: "T-102"));
        var pm = await PeriodicPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        var before101 = await InstanceOkAsync(fx, p.Org, pm, p.Trk101);
        var rec = await SignedReportAsync(fx, p, Date(3, 1), FourPass, title: "PIR-WRONG-UNIT");
        await R9Calc.OkAsync(await CorrectVehicleAsync(p.Dana, rec, trk102, "Inspector wrote the wrong unit"), "vehicle corrected to TRK-102");
        var after101 = await InstanceOkAsync(fx, p.Org, pm, p.Trk101);
        var after102 = await InstanceOkAsync(fx, p.Org, pm, trk102);
        Assert.Equal(before101.HardMax, after101.HardMax);
        Assert.Contains(R5.Iso(Date(3, 1)), after102.LastCompletion, StringComparison.Ordinal);
    }

    // ============================================================================ CS13-12

    [Fact] // CS13-12 (red; Tier 1 candidate: permit hard stop): template authored by administrator A; Luis holds checklists.administer on all sites but NOT work_orders.approve and is not the last editor: setting LegallyRequired false is refused 403 and the flag stays true (today 200: one person removes the hard stop)
    public async Task CS13_12_GivenNoApproveVerb_WhenLegalFlagCleared_Then403()
    {
        var x = await CtxAsync(fx, "g4cs12", R5.ChiY(5, 3, 9));
        var (t, name) = await R5.TemplateAsync(x.AdminA, "Hot work close-out " + Hex(4), hardStop: true);
        var luis = await R4P.PersonAsync(fx, x, "Luis", [x.Main], "checklists.view");
        var role = await R4P.RoleAsync(x, "checklists.view", "checklists.administer");
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"{F13.V1}/users/{luis.Id}/role-assignments",
            new { roleId = role, allSites = true, siteIds = (Guid[]?)null, reason = "Template administrator (G4 CS set-up)" }), "Luis administers templates on all sites");
        var rv = (int)(await R9Calc.OkAsync(await luis.Client.GetAsync($"{R5.PermitTemplates}/{t}"), "GET template"))["rowVersion"]!;
        var res = await luis.Client.PutAsync($"{R5.PermitTemplates}/{t}", new { id = t, name, legallyRequired = false, validityHours = 8, requiresNumber = true, active = true, rowVersion = rv });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal(true, (bool?)(await R9Calc.OkAsync(await x.AdminA.GetAsync($"{R5.PermitTemplates}/{t}"), "GET template"))["legallyRequired"]);
    }

    // ============================================================================ CS13-13

    [Fact] // CS13-13 (red; Tier 1 candidate): Gina records an order with assetId null and fields.vehicle = T-114: refused 422 (vehicle must be the record's asset), or, if accepted, T-114 cannot return to service while it is open (today T-114 is put out of service and the status route returns it: no open order is found on asset_id)
    public async Task CS13_13_GivenOrderWithoutAssetId_WhenVehicleReturned_ThenStillBlocked()
    {
        var o = await OrderWorldAsync("13");
        var res = await CreateRecordAsync(o.Gina.Client, OosOrder, o.P.North, "OOS-NOASSET", OrderFields(o.T114, At(3, 10, 8, 15)), asset: null);
        if (res.IsSuccessStatusCode)
        {
            Assert.Equal("out_of_service", await AssetStatusAsync(fx, o.P.Org, o.T114));
            await MoveAsync(fx, o.P.W, At(3, 11, 9));
            var pat = await R4P.PersonAsync(fx, o.P.X, "Pat", [o.P.North], "assets.view", "assets.edit", "assets.administer", "work_orders.view", "work_orders.override");
            await RefusedAnyAsync(await ReturnAsync(pat.Client, o.T114, "Shop lead approves"), 409, [OfficialOrderOpen], "return with the order open");
            Assert.Equal("out_of_service", await AssetStatusAsync(fx, o.P.Org, o.T114));
        }
        else
        {
            Assert.Equal(422, (int)res.StatusCode);
            Assert.Equal("in_service", await AssetStatusAsync(fx, o.P.Org, o.T114));
        }
    }

    [Fact] // CS13-13 (red): an order with assetId T-114 and fields.vehicle T-115 (both Depot North): refused 422; today T-115 goes out of service while the order "belongs" to T-114
    public async Task CS13_13_GivenVehicleDiffersFromAsset_WhenOrderCreated_Then422()
    {
        var o = await OrderWorldAsync("13b");
        var t115 = await F2.TruckAsync(fx, o.P.W, "T-115", company: "AF-115");
        var res = await CreateRecordAsync(o.Gina.Client, OosOrder, o.P.North, "OOS-MISMATCH", OrderFields(t115, At(3, 10, 8, 15)), o.T114);
        Assert.Equal(422, (int)res.StatusCode);
        Assert.Equal("in_service", await AssetStatusAsync(fx, o.P.Org, t115));
    }

    // ============================================================================ CS13-14

    [Fact] // CS13-14 (red; Tier 1 candidate: signature attribution of a signed record): Luis signs PIR on TRK-101; Dana adds an addendum setting inspector_user to a random uuid: refused 422 field_ref_invalid (today 200: the effective record names a person who does not exist and never signed)
    public async Task CS13_14_GivenSignedReport_WhenInspectorAddendumNamesUnknownUser_Then422()
    {
        var p = await InspectionWorldAsync(fx, "g4cs14");
        var rec = await SignedReportAsync(fx, p, Date(1, 16), FourPass, title: "PIR-ATTRIB");
        var before = await AddendaCountAsync(fx, p.Org, rec);
        var res = await AddendumAsync(p.Dana, rec, "inspector_user", Guid.CreateVersion7().ToString(), "Inspector name corrected");
        Assert.Equal(422, (int)res.StatusCode);
        Assert.Equal(before, await AddendaCountAsync(fx, p.Org, rec));
    }

    // ============================================================================ CS13-15

    [Fact] // CS13-15 (red pending the Orchestrator's ruling): a shop person with pack_records.create at Depot North posts a dvir through the generic POST /pack-records naming Jamal as driver: refused (the DVIR is made through POST /fleet/dvir only, or the driver is the actor); no dvir record exists
    public async Task CS13_15_GivenGenericCreate_WhenDvirNamesAnotherDriver_ThenRefused()
    {
        var d = await F2.DvirWorldAsync(fx, "g4cs15");
        var shop = await R4P.PersonAsync(fx, d.W.X, "Shopper", [d.North], "assets.view", "pack_records.view", "pack_records.create", "pack_records.sign");
        var res = await CreateRecordAsync(shop.Client, "dvir", d.North, "DVIR-SHOP", new Dictionary<string, object?>
        {
            ["vehicle"] = d.T114.ToString(), ["driver"] = d.Jamal.Id.ToString(), ["occurred_at"] = Iso(Now), ["check_kind"] = "no_defect",
        }, d.T114);
        Assert.False(res.IsSuccessStatusCode, $"{(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(0L, await F2.DvirCountAsync(fx, d.Org));
    }
}
