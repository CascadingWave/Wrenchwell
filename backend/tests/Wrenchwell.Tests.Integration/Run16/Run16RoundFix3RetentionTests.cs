using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;
using H = Wrenchwell.Tests.Integration.Run15.R15h;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 review fix round 3, OR42 (orchestrator review at db32fb75; pre-existing, the OR34 gap; RetentionSlots.WithoutDroppedAlternativesAsync,
/// RetentionSlots.cs:391-404 at db32fb75). The declared set is built from items.OfType&lt;JsonObject&gt;() filtered by
/// StringOrNull(i, "anchor_kind") == "linked_record_event": a retention_policies entry that is NOT an object, or an item whose anchor_kind is not
/// text, is silently ignored (the OR34 keys = null rule never sees it), so the alternative that item declared is missing from a NON-null declared
/// set and its provisioned policy is DROPPED: the retention end is decided without it (domain amplified: retention shortened on unreadable content).
/// CONTRACT: a non-object entry in retention_policies, or an item whose anchor_kind is present and not text, makes the declared set null for that
/// pack: EVERY policy of the pack is kept (no shortening).
/// World: copied from Run16RoundFix2RetentionTests (set-up only; existing tests are not edited): a food-shaped copy with calibration_record slot-2
/// alternatives asset.retired 5 years and use_discontinued_on 3 years; TQ-1 with one approved calibration; use_discontinued_on 2027-04-01;
/// retired 2027-05-03. Both alternatives taking part: the slot ends 2030-04-01. The use_discontinued_on policy dropped: 2032-05-03. The latest
/// content is altered by set-up SQL after switch-on (the policy rows stay as provisioned). Pinned clock (R9Clk.Now, 2027 dates).
/// OR43 for RetentionSlots.cs:391 (content root not an object) does not reproduce: CHECK ck_pack_content_version_content (M089) keeps the content
/// an object; see Run16RoundFix3JsonRootTests.
/// </summary>
public sealed class Run16RoundFix3RetentionTests(TestDatabase fx)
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
        foreach (var (ev, years, citation) in new[] { (Retired, 5, "QA OR42 retired alternative (synthetic)"), (Discontinued, 3, "QA OR42 use-discontinued alternative (synthetic)") })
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
        await R9Calc.OkAsync(await R2Pack.PostAttributeAsync(w.Priya, tq.Id, H.UseDiscontinued, "2027-04-01", "2027-04-01", "changed", "Taken off the line (QA OR42)"),
            "Priya sets use_discontinued_on 2027-04-01");
        Now = E.At(5, 3, 10);
        var rv = (int)(await R9Calc.OkAsync(await w.Priya.GetAsync($"/api/v1/assets/{tq.Id}"), "GET the asset"))["rowVersion"]!;
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, $"/api/v1/assets/{tq.Id}/retire", new Dictionary<string, object?>
        {
            ["reasonText"] = "Probe replaced by the new logger (QA OR42)", ["children"] = null, ["rowVersion"] = rv, ["effectiveAt"] = null, ["backdateReason"] = null, ["reasonValueId"] = null,
        }), "retire the instrument");
        return new Setup(w, record);
    }

    /// <summary>
    /// Rewrites the calibration_record use_discontinued_on item of every content row of the copy with <paramref name="replace"/> (a SQL expression over
    /// the item e.x returning the new element, or NULL to remove it); optionally puts <paramref name="prepend"/> first in the array.
    /// </summary>
    private async Task RewriteDiscontinuedAsync(Guid pack, string replace, string? prepend = null)
    {
        var n = await fx.SuperExecWithoutTriggersAsync($$"""
            UPDATE platform.pack_content_version v
            SET content = jsonb_set(v.content, '{retention_policies}',
                coalesce(CASE WHEN @pre::text IS NULL THEN NULL ELSE jsonb_build_array(@pre::jsonb) END, '[]'::jsonb) || coalesce((
                SELECT jsonb_agg(z.y ORDER BY z.i) FROM (
                    SELECT e.i, CASE WHEN e.x ->> 'record_type' = @t AND e.x ->> 'anchor_event' = @ev THEN {{replace}} ELSE e.x END AS y
                    FROM jsonb_array_elements(v.content -> 'retention_policies') WITH ORDINALITY e(x, i)) z
                WHERE z.y IS NOT NULL), '[]'::jsonb))
            WHERE v.pack_id = @p AND v.content IS NOT NULL AND jsonb_typeof(v.content -> 'retention_policies') = 'array'
              AND EXISTS (SELECT 1 FROM jsonb_array_elements(v.content -> 'retention_policies') e(x) WHERE e.x ->> 'record_type' = @t AND e.x ->> 'anchor_event' = @ev)
            """, ("t", CalibrationRecord), ("ev", Discontinued), ("p", pack), ("pre", prepend));
        Assert.True(n >= 1, $"set-up: the copy's latest content carries the use_discontinued_on item (rows {n})");
    }

    private static void EndIs(List<string> stamps, string end, string what)
    {
        Assert.True(stamps.Count == 1, $"{what}: one retention stamp for the record: [{string.Join(", ", stamps)}]");
        Assert.True(stamps[0].StartsWith(end + "|", StringComparison.Ordinal), $"{what}: retain-until {end}, got [{string.Join(", ", stamps)}]");
    }

    // Expected red (db32fb75): StringOrNull(i, "anchor_kind") is null for a non-text anchor_kind, the item is filtered out before the OR34 check,
    // the declared set holds only the retired item, the provisioned use_discontinued_on policy is dropped: retain-until 2032-05-03, not 2030-04-01.
    [Theory] // OR42: the use_discontinued_on item's anchor_kind is the number 5, an array or an object: the pass keeps every policy of the pack: the end is 2030-04-01
    [InlineData("num", "5")]
    [InlineData("arr", "[\"linked_record_event\"]")]
    [InlineData("obj", "{\"kind\":\"linked_record_event\"}")]
    public async Task OR42_GivenNonTextAnchorKind_WhenPassRuns_ThenNoPolicyOfThePackIsDropped(string key, string json)
    {
        var s = await SetupAsync("r16fx3-or42k-" + key);
        await RewriteDiscontinuedAsync(s.W.PackId, $"jsonb_set(e.x, '{{anchor_kind}}', '{json}'::jsonb, true)");

        await R2Pack.PassAsync(s.W.Priya, Now);

        EndIs(await H.StampsAsync(fx, s.W.Org, s.Record), EndBoth, $"a non-text anchor_kind ({key}) keeps every alternative of the pack");
    }

    // Expected red (db32fb75): items.OfType<JsonObject>() skips the non-object entry that took the item's place, the declared set (non-null) lacks the
    // use_discontinued_on identity and its provisioned policy is dropped: 2032-05-03.
    [Theory] // OR42: the use_discontinued_on item is replaced by a non-object entry (a number, a text, an array): the pass keeps every policy of the pack: the end is 2030-04-01
    [InlineData("num", "5")]
    [InlineData("txt", "\"linked_record_event\"")]
    [InlineData("arr", "[\"calibration_record\", 2]")]
    public async Task OR42_GivenItemReplacedByNonObject_WhenPassRuns_ThenNoPolicyOfThePackIsDropped(string key, string json)
    {
        var s = await SetupAsync("r16fx3-or42e-" + key);
        await RewriteDiscontinuedAsync(s.W.PackId, $"'{json}'::jsonb");

        await R2Pack.PassAsync(s.W.Priya, Now);

        EndIs(await H.StampsAsync(fx, s.W.Org, s.Record), EndBoth, $"a non-object entry ({key}) in retention_policies keeps every alternative of the pack");
    }

    // Expected red (db32fb75): the non-object first entry is skipped by OfType, the item removed leaves a non-null declared set without the
    // use_discontinued_on identity: the policy is dropped (2032-05-03).
    [Fact] // OR42: retention_policies starts with a non-object entry (7) and the use_discontinued_on item is absent: a malformed array keeps every policy of the pack: the end is 2030-04-01
    public async Task OR42_GivenNonObjectEntryAndItemAbsent_WhenPassRuns_ThenNoPolicyOfThePackIsDropped()
    {
        var s = await SetupAsync("r16fx3-or42p");
        await RewriteDiscontinuedAsync(s.W.PackId, "NULL::jsonb", prepend: "7");

        await R2Pack.PassAsync(s.W.Priya, Now);

        EndIs(await H.StampsAsync(fx, s.W.Org, s.Record), EndBoth, "a non-object entry in retention_policies keeps every alternative of the pack (never drop on unreadable content)");
    }
}
