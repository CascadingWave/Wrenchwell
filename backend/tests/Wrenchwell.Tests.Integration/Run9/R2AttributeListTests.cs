using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R2Pack;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R2 close-out (QA, red first): the Attributes tab lists every attribute an asset can carry, not only the ones that already have a
/// value. GET /assets/{id}/attributes answers one row per attribute definition of the asset subject kind whose pack is on (code, label,
/// valueType, scale, protected), with value and effectiveFrom null while nothing is recorded, and recordedByName on a row with a value; the
/// definitions of a pack switched off are absent. Mutable-clock host (R9Clk K1, R2Pack P2); synthetic data. QA readings (stated):
/// L1. "No value recorded yet" is a row with value null and effectiveFrom null (not a missing row), so the screen can offer "Changed on" for it.
/// L2. "A pack switched off" is test_pack switched off for the organization (the existing POST /packs/{packId}/switch, state off) after it was
///     on: the definitions it materialized stay in the table (reference data, never deleted) but are not listed.
/// </summary>
public sealed class R2AttributeListTests(TestDatabase fx)
{
    private static JsonObject Row(JsonObject[] rows, string code)
    {
        var row = rows.SingleOrDefault(r => (string?)r["code"] == code);
        Assert.True(row is not null, $"GET /assets/{{id}}/attributes lists {code}: got [{string.Join(", ", rows.Select(r => (string?)r["code"]))}]");
        return row!;
    }

    [Fact] // PEN-17 (Attributes tab list): with test_pack on and full_charge "25.00" recorded, the list carries full_charge (label, decimal, scale 2, not protected, value, effectiveFrom, recordedByName) and refrigerant_type (choice, protected) with value null and effectiveFrom null
    public async Task PEN17_List_GivenPackOnAndOneValue_WhenListed_ThenEveryDefinitionWithNullValueWhereUnset()
    {
        var x = await OrgAsync(fx, "p17-list");
        var asset = await AssetAsync(fx, x, x.South, "Rooftop unit 3", "RTU-3");
        R9Clk.Now = R9Clk.Utc(2027, 1, 5);
        await R9Calc.OkAsync(await PostAttributeAsync(x.AdminA, asset, FullCharge, "25.00", "2027-01-01", "changed"), "full_charge changed");

        var rows = await R9Calc.ListAsync(x.AdminA, $"{V1}/assets/{asset}/attributes?asOf=2027-01-05");

        var charge = Row(rows, FullCharge);
        Assert.Equal("Full charge (lb)", (string?)charge["label"]);
        Assert.Equal("decimal", (string?)charge["valueType"]);
        Assert.Equal(2, (int?)charge["scale"]);
        Assert.False((bool?)charge["protected"] ?? true, "full_charge is not protected");
        Assert.Equal("25.00", R9Calc.S(charge, "value"));
        Assert.Equal("2027-01-01", R9Calc.S(charge, "effectiveFrom"));
        var who = R9Calc.S(charge, "recordedByName");
        Assert.False(string.IsNullOrWhiteSpace(who), "a row with a value carries recordedByName");
        Assert.False(Guid.TryParse(who, out _), $"recordedByName is a name, not an id: {who}");

        var type = Row(rows, RefrigerantType);
        Assert.Equal("Refrigerant type", (string?)type["label"]);
        Assert.Equal("choice", (string?)type["valueType"]);
        Assert.True((bool?)type["protected"] ?? false, "refrigerant_type is protected");
        Assert.Null(R9Calc.S(type, "value"));
        Assert.Null(R9Calc.S(type, "effectiveFrom"));
    }

    [Fact] // PEN-17 (Attributes tab list, nothing recorded): a new asset lists both test_pack definitions with value null and effectiveFrom null
    public async Task PEN17_List_GivenNoValueRecorded_WhenListed_ThenDefinitionsListedWithNullValue()
    {
        var x = await OrgAsync(fx, "p17-list-empty");
        var asset = await AssetAsync(fx, x, x.South, "Rooftop unit 4", "RTU-4");
        R9Clk.Now = R9Clk.Utc(2027, 1, 5);

        var rows = await R9Calc.ListAsync(x.AdminA, $"{V1}/assets/{asset}/attributes");

        foreach (var code in new[] { FullCharge, RefrigerantType })
        {
            var row = Row(rows, code);
            Assert.Null(R9Calc.S(row, "value"));
            Assert.Null(R9Calc.S(row, "effectiveFrom"));
        }
    }

    [Fact] // PEN-17 (Attributes tab list, pack off; L2): test_pack switched off for the organization after it was on: neither definition is listed (the rows stay in app.attribute_definition)
    public async Task PEN17_List_GivenPackSwitchedOff_WhenListed_ThenItsDefinitionsAbsent()
    {
        var x = await OrgAsync(fx, "p17-list-off");
        var asset = await AssetAsync(fx, x, x.South, "Rooftop unit 5", "RTU-5");
        R9Clk.Now = R9Clk.Utc(2027, 1, 5);
        Assert.Contains(await R9Calc.ListAsync(x.AdminA, $"{V1}/assets/{asset}/attributes"), r => (string?)r["code"] == FullCharge);

        R9Clk.Now = R9Clk.Utc(2027, 2, 1, 16);
        await SwitchAsync(x.AdminA, "off", reason: "Test pack programme ends (QA)");
        R9Clk.Now = R9Clk.Utc(2027, 2, 2, 16);

        var rows = await R9Calc.ListAsync(x.AdminA, $"{V1}/assets/{asset}/attributes");
        Assert.DoesNotContain(rows, r => (string?)r["code"] == FullCharge);
        Assert.DoesNotContain(rows, r => (string?)r["code"] == RefrigerantType);
        Assert.Equal(2L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.attribute_definition WHERE pack_code = 'test_pack'"));
    }
}
