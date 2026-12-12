using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15f;
using E = Wrenchwell.Tests.Integration.Run15.R15e;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5, FX16-31 (F1691, ruling RS-R5-1; spec R5 4.1 as corrected by SA-R16-23): a reading unit typed on a number step whose ORDER STEP has no
/// unit snapshot (work_order_step.unit_id null: neither the template step nor a stored limit gave one, WorkOrderChecklists.cs:192,195) can be
/// corrected by a revision through the existing revise path. The stored unit is replaced (1 to 20 characters, trimmed), the value is never
/// recomputed, and the checklists.step.revised row carries old_value.unit (the unit before) and new_value.unit_corrected true. A step WITH a unit
/// snapshot keeps today's rule (equal accepted, different 422 number_unit_mismatch). Closed orders stay locked (409 step_locked), another
/// organization's step is 404, and a replayed revision (same X-Client-Operation-Id) writes one row.
/// World: R15e (food pack on at Plant 1, 2027-03-02 09:00): the shipped sanitation shell's number step has no unit (F1687), so its order step has
/// unit_id null. Red first: AC1 (and the trim and keep cases) fail today with 422 number_unit_mismatch; AC2, AC3, AC4 are pins.
/// </summary>
public sealed class Run16RoundR5UnitRevisionTests(TestDatabase fx)
{
    public const string Revised = "checklists.step.revised";
    public const string Mismatch = "number_unit_mismatch";
    public const string StepLocked = "step_locked";

    private static string NumberLabel() =>
        (string)(Steps(SanitationItem()).FirstOrDefault(s => (string?)s["step_type"] == "number")
                 ?? throw new Xunit.Sdk.XunitException("the sanitation shell has a number step"))["label"]!;

    private async Task<(E.W W, Guid Wo, Guid Step)> UnitlessStepAsync(E.W w)
    {
        var cv3 = await E.AssetAsync(fx, w, "Conveyor", "CV-3");
        var body = R4aQa.With(await R6Q.OrderBodyAsync(fx, w.X, [cv3], type: SanitationType, title: "WO-3101 sanitation (R16 R5 QA)"), await E.TemplateIdAsync(fx, w, SanitationTemplate));
        var wo = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, E.WorkOrders, body), "create the sanitation order"));
        await R6Q.StartAsync(w.Priya, wo);
        var step = await R4aQa.StepIdAsync(w.Dana, wo, NumberLabel());
        return (w, wo, step);
    }

    /// <summary>A done number reading with the unit beside it; <paramref name="rowVersion"/> and <paramref name="op"/> fixed when a replay is wanted.</summary>
    private static async Task<HttpResponseMessage> RecordAsync(ApiClient c, Guid wo, Guid step, string value, string? unit, string? op = null, int? rowVersion = null)
    {
        var rv = rowVersion ?? await R4aQa.StepRvAsync(c, wo, step);
        var body = new
        {
            result = "done", value, choiceValue = (string?)null, photoIds = Array.Empty<Guid>(), note = (string?)null, skipReason = (string?)null,
            occurredAt = (DateTimeOffset?)null, lateReason = (string?)null, rowVersion = rv, unit,
        };
        return await R4aQa.WithOpAsync(c, op ?? Guid.CreateVersion7().ToString(), () => c.PutAsync($"{R4aQa.Base}/{wo}/steps/{step}", body));
    }

    private Task<JsonObject> RowAsync(Guid org, Guid step) => R6Q.StepDbRowAsync(fx, org, step);

    private Task<long> RevisedAsync(Guid org, Guid step) => R9Calc.AuditAsync(fx, org, Revised, step);

    private Task<long> RevisedWhereAsync(Guid org, Guid step, string where) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @s AND " + where, ("a", Revised), ("s", step));

    [Fact] // FX16-31-AC1 (red first: 422 number_unit_mismatch today): Dana recorded 12.5 "psl" on the unitless step and revises it to 12.5 "psi": 200, stored unit psi, value 12.5 unchanged, one revised row with old unit psl and unit_corrected true
    public async Task FX16_31_AC1_GivenUnitlessStepWithTypo_WhenRevisedWithOtherUnit_ThenUnitCorrectedAndAudited()
    {
        var (w, wo, step) = await UnitlessStepAsync(await E.WorldAsync(fx, "r16-r5-u1"));
        var before = await RowAsync(w.Org, step);
        Assert.True(before["unit_id"] is null, "the sanitation number step has no unit snapshot (unit_id null)");
        await R9Calc.OkAsync(await RecordAsync(w.Dana, wo, step, "12.5", "psl"), "Dana records 12.5 psl");
        Assert.Equal("psl", R9Calc.S(await RowAsync(w.Org, step), "unit"));

        await R9Calc.OkAsync(await RecordAsync(w.Dana, wo, step, "12.5", "psi"), "Dana corrects the unit to psi");

        var row = await RowAsync(w.Org, step);
        Assert.Equal("psi", R9Calc.S(row, "unit"));
        Assert.Equal(12.5m, decimal.Parse(R9Calc.S(row, "value_number")!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("done", R9Calc.S(row, "result"));
        Assert.Equal(1L, await RevisedAsync(w.Org, step));
        Assert.Equal(1L, await RevisedWhereAsync(w.Org, step, "old_value->>'unit' = 'psl' AND new_value->>'unit' = 'psi' AND new_value->>'unit_corrected' = 'true'"));
    }

    [Fact] // FX16-31-AC1 (trim and the value is never recomputed): the revision sends "  bar  " with value 3: stored "bar" (trimmed) and value 3 as typed; the revised row's old unit is the first one
    public async Task FX16_31_AC1_GivenUnitlessStep_WhenRevisedWithPaddedUnitAndNewValue_ThenTrimmedAndValueAsTyped()
    {
        var (w, wo, step) = await UnitlessStepAsync(await E.WorldAsync(fx, "r16-r5-u1t"));
        await R9Calc.OkAsync(await RecordAsync(w.Dana, wo, step, "3", "kPa"), "Dana records 3 kPa");
        await R9Calc.OkAsync(await RecordAsync(w.Dana, wo, step, "3", "  bar  "), "Dana corrects the unit to bar");
        var row = await RowAsync(w.Org, step);
        Assert.Equal("bar", R9Calc.S(row, "unit"));
        Assert.Equal(3m, decimal.Parse(R9Calc.S(row, "value_number")!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(1L, await RevisedWhereAsync(w.Org, step, "old_value->>'unit' = 'kPa' AND new_value->>'unit_corrected' = 'true'"));
    }

    [Fact] // FX16-31-AC1 (pin: a revision without a unit keeps the stored one, never 422 number_unit_required): a value revision with no unit on the unitless step keeps "psl", unit_corrected is not true
    public async Task FX16_31_AC1_GivenUnitlessStepWithUnit_WhenRevisedWithoutUnit_ThenStoredUnitKept()
    {
        var (w, wo, step) = await UnitlessStepAsync(await E.WorldAsync(fx, "r16-r5-u1k"));
        await R9Calc.OkAsync(await RecordAsync(w.Dana, wo, step, "12.5", "psl"), "Dana records 12.5 psl");
        await R9Calc.OkAsync(await RecordAsync(w.Dana, wo, step, "13", null), "Dana revises the value only");
        var row = await RowAsync(w.Org, step);
        Assert.Equal("psl", R9Calc.S(row, "unit"));
        Assert.Equal(13m, decimal.Parse(R9Calc.S(row, "value_number")!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(0L, await RevisedWhereAsync(w.Org, step, "new_value->>'unit_corrected' = 'true'"));
    }

    [Fact] // FX16-31-AC1 (boundary, negative): a corrected unit of 21 characters is 422 on field unit and the stored unit and value are unchanged, no revised row; 20 characters is accepted
    public async Task FX16_31_AC1_GivenUnitOverTwentyCharacters_WhenRevised_Then422AndNothingStored()
    {
        var (w, wo, step) = await UnitlessStepAsync(await E.WorldAsync(fx, "r16-r5-u1b"));
        await R9Calc.OkAsync(await RecordAsync(w.Dana, wo, step, "12.5", "psl"), "Dana records 12.5 psl");
        await R9Calc.RefusedAsync(await RecordAsync(w.Dana, wo, step, "12.5", new string('u', 21)), 422, null, "unit", "a 21-character unit");
        Assert.Equal("psl", R9Calc.S(await RowAsync(w.Org, step), "unit"));
        Assert.Equal(0L, await RevisedAsync(w.Org, step));
        await R9Calc.OkAsync(await RecordAsync(w.Dana, wo, step, "12.5", new string('u', 20)), "a 20-character unit");
        Assert.Equal(new string('u', 20), R9Calc.S(await RowAsync(w.Org, step), "unit"));
    }

    [Fact] // FX16-31-AC2 (pin): a number step whose template step has a unit (snapshot unit_id set): a revision in another unit is 422 number_unit_mismatch, the stored unit and value unchanged, no revised row; the same unit is accepted
    public async Task FX16_31_AC2_GivenTemplateUnit_WhenRevisedWithOtherUnit_Then422AndNothingStored()
    {
        var w = await E.WorldAsync(fx, "r16-r5-u2");
        var (degC, _) = await R6Q.UnitsAsync(fx, w.X);
        var (t, _) = await R4aQa.PublishedAsync(w.Priya, R4aQa.Unique("Gap check"), [R4aQa.Step("number", "Bearing temperature", unit: degC)]);
        var asset = await E.AssetAsync(fx, w, "Gearbox", "GB-2");
        var body = R4aQa.With(await R6Q.OrderBodyAsync(fx, w.X, [asset], title: "WO-3102 template unit (R16 R5 QA)"), t);
        var wo = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, E.WorkOrders, body), "create the order with the unit template"));
        await R6Q.StartAsync(w.Priya, wo);
        var step = await R4aQa.StepIdAsync(w.Dana, wo, "Bearing temperature");
        var snapshot = await RowAsync(w.Org, step);
        Assert.True(snapshot["unit_id"] is not null, "the order step keeps the template's unit snapshot");
        var unit = R9Calc.S(snapshot, "unit")!;

        await R9Calc.OkAsync(await RecordAsync(w.Dana, wo, step, "40", null), "Dana records 40 in the step's unit");
        await R9Calc.RefusedAsync(await RecordAsync(w.Dana, wo, step, "40", "cm"), 422, Mismatch, null, "a revision in another unit");

        var row = await RowAsync(w.Org, step);
        Assert.Equal(unit, R9Calc.S(row, "unit"));
        Assert.Equal(40m, decimal.Parse(R9Calc.S(row, "value_number")!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(0L, await RevisedAsync(w.Org, step));
        await R9Calc.OkAsync(await RecordAsync(w.Dana, wo, step, "41", unit), "control: the same unit is accepted");
        Assert.Equal(unit, R9Calc.S(await RowAsync(w.Org, step), "unit"));
    }

    [Fact] // FX16-31-AC3 (closed order, pin): the unitless step's order is closed: the unit revision is 409 step_locked with the closed-order text and the stored unit stays psl, no revised row
    public async Task FX16_31_AC3_GivenClosedOrder_WhenUnitRevised_Then409AndUnitUnchanged()
    {
        var (w, wo, step) = await UnitlessStepAsync(await E.WorldAsync(fx, "r16-r5-u3"));
        await R9Calc.OkAsync(await RecordAsync(w.Dana, wo, step, "12.5", "psl"), "Dana records 12.5 psl");
        await R6Q.CloseBySqlAsync(fx, wo);
        await R9Calc.RefusedAsync(await RecordAsync(w.Dana, wo, step, "12.5", "psi"), 409, StepLocked,
            "This work order is closed; its steps do not change. Record an addendum with a reason to correct it.", "a unit revision on a closed order");
        Assert.Equal("psl", R9Calc.S(await RowAsync(w.Org, step), "unit"));
        Assert.Equal(0L, await RevisedAsync(w.Org, step));
    }

    [Fact] // FX16-31-AC3 (isolation with a control): Alpha's Dana revises Bravo's unitless step id: the unknown-id 404 body, Bravo's unit unchanged; control: Bravo's own recorder corrects it (200)
    public async Task FX16_31_AC3_GivenBravoStep_WhenAlphaRevises_Then404AndControl()
    {
        var a = await E.WorldAsync(fx, "r16-r5-u3a");
        var (b, bWo, bStep) = await UnitlessStepAsync(await E.BravoAsync(fx, "r16-r5-u3b"));
        await R9Calc.OkAsync(await RecordAsync(b.Dana, bWo, bStep, "12.5", "psl"), "Bravo records 12.5 psl");
        var unknown = await R6Q.NotFoundAsync(await RecordAsync(a.Dana, Guid.CreateVersion7(), Guid.CreateVersion7(), "12.5", "psi", rowVersion: 1), "unknown ids");
        Assert.Equal(unknown, await R6Q.NotFoundAsync(await RecordAsync(a.Dana, bWo, bStep, "12.5", "psi", rowVersion: 2), "Alpha revises Bravo's step"));
        Assert.Equal("psl", R9Calc.S(await RowAsync(b.Org, bStep), "unit"));
        Assert.Equal(0L, await RevisedAsync(b.Org, bStep));
        await R9Calc.OkAsync(await RecordAsync(b.Dana, bWo, bStep, "12.5", "psi"), "control: Bravo corrects its own step");
        Assert.Equal("psi", R9Calc.S(await RowAsync(b.Org, bStep), "unit"));
    }

    [Fact] // FX16-31-AC4 (replay, red first): the same unit revision sent twice with one operation id: the same answer, one stored change, one revised row
    public async Task FX16_31_AC4_GivenReplayedRevision_WhenSentTwice_ThenOneRowAndSameAnswer()
    {
        var (w, wo, step) = await UnitlessStepAsync(await E.WorldAsync(fx, "r16-r5-u4"));
        await R9Calc.OkAsync(await RecordAsync(w.Dana, wo, step, "12.5", "psl"), "Dana records 12.5 psl");
        var rv = await R4aQa.StepRvAsync(w.Dana, wo, step);
        var op = Guid.CreateVersion7().ToString();
        var first = await RecordAsync(w.Dana, wo, step, "12.5", "psi", op, rv);
        var firstBody = await first.Content.ReadAsStringAsync();
        Assert.True(first.IsSuccessStatusCode, $"the first revision: {(int)first.StatusCode} {firstBody}");
        var second = await RecordAsync(w.Dana, wo, step, "12.5", "psi", op, rv);
        Assert.Equal(first.StatusCode, second.StatusCode);
        Assert.Equal(R9Calc.S(JsonNode.Parse(firstBody), "unit"), R9Calc.S(JsonNode.Parse(await second.Content.ReadAsStringAsync()), "unit"));
        Assert.Equal("psi", R9Calc.S(await RowAsync(w.Org, step), "unit"));
        Assert.Equal(1L, await RevisedAsync(w.Org, step));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
    }
}
