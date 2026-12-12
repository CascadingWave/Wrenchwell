using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15f;
using E = Wrenchwell.Tests.Integration.Run15.R15e;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 review fix round 2, OR28 (orchestrator review R5 at a8e11da8; WorkOrderStepService.ReadingUnit, WorkOrderStepService.cs:281 at b74ea50c; FX16-31).
/// The FX16-31 branch treats every number step with UnitId null and a stored unit as "the unit came from a person's reading". Two gaps:
/// (1) WorkOrderChecklists.cs:195 materializes a limit-keyed number step with no resolved unit as Unit = "unit not set" (a placeholder, UnitId null):
///     a revision may now replace the placeholder with any unit (stored, unit_corrected true) although before FX16-31 any unit there was 422
///     number_unit_mismatch. CONTRACT: the placeholder is not a reading unit: a revision sending a unit on such a step stays 422 number_unit_mismatch,
///     the stored unit stays "unit not set", no unit_corrected row.
/// (2) a revision with a non-done result (failed) and a DIFFERENT unit on a unitless step answers 200 and silently keeps the old unit. CONTRACT: 422
///     (a unit change is refused on a non-done result; the field is unit), nothing stored; a failed revision with no unit or the same unit is accepted.
/// Worlds: the Run16RoundR5UnitRevisionTests worlds (R15e food pack at Plant 1, 2027-03-02 09:00; the shipped sanitation shell's unitless number step;
/// a licensee template for the placeholder step: a number step with a limit key and no unit, no limit set for that key).
/// </summary>
public sealed class Run16RoundFix2UnitTests(TestDatabase fx)
{
    private const string Mismatch = "number_unit_mismatch";
    private const string Revised = "checklists.step.revised";
    private const string Placeholder = "unit not set";

    private static async Task<HttpResponseMessage> RecordAsync(ApiClient c, Guid wo, Guid step, string result, string value, string? unit)
    {
        var rv = await R4aQa.StepRvAsync(c, wo, step);
        var body = new
        {
            result, value, choiceValue = (string?)null, photoIds = Array.Empty<Guid>(), note = (string?)null, skipReason = (string?)null,
            occurredAt = (DateTimeOffset?)null, lateReason = (string?)null, rowVersion = rv, unit,
        };
        return await R4aQa.WithOpAsync(c, Guid.CreateVersion7().ToString(), () => c.PutAsync($"{R4aQa.Base}/{wo}/steps/{step}", body));
    }

    private Task<System.Text.Json.Nodes.JsonObject> RowAsync(Guid org, Guid step) => R6Q.StepDbRowAsync(fx, org, step);

    private Task<long> CorrectedRowsAsync(Guid org, Guid step) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @s AND new_value->>'unit_corrected' = 'true'", ("a", Revised), ("s", step));

    private static string NumberLabel() =>
        (string)(Steps(SanitationItem()).FirstOrDefault(s => (string?)s["step_type"] == "number")
                 ?? throw new Xunit.Sdk.XunitException("the sanitation shell has a number step"))["label"]!;

    private async Task<(Guid Wo, Guid Step)> UnitlessStepAsync(E.W w)
    {
        var cv3 = await E.AssetAsync(fx, w, "Conveyor", "CV-3");
        var body = R4aQa.With(await R6Q.OrderBodyAsync(fx, w.X, [cv3], type: SanitationType, title: "WO-3201 sanitation (R16 fix 2 QA)"), await E.TemplateIdAsync(fx, w, SanitationTemplate));
        var wo = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, E.WorkOrders, body), "create the sanitation order"));
        await R6Q.StartAsync(w.Priya, wo);
        return (wo, await R4aQa.StepIdAsync(w.Dana, wo, NumberLabel()));
    }

    // Expected red (b74ea50c): step.Unit "unit not set" is not null, UnitId null, result done: the FX16-31 branch returns "mg/L", 200 and the stored
    // unit becomes mg/L with unit_corrected true.
    [Fact] // OR28 (placeholder): a limit-keyed number step with no unit (stored "unit not set") recorded done without a unit; a revision sending "mg/L": 422 number_unit_mismatch, the stored unit stays "unit not set", no unit_corrected row
    public async Task OR28_GivenPlaceholderUnitStep_WhenRevisedWithUnit_Then422AndPlaceholderKept()
    {
        var w = await E.WorldAsync(fx, "r16fx2-or28p");
        var step = R4aQa.Step("number", "Free chlorine residual");
        step["limitKey"] = "r16fx2_free_chlorine";
        step["onOutOfRange"] = "none";
        var (t, _) = await R4aQa.PublishedAsync(w.Priya, R4aQa.Unique("Chlorine check"), [step]);
        var asset = await E.AssetAsync(fx, w, "Rinse tank", "RT-2");
        var body = R4aQa.With(await R6Q.OrderBodyAsync(fx, w.X, [asset], title: "WO-3202 placeholder unit (R16 fix 2 QA)"), t);
        var wo = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, E.WorkOrders, body), "create the order with the limit-keyed step"));
        await R6Q.StartAsync(w.Priya, wo);
        var id = await R4aQa.StepIdAsync(w.Dana, wo, "Free chlorine residual");
        var before = await RowAsync(w.Org, id);
        Assert.True(before["unit_id"] is null, "set-up control: no unit snapshot");
        Assert.Equal(Placeholder, R9Calc.S(before, "unit")); // set-up control: WorkOrderChecklists.cs:195 placeholder

        await R9Calc.OkAsync(await RecordAsync(w.Dana, wo, id, "done", "1.2", null), "Dana records 1.2 with no unit");
        Assert.Equal(Placeholder, R9Calc.S(await RowAsync(w.Org, id), "unit"));

        await R9Calc.RefusedAsync(await RecordAsync(w.Dana, wo, id, "done", "1.2", "mg/L"), 422, Mismatch, null, "a revision naming a unit on the placeholder step");
        Assert.Equal(Placeholder, R9Calc.S(await RowAsync(w.Org, id), "unit"));
        Assert.Equal(0L, await CorrectedRowsAsync(w.Org, id));
    }

    // Expected red (b74ea50c): the FX16-31 branch returns null for a non-done result, so the request answers 200, the result becomes failed and the
    // typed unit "psi" is silently dropped (the stored unit stays psl).
    [Fact] // OR28 (non-done result): the unitless sanitation step recorded done 12.5 psl; a revision to failed with unit "psi": 422 (field unit), nothing stored (still done, psl); control: failed with the same unit psl, and with no unit, is accepted
    public async Task OR28_GivenUnitlessStep_WhenRevisedToFailedWithOtherUnit_Then422AndNothingStored()
    {
        var w = await E.WorldAsync(fx, "r16fx2-or28f");
        var (wo, step) = await UnitlessStepAsync(w);
        await R9Calc.OkAsync(await RecordAsync(w.Dana, wo, step, "done", "12.5", "psl"), "Dana records 12.5 psl");

        await R9Calc.RefusedAsync(await RecordAsync(w.Dana, wo, step, "failed", "12.5", "psi"), 422, null, "unit", "a failed revision with another unit");
        var row = await RowAsync(w.Org, step);
        Assert.Equal("done", R9Calc.S(row, "result"));
        Assert.Equal("psl", R9Calc.S(row, "unit"));
        Assert.Equal(0L, await CorrectedRowsAsync(w.Org, step));

        await R9Calc.OkAsync(await RecordAsync(w.Dana, wo, step, "failed", "12.5", "psl"), "control: failed with the same unit");
        await R9Calc.OkAsync(await RecordAsync(w.Dana, wo, step, "failed", "12.6", null), "control: failed with no unit");
        Assert.Equal("psl", R9Calc.S(await RowAsync(w.Org, step), "unit"));
    }
}
