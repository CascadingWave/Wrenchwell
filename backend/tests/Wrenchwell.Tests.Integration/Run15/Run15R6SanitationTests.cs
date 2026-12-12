using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15f;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R6, sanitation and facility repairs (FDA-17 sanitation PMs with no shipped frequency, FDA-18 the sanitation record shell, FDA-21 the
/// food-safety relevance tag and its report), red first. Contract: R15f F1, F2, F7; R15e E1, E5, E8. The shipped structure (no interval,
/// frequency, hard maximum or tolerance key) is pinned by Run15RoundR6Tests; here only behaviour. Synthetic data only; fixed dates (2027).
/// </summary>
public sealed class Run15R6SanitationTests(TestDatabase fx)
{
    // ============================================================================ FDA-17

    [Fact] // FDA-17-AC1: the switch-on provisions the work order type Sanitation (food_sanitation, routine, not regulated); a Sanitation PM saved with no trigger is 422 asking for one (nothing pre-filled), with Priya's own calendar trigger it saves with exactly her interval
    public async Task FDA17_AC1_GivenSanitationType_WhenPmSavedWithoutThenWithTrigger_Then422ThenHerInterval()
    {
        var w = await E.WorldAsync(fx, "r6-17a1");
        var setting = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c,
            "SELECT closeout_level || '|' || type_value_id::text FROM app.work_order_type_setting WHERE to_jsonb(work_order_type_setting) ->> 'pack_item_code' = @c", ("c", SanitationType)));
        Assert.True(setting.Count == 1, $"FDA-17 (spec 3.1): the switch-on provisioned the work order type {SanitationType} once, found {setting.Count}");
        Assert.StartsWith("routine|", setting[0], StringComparison.Ordinal);
        var type = Guid.Parse(setting[0].Split('|')[1]);
        var cv3 = await E.AssetAsync(fx, w, "Conveyor", "CV-3");
        var input = await PmInputAsync(fx, w, await JobPlanAsync(w, "Sanitation round"), [cv3.Id], null, "CV-3 sanitation", typeId: type);
        input["triggers"] = new List<Dictionary<string, object?>>();
        await R9Calc.RefusedAsync(await CreatePmAsync(w.Priya, input), 422, null, "trigger", "a Sanitation PM with no trigger");

        input["triggers"] = new List<Dictionary<string, object?>> { R2Pm.Trigger(R2Pm.Cal(3, "days", "fixed", new DateOnly(2027, 3, 3))) };
        var pm = R9Calc.Id(await R9Calc.OkAsync(await CreatePmAsync(w.Priya, input), "a Sanitation PM with her trigger"));
        var trigger = R1b.Items(await R2Pm.ViewAsync(w.Priya, pm), "triggers").Single();
        Assert.Equal("3|days", R9Calc.S(trigger["calendar"], "intervalN") + "|" + R9Calc.S(trigger["calendar"], "intervalUnit"));
    }

    [Fact] // FDA-17-AC2 (negative): a regulated Sanitation PM for CV-3 without a citation, then without an effective date, is 422 naming the field and stores nothing; with hard maximum 7 days, citation "customer procedure SOP-CLEAN-12" and effective date 2027-01-04 it saves and shows the text
    public async Task FDA17_AC2_GivenRegulatedSanitationPm_WhenIncompleteThenComplete_Then422ThenShown()
    {
        var w = await E.WorldAsync(fx, "r6-17a2");
        var cv3 = await E.AssetAsync(fx, w, "Conveyor", "CV-3");
        var input = await PmInputAsync(fx, w, await JobPlanAsync(w, "Sanitation round"), [cv3.Id], null, "CV-3 regulated sanitation",
            typeId: await fx.ListValueAsync(w.Org, "Work order type", SanitationType));
        input["triggers"] = new List<Dictionary<string, object?>> { R2Pm.Trigger(R2Pm.Cal(5, "days", "fixed", new DateOnly(2027, 3, 3))) };
        input["regulated"] = true;
        input["hardMaxValue"] = 7;
        input["hardMaxUnit"] = "days";
        input["intervalEffectiveDate"] = "2027-01-04";
        var before = await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pm_schedule");
        await R9Calc.RefusedAsync(await CreatePmAsync(w.Priya, input), 422, null, "sourceCitation", "no citation");
        input["sourceCitation"] = "customer procedure SOP-CLEAN-12";
        input["intervalEffectiveDate"] = null;
        await R9Calc.RefusedAsync(await CreatePmAsync(w.Priya, input), 422, null, "intervalEffectiveDate", "no effective date");
        Assert.Equal(before, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.pm_schedule"));

        input["intervalEffectiveDate"] = "2027-01-04";
        var pm = R9Calc.Id(await R9Calc.OkAsync(await CreatePmAsync(w.Priya, input), "the complete regulated Sanitation PM"));
        var view = await R2Pm.ViewAsync(w.Priya, pm);
        Assert.Equal("7|days|customer procedure SOP-CLEAN-12", R9Calc.S(view, "hardMaxValue") + "|" + R9Calc.S(view, "hardMaxUnit") + "|" + R9Calc.S(view, "sourceCitation"));
        Assert.Equal(await fx.ListValueAsync(w.Org, "Work order type", SanitationType), R9Calc.G(view, "workOrderTypeId"));
    }

    [Fact] // FDA-17-AC3 (replay and isolation with a control): the Sanitation PM create sent three times with one id gives one PM; Nadia and Ravi get the unknown-id 404 body; control: Priya reads it (200)
    public async Task FDA17_AC3_GivenReplayedCreate_WhenReadByOthers_ThenOnePmAnd404()
    {
        var w = await E.WorldAsync(fx, "r6-17a3");
        var cv3 = await E.AssetAsync(fx, w, "Conveyor", "CV-3");
        var input = await PmInputAsync(fx, w, await JobPlanAsync(w, "Sanitation round"), [cv3.Id], null, "OP-171 sanitation",
            typeId: await fx.ListValueAsync(w.Org, "Work order type", SanitationType));
        var id = Guid.CreateVersion7();
        for (var i = 0; i < 3; i++) await R2Pm.CreateAsync(w.Priya, input, id);
        Assert.Equal(1L, await R2Pm.PmRowsAsync(fx, w.Org, id));
        var nadia = await E.BravoAsync(fx, "r6-17a3");
        await E.SameNotFoundAsync(() => nadia.Priya.GetAsync($"{Pm}/{Guid.CreateVersion7()}"), () => nadia.Priya.GetAsync($"{Pm}/{id}"), "Nadia reads the PM");
        await R9Calc.OkAsync(await R2Pm.GetAsync(w.Priya, id), "control: Priya reads the PM");
    }

    // ============================================================================ FDA-18

    private static JsonObject StepOfType(JsonObject template, string type) =>
        Steps(template).FirstOrDefault(s => (string?)s["step_type"] == type) ?? throw new Xunit.Sdk.XunitException($"the sanitation shell has a {type} step");

    private async Task<(E.W W, Guid Wo, R6Q.AssetRef Cv3)> SanitationOrderAsync(string key)
    {
        var w = await E.WorldAsync(fx, key);
        var cv3 = await E.AssetAsync(fx, w, "Conveyor", "CV-3");
        var body = R4aQa.With(await R6Q.OrderBodyAsync(fx, w.X, [cv3], type: SanitationType, title: "WO-2101 sanitation (R15 R6 QA)"), await E.TemplateIdAsync(fx, w, SanitationTemplate));
        var wo = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, WorkOrders, body), "create WO-2101 with the sanitation record"));
        await R6Q.StartAsync(w.Priya, wo);
        return (w, wo, cv3);
    }

    [Fact] // FDA-18-AC1: the sanitation record shell is kind inspection, empty_allowed, starter, with check / pick_list (no shipped choices) / number (no unit) steps; WO-2101 (type Sanitation) completed with the agent step empty is 409 closeout_missing naming it and stores nothing
    public async Task FDA18_AC1_GivenSanitationRecord_WhenCompletedWithAgentEmpty_Then409NamingAgent()
    {
        var item = SanitationItem();
        Assert.Equal("inspection", (string?)item["kind"]);
        Assert.True((bool?)item["empty_allowed"] == true && (bool?)item["starter"] == true, "an empty_allowed starter shell");
        var agent = StepOfType(item, "pick_list");
        Assert.Empty(agent["choices"] as JsonArray ?? []);
        Assert.All(Steps(item).Where(s => (string?)s["step_type"] == "number"), s => Assert.True(s["unit"] is null, "no unit shipped on " + (string?)s["label"]));

        var (w, wo, _) = await SanitationOrderAsync("r6-18a1");
        // Run 15 R6 (Developer F1688): completing an inspection-kind template answers 409 inspection_incomplete naming the step (existing core)
        var refused = await R9Calc.RefusedAsync(await E.CompleteAsync(w.Dana, wo), 409, "inspection_incomplete", null, "complete WO-2101 with the agent empty");
        Assert.Contains((string)agent["label"]!, refused, StringComparison.Ordinal);
        Assert.NotEqual("completed", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_order WHERE id = @w", ("w", wo))));
    }

    [Fact] // FDA-18-AC2: at 14:10 Dana records the concentration step for work finished at 13:00 (late margin 15 minutes): without a late reason 422 and nothing stored; with "Phone offline in washdown" the value, occurred-at 13:00, late_entry true and the reason are stored
    public async Task FDA18_AC2_GivenLateConcentration_WhenRecordedWithoutThenWithReason_Then422ThenStoredLate()
    {
        var (w, wo, _) = await SanitationOrderAsync("r6-18a2");
        Now = E.At(3, 2, 14, 10);
        var label = (string)StepOfType(SanitationItem(), "number")["label"]!;
        var step = await R4aQa.StepIdAsync(w.Dana, wo, label);
        // Run 15 R6 (Developer F1690): the shell's number step has no unit (F1687), so Dana sends the unit with the reading
        var refused = await RecordWithUnitAsync(w.Dana, wo, step, "200", "ppm", E.At(3, 2, 13), null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        // Run 15 R6 (Developer F1688): a pending step's result column stores 'pending' (existing core), not NULL
        Assert.Equal("pending", R9Calc.S(await R6Q.StepDbRowAsync(fx, w.Org, step), "result"));

        await R9Calc.OkAsync(await RecordWithUnitAsync(w.Dana, wo, step, "200", "ppm", E.At(3, 2, 13), "Phone offline in washdown"), "record with the late reason");
        var row = await R6Q.StepDbRowAsync(fx, w.Org, step);
        Assert.Equal("true", R9Calc.S(row, "late_entry"));
        Assert.Equal("Phone offline in washdown", R9Calc.S(row, "late_reason"));
        Assert.Equal("ppm", R9Calc.S(row, "unit")); // Run 15 R6 (Developer F1690): the unit given with the reading is stored on the work order step
    }

    /// <summary>Run 15 R6 (Developer F1690): a number reading with the unit sent beside it (R4aQa.RecordAsync has no unit parameter).</summary>
    private static async Task<HttpResponseMessage> RecordWithUnitAsync(ApiClient c, Guid wo, Guid step, string value, string? unit, DateTimeOffset? occurredAt, string? lateReason)
    {
        var rv = await R4aQa.StepRvAsync(c, wo, step);
        var body = new { result = "done", value, choiceValue = (string?)null, photoIds = Array.Empty<Guid>(), note = (string?)null, skipReason = (string?)null, occurredAt, lateReason, rowVersion = rv, unit };
        return await R4aQa.WithOpAsync(c, Guid.CreateVersion7().ToString(), () => c.PutAsync($"{R4aQa.Base}/{wo}/steps/{step}", body));
    }

    [Fact] // Run 15 R6 (Developer F1690): a done reading on the shell's unitless number step with no unit in the request is 422 number_unit_required with the readable message, and nothing is stored (never the database check's 409)
    public async Task FDA18_F1690_GivenUnitlessNumberStep_WhenRecordedWithoutUnit_Then422NumberUnitRequired()
    {
        var (w, wo, _) = await SanitationOrderAsync("r6-18u");
        var label = (string)StepOfType(SanitationItem(), "number")["label"]!;
        var step = await R4aQa.StepIdAsync(w.Dana, wo, label);
        await R9Calc.RefusedAsync(await RecordWithUnitAsync(w.Dana, wo, step, "200", null, null, null), 422, "number_unit_required",
            "Enter the unit for this reading; the checklist step has none.", "a reading with no unit on a step with none");
        var row = await R6Q.StepDbRowAsync(fx, w.Org, step);
        Assert.Equal("pending", R9Calc.S(row, "result"));
        Assert.True(row["unit"] is null, "no unit stored for the refused reading");
    }

    [Fact] // FDA-18-AC4 (isolation with a control): Nadia and Ravi get the unknown-id 404 body on WO-2101's steps; control: Dana at Plant 1 reads them (200)
    public async Task FDA18_AC4_GivenOtherOrgAndSite_WhenReadingTheRecord_Then404AndControl()
    {
        var (w, wo, _) = await SanitationOrderAsync("r6-18a4");
        var nadia = await E.BravoAsync(fx, "r6-18a4");
        await E.SameNotFoundAsync(() => nadia.Priya.GetAsync($"{WorkOrders}/{Guid.CreateVersion7()}/steps"), () => nadia.Priya.GetAsync($"{WorkOrders}/{wo}/steps"), "Nadia reads WO-2101");
        await E.SameNotFoundAsync(() => w.Ravi.GetAsync($"{WorkOrders}/{Guid.CreateVersion7()}/steps"), () => w.Ravi.GetAsync($"{WorkOrders}/{wo}/steps"), "Ravi reads WO-2101");
        await R9Calc.OkAsync(await w.Dana.GetAsync($"{WorkOrders}/{wo}/steps"), "control: Dana reads the record");
    }

    // ============================================================================ FDA-21

    private async Task<(Guid Field, string Drain)> RelevanceFieldAsync(E.W w)
    {
        var rows = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c,
            "SELECT id::text || '|' || data_kind || '|' || required::text || '|' || coalesce(choices::text, '') FROM app.custom_field_definition WHERE to_jsonb(custom_field_definition) ->> 'pack_item_code' = @c",
            ("c", RelevanceField)));
        Assert.True(rows.Count == 1, $"FDA-21 (spec 4.5): the switch-on provisioned the custom field {RelevanceField} once, found {rows.Count}");
        var p = rows[0].Split('|', 4);
        Assert.Equal("choice|false", p[1] + "|" + p[2]);
        var choices = (JsonNode.Parse(p[3]) as JsonArray) ?? [];
        Assert.Equal(4, choices.Count);
        var drain = choices.Select(c => c is JsonObject o ? ((string?)o["value"] ?? (string?)o["label"]) : (string?)c).First(v => v is not null && v.Contains("drain", StringComparison.OrdinalIgnoreCase))!;
        return (Guid.Parse(p[0]), drain);
    }

    [Fact] // FDA-21-AC1: WO-2201 tagged "drain, plumbing or backflow" and WO-2202 untagged: the list filtered by the tag returns only WO-2201, food.facility_repairs at Plant 1 shows WO-2201 and not WO-2202, and the field is never required (WO-2202 was created without it)
    public async Task FDA21_AC1_GivenTaggedAndUntaggedOrders_WhenFilteredAndReported_ThenOnlyTagged()
    {
        var w = await E.WorldAsync(fx, "r6-21a1");
        var (field, drain) = await RelevanceFieldAsync(w);
        var hall = await E.AssetAsync(fx, w, "Floor drain", "DR-1");
        var motor = await E.AssetAsync(fx, w, "Motor", "MO-2");
        var tagged = await R6Q.OrderBodyAsync(fx, w.X, [hall], title: "WO-2201 drain repair (R15 R6 QA)");
        tagged["customValues"] = new Dictionary<string, object?> { [field.ToString()] = drain };
        var wo2201 = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, WorkOrders, tagged), "create WO-2201 tagged"));
        var wo2202 = await E.OrderAsync(fx, w, motor, title: "WO-2202 motor swap (R15 R6 QA)");

        var list = await R9Calc.ListAsync(w.Priya, $"{WorkOrders}?customFieldId={field}&customValue={Uri.EscapeDataString(drain)}&pageSize=100");
        Assert.Contains(list, o => R9Calc.G(o, "id") == wo2201);
        Assert.DoesNotContain(list, o => R9Calc.G(o, "id") == wo2202);
        var n2201 = R9Calc.S(await R9Calc.OkAsync(await w.Priya.GetAsync($"{WorkOrders}/{wo2201}"), "WO-2201"), "number")!;
        var n2202 = R9Calc.S(await R9Calc.OkAsync(await w.Priya.GetAsync($"{WorkOrders}/{wo2202}"), "WO-2202"), "number")!;
        var (_, rows) = await E.ReportAsync(w.Priya, RepRepairs, w.Plant1);
        Assert.Equal(1, E.RowsNaming(rows, n2201));
        Assert.Equal(0, E.RowsNaming(rows, n2202));
    }

    [Fact] // FDA-21-AC2: a second switch-on (Plant 2) adds no duplicate field; Nadia sees no Alpha row and Plant 1 is the 404 body to Ravi; control: Priya sees WO-2201
    public async Task FDA21_AC2_GivenSecondSwitchOn_WhenReportRunByOthers_ThenOneFieldAndIsolated()
    {
        var w = await E.WorldAsync(fx, "r6-21a2");
        var (field, drain) = await RelevanceFieldAsync(w);
        await E.SwitchOnAsync(w, w.Plant2, E.Root(), "Plant 2 food lines in scope");
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.custom_field_definition WHERE to_jsonb(custom_field_definition) ->> 'pack_item_code' = @c", ("c", RelevanceField)));
        var hall = await E.AssetAsync(fx, w, "Floor drain", "DR-1");
        var body = await R6Q.OrderBodyAsync(fx, w.X, [hall], title: "WO-2201 drain repair (R15 R6 QA)");
        body["customValues"] = new Dictionary<string, object?> { [field.ToString()] = drain };
        var wo = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, WorkOrders, body), "create WO-2201 tagged"));
        var number = R9Calc.S(await R9Calc.OkAsync(await w.Priya.GetAsync($"{WorkOrders}/{wo}"), "WO-2201"), "number")!;
        var nadia = await E.BravoAsync(fx, "r6-21a2");
        var (_, bravo) = await E.ReportAsync(nadia.Priya, RepRepairs, nadia.Plant1);
        Assert.Empty(bravo); // Bravo tagged nothing: an Alpha row would be the only row it could see (numbers repeat across organizations)
        _ = number;
        Assert.Equal(HttpStatusCode.NotFound, (await w.Ravi.GetAsync(E.ReportPath(RepRepairs, w.Plant1))).StatusCode);
        var (_, rows) = await E.ReportAsync(w.Priya, RepRepairs, w.Plant1);
        Assert.Equal(1, E.RowsNaming(rows, number));
    }
}
