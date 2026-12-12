using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15g;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R7, FDA-41 (a failed step, an approved out-of-tolerance calibration or a broken part OFFERS a correction or a corrective action; a draft
/// exists only after a person confirms; one draft per source and type; wrong source 422 draft_not_offered; non-person callers refused; isolation;
/// "Records opened from this" by-source). Red first. Contract: R15g G1, G3, G4. PD28, RC14, R7-7. Synthetic data only; fixed dates (2027).
/// </summary>
public sealed class Run15R7DraftFromTests(TestDatabase fx)
{
    private sealed record StepWorld(E.W W, People P, Guid Wo, Guid Step, Guid Passed);

    /// <summary>An order on a Plant 1 asset carrying the shipped template whose check step lists on_fail_record_types (G4), started.</summary>
    private async Task<StepWorld> StepWorldAsync(string key)
    {
        var w = await E.WorldAsync(fx, key);
        var p = await PeopleAsync(fx, w);
        var (template, label) = OfferStep();
        var line = await E.AssetAsync(fx, w, "Metal detector line 2", "MD-02");
        var wo = await E.OrderWithAsync(fx, w, line, await E.TemplateIdAsync(fx, w, template));
        var step = await R4aQa.StepIdAsync(w.Priya, wo, label);
        var plain = await ChecklistAsync(w, "Line check", R4aQa.Step("check", "Guard in place"));
        var wo2 = await E.OrderWithAsync(fx, w, line, plain);
        var passed = await R4aQa.StepIdAsync(w.Priya, wo2, "Guard in place");
        await R4aQa.RecordOkAsync(w.Priya, wo2, passed, "passed");
        return new StepWorld(w, p, wo, step, passed);
    }

    [Fact] // FDA-41-AC1: the failure alone creates ZERO pack records and the step view shows the two offers; after the confirm exactly one draft corrective action exists, trigger_kind failed_step, linked work_order_step to the step, listed by by-source
    public async Task FDA41_AC1_GivenFailedPackStep_WhenConfirmed_ThenOneDraftOnlyAfterConfirm()
    {
        var s = await StepWorldAsync("41a1");
        var before = await fx.CountAsync(s.W.Org, "SELECT count(*) FROM app.pack_record");
        await R9Calc.OkAsync(await FailAsync(s.W.Priya, s.Wo, s.Step), "Tom records the step failed");
        Assert.Equal(before, await fx.CountAsync(s.W.Org, "SELECT count(*) FROM app.pack_record"));
        var offers = Offers(await StepViewAsync(s.W.Priya, s.Wo, s.Step));
        Assert.Contains(offers, o => R9Calc.S(o, "recordTypeCode") == E.C(s.W, CaType));
        Assert.Contains(offers, o => R9Calc.S(o, "recordTypeCode") == E.C(s.W, CorrectionType));

        await R12Rec.CreatedAsync(await DraftFromAsync(s.P.Tom.Client, DraftBody("step", s.Step, E.C(s.W, CaType), "tom-md-1")), "Tom confirms the corrective action");
        var id = Assert.Single(await BySourceRefAsync(fx, s.W.Org, DraftRef("step", s.Step, E.C(s.W, CaType))));
        Assert.Equal(1L, await RecordsOfAsync(fx, s.W, CaType));
        Assert.Equal("draft", await StatusOfAsync(fx, s.W.Org, id));
        Assert.Equal("failed_step", R2Pack.Field(await R2Pack.GetAsync(s.P.Tom.Client, id), "trigger_kind"));
        Assert.Equal(1L, await LinksAsync(fx, s.W.Org, id, "work_order_step", s.Step));
        Assert.Contains(await BySourceOkAsync(s.P.Tom.Client, "step", s.Step), r => R9Calc.Id(r) == id);
        Assert.Equal(1L, await AuditAsync(fx, s.W.Org, DraftCreated));
    }

    [Fact] // FDA-41-AC2 (replay, negative): the confirm sent five times (two at once) gives one record; a passed step answers 422 draft_not_offered; a request carrying source_kind/source_id in the fields of a generic create is refused 422 (written once by draft-from only)
    public async Task FDA41_AC2_GivenReplayAndPassedStep_WhenDraftFrom_ThenOneRecordAndNotOffered()
    {
        var s = await StepWorldAsync("41a2");
        await R9Calc.OkAsync(await FailAsync(s.W.Priya, s.Wo, s.Step), "the step fails");
        var body = DraftBody("step", s.Step, E.C(s.W, CaType), "tom-md-2");
        var raced = await Task.WhenAll(DraftFromAsync(s.P.Tom.Client, body), DraftFromAsync(s.P.Tom.Client.Clone(Host(fx)), body));
        Assert.All(raced, r => Assert.True(E.Is2xx(r) || r.StatusCode == HttpStatusCode.Conflict, $"a raced confirm answers 2xx or 409, never 500: {(int)r.StatusCode}"));
        for (var i = 0; i < 3; i++) Assert.True(E.Is2xx(await DraftFromAsync(s.P.Tom.Client, body)), "a replay answers the same record");
        Assert.Equal(1L, await RecordsOfAsync(fx, s.W, CaType));
        Assert.Equal(1L, await AuditAsync(fx, s.W.Org, DraftCreated));

        await R9Calc.RefusedAsync(await DraftFromAsync(s.P.Tom.Client, DraftBody("step", s.Passed, E.C(s.W, CaType))), 422, DraftNotOffered, null, "a passed step");
        var fields = CaFields(Now.AddHours(-1));
        fields["source_kind"] = "step";
        fields["source_id"] = s.Step.ToString();
        await R9Calc.RefusedAsync(await R2Pack.CreateAsync(s.P.Tom.Client, Body(s.W, CaType, "CA-FORGED", fields)), 422, null, null, "a create carrying the write-once source fields");
        Assert.Equal(1L, await RecordsOfAsync(fx, s.W, CaType));
    }

    [Theory] // FDA-41-AC2 (negative): service account, rule, AI, job, import and sync callers of draft-from are refused 403 with ONE records.regulatedaction.refused row each (or food.action.draft_refused where the route refused first); nothing created
    [MemberData(nameof(NonPersonSources), MemberType = typeof(R15g))]
    public async Task FDA41_AC2_GivenNonPersonActor_WhenDraftFrom_ThenRefusedOneRow(string key)
    {
        var (kind, source, dbKind) = NonPerson(key);
        var s = await StepWorldAsync("41n" + Math.Abs(key.GetHashCode(StringComparison.Ordinal) % 9973));
        await R9Calc.OkAsync(await FailAsync(s.W.Priya, s.Wo, s.Step), "the step fails");
        var type = R3Sig.TypeNamed("PackRecordDraftFromService")
                   ?? AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name?.StartsWith("Wrenchwell", StringComparison.Ordinal) == true)
                       .SelectMany(a => { try { return a.GetTypes(); } catch (System.Reflection.ReflectionTypeLoadException e) { return e.Types.OfType<Type>(); } })
                       .FirstOrDefault(t => t.IsClass && t.GetMethod("DraftFromAsync") is not null);
        Assert.True(type is not null, "G3: the draft-from service exists (a class with DraftFromAsync)");
        var before = await AuditAsync(fx, s.W.Org, RegulatedRefused) + await AuditAsync(fx, s.W.Org, DraftRefused);
        var ex = await R15d.ActAsync(s.W.Org, kind, ActorOf(kind, s.P.Tom.Id), source, type!.Name, "DraftFromAsync",
            new { sourceKind = "step", sourceId = s.Step, recordTypeCode = E.C(s.W, CaType), clientRecordKey = "machine" });
        Assert.True(ex is CodedException { Status: 403 }, $"{key}: refused 403: {R12Rec.Show(ex)}");
        Assert.Equal(before + 1, await AuditAsync(fx, s.W.Org, RegulatedRefused) + await AuditAsync(fx, s.W.Org, DraftRefused));
        var rows = (await AuditRowsAsync(fx, s.W.Org, RegulatedRefused)).Concat(await AuditRowsAsync(fx, s.W.Org, DraftRefused)).ToList();
        Assert.Contains(rows, r => r.StartsWith(dbKind + "|", StringComparison.Ordinal));
        Assert.Equal(0L, await RecordsOfAsync(fx, s.W, CaType));
    }

    [Fact] // FDA-41-AC3: Rita drafts a correction from the approved out-of-tolerance CAL-0042 (one linked draft) and from the approved passing CAL-0043 (422 draft_not_offered); Tom drafting from Bravo's failed step id is 404 with the unknown-id body; Nadia reading Alpha's draft is 404; by-source for CAL-0042 shows the draft and for Bravo's id shows nothing to Alpha
    public async Task FDA41_AC3_GivenCalibrationSourcesAndBravo_WhenDrafting_ThenOfferedOnlyForOutOfToleranceAndIsolated()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r7-41a3");
        var p = await PeopleAsync(fx, w);
        var th = await F6.InstrumentAsync(fx, w, "TH-42");
        var cal42 = await F6.RecordOkAsync(w.Priya, F6.FailBody(th.Id, w.PriyaId, ref01.Id));
        await R9Calc.OkAsync(await F6.ApproveAsync(w.Dana, cal42), "approve CAL-0042");
        var th43 = await F6.InstrumentAsync(fx, w, "TH-43");
        var cal43 = await F6.RecordOkAsync(w.Priya, F6.PassBody(th43.Id, w.PriyaId, ref01.Id));
        await R9Calc.OkAsync(await F6.ApproveAsync(w.Dana, cal43), "approve CAL-0043");
        Assert.Equal(0L, await RecordsOfAsync(fx, w, CorrectionType) + await RecordsOfAsync(fx, w, CaType));

        var draft = R9Calc.Id(await R12Rec.CreatedAsync(await DraftFromAsync(p.Rita.Client, DraftBody("calibration", cal42, E.C(w, CorrectionType))), "a correction from CAL-0042"));
        Assert.Equal(1L, await LinksAsync(fx, w.Org, draft, "calibration_record", cal42));
        await R9Calc.RefusedAsync(await DraftFromAsync(p.Rita.Client, DraftBody("calibration", cal43, E.C(w, CorrectionType))), 422, DraftNotOffered, null, "a passing record");

        var keep = Now;
        var b = await E.BravoAsync(fx, "41a3");
        Now = keep;
        var bline = await E.AssetAsync(fx, b, "Bravo line", "BL-1");
        var bplain = await ChecklistAsync(b, "Bravo check", R4aQa.Step("check", "Bravo guard"));
        var bwo = await E.OrderWithAsync(fx, b, bline, bplain);
        var bstep = await R4aQa.StepIdAsync(b.Priya, bwo, "Bravo guard");
        await R9Calc.OkAsync(await FailAsync(b.Priya, bwo, bstep), "Bravo's step fails");
        await E.SameNotFoundAsync(() => DraftFromAsync(p.Tom.Client, DraftBody("step", Guid.CreateVersion7(), E.C(w, CaType))),
            () => DraftFromAsync(p.Tom.Client, DraftBody("step", bstep, E.C(w, CaType))), "Tom drafts from Bravo's step");
        await E.SameNotFoundAsync(() => b.Priya.GetAsync($"{PackRecords}/{Guid.CreateVersion7()}"), () => b.Priya.GetAsync($"{PackRecords}/{draft}"), "Nadia reads Alpha's draft");
        Assert.Contains(await BySourceOkAsync(p.Rita.Client, "calibration", cal42), r => R9Calc.Id(r) == draft);
        var foreign = await BySourceAsync(p.Rita.Client, "step", bstep);
        Assert.True(foreign.StatusCode == HttpStatusCode.NotFound || (foreign.IsSuccessStatusCode && R9Calc.Items((await R9Calc.OkAsync(foreign, "by-source foreign"))["items"]).Length == 0),
            $"by-source for Bravo's id shows nothing to Alpha: {(int)foreign.StatusCode}");
        Assert.Equal(1L, await RecordsOfAsync(fx, w, CorrectionType) + await RecordsOfAsync(fx, w, CaType));
    }

    [Fact] // FDA-41 / PD28 (broken part source, R7-7): the R5 broken-part record's offer becomes available once the R7 type exists; the record alone creates no corrective action; the person's confirm (sourceKind pack_record) creates one draft trigger_kind broken_part linked pack_record
    public async Task FDA41_PD28_GivenBrokenPartRecord_WhenConfirmed_ThenOneDraftOnlyAfterConfirm()
    {
        var w = await E.WorldAsync(fx, "41bp");
        var p = await PeopleAsync(fx, w);
        var fp = await E.AssetAsync(fx, w, "Filler pump", "FP-12");
        await E.FlagOkAsync(w.Priya, fp.Id, E.FlagContact);
        var answer = await R9Calc.OkAsync(await E.BrokenAsync(w.Dana, E.BrokenBody(w.Plant1, fp.Id, key: "dana-bp-1")), "record the missing bolt");
        var broken = R9Calc.Id(answer);
        var offer = (answer["offers"] as System.Text.Json.Nodes.JsonArray)?.OfType<System.Text.Json.Nodes.JsonObject>().FirstOrDefault();
        Assert.True(offer is not null && ((bool?)offer["available"] == true), "the corrective action offer is available once fda_corrective_action exists: " + answer.ToJsonString());
        Assert.Equal(0L, await RecordsOfAsync(fx, w, CaType));
        await R12Rec.CreatedAsync(await DraftFromAsync(p.Lena.Client, DraftBody("pack_record", broken, E.C(w, CaType))), "Lena confirms the offer");
        var id = Assert.Single(await BySourceRefAsync(fx, w.Org, DraftRef("pack_record", broken, E.C(w, CaType))));
        Assert.Equal("broken_part", R2Pack.Field(await R2Pack.GetAsync(p.Lena.Client, id), "trigger_kind"));
        Assert.Equal(1L, await LinksAsync(fx, w.Org, id, "pack_record", broken));
    }
}
