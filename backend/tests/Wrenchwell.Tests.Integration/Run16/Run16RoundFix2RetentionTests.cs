using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;
using H = Wrenchwell.Tests.Integration.Run15.R15h;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 review fix round 2, OR34 (orchestrator fix-delta review at b74ea50c; RetentionSlots.WithoutDroppedAlternativesAsync, RetentionSlots.cs:375-404).
/// The OR20 conservative rule keeps every alternative only when the pack's latest content cannot be resolved at all. A linked_record_event item that
/// is PRESENT but malformed (clock_slot a JSON string, record_type or anchor_event not a JSON string) is skipped, so its identity is missing from a
/// non-null declared set and the matching pack policy is DROPPED: a regulated retention end is decided without that alternative (domain amplified:
/// retention). CONTRACT: when any linked_record_event item of the pack's latest content cannot be parsed, the declared set is null for that pack
/// (keep every policy of it, never drop on unreadable evidence).
/// World: copied from Run16RoundFixORRetentionTests (set-up only; existing tests are not edited): a food-shaped copy with calibration_record slot-2
/// alternatives asset.retired 5 years and the attribute use_discontinued_on 3 years; TQ-1 with one approved calibration; use_discontinued_on
/// 2027-04-01; retired 2027-05-03. With both alternatives taking part the slot ends at 2030-04-01 (the earliest alternative that happened decides).
/// The latest content's use_discontinued_on item is altered by set-up SQL after switch-on (the policy rows stay as provisioned). If that policy is
/// dropped the retired alternative alone decides and the end is 2032-05-03. Pinned clock (R9Clk.Now, 2027 dates).
/// </summary>
public sealed class Run16RoundFix2RetentionTests(TestDatabase fx)
{
    private const string CalibrationRecord = "calibration_record";
    private const string Retired = "asset.retired";
    private const string Discontinued = "asset.attribute:use_discontinued_on";
    private const string EndBoth = "2030-04-01";

    private static Action<JsonObject> Slot2() => root =>
    {
        var list = (E.Content(root)["retention_policies"] as JsonArray)!;
        var template = list.OfType<JsonObject>().First(i => (string?)i["record_type"] == CalibrationRecord && (int?)i["clock_slot"] == 2);
        foreach (var old in list.OfType<JsonObject>().Where(i => (string?)i["record_type"] == CalibrationRecord && (int?)i["clock_slot"] == 2).ToList()) list.Remove(old);
        foreach (var (ev, years, citation) in new[] { (Retired, 5, "QA OR34 retired alternative (synthetic)"), (Discontinued, 3, "QA OR34 use-discontinued alternative (synthetic)") })
        {
            var item = (template.DeepClone() as JsonObject)!;
            item["anchor_kind"] = "linked_record_event";
            item["anchor_event"] = ev;
            item["anchor_link_relation"] = "calibration_record.asset";
            item["period_value"] = years;
            item["period_unit"] = "year";
            item["floor_value"] = 2;
            item["floor_unit"] = "year";
            item["citation"] = citation;
            list.Add(item);
        }
    };

    private sealed record Setup(E.W W, Guid Record);

    private async Task<Setup> SetupAsync(string key)
    {
        var w = await E.CopyWorldAsync(fx, key, "1.0.0", Slot2());
        await F6.ApproveSetAsync(fx, w);
        var ref01 = await F6.InstrumentAsync(fx, w, "REF-01", name: "Reference thermometer");
        var tq = await H.FoodInstrumentAsync(fx, w, "TQ-1");
        var record = await H.ApprovedAsync(w, tq.Id, ref01.Id);
        Now = E.At(4, 5, 10);
        await R9Calc.OkAsync(await R2Pack.PostAttributeAsync(w.Priya, tq.Id, H.UseDiscontinued, "2027-04-01", "2027-04-01", "changed", "Taken off the line (QA OR34)"),
            "Priya sets use_discontinued_on 2027-04-01");
        Now = E.At(5, 3, 10);
        var rv = (int)(await R9Calc.OkAsync(await w.Priya.GetAsync($"/api/v1/assets/{tq.Id}"), "GET the asset"))["rowVersion"]!;
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, $"/api/v1/assets/{tq.Id}/retire", new Dictionary<string, object?>
        {
            ["reasonText"] = "Probe replaced by the new logger (QA OR34)", ["children"] = null, ["rowVersion"] = rv, ["effectiveAt"] = null, ["backdateReason"] = null, ["reasonValueId"] = null,
        }), "retire the instrument");
        return new Setup(w, record);
    }

    /// <summary>Sets <paramref name="key"/> of the calibration_record use_discontinued_on item to the JSON <paramref name="json"/> in every content row of the copy.</summary>
    private async Task MalformDiscontinuedAsync(Guid pack, string key, string json)
    {
        var n = await fx.SuperExecWithoutTriggersAsync("""
            UPDATE platform.pack_content_version v
            SET content = jsonb_set(v.content, '{retention_policies}', (
                SELECT jsonb_agg(CASE WHEN e.x ->> 'record_type' = @t AND e.x ->> 'anchor_event' = @ev THEN jsonb_set(e.x, ARRAY[@k], @j::jsonb, true) ELSE e.x END ORDER BY e.i)
                FROM jsonb_array_elements(v.content -> 'retention_policies') WITH ORDINALITY e(x, i)))
            WHERE v.pack_id = @p AND v.content IS NOT NULL AND jsonb_typeof(v.content -> 'retention_policies') = 'array'
              AND EXISTS (SELECT 1 FROM jsonb_array_elements(v.content -> 'retention_policies') e(x) WHERE e.x ->> 'record_type' = @t AND e.x ->> 'anchor_event' = @ev)
            """, ("t", CalibrationRecord), ("ev", Discontinued), ("k", key), ("j", json), ("p", pack));
        Assert.True(n >= 1, $"set-up: the copy's latest content carries the use_discontinued_on item (rows {n})");
    }

    private static void EndIs(List<string> stamps, string end, string what)
    {
        Assert.True(stamps.Count == 1, $"{what}: one retention stamp for the record: [{string.Join(", ", stamps)}]");
        Assert.True(stamps[0].StartsWith(end + "|", StringComparison.Ordinal), $"{what}: retain-until {end}, got [{string.Join(", ", stamps)}]");
    }

    // Pin (green at b74ea50c): with the item well formed both alternatives take part and the earliest (use_discontinued_on) decides.
    [Fact] // OR34 (control, pin): the latest content declares both alternatives as provisioned: the end is 2030-04-01
    public async Task OR34_GivenWellFormedItems_WhenPassRuns_ThenBothAlternativesDecide()
    {
        var s = await SetupAsync("r16fx2-or34c");
        await R2Pack.PassAsync(s.W.Priya, Now);
        EndIs(await H.StampsAsync(fx, s.W.Org, s.Record), EndBoth, "both alternatives declared");
    }

    // Expected red (b74ea50c): the malformed use_discontinued_on item is skipped, the declared set holds only the retired item, the provisioned
    // use_discontinued_on policy is dropped from the slot and the retired alternative alone decides: retain-until 2032-05-03, not 2030-04-01.
    [Theory] // OR34: the use_discontinued_on item of the latest content is present but malformed (clock_slot the text "2", record_type the number 5, anchor_event an array): the pass completes and keeps every policy of the pack: the end is 2030-04-01
    [InlineData("clock_slot", "\"2\"")]
    [InlineData("record_type", "5")]
    [InlineData("anchor_event", "[\"asset.attribute:use_discontinued_on\"]")]
    public async Task OR34_GivenMalformedAlternativeItem_WhenPassRuns_ThenNoPolicyOfThePackIsDropped(string key, string json)
    {
        var s = await SetupAsync("r16fx2-or34-" + key.Replace('_', '-'));
        await MalformDiscontinuedAsync(s.W.PackId, key, json);

        await R2Pack.PassAsync(s.W.Priya, Now);

        EndIs(await H.StampsAsync(fx, s.W.Org, s.Record), EndBoth, $"a malformed {key} keeps every alternative of the pack (never shorten or drop on unreadable evidence)");
    }
}
