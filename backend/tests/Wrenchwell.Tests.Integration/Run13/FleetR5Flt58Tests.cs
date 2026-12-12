using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R5, FLT-58 (regulated records take addenda only) and R4 contract item 9 (the effective vehicle). The addendum chain is built
/// (PackRecordService.AddAddendumAsync); R5 adds (seams H2, H3): the corrected-to vehicle must be a vehicle of the organization visible to the
/// corrector (today any text is stored), the new layout flag no_addendum (refused 422 addendum_field_locked; the existing "immutable" key keeps
/// its snapshot meaning, SA-56), and the effective-vehicle helper that moves the record's vehicle reads (GET /pack-records/{id}/effective,
/// validity, packet, board) to the latest vehicle addendum. Deviations: F1213 (certification is app.certification, not a pack record: the
/// "outcome" of AC4 is not a layout field and is refused as such, SA-60); the DVIR defects are entries, not fields. Contract item 3, 4.
/// </summary>
public sealed class FleetR5Flt58Tests(TestDatabase fx)
{
    private sealed record Vw(F2.Dv D, Guid Report, Guid Trk41);

    private async Task<Vw> WrongVehicleAsync(string key, bool alsoSouth = false)
    {
        var d = await F2.DvirWorldAsync(fx, "r5-58" + key, alsoSouth);
        var trk41 = await F2.TruckAsync(fx, d.W, "TRK-41", alsoSouth ? d.South : null, company: "AF-41");
        await F2.MoveAsync(fx, d.W, At(3, 2, 18, 12));
        var report = F2.IdOf(await F2.NoDefectReportAsync(d.Jamal, d.T114));
        await F2.MoveAsync(fx, d.W, At(3, 3, 9));
        return new Vw(d, report, trk41);
    }

    [Fact] // FLT-58-AC1 (source acceptance; red: the effective read still names T-114 until the helper exists): Dana corrects the signed DVIR's vehicle to TRK-41 with a reason -> asset_id stays T-114 and locked, one field_change addendum (old T-114, new TRK-41, reason, Dana), the effective vehicle is TRK-41
    public async Task FLT58_AC1_GivenWrongVehicle_WhenCorrectedByAddendum_ThenOriginalKeptAndEffectiveMoves()
    {
        var v = await WrongVehicleAsync("a1");
        await R9Calc.OkAsync(await CorrectVehicleAsync(v.D.Dana, v.Report, v.Trk41), "correct the vehicle");
        Assert.Equal($"{v.D.T114}|true", await RecordAssetAsync(fx, v.D.Org, v.Report));
        var row = Assert.Single(await AddendumRowsAsync(fx, v.D.Org, v.Report)).Split('|');
        Assert.Equal("field_change", row[0]);
        Assert.Equal(VehicleField, row[1]);
        Assert.Contains(v.D.T114.ToString(), row[2], StringComparison.OrdinalIgnoreCase);
        Assert.Contains(v.Trk41.ToString(), row[3], StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Driver scanned the next bay's code", row[4]);
        Assert.Equal(v.Trk41.ToString(), await EffectiveVehicleAsync(v.D.Dana, v.Report), StringComparer.OrdinalIgnoreCase);
    }

    [Fact] // FLT-58-AC1 / contract 4 (red: valid-through reads asset_id): a signed periodic report filed against TRK-101 and corrected to TRK-41 gives TRK-41 the periodic valid-through and TRK-101 none
    public async Task FLT58_AC1_GivenCorrectedPeriodicReport_WhenValidityRead_ThenFollowsEffectiveVehicle()
    {
        var pi = await F3.InspectionWorldAsync(fx, "r5-58v", At(3, 1, 8));
        var trk41 = await F2.TruckAsync(fx, pi.W, "TRK-41", company: "AF-41");
        var report = await F3.SignedReportAsync(fx, pi, Date(3, 1), F3.FourPass, title: "PIR-WRONG");
        await R9Calc.OkAsync(await CorrectVehicleAsync(pi.Dana, report, trk41, "Inspector picked the wrong unit"), "correct the report's vehicle");
        Assert.Contains(F3.Report, (await F3.ValidityViewAsync(pi.Dana, trk41)).ToJsonString(), StringComparison.Ordinal);
        Assert.Empty(await F3.CurrentValidityAsync(fx, pi.Org, pi.Trk101, F3.Report));
    }

    [Fact] // FLT-58-AC1 / contract 4 (red: the board reads asset_id): after the correction the fleet board row of TRK-41 shows the periodic valid-through and TRK-101's does not
    public async Task FLT58_AC1_GivenCorrectedPeriodicReport_WhenBoardRun_ThenRowOfEffectiveVehicle()
    {
        var pi = await F3.InspectionWorldAsync(fx, "r5-58b", At(3, 1, 8));
        var trk41 = await F2.TruckAsync(fx, pi.W, "TRK-41", company: "AF-41");
        var report = await F3.SignedReportAsync(fx, pi, Date(3, 1), F3.FourPass, title: "PIR-WRONG-B");
        await R9Calc.OkAsync(await CorrectVehicleAsync(pi.Dana, report, trk41, "Inspector picked the wrong unit"), "correct the report's vehicle");
        var rows = await F3.RowsAsync(pi.Dana, await F4.BoardCodeAsync(pi.Dana), pi.North);
        Assert.False(string.IsNullOrEmpty(F4.Col(F4.RowOf(rows, "TRK-41"), "periodic_valid_through")), "TRK-41 carries the corrected report's valid-through");
        Assert.True(string.IsNullOrEmpty(F4.Col(F4.RowOf(rows, "TRK-101"), "periodic_valid_through")), "TRK-101 no longer carries it");
    }

    [Fact] // FLT-58-AC1 / contract 4 (red: the packet reads asset_id): the TRK-41 vehicle packet lists the corrected DVIR and the T-114 packet shows it "corrected to TRK-41"
    public async Task FLT58_AC1_GivenCorrectedDvir_WhenPacketsBuilt_ThenListedUnderEffectiveVehicle()
    {
        var v = await WrongVehicleAsync("pk");
        await R9Calc.OkAsync(await CorrectVehicleAsync(v.D.Dana, v.Report, v.Trk41), "correct the vehicle");
        var p41 = F4.Ready(await F4.PacketAsync(v.D.W.X, v.D.Dana, v.Trk41));
        var p114 = F4.Ready(await F4.PacketAsync(v.D.W.X, v.D.Dana, v.D.T114));
        Assert.Contains(v.Report.ToString(), PacketText(p41), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("corrected to TRK-41", PacketText(p114), StringComparison.Ordinal);
    }

    private static string PacketText(F4.Pk p) => string.Join("\n", (p.Zip ?? []).Select(kv => System.Text.Encoding.UTF8.GetString(kv.Value)));

    [Fact] // FLT-58-AC2 (guard): a PUT of the locked DVIR answers 409 record_locked with the locked sentence and nothing changes
    public async Task FLT58_AC2_GivenLockedDvir_WhenEdited_Then409RecordLocked()
    {
        var v = await WrongVehicleAsync("a2");
        // Run 13 R5 copy-in fix (H20, disclosed): the record edit route is PATCH /pack-records/{id} (PackRecordEndpoints.cs:52); a PUT answers 405
        var res = await v.D.Dana.SendAsync(HttpMethod.Patch, $"{R2Pack.PackRecords}/{v.Report}", new Dictionary<string, object?>
        {
            ["title"] = "edited", ["fields"] = new Dictionary<string, object?> { [VehicleField] = v.Trk41.ToString() }, ["rowVersion"] = 1,
        });
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == 409 && F3.LockedCodes.Any(c => body.Contains(c, StringComparison.Ordinal)), $"edit of the locked DVIR: 409 locked, got {(int)res.StatusCode} {body}");
        Assert.Equal($"{v.D.T114}|true", await RecordAssetAsync(fx, v.D.Org, v.Report));
        Assert.Equal(0L, await AddendaCountAsync(fx, v.D.Org, v.Report));
    }

    [Fact] // FLT-58-AC3 (guard): reason "ok" is refused naming the reason; field code asset_id is refused "is not a field of this record type"; no addendum row
    public async Task FLT58_AC3_GivenShortReasonOrNonLayoutField_WhenAddendum_ThenRefused()
    {
        var v = await WrongVehicleAsync("a3");
        var shortReason = await ErrorsAsync(await CorrectVehicleAsync(v.D.Dana, v.Report, v.Trk41, "ok"), "reason ok");
        Assert.True(shortReason.ContainsKey("reason"), "names reason");
        await R9Calc.RefusedAsync(await AddendumAsync(v.D.Dana, v.Report, "asset_id", v.Trk41.ToString(), "Driver scanned the next bay's code"), 422, FieldsInvalid, NotAField, "asset_id");
        Assert.Equal(0L, await AddendaCountAsync(fx, v.D.Org, v.Report));
    }

    [Fact] // FLT-58-AC4 (red: check_kind is not flagged today and a no_defect correction is stored): an addendum setting the DVIR check_kind to no_defect is refused 422 addendum_field_locked (layout no_addendum, SA-56); "outcome" and "defect" are not fields (SA-60); a note addendum is accepted and kept next to the original
    public async Task FLT58_AC4_GivenDefectReport_WhenAddendumErasesDefect_ThenRefusedAndNoteAccepted()
    {
        var d = await F2.DvirWorldAsync(fx, "r5-58a4");
        await F2.MoveAsync(fx, d.W, At(3, 2, 18, 12));
        var report = F2.IdOf(await F2.DefectReportAsync(d.Jamal, d.T114, F2.BrakeLeak));
        await R9Calc.RefusedAsync(await AddendumAsync(d.Dana, report, "check_kind", "no_defect", "Defect was a mistake"), 422, AddendumFieldLocked, "check_kind", "check_kind locked");
        foreach (var f in new[] { "outcome", "defect" })
            await R9Calc.RefusedAsync(await AddendumAsync(d.Dana, report, f, "repair_unnecessary", "Not needed after all"), 422, FieldsInvalid, NotAField, f);
        await R9Calc.OkAsync(await AddendumAsync(d.Dana, report, null, null, "Defect text corrected: right brake chamber"), "a note addendum");
        var rows = await AddendumRowsAsync(fx, d.Org, report);
        Assert.Equal("note", Assert.Single(rows).Split('|')[0]);
        Assert.Single(await F2.DefectRowsAsync(fx, d.Org, report));
    }

    [Fact] // FLT-58-AC5 (red: any text is stored as the new vehicle today): an Alpha user names Bravo's vehicle id (same tag TRK-41) -> 404 as an unknown vehicle, no row; NC1 the Alpha TRK-41 correction succeeds
    public async Task FLT58_AC5_GivenBravoVehicleId_WhenCorrected_Then404UnknownVehicle()
    {
        var v = await WrongVehicleAsync("a5");
        var b = await F2.BravoFleetAsync(fx, v.D.W, "58a5");
        var bravoW = new W(b, v.D.W.PackId, await VehicleClassAsync(fx, b.Org));
        var bravo41 = await F2.TruckAsync(fx, bravoW, "TRK-41", b.South, company: "BF-41");
        Assert.True(Is404(await CorrectVehicleAsync(v.D.Dana, v.Report, bravo41)), "a Bravo vehicle is an unknown vehicle");
        Assert.True(Is404(await CorrectVehicleAsync(v.D.Dana, v.Report, Guid.CreateVersion7())), "an unknown vehicle id: 404");
        Assert.Equal(0L, await AddendaCountAsync(fx, v.D.Org, v.Report));
        await R9Calc.OkAsync(await CorrectVehicleAsync(v.D.Dana, v.Report, v.Trk41), "NC1: the Alpha TRK-41 correction");
    }

    [Fact] // FLT-58-AC5 (guard / red): an Alpha user with pack_records.sign and edit at Depot South only posts the addendum on the Depot North DVIR -> 404 unknown record; a user at Depot North only correcting to a Depot South vehicle -> 404 unknown vehicle (needs both sites); neither writes a row
    public async Task FLT58_AC5_GivenOutOfSiteCorrector_WhenAddendum_Then404()
    {
        var v = await WrongVehicleAsync("a5s", alsoSouth: true);
        var south = await R4P.PersonAsync(fx, v.D.W.X, "Sam", [v.D.South], "assets.view", "pack_records.view", "pack_records.edit", "pack_records.sign");
        await F2.SameNotFoundAsync(() => CorrectVehicleAsync(south.Client, Guid.CreateVersion7(), v.Trk41), () => CorrectVehicleAsync(south.Client, v.Report, v.Trk41), "out-of-site corrector");
        var north = await R4P.PersonAsync(fx, v.D.W.X, "Nell", [v.D.North], "assets.view", "pack_records.view", "pack_records.edit", "pack_records.sign");
        Assert.True(Is404(await CorrectVehicleAsync(north.Client, v.Report, v.Trk41)), "a vehicle at a site the corrector cannot see: 404");
        Assert.Equal(0L, await AddendaCountAsync(fx, v.D.Org, v.Report));
    }

    [Fact] // FLT-58-AC6 (guard): the correction writes one records.packaddendum.added row (field vehicle, old, new, reason, source ui); an API key (service account) correcting is refused regulated_action_person_only
    public async Task FLT58_AC6_GivenCorrection_WhenSaved_ThenAuditedAndKeyRefused()
    {
        var v = await WrongVehicleAsync("a6");
        await R9Calc.OkAsync(await CorrectVehicleAsync(v.D.Dana, v.Report, v.Trk41), "correct the vehicle");
        var audit = await F2.PayloadAsync(fx, v.D.Org, AddendumAdded, v.Report);
        foreach (var t in new[] { VehicleField, v.Trk41.ToString(), "Driver scanned the next bay's code" }) Assert.Contains(t, audit, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ui", await AuditPayloadsAsync(fx, v.D.Org, AddendumAdded), StringComparison.Ordinal);
        var ex = await R12Rec.InvokeAsync(v.D.Org, ActorKind.ServiceAccount, Guid.CreateVersion7(), "api", "PackRecordService", "AddAddendumAsync",
            new { fieldCode = VehicleField, newValue = v.D.T114.ToString(), reason = "Key corrects it back" }, [v.Report]);
        Assert.True(R12Rec.IsPersonOnly(ex), "API key correction: " + R12Rec.Show(ex));
        Assert.Single(await AddendumRowsAsync(fx, v.D.Org, v.Report));
    }

    [Fact] // FLT-58-AC6 (failing audit writer, guard): with records.packaddendum.added inserts refused the correction fails and no addendum row exists
    public async Task FLT58_AC6_GivenAuditInsertFails_WhenCorrected_ThenRolledBack()
    {
        var v = await WrongVehicleAsync("a6f");
        var res = await R9Calc.WithAuditRefusedAsync(fx, v.D.Org, AddendumAdded, () => CorrectVehicleAsync(v.D.Dana, v.Report, v.Trk41));
        Assert.False(res.IsSuccessStatusCode, "the correction without its audit row fails");
        Assert.Equal(0L, await AddendaCountAsync(fx, v.D.Org, v.Report));
    }

    [Fact] // FLT-58-AC7 concurrency (red on the effective vehicle): the same X-Client-Operation-Id twice returns the first result with one row; a second user's later correction to a third vehicle is a later addendum and the effective vehicle is the later one; both rows stay
    public async Task FLT58_AC7_GivenRepeatedAndLaterCorrections_WhenProcessed_ThenIdempotentAndLatestWins()
    {
        var v = await WrongVehicleAsync("a7");
        var trk77 = await F2.TruckAsync(fx, v.D.W, "TRK-77", company: "AF-77");
        var op = Guid.NewGuid().ToString();
        var first = await R9Calc.OkAsync(await CorrectVehicleAsync(v.D.Dana, v.Report, v.Trk41, op: op), "first");
        var again = await R9Calc.OkAsync(await CorrectVehicleAsync(v.D.Dana, v.Report, v.Trk41, op: op), "replay");
        Assert.Equal(R9Calc.S(first, "id"), R9Calc.S(again, "id"));
        Assert.Single(await AddendumRowsAsync(fx, v.D.Org, v.Report));
        await F2.MoveAsync(fx, v.D.W, At(3, 3, 10));
        var hannah = await HannahAsync(fx, v.D.W);
        await R9Calc.OkAsync(await CorrectVehicleAsync(hannah.Client, v.Report, trk77, "Second check: the unit was TRK-77"), "the later correction");
        Assert.Equal(2, (await AddendumRowsAsync(fx, v.D.Org, v.Report)).Count);
        Assert.Equal(trk77.ToString(), await EffectiveVehicleAsync(v.D.Dana, v.Report), StringComparer.OrdinalIgnoreCase);
    }

    [Fact] // FLT-58-AC7 (concurrency, guard): two parallel corrections with the same operation id store exactly one addendum
    public async Task FLT58_AC7_GivenParallelSameOperation_WhenPosted_ThenOneRow()
    {
        var v = await WrongVehicleAsync("a7p");
        var op = Guid.NewGuid().ToString();
        var results = await Task.WhenAll(CorrectVehicleAsync(v.D.Dana, v.Report, v.Trk41, op: op), CorrectVehicleAsync(v.D.Dana, v.Report, v.Trk41, op: op));
        Assert.Contains(results, r => r.IsSuccessStatusCode);
        Assert.Single(await AddendumRowsAsync(fx, v.D.Org, v.Report));
    }
}
