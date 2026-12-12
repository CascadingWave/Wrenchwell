using System.Globalization;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R3, HCF-43 (controlled-environment areas flagged by the licensee; a round of manual readings against licensee limit sets; the pack
/// loader carries unit_code, limit_key, on_out_of_range and note_required_on_range from step content) and HCF-44 (a reading outside the
/// licensee's range needs a note, keeps the reading as "outside range" and makes ONE deduplicated follow-up; in range the note stays
/// optional). Red first: the template, the location flag, the loader keys and the note rule do not exist before R3.
/// CONTRACT: K4, K5 of HR3. The limit set is the licensee's (source pack, key hcf_environment_reading, typed by a person with its source,
/// before the order is created: the step snapshots it at creation, PEN-44-AC3). The note rule answers 422 note_required_on_range with
/// errors.note; a whitespace-only note counts as empty; nothing is stored on refusal (result still pending, no follow-up, no range_actioned).
/// CONTRACT: a loader problem for limit_key, unit_code, on_out_of_range or note_required_on_range on a step that is not a number step; the
/// problem path names the key (for example content.checklist_templates[n].steps[0].limit_key).
/// </summary>
public sealed class HealthcareR3EnvironmentTests(TestDatabase fx)
{
    private sealed record E(W W, Guid Pharmacy, Guid Fridge, Guid Wo, Guid Step);

    private async Task<E> RoundAsync(string key, bool flag = true)
    {
        var w = await WorldAsync(fx, key, At(5, 3, 8));
        var pharmacy = await RoomAsync(fx, w, "Pharmacy Prep");
        if (flag) await R9Calc.OkAsync(await R4P.FlagAsync(w.Dana, R4P.LocationsApi, pharmacy, EnvFlag, "Marked by the pharmacy lead (synthetic)"), "flag the controlled area");
        await PackLimitAsync(w, EnvLimitKey, 18.0m, 24.0m);
        var fridge = await PlainAssetAsync(fx, w, pharmacy, "Prep room sensor point");
        Now = At(5, 3, 9);
        var wo = await OrderWithAsync(fx, w, fridge, pharmacy, await PackTemplateAsync(fx, w, EnvRound), "Environment round");
        return new E(w, pharmacy, fridge, wo, await NumberStepAsync(w.Dana, wo));
    }

    private static decimal Num(JsonNode? n) => decimal.Parse(n!.ToString(), CultureInfo.InvariantCulture);

    [Fact] // HCF-43-AC1: Pharmacy Prep flagged hcf_controlled_environment by Dana; 21.5 within the licensee's 18.0 to 24.0 ("customer SOP 12") is stored with the round order, not outside range, no follow-up
    public async Task HCF43_AC1_GivenFlaggedArea_WhenReadingInRange_ThenStoredNoFollowUp()
    {
        var e = await RoundAsync("43a1");
        Assert.Equal(1L, await R4P.LiveLocationFlagsAsync(fx, e.W.Org, "location_node_id", e.Pharmacy, EnvFlag));
        var view = await R9Calc.OkAsync(await ReadingAsync(e.W.Dana, e.Wo, e.Step, "21.5", null), "record 21.5");
        Assert.False((bool?)view["outOfTolerance"] ?? true, "21.5 is in range: " + view.ToJsonString());
        var row = await StepRowAsync(fx, e.W.Org, e.Step);
        Assert.Equal(21.5m, Num(row["value_number"]));
        Assert.Equal(18.0m, Num(row["min_value"]));
        Assert.Equal(24.0m, Num(row["max_value"]));
        Assert.Equal(0L, await FollowUpsAsync(fx, e.W.Org, e.Step));
    }

    [Fact] // HCF-43-AC2 (red first): switched on, the organization's environment round step carries limit_key hcf_environment_reading, on_out_of_range follow_up_and_notify and note_required_on_range true; it ships no unit, min or max
    public async Task HCF43_AC2_GivenPackOn_WhenStepRead_ThenLoaderCarriedTheKeys()
    {
        var w = await WorldAsync(fx, "43a2");
        var step = Assert.Single(await PackStepsAsync(fx, w, EnvRound));
        Assert.Equal("number", (string?)step["step_type"]);
        Assert.Equal(EnvLimitKey, (string?)step["limit_key"]);
        Assert.Equal("follow_up_and_notify", (string?)step["on_out_of_range"]);
        Assert.True((bool?)step["note_required_on_range"] == true, "note_required_on_range is stored on the step (M261): " + step.ToJsonString());
        foreach (var k in new[] { "min_value", "max_value", "unit_id" }) Assert.True(step[k] is null || step[k]!.ToJsonString() == "null", $"no {k} ships: {step.ToJsonString()}");
    }

    [Fact] // HCF-43-AC2 (negative): a healthcare-shaped copy whose TEXT step carries limit_key is a loader problem naming the key (the number-step rule of ChecklistTemplateService)
    public async Task HCF43_AC2_GivenLimitKeyOnTextStep_WhenLoaded_ThenProblem()
    {
        var code = NewCode();
        var o = await LoadCopyAsync(code, ContentVersionR3, root => (Content(root)["checklist_templates"] as JsonArray)!.Add(new JsonObject
        {
            ["code"] = code + ".qa_text_limit", ["name"] = "QA text step with a limit key", ["kind"] = "checklist", ["citation"] = "none stated",
            ["starter"] = true, ["starter_label"] = StarterLabel,
            ["steps"] = new JsonArray(new JsonObject { ["code"] = "free_text", ["label"] = "Free text", ["step_type"] = "text", ["required"] = false, ["limit_key"] = "qa_key" }),
        }));
        Assert.True(o.Outcome != PackFileOutcome.Loaded && o.Problems.Any(p => p.Path.Contains("limit_key", StringComparison.Ordinal) || p.Message.Contains("limit_key", StringComparison.Ordinal)),
            "a text step with limit_key is refused at load, naming the key: " + R12Pack.Show(o));
    }

    [Fact] // HCF-43-AC2 (negative): an unknown unit_code on a number step is a loader problem naming unit_code
    public async Task HCF43_AC2_GivenUnknownUnitCode_WhenLoaded_ThenProblem()
    {
        var code = NewCode();
        var o = await LoadCopyAsync(code, ContentVersionR3, root => (Content(root)["checklist_templates"] as JsonArray)!.Add(new JsonObject
        {
            ["code"] = code + ".qa_unit", ["name"] = "QA number step with an unknown unit", ["kind"] = "checklist", ["citation"] = "none stated",
            ["starter"] = true, ["starter_label"] = StarterLabel,
            ["steps"] = new JsonArray(new JsonObject { ["code"] = "reading", ["label"] = "Reading", ["step_type"] = "number", ["required"] = true, ["unit_code"] = "qa_no_such_unit" }),
        }));
        Assert.True(o.Outcome != PackFileOutcome.Loaded && o.Problems.Any(p => p.Path.Contains("unit_code", StringComparison.Ordinal) || p.Message.Contains("unit_code", StringComparison.Ordinal)),
            "an unknown unit code is refused at load: " + R12Pack.Show(o));
    }

    [Fact] // HCF-43 design (the flag marks, never gates): a location NOT flagged still takes the round and the reading is stored
    public async Task HCF43_GivenUnflaggedLocation_WhenRoundRun_ThenReadingStored()
    {
        var e = await RoundAsync("43nf", flag: false);
        Assert.Equal(0L, await R4P.LiveLocationFlagsAsync(fx, e.W.Org, "location_node_id", e.Pharmacy, EnvFlag));
        await R9Calc.OkAsync(await ReadingAsync(e.W.Dana, e.Wo, e.Step, "20.0", null), "record on an unflagged area");
    }

    [Fact] // HCF-44-AC1: 27.3 with no note is 422 note_required_on_range naming the note; nothing stored, no follow-up, no range_actioned row
    public async Task HCF44_AC1_GivenOutOfRangeNoNote_WhenSaved_Then422NothingStored()
    {
        var e = await RoundAsync("44a1");
        var body = await R9Calc.RefusedAsync(await ReadingAsync(e.W.Dana, e.Wo, e.Step, "27.3", null), 422, NoteRequired, null, "27.3 without a note");
        Assert.Contains("note", (JsonNode.Parse(body)?["errors"] as JsonObject)?.Select(p => p.Key.ToLowerInvariant()) ?? [], StringComparer.Ordinal);
        await R9Calc.RefusedAsync(await ReadingAsync(e.W.Dana, e.Wo, e.Step, "27.3", "   "), 422, NoteRequired, null, "27.3 with a whitespace note");
        var row = await StepRowAsync(fx, e.W.Org, e.Step);
        Assert.True(row["value_number"] is null || row["value_number"]!.ToJsonString() == "null", "no reading stored: " + row.ToJsonString());
        Assert.True(row["result"] is null || row["result"]!.ToJsonString() == "null" || (string?)row["result"] == "pending", "the step stays pending: " + row.ToJsonString());
        Assert.Equal(0L, await FollowUpsAsync(fx, e.W.Org, e.Step));
        Assert.Equal(0L, await AuditAsync(fx, e.W, RangeActioned));
    }

    [Fact] // HCF-44-AC2: 27.3 with the note "door left open during delivery": outside range kept (not unsafe), one follow-up, one range_actioned; 27.5 again keeps one open follow-up and one range_actioned
    public async Task HCF44_AC2_GivenOutOfRangeWithNote_WhenSaved_ThenOneFollowUp()
    {
        var e = await RoundAsync("44a2");
        var view = await R9Calc.OkAsync(await ReadingAsync(e.W.Dana, e.Wo, e.Step, "27.3", "door left open during delivery"), "27.3 with a note");
        Assert.True((bool?)view["outOfTolerance"] == true, "outside range: " + view.ToJsonString());
        var text = view.ToJsonString();
        foreach (var bad in new[] { "unsafe", "failed safety", "not safe" }) Assert.DoesNotContain(bad, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await FollowUpsAsync(fx, e.W.Org, e.Step));
        Assert.Equal(1L, await AuditAsync(fx, e.W, RangeActioned, e.Step));
        await R9Calc.OkAsync(await ReadingAsync(e.W.Dana, e.Wo, e.Step, "27.5", "still warm after the delivery"), "27.5 again");
        Assert.Equal(1L, await FollowUpsAsync(fx, e.W.Org, e.Step));
        Assert.Equal(1L, await AuditAsync(fx, e.W, RangeActioned, e.Step));
        Assert.Equal(27.5m, Num((await StepRowAsync(fx, e.W.Org, e.Step))["value_number"]));
    }

    [Fact] // HCF-44-AC3 (negative control): 21.0 with an empty note is accepted: no flag, no order
    public async Task HCF44_AC3_GivenInRangeEmptyNote_WhenSaved_ThenAccepted()
    {
        var e = await RoundAsync("44a3");
        var view = await R9Calc.OkAsync(await ReadingAsync(e.W.Dana, e.Wo, e.Step, "21.0", string.Empty), "21.0 with an empty note");
        Assert.False((bool?)view["outOfTolerance"] ?? true);
        Assert.Equal(0L, await FollowUpsAsync(fx, e.W.Org, e.Step));
        Assert.Equal(0L, await AuditAsync(fx, e.W, RangeActioned));
    }

    [Fact] // HCF-44 boundaries: 18.0 and 24.0 are in range (inclusive) and need no note; 24.1 needs one
    public async Task HCF44_GivenBoundaries_WhenSaved_ThenInclusive()
    {
        var e = await RoundAsync("44bd");
        await R9Calc.OkAsync(await ReadingAsync(e.W.Dana, e.Wo, e.Step, "24.0", null), "24.0 no note");
        await R9Calc.OkAsync(await ReadingAsync(e.W.Dana, e.Wo, e.Step, "18.0", null), "18.0 no note");
        await R9Calc.RefusedAsync(await ReadingAsync(e.W.Dana, e.Wo, e.Step, "24.1", null), 422, NoteRequired, null, "24.1 without a note");
        await R9Calc.RefusedAsync(await ReadingAsync(e.W.Dana, e.Wo, e.Step, "17.9", null), 422, NoteRequired, null, "17.9 without a note");
    }

    [Fact] // HCF-44 replay: one operation id sent five times with 27.3 and a note: one follow-up, one range_actioned row
    public async Task HCF44_GivenReplay_WhenSentFiveTimes_ThenOneEffect()
    {
        var e = await RoundAsync("44rp");
        var op = Guid.NewGuid().ToString();
        // QA alignment (disclosed): the row version is read ONCE, so the five bodies are identical (a re-read version after the first send makes a
        // different body, which the built idempotency rule answers 422 "already used for a different request")
        var rv = await Wrenchwell.Tests.Integration.Run3.R4aQa.StepRvAsync(e.W.Dana, e.Wo, e.Step);
        for (var i = 0; i < 5; i++)
        {
            var res = await Wrenchwell.Tests.Integration.Run3.R4aQa.RecordAsync(e.W.Dana, e.Wo, e.Step, "done", value: "27.3", note: "door left open during delivery", rowVersion: rv, op: op);
            Assert.True(res.IsSuccessStatusCode, $"send {i + 1}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        }

        Assert.Equal(1L, await FollowUpsAsync(fx, e.W.Org, e.Step));
        Assert.Equal(1L, await AuditAsync(fx, e.W, RangeActioned, e.Step));
    }

    [Fact] // HCF-44 regression control: a licensee number step WITHOUT note_required_on_range keeps the built behaviour (out of range with no note is accepted)
    public async Task HCF44_GivenStepWithoutNoteRule_WhenOutOfRangeNoNote_ThenAcceptedAsBuilt()
    {
        var w = await WorldAsync(fx, "44reg", At(5, 3, 8));
        var room = await RoomAsync(fx, w, "Store room");
        var asset = await PlainAssetAsync(fx, w, room, "Store room point");
        var (degC, _) = await R6Q.UnitsAsync(fx, w.X); // QA self-correction: a licensee number step needs its unit to publish
        var (template, _) = await Wrenchwell.Tests.Integration.Run3.R4aQa.PublishedAsync(w.Dana, Wrenchwell.Tests.Integration.Run3.R4aQa.Unique("Store room temperature"),
            [Wrenchwell.Tests.Integration.Run3.R4aQa.Step("number", "Store temperature", unit: degC, min: 15m, max: 25m)]);
        var wo = await OrderWithAsync(fx, w, asset, room, template, "Store room round");
        var step = await NumberStepAsync(w.Dana, wo);
        var view = await R9Calc.OkAsync(await ReadingAsync(w.Dana, wo, step, "30", null), "30 without a note on a licensee step");
        Assert.True((bool?)view["outOfTolerance"] == true);
    }
}
