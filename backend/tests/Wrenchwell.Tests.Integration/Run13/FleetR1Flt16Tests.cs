using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R1, FLT-16 (red first, a foundation item): the identification snapshot copied AS OF the record's occurred-at (contract 15; the Q8
/// test layout loaded by a test pack: asset_tag from asset.tag, serial_number, company_number and owner_name from the effective-dated
/// attributes). The tag history boundary is moved by set-up SQL after the API tag change (FleetR1Support.RetagAsync), so the as-of read is
/// tested against a known instant; set-up only, never asserted.
/// </summary>
public sealed class FleetR1Flt16Tests(TestDatabase fx)
{
    private sealed record Snap(W W, TestPack P, R2Pack.Person Driver, R2Pack.Person Hannah, Guid T101);

    /// <summary>T-101 (serial ...01) with tag T-101 until 31 March and T-901 from 1 April; owner Delta Lease Co until 31 March, Gulf Truck Leasing from 1 April.</summary>
    private async Task<Snap> SnapAsync(string key)
    {
        var w = await WorldAsync(fx, key, At(2, 20, 9));
        var p = await TestPackAsync(fx, w);
        var driver = await DriverAsync(fx, w);
        var hannah = await HannahAsync(fx, w);
        // QA fix after green run 1: the first owner is saved with the vehicle (a second changed value on the save date is 409 by design)
        var t101 = await VehicleAsync(fx, w, "T-101", attributes: Complete(ownership: "leased", owner: "Delta Lease Co"));
        await TagFromYearStartAsync(fx, t101, "T-101");
        Now = At(4, 3, 9);
        await R9Calc.OkAsync(await BatchAsync(hannah.Client, t101, BatchBody(D(4, 1), "changed", null, (OwnerName, "Gulf Truck Leasing"))), "Gulf Truck Leasing from 1 April");
        await RetagAsync(fx, w, t101, "T-101", "T-901", At(4, 1, 0, 0));
        Now = At(4, 3, 10);
        return new Snap(w, p, driver, hannah, t101);
    }

    [Fact] // FLT-16-AC1: a late record entered on 3 April with occurred-at 30 March 21:40 Chicago stores tag T-101, owner Delta Lease Co and the serial number; a record with occurred-at 2 April 08:00 stores T-901 and Gulf Truck Leasing
    public async Task FLT16_AC1_GivenTagAndOwnerChange_WhenRecordsEntered_ThenValuesAsOfOccurredAt()
    {
        var s = await SnapAsync("16a1");
        var late = R9Calc.Id(await NoteOkAsync(s.Driver.Client, s.P, s.W.North, s.T101, "DVIR-0330", NoteFields(At(3, 30, 21, 40))));
        var april = R9Calc.Id(await NoteOkAsync(s.Driver.Client, s.P, s.W.North, s.T101, "DVIR-0402", NoteFields(At(4, 2, 8, 0))));
        var f1 = await StoredFieldsAsync(fx, s.W.Org, late);
        Assert.Equal("T-101", Str(f1, "asset_tag"));
        Assert.Equal("Delta Lease Co", Str(f1, "owner_name"));
        Assert.Equal("1FUJGLDR5KLTEST01", Str(f1, "serial_number"));
        var f2 = await StoredFieldsAsync(fx, s.W.Org, april);
        Assert.Equal("T-901", Str(f2, "asset_tag"));
        Assert.Equal("Gulf Truck Leasing", Str(f2, "owner_name"));
    }

    [Fact] // FLT-16-AC2: the 30 March record signed and locked; on 1 May the tag becomes T-950, the owner Bayou Fleet Finance and the serial number is corrected to ...02: the record still shows T-101, Delta Lease Co and ...01; an edit of the snapshot fields is 409 record_locked; an addendum with a reason is accepted (records.packaddendum.added)
    public async Task FLT16_AC2_GivenLockedRecord_WhenIdentificationChangesLater_ThenRecordUnchangedAndAddendumOnly()
    {
        var s = await SnapAsync("16a2");
        var rec = R9Calc.Id(await NoteOkAsync(s.Driver.Client, s.P, s.W.North, s.T101, "DVIR-0330", NoteFields(At(3, 30, 21, 40))));
        await R3Sig.SignOkAsync(fx, s.Driver, rec, 1, what: "the driver signs the report");
        Assert.True((await R12Rec.LockRowAsync(fx, s.W.Org, rec)).LockedAt is not null, "set-up control: the record is locked by its signature");

        Now = At(5, 1, 9);
        await R9Calc.OkAsync(await BatchAsync(s.Hannah.Client, s.T101, BatchBody(D(5, 1), "changed", null, (OwnerName, "Bayou Fleet Finance"))), "Bayou Fleet Finance");
        await RetagAsync(fx, s.W, s.T101, "T-901", "T-950", At(5, 1, 0, 0));
        await R9Calc.OkAsync(await EditAsync(s.W, s.Hannah.Client, s.T101, b => b["serialNumber"] = "1FUJGLDR5KLTEST02"), "serial number corrected");

        var f = await StoredFieldsAsync(fx, s.W.Org, rec);
        Assert.Equal("T-101", Str(f, "asset_tag"));
        Assert.Equal("Delta Lease Co", Str(f, "owner_name"));
        Assert.Equal("1FUJGLDR5KLTEST01", Str(f, "serial_number"));

        // QA fix after green run 4: the edit and the addendum are made by Hannah, who holds pack_records.edit at Depot North (the permission check runs before the lock check, as built)
        var seen = await R2Pack.GetAsync(s.Hannah.Client, rec);
        await R9Calc.RefusedAsync(await R2Pack.PatchAsync(s.Hannah.Client, rec, new() { ["asset_tag"] = "T-950" }, R2Pack.RowVersion(seen)), 409, RecordLocked, null, "edit the snapshot");
        var before = await AuditNamingAsync(fx, s.W.Org, AddendumAdded, rec);
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(s.Hannah.Client, rec, "serial_number", "1FUJGLDR5KLTEST02", "Serial number corrected per the title document"), "addendum");
        Assert.Equal(before + 1, await AuditNamingAsync(fx, s.W.Org, AddendumAdded, rec));
        Assert.Equal("1FUJGLDR5KLTEST01", Str(await StoredFieldsAsync(fx, s.W.Org, rec), "serial_number"));
    }

    [Fact] // FLT-16-AC3: a vehicle with no owner value in force at the occurred-at gets a record with owner empty and snapshotGaps ["owner_name"]; a candidate layout with prefill_from "asset.colour" is refused at load at record_layouts[0].fields[3].prefill_from, "source asset.colour is not allowed"
    public async Task FLT16_AC3_GivenNoValueAndUnknownSource_WhenCreatedAndLoaded_ThenGapAndRefusal()
    {
        var w = await WorldAsync(fx, "16a3", At(2, 1, 9));
        var p = await TestPackAsync(fx, w);
        var driver = await DriverAsync(fx, w);
        var t401 = await VehicleAsync(fx, w, "T-401", attributes: Complete(marked: true, company: "401"));
        Now = At(2, 1, 10);
        var made = await NoteOkAsync(driver.Client, p, w.North, t401, "DVIR-0201", NoteFields(At(2, 1, 9, 30)));
        Assert.Equal(["owner_name"], (made["snapshotGaps"] as JsonArray)?.Select(g => (string?)g ?? string.Empty).ToArray() ?? []);
        Assert.True(string.IsNullOrEmpty(Str(await StoredFieldsAsync(fx, w.Org, R9Calc.Id(made)), "owner_name")), "owner stored empty");

        var code = NewCode();
        var fields = new JsonArray
        {
            new JsonObject { ["code"] = "summary", ["label"] = "Summary", ["kind"] = "text" },
            new JsonObject { ["code"] = "occurred_at", ["label"] = "Occurred at", ["kind"] = "datetime" },
            new JsonObject { ["code"] = "asset_tag", ["label"] = "Unit tag", ["kind"] = "text", ["prefill_from"] = "asset.tag" },
            new JsonObject { ["code"] = "colour", ["label"] = "Colour", ["kind"] = "text", ["prefill_from"] = "asset.colour" },
        };
        var o = await LoadTextAsync(code, TestPackJson(code, "1.0.1", D(1, 15), fields: fields));
        R12Pack.Refused(o, null, "record_layouts[0].fields[3].prefill_from", "source asset.colour is not allowed");
        Assert.Equal(0L, await R12Pack.ContentVersionsAsync(fx, code));
    }

    [Fact] // FLT-16-AC4: Bravo's administrator and an Alpha administrator limited to Depot South creating a record naming T-101 and reading Alpha's record get the same 404 bodies as an unknown asset and an unknown record; nothing is returned
    public async Task FLT16_AC4_GivenOtherOrgOrOutOfSite_WhenCreatingOrReadingSnapshot_Then404()
    {
        var w = await WorldAsync(fx, "16a4", At(2, 1, 9));
        var p = await TestPackAsync(fx, w);
        var driver = await DriverAsync(fx, w);
        // QA fix after green run 1: the first owner is saved with the vehicle (a second changed value on the save date is 409 by design)
        var t101 = await VehicleAsync(fx, w, "T-101", attributes: Complete(ownership: "leased", owner: "Delta Lease Co"));
        Now = At(2, 1, 10);
        var rec = R9Calc.Id(await NoteOkAsync(driver.Client, p, w.North, t101, "DVIR-A", NoteFields(At(2, 1, 9, 30))));
        var bravo = await BravoAsync(fx, "16a4");
        foreach (var (c, who, site) in new[] { (bravo.AdminA, "Bravo", bravo.South), (w.X.OutOfSite, "out of site", w.South) })
        {
            var unknownCreate = await NotFoundAsync(await NoteAsync(c, p, site, Guid.CreateVersion7(), "DVIR-U", NoteFields(At(2, 1, 9, 40))), "create naming an unknown asset");
            var create = await NotFoundAsync(await NoteAsync(c, p, site, t101, "DVIR-X", NoteFields(At(2, 1, 9, 40))), who + " creates naming T-101");
            Assert.Equal(unknownCreate, create);
            Assert.DoesNotContain("T-101", create, StringComparison.Ordinal);
            Assert.Equal(await R2Pack.UnknownRecordBodyAsync(c), await NotFoundAsync(await c.GetAsync($"{R2Pack.PackRecords}/{rec}"), who + " reads Alpha's record"));
        }

        Assert.Equal(0L, await RecordsTitledAsync(fx, w.Org, "DVIR-X"));
    }

    [Fact] // FLT-16-AC4 NC1/NC2: a driver at Depot North creates a record naming T-101 (201) and reads its snapshot (200)
    public async Task NC1_FLT16_AC4_GivenDriverAtDepotNorth_WhenCreatingAndReading_ThenServed()
    {
        var w = await WorldAsync(fx, "16a4n", At(2, 1, 9));
        var p = await TestPackAsync(fx, w);
        var driver = await DriverAsync(fx, w);
        // QA fix after green run 1: the first owner is saved with the vehicle (a second changed value on the save date is 409 by design)
        var t101 = await VehicleAsync(fx, w, "T-101", attributes: Complete(ownership: "leased", owner: "Delta Lease Co"));
        Now = At(2, 1, 10);
        var rec = R9Calc.Id(await NoteOkAsync(driver.Client, p, w.North, t101, "DVIR-N", NoteFields(At(2, 1, 9, 30))));
        Assert.Equal("T-101", R2Pack.Field(await R2Pack.GetAsync(driver.Client, rec), "asset_tag"));
    }

    [Fact] // FLT-16-AC5: with records.packrecord.created refused at the database no record remains; with the normal writer one row lists each snapshot field, its source, the as-of instant and the value
    public async Task FLT16_AC5_GivenFailingWriter_WhenRecordCreated_ThenRolledBackThenSnapshotInAudit()
    {
        var w = await WorldAsync(fx, "16a5", At(2, 1, 9));
        var p = await TestPackAsync(fx, w);
        var driver = await DriverAsync(fx, w);
        // QA fix after green run 1: the first owner is saved with the vehicle (a second changed value on the save date is 409 by design)
        var t101 = await VehicleAsync(fx, w, "T-101", attributes: Complete(ownership: "leased", owner: "Delta Lease Co"));
        Now = At(2, 1, 10);
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, PackRecordCreated, () => NoteAsync(driver.Client, p, w.North, t101, "DVIR-FAIL", NoteFields(At(2, 1, 9, 30))));
        Assert.False(res.IsSuccessStatusCode, $"the create fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(0L, await RecordsTitledAsync(fx, w.Org, "DVIR-FAIL"));

        var rec = R9Calc.Id(await NoteOkAsync(driver.Client, p, w.North, t101, "DVIR-OK", NoteFields(At(2, 1, 9, 30))));
        Assert.Equal(1L, await AuditAsync(fx, w.Org, PackRecordCreated, rec));
        var text = await AuditTextAsync(fx, w.Org, PackRecordCreated, rec);
        foreach (var t in new[] { "snapshot", "asset_tag", "asset.tag", "T-101", "serial_number", "asset.serial_number", "1FUJGLDR5KLTEST01", "field", "source", "value" })
            Assert.Contains(t, text, StringComparison.Ordinal);
        // QA fix after green run 4: the audit writer serializes payload names in snake_case (as_of); either spelling is the as-of instant
        Assert.True(text.Contains("\"as_of\"", StringComparison.Ordinal) || text.Contains("\"asOf\"", StringComparison.Ordinal), "each snapshot row names its as-of instant: " + text);
    }

    [Fact] // FLT-16-AC6: two drivers entering records for T-101 with the same occurred-at at the same time, the tag boundary at that very instant: both creations succeed and both store the same tag and owner pair
    public async Task FLT16_AC6_GivenSameInstantTwoRecords_WhenSavedConcurrently_ThenOneConsistentPairEach()
    {
        var w = await WorldAsync(fx, "16a6", At(2, 20, 9));
        var p = await TestPackAsync(fx, w);
        var d1 = await DriverAsync(fx, w, "Ana");
        var d2 = await DriverAsync(fx, w, "Ben");
        var hannah = await HannahAsync(fx, w);
        // QA fix after green run 1: the first owner is saved with the vehicle (a second changed value on the save date is 409 by design)
        var t101 = await VehicleAsync(fx, w, "T-101", attributes: Complete(ownership: "leased", owner: "Delta Lease Co"));
        await TagFromYearStartAsync(fx, t101, "T-101");
        Now = At(3, 31, 9);
        var instant = At(3, 30, 21, 40);
        await RetagAsync(fx, w, t101, "T-101", "T-901", instant);

        var both = await Task.WhenAll(NoteAsync(d1.Client, p, w.North, t101, "DVIR-ANA", NoteFields(instant)), NoteAsync(d2.Client, p, w.North, t101, "DVIR-BEN", NoteFields(instant)));
        Assert.All(both, r => Assert.True(r.IsSuccessStatusCode, $"neither creation fails: {(int)r.StatusCode}"));
        var pairs = new List<string>();
        foreach (var r in both)
        {
            var f = await StoredFieldsAsync(fx, w.Org, R9Calc.Id(await R12Rec.CreatedAsync(r, "record")));
            pairs.Add($"{Str(f, "asset_tag")}|{Str(f, "owner_name")}");
        }

        Assert.Single(pairs.Distinct());
        Assert.Equal("Delta Lease Co", pairs[0].Split('|')[1]);
        Assert.Contains(pairs[0].Split('|')[0], new[] { "T-101", "T-901" });
    }
}
