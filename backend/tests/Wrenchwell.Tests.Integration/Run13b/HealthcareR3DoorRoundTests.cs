using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R3, HCF-31 (door checklist as pack content; licensee-built rounds). Red first: the template hcf.door_round does not exist before R3.
/// REUSE pinned elsewhere (not re-pinned here): the route cap route_stop_max 100 + 1 refused 422 on stops (Run 4 InspectionRouteTests K82,
/// SA-17: doors over 100 = several routes), one route order per cycle with a result per stop and the deduplicated follow-up of a failed stop
/// (PMS-24-AC1, AC4). The "no shipped interval" half of HCF-31-AC3 is structural (Run13bRoundR3Tests).
/// CONTRACT: K4 of HR3 (steps by pack_step_code in order positive_latching_hardware_present, no_roller_latch, photo, note,
/// licensee_definition; check, check, photo, text, text; required true, true, false, false, false; on_fail follow_up on the two checks; the
/// definition step labelled "Your definition of positive latching (typed by your organization)", no help text, never pre-filled).
/// </summary>
public sealed class HealthcareR3DoorRoundTests(TestDatabase fx)
{
    [Fact] // HCF-31-AC1: switched on, the organization's hcf.door_round template is published (kind inspection) with the two pass or fail items, a photo, a note and an empty definition text step; nothing is scheduled
    public async Task HCF31_AC1_GivenPackOn_WhenTemplateRead_ThenShape()
    {
        var w = await WorldAsync(fx, "31a1");
        var template = await PackTemplateAsync(fx, w, DoorRound);
        Assert.Equal("inspection", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT kind FROM app.checklist_template WHERE id = @t", ("t", template))));
        var steps = await PackStepsAsync(fx, w, DoorRound);
        Assert.Equal(DoorSteps, steps.Select(s => (string?)s["pack_step_code"]).ToArray());
        Assert.Equal(new[] { "check", "check", "photo", "text", "text" }, steps.Select(s => (string?)s["step_type"]).ToArray());
        Assert.Equal(new bool?[] { true, true, false, false, false }, steps.Select(s => (bool?)s["required"]).ToArray());
        Assert.Equal("follow_up", (string?)steps[0]["on_fail"]);
        Assert.Equal("follow_up", (string?)steps[1]["on_fail"]);
        var definition = steps[4];
        Assert.Contains("Your definition of positive latching", (string?)definition["label"] ?? string.Empty, StringComparison.Ordinal);
        Assert.True(definition["help_text"] is null || definition["help_text"]!.ToJsonString() == "null", "the definition step is never pre-filled: " + definition.ToJsonString());
        foreach (var s in steps)
        {
            var label = (string?)s["label"] ?? string.Empty;
            Assert.DoesNotMatch(new System.Text.RegularExpressions.Regex(@"\b482\.\d+|NFPA\s*\d+", System.Text.RegularExpressions.RegexOptions.IgnoreCase), label);
            NoClaim(label, "door round step label");
        }

        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pm_schedule")); // no PM, route or frequency ships (HR19)
    }

    [Fact] // HCF-31-AC2: on a door round order for flagged door D-114 the technician fails "no roller latch" and passes the latching item: the follow-up saved twice with one operation id makes ONE linked follow-up order; the order keeps both results
    public async Task HCF31_AC2_GivenFailedDoorItem_WhenFollowUpSavedTwice_ThenOneLinkedOrder()
    {
        var w = await WorldAsync(fx, "31a2");
        var d114 = await DoorIdAsync(fx, w, "D-114");
        await FlagOkAsync(w.Dana, d114, Corridor);
        var wo = await OrderWithAsync(fx, w, d114, await LocationOfAsync(fx, w, d114), await PackTemplateAsync(fx, w, DoorRound));
        var latching = await StepOfAsync(fx, w, wo, DoorRound, "positive_latching_hardware_present");
        var roller = await StepOfAsync(fx, w, wo, DoorRound, "no_roller_latch");
        await R4aQa.RecordOkAsync(w.Dana, wo, latching, "passed");
        await R4aQa.RecordOkAsync(w.Dana, wo, roller, "failed", note: "Roller latch found on the stairwell door (synthetic)");
        var op = Guid.NewGuid().ToString();
        var first = await R4aQa.FollowUpOkAsync(w.Dana, wo, roller, op: op);
        var second = await R4aQa.FollowUpOkAsync(w.Dana, wo, roller, op: op);
        Assert.Equal(first, second);
        Assert.Equal(1L, await FollowUpsAsync(fx, w.Org, roller));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order_asset WHERE work_order_id = @w AND asset_id = @a", ("w", first), ("a", d114)));
        var results = (await R4aQa.StepsAsync(w.Dana, wo)).Where(s => s["result"] is JsonValue).Select(s => (string?)s["result"]).ToList();
        Assert.Contains("passed", results);
        Assert.Contains("failed", results);
    }

    [Fact] // HCF-31-AC2 (negative control): a door round where both items pass offers no follow-up and makes no order
    public async Task HCF31_AC2_GivenAllPass_WhenRecorded_ThenNoFollowUp()
    {
        var w = await WorldAsync(fx, "31a2n");
        var d = await DoorIdAsync(fx, w, "D-115");
        var wo = await OrderWithAsync(fx, w, d, await LocationOfAsync(fx, w, d), await PackTemplateAsync(fx, w, DoorRound));
        foreach (var code in new[] { "positive_latching_hardware_present", "no_roller_latch" })
            await R4aQa.RecordOkAsync(w.Dana, wo, await StepOfAsync(fx, w, wo, DoorRound, code), "passed");
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order_origin_step WHERE parent_work_order_id = @w", ("w", wo)));
    }

    [Fact] // HCF-31-AC4 (cross-org): Nadia (Bravo) putting Alpha's door D-901 on a Bravo order gets exactly the answer of an unknown asset id; nothing is created in Alpha
    public async Task HCF31_AC4_GivenBravo_WhenAlphaDoorOnOrder_ThenSameAsUnknown()
    {
        var w = await WorldAsync(fx, "31a4");
        var d901 = await DoorIdAsync(fx, w, "D-901");
        var b = await BravoWorldAsync(fx, "31a4");
        var room = await RoomAsync(fx, b, "Bravo corridor");
        async Task<HttpResponseMessage> OrderAsync(Guid asset) => await R9Calc.OpPostAsync(b.Dana, WorkOrders, new Dictionary<string, object?>
        {
            ["id"] = null, ["title"] = "Door round " + Hex(3), ["description"] = "Synthetic QA order (Run 13b R3)",
            ["typeId"] = await fx.ListValueAsync(b.Org, "Work order type", "corrective"), ["priorityId"] = await fx.ListValueAsync(b.Org, "Work order priority", "routine"),
            ["locationId"] = room, ["assetIds"] = new[] { asset }, ["dueDate"] = null, ["estimatedHours"] = null, ["estimatedCost"] = null, ["contactUserId"] = null,
            ["plannedWork"] = null, ["occurredAt"] = null, ["lateReason"] = null,
        });
        var random = Guid.CreateVersion7();
        var unknown = await OrderAsync(random);
        var foreign = await OrderAsync(d901);
        Assert.Equal(unknown.StatusCode, foreign.StatusCode);
        Assert.False(foreign.IsSuccessStatusCode, "a foreign door is refused");
        static string Clean(string body, Guid id) =>
            System.Text.RegularExpressions.Regex.Replace(body, "\"traceId\":\"[^\"]*\"", string.Empty).Replace(id.ToString(), "X", StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Clean(await unknown.Content.ReadAsStringAsync(), random), Clean(await foreign.Content.ReadAsStringAsync(), d901));
        Assert.Equal(0L, await OrdersOnAsync(fx, w.Org, d901));
    }
}
