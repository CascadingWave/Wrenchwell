using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15g;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R7, FDA-31 (scan shows calibration status, flags and pending release in words on the one resolve answer; nothing new with the pack off;
/// isolation) and FDA-32 (an instrument sent to a vendor is out of service with reason at_vendor, idempotent; a vendor record needs the certificate
/// file and both dates at approval; the return gate holds until the approval; isolation). Red first. Contract: R15g G1, G7, G8; R15f F3 (the
/// calibration bodies), F9 (the status route return). RC2 / RC4: at_vendor is the R6 reason key, the return gate the R6 gate. Synthetic data only;
/// fixed dates (2027).
/// </summary>
public sealed class Run15R7ScanAndVendorTests(TestDatabase fx)
{
    private static string? Str(JsonObject o, string key) => o.TryGetPropertyValue(key, out var v) && v is JsonValue j && j.TryGetValue<string>(out var s) ? s : null;

    /// <summary>An instrument at Plant 1 with an approved pass record next due <paramref name="nextDue"/>.</summary>
    private async Task<R6Q.AssetRef> CalibratedAsync(E.W w, R6Q.AssetRef ref01, string tag, string nextDue)
    {
        var th = await F6.InstrumentAsync(fx, w, tag);
        var rec = await F6.RecordOkAsync(w.Priya, F6.Body(th.Id, w.PriyaId, F6.Ext(F6.Recently, ref01.Id), nextDue: nextDue, points: F6.PassPoint()));
        await R9Calc.OkAsync(await F6.ApproveAsync(w.Dana, rec), "approve " + tag);
        return th;
    }

    // ============================================================================ FDA-31

    [Fact] // FDA-31-AC1: one resolve answer carries calibrationStatus current (due in 40 days), due_soon (10 days), overdue (due yesterday) and never (no approved record)
    public async Task FDA31_AC1_GivenInstruments_WhenScanned_ThenCalibrationStatusInTheOneAnswer()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r7-31a1");
        var t114 = await CalibratedAsync(w, ref01, "TH-114", "2027-04-11");
        var t115 = await CalibratedAsync(w, ref01, "TH-115", "2027-03-12");
        var t116 = await CalibratedAsync(w, ref01, "TH-116", "2027-03-03");
        var t117 = await F6.InstrumentAsync(fx, w, "TH-117");
        Assert.Equal("current", Str(await ScanOkAsync(w.Priya, t114.Tag), "calibrationStatus"));
        Assert.Equal("due_soon", Str(await ScanOkAsync(w.Priya, t115.Tag), "calibrationStatus"));
        Assert.Equal("never", Str(await ScanOkAsync(w.Priya, t117.Tag), "calibrationStatus"));
        Now = E.At(3, 4, 9);
        Assert.Equal("overdue", Str(await ScanOkAsync(w.Priya, t116.Tag), "calibrationStatus"));
    }

    [Fact] // FDA-31-AC2: FL-02 (food contact, an open order holding the clean-and-release steps) shows the flag in words and releasePending true; the pump PM-9 (not an instrument) has calibrationStatus null; with the food pack off the new fields are absent or null and the existing fields unchanged
    public async Task FDA31_AC2_GivenFlaggedAndPlainAssets_WhenScanned_ThenFlagsReleaseAndNoCalibrationForNonInstrument()
    {
        var w = await E.WorldAsync(fx, "31a2");
        var fl02 = await F6.FlaggedAsync(fx, w, "Filler", "FL-02");
        await E.OpenOrderAsync(fx, w, fl02);
        var pm9 = await E.AssetAsync(fx, w, "Transfer pump", "PM-9");
        var fl = await ScanOkAsync(w.Priya, fl02.Tag);
        Assert.Contains(E.PackFlags(fl) ?? [], f => R9Calc.S(f, "code") == E.FlagContact);
        Assert.True(fl["releasePending"] is JsonValue rp && rp.TryGetValue<bool>(out var pending) && pending, "releasePending true while the release steps are open: " + fl.ToJsonString());
        var pump = await ScanOkAsync(w.Priya, pm9.Tag);
        Assert.Null(Str(pump, "calibrationStatus"));
        Assert.True(pump["releasePending"] is JsonValue pr && pr.TryGetValue<bool>(out var pumpPending) && !pumpPending, "releasePending false for an asset with no release open: " + pump.ToJsonString());

        var off = await E.WorldAsync(fx, "31a2off", packOn: false);
        var thOff = await E.AssetAsync(fx, off, "Probe", "TH-OFF");
        await R9Calc.OkAsync(await Run5.Inv.SetInstrumentAsync(off.Priya, thOff.Id), "an instrument with the pack off");
        var scanned = await ScanOkAsync(off.Priya, thOff.Tag);
        Assert.True(scanned["calibrationStatus"] is null && scanned["releasePending"] is null, "the pack off: no new field: " + scanned.ToJsonString());
        Assert.Equal(thOff.Tag, Str(scanned, "tag"));
    }

    [Fact] // FDA-31-AC3 (isolation): Alpha scanning Bravo's tag text and Ravi (Plant 2 only) scanning TH-114 get the unknown-asset 404 body with no calibration, flag or release field; control: Priya scanning TH-114 gets 200 with the status
    public async Task FDA31_AC3_GivenForeignTagOrInvisibleSite_WhenScanned_ThenUnknownAssetBody()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r7-31a3");
        var t114 = await CalibratedAsync(w, ref01, "TH-114", "2027-04-11");
        var keep = Now;
        var b = await E.BravoAsync(fx, "31a3");
        Now = keep;
        var bravoTh = await E.AssetAsync(fx, b, "Bravo thermometer", "BR-TH-77");
        var unknown = await Run5.Inv.NotFoundBodyAsync(await ScanAsync(w.Priya, "NOPE-" + Hex(6)), "unknown tag");
        var foreign = await Run5.Inv.NotFoundBodyAsync(await ScanAsync(w.Priya, bravoTh.Tag), "Bravo's tag");
        Assert.Equal(unknown, foreign);
        Assert.DoesNotContain("calibrationStatus", foreign, StringComparison.Ordinal);
        Assert.Equal(await Run5.Inv.NotFoundBodyAsync(await ScanAsync(w.Ravi, "NOPE-" + Hex(6)), "Ravi unknown"), await Run5.Inv.NotFoundBodyAsync(await ScanAsync(w.Ravi, t114.Tag), "Ravi scans TH-114"));
        Assert.Equal("current", Str(await ScanOkAsync(w.Priya, t114.Tag), "calibrationStatus"));
    }

    // ============================================================================ FDA-32

    [Fact] // FDA-32-AC1: Omar (Priya) sends PH-07 to Summit Metrology with OP-1: out of service, reason key at_vendor, the scan banner "At vendor: Summit Metrology", inventory.calibration.sent_out audited once; the same OP-1 or a new call while the episode is open answers 200 with no second episode or row
    public async Task FDA32_AC1_GivenInstrument_WhenSentOutTwice_ThenOneAtVendorEpisode()
    {
        var w = await E.WorldAsync(fx, "32a1");
        var ph = await F6.InstrumentAsync(fx, w, "PH-07", name: "pH meter");
        var op = Guid.NewGuid().ToString();
        await R9Calc.OkAsync(await SendOutAsync(w.Priya, ph.Id, op: op), "send PH-07 out");
        Assert.Equal("out_of_service", await F6.AssetStatusAsync(fx, w.Org, ph.Id));
        var events = await F6.OosEventsAsync(fx, w.Org, ph.Id);
        Assert.StartsWith("calibration|at_vendor|", Assert.Single(events), StringComparison.Ordinal);
        Assert.Contains("At vendor: Summit Metrology", Str(await ScanOkAsync(w.Priya, ph.Tag), "outOfServiceReason") ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, SentOut, ph.Id));
        Assert.Contains(w.PriyaId.ToString(), await E.AuditTextAsync(fx, w.Org, SentOut), StringComparison.OrdinalIgnoreCase);

        await R9Calc.OkAsync(await SendOutAsync(w.Priya, ph.Id, op: op), "the same operation again");
        await R9Calc.OkAsync(await SendOutAsync(w.Priya, ph.Id), "a new call while at vendor");
        Assert.Single(await F6.OosEventsAsync(fx, w.Org, ph.Id));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, SentOut, ph.Id));

        var pump = await E.AssetAsync(fx, w, "Pump", "PM-10");
        await R9Calc.RefusedAsync(await SendOutAsync(w.Priya, pump.Id), 422, F6.NotAnInstrument, null, "send a pump out");
    }

    [Fact] // FDA-32-AC2 (negative): the vendor record with no certificate is 422 certificate_required; with the file but no dates 422 certificate_dates_required; expiry before date 422 certificate_dates_invalid; the recorder approving is 409 approver_is_performer; the return before approval 409 return_requires_calibration; Dana's approval with valid dates seals and the return then passes
    public async Task FDA32_AC2_GivenAtVendor_WhenApprovingWithoutCertificate_ThenRefusedAndReturnGated()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r7-32a2");
        var ph = await F6.InstrumentAsync(fx, w, "PH-07", name: "pH meter");
        await R9Calc.OkAsync(await SendOutAsync(w.Priya, ph.Id), "send PH-07 out");
        var rec = await F6.RecordOkAsync(w.Priya, VendorBody(ph.Id, ref01.Id, null, null, null));
        await R9Calc.RefusedAsync(await F6.ApproveAsync(w.Dana, rec), 422, CertificateRequired, null, "approve with no certificate");

        var file = await CertificateFileAsync(fx, w.Org, ph.Id, w.PriyaId);
        await R9Calc.OkAsync(await F6.EditAsync(w.Priya, rec, VendorBody(ph.Id, ref01.Id, file, null, null)), "attach the file");
        await R9Calc.RefusedAsync(await F6.ApproveAsync(w.Dana, rec), 422, CertificateDatesRequired, null, "approve with no certificate dates");
        var bad = await F6.EditAsync(w.Priya, rec, VendorBody(ph.Id, ref01.Id, file, "2027-03-01", "2027-02-01"));
        if (bad.IsSuccessStatusCode) await R9Calc.RefusedAsync(await F6.ApproveAsync(w.Dana, rec), 422, CertificateDatesInvalid, null, "approve with expiry before date");
        else await R9Calc.RefusedAsync(bad, 422, CertificateDatesInvalid, null, "save with expiry before date");
        await R9Calc.OkAsync(await F6.EditAsync(w.Priya, rec, VendorBody(ph.Id, ref01.Id, file, "2027-03-01", "2028-03-01")), "valid certificate dates");
        await R9Calc.RefusedAsync(await F6.ApproveAsync(w.Priya, rec), 409, F6.ApproverIsPerformer, null, "the recorder approves");
        await R9Calc.RefusedAsync(await F6.StatusRouteAsync(w.Priya, ph.Id), 409, ReturnRequiresCalibration, null, "return before the approval");
        Assert.Equal("out_of_service", await F6.AssetStatusAsync(fx, w.Org, ph.Id));

        await R9Calc.OkAsync(await F6.ApproveAsync(w.Dana, rec), "Dana approves with the certificate");
        var row = await F6.RecordRowAsync(fx, w.Org, rec);
        Assert.Equal("approved", R9Calc.S(row, "state"));
        Assert.Equal("2027-03-01", R9Calc.S(row, "certificate_date"));
        Assert.Equal("2028-03-01", R9Calc.S(row, "certificate_expiry"));
        await R9Calc.OkAsync(await F6.StatusRouteAsync(w.Priya, ph.Id), "the return passes the gate");
        Assert.Equal("in_service", await F6.AssetStatusAsync(fx, w.Org, ph.Id));
    }

    [Fact] // FDA-32-AC3 (isolation): Nadia (Bravo) sending PH-07 out and reading Alpha's calibration record get the unknown-id 404 body and nothing changes; control: Priya reads the record, 200
    public async Task FDA32_AC3_GivenBravo_WhenSendingOutOrReading_ThenNotFound()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r7-32a3");
        var ph = await F6.InstrumentAsync(fx, w, "PH-07", name: "pH meter");
        var rec = await F6.RecordOkAsync(w.Priya, F6.PassBody(ph.Id, w.PriyaId, ref01.Id));
        var keep = Now;
        var b = await E.BravoAsync(fx, "32a3");
        Now = keep;
        await E.SameNotFoundAsync(() => SendOutAsync(b.Priya, Guid.CreateVersion7()), () => SendOutAsync(b.Priya, ph.Id), "Nadia sends PH-07 out");
        await E.SameNotFoundAsync(() => b.Priya.GetAsync($"{Calibration}/{Guid.CreateVersion7()}"), () => b.Priya.GetAsync($"{Calibration}/{rec}"), "Nadia reads the record");
        Assert.Empty(await F6.OosEventsAsync(fx, w.Org, ph.Id));
        Assert.Equal(0L, await AuditAsync(fx, b.Org, SentOut));
        await R9Calc.OkAsync(await w.Priya.GetAsync($"{Calibration}/{rec}"), "control: Priya reads the record");
        await R9Calc.OkAsync(await SendOutAsync(w.Priya, ph.Id), "control: Priya sends it out");
    }
}
