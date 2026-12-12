using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R4P;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R4, PEN-40 location custom fields and location pack flags, storerooms included (AC1 to AC6; AC7 "existing behaviour unchanged" is
/// the existing asset and work-order custom-field and seal suites, run unamended at Gate 4). D18 / K530: one app.location_pack_flag table
/// for locations and storerooms (exactly one target), pack_flag_definition.applies_to (asset|location|any), custom fields widened to
/// stock_location (storeroom kind only). Routes and fixture flags: R4P S6. The entries' 2026-12-04 runs on 2027-02-04.
/// </summary>
public sealed class R4LocationFieldsTests(TestDatabase fx)
{
    private sealed record Setup(R9Calc.Ctx X, Guid Raceland, Guid Pharmacy, Guid Boiler, Guid RacelandRoom, R2Pack.Person Editor);

    private async Task<Setup> SetupAsync(string key)
    {
        await EnsureFlagsAsync(fx);
        var x = await OrgAsync(fx, key);
        var raceland = await SiteAsync(fx, x, "Raceland", "RC");
        await R2Pack.SwitchAsync(x.AdminA, "off", raceland, "Raceland does not run the safety programme (QA)");
        Now = Feb(4, 9);
        var pharmacy = await fx.LocationAsync(x.Org, x.South, "Pharmacy store " + Hex(4));
        var boiler = await fx.LocationAsync(x.Org, x.South, "Boiler room B " + Hex(4));
        var rcRoom = await fx.LocationAsync(x.Org, raceland, "Boiler room R " + Hex(4));
        var editor = await PersonAsync(fx, x, "Eve", [x.South], "locations.view", "locations.edit");
        return new Setup(x, raceland, pharmacy, boiler, rcRoom, editor);
    }

    // ============================================================================ AC1

    [Fact] // PEN-40-AC1: "Controlled environment" (yes/no, locations) saved true on Pharmacy store: stored with record_type location_node, returned in fields (and in the location view), locations.location.fields_updated once; a required field left empty answers 422 naming it
    public async Task PEN40_AC1_GivenLocationField_WhenSaved_ThenStoredReturnedAudited()
    {
        var s = await SetupAsync("p40-ac1");
        var controlled = await CustomFieldAsync(s.X.AdminA, "location_node", "Controlled environment " + Hex(4), "boolean");
        await R9Calc.OkAsync(await PutFieldsAsync(s.Editor.Client, LocationsApi, s.Pharmacy, (controlled, "true")), "save the field");
        Assert.Equal("true", FieldValue(await R9Calc.OkAsync(await s.Editor.Client.GetAsync($"{LocationsApi}/{s.Pharmacy}/fields"), "GET fields"), controlled));
        Assert.Equal("true", FieldValue(await R9Calc.OkAsync(await s.Editor.Client.GetAsync($"{LocationsApi}/{s.Pharmacy}"), "GET location"), controlled));
        Assert.Equal(1L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.custom_field_value WHERE record_type = 'location_node' AND record_id = @l", ("l", s.Pharmacy)));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, LocFieldsUpdated, s.Pharmacy));

        var label = "Room number " + Hex(4);
        var required = await CustomFieldAsync(s.X.AdminA, "location_node", label, "text", required: true);
        await R9Calc.RefusedAsync(await PutFieldsAsync(s.Editor.Client, LocationsApi, s.Pharmacy, (controlled, "false"), (required, "")), 422, null, label, "required field empty");
        Assert.Equal("true", FieldValue(await R9Calc.OkAsync(await s.Editor.Client.GetAsync($"{LocationsApi}/{s.Pharmacy}/fields"), "GET fields"), controlled)); // nothing changed
    }

    [Fact] // PEN-40-AC1 (same transaction and validation): with locations.location.fields_updated refused by the database the value is not stored; a value of the wrong kind and an asset-only field answer 422
    public async Task PEN40_AC1_GivenAuditRefusedOrWrongField_WhenSaved_ThenNothingStored()
    {
        var s = await SetupAsync("p40-ac1n");
        var controlled = await CustomFieldAsync(s.X.AdminA, "location_node", "Controlled environment " + Hex(4), "boolean");
        var res = await R9Calc.WithAuditRefusedAsync(fx, s.X.Org, LocFieldsUpdated, () => PutFieldsAsync(s.Editor.Client, LocationsApi, s.Pharmacy, (controlled, "true")));
        Assert.False(res.IsSuccessStatusCode, $"fields with the audit refused: {(int)res.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.custom_field_value WHERE record_id = @l", ("l", s.Pharmacy)));
        Assert.Equal(422, (int)(await PutFieldsAsync(s.Editor.Client, LocationsApi, s.Pharmacy, (controlled, "maybe"))).StatusCode);
        var assetField = await CustomFieldAsync(s.X.AdminA, "asset", "Impeller size " + Hex(4), "number");
        Assert.Equal(422, (int)(await PutFieldsAsync(s.Editor.Client, LocationsApi, s.Pharmacy, (assetField, "300"))).StatusCode);
        var viewer = await PersonAsync(fx, s.X, "Val", [s.X.South], "locations.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await PutFieldsAsync(viewer.Client, LocationsApi, s.Pharmacy, (controlled, "true"))).StatusCode);
        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.custom_field_value WHERE record_id = @l", ("l", s.Pharmacy)));
    }

    // ============================================================================ AC2

    [Fact] // PEN-40-AC2: emergency_power on Boiler room B is live with locations.packflag.set; life_safety (assets only) answers 422 flag_not_for_location; emergency_power at a Raceland location (pack off) answers 422 "This flag's pack is not switched on for this site."
    public async Task PEN40_AC2_GivenLocationFlags_WhenSetWrongTargetOrPackOff_ThenLiveOr422()
    {
        var s = await SetupAsync("p40-ac2");
        await R9Calc.OkAsync(await FlagAsync(s.Editor.Client, LocationsApi, s.Boiler, EmergencyPower), "emergency_power");
        Assert.Equal(1L, await LiveLocationFlagsAsync(fx, s.X.Org, "location_node_id", s.Boiler, EmergencyPower));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, LocFlagSet, s.Boiler));
        var view = await R9Calc.OkAsync(await s.Editor.Client.GetAsync($"{LocationsApi}/{s.Boiler}"), "GET location");
        Assert.Contains(EmergencyPower, view["packFlags"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);

        await R9Calc.RefusedAsync(await FlagAsync(s.Editor.Client, LocationsApi, s.Boiler, LifeSafety), 422, FlagNotForLocation, null, "an asset flag on a location");
        var rcEditor = await PersonAsync(fx, s.X, "Rex", [s.Raceland], "locations.view", "locations.edit");
        await R9Calc.RefusedAsync(await FlagAsync(rcEditor.Client, LocationsApi, s.RacelandRoom, EmergencyPower), 422, null, PackOffText, "pack off at Raceland");
        Assert.Equal(0L, await LiveLocationFlagsAsync(fx, s.X.Org, "location_node_id", s.RacelandRoom, EmergencyPower));
        Assert.Equal(0L, await LiveLocationFlagsAsync(fx, s.X.Org, "location_node_id", s.Boiler, LifeSafety));
    }

    [Fact] // PEN-40 spec 3.6: the clear stamps cleared_at and writes locations.packflag.cleared; a second clear is 409; a new set after the clear creates a new live row
    public async Task PEN40_GivenLiveLocationFlag_WhenClearedAndSetAgain_ThenNewRow()
    {
        var s = await SetupAsync("p40-clear");
        await R9Calc.OkAsync(await FlagAsync(s.Editor.Client, LocationsApi, s.Boiler, EmergencyPower), "set");
        await R9Calc.OkAsync(await FlagClearAsync(s.Editor.Client, LocationsApi, s.Boiler, EmergencyPower), "clear");
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, LocFlagCleared, s.Boiler));
        Assert.Equal(409, (int)(await FlagClearAsync(s.Editor.Client, LocationsApi, s.Boiler, EmergencyPower)).StatusCode);
        await R9Calc.OkAsync(await FlagAsync(s.Editor.Client, LocationsApi, s.Boiler, EmergencyPower), "set again");
        Assert.Equal(2L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.location_pack_flag WHERE location_node_id = @l", ("l", s.Boiler)));
        Assert.Equal(1L, await LiveLocationFlagsAsync(fx, s.X.Org, "location_node_id", s.Boiler, EmergencyPower));
    }

    // ============================================================================ AC3

    [Fact] // PEN-40-AC3: storeroom "Chemical store": a person with inventory.edit sets toxic_materials (stock_location_id set, location_node_id null) and saves "Hazard class" = "6.1" (record_type stock_location); each audit event once
    public async Task PEN40_AC3_GivenStoreroom_WhenFlagAndFieldSaved_ThenStockLocationTargets()
    {
        var s = await SetupAsync("p40-ac3");
        var room = await StoreroomAsync(s.X.AdminA, s.X.South, "Chemical store");
        var hazard = await CustomFieldAsync(s.X.AdminA, "stock_location", "Hazard class " + Hex(4), "text");
        var keeper = await PersonAsync(fx, s.X, "Gwen", [s.X.South], "inventory.view", "inventory.edit");
        await R9Calc.OkAsync(await FlagAsync(keeper.Client, StockLocationsApi, room, ToxicMaterials), "toxic_materials");
        await R9Calc.OkAsync(await PutFieldsAsync(keeper.Client, StockLocationsApi, room, (hazard, "6.1")), "hazard class");

        Assert.Equal("set|null", await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<string>(c, """
            SELECT (CASE WHEN stock_location_id IS NULL THEN 'null' ELSE 'set' END) || '|' || (CASE WHEN location_node_id IS NULL THEN 'null' ELSE 'set' END)
            FROM app.location_pack_flag WHERE stock_location_id = @r
            """, ("r", room))));
        Assert.Equal(1L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.custom_field_value WHERE record_type = 'stock_location' AND record_id = @r", ("r", room)));
        Assert.Equal("6.1", FieldValue(await R9Calc.OkAsync(await keeper.Client.GetAsync($"{StockLocationsApi}/{room}/fields"), "GET storeroom fields"), hazard));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, LocFlagSet, room));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, LocFieldsUpdated, room));
    }

    [Fact] // K530: a bin (stock location of kind bin) takes no flag (4xx, nothing stored); a person with locations.edit but no inventory.edit cannot flag the storeroom (403)
    public async Task K530_GivenBinOrWrongPermission_WhenFlagged_ThenRefused()
    {
        var s = await SetupAsync("p40-bin");
        var room = await StoreroomAsync(s.X.AdminA, s.X.South, "Chemical store");
        var bin = await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.stock_location WHERE kind = 'bin' AND parent_id = @p LIMIT 1", ("p", room)));
        Assert.NotEqual(Guid.Empty, bin); // set-up control: the storeroom's MAIN bin
        var res = await FlagAsync(s.X.AdminA, StockLocationsApi, bin, ToxicMaterials);
        Assert.True((int)res.StatusCode is 404 or 422, $"a bin: {(int)res.StatusCode} {await TextAsync(res)}");
        Assert.Equal(HttpStatusCode.Forbidden, (await FlagAsync(s.Editor.Client, StockLocationsApi, room, ToxicMaterials)).StatusCode);
        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.location_pack_flag WHERE stock_location_id IN (@r, @b)", ("r", room), ("b", bin)));
    }

    // ============================================================================ AC4

    [Fact] // PEN-40-AC4: a service account key with locations.edit and an import job actor set a location flag: both 403 protected_attribute_person_only; locations.packflag.refused written; no row
    public async Task PEN40_AC4_GivenServiceKeyAndImportJob_WhenSettingLocationFlag_ThenPersonOnly()
    {
        var s = await SetupAsync("p40-ac4");
        var key = await MachineKeyAsync(s.X, "locations.view", "locations.edit");
        Assert.True(key is not null, "locations.edit is a machine scope");
        using var http = Machine(fx, key!);
        await R9Calc.RefusedAsync(await System.Net.Http.Json.HttpClientJsonExtensions.PostAsJsonAsync(http, $"{LocationsApi}/{s.Boiler}/flags", new { code = EmergencyPower, note = "feed" }),
            403, PersonOnly, PersonOnlyText, "service account key");
        var job = await AsActorAsync(s.X.Org, ActorKind.SystemJob, "import_batch", "LocationFields", "SetPackFlagAsync", s.Boiler, new { code = EmergencyPower, note = "import" });
        Assert.True(IsPersonOnly(job), $"import job: {job?.GetType().Name} {job?.Message}");
        Assert.True(await AuditAsync(fx, s.X.Org, LocFlagRefused) >= 2, "both refusals audited");
        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.location_pack_flag WHERE location_node_id = @l", ("l", s.Boiler)));
    }

    // ============================================================================ AC5

    [Fact] // PEN-40-AC5: B's editor and an A editor scoped to Raceland read and write the Houma location's fields and flags: the unknown-id 404 each time and nothing changes; NC: the Houma editor succeeds
    public async Task PEN40_AC5_GivenOtherOrganizationOrSite_WhenUsingHoumaLocation_Then404()
    {
        var s = await SetupAsync("p40-ac5");
        var b = await SetupAsync("p40-ac5b");
        var controlled = await CustomFieldAsync(s.X.AdminA, "location_node", "Controlled environment " + Hex(4), "boolean");
        var rcEditor = await PersonAsync(fx, s.X, "Rex", [s.Raceland], "locations.view", "locations.edit");
        foreach (var (who, c) in new[] { ("organization B", b.Editor.Client), ("Raceland editor", rcEditor.Client) })
        {
            var unknown = Guid.CreateVersion7();
            Assert.Equal(await Inv.NotFoundBodyAsync(await c.GetAsync($"{LocationsApi}/{unknown}/fields"), "unknown read"),
                await Inv.NotFoundBodyAsync(await c.GetAsync($"{LocationsApi}/{s.Pharmacy}/fields"), $"{who} reads"));
            Assert.Equal(await Inv.NotFoundBodyAsync(await PutFieldsAsync(c, LocationsApi, unknown, (controlled, "true")), "unknown write"),
                await Inv.NotFoundBodyAsync(await PutFieldsAsync(c, LocationsApi, s.Pharmacy, (controlled, "true")), $"{who} writes"));
            Assert.Equal(await Inv.NotFoundBodyAsync(await FlagAsync(c, LocationsApi, unknown, EmergencyPower), "unknown flag"),
                await Inv.NotFoundBodyAsync(await FlagAsync(c, LocationsApi, s.Pharmacy, EmergencyPower), $"{who} flags"));
        }

        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.custom_field_value WHERE record_id = @l", ("l", s.Pharmacy)));
        Assert.Equal(0L, await fx.CountAsync(s.X.Org, "SELECT count(*) FROM app.location_pack_flag WHERE location_node_id = @l", ("l", s.Pharmacy)));
        await R9Calc.OkAsync(await PutFieldsAsync(s.Editor.Client, LocationsApi, s.Pharmacy, (controlled, "true")), "NC: the Houma editor");
        await R9Calc.OkAsync(await FlagAsync(s.Editor.Client, LocationsApi, s.Pharmacy, EmergencyPower), "NC: the Houma editor flags");
    }

    // ============================================================================ AC6

    [Fact] // PEN-40-AC6: two editors set emergency_power on Boiler room B at the same moment: exactly one live row, one 200 and one 409, one locations.packflag.set
    public async Task PEN40_AC6_GivenConcurrentSets_WhenBothRun_ThenOneRowOne409()
    {
        var s = await SetupAsync("p40-ac6");
        var second = await PersonAsync(fx, s.X, "Ed", [s.X.South], "locations.view", "locations.edit");
        var results = await Task.WhenAll(FlagAsync(s.Editor.Client, LocationsApi, s.Boiler, EmergencyPower), FlagAsync(second.Client, LocationsApi, s.Boiler, EmergencyPower));
        Assert.Single(results, r => r.IsSuccessStatusCode);
        Assert.Single(results, r => (int)r.StatusCode == 409);
        Assert.Equal(1L, await LiveLocationFlagsAsync(fx, s.X.Org, "location_node_id", s.Boiler, EmergencyPower));
        Assert.Equal(1L, await AuditAsync(fx, s.X.Org, LocFlagSet, s.Boiler));
    }
}
