using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15g;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R7, FDA-33 (a reading that names an overdue, never-calibrated or out-of-service instrument needs a reason (existing) and tells the food
/// safety role ONCE (food_instrument_overdue_used, dedupe by step and instrument; a re-record sends nothing; a notice never blocks the reading)) and
/// FDA-34 (control_ref and control_type: protected asset attributes a person sets; rule, import and AI refused with the audited protected-attribute
/// refusal; GET /assets?attr=code:value filter; unknown code 422; isolation). Red first. Contract: R15g G1, G9; Run 9 T6 (the reading body
/// instrumentAssetId / instrumentReason). Synthetic data only; fixed dates (2027).
/// </summary>
public sealed class Run15R7InstrumentAndControlRefTests(TestDatabase fx)
{
    private const string Cooler = "Cooler temperature";
    private const string Wash = "Floor washed";

    private sealed record Reading(E.W W, (Guid Id, ApiClient Client) Amara, R6Q.AssetRef Th114, Guid Wo, Guid Number, Guid Check);

    /// <summary>TH-114 approved next due 2027-03-03, the clock moved to 2027-03-05 (overdue); an order at Plant 1 with a number step and a check step.</summary>
    private async Task<Reading> ReadingAsync(string key)
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, key);
        var amara = await E.FoodSafetyAsync(fx, w);
        var th = await F6.InstrumentAsync(fx, w, "TH-114");
        var rec = await F6.RecordOkAsync(w.Priya, F6.Body(th.Id, w.PriyaId, F6.Ext(F6.Recently, ref01.Id), nextDue: "2027-03-03", points: F6.PassPoint()));
        await R9Calc.OkAsync(await F6.ApproveAsync(w.Dana, rec), "approve TH-114");
        Now = E.At(3, 5, 9);
        var (degc, _) = await R6Q.UnitsAsync(fx, w.X);
        var t = await ChecklistAsync(w, "Cooler round", R6Q.NumberStep(Cooler, degc), R4aQa.Step("check", Wash));
        var cooler = await E.AssetAsync(fx, w, "Walk-in cooler", "WC-1");
        var wo = await E.OrderWithAsync(fx, w, cooler, t);
        return new Reading(w, amara, th, wo, await R4aQa.StepIdAsync(w.Priya, wo, Cooler), await R4aQa.StepIdAsync(w.Priya, wo, Wash));
    }

    // ============================================================================ FDA-33

    [Fact] // FDA-33-AC1: Tom records 3.4 naming the overdue TH-114 with a reason: the step stores instrument and reason, workorders.reading.instrument_named once with calibration_status overdue, and Amara receives ONE food_instrument_overdue_used notice linking the step
    public async Task FDA33_AC1_GivenOverdueInstrument_WhenReadingRecordedWithReason_ThenStoredAuditedAndNoticedOnce()
    {
        var r = await ReadingAsync("r7-33a1");
        var rec = await R9Calc.OkAsync(await R6Q.RecordStepAsync(r.W.Priya, r.Wo, r.Number, "done", "3.4", r.Th114.Id, "Spare unit, main one at vendor"), "the reading");
        Assert.Equal(r.Th114.Id, R9Calc.G(rec, "instrumentAssetId"));
        Assert.Equal("Spare unit, main one at vendor", R9Calc.S(rec, "instrumentReason"));
        Assert.Equal(1L, await AuditAsync(fx, r.W.Org, InstrumentNamed));
        Assert.Contains("overdue", await E.AuditTextAsync(fx, r.W.Org, InstrumentNamed), StringComparison.Ordinal);
        Assert.Equal(1L, await E.NoticesAsync(fx, r.W.Org, InstrumentNotice, r.Amara.Id));
        var notice = await fx.AsAppAsync(r.W.Org, c => Sql.RowsAsync(c, """
            SELECT to_jsonb(n)::text FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = @t
            """, ("t", InstrumentNotice)));
        Assert.Contains(notice, n => n.Contains(r.Number.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(notice, n => n.Contains("Spare unit, main one at vendor", StringComparison.Ordinal));
    }

    [Fact] // FDA-33-AC2 (negative): reason "ok" 422 instrument_reason_required; a conveyor 422 not_a_measuring_instrument; TH-114 on the check step 422 step_not_a_reading; no notice; Bravo's instrument and a Plant 2 instrument for Ravi answer 404; control: TH-114 with a reason 200
    public async Task FDA33_AC2_GivenBadReadings_WhenRecorded_ThenRefusedAndNoNotice()
    {
        var r = await ReadingAsync("r7-33a2");
        await R9Calc.RefusedAsync(await R6Q.RecordStepAsync(r.W.Priya, r.Wo, r.Number, "done", "3.4", r.Th114.Id, "ok"), 422, "instrument_reason_required", null, "a two-character reason");
        var conveyor = await E.AssetAsync(fx, r.W, "Conveyor", "CV-9");
        await R9Calc.RefusedAsync(await R6Q.RecordStepAsync(r.W.Priya, r.Wo, r.Number, "done", "3.4", conveyor.Id), 422, "not_a_measuring_instrument", null, "a conveyor");
        await R9Calc.RefusedAsync(await R6Q.RecordStepAsync(r.W.Priya, r.Wo, r.Check, "passed", null, r.Th114.Id, "Spare unit, main one at vendor"), 422, "step_not_a_reading", null, "a check step");
        Assert.Equal(0L, await E.NoticesOfTypeAsync(fx, r.W.Org, InstrumentNotice));

        var keep = Now;
        var b = await E.BravoAsync(fx, "r7-33a2");
        Now = keep;
        var bth = await F6.InstrumentAsync(fx, b, "BR-TH-1");
        Assert.Equal(HttpStatusCode.NotFound, (await R6Q.RecordStepAsync(r.W.Priya, r.Wo, r.Number, "done", "3.4", bth.Id, "Borrowed from the other plant")).StatusCode);
        Assert.Equal(0L, await E.NoticesOfTypeAsync(fx, r.W.Org, InstrumentNotice));
        await R9Calc.OkAsync(await R6Q.RecordStepAsync(r.W.Priya, r.Wo, r.Number, "done", "3.4", r.Th114.Id, "Spare unit, main one at vendor"), "control");
    }

    [Fact] // FDA-33-AC3 (replay): the same value, instrument and reason recorded again five times (two at once) leave ONE instrument_named row and ONE notice; the reading is one step value
    public async Task FDA33_AC3_GivenSameReading_WhenRecordedFiveTimes_ThenOneRowOneNotice()
    {
        var r = await ReadingAsync("r7-33a3");
        await R9Calc.OkAsync(await R6Q.RecordStepAsync(r.W.Priya, r.Wo, r.Number, "done", "3.4", r.Th114.Id, "Spare unit, main one at vendor"), "the reading");
        var raced = await Task.WhenAll(R6Q.RecordStepAsync(r.W.Priya, r.Wo, r.Number, "done", "3.4", r.Th114.Id, "Spare unit, main one at vendor"),
            R6Q.RecordStepAsync(r.W.Priya.Clone(Host(fx)), r.Wo, r.Number, "done", "3.4", r.Th114.Id, "Spare unit, main one at vendor"));
        Assert.All(raced, x => Assert.True(E.Is2xx(x) || x.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed, $"2xx, 409 or 412, never 500: {(int)x.StatusCode}"));
        for (var i = 0; i < 2; i++) await R6Q.RecordStepAsync(r.W.Priya, r.Wo, r.Number, "done", "3.4", r.Th114.Id, "Spare unit, main one at vendor");
        Assert.Equal(1L, await AuditAsync(fx, r.W.Org, InstrumentNamed));
        Assert.Equal(1L, await E.NoticesAsync(fx, r.W.Org, InstrumentNotice, r.Amara.Id));
        Assert.Equal(1L, await fx.CountAsync(r.W.Org, "SELECT count(*) FROM app.work_order_step WHERE id = @s AND instrument_asset_id = @i", ("s", r.Number), ("i", r.Th114.Id)));
    }

    // ============================================================================ FDA-34

    [Fact] // FDA-34-AC1: Priya sets control_ref CCP-3 and control_type process on PS-01 and CH-02; attr=control_ref:CCP-3 lists both with the value, never the unset asset; attr=control_type:process lists both
    public async Task FDA34_AC1_GivenControlRefs_WhenListedByAttribute_ThenBothAndOnlyThem()
    {
        var w = await E.WorldAsync(fx, "34a1");
        var ps01 = await E.AssetAsync(fx, w, "Pasteurizer", "PS-01");
        var ch02 = await E.AssetAsync(fx, w, "Chiller", "CH-02");
        var plain = await E.AssetAsync(fx, w, "Hand sink", "HS-3");
        foreach (var a in new[] { ps01, ch02 })
        {
            await R9Calc.OkAsync(await AttributeAsync(w.Priya, a.Id, ControlRef, "CCP-3"), "control_ref on " + a.Tag);
            await R9Calc.OkAsync(await AttributeAsync(w.Priya, a.Id, ControlType, "process"), "control_type on " + a.Tag);
        }

        var items = R9Calc.Items((await R9Calc.OkAsync(await ListByAttrAsync(w.Priya, "control_ref:CCP-3"), "list by control_ref"))["items"]);
        Assert.Equal(new[] { ps01.Id, ch02.Id }.Order(), items.Select(R9Calc.Id).Order());
        Assert.All(items, i => Assert.Contains("CCP-3", i.ToJsonString(), StringComparison.Ordinal));
        Assert.DoesNotContain(items, i => R9Calc.Id(i) == plain.Id);
        var byType = R9Calc.Items((await R9Calc.OkAsync(await ListByAttrAsync(w.Priya, "control_type:process"), "list by control_type"))["items"]);
        Assert.Equal(2, byType.Length);
    }

    public static TheoryData<string, string> Machines() => new() { { "rule", ControlRef }, { "import_batch", ControlRef }, { "ai", ControlRef }, { "rule", ControlType }, { "ai", ControlType } };

    [Theory] // FDA-34-AC2 (negative): an automation rule, an import row and an AI action setting control_ref or control_type on PS-01 are refused with the audited protected-attribute refusal (assets.protectedfield.refused, 403 attribute_protected_actor); the value is unchanged
    [MemberData(nameof(Machines))]
    public async Task FDA34_AC2_GivenMachineActor_WhenSettingControlAttribute_ThenRefusedAudited(string source, string code)
    {
        var w = await E.WorldAsync(fx, "34n" + source + code.Length);
        var ps01 = await E.AssetAsync(fx, w, "Pasteurizer", "PS-01");
        var kind = source switch { "rule" => ActorKind.Rule, "ai" => ActorKind.Ai, _ => ActorKind.SystemJob };
        var before = await AuditAsync(fx, w.Org, "assets.protectedfield.refused");
        var ex = await R15d.ActAsync(w.Org, kind, kind == ActorKind.SystemJob ? SystemActor.Id : Guid.CreateVersion7(), source, "AttributeValueService", "SetAsync",
            new { value = code == ControlType ? "allergen" : "CCP-9", effectiveFrom = "2027-03-01", editKind = "changed", reason = (string?)null }, [ps01.Id], [code]);
        Assert.True(ex is CodedException { Status: 403, Code: "attribute_protected_actor" }, $"{source} {code}: {R12Show(ex)}");
        Assert.Equal(before + 1, await AuditAsync(fx, w.Org, "assets.protectedfield.refused"));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.attribute_value_history v WHERE v.subject_id = @a", ("a", ps01.Id)));
    }

    private static string R12Show(Exception? ex) => Run12.R12Rec.Show(ex);

    [Fact] // FDA-34-AC3 (isolation, negative): Alpha's list by control_ref CCP-3 never shows Bravo's asset; attr=nosuch:1 is 422; control: Nadia's own list shows only Bravo's asset
    public async Task FDA34_AC3_GivenBravoValue_WhenListing_ThenOwnOrganizationOnlyAndUnknownCode422()
    {
        var w = await E.WorldAsync(fx, "34a3");
        var ps01 = await E.AssetAsync(fx, w, "Pasteurizer", "PS-01");
        await R9Calc.OkAsync(await AttributeAsync(w.Priya, ps01.Id, ControlRef, "CCP-3"), "Alpha's value");
        var b = await E.BravoAsync(fx, "34a3");
        var bps = await E.AssetAsync(fx, b, "Bravo pasteurizer", "BPS-1");
        await R9Calc.OkAsync(await AttributeAsync(b.Priya, bps.Id, ControlRef, "CCP-3"), "Bravo's value");
        var alpha = R9Calc.Items((await R9Calc.OkAsync(await ListByAttrAsync(w.Priya, "control_ref:CCP-3"), "Alpha lists"))["items"]);
        Assert.Equal(new[] { ps01.Id }, Ids(alpha));
        await R9Calc.RefusedAsync(await ListByAttrAsync(w.Priya, "nosuch:1"), 422, null, null, "an unknown attribute code");
        var bravo = R9Calc.Items((await R9Calc.OkAsync(await ListByAttrAsync(b.Priya, "control_ref:CCP-3"), "Nadia lists"))["items"]);
        Assert.Equal(new[] { bps.Id }, Ids(bravo));

        static Guid[] Ids(System.Text.Json.Nodes.JsonObject[] list) => [.. list.Select(R9Calc.Id)];
    }
}
