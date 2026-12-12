using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;
using G = Wrenchwell.Tests.Integration.Run15.R15g;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R4, FX16-21 (Run 15 below-the-bar note 1, "real by reading"; FDA-28, F1616, Run 13 CS13-1): an instrument sent to a vendor (an open
/// at-vendor episode, reason key at_vendor, source calibration) and then retired must not return to service through POST /assets/{id}/reactivate
/// without the checks the direct return applies. CalibrationService.ReturnFactsAsync reads the episode only when the status is out_of_service; the
/// fix reads, for a retired asset whose retire event came FROM out_of_service, the run of out-of-service events before that retire event and uses
/// its opening event (EpisodeStart, EpisodeReasonKey). The refusal is unchanged: 409 return_requires_calibration and one
/// assets.returntoservice.refused row in its own unit, the asset stays retired. Retiring an at-vendor instrument is possible through the route:
/// the Run 14 FX14-1 retire block reads only episodes opened by source out_of_service, official order or a check, not source calibration (found on
/// disk, OutOfServiceEpisodes.Opens). World: R15f.CalWorldAsync (Alpha at 2027-03-02 09:00 America/Chicago; Plant 1 food pack on, so the food
/// calibration profile requires a pass on return). The entry's people: Una Roy = Priya (administrator). Fixed dates: sent out 2027-03-02, retired
/// 2027-03-05, reactivated 2027-03-10. Red first: AC1 and the replay leg of AC4 (the reactivation passes today). If AC1 is green on first run the
/// entry is closed as not real (RP-R4-2) and the class is kept as a pin.
/// </summary>
public sealed class Run16RoundR4RetireReactivateEpisodeTests(TestDatabase fx)
{
    private const string Reactivated = "asset.reactivated";

    private static Task<HttpResponseMessage> SendOutAsync(ApiClient c, Guid asset) =>
        R9Calc.OpPostAsync(c, $"{G.Calibration}/instruments/{asset}/send-out",
            new Dictionary<string, object?> { ["vendor"] = "Acme Cal", ["expectedBack"] = "2027-03-20", ["note"] = null });

    private static async Task RetireOkAsync(ApiClient c, Guid asset, string what) =>
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(c, $"{F6.AssetsApi}/{asset}/retire", new Dictionary<string, object?>
        {
            ["reasonText"] = "Taken off the line while at the vendor (QA)", ["reasonValueId"] = null, ["children"] = null, ["effectiveAt"] = null, ["backdateReason"] = null,
            ["rowVersion"] = await R4Assets.RowVersionAsync(c, asset),
        }), what);

    /// <summary>POST /assets/{id}/reactivate with an explicit row version (a foreign caller cannot read it).</summary>
    private static Task<HttpResponseMessage> ReactivateAsync(ApiClient c, Guid asset, int rowVersion) =>
        R9Calc.OpPostAsync(c, $"{F6.AssetsApi}/{asset}/reactivate", new Dictionary<string, object?>
        {
            ["reason"] = "Back from the bench (QA)", ["newTag"] = null, ["rowVersion"] = rowVersion,
        });

    private Task<long> StatusEventsAsync(Guid org, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.asset_status_event WHERE asset_id = @a", ("a", asset));

    /// <summary>TQ-3 at Plant 1, flagged, sent to Acme Cal on 2027-03-02 (at_vendor episode), retired on 2027-03-05 by Priya (from out_of_service).</summary>
    private async Task<(E.W W, R6Q.AssetRef Tq3, R6Q.AssetRef Ref01)> RetiredAtVendorAsync(string key, bool approveVendorRecord = false)
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, key); // 2027-03-02 09:00 at Plant 1
        var tq3 = await F6.InstrumentAsync(fx, w, "TQ-3", name: "Torque tester");
        await R9Calc.OkAsync(await SendOutAsync(w.Priya, tq3.Id), "send TQ-3 to Acme Cal");
        Assert.Equal("out_of_service", await F6.AssetStatusAsync(fx, w.Org, tq3.Id));
        if (approveVendorRecord)
        {
            Now = E.At(3, 3, 9);
            var file = await G.CertificateFileAsync(fx, w.Org, tq3.Id, w.PriyaId);
            var rec = await F6.RecordOkAsync(w.Priya, G.VendorBody(tq3.Id, ref01.Id, file, "2027-03-03", "2028-03-03"), "record Acme Cal's calibration with its certificate");
            await R9Calc.OkAsync(await F6.ApproveAsync(w.Dana, rec), "Dana approves the vendor record after the send-out");
            Assert.Equal("out_of_service", await F6.AssetStatusAsync(fx, w.Org, tq3.Id));
        }

        Now = E.At(3, 5, 9);
        await RetireOkAsync(w.Priya, tq3.Id, "Priya retires TQ-3 while it is at the vendor");
        Assert.Equal("retired", await F6.AssetStatusAsync(fx, w.Org, tq3.Id));
        Assert.Equal(1L, await fx.CountAsync(w.Org,
            "SELECT count(*) FROM app.asset_status_event WHERE asset_id = @a AND from_status = 'out_of_service' AND to_status = 'retired'", ("a", tq3.Id)));
        Now = E.At(3, 10, 9);
        return (w, tq3, ref01);
    }

    [Fact] // FX16-21-AC1 (negative, red first: the reactivation passes today): TQ-3 sent to Acme Cal on 2027-03-02, no approved record since, retired on 2027-03-05; Priya reactivates on 2027-03-10: 409 return_requires_calibration, one assets.returntoservice.refused row, TQ-3 stays retired, no asset.reactivated row and no new status event
    public async Task FX16_21_AC1_GivenRetiredFromAtVendor_WhenReactivated_Then409ReturnRequiresCalibration()
    {
        var (w, tq3, _) = await RetiredAtVendorAsync("r16-r4-rr1");
        var refusals = await F6.RefusalsAsync(fx, w.Org, tq3.Id);
        var events = await StatusEventsAsync(w.Org, tq3.Id);

        await R9Calc.RefusedAsync(await ReactivateAsync(w.Priya, tq3.Id, await R4Assets.RowVersionAsync(w.Priya, tq3.Id)), 409, F6.ReturnRequiresCalibration, null,
            "reactivate an instrument retired while at the vendor");
        Assert.Equal("retired", await F6.AssetStatusAsync(fx, w.Org, tq3.Id));
        Assert.Equal(refusals + 1, await F6.RefusalsAsync(fx, w.Org, tq3.Id));
        Assert.Equal(0L, await G.AuditAsync(fx, w.Org, Reactivated, tq3.Id));
        Assert.Equal(events, await StatusEventsAsync(w.Org, tq3.Id));
    }

    [Fact] // FX16-21-AC2 (control): an approved vendor record (with its certificate, pass) approved on 2027-03-03, after the 2027-03-02 send-out, then retired on 2027-03-05: Priya reactivates on 2027-03-10: 200, TQ-3 in service, one asset.reactivated row, no refusal row
    public async Task FX16_21_AC2_GivenPassingApprovalAfterEpisodeStart_WhenReactivated_ThenInService()
    {
        var (w, tq3, _) = await RetiredAtVendorAsync("r16-r4-rr2", approveVendorRecord: true);
        var refusals = await F6.RefusalsAsync(fx, w.Org, tq3.Id);
        await R9Calc.OkAsync(await ReactivateAsync(w.Priya, tq3.Id, await R4Assets.RowVersionAsync(w.Priya, tq3.Id)), "reactivate after the vendor's approved calibration");
        Assert.Equal("in_service", await F6.AssetStatusAsync(fx, w.Org, tq3.Id));
        Assert.Equal(1L, await G.AuditAsync(fx, w.Org, Reactivated, tq3.Id));
        Assert.Equal(refusals, await F6.RefusalsAsync(fx, w.Org, tq3.Id));
    }

    [Fact] // FX16-21-AC3 (pin): TQ-4 retired from in service (no episode, never calibrated) is reactivated: 200, in service; the at-vendor episode of another instrument (TQ-3, at the vendor) does not leak into TQ-4's facts
    public async Task FX16_21_AC3_GivenRetiredFromInService_WhenReactivated_ThenExistingRulesDecide()
    {
        var (w, tq3, _) = await RetiredAtVendorAsync("r16-r4-rr3");
        var tq4 = await F6.InstrumentAsync(fx, w, "TQ-4", name: "Torque tester");
        await RetireOkAsync(w.Priya, tq4.Id, "Priya retires TQ-4 from in service");
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.asset_status_event WHERE asset_id = @a AND to_status = 'out_of_service'", ("a", tq4.Id)));
        var refusals = await F6.RefusalsAsync(fx, w.Org, tq4.Id);
        await R9Calc.OkAsync(await ReactivateAsync(w.Priya, tq4.Id, await R4Assets.RowVersionAsync(w.Priya, tq4.Id)), "reactivate TQ-4 retired from in service");
        Assert.Equal("in_service", await F6.AssetStatusAsync(fx, w.Org, tq4.Id));
        Assert.Equal(1L, await G.AuditAsync(fx, w.Org, Reactivated, tq4.Id));
        Assert.Equal(refusals, await F6.RefusalsAsync(fx, w.Org, tq4.Id));
        Assert.Equal("retired", await F6.AssetStatusAsync(fx, w.Org, tq3.Id));
    }

    [Fact] // FX16-21-AC4 (replay, red first): the same refused reactivation of TQ-3 sent twice (two operations): two 409 return_requires_calibration, one refusal row each (two in all), no state change and no new status event
    public async Task FX16_21_AC4_GivenRefusedReactivation_WhenSentTwice_ThenTwoRefusalsNoChange()
    {
        var (w, tq3, _) = await RetiredAtVendorAsync("r16-r4-rr4");
        var refusals = await F6.RefusalsAsync(fx, w.Org, tq3.Id);
        var events = await StatusEventsAsync(w.Org, tq3.Id);
        var rv = await R4Assets.RowVersionAsync(w.Priya, tq3.Id);
        await R9Calc.RefusedAsync(await ReactivateAsync(w.Priya, tq3.Id, rv), 409, F6.ReturnRequiresCalibration, null, "first reactivation");
        await R9Calc.RefusedAsync(await ReactivateAsync(w.Priya, tq3.Id, rv), 409, F6.ReturnRequiresCalibration, null, "second reactivation");
        Assert.Equal(refusals + 2, await F6.RefusalsAsync(fx, w.Org, tq3.Id));
        Assert.Equal("retired", await F6.AssetStatusAsync(fx, w.Org, tq3.Id));
        Assert.Equal(events, await StatusEventsAsync(w.Org, tq3.Id));
        Assert.Equal(rv, await R4Assets.RowVersionAsync(w.Priya, tq3.Id));
        Assert.Equal(0L, await G.AuditAsync(fx, w.Org, Reactivated, tq3.Id));
    }

    [Fact] // FX16-21-AC4 (isolation, pin): Nadia (Bravo administrator) reactivates Alpha's TQ-3: the same 404 body as a random id; no refusal row, no status change in Alpha
    public async Task FX16_21_AC4_GivenBravo_WhenReactivatingAlphaInstrument_Then404()
    {
        var (w, tq3, _) = await RetiredAtVendorAsync("r16-r4-rr4b");
        var b = await E.BravoAsync(fx, "r16-r4-rr4b");
        var refusals = await F6.RefusalsAsync(fx, w.Org, tq3.Id);
        var rv = await R4Assets.RowVersionAsync(w.Priya, tq3.Id);
        await E.SameNotFoundAsync(() => ReactivateAsync(b.Priya, Guid.CreateVersion7(), rv), () => ReactivateAsync(b.Priya, tq3.Id, rv), "Nadia reactivates Alpha's TQ-3");
        Assert.Equal(refusals, await F6.RefusalsAsync(fx, w.Org, tq3.Id));
        Assert.Equal("retired", await F6.AssetStatusAsync(fx, w.Org, tq3.Id));
        Assert.Equal(0L, await G.AuditAsync(fx, b.Org, F6.RtsRefused));
    }
}
