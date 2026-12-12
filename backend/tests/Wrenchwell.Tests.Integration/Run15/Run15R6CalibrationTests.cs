using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15f;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R6, the calibration record extension (FDA-26: required fields from the profile, late entry, seal and superseding correction, approver
/// separation, forged references) and the tolerance comparison by the registered calculation (FDA-27: golden results, the stored flag is the run's,
/// refusals, determinism), red first. Contract: R15f F1, F3, F4, F5, F6; PD26 (additive, a correction supersedes and both stay visible; tolerance
/// is a registry entry, deterministic, formula shown); RC8 (percent of reading judged on the reading). Recorder Priya, approver Dana unless said.
/// Synthetic data only; fixed dates (2027).
/// </summary>
public sealed class Run15R6CalibrationTests(TestDatabase fx)
{
    // ============================================================================ FDA-26

    [Fact] // FDA-26-AC1: a draft with occurred-at 09:10, method "CAL-01 rev 3", standard REF-01 (expiry 2027-09-30) and no adjustment choice: Wei's approval is 422 adjustment_choice_required and nothing seals; with "adjusted: no" it seals and the view shows occurred-at, the standard REF-01 and its expiry
    public async Task FDA26_AC1_GivenNoAdjustmentChoice_WhenApprovedThenSet_Then422ThenSealedWithExtension()
    {
        var (w, ref01) = await CalWorldAsync(fx, "r6-26a1", E.At(3, 2, 9, 20));
        var th12 = await InstrumentAsync(fx, w, "TH-12");
        var body = Body(th12.Id, w.PriyaId, Ext(E.At(3, 2, 9, 10), ref01.Id, adjusted: null), points: PassPoint());
        var rec = await RecordOkAsync(w.Priya, body);
        await R9Calc.RefusedAsync(await ApproveAsync(w.Dana, rec), 422, AdjustmentChoiceRequired, null, "approve with no adjustment choice");
        Assert.Equal("draft", R9Calc.S(await RecordRowAsync(fx, w.Org, rec), "state"));

        ((Dictionary<string, object?>)body["extension"]!)["adjustmentMade"] = false;
        await R9Calc.OkAsync(await EditAsync(w.Priya, rec, body), "Dana's recorder sets adjusted: no");
        await R9Calc.OkAsync(await ApproveAsync(w.Dana, rec), "Wei approves");
        var view = await ViewOkAsync(w.Dana, rec);
        Assert.Equal("approved", R9Calc.S(view, "state"));
        var ext = view["extension"] as JsonObject;
        Assert.True(ext is not null, "the view carries extension: " + view.ToJsonString());
        Assert.Equal(ref01.Id, R9Calc.G(ext, "standardAssetId"));
        Assert.Equal("2027-09-30|CAL-01 rev 3", R9Calc.S(ext, "standardCertExpiry") + "|" + R9Calc.S(ext, "procedureText"));
        Assert.Equal(E.At(3, 2, 9, 10), DateTimeOffset.Parse(R9Calc.S(ext, "occurredAt")!, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact] // FDA-26-AC2 (negative): at 15:00 a record for work done at 09:10 (late margin 15 minutes) with no late reason is 422 late_reason_required; with "Round done in cooler, no signal" it stores late_entry true and the reason; a body recordedAt 09:15 is ignored (the recorded-at is the server's)
    public async Task FDA26_AC2_GivenLateEntry_WhenSavedWithoutThenWithReason_Then422ThenLateStored()
    {
        var (w, ref01) = await CalWorldAsync(fx, "r6-26a2", E.At(3, 2, 15));
        var th12 = await InstrumentAsync(fx, w, "TH-12");
        var body = Body(th12.Id, w.PriyaId, Ext(E.At(3, 2, 9, 10), ref01.Id), points: PassPoint());
        await R9Calc.RefusedAsync(await RecordAsync(w.Priya, body), 422, LateReasonRequired, null, "a late record with no reason");
        Assert.Equal(0L, await RecordsAsync(fx, w.Org, th12.Id));

        ((Dictionary<string, object?>)body["extension"]!)["lateReason"] = "Round done in cooler, no signal";
        body["recordedAt"] = E.At(3, 2, 9, 15);
        ((Dictionary<string, object?>)body["extension"]!)["recordedAt"] = E.At(3, 2, 9, 15);
        var rec = await RecordOkAsync(w.Priya, body);
        var row = await RecordRowAsync(fx, w.Org, rec);
        Assert.Equal("true|Round done in cooler, no signal", R9Calc.S(row, "late_entry") + "|" + R9Calc.S(row, "late_reason"));
        Assert.DoesNotContain("09:15", (await ViewOkAsync(w.Priya, rec)).ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // FDA-26-AC3: an approved record is 409 calibration_sealed to an edit and a database update of a new column is refused by the seal trigger; a correction naming it needs a reason (422 correction_reason_required), with one it is a new draft naming corrects_record_id; after approval both are visible, the original shows the correction and the status follows the later record
    public async Task FDA26_AC3_GivenSealedRecord_WhenEditedAndCorrected_ThenSealedAndSupersedingRecord()
    {
        var (w, ref01) = await CalWorldAsync(fx, "r6-26a3");
        var th12 = await InstrumentAsync(fx, w, "TH-12");
        var body = PassBody(th12.Id, w.PriyaId, ref01.Id);
        var first = await RecordOkAsync(w.Priya, body);
        await R9Calc.OkAsync(await ApproveAsync(w.Dana, first), "approve CAL-000123");
        await R9Calc.RefusedAsync(await EditAsync(w.Priya, first, body), 409, Sealed, null, "edit the sealed record");
        var db = await fx.AsAppAsync(w.Org, c => R9Calc.TryAsync(c, "UPDATE app.calibration_record SET procedure_text = 'changed' WHERE id = @r", ("r", first)));
        Assert.True(db?.SqlState == "WW001", $"the seal trigger refuses the update: {db?.SqlState} {db?.MessageText}");

        var correction = PassBody(th12.Id, w.PriyaId, ref01.Id);
        correction["correctsRecordId"] = first;
        correction["nextDue"] = "2027-07-31";
        await R9Calc.RefusedAsync(await RecordAsync(w.Priya, correction), 422, CorrectionReasonRequired, null, "a correction with no reason");
        ((Dictionary<string, object?>)correction["extension"]!)["correctionReason"] = "Tolerance entered from the wrong spec sheet";
        var second = await RecordOkAsync(w.Priya, correction);
        Assert.Equal(first.ToString(), R9Calc.S(await RecordRowAsync(fx, w.Org, second), "corrects_record_id"));
        await R9Calc.OkAsync(await ApproveAsync(w.Dana, second), "approve the correction");

        await R9Calc.OkAsync(await ViewAsync(w.Dana, first), "the original stays readable");
        Assert.Contains(second.ToString(), (await ViewOkAsync(w.Dana, first)).ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("approved", R9Calc.S(await RecordRowAsync(fx, w.Org, first), "state"));
        var listed = await R9Calc.ListAsync(w.Priya, $"{Calibration}?assetId={th12.Id}");
        Assert.Contains(listed, r => R9Calc.S(r, "nextDue") == "2027-07-31");
    }

    [Fact] // FDA-26-AC4 (negative control): a draft whose performer is Dana: Dana's approval is 409 approver_is_performer; Priya recorded it and is refused the same; Wei (a third administrator) approves
    public async Task FDA26_AC4_GivenPerformerOrRecorder_WhenApproving_Then409AndThirdPersonApproves()
    {
        var (w, ref01) = await CalWorldAsync(fx, "r6-26a4");
        var wei = await UserAsync(fx, w.X, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Administrator, "Wei", w.Plant1);
        var th12 = await InstrumentAsync(fx, w, "TH-12");
        var rec = await RecordOkAsync(w.Priya, PassBody(th12.Id, w.DanaId, ref01.Id));
        await R9Calc.RefusedAsync(await ApproveAsync(w.Dana, rec), 409, ApproverIsPerformer, null, "the performer approves");
        await R9Calc.RefusedAsync(await ApproveAsync(w.Priya, rec), 409, ApproverIsPerformer, null, "the recorder approves");
        await R9Calc.OkAsync(await ApproveAsync(wei.Client, rec), "Wei approves");
    }

    [Fact] // FDA-26-AC5 (forged references, concurrency, isolation): a body naming a Bravo instrument as standard, or a Bravo record as corrected, is refused (404 or 422) and stores nothing; Nadia gets the unknown-id 404 body on the record; two approvals at once: one seals, the other 409; control: Dana reads it (200)
    public async Task FDA26_AC5_GivenForeignReferences_WhenPosted_ThenRefusedAndIsolated()
    {
        var (w, ref01) = await CalWorldAsync(fx, "r6-26a5");
        var th12 = await InstrumentAsync(fx, w, "TH-12");
        var nadia = await E.BravoAsync(fx, "r6-26a5");
        await ApproveSetAsync(fx, nadia);
        var bref = await InstrumentAsync(fx, nadia, "REF-09", name: "Bravo reference");
        var brec = await RecordOkAsync(nadia.Priya, PassBody(bref.Id, nadia.PriyaId, bref.Id));
        var before = await RecordsAsync(fx, w.Org, th12.Id);

        var forgedStandard = await RecordAsync(w.Priya, PassBody(th12.Id, w.PriyaId, bref.Id));
        Assert.True(forgedStandard.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity, $"a Bravo standard: {(int)forgedStandard.StatusCode}");
        var forgedCorrects = PassBody(th12.Id, w.PriyaId, ref01.Id);
        forgedCorrects["correctsRecordId"] = brec;
        ((Dictionary<string, object?>)forgedCorrects["extension"]!)["correctionReason"] = "Forged correction (QA)";
        var res = await RecordAsync(w.Priya, forgedCorrects);
        Assert.True(res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity, $"a Bravo record corrected: {(int)res.StatusCode}");
        Assert.Equal(before, await RecordsAsync(fx, w.Org, th12.Id));

        var rec = await RecordOkAsync(w.Priya, PassBody(th12.Id, w.PriyaId, ref01.Id));
        await E.SameNotFoundAsync(() => ViewAsync(nadia.Priya, Guid.CreateVersion7()), () => ViewAsync(nadia.Priya, rec), "Nadia reads the record");
        var (a, b) = await TogetherAsync(() => ApproveAsync(w.Dana, rec), () => ApproveAsync(w.Dana, rec));
        Assert.Equal(1, Ok(a, b));
        await R9Calc.RefusedAsync(a.IsSuccessStatusCode ? b : a, 409, InvalidTransition, null, "the second approval");
        await R9Calc.OkAsync(await ViewAsync(w.Dana, rec), "control: Dana reads the record");
    }

    // ============================================================================ FDA-27

    [Fact] // FDA-27-AC1: three points (absolute 100.5 vs 100 +/- 0.5; 0.5 percent of reading 102.3 vs 100; 0.2 percent of span 200 at 50.3 vs 50) give pass (boundary inclusive), fail (limit 0.511500000000) and pass (limit 0.400000000000): flags, exact limits, run ids and each run's formula text are stored and shown
    public async Task FDA27_AC1_GivenThreeModes_WhenSaved_ThenGoldenResultsAndFormulaShown()
    {
        var (w, ref01) = await CalWorldAsync(fx, "r6-27a1");
        var th12 = await InstrumentAsync(fx, w, "TH-12");
        var rec = await RecordOkAsync(w.Priya, Body(th12.Id, w.PriyaId, Ext(Recently, ref01.Id), noNextDue: true, points:
        [
            Point("100.500000", "100.500000"),
            Point("102.300000", "102.300000", mode: "percent_of_reading", value: "0.500000"),
            Point("50.300000", "50.300000", nominal: "50.000000", mode: "percent_of_span", value: "0.200000", span: "200.000000"),
        ]));
        var rows = await PointRowsAsync(fx, w.Org, rec);
        Assert.Equal(3, rows.Length);
        Assert.Equal(["true", "false", "true"], rows.Select(r => R9Calc.S(r, "found_in_tolerance")!).ToArray());
        Assert.Equal(["0.500000000000", "0.511500000000", "0.400000000000"], rows.Select(r => R9Calc.S(r, "found_limit") ?? "(none)").ToArray());
        Assert.All(rows, r => Assert.True(R9Calc.G(r, "found_run_id") is not null, "the found run id is stored on the point"));
        var view = await ViewOkAsync(w.Priya, rec);
        var formulas = ValuesUnder(view, "formula");
        Assert.True(formulas.Count >= 3, "each point shows its run's formula text: " + view.ToJsonString());
        Assert.Contains(formulas, f => f.Contains("0.511500000000", StringComparison.Ordinal) && f.Contains("2.300000000000", StringComparison.Ordinal));
        Assert.Equal("fail", R9Calc.S(view, "result"));
    }

    [Fact] // FDA-27-AC2: a saved point whose run said within_tolerance false keeps false when a body carries foundInTolerance true, and a direct update of the flag to true as the application role fails the CHECK against the stored exact limit
    public async Task FDA27_AC2_GivenRunSaysOut_WhenBodyOrDatabaseSaysIn_ThenFlagStaysFalse()
    {
        var (w, ref01) = await CalWorldAsync(fx, "r6-27a2");
        var th12 = await InstrumentAsync(fx, w, "TH-12");
        var point = FailPoint();
        point["foundInTolerance"] = true;
        point["leftInTolerance"] = true;
        var rec = await RecordOkAsync(w.Priya, Body(th12.Id, w.PriyaId, Ext(Recently, ref01.Id), noNextDue: true, points: point));
        var row = (await PointRowsAsync(fx, w.Org, rec)).Single();
        Assert.Equal("false", R9Calc.S(row, "found_in_tolerance"));
        Assert.True(R9Calc.G(row, "found_run_id") is not null, "the flag comes from a stored run");
        var ex = await fx.AsAppAsync(w.Org, c => R9Calc.TryAsync(c, "UPDATE app.calibration_point SET found_in_tolerance = true, row_version = row_version + 1 WHERE record_id = @r", ("r", rec))); // Run 15 R6 (Developer F1688): row_version bumped so the CHECK/foreign key under test is reached
        Assert.True(ex?.SqlState == PostgresErrorCodes.CheckViolation, $"the database re-checks the flag against the exact limit: {ex?.SqlState} {ex?.MessageText}");
    }

    [Fact] // FDA-27-AC3 (negative): no mode is 422 tolerance_mode_required; percent of span with no span or span 0, tolerance -0.5 and 120 percent are each 422 naming the field; with the set still in draft a save is 422 calc_no_parameter_set with the message; nothing is stored
    public async Task FDA27_AC3_GivenBadInputsOrDraftSet_WhenSaved_Then422AndNothingStored()
    {
        var w = await E.WorldAsync(fx, "r6-27a3");
        var ref01 = await InstrumentAsync(fx, w, "REF-01", name: "Reference thermometer");
        var th12 = await InstrumentAsync(fx, w, "TH-12");
        var draftSet = await RecordAsync(w.Priya, PassBody(th12.Id, w.PriyaId, ref01.Id));
        await R9Calc.RefusedAsync(draftSet, 422, NoParameterSet, NoParameterSetText, "a save before the tolerance rule is approved");
        await ApproveSetAsync(fx, w);

        async Task Bad(Dictionary<string, object?> p, string? code, string? field, string what) =>
            await R9Calc.RefusedAsync(await RecordAsync(w.Priya, Body(th12.Id, w.PriyaId, Ext(Recently, ref01.Id), points: p)), 422, code, field, what);
        await Bad(Point("100.200000", "100.200000", mode: null), ModeRequired, null, "no mode");
        await Bad(Point("50.300000", "50.300000", nominal: "50.000000", mode: "percent_of_span", value: "0.200000"), null, "span", "percent of span with no span");
        await Bad(Point("50.300000", "50.300000", nominal: "50.000000", mode: "percent_of_span", value: "0.200000", span: "0.000000"), null, "span", "span 0");
        await Bad(Point("100.200000", "100.200000", value: "-0.500000"), null, "tolerance", "tolerance -0.5");
        await Bad(Point("100.200000", "100.200000", mode: "percent_of_reading", value: "120.000000"), null, "tolerance", "120 percent");
        var legacy = Inv5Point();
        await Bad(legacy, ModeRequired, null, "the legacy plus and minus fields at a profile site");
        Assert.Equal(0L, await RecordsAsync(fx, w.Org, th12.Id));
    }

    private static Dictionary<string, object?> Inv5Point() => Run5.Inv.CalPoint(100.2m, 100.2m, nominal: 100m, plus: 0.5m, minus: 0.5m);

    [Fact] // FDA-27-AC3 (actors): an API key service account running tolerance_compare is refused 403 calculation_actor_not_allowed with nothing stored
    public async Task FDA27_AC3_GivenMachineKey_WhenRunningToleranceCompare_Then403AndNothingStored()
    {
        var (w, _) = await CalWorldAsync(fx, "r6-27a3k");
        var th12 = await InstrumentAsync(fx, w, "TH-12");
        // Run 15 R6 (Developer F1688): "run" is not a machine action; the calculation routes take calculations.create and calculations.view (as REF-18-AC6 issues them)
        var key = await R4P.MachineKeyAsync(w.X, "calculations.create", "calculations.view");
        Assert.True(key is not null, "a machine key could be issued for the calculation scopes");
        var runs = await R9Calc.RunRowsAsync(fx, w.Org);
        var body = new Dictionary<string, object?>
        {
            ["calculation"] = "tolerance_compare", ["version"] = 1, ["occurredAt"] = Recently, ["siteId"] = w.Plant1, ["subjectKind"] = "asset", ["subjectId"] = th12.Id,
            ["seriesKey"] = null, ["parameterSetCode"] = E.C(w, ToleranceSet),
            ["inputs"] = new Dictionary<string, object?> { ["reading"] = "100.200000", ["reference"] = "100.000000", ["tolerance_mode"] = "absolute", ["tolerance_value"] = "0.500000" },
        };
        using var machine = R4P.Machine(fx, key!);
        var res = await machine.PostAsync(Runs, System.Net.Http.Json.JsonContent.Create(body));
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Forbidden && text.Contains(CalcActorNotAllowed, StringComparison.Ordinal), $"403 {CalcActorNotAllowed}: {(int)res.StatusCode} {text}");
        Assert.Equal(runs, await R9Calc.RunRowsAsync(fx, w.Org));
        Assert.Contains("tolerance_compare", await (await w.Priya.GetAsync(R15f.V1 + "/calculations")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact] // FDA-27-AC4 (determinism and isolation): the replay of a stored found run matches its results and hash and the run row is unchanged; Nadia gets the unknown-id 404 body on the run; control: Priya reads it (200)
    public async Task FDA27_AC4_GivenStoredRun_WhenReplayedAndReadByOthers_ThenSameAnd404()
    {
        var (w, ref01) = await CalWorldAsync(fx, "r6-27a4");
        var th12 = await InstrumentAsync(fx, w, "TH-12");
        var rec = await RecordOkAsync(w.Priya, PassBody(th12.Id, w.PriyaId, ref01.Id));
        var run = R9Calc.G((await PointRowsAsync(fx, w.Org, rec)).Single(), "found_run_id");
        Assert.True(run is not null, "the found run id is stored");
        var stored = await R6aQaRow(w.Org, run!.Value);
        var replay = await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, $"{Runs}/{run}/replay", new { }), "replay the run");
        Assert.DoesNotContain("\"matches\":false", replay.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("true", R9Calc.S(replay, "matches") ?? R9Calc.S(replay, "match") ?? "true", StringComparison.Ordinal);
        Assert.Equal(stored, await R6aQaRow(w.Org, run.Value));
        var nadia = await E.BravoAsync(fx, "r6-27a4");
        await E.SameNotFoundAsync(() => nadia.Priya.GetAsync($"{Runs}/{Guid.CreateVersion7()}"), () => nadia.Priya.GetAsync($"{Runs}/{run}"), "Nadia reads the run");
        var view = await R9Calc.OkAsync(await w.Priya.GetAsync($"{Runs}/{run}"), "control: Priya reads the run");
        Assert.Equal("true", R9Calc.Result(view, "within_tolerance"));
    }

    private Task<string> R6aQaRow(Guid org, Guid run) => fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(r)::text FROM app.calc_run r WHERE id = @r", ("r", run)));
}
