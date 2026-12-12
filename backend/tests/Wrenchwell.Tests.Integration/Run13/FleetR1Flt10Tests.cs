using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R1, FLT-10 (red first): the pack ships structure, not standards text. The starter DVIR list (12 check steps, starter label from the
/// pack header), the two empty templates (empty_allowed, M211 app.checklist_template.empty_allowed), the widened tripwire (contract 18:
/// \b396\.\d+ and appendix A outside citation; free text over 400 characters, the limit on disk PackManifestValidation.MaxText) and the starter
/// label as pack data. QA seam: "starting an inspection" from a template is creating and activating an inspection PM of that template on the
/// vehicle (FleetR1Support.StartInspectionAsync); from an empty template the create or the activation answers 422 template_empty with the
/// entry's message and no inspection instance exists. The structural half of AC3 is Run13RoundR1Tests.FLT10_AC3.
/// </summary>
public sealed class FleetR1Flt10Tests(TestDatabase fx)
{
    [Fact] // FLT-10-AC1: after switch-on the "DVIR starter list" template has 12 check steps in the entry's order, marked starter with the Fleet label; no step carries "396", "appendix" or "compliant"
    public async Task FLT10_AC1_GivenPackOn_WhenStarterTemplateRead_ThenTwelveNamedCheckSteps()
    {
        var w = await WorldAsync(fx, "10a1", At(2, 1, 10, 15));
        var shipped = Item(FleetRoot(), "checklist_templates", DvirStarter);
        Assert.Equal("DVIR starter list", (string?)shipped["name"]);
        Assert.True((bool?)shipped["starter"] == true && (string?)shipped["starter_label"] == StarterLabel, "the shipped item is a starter with the Fleet label");

        var template = await ChecklistAsync(fx, w.Org, DvirStarter);
        var steps = await StepsAsync(fx, w.Org, template);
        Assert.Equal(StarterSteps.Length, steps.Count);
        for (var i = 0; i < steps.Count; i++)
        {
            var p = steps[i].Split('|');
            Assert.Equal(StarterSteps[i], p[0], ignoreCase: true);
            Assert.Equal("check", p[1]);
            Assert.DoesNotContain("396", p[0], StringComparison.Ordinal);
            Assert.DoesNotContain("appendix", p[0], StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("compliant", p[0], StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(StarterLabel, await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(description, '') FROM app.checklist_template WHERE id = @t", ("t", template))));
    }

    [Fact] // FLT-10-AC2: the periodic and brake templates exist with zero steps (empty_allowed); a test file with an empty template without the flag is refused "template fleet_test_empty must list at least one step"; starting an inspection from the periodic template on T-101 is 422 template_empty with the message and no inspection is created
    public async Task FLT10_AC2_GivenEmptyTemplates_WhenLoadedAndStarted_ThenExistEmptyAndStartRefused()
    {
        var w = await WorldAsync(fx, "10a2", At(2, 1, 10, 15));
        foreach (var code in new[] { PeriodicTemplate, BrakeTemplate })
        {
            var t = await ChecklistAsync(fx, w.Org, code);
            Assert.Empty(await StepsAsync(fx, w.Org, t));
            Assert.True(await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<bool>(c, "SELECT empty_allowed FROM app.checklist_template WHERE id = @t", ("t", t))), $"{code} is empty_allowed");
        }

        var testCode = NewCode();
        var refused = await CopyAsync(testCode, "1.0.1", ["asset_classes", "checklist_templates"], r =>
        {
            var clone = (Item(r, "checklist_templates", PeriodicTemplate).DeepClone() as JsonObject)!;
            clone["code"] = "fleet_test_empty";
            clone["name"] = "QA empty template without the flag";
            clone.Remove("empty_allowed");
            clone["steps"] = new JsonArray();
            Content(r)["checklist_templates"] = new JsonArray { clone };
        });
        R12Pack.Refused(refused, null, "template fleet_test_empty must list at least one step");

        var t101 = await VehicleAsync(fx, w, "T-101");
        var periodic = await ChecklistAsync(fx, w.Org, PeriodicTemplate);
        await R9Calc.RefusedAsync(await StartInspectionAsync(fx, w, w.Dana, periodic, t101), 422, TemplateEmpty, TemplateEmptyText, "start an inspection from the empty template");
        Assert.Equal(0L, await InspectionInstancesAsync(fx, w.Org, t101));
    }

    private static Task<PackFileOutcome> NoticeVariantAsync(string code, Action<JsonObject> change) =>
        CopyAsync(code, "1.0.1", ["notices"], r => change(Items(r, "notices")[0]));

    [Fact] // FLT-10-AC3: four candidate files: "see 396.11(a)(1)(iii) for the list" in a statement (refused), the same text in citation (loads), "Appendix A: brake lining measurement table" (refused), a 450-character free text (refused); each refusal names the file and the JSON path and writes platform.packcontent.refused; the Safety files still load (negative control)
    public async Task FLT10_AC3_GivenFourCandidates_WhenLoaded_ThenStandardsTextRefusedOutsideCitation()
    {
        var c1 = NewCode();
        var o1 = await NoticeVariantAsync(c1, n => ((n["statements"] as JsonArray)![0] as JsonObject)!["text"] = "see 396.11(a)(1)(iii) for the list");
        R12Pack.Refused(o1, null, "notices[0].statements[0].text");
        Assert.Contains(c1, o1.File, StringComparison.Ordinal);

        var c2 = NewCode();
        var o2 = await NoticeVariantAsync(c2, n => n["citation"] = "see 396.11(a)(1)(iii) for the list");
        Assert.True(o2.Outcome == PackFileOutcome.Loaded, "the same text inside citation loads: " + R12Pack.Show(o2));

        var c3 = NewCode();
        var o3 = await NoticeVariantAsync(c3, n => ((n["statements"] as JsonArray)![0] as JsonObject)!["text"] = "Appendix A: brake lining measurement table");
        R12Pack.Refused(o3, null, "notices[0].statements[0].text");

        var c4 = NewCode();
        var o4 = await NoticeVariantAsync(c4, n => ((n["statements"] as JsonArray)![0] as JsonObject)!["text"] = new string('x', 450));
        R12Pack.Refused(o4, null, "notices[0].statements[0].text", "is longer than 400 characters");

        foreach (var c in new[] { c1, c3, c4 }) Assert.True(await JobsAsync(fx, R12Pack.ContentRefused, c) >= 1, $"{c}: platform.packcontent.refused");
        Assert.Equal(0L, await JobsAsync(fx, R12Pack.ContentRefused, c2));
        await R12Rec.ShippedLoadedAsync(fx); // negative control: the shipped Safety files still load
    }

    [Fact] // FLT-10-AC4: the Fleet file (header starterLabel) loads; a copy of a Fleet starter object carrying the Safety label is refused starter label must read "starter, review by your fleet manager"; every Safety file loads unchanged with its own label
    public async Task FLT10_AC4_GivenStarterLabelAsData_WhenFleetAndWrongLabelLoaded_ThenFleetLoadsCopyRefused()
    {
        Assert.Equal(StarterLabel, (string?)Content(FleetRoot())["starterLabel"]);
        await LoadShippedAsync(fx);
        var code = NewCode();
        var o = await CopyAsync(code, "1.0.1", ["asset_classes", "checklist_templates"], r =>
        {
            var starter = (Item(r, "checklist_templates", DvirStarter).DeepClone() as JsonObject)!;
            starter["starter_label"] = SafetyStarterLabel;
            Content(r)["checklist_templates"] = new JsonArray { starter };
        });
        R12Pack.Refused(o, null, $"starter label must read \"{StarterLabel}\"");
        await R12Rec.ShippedLoadedAsync(fx);
    }

    private static object Step(int seq, string label) => new Dictionary<string, object?>
    {
        ["id"] = null, ["sequence"] = seq, ["stepType"] = "check", ["label"] = label, ["helpText"] = null, ["required"] = true, ["beforeStart"] = false, ["blockMode"] = null,
        ["repeatPerAsset"] = false, ["unitValueId"] = null, ["minValue"] = null, ["maxValue"] = null, ["meterId"] = null, ["maxLength"] = null, ["minCount"] = null,
        ["allowBeforeAfter"] = false, ["meaning"] = null, ["signerRoleId"] = null, ["choices"] = Array.Empty<object>(), ["onFail"] = "none",
        ["notifyRoleIds"] = Array.Empty<Guid>(), ["notifyUserIds"] = Array.Empty<Guid>(), ["followUpTypeId"] = null, ["offerOutOfService"] = false,
    };

    private static Task<Guid> CurrentVersionAsync(TestDatabase fx, Guid org, Guid template) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT current_version_id FROM app.checklist_template WHERE id = @t", ("t", template)));

    [Fact] // FLT-10-AC5: on 10 February Dana adds "Fifth wheel lock" and "Air brake chamber" to the empty periodic template: version 2 lists both, version 1 stays empty, an inspection started afterwards uses version 2, and the existing template version event is written
    public async Task FLT10_AC5_GivenEmptyPeriodicTemplate_WhenLicenseeAddsComponents_ThenVersion2AndVersion1Unchanged()
    {
        var w = await WorldAsync(fx, "10a5", At(2, 10, 9));
        var template = await ChecklistAsync(fx, w.Org, PeriodicTemplate);
        var v1 = await CurrentVersionAsync(fx, w.Org, template);
        var draft = await R12Rec.CreatedAsync(await w.Dana.PostAsync($"{Checklists}/{template}/versions/{v1}/draft",
            new { changeNote = "Components loaded by the fleet", reason = (string?)null, rowVersion = (int?)null }), "draft version 2");
        var v2 = R9Calc.Id(draft);
        var saved = await R9Calc.OkAsync(await w.Dana.PutAsync($"{Checklists}/{template}/versions/{v2}", new Dictionary<string, object?>
        {
            ["changeNote"] = "Components loaded by the fleet", ["steps"] = new[] { Step(1, "Fifth wheel lock"), Step(2, "Air brake chamber") },
            ["safetyItems"] = Array.Empty<object>(), ["rowVersion"] = (int?)draft["rowVersion"],
        }), "save version 2");
        await R9Calc.OkAsync(await w.Dana.PostAsync($"{Checklists}/{template}/versions/{v2}/publish",
            new { changeNote = "Components loaded by the fleet", reason = "Fleet component list", rowVersion = (int?)saved["rowVersion"] }), "publish version 2");

        Assert.Equal(["Fifth wheel lock|check", "Air brake chamber|check"], await StepsAsync(fx, w.Org, template, 2));
        Assert.Empty(await StepsAsync(fx, w.Org, template, 1));
        Assert.True(await AuditNamingAsync(fx, w.Org, TemplatePublished, template) + await AuditNamingAsync(fx, w.Org, TemplatePublished, v2) >= 1, "the template version event is written");
        var t101 = await VehicleAsync(fx, w, "T-101");
        var started = await StartInspectionAsync(fx, w, w.Dana, template, t101);
        Assert.True(started.IsSuccessStatusCode, $"an inspection of version 2 starts: {(int)started.StatusCode} {await started.Content.ReadAsStringAsync()}");
    }

    [Fact] // FLT-10-AC6: Bravo (pack off) reading Alpha's template id gets the unknown-record 404 and lists none of Alpha's templates; creating an inspection from it is 404
    public async Task FLT10_AC6_GivenOtherOrganization_WhenReadingOrUsingAlphaTemplate_Then404()
    {
        var w = await WorldAsync(fx, "10a6", At(2, 1, 10, 15));
        var periodic = await ChecklistAsync(fx, w.Org, PeriodicTemplate);
        var bravo = await BravoAsync(fx, "10a6");
        var unknown = await NotFoundAsync(await bravo.AdminA.GetAsync($"{Checklists}/{Guid.CreateVersion7()}"), "unknown template");
        Assert.Equal(unknown, await NotFoundAsync(await bravo.AdminA.GetAsync($"{Checklists}/{periodic}"), "Bravo reads Alpha's template"));
        var list = await (await bravo.AdminA.GetAsync($"{Checklists}?pageSize=200")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(periodic.ToString(), list, StringComparison.OrdinalIgnoreCase);

        var cls = await fx.ClassAsync(bravo.Org, "Truck " + Hex(4));
        var loc = await fx.LocationAsync(bravo.Org, bravo.South, "Bravo yard " + Hex(4));
        var truck = await R4Assets.CreateAssetAsync(bravo.AdminA, R4Assets.NewAsset(cls, loc, "Bravo truck", "B-1-" + Hex(4).ToUpperInvariant()));
        // QA fix after green run 1: a foreign template id answers exactly what an unknown template id answers (422 "Choose an active checklist template"), not 404: no existence leak either way
        var bw = new W(bravo, Guid.Empty, Guid.Empty);
        var unknownStart = await StartInspectionAsync(fx, bw, bravo.AdminA, Guid.CreateVersion7(), truck);
        var start = await StartInspectionAsync(fx, bw, bravo.AdminA, periodic, truck);
        Assert.Equal(unknownStart.StatusCode, start.StatusCode);
        Assert.False(start.IsSuccessStatusCode, $"Bravo cannot start an inspection from Alpha's template: {(int)start.StatusCode}");
        foreach (var r in new[] { unknownStart, start }) Assert.Contains("Choose an active checklist template", await r.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact] // FLT-10-AC6 NC1/NC2: Alpha's administrator reads the template (200) and drafts a new version of it (201)
    public async Task NC2_FLT10_AC6_GivenAlphaAdministrator_WhenReadingAndEditing_ThenServed()
    {
        var w = await WorldAsync(fx, "10a6n", At(2, 1, 10, 15));
        var periodic = await ChecklistAsync(fx, w.Org, PeriodicTemplate);
        await R9Calc.OkAsync(await w.Dana.GetAsync($"{Checklists}/{periodic}"), "NC1: Alpha reads");
        var v1 = await CurrentVersionAsync(fx, w.Org, periodic);
        await R12Rec.CreatedAsync(await w.Dana.PostAsync($"{Checklists}/{periodic}/versions/{v1}/draft",
            new { changeNote = "Edit by Alpha", reason = (string?)null, rowVersion = (int?)null }), "NC2: Alpha drafts a new version");
    }
}
