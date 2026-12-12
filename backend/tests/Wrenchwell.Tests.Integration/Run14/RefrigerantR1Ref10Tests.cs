using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R1, REF-10 (red first): no appliance, no addition. A post with newAppliance creates a minimal appliance (quick create of the class,
/// no protected value, no required field) and the transaction in one unit; recording is never blocked by missing data; a technician cannot set
/// protected values inline; the duplicate warning stops the post; foreign parent and location; replay x5; concurrent inline creates; the
/// failing audit writer leaves neither the asset nor the transaction.
/// </summary>
public sealed class RefrigerantR1Ref10Tests(TestDatabase fx)
{
    private async Task<(W W, Guid Wc2, Guid Cooler, R2Pack.Person Tomas)> CoolerAsync(string key)
    {
        var w = await WorldAsync(fx, key, At(3, 1, 16));
        var (wc2, cooler) = await EquipmentAsync(fx, w, "WC-2");
        return (w, wc2, cooler, await TomasAsync(fx, w));
    }

    private static Dictionary<string, object?> Inline(Guid cooler, Guid? parent, string name, string pounds = "4", string? ounces = "8", object[]? attributes = null, Guid? performer = null) =>
        TxBody(null, TypeChoice("404A"), pounds: pounds, ounces: ounces, occurredAt: At(3, 1, 15), performer: performer, newAppliance: NewAppliance(name, cooler, parent, attributes));

    private Task<List<string>> ApplianceIdsAsync(W w, string name) =>
        fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT a.id::text FROM app.asset a JOIN app.asset_class k ON k.org_id = a.org_id AND k.id = a.asset_class_id WHERE a.name = @n AND k.pack_item_code = @c",
            ("n", name), ("c", ClassCode)));

    [Fact] // REF-10-AC1: Tomas posts newAppliance "WC-2 circuit 1" under WC-2 with 4 lb 8 oz: one appliance under WC-2 with needsCompletion, one 4.5 lb transaction, applianceCreated true, inline_created, asset.created and posted written, the charge unknown with full_charge_unknown
    public async Task REF10_AC1_GivenNoAppliance_WhenPostedWithNewAppliance_ThenMinimalApplianceAndTransaction()
    {
        var (w, wc2, cooler, tomas) = await CoolerAsync("10a1");
        var answer = await PostedAsync(tomas.Client, Inline(cooler, wc2, "WC-2 circuit 1", performer: tomas.Id), "the inline post");
        Assert.Equal("true", R9Calc.S(answer, "applianceCreated"));
        Assert.Contains(FullChargeUnknown, Warnings(answer));
        var id = Guid.Parse(Assert.Single(await ApplianceIdsAsync(w, "WC-2 circuit 1")));
        Assert.Equal(wc2.ToString(), await F13.AssetColumnAsync(fx, w.Org, id, "parent_asset_id"));
        Assert.Equal("true", await F13.AssetColumnAsync(fx, w.Org, id, "needs_completion"));
        var rows = await TxRowsAsync(fx, w.Org, id);
        Assert.Equal("4.5000", decimal.Parse(Assert.Single(rows).Split('|')[0], System.Globalization.CultureInfo.InvariantCulture).ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, InlineCreated, id));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, AssetCreated, id));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, Posted, TxId(answer)));
    }

    [Fact] // REF-10-AC2: Dana reads ?incomplete=true: the inline appliance lists full charge, charge method, category, install date and rule set, needsCompletion true, a missing_field item exists and the tile counts it; completed, the row leaves the list
    public async Task REF10_AC2_GivenInlineAppliance_WhenListAndTileRead_ThenFlaggedUntilCompleted()
    {
        var (w, wc2, cooler, tomas) = await CoolerAsync("10a2");
        await PostedAsync(tomas.Client, Inline(cooler, wc2, "WC-2 circuit 1"), "the inline post");
        var id = Guid.Parse(Assert.Single(await ApplianceIdsAsync(w, "WC-2 circuit 1")));
        var row = RowOf(await AppliancesAsync(w.Dana, "?incomplete=true"), id);
        foreach (var m in new[] { "full_charge", "charge_method", "category", "install_date", "rule_set" }) Assert.Contains(m, Missing(row));
        Assert.Equal("true", R9Calc.S(row, "needsCompletion")?.ToLowerInvariant());
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.data_quality_item WHERE kind = 'missing_field' AND subject_id = @a", ("a", id)));
        var coord = await TemplatePersonAsync(fx, w, "Dana", "refrigerant_coordinator", "refrigerant.view", "assets.view", "reports.view"); // QA fix after run 1: the pack page reaches home through a role template
        var tile = R6Dash.Must(await R6Dash.HomeAsync(coord.Client, "Dana"), IncompleteTile);
        Assert.True(R6Dash.Value(tile) >= 1m, "the tile counts the inline appliance: " + tile.ToJsonString());

        await R9Calc.OkAsync(await BatchAsync(w.Dana, id, BatchBody(Dy(1, 1), "changed", "Completed from the site survey",
            (FullCharge, "40"), (ChargeMethod, "nameplate"), (Category, "commercial_refrigeration"), (RuleSet, "rule_84_106"))), "the values");
        await R9Calc.OkAsync(await F13.EditAsync(new F13.W(w.X, w.PackId, w.ApplianceClass), w.Dana, id, b =>
        {
            b["installDate"] = "2024-05-01";
            b["markComplete"] = true;
        }), "install date and mark complete");
        Assert.Null(RowOf(await AppliancesAsync(w.Dana, "?incomplete=true"), id));
    }

    [Fact] // REF-10-AC3: newAppliance carrying ref_full_charge 30 is 403 naming refrigerant.administer with no asset and no transaction; without it 201; an appliance post with an unknown charge, no category and no rule set is never refused for those gaps
    public async Task REF10_AC3_GivenProtectedValueInline_WhenTechnicianPosts_Then403ThenWithout201()
    {
        var (w, wc2, cooler, tomas) = await CoolerAsync("10a3");
        var bad = Inline(cooler, wc2, "WC-2 circuit 1", attributes: [Attr(FullCharge, "30")]);
        await R9Calc.RefusedAsync(await PostAsync(tomas.Client, bad), 403, null, "refrigerant.administer", "an inline protected value");
        Assert.Empty(await ApplianceIdsAsync(w, "WC-2 circuit 1"));
        Assert.Equal(0L, await TxCountAsync(fx, w.Org));
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(tomas.Client, Inline(cooler, wc2, "WC-2 circuit 1"))).StatusCode);
        var id = Guid.Parse(Assert.Single(await ApplianceIdsAsync(w, "WC-2 circuit 1")));
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(tomas.Client, TxBody(id, TypeChoice("404A"), pounds: "1", occurredAt: At(3, 1, 15)))).StatusCode);
    }

    [Fact] // REF-10-AC4: a second newAppliance "WC-2 circuit 1" is stopped with the possible-duplicate warning naming the existing appliance and writes nothing; "WC-2 circuit 2" with 0 lb is 422 quantity_invalid and creates NO asset; with a valid quantity both are created
    public async Task REF10_AC4_GivenDuplicateAndZero_WhenInlinePosted_ThenWarningAndAllOrNothing()
    {
        var (w, wc2, cooler, tomas) = await CoolerAsync("10a4");
        await PostedAsync(tomas.Client, Inline(cooler, wc2, "WC-2 circuit 1"), "the first inline post");
        var existing = Assert.Single(await ApplianceIdsAsync(w, "WC-2 circuit 1"));
        var dup = await PostAsync(tomas.Client, Inline(cooler, wc2, "WC-2 circuit 1"));
        Assert.False(dup.IsSuccessStatusCode, $"the duplicate is stopped: {(int)dup.StatusCode}");
        var text = await TextAsync(dup);
        Assert.True(text.Contains(existing, StringComparison.OrdinalIgnoreCase) || text.Contains("WC-2 circuit 1", StringComparison.Ordinal), "the warning names the existing appliance: " + text);
        Assert.Single(await ApplianceIdsAsync(w, "WC-2 circuit 1"));
        Assert.Equal(1L, await TxCountAsync(fx, w.Org));

        await R9Calc.RefusedAsync(await PostAsync(tomas.Client, Inline(cooler, wc2, "WC-2 circuit 2", pounds: "0", ounces: null)), 422, QuantityInvalid, null, "0 lb inline");
        Assert.Empty(await ApplianceIdsAsync(w, "WC-2 circuit 2"));
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(tomas.Client, Inline(cooler, wc2, "WC-2 circuit 2"))).StatusCode);
        Assert.Single(await ApplianceIdsAsync(w, "WC-2 circuit 2"));
        Assert.Equal(2L, await TxCountAsync(fx, w.Org));
    }

    [Fact] // REF-10-AC5: a Bravo parent answers "Choose a parent asset." with no write; a Plant 2 location answers "Choose a location in your sites."; Omar is 403
    public async Task REF10_AC5_GivenForeignParentLocationAndOperator_WhenInlinePosted_ThenRefused()
    {
        var (w, _, cooler, tomas) = await CoolerAsync("10a5");
        var b = await BravoWorldAsync(fx, "10a5");
        var (bravoEq, _) = await EquipmentAsync(fx, b, "WC-9");
        await R9Calc.RefusedAsync(await PostAsync(tomas.Client, Inline(cooler, bravoEq, "Foreign circuit")), 422, null, ChooseParent, "a Bravo parent");
        var plant2 = await RoomAsync(fx, w, w.Plant2);
        await R9Calc.RefusedAsync(await PostAsync(tomas.Client, Inline(plant2, null, "Plant 2 circuit")), 422, null, ChooseLocation, "a Plant 2 location");
        var omar = await OmarAsync(fx, w);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(omar.Client, Inline(cooler, null, "Omar circuit"))).StatusCode);
        Assert.Equal(0L, await TxCountAsync(fx, w.Org));
        Assert.Empty(await ApplianceIdsAsync(w, "Foreign circuit"));
        Assert.Empty(await ApplianceIdsAsync(w, "Plant 2 circuit"));
    }

    [Fact] // REF-10-AC5 NC1/NC2: Tomas at Plant 1 succeeds (201); a Bravo technician with a Bravo parent succeeds (201)
    public async Task NC1_REF10_AC5_GivenOwnSiteAndOwnParent_WhenInlinePosted_ThenCreated()
    {
        var (_, wc2, cooler, tomas) = await CoolerAsync("10a5n");
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(tomas.Client, Inline(cooler, wc2, "WC-2 circuit 1"))).StatusCode); // NC1
        var b = await BravoWorldAsync(fx, "10a5n");
        var (beq, bloc) = await EquipmentAsync(fx, b, "WC-9");
        var btech = await TomasAsync(fx, b, "Bert");
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(btech.Client, Inline(bloc, beq, "WC-9 circuit 1"))).StatusCode); // NC2
    }

    [Fact] // REF-10-AC6: one operation id five times: ONE asset, ONE transaction and the first body; two technicians inline-creating the same name at once: one proceeds, the other gets the duplicate warning (one asset); with inline_created refused neither the asset nor the transaction is written
    public async Task REF10_AC6_GivenReplayRaceAndFailingAudit_WhenInlinePosted_ThenOneAndRollback()
    {
        var (w, wc2, cooler, tomas) = await CoolerAsync("10a6");
        var op = Guid.NewGuid().ToString();
        var body = Inline(cooler, wc2, "WC-2 circuit 1");
        var first = await PostedAsync(tomas.Client, body, "the first inline post", op);
        for (var i = 0; i < 4; i++)
        {
            var again = await PostAsync(tomas.Client, body, op);
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            Assert.Equal(TxId(first), TxId(await R9Calc.OkAsync(again, "a replay")));
        }

        Assert.Single(await ApplianceIdsAsync(w, "WC-2 circuit 1"));
        Assert.Equal(1L, await TxCountAsync(fx, w.Org));

        var other = await TomasAsync(fx, w, "Tess");
        var both = await Task.WhenAll(PostAsync(tomas.Client, Inline(cooler, wc2, "WC-2 circuit 7")), PostAsync(other.Client, Inline(cooler, wc2, "WC-2 circuit 7")));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        Assert.Single(await ApplianceIdsAsync(w, "WC-2 circuit 7"));

        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, InlineCreated, () => PostAsync(tomas.Client, Inline(cooler, wc2, "WC-2 circuit 8")));
        Assert.False(res.IsSuccessStatusCode, $"the inline post fails with its audit row: {(int)res.StatusCode}");
        Assert.Empty(await ApplianceIdsAsync(w, "WC-2 circuit 8"));
        Assert.Equal(2L, await TxCountAsync(fx, w.Org));
    }
}
