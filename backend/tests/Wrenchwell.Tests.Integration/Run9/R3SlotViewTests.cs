using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run9.R3Sig;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R3 close-out, red first: what the pack record signing screen reads. (a) GET /pack-records/{id}/signature-slots carries per slot
/// allowOverride (the slot rule's), meaningLabel (the label of the slot's meaning in the "Signature meaning" list) and signatures (the
/// signatures already given in that slot: signerName, signedAt). (b) A signing policy dedicated to pack records: GET
/// /pack-records/{id}/signature-policy?slotNo=N under pack_records.sign (no work_orders.sign needed), answering level, requires (the factors)
/// and slotMeaning (or meaning) of the slot; a user outside the record's site gets the unknown-id 404. QA seam names: signatures[].signerName,
/// signatures[].signedAt, slotMeaning (meaning accepted).
/// </summary>
public sealed class R3SlotViewTests(TestDatabase fx)
{
    private static string PolicyPath(Guid record, int slot) => $"{PackRecords}/{record}/signature-policy?slotNo={slot}";

    private static JsonObject Slot(JsonObject[] slots, int no) => slots.Single(s => (int?)s["slotNo"] == no);

    [Fact] // slot view: Dana signed slot 1; slot 1 lists her signature (name, time), each slot carries its meaning label and allowOverride false (no override on the slotted type)
    public async Task SlotView_GivenSlot1Signed_WhenReadingSlots_ThenMeaningLabelSignaturesAndAllowOverride()
    {
        var x = await OrgAsync(fx, "sv-a");
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await SlottedAsync(dana.Client, x);
        Now = Day16(10, 12);
        var signed = await SignOkAsync(fx, dana, rec, 1);
        var slots = await SlotsAsync(dana.Client, rec);
        Assert.Equal(3, slots.Length);

        Assert.Equal("Authored", R9Calc.S(Slot(slots, 1), "meaningLabel"));
        Assert.Equal("Reviewed", R9Calc.S(Slot(slots, 2), "meaningLabel"));
        foreach (var s in slots) Assert.True(s["allowOverride"] is JsonValue v && v.GetValue<bool>() == false, $"slot {s["slotNo"]}: allowOverride false: {s.ToJsonString()}");

        var given = Slot(slots, 1)["signatures"] as JsonArray;
        Assert.True(given is { Count: 1 }, $"slot 1 lists its one signature: {Slot(slots, 1).ToJsonString()}");
        Assert.Equal(dana.Name, R9Calc.S(given![0], "signerName"));
        Assert.Equal(DateTimeOffset.Parse(R9Calc.S(signed, "signedAt")!, System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset.Parse(R9Calc.S(given[0], "signedAt")!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(Slot(slots, 2)["signatures"] is JsonArray { Count: 0 }, $"slot 2 has no signature yet: {Slot(slots, 2).ToJsonString()}");
    }

    [Fact] // slot view: on the periodic inspection only slot 4 (Shift verification) allows an override
    public async Task SlotView_GivenOverrideOnSlot4Only_WhenReadingSlots_ThenAllowOverrideTrueOnlyThere()
    {
        var x = await OrgAsync(fx, "sv-b");
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await RecordAsync(dana.Client, x, Periodic, "PI-0114", new() { ["procedure_ref"] = "SOP-114" });
        var slots = await SlotsAsync(dana.Client, rec);
        Assert.True(slots.Length >= 5, $"the periodic inspection slots: {slots.Length}");
        foreach (var s in slots)
        {
            var expected = (int?)s["slotNo"] == 4;
            Assert.True(s["allowOverride"] is JsonValue v && v.GetValue<bool>() == expected, $"slot {s["slotNo"]}: allowOverride {expected}: {s.ToJsonString()}");
        }
    }

    [Fact] // policy: a signer holding only pack_records verbs (no work_orders.sign) reads the slot policy of a Part 11 record: 200 with level, the two factors and the slot meaning
    public async Task Policy_GivenPackRecordsOnlySigner_WhenReadingSlotPolicy_Then200WithLevelFactorsAndMeaning()
    {
        var x = await OrgAsync(fx, "sv-c");
        Now = Day16(8);
        await Part11Async(x, Slotted);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await SlottedAsync(dana.Client, x);
        var policy = await R9Calc.OkAsync(await dana.Client.GetAsync(PolicyPath(rec, 2)), "pack record slot policy");
        Assert.Equal("part11", R9Calc.S(policy, "level"));
        var requires = (policy["requires"] as JsonArray)?.Select(n => (string?)n).ToArray() ?? [];
        Assert.Contains("credential", requires);
        Assert.Contains("second_factor", requires);
        Assert.Equal("reviewed", R9Calc.S(policy, "slotMeaning") ?? R9Calc.S(policy, "meaning"));
    }

    [Fact] // policy: a pack_records signer limited to Main Plant asks the policy of a South record: the same 404 as an unknown id; control: the South signer gets 200
    public async Task Policy_GivenUserOutsideSite_WhenReadingSlotPolicy_ThenUnknownId404()
    {
        var x = await OrgAsync(fx, "sv-d");
        Now = Day16(8);
        var dana = await SignerAsync(fx, x, "Dana");
        var rec = await SlottedAsync(dana.Client, x);
        await R9Calc.OkAsync(await dana.Client.GetAsync(PolicyPath(rec, 1)), "control: the South signer reads the policy");

        var mo = await R2Pack.PersonAsync(fx, x, await RoleAsync(x), "Mo", x.Main);
        var unknown = await Inv.NotFoundBodyAsync(await mo.Client.GetAsync(PolicyPath(Guid.CreateVersion7(), 1)), "unknown record policy");
        Assert.Contains(Problem404, unknown, StringComparison.Ordinal);
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await mo.Client.GetAsync(PolicyPath(rec, 1)), "outside-site user reads the policy"));
    }
}
