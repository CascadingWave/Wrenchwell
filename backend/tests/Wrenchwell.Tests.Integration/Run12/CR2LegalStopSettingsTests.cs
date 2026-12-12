using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run12.R12Pack;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 self-close review round 2 (QA32, red first; head 832b2ab0): code_review_r2_832b2ab0.json finding 1 under the Developer
/// disposition CR2-1 (F1063 extension). Re-read on disk at the head: PackLegalStops.Permits (PackLegalStops.cs:37-59) compares, for a legally
/// required permit template present in both versions, legally_required, version.min_wait_minutes, max_duration_minutes, early_close and
/// cancel_signer_role ONLY; version.min_wait_condition, anchor_field, offline_start_allowed and duration_required are never read, so a later
/// content version may make the minimum wait conditional, move its anchor, allow an offline start or drop the planner's duration and still load.
/// QA contract (each lives here once; the Developer honours it or raises it):
/// QA decision on "adding or widening the condition": the minimum wait must still apply at least wherever it applied before. A condition added
/// where the previous version had none, a condition on another field_key, an equals/in set that no longer contains every value of the previous
/// set, are weakenings (refused); dropping the condition (the wait then always applies) or adding values to the in-list (the wait applies in
/// more cases) are tightenings (loaded). Any change of anchor_field (moved or dropped) is a weakening (it moves when the wait starts).
/// L1a. (red) v1 of hot_work_covered (fixture permits_r2, legally required) without min_wait_condition; v2 adds the fixture's condition -> refused
///      pack_legal_stop_weakened naming min_wait_condition; no second content version.
/// L1b. (red) v2 narrows the condition's in-list to one of its two values -> refused naming min_wait_condition.
/// L1c. (red) v2 moves the condition to another field (area_inspected) -> refused naming min_wait_condition.
/// L1d. (guard, tightening) v2 drops the condition -> loads (2 content versions).
/// L1e. (guard, tightening) v2 adds a third value to the in-list -> loads.
/// L2a. (red) v2 moves anchor_field to a new datetime post_sign field fire_watch_ended_at -> refused naming anchor_field.
/// L2b. (red) v2 drops anchor_field -> refused naming anchor_field.
/// L3a. (red) v2 of cse_entry (legally required, offline_start_allowed false) turns offline_start_allowed on (staleness 30) -> refused naming
///      offline_start_allowed.
/// L3b. (guard, tightening) v1 of cse_entry with offline_start_allowed on (staleness 30); v2 turns it off -> loads.
/// L4a. (red) v2 of cse_entry (duration_required true) turns duration_required off -> refused naming duration_required.
/// L4b. (guard, tightening) v2 of hot_work_covered (duration_required false) turns it on -> loads.
/// L5.  (guard, sibling) hot_work_internal (legally_required false) takes every change above in one v2 -> loads (only legally required
///      templates are held).
/// Cross-organization: n/a (platform content: the loader writes the catalog, which has no organization).
/// Synthetic data only; fresh pack codes per test (R12Pack L2).
/// </summary>
public sealed class CR2LegalStopSettingsTests(TestDatabase fx)
{
    private static JsonObject Content(JsonObject root) => (JsonObject)root["content"]!;

    private static JsonObject Template(JsonObject root, string code) =>
        Content(root)["permit_templates"]!.AsArray().OfType<JsonObject>().Single(t => (string?)t["code"] == code);

    private static JsonObject V(JsonObject root, string code) => (JsonObject)Template(root, code)["version"]!;

    private static JsonObject Condition(string key, params string[] values) =>
        new() { ["field_key"] = key, ["in"] = new JsonArray([.. values.Select(v => (JsonNode?)JsonValue.Create(v))]) };

    private static Func<string, string> Version(string version, string effectiveFrom, Action<JsonObject>? change = null) => text =>
    {
        var root = (JsonNode.Parse(text) as JsonObject)!;
        var c = Content(root);
        c["version"] = version;
        c["effectiveFrom"] = effectiveFrom;
        c["releasedOn"] = effectiveFrom;
        c["summary"] = $"QA32 CR2 fixture version {version}";
        change?.Invoke(root);
        return root.ToJsonString();
    };

    private static Func<string, string> V2(Action<JsonObject> change) => Version("2", "2027-02-01", change);

    private const string Basis1 = R12Prm.Combustibles;
    private const string Basis2 = "Openings in walls or floors";

    private async Task<string> LoadedV1Async(Action<JsonObject>? change = null)
    {
        var pack = NewCode();
        var o = await LoadAsync(R12Prm.Fixture, pack, change: change is null ? null : Version("1", "2027-01-01", change));
        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"v1 of {R12Prm.Fixture} for {pack} loads (set-up premise): {Show(o)}");
        return pack;
    }

    private async Task RefusedAsync(string pack, Action<JsonObject> change, string setting, string what)
    {
        var o = await LoadAsync(R12Prm.Fixture, pack, change: V2(change));
        var all = (o.Code ?? string.Empty) + " " + string.Join(" | ", o.Problems.Select(p => $"{p.Path} {p.Message}"));
        Assert.True(o.Outcome == PackFileOutcome.Refused, $"{what}: the loader refuses a version that weakens a legal stop setting (CR2-1), got {Show(o)}");
        Assert.True(all.Contains(PackLegalStopCode, StringComparison.Ordinal), $"{what}: the refusal is {PackLegalStopCode}: {all}");
        Assert.True(all.Contains(setting, StringComparison.Ordinal), $"{what}: the refusal names the setting {setting}: {all}");
        Assert.Equal(1L, await ContentVersionsAsync(fx, pack));
    }

    private async Task LoadsAsync(string pack, Action<JsonObject> change, string what)
    {
        var o = await LoadAsync(R12Prm.Fixture, pack, change: V2(change));
        Assert.True(o.Outcome == PackFileOutcome.Loaded, $"{what}: a tightening (or a template that is not legally required) loads: {Show(o)}");
        Assert.Equal(2L, await ContentVersionsAsync(fx, pack));
    }

    private const string PackLegalStopCode = "pack_legal_stop_weakened";

    // ================================================================================= min_wait_condition

    [Fact] // L1a (red): a condition added to the legally required hot_work_covered -> refused naming min_wait_condition (today loads)
    public async Task CR2_1_GivenLegallyRequiredPermit_WhenConditionAdded_ThenRefusedNamingSetting()
    {
        var pack = await LoadedV1Async(r => V(r, R12Prm.HotCovered).Remove("min_wait_condition"));
        await RefusedAsync(pack, r => V(r, R12Prm.HotCovered)["min_wait_condition"] = Condition("fire_watch_basis", Basis1, Basis2), "min_wait_condition", "L1a");
    }

    [Fact] // L1b (red): the in-list narrowed to one value -> refused naming min_wait_condition (today loads)
    public async Task CR2_1_GivenLegallyRequiredPermit_WhenConditionNarrowed_ThenRefusedNamingSetting()
    {
        var pack = await LoadedV1Async();
        await RefusedAsync(pack, r => V(r, R12Prm.HotCovered)["min_wait_condition"] = Condition("fire_watch_basis", Basis1), "min_wait_condition", "L1b");
    }

    [Fact] // L1c (red): the condition moved to another field -> refused naming min_wait_condition (today loads)
    public async Task CR2_1_GivenLegallyRequiredPermit_WhenConditionOnOtherField_ThenRefusedNamingSetting()
    {
        var pack = await LoadedV1Async();
        await RefusedAsync(pack, r => V(r, R12Prm.HotCovered)["min_wait_condition"] = Condition("area_inspected", Basis1, Basis2), "min_wait_condition", "L1c");
    }

    [Fact] // L1d (guard, tightening): the condition dropped (the wait always applies) -> loads
    public async Task CR2_1_Tightening_GivenLegallyRequiredPermit_WhenConditionDropped_ThenLoaded()
    {
        var pack = await LoadedV1Async();
        await LoadsAsync(pack, r => V(r, R12Prm.HotCovered).Remove("min_wait_condition"), "L1d");
    }

    [Fact] // L1e (guard, tightening): a value added to the in-list (the wait applies in more cases) -> loads
    public async Task CR2_1_Tightening_GivenLegallyRequiredPermit_WhenConditionValueAdded_ThenLoaded()
    {
        var pack = await LoadedV1Async();
        await LoadsAsync(pack, r => V(r, R12Prm.HotCovered)["min_wait_condition"] = Condition("fire_watch_basis", Basis1, Basis2, "Hot surfaces nearby (QA32)"), "L1e");
    }

    // ================================================================================= anchor_field

    private static void AddEndedField(JsonObject r, string code) =>
        ((JsonArray)V(r, code)["fields"]!).Add(new JsonObject
        {
            ["key"] = "fire_watch_ended_at", ["label"] = "Fire watch ended at", ["type"] = "datetime", ["required"] = false, ["post_sign"] = true,
            ["starter"] = true, ["starter_label"] = R12Prm.Marker,
        });

    [Fact] // L2a (red): the anchor moved to another datetime post_sign field -> refused naming anchor_field (today loads)
    public async Task CR2_1_GivenLegallyRequiredPermit_WhenAnchorMoved_ThenRefusedNamingSetting()
    {
        var pack = await LoadedV1Async();
        await RefusedAsync(pack, r =>
        {
            AddEndedField(r, R12Prm.HotCovered);
            V(r, R12Prm.HotCovered)["anchor_field"] = "fire_watch_ended_at";
        }, "anchor_field", "L2a");
    }

    [Fact] // L2b (red): the anchor dropped -> refused naming anchor_field (today loads)
    public async Task CR2_1_GivenLegallyRequiredPermit_WhenAnchorDropped_ThenRefusedNamingSetting()
    {
        var pack = await LoadedV1Async();
        await RefusedAsync(pack, r => V(r, R12Prm.HotCovered).Remove("anchor_field"), "anchor_field", "L2b");
    }

    // ================================================================================= offline_start_allowed

    private static void OfflineOn(JsonObject r, string code)
    {
        V(r, code)["offline_start_allowed"] = true;
        V(r, code)["offline_staleness_minutes"] = 30;
    }

    [Fact] // L3a (red): offline start turned on for the legally required cse_entry -> refused naming offline_start_allowed (today loads)
    public async Task CR2_1_GivenLegallyRequiredPermit_WhenOfflineStartTurnedOn_ThenRefusedNamingSetting()
    {
        var pack = await LoadedV1Async();
        await RefusedAsync(pack, r => OfflineOn(r, R12Prm.Cse), "offline_start_allowed", "L3a");
    }

    [Fact] // L3b (guard, tightening): offline start on in v1, off in v2 -> loads
    public async Task CR2_1_Tightening_GivenOfflineStartOn_WhenTurnedOff_ThenLoaded()
    {
        var pack = await LoadedV1Async(r => OfflineOn(r, R12Prm.Cse));
        await LoadsAsync(pack, r =>
        {
            V(r, R12Prm.Cse)["offline_start_allowed"] = false;
            V(r, R12Prm.Cse).Remove("offline_staleness_minutes");
        }, "L3b");
    }

    // ================================================================================= duration_required

    [Fact] // L4a (red): duration_required turned off for cse_entry -> refused naming duration_required (today loads)
    public async Task CR2_1_GivenLegallyRequiredPermit_WhenDurationRequiredDropped_ThenRefusedNamingSetting()
    {
        var pack = await LoadedV1Async();
        await RefusedAsync(pack, r => V(r, R12Prm.Cse)["duration_required"] = false, "duration_required", "L4a");
    }

    [Fact] // L4b (guard, tightening): duration_required turned on for hot_work_covered -> loads
    public async Task CR2_1_Tightening_GivenDurationNotRequired_WhenTurnedOn_ThenLoaded()
    {
        var pack = await LoadedV1Async();
        await LoadsAsync(pack, r => V(r, R12Prm.HotCovered)["duration_required"] = true, "L4b");
    }

    // ================================================================================= sibling: not legally required

    [Fact] // L5 (guard, sibling): hot_work_internal (not legally required) takes every weakening in one v2 -> loads
    public async Task CR2_1_Sibling_GivenNotLegallyRequiredPermit_WhenSettingsWeakened_ThenLoaded()
    {
        var pack = await LoadedV1Async();
        Assert.False((bool?)Template((JsonNode.Parse(Fill(Fixture(R12Prm.Fixture), pack)) as JsonObject)!, R12Prm.HotInternal)["legally_required"] ?? false); // premise
        await LoadsAsync(pack, r =>
        {
            V(r, R12Prm.HotInternal)["min_wait_condition"] = Condition("fire_watch_basis", Basis1);
            AddEndedField(r, R12Prm.HotInternal);
            V(r, R12Prm.HotInternal)["anchor_field"] = "fire_watch_ended_at";
            OfflineOn(r, R12Prm.HotInternal);
        }, "L5");
    }
}
