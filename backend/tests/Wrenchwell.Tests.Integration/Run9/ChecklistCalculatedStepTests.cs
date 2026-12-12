using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run3.R4aQa;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1b (QA, red first): the calculated checklist step, PEN-07-AC4 (K501: the step-type CHECKs and the two number checks widened; the
/// instance table is app.work_order_step). The Run 3 checklist harness (R4aQa, real-clock sessions) builds the template and records the steps;
/// the parameter set is drafted by the administrator and approved by the second administrator, effective from 2026-01-01 so it is in force on
/// the run's as-of date (today). Synthetic data. Red until R1b (step type "calculated" refused at save).
/// QA readings (stated): the calculated step body adds stepType "calculated", calculationName, calculationVersion, parameterSetCode,
/// inputMap {inputName: "step:&lt;sequence&gt;" of the same checklist, or a constant string}, resultName, passResultName (brief); the
/// "step code" of the brief is read as the step's sequence number (the template step has no code column; the Developer rules otherwise at
/// Gate 4 if a code is added). The step view of a calculated step carries valueText (the result), result "pass" or "fail", outOfTolerance and
/// calculationRunId; typing into it answers 422 step_value_read_only.
/// </summary>
public sealed class ChecklistCalculatedStepTests(TestDatabase fx)
{
    private const string SetCode = "test_pack.calibration.default";

    private static Dictionary<string, object?> Calculated(string label) => new(Step("calculated", label))
    {
        ["calculationName"] = "difference_from_reference", ["calculationVersion"] = 1, ["parameterSetCode"] = SetCode,
        ["inputMap"] = new Dictionary<string, object?> { ["reference"] = "step:1", ["reading"] = "step:2" },
        ["resultName"] = "difference", ["passResultName"] = "within_tolerance",
    };

    private async Task<(WoQa.Ctx X, Guid Wo)> CalibrationOrderAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var bar = await BarAsync(fx, x);
        var set = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.DraftAsync(x.Admin, R9Calc.SetBody(SetCode, "difference_from_reference", 1,
            new Dictionary<string, object?> { ["tolerance"] = "0.10", ["rounding_mode"] = "half_away_from_zero", ["rounding_scale"] = "2" }, "2026-01-01")), "draft the calibration set"));
        await R9Calc.OkAsync(await R9Calc.ApproveAsync(await fx.Admin2Async(x.O), set), "approve the calibration set");
        var (t, _) = await PublishedAsync(x.Admin, Unique("Gauge calibration"), [Step("number", "Reference", unit: bar), Step("number", "Reading", unit: bar), Calculated("Difference")]);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "in_progress", With(WoQa.NewWo(x, type: x.TypeRoutinePm), t));
        return (x, wo);
    }

    private Task<long> AuditOnStepAsync(Guid org, string action, Guid step) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @s", ("a", action), ("s", step));

    [Fact] // PEN-07-AC4 (source acceptance): reference "10.00" and reading "10.12" with tolerance "0.10": the calculated step shows "0.12" and Fail, out_of_tolerance true, checklists.step.failed written, a run stored and linked from the step
    public async Task PEN07_AC4_GivenReadingOutsideTolerance_WhenEntered_ThenCalculatedStepFails()
    {
        var (x, wo) = await CalibrationOrderAsync("r9-calcstep-fail");
        await RecordOkAsync(x.Admin, wo, await StepIdAsync(x.Admin, wo, "Reference"), "done", value: "10.00");
        await RecordOkAsync(x.Admin, wo, await StepIdAsync(x.Admin, wo, "Reading"), "done", value: "10.12");

        var step = await StepAsync(x.Admin, wo, "Difference");
        Assert.Equal("0.12", (string?)step["valueText"]);
        Assert.Equal("fail", (string?)step["result"]);
        Assert.True((bool)step["outOfTolerance"]!);
        var runId = Guid.Parse((string)step["calculationRunId"]!);
        var run = await R9Calc.GetRunAsync(x.Admin, runId);
        Assert.Equal("0.12", R9Calc.Result(run, "difference"));
        Assert.Equal("false", R9Calc.Result(run, "within_tolerance"));
        Assert.Equal(1L, await AuditOnStepAsync(x.Org, "checklists.step.failed", WoQa.Id(step)));
        Assert.Equal(runId.ToString(), (string?)(await R6aQa.RowAsync(fx, x.Org, "SELECT to_jsonb(s)::text FROM app.work_order_step s WHERE id = @id", WoQa.Id(step)))["calculation_run_id"]);
    }

    [Fact] // PEN-07-AC4: reading "10.08" shows "0.08" and Pass (checklists.step.recorded, no failed event); typing into the calculated step is refused 422 step_value_read_only
    public async Task PEN07_AC4_GivenReadingWithinTolerance_WhenEntered_ThenPassAndReadOnly()
    {
        var (x, wo) = await CalibrationOrderAsync("r9-calcstep-pass");
        await RecordOkAsync(x.Admin, wo, await StepIdAsync(x.Admin, wo, "Reference"), "done", value: "10.00");
        await RecordOkAsync(x.Admin, wo, await StepIdAsync(x.Admin, wo, "Reading"), "done", value: "10.08");

        var step = await StepAsync(x.Admin, wo, "Difference");
        Assert.Equal("0.08", (string?)step["valueText"]);
        Assert.Equal("pass", (string?)step["result"]);
        Assert.False((bool)step["outOfTolerance"]!);
        Assert.Equal(1L, await AuditOnStepAsync(x.Org, "checklists.step.recorded", WoQa.Id(step)));
        Assert.Equal(0L, await AuditOnStepAsync(x.Org, "checklists.step.failed", WoQa.Id(step)));

        var typed = await RecordAsync(x.Admin, wo, WoQa.Id(step), "done", value: "0.00");
        await R9Calc.RefusedAsync(typed, 422, "step_value_read_only", null, "typing into a calculated step");
        Assert.Equal("0.08", (string?)(await StepAsync(x.Admin, wo, "Difference"))["valueText"]);
    }

    [Fact] // PEN-07-AC4 (D2/D30): the limit comes from the parameter set, not the template: a calculated step whose parameter set is not approved stores no run and stays pending (no literal fallback)
    public async Task PEN07_AC4_GivenNoApprovedSet_WhenValuesEntered_ThenNoRunAndPending()
    {
        var x = await WoQa.SetupAsync(fx, "r9-calcstep-noset");
        var bar = await BarAsync(fx, x);
        var (t, _) = await PublishedAsync(x.Admin, Unique("Gauge calibration"), [Step("number", "Reference", unit: bar), Step("number", "Reading", unit: bar), Calculated("Difference")]);
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "in_progress", With(WoQa.NewWo(x, type: x.TypeRoutinePm), t));
        await RecordOkAsync(x.Admin, wo, await StepIdAsync(x.Admin, wo, "Reference"), "done", value: "10.00");
        var second = await RecordAsync(x.Admin, wo, await StepIdAsync(x.Admin, wo, "Reading"), "done", value: "10.12");
        Assert.True(second.StatusCode is HttpStatusCode.OK or HttpStatusCode.UnprocessableEntity, $"the reading is recorded or refused with a field message: {(int)second.StatusCode}");
        Assert.Equal("pending", (string?)(await StepAsync(x.Admin, wo, "Difference"))["result"]);
        Assert.Equal(0L, await R9Calc.RunRowsAsync(fx, x.Org));
    }

    [Fact] // PEN-07 Design: a calculated step naming an unregistered calculation is refused at template save 422 naming the field
    public async Task PEN07_GivenUnknownCalculation_WhenTemplateSaved_Then422()
    {
        var x = await WoQa.SetupAsync(fx, "r9-calcstep-bad");
        var bad = Calculated("Difference");
        bad["calculationName"] = "no_such_calculation";
        var created = await R3.CreatedJsonAsync(await CreateTemplateAsync(x.Admin, NewTemplate(Unique("Bad calibration"))));
        var version = DraftId(await TemplateAsync(x.Admin, WoQa.Id(created)));
        var res = await PutVersionAsync(x.Admin, WoQa.Id(created), version, [Step("number", "Reference"), Step("number", "Reading"), bad]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Contains("calculationName", await res.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }
}
