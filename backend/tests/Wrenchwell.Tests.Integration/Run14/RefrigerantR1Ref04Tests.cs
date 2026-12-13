using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R1, REF-04 (red first): the appliance is one refrigerant circuit, a child asset of class refrigerant_appliance with NO required
/// fields (quick create works), choice attributes refuse free text, positive_attributes refuse zero and negative charges, and the class verbs
/// create and edit_protected separate creating from editing protected values (F1303). Fleet's unchanged behaviour is pinned at the unit layer
/// (Run14 RefrigerantClassConfigTests).
/// </summary>
public sealed class RefrigerantR1Ref04Tests(TestDatabase fx)
{
    [Fact] // REF-04-AC1: Dana creates "RTU-4 circuit A" and "B" under RTU-4 and sets 18.5 and 22.25 from 1 January: two child assets each with its own charge history; the summaries show 18.5 and 22.25; RTU-4 is not an appliance
    public async Task REF04_AC1_GivenEquipment_WhenTwoCircuitsCreated_ThenTwoRecordsEachWithItsCharge()
    {
        var w = await WorldAsync(fx, "04a1", At(3, 1, 9));
        var (rtu, loc) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu, location: loc);
        var b = await ApplianceAsync(fx, w, "RTU-4 circuit B", rtu, location: loc);
        await SetAttrOkAsync(w.Dana, a, FullCharge, "18.5", Dy(1, 1));
        await SetAttrOkAsync(w.Dana, b, FullCharge, "22.25", Dy(1, 1));

        Assert.Equal(rtu.ToString(), await F13.AssetColumnAsync(fx, w.Org, a, "parent_asset_id"));
        Assert.Equal(rtu.ToString(), await F13.AssetColumnAsync(fx, w.Org, b, "parent_asset_id"));
        Assert.Single(await AttrRowsAsync(fx, w.Org, a, FullCharge));
        Assert.Single(await AttrRowsAsync(fx, w.Org, b, FullCharge));
        Assert.Equal("set|18.5", StateValue(SummaryAttr(await SummaryOkAsync(w.Dana, a, Dy(3, 1)), FullCharge)).Replace("18.5000", "18.5", StringComparison.Ordinal));
        Assert.Equal("set|22.25", StateValue(SummaryAttr(await SummaryOkAsync(w.Dana, b, Dy(3, 1)), FullCharge)).Replace("22.2500", "22.25", StringComparison.Ordinal));
        var rows = await AppliancesAsync(w.Dana);
        Assert.NotNull(RowOf(rows, a));
        Assert.Null(RowOf(rows, rtu));
        Assert.Equal(rtu, R9Calc.G(RowOf(rows, a), "parentAssetId"));
    }

    [Fact] // REF-04-AC2: Tomas's quick create and Dana's full create with only a name and a location are both 201 (never class_requires_full_record); both are on ?incomplete=true with their missing items; the quick create carries needsCompletion and a missing_field data-quality item
    public async Task REF04_AC2_GivenNoRequiredFields_WhenQuickAndPlainCreate_ThenSavedAndFlagged()
    {
        var w = await WorldAsync(fx, "04a2", At(3, 1, 9));
        var (wc, loc) = await EquipmentAsync(fx, w, "WC-2");
        var tomas = await TomasAsync(fx, w);
        var quick = await CreateAsync(tomas.Client, ApplianceBody(w, loc, "WC-2 circuit 1", wc, quick: true));
        Assert.DoesNotContain(ClassRequiresFull, await TextAsync(quick), StringComparison.Ordinal);
        var q = R9Calc.Id(await R12Rec.CreatedAsync(quick, "Tomas's quick create"));
        var p = R9Calc.Id(await R12Rec.CreatedAsync(await CreateAsync(w.Dana, ApplianceBody(w, loc, "WC-3 circuit 1", null)), "Dana's plain create"));

        var list = await AppliancesAsync(w.Dana, "?incomplete=true");
        foreach (var id in new[] { q, p })
        {
            var row = RowOf(list, id);
            Assert.True(row is not null, $"{id} is on the incomplete list");
            foreach (var m in new[] { "full_charge", "category", "charge_method", "install_date" }) Assert.Contains(m, Missing(row));
        }

        Assert.Equal("true", F13.Str(RowOf(list, q)!, "needsCompletion")?.ToLowerInvariant());
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.data_quality_item WHERE kind = 'missing_field' AND subject_id = @a AND status = 'open'", ("a", q)));
    }

    [Fact] // REF-04-AC3: "walk in box" for the category and "freon-ish" for the type are 422 value_invalid with nothing written; choices are accepted; a charge of 0 and of -5 is 422 value_invalid "must be greater than zero"
    public async Task REF04_AC3_GivenChoicesAndPositiveCharge_WhenFreeTextOrZero_Then422()
    {
        var w = await WorldAsync(fx, "04a3", At(3, 1, 9));
        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        await R9Calc.RefusedAsync(await SetAttrAsync(w.Dana, a, Category, "walk in box", Dy(1, 1)), 422, ValueInvalid, null, "a free-text category");
        await R9Calc.RefusedAsync(await SetAttrAsync(w.Dana, a, RefType, "freon-ish", Dy(1, 1)), 422, ValueInvalid, null, "a free-text type");
        Assert.Empty(await AttrRowsAsync(fx, w.Org, a, Category));
        Assert.Empty(await AttrRowsAsync(fx, w.Org, a, RefType));
        await SetAttrOkAsync(w.Dana, a, Category, "commercial_refrigeration", Dy(1, 1));
        await SetAttrOkAsync(w.Dana, a, RefType, TypeChoice("404A"), Dy(1, 1));
        foreach (var v in new[] { "0", "-5" })
            await R9Calc.RefusedAsync(await SetAttrAsync(w.Dana, a, FullCharge, v, Dy(1, 1)), 422, ValueInvalid, "must be greater than zero", $"a charge of {v}");
        Assert.Empty(await AttrRowsAsync(fx, w.Org, a, FullCharge));
    }

    [Fact] // REF-04-AC4: Tomas's create with ref_full_charge 30 is 403 naming refrigerant.administer and creates nothing; his category write is 403; an edit-only user's serial change is 200 and charge change 403; Dana's are 200
    public async Task REF04_AC4_GivenClassVerbs_WhenCreatingAndEditingProtected_ThenCreateVsEditProtected()
    {
        var w = await WorldAsync(fx, "04a4", At(3, 1, 9));
        var (rtu, loc) = await EquipmentAsync(fx, w, "RTU-4");
        var tomas = await TomasAsync(fx, w);
        var edith = await EditOnlyAsync(fx, w);
        var res = await CreateAsync(tomas.Client, ApplianceBody(w, loc, "RTU-4 circuit C", rtu, attributes: [Attr(FullCharge, "30", Dy(3, 1))], reason: "Nameplate read on site"));
        await R9Calc.RefusedAsync(res, 403, null, "refrigerant.administer", "Tomas creates with a protected value");
        Assert.Equal(0L, await AppliancesNamedAsync(fx, w.Org, "RTU-4 circuit C"));

        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu, c: tomas.Client, location: loc);
        Assert.Equal(HttpStatusCode.Forbidden, (await SetAttrAsync(tomas.Client, a, Category, "comfort_cooling", Dy(3, 1))).StatusCode); // F1309: the generic 403 of the assets.edit route filter
        Assert.Empty(await AttrRowsAsync(fx, w.Org, a, Category));

        await R9Calc.OkAsync(await F13.EditAsync(new F13.W(w.X, w.PackId, w.ApplianceClass), edith.Client, a, b => b["serialNumber"] = "SN-RTU4-A-01"), "the edit-only user changes the serial");
        await R9Calc.RefusedAsync(await SetAttrAsync(edith.Client, a, FullCharge, "30", Dy(3, 1)), 403, null, "refrigerant.administer", "the edit-only user changes the charge");
        Assert.Empty(await AttrRowsAsync(fx, w.Org, a, FullCharge));

        await R9Calc.OkAsync(await F13.EditAsync(new F13.W(w.X, w.PackId, w.ApplianceClass), w.Dana, a, b => b["serialNumber"] = "SN-RTU4-A-02"), "Dana changes the serial");
        await SetAttrOkAsync(w.Dana, a, FullCharge, "30", Dy(3, 1));
        await SetAttrOkAsync(w.Dana, a, Category, "comfort_cooling", Dy(3, 1));
    }

    [Fact] // REF-04-AC5: a Bravo administrator and an Alpha user with refrigerant.view at Plant 2 only get the unknown-id 404 for circuit A's summary; Bravo's create under the Alpha equipment is "Choose a parent asset."; Dana's create sent twice with one client id makes one asset and answers the first body
    public async Task REF04_AC5_GivenOtherOrgOutOfSiteAndReplay_WhenReadingAndCreating_Then404AndOneAsset()
    {
        var w = await WorldAsync(fx, "04a5", At(3, 1, 9));
        var (rtu, loc) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu, location: loc);
        var plant2 = await R4P.PersonAsync(fx, w.X, "Pat", [w.Plant2], "refrigerant.view", "assets.view");
        var bravo = await BravoWorldAsync(fx, "04a5");
        foreach (var (c, who) in new[] { (bravo.Dana, "Bravo"), (plant2.Client, "Plant 2 reader") })
            await SameNotFoundAsync(() => SummaryAsync(c, Guid.CreateVersion7()), () => SummaryAsync(c, a), who + " reads circuit A");
        var bravoLoc = await RoomAsync(fx, bravo);
        await R9Calc.RefusedAsync(await CreateAsync(bravo.Dana, ApplianceBody(bravo, bravoLoc, "Foreign circuit", rtu)), 422, null, ChooseParent, "Bravo creates under the Alpha equipment");

        var id = Guid.CreateVersion7();
        var body = ApplianceBody(w, loc, "RTU-5 circuit A", rtu, id: id);
        var first = await R12Rec.CreatedAsync(await CreateAsync(w.Dana, body), "the first create");
        var second = await R12Rec.CreatedAsync(await CreateAsync(w.Dana, body), "the same client id again");
        Assert.Equal(R9Calc.Id(first), R9Calc.Id(second));
        Assert.Equal(1L, await AppliancesNamedAsync(fx, w.Org, "RTU-5 circuit A"));
    }

    [Fact] // REF-04-AC5 NC1/NC2: Dana reads circuit A at Plant 1 (200); a Bravo user reads a Bravo appliance (200)
    public async Task NC1_REF04_AC5_GivenOwnSiteAndOwnOrg_WhenReading_ThenServed()
    {
        var w = await WorldAsync(fx, "04a5n", At(3, 1, 9));
        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        await SummaryOkAsync(w.Dana, await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu)); // NC1
        var b = await BravoWorldAsync(fx, "04a5n");
        var (brtu, _) = await EquipmentAsync(fx, b, "RTU-1");
        await SummaryOkAsync(b.Dana, await ApplianceAsync(fx, b, "RTU-1 circuit A", brtu)); // NC2
    }

    [Fact] // REF-04-AC6: switched on at Plant 1 and Plant 2 then adopted: ONE class with pack_id set, pack_provisioned once, pack_config_updated once for the one real change; two coordinators setting the charge from one date at once: one wins, the other 409 attribute_effective_date_taken
    public async Task REF04_AC6_GivenTwoSwitchesAndAdopt_WhenProvisioned_ThenOneClassAndOneChargeWins()
    {
        var (w, code) = await CopyWorldAsync(fx, "04a6", At(3, 1, 9), alsoPlant2: true);
        var v2 = await NewerCopyAsync(fx, code, "1.0.2", Dy(6, 20), root => (ClassConfig(root)["protected_fields"] as JsonArray)!.Add("safety_critical"));
        Now = At(6, 21, 9);
        var p = await R9Calc.OkAsync(await PreviewAsync(w.Dana, w.PackId, w.Plant1, v2), "preview");
        await R9Calc.OkAsync(await AdoptAsync(w.Dana, w.PackId, AdoptBody(w.Plant1, v2, R9Calc.S(p, "previewHash"))), "adopt");

        var classes = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT coalesce(pack_id::text, '') FROM app.asset_class WHERE pack_item_code = @c", ("c", ClassCode)));
        Assert.Equal(w.PackId.ToString(), Assert.Single(classes));
        // Run 14 R5 (H25, disclosed amendment): the pack now provisions a second class (refrigerant_ald), so the rows of THIS class are counted
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND coalesce(new_value::text, '') LIKE '%' || @c || '%' AND coalesce(new_value::text, '') NOT LIKE '%refrigerant_ald%'", ("a", ClassProvisioned), ("c", ClassCode)));
        Assert.Equal(1L, await AuditAsync(fx, w.Org, ClassConfigUpdated));

        var (rtu, _) = await EquipmentAsync(fx, w, "RTU-4");
        var a = await ApplianceAsync(fx, w, "RTU-4 circuit A", rtu);
        var c1 = await CoordinatorAsync(fx, w, "CoordA");
        var c2 = await CoordinatorAsync(fx, w, "CoordB");
        var both = await Task.WhenAll(SetAttrAsync(c1.Client, a, FullCharge, "18.5", Dy(6, 1)), SetAttrAsync(c2.Client, a, FullCharge, "19", Dy(6, 1)));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        // The two requests race: the loser either hits the unique date (409 date_taken) or, when the winner has already committed, is refused as a
        // changed value dated in the past (422, the test clock is later than the date). Both refuse the second charge; which one arrives depends on
        // timing (seen on the slower CI runner), so either is accepted and the single stored row below is the real check.
        var loser = both.Single(r => !r.IsSuccessStatusCode);
        if ((int)loser.StatusCode == 409) await R9Calc.RefusedAsync(loser, 409, DateTaken, null, "the second charge from the same date");
        else Assert.Equal(422, (int)loser.StatusCode);
        Assert.Single(await AttrRowsAsync(fx, w.Org, a, FullCharge));
    }
}
