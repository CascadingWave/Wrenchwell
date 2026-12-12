using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R2, FLT-30 (red first): one automatic hold per defect (source defect_report, source_ref_id the defect entry, never downtime), a
/// no-defect report refused on a held vehicle (409 fleet_dvir_vehicle_held with the banner, the reason and the who-to-call text of
/// fleet.dvir.hold_contact_text), lifted only by the certification (no override), visible on scan, start and hold-status, failing closed (503
/// fleet_dvir_hold_unverified) when the hold status cannot be read.
/// </summary>
public sealed class FleetR2Flt30Tests(TestDatabase fx)
{
    [Fact] // FLT-30-AC1: T-114 held from 8 March with contact text "Shop lead Sofia Lindqvist, ext 214"; on 9 March 05:50 Amara's no-defect post is 409 fleet_dvir_vehicle_held with the banner, the hold reason and the contact text; no report row
    public async Task FLT30_AC1_GivenHeldVehicle_WhenNoDefectPosted_Then409WithBannerReasonContact()
    {
        var d = await DvirWorldAsync(fx, "30a1");
        await SettingAsync(d.W, HoldContact, ContactText, d.North);
        var amara = await BadgeDriverAsync(fx, d.W.X, d.Dana, "Amara", d.North, AmaraPin);
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        await DefectReportAsync(d.Jamal, d.T114, BrakeLeak);
        await MoveAsync(fx, d.W, At(3, 9, 5, 50));
        // Run 13 R5 (FLT-60-AC2, contract 7; disclosed existing-test change): the refusal now opens with the entry's exact sentence built from the
        // banner ("Held: defect awaiting certification" reads "This vehicle is held: defect awaiting certification."); same code, same 409
        var text = await R9Calc.RefusedAsync(await PostAsync(amara.Client, DvirBody(d.T114, Now, null, amara.Pin)), 409, VehicleHeld,
            "This vehicle is held: " + HeldBanner["Held: ".Length..], "no-defect on a held vehicle");
        Assert.Contains(ContactText, text, StringComparison.Ordinal);
        Assert.Contains("hold", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await DvirCountAsync(fx, d.Org, d.T114));
    }

    [Fact] // FLT-30-AC2: a two-defect report makes two app.hold rows (active, source defect_report, source_ref_id the defect entries, not downtime); the asset status is unchanged, no status event, assets.hold.placed twice
    public async Task FLT30_AC2_GivenTwoDefects_WhenSigned_ThenTwoHoldsNotDowntime()
    {
        var d = await DvirWorldAsync(fx, "30a2");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var status = await AssetColumnAsync(fx, d.Org, d.T114, "status");
        var events = await R5.StatusEventsAsync(fx, d.Org, d.T114);
        var id = IdOf(await DefectReportAsync(d.Jamal, d.T114, TireBulge, MarkerLamp));
        var defects = (await DefectIdsAsync(fx, d.Org, id)).Select(x => x.ToString()).Order().ToList();
        var holds = (await HoldRowsAsync(fx, d.Org, d.T114)).Select(h => h.Split('|')).ToList();
        Assert.Equal(2, holds.Count);
        Assert.All(holds, h => Assert.Equal(("active", "defect_report", "false"), (h[1], h[2], h[4])));
        Assert.Equal(defects, holds.Select(h => h[3]).Order().ToList());
        Assert.Equal(status, await AssetColumnAsync(fx, d.Org, d.T114, "status"));
        Assert.Equal(events, await R5.StatusEventsAsync(fx, d.Org, d.T114));
        foreach (var h in holds) Assert.Equal(1L, await R9Calc.AuditAsync(fx, d.Org, HoldPlaced, Guid.Parse(h[0])));
    }

    [Fact] // FLT-30-AC3 (negative): a horn hold: the administrator's restore then clear without a certification is 409 hold_clearance_certification_required, the override is refused, the hold stays; after Sofia's repair_unnecessary the hold clears and no downtime was recorded
    public async Task FLT30_AC3_GivenHornHold_WhenRestoreClearAndOverride_ThenRefusedUntilCertified()
    {
        var d = await DvirWorldAsync(fx, "30a3");
        var sofia = await SofiaAsync(fx, d.W);
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var id = IdOf(await DefectReportAsync(d.Jamal, d.T114, HornDead));
        var defect = (await DefectIdsAsync(fx, d.Org, id)).Single();
        var hold = await HoldOfDefectAsync(fx, d.Org, defect);
        var events = await R5.StatusEventsAsync(fx, d.Org, d.T114);
        await MoveAsync(fx, d.W, At(3, 9, 8));
        var restore = await R5.RestoreAsync(d.Dana, hold);
        Assert.True(restore.IsSuccessStatusCode || (int)restore.StatusCode == 409, $"restore: {(int)restore.StatusCode}");
        Assert.NotEqual("cleared", await R5.HoldStateAsync(fx, d.Org, hold));
        await R9Calc.RefusedAsync(await R5.ClearAsync(d.Dana, hold), 409, CertRequired, null, "clear without a certification");
        var forced = await R5.ClearAsync(d.Dana, hold, null, "Shop lead says it is fine, clearing by hand");
        Assert.False(forced.IsSuccessStatusCode, $"the override is refused: {(int)forced.StatusCode}");
        Assert.NotEqual("cleared", await R5.HoldStateAsync(fx, d.Org, hold));

        await CertifiedAsync(sofia.Client, id, CertBody("repair_unnecessary", [defect], "Horn relay reseated; horn sounds"), "Sofia certifies");
        Assert.Equal("cleared", await R5.HoldStateAsync(fx, d.Org, hold));
        Assert.Equal(events, await R5.StatusEventsAsync(fx, d.Org, d.T114));
    }

    [Fact] // FLT-30-AC4: the active hold shows on the scan result, the start read and GET /assets/{id}/hold-status with its reason, start time and contact text; the cached answer carries asOf
    public async Task FLT30_AC4_GivenActiveHold_WhenScannedStartedAndStatusRead_ThenHoldVisibleEverywhere()
    {
        var d = await DvirWorldAsync(fx, "30a4");
        await SettingAsync(d.W, HoldContact, ContactText, d.North);
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        await DefectReportAsync(d.Jamal, d.T114, BrakeLeak);
        await MoveAsync(fx, d.W, At(3, 9, 5, 50));
        var scan = await R9Calc.OkAsync(await R5.ScanAsync(d.Jamal.Client, await R5.ShortCodeAsync(d.Dana, d.T114)), "scan T-114");
        Assert.Contains(ContactText, scan.ToJsonString(), StringComparison.Ordinal);
        var start = await StartAsync(d.Jamal.Client, d.T114);
        var holds = R9Calc.Items(start["holds"]);
        Assert.Single(holds);
        Assert.Equal(ContactText, R9Calc.S(holds[0], "contactText"));
        Assert.NotNull(R9Calc.S(holds[0], "startedAt"));
        var status = await R9Calc.OkAsync(await d.Jamal.Client.GetAsync(HoldStatusPath(d.T114)), "hold-status");
        Assert.NotNull(R9Calc.S(status, "asOf"));
        Assert.Contains(ContactText, status.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // FLT-30-AC4 (fail closed): when the hold status cannot be read, a no-defect post is 503 fleet_dvir_hold_unverified and nothing is written
    public async Task FLT30_AC4_GivenHoldStatusUnreadable_WhenNoDefectPosted_Then503Unverified()
    {
        var d = await DvirWorldAsync(fx, "30a4u");
        await MoveAsync(fx, d.W, At(3, 9, 5, 50));
        HttpResponseMessage res;
        await fx.SuperExecAsync("REVOKE SELECT ON app.hold FROM ww_app");
        try
        {
            res = await PostAsync(d.Jamal.Client, DvirBody(d.T114, Now, null, d.Jamal.Pin));
        }
        finally
        {
            await fx.SuperExecAsync("GRANT SELECT ON app.hold TO ww_app");
        }

        await R9Calc.RefusedAsync(res, 503, HoldUnverified, null, "no-defect with the hold status unreadable");
        Assert.Equal(0L, await DvirCountAsync(fx, d.Org));
    }

    [Fact] // FLT-30-AC5: Bravo's user and an Alpha user at Depot South only reading GET /assets/{T-114}/hold-status and the scan resolve get 404 and no hold data
    public async Task FLT30_AC5_GivenHold_WhenBravoOrOutOfSiteReads_Then404NoHoldData()
    {
        var d = await DvirWorldAsync(fx, "30a5", alsoSouth: true);
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        await DefectReportAsync(d.Jamal, d.T114, BrakeLeak);
        var code = await R5.ShortCodeAsync(d.Dana, d.T114);
        var bravo = await BravoFleetAsync(fx, d.W, "30a5");
        var colin = await BadgeDriverAsync(fx, bravo, bravo.AdminA, "Colin", bravo.South, "1357");
        var south = await BadgeDriverAsync(fx, d.W.X, d.Dana, "Southie", d.South, "2468");
        foreach (var who in new[] { colin, south })
        {
            await SameNotFoundAsync(() => who.Client.GetAsync(HoldStatusPath(Guid.CreateVersion7())), () => who.Client.GetAsync(HoldStatusPath(d.T114)), who.Name + " hold-status");
            var scan = await R5.ScanAsync(who.Client, code);
            var text = await scan.Content.ReadAsStringAsync();
            Assert.True(scan.StatusCode == HttpStatusCode.NotFound, $"{who.Name} scan: {(int)scan.StatusCode} {text}");
            Assert.DoesNotContain("brake", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact] // FLT-30-AC5 NC1/NC2: the Alpha driver at Depot North sees the hold; a second hold on another Depot North vehicle is listed separately by GET /hold-status?siteId=
    public async Task NC1_FLT30_AC5_GivenNorthDriver_WhenReadingHolds_ThenOwnAndSeparateRows()
    {
        var d = await DvirWorldAsync(fx, "30a5n");
        var t120 = await TruckAsync(fx, d.W, "T-120", company: "AF-120");
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        await DefectReportAsync(d.Jamal, d.T114, BrakeLeak);
        await DefectReportAsync(d.Jamal, t120, HornDead);
        Assert.Contains("active", (await R9Calc.OkAsync(await d.Jamal.Client.GetAsync(HoldStatusPath(d.T114)), "NC1")).ToJsonString(), StringComparison.Ordinal);
        var site = await (await d.Jamal.Client.GetAsync($"{F13.V1}/hold-status?siteId={d.North}")).Content.ReadAsStringAsync(); // NC2
        Assert.Contains(d.T114.ToString(), site, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(t120.ToString(), site, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FLT-30-AC6: two drivers report defects on T-114 within the same second: both reports and their holds are stored, the start read shows two holds, and each post is idempotent by its operation id
    public async Task FLT30_AC6_GivenTwoDrivers_WhenReportingAtOnce_ThenBothStoredAndIdempotent()
    {
        var d = await DvirWorldAsync(fx, "30a6");
        var amara = await BadgeDriverAsync(fx, d.W.X, d.Dana, "Amara", d.North, AmaraPin);
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var (op1, op2) = (Guid.NewGuid().ToString(), Guid.NewGuid().ToString());
        var b1 = DvirBody(d.T114, Now, [TireBulge], d.Jamal.Pin);
        var b2 = DvirBody(d.T114, Now, [MarkerLamp], amara.Pin);
        var both = await Task.WhenAll(PostAsync(d.Jamal.Client, b1, op1), PostAsync(amara.Client, b2, op2));
        Assert.All(both, r => Assert.True(r.StatusCode == HttpStatusCode.Created, $"both reports are stored: {(int)r.StatusCode}"));
        Assert.Equal(2L, await DvirCountAsync(fx, d.Org, d.T114));
        Assert.Equal(2L, await ActiveHoldsAsync(fx, d.Org, d.T114));
        Assert.Equal(2, R9Calc.Items((await StartAsync(d.Jamal.Client, d.T114))["holds"]).Length);
        var ids = new List<Guid>();
        foreach (var r in both) ids.Add(IdOf(await R12Rec.CreatedAsync(r, "post")));
        Assert.Equal(ids[0], IdOf(await PostedAsync(d.Jamal.Client, b1, "replay 1", op1)));
        Assert.Equal(ids[1], IdOf(await PostedAsync(amara.Client, b2, "replay 2", op2)));
        Assert.Equal(2L, await DvirCountAsync(fx, d.Org, d.T114));
    }
}
