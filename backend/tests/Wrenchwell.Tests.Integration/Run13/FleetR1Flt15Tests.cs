using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R1, FLT-15 (red first): odometer and engine-hour meters on the vehicle class (contract 7: app.meter.code, M211), a reading from a
/// pack record layout field with meter_code (Q8 test layout, source_ref = the record id). The meter engine is VERIFIED, not rebuilt (FL2): on
/// disk a lower reading is stored flagged decrease, not current, with a meter_decrease data-quality item, and it needs a resolution later; the
/// entry's "the first is refused asking for a reason" is encoded as the built behaviour (recorded as a contradiction for the Orchestrator).
/// AC5 (the calendar maximum beside a meter trigger, PmGenerator) is verified by the existing Run4 PmMeterTests.PMS04_AC3 and pinned by the
/// structural Run13RoundR1Tests.FLT15_AC5.
/// </summary>
public sealed class FleetR1Flt15Tests(TestDatabase fx)
{
    [Fact] // FLT-15-AC1: saving T-101, saving it again, moving it out of and back into the class leaves exactly one Odometer (code odometer, range 0 to 2,000,000), one assets.meter.class_provisioned row, and no engine-hours meter
    public async Task FLT15_AC1_GivenVehicleClassMeters_WhenSavedTwiceAndReclassed_ThenOneOdometerOnce()
    {
        var w = await WorldAsync(fx, "15a1", At(2, 2, 9));
        var hannah = await HannahAsync(fx, w);
        var t101 = await VehicleAsync(fx, w, "T-101", hannah.Client);
        await R9Calc.OkAsync(await EditAsync(w, hannah.Client, t101, _ => { }), "save again");
        var pump = await fx.ClassAsync(w.Org, "Pump " + Hex(4));
        await R9Calc.OkAsync(await EditAsync(w, hannah.Client, t101, b =>
        {
            b["classId"] = pump;
            b["reason"] = "Unit converted to a stationary pump skid";
        }), "move out of the class");
        await R9Calc.OkAsync(await EditAsync(w, hannah.Client, t101, b =>
        {
            b["classId"] = w.VehicleClass;
            b["reason"] = "Unit back on the road as a truck";
        }), "move back into the class");

        var meters = await CodedMetersAsync(fx, w.Org, t101);
        var odometer = Assert.Single(meters, m => m.Split('|')[2] == "odometer").Split('|');
        Assert.Equal("Odometer", odometer[1]);
        Assert.Equal("0", odometer[3]);
        Assert.Equal("2000000", odometer[4]);
        Assert.DoesNotContain(meters, m => m.Split('|')[2] == "engine_hours");
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, MeterProvisioned, t101));
        var view = await R9Calc.OkAsync(await w.Dana.GetAsync($"{F13.V1}/assets/{t101}/meters"), "the vehicle's meters");
        var listed = (view["meters"] as JsonArray)?.OfType<JsonObject>().Single(m => R9Calc.S(m, "name") == "Odometer");
        Assert.Contains(R9Calc.S(listed, "unitCode") ?? string.Empty, new[] { "mi", "miles" });
    }

    [Fact] // FLT-15-AC2 (verification): odometer 125,400 on 1 February, then 125,100 on 3 February: the lower reading is not silently accepted: it is flagged decrease, it is not the current reading (125,400 stays), and a meter_decrease data-quality item is raised
    public async Task FLT15_AC2_GivenLowerReading_WhenEntered_ThenFlaggedNotCurrent()
    {
        var w = await WorldAsync(fx, "15a2", At(1, 30, 9));
        var t101 = await VehicleAsync(fx, w, "T-101");
        var odometer = await OdometerAsync(fx, w.Org, t101);
        var driver = await R4P.PersonAsync(fx, w.X, "Rosa", [w.North], "assets.view", "meters.view", "meters.create");
        Now = At(2, 1, 9);
        await R12Rec.CreatedAsync(await ReadingAsync(driver.Client, odometer, 125400m, At(2, 1, 8)), "125,400");
        Now = At(2, 3, 9);
        var lower = await ReadingAsync(driver.Client, odometer, 125100m, At(2, 3, 8));
        Assert.True(lower.IsSuccessStatusCode || (int)lower.StatusCode == 422, $"never a server error: {(int)lower.StatusCode}");
        Assert.Equal(125400m, await CurrentAsync(w.Dana, odometer));
        var stored = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT array_to_string(flags, ',') FROM app.meter_reading WHERE meter_id = @m AND value = 125100", ("m", odometer)));
        Assert.All(stored, f => Assert.Contains("decrease", f, StringComparison.Ordinal));
        if (lower.IsSuccessStatusCode)
            Assert.True(await fx.CountAsync(w.Org, "SELECT count(*) FROM app.data_quality_item WHERE kind = 'meter_decrease' AND to_jsonb(data_quality_item)::text LIKE '%' || @a || '%'",
                ("a", t101.ToString())) >= 1, "a meter_decrease data-quality item names the vehicle");
    }

    [Fact] // FLT-15-AC3: Hannah replaces the odometer on 1 March ("Instrument cluster replaced", first reading 12 mi); 340 on 4 March is the current reading without a decrease flag; the meter is in epoch 2 and the history keeps both epochs
    public async Task FLT15_AC3_GivenClusterReplaced_WhenNewReadingEntered_ThenNewSeriesNoFlag()
    {
        var w = await WorldAsync(fx, "15a3", At(2, 1, 8));
        var hannah = await HannahAsync(fx, w);
        var t101 = await VehicleAsync(fx, w, "T-101");
        var odometer = await OdometerAsync(fx, w.Org, t101);
        Now = At(2, 1, 9);
        await R12Rec.CreatedAsync(await ReadingAsync(hannah.Client, odometer, 125400m, At(2, 1, 8, 30)), "125,400");
        Now = At(3, 1, 10);
        var rv = (int)(await R9Calc.OkAsync(await hannah.Client.GetAsync($"{F13.V1}/meters/{odometer}"), "GET meter"))["meter"]!["rowVersion"]!;
        await R9Calc.OkAsync(await hannah.Client.PostAsync($"{F13.V1}/meters/{odometer}/replace",
            new { replacedAt = At(3, 1, 9), initialValue = 12m, reason = "Instrument cluster replaced", rowVersion = rv }), "replace the odometer");
        Now = At(3, 4, 9);
        await R12Rec.CreatedAsync(await ReadingAsync(hannah.Client, odometer, 340m, At(3, 4, 8)), "340 after the replacement");
        Assert.Equal(340m, await CurrentAsync(hannah.Client, odometer));
        Assert.Equal("2", (await CodedMetersAsync(fx, w.Org, t101)).Single(m => m.Split('|')[2] == "odometer").Split('|')[5]);
        Assert.Equal(string.Empty, await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT array_to_string(flags, ',') FROM app.meter_reading WHERE meter_id = @m AND value = 340", ("m", odometer))));
        Assert.Equal(2L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.meter_epoch WHERE meter_id = @m", ("m", odometer)));
    }

    [Fact] // FLT-15-AC4: a driver record with odometer 340 and occurred-at 4 March 06:10 Chicago writes a reading (source_ref the record id, time 06:10) and one meters.reading.recorded_from_record; 9,999,999 is refused 422 with the range text and no record; an empty odometer creates the record with no reading
    public async Task FLT15_AC4_GivenMeterCodeField_WhenRecordsSaved_ThenReadingFromRecordAndRangeRefusal()
    {
        var w = await WorldAsync(fx, "15a4", At(3, 1, 9));
        var p = await TestPackAsync(fx, w);
        var driver = await DriverAsync(fx, w);
        var t101 = await VehicleAsync(fx, w, "T-101");
        var odometer = await OdometerAsync(fx, w.Org, t101);
        Now = At(3, 4, 7);

        var rec = R9Calc.Id(await NoteOkAsync(driver.Client, p, w.North, t101, "DVIR-0304", NoteFields(At(3, 4, 6, 10), "340")));
        var reading = Assert.Single(await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT source_ref, observed_at FROM app.meter_reading WHERE meter_id = @m", ("m", odometer))));
        Assert.StartsWith(rec + "|", reading, StringComparison.Ordinal);
        var observed = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT observed_at FROM app.meter_reading WHERE meter_id = @m", ("m", odometer)));
        Assert.Equal(At(3, 4, 6, 10), new DateTimeOffset(DateTime.SpecifyKind(observed, DateTimeKind.Utc)));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, ReadingFromRecord, rec));

        await R9Calc.RefusedAsync(await NoteAsync(driver.Client, p, w.North, t101, "DVIR-HIGH", NoteFields(At(3, 4, 6, 20), "9999999")), 422, null, RangeText, "an implausible odometer");
        Assert.Equal(0L, await RecordsTitledAsync(fx, w.Org, "DVIR-HIGH"));

        await NoteOkAsync(driver.Client, p, w.North, t101, "DVIR-EMPTY", NoteFields(At(3, 4, 6, 30)));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", odometer)));
    }

    [Fact] // FLT-15-AC6: Bravo's administrator and an Alpha administrator limited to Depot South reading T-101's meters and posting a reading get the unknown 404 (same body) and no reading is written
    public async Task FLT15_AC6_GivenOtherOrgOrOutOfSite_WhenReadingOrPostingMeter_Then404()
    {
        var w = await WorldAsync(fx, "15a6", At(2, 1, 9));
        var t101 = await VehicleAsync(fx, w, "T-101");
        var odometer = await OdometerAsync(fx, w.Org, t101);
        var bravo = await BravoAsync(fx, "15a6");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (w.X.OutOfSite, "out of site") })
        {
            var unknown = await NotFoundAsync(await c.GetAsync($"{F13.V1}/assets/{Guid.CreateVersion7()}/meters"), "unknown asset meters");
            Assert.Equal(unknown, await NotFoundAsync(await c.GetAsync($"{F13.V1}/assets/{t101}/meters"), who + " reads T-101's meters"));
            var unknownPost = await NotFoundAsync(await ReadingAsync(c, Guid.CreateVersion7(), 100m, At(2, 1, 8)), "unknown meter reading");
            Assert.Equal(unknownPost, await NotFoundAsync(await ReadingAsync(c, odometer, 100m, At(2, 1, 8)), who + " posts a reading"));
        }

        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", odometer)));
    }

    [Fact] // FLT-15-AC6 NC1/NC2: a driver at Depot North reads the meters (200) and posts a reading (201)
    public async Task NC2_FLT15_AC6_GivenDriverAtDepotNorth_WhenReadingAndPosting_ThenServed()
    {
        var w = await WorldAsync(fx, "15a6n", At(2, 1, 9));
        var t101 = await VehicleAsync(fx, w, "T-101");
        var odometer = await OdometerAsync(fx, w.Org, t101);
        var driver = await R4P.PersonAsync(fx, w.X, "Rosa", [w.North], "assets.view", "meters.view", "meters.create");
        await R9Calc.OkAsync(await driver.Client.GetAsync($"{F13.V1}/assets/{t101}/meters"), "NC1: the driver reads");
        Assert.Equal(HttpStatusCode.Created, (await ReadingAsync(driver.Client, odometer, 100m, At(2, 1, 8))).StatusCode);
    }
}
