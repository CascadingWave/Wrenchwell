using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15g;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R3, FX16-8 (Run 15 final review C1; spec R3 4.7; F1814): a draft opened from a source and a reclassified record carry the FIELD
/// late_reason only when the record is a late entry, so the field (printed and exported) and the ROW column late_reason/late_entry (set by the
/// occurrence block) agree. Late = PackOccurrenceRule.IsLate(found-at, server now, food.late_margin_minutes read through PackSettingReads at the
/// record's site; unresolved: the pack default 60 (food.pack.json); still null: NOT late, as PackRecordService.OccurrenceAsync). Clock pinned
/// (R9Clk.Now, Plant 1 in America/Chicago, 2027-03-02). Red first: AC1 and the first half of AC3 (the field is present on a record entered in
/// time); AC2, the second half of AC3 and AC4 are pins. Not tested here: the printed form and export lines (they print the field this test
/// reads), the null-margin branch (no shipped content leaves the margin unresolved; Developer decision F1814 recorded).
/// </summary>
public sealed class Run16RoundR3FoodLateReasonTests(TestDatabase fx)
{
    private sealed record StepWorld(E.W W, People P, Guid Wo, Guid Step);

    /// <summary>An order on a Plant 1 asset carrying the shipped template whose check step offers a corrective action and a correction (G4 of R15g).</summary>
    private async Task<StepWorld> StepWorldAsync(string key)
    {
        var w = await E.WorldAsync(fx, "r16r3-" + key);
        var p = await PeopleAsync(fx, w);
        var (template, label) = OfferStep();
        var line = await E.AssetAsync(fx, w, "Metal detector line 3", "MD-03");
        var wo = await E.OrderWithAsync(fx, w, line, await E.TemplateIdAsync(fx, w, template));
        var step = await R4aQa.StepIdAsync(w.Priya, wo, label);
        return new StepWorld(w, p, wo, step);
    }

    private async Task MoveAsync(E.W w, DateTimeOffset to)
    {
        Now = to;
        await KeepSessionsAsync(fx, w.Org);
    }

    private static async Task<string?> FieldAsync(ApiClient c, Guid id) => R2Pack.Field(await R2Pack.GetAsync(c, id), "late_reason");

    [Fact] // FX16-8-AC1 (red first: the field is set unconditionally today): a failed step recorded at 10:00, the confirm at 10:20 (margin 60): the draft corrective action has no late_reason field and late_entry false
    public async Task FX16_8_AC1_GivenDraftWithinMargin_WhenConfirmed_ThenNoLateReason()
    {
        var s = await StepWorldAsync("lr1");
        await MoveAsync(s.W, E.At(3, 2, 10));
        await R9Calc.OkAsync(await FailAsync(s.W.Priya, s.Wo, s.Step), "the step fails at 10:00");
        await MoveAsync(s.W, E.At(3, 2, 10, 20));
        var id = R9Calc.Id(await R12Rec.CreatedAsync(await DraftFromAsync(s.P.Tom.Client, DraftBody("step", s.Step, E.C(s.W, CaType), "mia-lr1")), "Mia confirms at 10:20"));
        Assert.Null(await FieldAsync(s.P.Tom.Client, id));
        var row = await RowAsync(fx, s.W.Org, id);
        Assert.Equal("false", R9Calc.S(row, "late_entry"));
        Assert.Null(R9Calc.S(row, "late_reason"));
    }

    [Fact] // FX16-8-AC2 (pin): the same step and the confirm at 12:30 (150 minutes later): late_entry true and the factual sentence "Opened from the step recorded at ... when a person confirmed the offer."
    public async Task FX16_8_AC2_GivenDraftPastMargin_WhenConfirmed_ThenLateReasonInFact()
    {
        var s = await StepWorldAsync("lr2");
        await MoveAsync(s.W, E.At(3, 2, 10));
        await R9Calc.OkAsync(await FailAsync(s.W.Priya, s.Wo, s.Step), "the step fails at 10:00");
        await MoveAsync(s.W, E.At(3, 2, 12, 30));
        var id = R9Calc.Id(await R12Rec.CreatedAsync(await DraftFromAsync(s.P.Tom.Client, DraftBody("step", s.Step, E.C(s.W, CaType), "mia-lr2")), "Mia confirms at 12:30"));
        var field = await FieldAsync(s.P.Tom.Client, id);
        Assert.NotNull(field);
        Assert.StartsWith("Opened from the step recorded at ", field, StringComparison.Ordinal);
        Assert.EndsWith(" when a person confirmed the offer.", field, StringComparison.Ordinal);
        var row = await RowAsync(fx, s.W.Org, id);
        Assert.Equal("true", R9Calc.S(row, "late_entry"));
        Assert.Equal(field, R9Calc.S(row, "late_reason"));
    }

    [Fact] // FX16-8-AC3 (first half red first): a correction found at 09:00 reclassified at 09:30 has a copy with NO late_reason (field absent, late_entry false)
    public async Task FX16_8_AC3_GivenReclassifyWithinMargin_WhenReclassified_ThenNoLateReason()
    {
        var w = await E.WorldAsync(fx, "r16r3-lr3a", E.At(3, 2, 9));
        var p = await PeopleAsync(fx, w);
        var found = E.At(3, 2, 9);
        var c = await CreateOkAsync(p.Tom.Client, Body(w, CorrectionType, "C-1601", CorrectionFields(found, "Allergen label missing on one case")), "a correction found at 09:00");
        await OpenAsync(p.Tom.Client, c);
        await MoveAsync(w, E.At(3, 2, 9, 30));
        await R9Calc.OkAsync(await ReclassifyAsync(p.Lena.Client, c, E.C(w, CaType)), "reclassified at 09:30");
        var target = Assert.Single(await BySourceRefAsync(fx, w.Org, "reclassify:" + c));
        Assert.Null(await FieldAsync(p.Lena.Client, target));
        var row = await RowAsync(fx, w.Org, target);
        Assert.Equal("false", R9Calc.S(row, "late_entry"));
    }

    [Fact] // FX16-8-AC3 (second half, pin): a correction found at 09:00 reclassified at 12:00 has "Reclassified from record <id> by a person; the found-at is the original record's." and late_entry true
    public async Task FX16_8_AC3_GivenReclassifyPastMargin_WhenReclassified_ThenReclassifySentence()
    {
        var w = await E.WorldAsync(fx, "r16r3-lr3b", E.At(3, 2, 9));
        var p = await PeopleAsync(fx, w);
        var found = E.At(3, 2, 9);
        var c = await CreateOkAsync(p.Tom.Client, Body(w, CorrectionType, "C-1602", CorrectionFields(found, "Allergen label missing on one case")), "a correction found at 09:00");
        await OpenAsync(p.Tom.Client, c);
        await MoveAsync(w, E.At(3, 2, 12));
        await R9Calc.OkAsync(await ReclassifyAsync(p.Lena.Client, c, E.C(w, CaType)), "reclassified at 12:00");
        var target = Assert.Single(await BySourceRefAsync(fx, w.Org, "reclassify:" + c));
        Assert.Equal($"Reclassified from record {c:D} by a person; the found-at is the original record's.", await FieldAsync(p.Lena.Client, target));
        Assert.Equal("true", R9Calc.S(await RowAsync(fx, w.Org, target), "late_entry"));
    }

    [Fact] // FX16-8-AC4 (replay and isolation): the in-time confirm sent twice with the same key gives one record and one food.action.draft_created row (no late_reason); Bravo's administrator confirming Alpha's step is 404 and nothing is written
    public async Task FX16_8_AC4_GivenReplayAndBravo_WhenConfirming_ThenOneRecordAnd404()
    {
        var s = await StepWorldAsync("lr4");
        await MoveAsync(s.W, E.At(3, 2, 10));
        await R9Calc.OkAsync(await FailAsync(s.W.Priya, s.Wo, s.Step), "the step fails at 10:00");
        await MoveAsync(s.W, E.At(3, 2, 10, 20));
        var body = DraftBody("step", s.Step, E.C(s.W, CaType), "mia-lr4");
        var first = R9Calc.Id(await R12Rec.CreatedAsync(await DraftFromAsync(s.P.Tom.Client, body), "first confirm"));
        Assert.True(E.Is2xx(await DraftFromAsync(s.P.Tom.Client, body)), "the replay answers the same record");
        Assert.Equal(1L, await RecordsOfAsync(fx, s.W, CaType));
        Assert.Equal(1L, await AuditAsync(fx, s.W.Org, DraftCreated));
        Assert.Null(await FieldAsync(s.P.Tom.Client, first));

        var b = await E.BravoAsync(fx, "r16r3-lr4");
        await KeepSessionsAsync(fx, s.W.Org);
        var before = await fx.CountAsync(b.Org, "SELECT count(*) FROM app.pack_record");
        var res = await DraftFromAsync(b.Priya, DraftBody("step", s.Step, E.C(b, CaType), "bravo-lr4"));
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal(before, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.pack_record"));
        Assert.Equal(1L, await RecordsOfAsync(fx, s.W, CaType));
    }
}
