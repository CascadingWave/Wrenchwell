using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R1, FLT-12 (red first, a foundation item): the vehicle record with required attributes per class, saved only when complete
/// (contract 2, 12, 14; FleetR1Support.cs Q3, Q4). The class rules are the vehicle class pack_config.required_fields; identification edits
/// need assets.edit and the class action verb fleet.edit at the asset's site; one assets.vehicle.identification_changed row per save that
/// changes make, model, serial number, year, company number or marked, in the save's transaction.
/// </summary>
public sealed class FleetR1Flt12Tests(TestDatabase fx)
{
    [Fact] // FLT-12-AC1: Hannah saves a new Vehicle T-101 with make, year 2019, marked false and no serial number: 422 errors.serialNumber = ["Serial number is required for class Vehicle."]; no asset, attribute or audit row
    public async Task FLT12_AC1_GivenVehicleWithoutSerial_WhenSaved_Then422NamingSerialNumber()
    {
        var w = await WorldAsync(fx, "12a1", At(2, 2, 9));
        var hannah = await HannahAsync(fx, w);
        var res = await CreateAsync(hannah.Client, VehicleBody(w.VehicleClass, await YardAsync(fx, w), "T-101", "Freightliner", null, Complete()));
        var errors = await ErrorsAsync(res, "save without a serial number");
        Assert.True(errors.TryGetValue("serialNumber", out var serial), "errors name serialNumber: " + string.Join(", ", errors.Keys));
        Assert.Equal([SerialRequiredText], serial);
        Assert.Equal(0L, await AssetsTaggedAsync(fx, w.Org, "T-101"));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.attribute_value_history WHERE subject_kind = 'asset'"));
        Assert.Equal(0L, await AuditAsync(fx, w.Org, IdentificationChanged));
        Assert.Equal(0L, await AuditAsync(fx, w.Org, "asset.created"));
    }

    [Fact] // FLT-12-AC2: the complete vehicle saves (201): serial number and make on the asset, fleet_year 2019 and fleet_ownership carrier_owned written, one assets.vehicle.identification_changed row, and the vehicle is listed in the class (fleet/vehicles reads the asset list by class)
    public async Task FLT12_AC2_GivenCompleteVehicle_WhenSaved_ThenAssetAttributesAndAuditTogether()
    {
        var w = await WorldAsync(fx, "12a2", At(2, 2, 9));
        var hannah = await HannahAsync(fx, w);
        var res = await CreateAsync(hannah.Client, VehicleBody(w.VehicleClass, await YardAsync(fx, w), "T-101", "Freightliner", "1FUJGLDR5KLTEST01", Complete(), "Cascadia"));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var id = R9Calc.Id(await R12Rec.CreatedAsync(res, "create T-101"));
        Assert.Equal("1FUJGLDR5KLTEST01", await AssetColumnAsync(fx, w.Org, id, "serial_number"));
        Assert.Equal("Freightliner", await AssetColumnAsync(fx, w.Org, id, "manufacturer"));
        Assert.StartsWith("2019|", Assert.Single(await AttrRowsAsync(fx, w.Org, id, Year)), StringComparison.Ordinal);
        Assert.StartsWith("carrier_owned|", Assert.Single(await AttrRowsAsync(fx, w.Org, id, Ownership)), StringComparison.Ordinal);
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, IdentificationChanged, id));
        var list = await (await hannah.Client.GetAsync($"{F13.Assets}?classId={w.VehicleClass}")).Content.ReadAsStringAsync();
        Assert.Contains(id.ToString(), list, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FLT-12-AC3: marked true without a company number is 422 errors.companyNumber = ["Company number is required when the vehicle is marked."] and nothing changes; with "101" it saves and fleet_company_number is effective from the save date (3 February); unticking marked later keeps the value
    public async Task FLT12_AC3_GivenMarkedWithoutCompanyNumber_WhenEdited_ThenConditional422ThenEffectiveDated()
    {
        var w = await WorldAsync(fx, "12a3", At(2, 2, 9));
        var hannah = await HannahAsync(fx, w);
        var t101 = await VehicleAsync(fx, w, "T-101", hannah.Client);
        Now = At(2, 3, 10);
        var before = await AttrCountAsync(fx, w.Org, t101);
        var errors = await ErrorsAsync(await EditAsync(w, hannah.Client, t101, b => b["attributes"] = new[] { Attr(Marked, "true") }), "marked without a company number");
        Assert.True(errors.TryGetValue("companyNumber", out var company), "errors name companyNumber: " + string.Join(", ", errors.Keys));
        Assert.Equal([CompanyRequiredText], company);
        Assert.Equal(before, await AttrCountAsync(fx, w.Org, t101));

        await R9Calc.OkAsync(await EditAsync(w, hannah.Client, t101, b => b["attributes"] = new[] { Attr(Marked, "true"), Attr(CompanyNumber, "101") }), "marked with company number 101");
        Assert.Equal("101|" + D(2, 3), string.Join("|", Assert.Single(await AttrRowsAsync(fx, w.Org, t101, CompanyNumber)).Split('|').Take(2)));

        Now = At(2, 4, 10);
        await R9Calc.OkAsync(await EditAsync(w, hannah.Client, t101, b => b["attributes"] = new[] { Attr(Marked, "false") }), "untick marked");
        Assert.Equal("101", await AttrValueAsync(hannah.Client, t101, CompanyNumber, D(2, 4)));
    }

    [Fact] // FLT-12-AC4: on 3 February a year of Y+4 is 422 "Year must be between 1900 and Y+1."; a technician's quick create into Vehicle is 422 class_requires_full_record; moving "Pump 7" to Vehicle without serial number is 422 naming serial number, make and year; an import row of a Vehicle without a year is rejected naming the year and the other row imports
    public async Task FLT12_AC4_GivenYearRangeAndOtherSavePaths_WhenSaved_ThenEachRefusedWithFields()
    {
        var w = await WorldAsync(fx, "12a4", At(2, 3, 9));
        var hannah = await HannahAsync(fx, w);
        Now = At(2, 3, 10);
        var tooLate = (R5.Y + 4).ToString(CultureInfo.InvariantCulture);
        var yard = await YardAsync(fx, w);
        var res = await CreateAsync(hannah.Client, VehicleBody(w.VehicleClass, yard, "T-131", "Freightliner", "1FUJGLDR5KLTEST31", Complete(year: tooLate)));
        var errors = await ErrorsAsync(res, "year out of range");
        Assert.True(errors.TryGetValue("year", out var year), "errors name year: " + string.Join(", ", errors.Keys));
        Assert.Equal([YearRangeText(R5.Y + 1)], year);

        var quick = VehicleBody(w.VehicleClass, yard, "T-132", null, null, [], quick: true);
        await R9Calc.RefusedAsync(await CreateAsync(w.X.SouthTech, quick), 422, ClassRequiresFull, null, "a technician quick-creates a Vehicle");
        Assert.Equal(0L, await AssetsTaggedAsync(fx, w.Org, "T-132"));

        var pump = await fx.ClassAsync(w.Org, "Pump " + Hex(4));
        var pump7 = await R4Assets.CreateAssetAsync(w.Dana, R4Assets.NewAsset(pump, yard, "Pump 7", "P-7-" + Hex(4).ToUpperInvariant()));
        var move = await ErrorsAsync(await EditAsync(w, hannah.Client, pump7, b =>
        {
            b["classId"] = w.VehicleClass;
            b["reason"] = "Pump 7 is mounted on a service truck";
        }), "class change into Vehicle without the required fields");
        foreach (var field in new[] { "serialNumber", "manufacturer", "year" }) Assert.True(move.ContainsKey(field), $"the class change names {field}: {string.Join(", ", move.Keys)}");
        Assert.Equal(pump.ToString(), await AssetColumnAsync(fx, w.Org, pump7, "asset_class_id"));

        var key = "LOC-" + Hex(6).ToUpperInvariant();
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.location_node SET external_key = @k WHERE id = @l", ("k", key), ("l", yard));
        var pumpName = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT name FROM app.asset_class WHERE id = @c", ("c", pump)));
        var p = Hex(4).ToUpperInvariant();
        var csv = R5Imports.AssetHeader + "\n"
            + $"VEH-{p}-1,Trailer TR-9,Vehicle,{key},TR-9-{p},1GRAA0621KTEST09,Great Dane,Champion,,,,,,,,,no\n"
            + $"PMP-{p}-2,Pump 8,{pumpName},{key},P-8-{p},SN-P8-{p},Northfield Pumps,NF-200,,,,,,,,,no\n";
        var batch = R5Imports.Id(await R5Imports.StageAsync(w.Dana, "assets", csv));
        await R5Imports.CommitAsync(w.Dana, batch, skip: true);
        var rows = await R5Imports.RowsAsync(w.Dana, batch);
        var vehicleRow = rows.Single(r => r.ToJsonString().Contains($"VEH-{p}-1", StringComparison.Ordinal));
        Assert.Contains("year", vehicleRow.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0L, await AssetsTaggedAsync(fx, w.Org, $"TR-9-{p}"));
        Assert.Equal(1L, await AssetsTaggedAsync(fx, w.Org, $"P-8-{p}"));
    }

    [Fact] // FLT-12-AC5: Luis (assets.edit, no fleet.edit) editing the serial number of T-101 gets 403; Hannah (Depot North only) editing T-301 at Depot South and Bravo's administrator reading and editing T-101 get the same unknown-asset 404; no row changes
    public async Task FLT12_AC5_GivenMissingVerbOutOfSiteOrOtherOrg_WhenEditingSerial_Then403Or404()
    {
        var w = await WorldAsync(fx, "12a5", At(2, 2, 9), alsoSouth: true);
        var hannah = await HannahAsync(fx, w);
        var luis = await LuisAsync(fx, w);
        var t101 = await VehicleAsync(fx, w, "T-101");
        var t301 = await VehicleAsync(fx, w, "T-301", site: w.South);
        var bravo = await BravoAsync(fx, "12a5");

        var refused = await EditAsync(w, luis.Client, t101, b => b["serialNumber"] = "1FUJGLDR5KLTEST99");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        var unknownPut = await NotFoundAsync(await PutAsync(hannah.Client, Guid.CreateVersion7(), await UpdateBodyAsync(w.Dana, t301)), "unknown asset PUT");
        Assert.Equal(unknownPut, await NotFoundAsync(await EditAsync(w, hannah.Client, t301, b => b["serialNumber"] = "1FUJGLDR5KLTEST98"), "Hannah edits T-301 at Depot South"));
        Assert.Equal(unknownPut, await NotFoundAsync(await EditAsync(w, bravo.AdminA, t101, b => b["serialNumber"] = "1FUJGLDR5KLTEST97"), "Bravo edits T-101"));
        Assert.Equal(await UnknownAssetGetAsync(bravo.AdminA), await NotFoundAsync(await bravo.AdminA.GetAsync($"{F13.Assets}/{t101}"), "Bravo reads T-101"));
        Assert.Equal("1FUJGLDR5KLTEST01", await AssetColumnAsync(fx, w.Org, t101, "serial_number"));
        Assert.Equal("1FUJGLDR5KLTEST01-T-301", await AssetColumnAsync(fx, w.Org, t301, "serial_number"));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, IdentificationChanged, t101)); // the create only
    }

    [Fact] // FLT-12-AC5 NC1/NC2: Hannah reads T-101 at Depot North (200) and edits its serial number (200)
    public async Task NC2_FLT12_AC5_GivenHannahAtDepotNorth_WhenReadingAndEditing_ThenServed()
    {
        var w = await WorldAsync(fx, "12a5n", At(2, 2, 9));
        var hannah = await HannahAsync(fx, w);
        var t101 = await VehicleAsync(fx, w, "T-101");
        await R9Calc.OkAsync(await hannah.Client.GetAsync($"{F13.Assets}/{t101}"), "NC1: Hannah reads T-101");
        await R9Calc.OkAsync(await EditAsync(w, hannah.Client, t101, b => b["serialNumber"] = "1FUJGLDR5KLTEST02"), "NC2: Hannah edits the serial number");
        Assert.Equal("1FUJGLDR5KLTEST02", await AssetColumnAsync(fx, w.Org, t101, "serial_number"));
    }

    [Fact] // FLT-12-AC6: two edits of T-101 with the same rowVersion: one wins, the other gets the existing 409; with assets.vehicle.identification_changed refused at the database a valid edit rolls back the asset, the attribute and the audit together
    public async Task FLT12_AC6_GivenSameRowVersionAndFailingWriter_WhenEdited_ThenOne409AndRollback()
    {
        var w = await WorldAsync(fx, "12a6", At(2, 2, 9));
        var hannah = await HannahAsync(fx, w);
        var t101 = await VehicleAsync(fx, w, "T-101");
        var a = await UpdateBodyAsync(w.Dana, t101, b => b["serialNumber"] = "1FUJGLDR5KLTEST03");
        var b2 = await UpdateBodyAsync(w.Dana, t101, b => b["model"] = "Cascadia 126");
        var both = await Task.WhenAll(PutAsync(hannah.Client, t101, a), PutAsync(w.Dana, t101, b2));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        // QA fix after green run 1: the existing concurrency answer of PUT /assets/{id} is 412 (ConcurrencyException), not 409
        Assert.Equal(HttpStatusCode.PreconditionFailed, both.Single(r => !r.IsSuccessStatusCode).StatusCode);

        var serial = await AssetColumnAsync(fx, w.Org, t101, "serial_number");
        var attrs = await AttrCountAsync(fx, w.Org, t101);
        var audits = await AuditNamingAsync(fx, w.Org, IdentificationChanged, t101);
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, IdentificationChanged, async () =>
            await EditAsync(w, hannah.Client, t101, b =>
            {
                b["serialNumber"] = "1FUJGLDR5KLTEST04";
                b["attributes"] = new[] { Attr(Year, "2020") };
            }));
        Assert.False(res.IsSuccessStatusCode, $"the edit fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(serial, await AssetColumnAsync(fx, w.Org, t101, "serial_number"));
        Assert.Equal(attrs, await AttrCountAsync(fx, w.Org, t101));
        Assert.Equal(audits, await AuditNamingAsync(fx, w.Org, IdentificationChanged, t101));
    }
}
