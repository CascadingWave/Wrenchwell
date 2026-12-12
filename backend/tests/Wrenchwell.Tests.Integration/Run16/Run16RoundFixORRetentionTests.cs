using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;
using H = Wrenchwell.Tests.Integration.Run15.R15h;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 review fix round (orchestrator review R4 at 2a136580: OR20), RetentionSlots.WithoutDroppedAlternativesAsync (RetentionSlots.cs:375-404 at
/// a8e11da8). The FX16-18 rule drops a pack-sourced use-ended alternative only when the pack's LATEST effective content no longer declares it.
/// Two ways that content is NOT resolved make the built code drop EVERY alternative (or fail the pass), which shortens or loses a regulated
/// retention end on missing evidence (domain amplification: retention). Conservative rule asked by the review: when the latest content cannot
/// be resolved keep all the pack's alternatives; a malformed item (a clock_slot that is not an integer) declares nothing and never fails the pass.
/// World: the Run16RoundR4RetentionAlternativesTests world (copied set-up: a food-shaped copy with calibration_record slot-2 alternatives
/// asset.retired 5 years and the asset attribute use_discontinued_on 3 years; TQ-1 with one approved calibration; use_discontinued_on 2027-04-01;
/// retired 2027-05-03). With both alternatives taking part the slot ends at 2030-04-01 (the R4 AC2 pin: the earliest alternative decides).
/// The clock is pinned (R9Clk.Now, 2027 dates). The content rows are altered by set-up SQL as the Run16R5CalSupport helpers do (persisted edge
/// state of a private copy; nothing shipped is touched).
/// </summary>
public sealed class Run16RoundFixORRetentionTests(TestDatabase fx)
{
    private const string CalibrationRecord = "calibration_record";
    private const string Retired = "asset.retired";
    private const string Discontinued = "asset.attribute:use_discontinued_on";
    private const string EndAttribute = "2030-04-01"; // use_discontinued_on 2027-04-01 + 3 years (both alternatives taking part)

    private static Action<JsonObject> Slot2() => root =>
    {
        var list = (E.Content(root)["retention_policies"] as JsonArray)!;
        var template = list.OfType<JsonObject>().First(i => (string?)i["record_type"] == CalibrationRecord && (int?)i["clock_slot"] == 2);
        foreach (var old in list.OfType<JsonObject>().Where(i => (string?)i["record_type"] == CalibrationRecord && (int?)i["clock_slot"] == 2).ToList()) list.Remove(old);
        foreach (var (ev, years, citation) in new[] { (Retired, 5, "QA OR20 retired alternative (synthetic)"), (Discontinued, 3, "QA OR20 use-discontinued alternative (synthetic)") })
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
        await R9Calc.OkAsync(await R2Pack.PostAttributeAsync(w.Priya, tq.Id, H.UseDiscontinued, "2027-04-01", "2027-04-01", "changed", "Taken off the line (QA OR20)"),
            "Priya sets use_discontinued_on 2027-04-01");
        Now = E.At(5, 3, 10);
        var rv = (int)(await R9Calc.OkAsync(await w.Priya.GetAsync($"/api/v1/assets/{tq.Id}"), "GET the asset"))["rowVersion"]!;
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, $"/api/v1/assets/{tq.Id}/retire", new Dictionary<string, object?>
        {
            ["reasonText"] = "Probe replaced by the new logger (QA OR20)", ["children"] = null, ["rowVersion"] = rv, ["effectiveAt"] = null, ["backdateReason"] = null, ["reasonValueId"] = null,
        }), "retire the instrument");
        return new Setup(w, record);
    }

    private static void EndIs(List<string> stamps, string end, string what)
    {
        Assert.True(stamps.Count == 1, $"{what}: one retention stamp for the record: [{string.Join(", ", stamps)}]");
        Assert.True(stamps[0].StartsWith(end + "|", StringComparison.Ordinal), $"{what}: retain-until {end}, got [{string.Join(", ", stamps)}]");
    }

    // Expected red (a8e11da8): no content version of the pack is effective on the business date, so latestId is null, the declared set is empty
    // and BOTH alternatives are dropped: slot 2 has no policy and the end is not 2030-04-01 (slot 1 alone, or no end).
    [Fact] // OR20 (latest content not resolved: every content version of the pack is future-dated): all alternatives are kept; the end is 2030-04-01 (as with both declared)
    public async Task OR20_GivenNoContentVersionEffectiveYet_WhenPassRuns_ThenAlternativesKept()
    {
        var s = await SetupAsync("r16or20f");
        var n = await fx.SuperExecWithoutTriggersAsync("UPDATE platform.pack_content_version SET effective_from = DATE '2099-01-01' WHERE pack_id = @p", ("p", s.W.PackId));
        Assert.True(n >= 1, $"set-up: the copy's content versions are future-dated (rows {n})");

        await R2Pack.PassAsync(s.W.Priya, Now);

        EndIs(await H.StampsAsync(fx, s.W.Org, s.Record), EndAttribute, "unresolved latest content keeps every alternative (never shorten on missing evidence)");
    }

    // Expected red (a8e11da8): (int?)i["clock_slot"] on a JSON string throws InvalidOperationException inside the pass: the eligibility run
    // answers non-2xx (or the stamp is missing); after the fix the malformed item declares nothing and the two valid alternatives decide.
    [Fact] // OR20 (safe casts): the latest content carries one more linked_record_event item whose clock_slot is the text "two": the pass completes and the end is 2030-04-01
    public async Task OR20_GivenMalformedClockSlotInLatestContent_WhenPassRuns_ThenPassCompletesAndValidAlternativesDecide()
    {
        var s = await SetupAsync("r16or20c");
        await R5Cal.PrependAsync(fx, s.W.PackId, "retention_policies",
            $$"""{"record_type":"{{CalibrationRecord}}","anchor_kind":"linked_record_event","anchor_event":"asset.disposed","clock_slot":"two","period_value":1,"period_unit":"year"}""");

        await R2Pack.PassAsync(s.W.Priya, Now);

        EndIs(await H.StampsAsync(fx, s.W.Org, s.Record), EndAttribute, "a malformed item is skipped; the declared alternatives keep deciding");
    }
}
