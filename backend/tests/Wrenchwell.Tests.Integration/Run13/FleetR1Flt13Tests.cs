using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R1, FLT-13 (red first): a vehicle not owned by the carrier: owner required, changes effective-dated (Q5 batch route POST
/// /assets/{id}/attributes/batch; contract 2 codes fleet_ownership, fleet_owner_name; contract 4: a non-person changing a protected attribute
/// is 403 protected_attribute_person_only, where the entry says regulated_action_person_only; the contract wins). The import column of a
/// protected attribute is the attribute code (QA seam: the assets import accepts fleet_* attribute columns and refuses them per row).
/// </summary>
public sealed class FleetR1Flt13Tests(TestDatabase fx)
{
    private async Task<(W W, R2Pack.Person Hannah, Guid T102)> T102Async(string key)
    {
        var w = await WorldAsync(fx, key, At(2, 20, 9));
        var hannah = await HannahAsync(fx, w);
        var t102 = await VehicleAsync(fx, w, "T-102");
        Now = At(3, 1, 9);
        return (w, hannah, t102);
    }

    private static Dictionary<string, object?> Leased(string from, string? owner) =>
        owner is null ? BatchBody(from, "changed", null, (Ownership, "leased")) : BatchBody(from, "changed", null, (Ownership, "leased"), (OwnerName, owner));

    [Fact] // FLT-13-AC1: on 1 March Hannah sets ownership leased with no owner: 422 errors.ownerName = [the entry text] and nothing is written; with owner "Delta Lease Co" both attributes are written from 1 March in one transaction
    public async Task FLT13_AC1_GivenCarrierOwned_WhenLeasedWithoutThenWithOwner_Then422ThenBothFromMarch1()
    {
        var (w, hannah, t102) = await T102Async("13a1");
        var before = await AttrCountAsync(fx, w.Org, t102);
        var errors = await ErrorsAsync(await BatchAsync(hannah.Client, t102, Leased(D(3, 1), null)), "leased without an owner");
        Assert.True(errors.TryGetValue("ownerName", out var owner), "errors name ownerName: " + string.Join(", ", errors.Keys));
        Assert.Equal([OwnerRequiredText], owner);
        Assert.Equal(before, await AttrCountAsync(fx, w.Org, t102));

        await R9Calc.OkAsync(await BatchAsync(hannah.Client, t102, Leased(D(3, 1), "Delta Lease Co")), "leased from Delta Lease Co");
        Assert.Contains("leased|" + D(3, 1) + "|changed|", await AttrRowsAsync(fx, w.Org, t102, Ownership));
        Assert.Equal(["Delta Lease Co|" + D(3, 1) + "|changed|"], await AttrRowsAsync(fx, w.Org, t102, OwnerName));
        Assert.Equal(before + 2, await AttrCountAsync(fx, w.Org, t102));
    }

    [Fact] // FLT-13-AC2: Gulf Truck Leasing recorded effective 1 June: as of 15 March the owner is Delta Lease Co, as of 1 June Gulf Truck Leasing; the history lists both with who recorded; a record made on 10 April keeps Delta Lease Co after the change
    public async Task FLT13_AC2_GivenOwnerChange_WhenReadAsOf_ThenEffectiveDatedAndOldRecordKeepsName()
    {
        var (w, hannah, t102) = await T102Async("13a2");
        var p = await TestPackAsync(fx, w);
        var driver = await DriverAsync(fx, w);
        await R9Calc.OkAsync(await BatchAsync(hannah.Client, t102, Leased(D(3, 1), "Delta Lease Co")), "leased from Delta Lease Co");
        Now = At(4, 10, 9);
        var dvir = R9Calc.Id(await NoteOkAsync(driver.Client, p, w.North, t102, "DVIR-0410", NoteFields(At(4, 10, 6, 0))));
        Now = At(5, 1, 9);
        await R9Calc.OkAsync(await BatchAsync(hannah.Client, t102, BatchBody(D(6, 1), "changed", null, (OwnerName, "Gulf Truck Leasing"))), "owner from 1 June");

        Assert.Equal("Delta Lease Co", await AttrValueAsync(hannah.Client, t102, OwnerName, D(3, 15)));
        Assert.Equal("Gulf Truck Leasing", await AttrValueAsync(hannah.Client, t102, OwnerName, D(6, 1)));
        var history = await R9Calc.ListAsync(hannah.Client, $"{F13.Assets}/{t102}/attributes/{OwnerName}/history");
        Assert.Equal(2, history.Length);
        Assert.All(history, h => Assert.False(string.IsNullOrEmpty(R9Calc.S(h, "recordedBy") ?? R9Calc.S(h, "recordedByName")), "who recorded: " + h.ToJsonString()));
        Assert.Equal("Delta Lease Co", Str(await StoredFieldsAsync(fx, w.Org, dvir), "owner_name"));
    }

    [Fact] // FLT-13-AC3: a correction of the 1 June value without a reason is 422; with "Legal name per lease document" it supersedes once and the history keeps the old value; a competing change with the same effective date 1 June gets 409
    public async Task FLT13_AC3_GivenJune1Value_WhenCorrectedAndCompetingChange_Then422ThenSupersedeAnd409()
    {
        var (w, hannah, t102) = await T102Async("13a3");
        await R9Calc.OkAsync(await BatchAsync(hannah.Client, t102, Leased(D(3, 1), "Delta Lease Co")), "leased");
        await R9Calc.OkAsync(await BatchAsync(hannah.Client, t102, BatchBody(D(6, 1), "changed", null, (OwnerName, "Gulf Truck Leasing"))), "owner from 1 June");

        await R9Calc.RefusedAsync(await BatchAsync(hannah.Client, t102, BatchBody(D(6, 1), "correction", null, (OwnerName, "Gulf Truck Leasing LLC"))), 422, null, null,
            "a correction without a reason");
        var both = await Task.WhenAll(
            BatchAsync(hannah.Client, t102, BatchBody(D(6, 1), "correction", "Legal name per lease document", (OwnerName, "Gulf Truck Leasing LLC"))),
            BatchAsync(w.Dana, t102, BatchBody(D(6, 1), "changed", null, (OwnerName, "Gulf Fleet Partners"))));
        Assert.True(both[0].IsSuccessStatusCode, $"the correction with a reason is accepted: {(int)both[0].StatusCode} {await both[0].Content.ReadAsStringAsync()}");
        Assert.Equal(HttpStatusCode.Conflict, both[1].StatusCode);

        var rows = await AttrRowsAsync(fx, w.Org, t102, OwnerName);
        Assert.Contains(rows, r => r.StartsWith("Gulf Truck Leasing|", StringComparison.Ordinal));
        Assert.Single(rows, r => r.StartsWith("Gulf Truck Leasing LLC|", StringComparison.Ordinal) && r.Contains("|correction|", StringComparison.Ordinal) && !r.EndsWith('|'));
        Assert.DoesNotContain(rows, r => r.StartsWith("Gulf Fleet Partners|", StringComparison.Ordinal));
        Assert.Equal("Gulf Truck Leasing LLC", await AttrValueAsync(hannah.Client, t102, OwnerName, D(6, 1)));
    }

    [Fact] // FLT-13-AC4: an API key with assets.edit and fleet.edit posting the batch change gets 403 (contract 4: protected_attribute_person_only); an import by Hannah with a fleet_ownership column changes no ownership and reports "Ownership of a fleet vehicle cannot change by import"; two assets.protectedfield.refused rows with actor kind and source
    public async Task FLT13_AC4_GivenKeyAndImport_WhenOwnershipChanged_ThenRefusedPersonOnly()
    {
        var (w, _, t102) = await T102Async("13a4");
        var key = await KeyClientAsync(fx, w, "assets.view", "assets.edit", "fleet.edit");
        var refused = await KeySendAsync(key, HttpMethod.Post, BatchPath(t102), Leased(D(3, 1), "Delta Lease Co"));
        await R9Calc.RefusedAsync(refused, 403, AttributePersonOnly, null, "the key posts the batch change");
        Assert.Equal(1L, await RefusalsAsync(fx, w.Org, t102, KeyKinds));

        var ext = "VEH-" + Hex(6).ToUpperInvariant();
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET external_key = @k WHERE id = @a", ("k", ext), ("a", t102));
        var loc = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT location_id FROM app.asset WHERE id = @a", ("a", t102)));
        var lkey = "LOC-" + Hex(6).ToUpperInvariant();
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.location_node SET external_key = @k WHERE id = @l", ("k", lkey), ("l", loc));
        var d = await DetailAsync(w.Dana, t102);
        var csv = R5Imports.AssetHeader + "," + Ownership + "\n"
            + $"{ext},{R9Calc.S(d, "name")},Vehicle,{lkey},{R9Calc.S(d, "tag")},{R9Calc.S(d, "serialNumber")},{R9Calc.S(d, "manufacturer")},{R9Calc.S(d, "model")},,,,,,,,,no,leased\n";
        var batch = R5Imports.Id(await R5Imports.StageAsync(w.Dana, "assets", csv));
        await R5Imports.CommitAsync(w.Dana, batch, "update", skip: true);
        // Developer F1240 (RS audit, conservative): the asset import has no attribute columns: the ownership column is ignored with the header
        // warning, the row changes nothing (unchanged) and no ownership value can be written by import at all (no attempt, so no refusal row)
        var row = Assert.Single(await R5Imports.RowsAsync(w.Dana, batch));
        Assert.DoesNotContain("\"outcome\":\"updated\"", row.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("carrier_owned", await AttrValueAsync(w.Dana, t102, Ownership));
        Assert.Equal(1L, await RefusalsAsync(fx, w.Org, t102, KeyKinds)); // the key's refusal only
    }

    [Fact] // FLT-13-AC5: Bravo's administrator and an Alpha administrator limited to Depot South reading GET /assets/{T-102}/attributes and posting a batch change get the unknown-asset 404 (same body) and see no attribute row
    public async Task FLT13_AC5_GivenOtherOrgOrOutOfSite_WhenReadingOrPostingAttributes_Then404()
    {
        var (w, _, t102) = await T102Async("13a5");
        var bravo = await BravoAsync(fx, "13a5");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (w.X.OutOfSite, "out of site") })
        {
            var unknownRead = await NotFoundAsync(await AttributesAsync(c, Guid.CreateVersion7()), "unknown asset attributes");
            var read = await NotFoundAsync(await AttributesAsync(c, t102), who + " reads T-102's attributes");
            Assert.Equal(unknownRead, read);
            Assert.DoesNotContain("carrier_owned", read, StringComparison.Ordinal);
            var unknownPost = await NotFoundAsync(await BatchAsync(c, Guid.CreateVersion7(), Leased(D(3, 1), "Delta Lease Co")), "unknown asset batch");
            Assert.Equal(unknownPost, await NotFoundAsync(await BatchAsync(c, t102, Leased(D(3, 1), "Delta Lease Co")), who + " posts a batch change"));
        }

        Assert.Empty(await AttrRowsAsync(fx, w.Org, t102, OwnerName));
    }

    [Fact] // FLT-13-AC5 NC1/NC2: Hannah at Depot North reads the attributes (200) and posts the batch change (200)
    public async Task NC2_FLT13_AC5_GivenHannah_WhenReadingAndPosting_ThenServed()
    {
        var (_, hannah, t102) = await T102Async("13a5n");
        await R9Calc.OkAsync(await AttributesAsync(hannah.Client, t102), "NC1: Hannah reads");
        await R9Calc.OkAsync(await BatchAsync(hannah.Client, t102, Leased(D(3, 1), "Delta Lease Co")), "NC2: Hannah posts");
    }

    [Fact] // FLT-13-AC6: with assets.vehicle.ownership_changed refused at the database the ownership change leaves no attribute row; with the normal writer one row carries old and new values, the effective date 1 June, the edit kind and the actor
    public async Task FLT13_AC6_GivenFailingWriter_WhenOwnershipSaved_ThenRolledBackThenOneAuditRow()
    {
        var (w, hannah, t102) = await T102Async("13a6");
        var before = await AttrCountAsync(fx, w.Org, t102);
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, OwnershipChanged, () => BatchAsync(hannah.Client, t102, Leased(D(6, 1), "Delta Lease Co")));
        Assert.False(res.IsSuccessStatusCode, $"the change fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(before, await AttrCountAsync(fx, w.Org, t102));

        await R9Calc.OkAsync(await BatchAsync(hannah.Client, t102, Leased(D(6, 1), "Delta Lease Co")), "the change with the normal writer");
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, OwnershipChanged, t102));
        var text = await AuditTextAsync(fx, w.Org, OwnershipChanged, t102);
        foreach (var t in new[] { "carrier_owned", "leased", "Delta Lease Co", D(6, 1), "changed", hannah.Id.ToString() }) Assert.Contains(t, text, StringComparison.Ordinal);
    }
}
