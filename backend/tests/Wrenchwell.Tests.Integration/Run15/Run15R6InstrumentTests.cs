using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15f;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R6, the instrument register and the calibration schedule (FDA-24 register and the no-schedule source, FDA-25 a calibration PM completed
/// by the approved record, spec 4.9 the profile read), red first. Contract: R15f F1, F3, F5, F6, F7; PD26 (the PM is the schedule, the approved
/// record is the completion; RC2 "signed" read as approved by a second person); RC6 (two clocks). Recorder Priya, performer Priya unless said,
/// approver Dana. Synthetic data only; fixed dates (2027).
/// </summary>
public sealed class Run15R6InstrumentTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Feb27 = E.At(2, 27, 10);

    private static Dictionary<string, object?> LatePass(Guid asset, Guid performer, Guid ref01, string nextDue = "2027-08-27", string kind = "calibration") =>
        Body(asset, performer, Ext(Feb27, ref01, kind: kind, lateReason: "Entered from the bench sheet"), nextDue: nextDue, points: PassPoint());

    // ============================================================================ spec 4.9 profile read

    [Fact] // spec 4.9 / PD1: at Plant 1 (food on) the profile of an instrument applies with its code, both kinds, the required fields and the approved rounding set; at Plant 2 (food off) it does not apply; another organization's instrument is the unknown-id 404 body
    public async Task FDA26_Profile_GivenPackOnAndOff_WhenProfileRead_ThenAppliesOnlyWhereOn()
    {
        var (w, _) = await CalWorldAsync(fx, "r6-prof");
        var th12 = await InstrumentAsync(fx, w, "TH-12");
        var th22 = await InstrumentAsync(fx, w, "TH-22", w.Plant2);
        var on = await R9Calc.OkAsync(await w.Priya.GetAsync($"{Profile}?assetId={th12.Id}"), "profile at Plant 1");
        Assert.Equal("true|" + E.C(w, ProfileCode), R9Calc.S(on, "applies") + "|" + R9Calc.S(on, "profileCode"));
        Assert.Contains("accuracy_check", on["kinds"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("adjustment_choice", on["requiredFields"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal("approved|exact", R9Calc.S(on["roundingSet"], "status") + "|" + R9Calc.S(on["roundingSet"], "compareRounding"));
        var off = await R9Calc.OkAsync(await w.Priya.GetAsync($"{Profile}?assetId={th22.Id}"), "profile at Plant 2");
        Assert.Equal("false", R9Calc.S(off, "applies"));
        var nadia = await E.BravoAsync(fx, "r6-prof");
        await E.SameNotFoundAsync(() => nadia.Priya.GetAsync($"{Profile}?assetId={Guid.CreateVersion7()}"), () => nadia.Priya.GetAsync($"{Profile}?assetId={th12.Id}"), "Nadia reads the profile");
    }

    [Fact] // PD1 control: at Plant 2 (food off) a legacy record with plus and minus tolerances still records and approves as today (no extension needed)
    public async Task FDA26_PackOff_GivenLegacyBody_WhenRecordedAtPackOffSite_ThenTodaysBehaviour()
    {
        var w = await E.WorldAsync(fx, "r6-off");
        var th22 = await InstrumentAsync(fx, w, "TH-22", w.Plant2);
        var id = await RecordOkAsync(w.Priya, Inv.CalBody(th22.Id, w.PriyaId, new DateOnly(2027, 3, 1), new DateOnly(2027, 9, 1), false, Inv.CalPoint(10.02m, 10.02m)), "legacy record at Plant 2");
        await R9Calc.OkAsync(await ApproveAsync(w.Dana, id), "approve the legacy record");
    }

    // ============================================================================ FDA-24

    [Fact] // FDA-24-AC1: TH-12 (flagged, approved calibration next due 2027-06-30) is listed by the calibration list with its next due; MIX-02 (not flagged) is not listed; the class "Food monitoring instrument" was provisioned with no required field
    public async Task FDA24_AC1_GivenFlaggedAndUnflagged_WhenListed_ThenOnlyInstrumentWithNextDue()
    {
        var (w, ref01) = await CalWorldAsync(fx, "r6-24a1");
        var th12 = await InstrumentAsync(fx, w, "TH-12");
        var mix = await E.AssetAsync(fx, w, "Mixer", "MIX-02");
        var rec = await RecordOkAsync(w.Priya, Body(th12.Id, w.PriyaId, Ext(Recently, ref01.Id), nextDue: "2027-06-30", points: PassPoint()));
        await R9Calc.OkAsync(await ApproveAsync(w.Dana, rec), "approve TH-12");

        var list = await R9Calc.ListAsync(w.Priya, $"{Calibration}?siteId={w.Plant1}");
        var row = list.Where(r => R9Calc.G(r, "assetId") == th12.Id && R9Calc.S(r, "nextDue") == "2027-06-30").ToList();
        Assert.True(row.Count >= 1, "TH-12 listed with next due 2027-06-30");
        Assert.DoesNotContain(list, r => R9Calc.G(r, "assetId") == mix.Id);
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.asset_class WHERE name = @n", ("n", InstrumentClass)));
    }

    [Fact] // FDA-24-AC2: food.instruments_no_schedule lists TH-13 (no PM, no approved record) and not TH-12 (a PM completing calibration); a calibration of FILL-04 (not an instrument) is 422 not_an_instrument with nothing stored; once a calibration PM targets TH-13 it leaves the list
    public async Task FDA24_AC2_GivenScheduledAndUnscheduled_WhenNoScheduleRun_ThenOnlyUnscheduledAndNonInstrumentRefused()
    {
        var (w, ref01) = await CalWorldAsync(fx, "r6-24a2");
        var th12 = await InstrumentAsync(fx, w, "TH-12");
        var th13 = await InstrumentAsync(fx, w, "TH-13");
        var plan = await JobPlanAsync(w);
        await ActivePmAsync(w, await PmInputAsync(fx, w, plan, [th12.Id], "calibration"));
        var (_, rows) = await E.ReportAsync(w.Priya, RepNoSchedule, w.Plant1);
        Assert.Equal(1, E.RowsNaming(rows, th13.Tag));
        Assert.Equal(0, E.RowsNaming(rows, th12.Tag));

        var fill = await FlaggedAsync(fx, w);
        await R9Calc.RefusedAsync(await RecordAsync(w.Priya, PassBody(fill.Id, w.PriyaId, ref01.Id)), 422, NotAnInstrument, null, "calibrate FILL-04");
        Assert.Equal(0L, await RecordsAsync(fx, w.Org, fill.Id));

        await ActivePmAsync(w, await PmInputAsync(fx, w, plan, [th13.Id], "calibration", "TH-13 calibration"));
        var (_, after) = await E.ReportAsync(w.Priya, RepNoSchedule, w.Plant1);
        Assert.Equal(0, E.RowsNaming(after, th13.Tag));
    }

    [Fact] // FDA-24-AC3 (replay and isolation with a control): the instrument flag sent twice for TH-13 writes one asset.updated row; Nadia and Ravi get the unknown-id 404 body on TH-12 and list none of Alpha's Plant 1 instruments; control: Priya reads TH-12 (200)
    public async Task FDA24_AC3_GivenReplayedFlagAndOthers_WhenReading_ThenOneAuditAnd404()
    {
        var w = await E.WorldAsync(fx, "r6-24a3");
        var th12 = await InstrumentAsync(fx, w, "TH-12");
        var th13 = await E.AssetAsync(fx, w, "Probe thermometer", "TH-13");
        var before = await E.AuditAsync(fx, w.Org, "asset.updated", th13.Id);
        await R9Calc.OkAsync(await Inv.SetInstrumentAsync(w.Priya, th13.Id), "flag TH-13");
        await R9Calc.OkAsync(await Inv.SetInstrumentAsync(w.Priya, th13.Id), "flag TH-13 again");
        Assert.Equal(before + 1, await E.AuditAsync(fx, w.Org, "asset.updated", th13.Id));

        var nadia = await E.BravoAsync(fx, "r6-24a3");
        await E.SameNotFoundAsync(() => nadia.Priya.GetAsync($"{AssetsApi}/{Guid.CreateVersion7()}"), () => nadia.Priya.GetAsync($"{AssetsApi}/{th12.Id}"), "Nadia reads TH-12");
        await E.SameNotFoundAsync(() => w.Ravi.GetAsync($"{AssetsApi}/{Guid.CreateVersion7()}"), () => w.Ravi.GetAsync($"{AssetsApi}/{th12.Id}"), "Ravi reads TH-12");
        Assert.DoesNotContain(await R9Calc.ListAsync(nadia.Priya, Calibration), r => R9Calc.G(r, "assetId") == th12.Id);
        Assert.DoesNotContain(await R9Calc.ListAsync(w.Ravi, Calibration), r => R9Calc.G(r, "assetId") == th12.Id);
        await R9Calc.OkAsync(await w.Priya.GetAsync($"{AssetsApi}/{th12.Id}"), "control: Priya reads TH-12");
    }

    // ============================================================================ FDA-25

    private async Task<(E.W W, R6Q.AssetRef Ref01, R6Q.AssetRef Th12, Guid Pm, Guid Instance)> ScheduledAsync(string key, bool regulated = true)
    {
        var (w, ref01) = await CalWorldAsync(fx, key);
        var th12 = await InstrumentAsync(fx, w, "TH-12");
        var input = await PmInputAsync(fx, w, await JobPlanAsync(w), [th12.Id], "calibration");
        if (regulated)
        {
            input["regulated"] = true;
            input["hardMaxValue"] = 7;
            input["hardMaxUnit"] = "months";
            input["sourceCitation"] = "customer procedure CAL-01";
            input["intervalEffectiveDate"] = "2027-01-01";
        }

        var pm = await ActivePmAsync(w, input);
        return (w, ref01, th12, pm, await InstanceAsync(fx, w, pm, th12.Id, new DateOnly(2027, 3, 1)));
    }

    [Fact] // FDA-25-AC1: Wei (Dana, neither performer nor recorder) approves TH-12's pass performed 2027-02-27: the open cycle completes, pm_cycle_id is set once, one completed_by_record row names the record, and the instance's next due moves past 2027-03-01
    public async Task FDA25_AC1_GivenCalibrationPm_WhenPassApproved_ThenCycleCompletedByRecord()
    {
        var (w, ref01, th12, pm, inst) = await ScheduledAsync("r6-25a1");
        var rec = await RecordOkAsync(w.Priya, LatePass(th12.Id, w.PriyaId, ref01.Id));
        var approved = await R9Calc.OkAsync(await ApproveAsync(w.Dana, rec), "Wei approves");

        Assert.Equal(1L, await CompletedCyclesAsync(fx, w.Org, pm, th12.Id));
        var cycle = R9Calc.S(await RecordRowAsync(fx, w.Org, rec), "pm_cycle_id");
        Assert.False(string.IsNullOrEmpty(cycle) || cycle == "null", "calibration_record.pm_cycle_id is set");
        Assert.Equal(cycle, R9Calc.S(approved, "pmCycleId"));
        Assert.Equal(1L, await E.AuditNamingAsync(fx, w.Org, CompletedByRecord, rec));
        var due = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<DateOnly>(c, "SELECT next_due_local_date FROM app.pm_instance WHERE id = @i", ("i", inst)));
        Assert.True(due > new DateOnly(2027, 3, 1), $"the instance's next due is recomputed by the PM engine: {due}");
    }

    [Fact] // FDA-25-AC2 (negative): a fail approval completes nothing (cycle open, pm_cycle_id null); TH-13 with no PM approves and completes nothing; a PM targeting a non-instrument with completes calibration is 422 completes_record_requires_instrument; a record naming TH-12's cycle order for TH-13 is 422 pm_cycle_not_for_instrument
    public async Task FDA25_AC2_GivenFailOrNoPmOrWrongTarget_WhenApprovedOrSaved_ThenNothingCompletedOrRefused()
    {
        var (w, ref01, th12, pm, inst) = await ScheduledAsync("r6-25a2", regulated: false);
        // Run 15 R6 (Developer F1688): FDA-28 wins - an out-of-tolerance approval puts TH-12 out of service and suspends its PM, so TH-12's
        // cycle order is generated first, while TH-12 is in good standing (no failing approval yet); the fail is approved last and is
        // asserted to complete nothing and to suspend the PM
        await R4Pm.SweepAsync(w.Org, Now);
        var order = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT work_order_id::text FROM app.pm_cycle WHERE instance_id = @i AND work_order_id IS NOT NULL", ("i", inst)));
        Assert.True(order.Count == 1, "TH-12's cycle order was generated");

        var th13 = await InstrumentAsync(fx, w, "TH-13");
        var free = await RecordOkAsync(w.Priya, LatePass(th13.Id, w.PriyaId, ref01.Id));
        await R9Calc.OkAsync(await ApproveAsync(w.Dana, free), "approve TH-13 (no PM)");

        var mix = await E.AssetAsync(fx, w, "Mixer", "MIX-02");
        await R9Calc.RefusedAsync(await CreatePmAsync(w.Priya, await PmInputAsync(fx, w, await JobPlanAsync(w), [th13.Id, mix.Id], "calibration", "Mixed targets")),
            422, RequiresInstrument, null, "a calibration PM on a non-instrument");

        var wrong = Body(th13.Id, w.PriyaId, Ext(Recently, ref01.Id, sourceWorkOrder: Guid.Parse(order[0])), points: PassPoint());
        var res = await RecordAsync(w.Priya, wrong);
        if (res.IsSuccessStatusCode) res = await ApproveAsync(w.Dana, R9Calc.Id(await R9Calc.OkAsync(res, "record")));
        await R9Calc.RefusedAsync(res, 422, CycleNotForInstrument, null, "a TH-13 record naming TH-12's cycle order");

        var fail = await RecordOkAsync(w.Priya, Body(th12.Id, w.PriyaId, Ext(Feb27, ref01.Id, lateReason: "Entered from the bench sheet"), noNextDue: true, points: FailPoint()));
        await R9Calc.OkAsync(await ApproveAsync(w.Dana, fail), "approve the fail");
        Assert.Equal(0L, await CompletedCyclesAsync(fx, w.Org, pm, th12.Id));
        Assert.True(R9Calc.S(await RecordRowAsync(fx, w.Org, fail), "pm_cycle_id") is null or "null", "a fail never completes a cycle");
        await R4Pm.SweepAsync(w.Org, Now);
        Assert.Equal("suspended", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.pm_instance WHERE id = @i", ("i", inst))));
    }

    [Fact] // FDA-25-AC3 (replay and concurrency): two approvals of TH-12's pass at the same instant and a replay: one seals, the others 409 calibration_invalid_transition; ONE completion, ONE completed_by_record row; a second record given the same pm_cycle_id is a unique violation
    public async Task FDA25_AC3_GivenConcurrentApprovals_WhenSent_ThenOneCompletion()
    {
        var (w, ref01, th12, pm, _) = await ScheduledAsync("r6-25a3", regulated: false);
        var rec = await RecordOkAsync(w.Priya, LatePass(th12.Id, w.PriyaId, ref01.Id));
        var (a, b) = await TogetherAsync(() => ApproveAsync(w.Dana, rec), () => ApproveAsync(w.Dana, rec));
        var replay = await ApproveAsync(w.Dana, rec);
        Assert.Equal(1, Ok(a, b, replay));
        foreach (var r in new[] { a, b, replay }.Where(r => !r.IsSuccessStatusCode)) await R9Calc.RefusedAsync(r, 409, InvalidTransition, null, "a second approval");
        Assert.Equal(1L, await CompletedCyclesAsync(fx, w.Org, pm, th12.Id));
        Assert.Equal(1L, await E.AuditNamingAsync(fx, w.Org, CompletedByRecord, rec));

        var cycle = R9Calc.S(await RecordRowAsync(fx, w.Org, rec), "pm_cycle_id");
        var second = await RecordOkAsync(w.Priya, LatePass(th12.Id, w.PriyaId, ref01.Id));
        await R9Calc.OkAsync(await ApproveAsync(w.Dana, second), "approve a second pass (ck_calibration_record_pm_cycle: only an approved pass carries a cycle)");
        var ex = await Record.ExceptionAsync(() => fx.SuperExecWithoutTriggersAsync("UPDATE app.calibration_record SET pm_cycle_id = @c::uuid WHERE id = @r", ("c", cycle), ("r", second)));
        Assert.True(ex is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }, $"one record completes one cycle (unique pm_cycle_id): {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    [Fact] // FDA-25-AC4 (change control and two clocks): changing completes calibration kind on the active regulated PM is not applied in place (the existing change control); an approved accuracy check next due 2027-03-27 does not replace TH-12's calibration next due 2027-08-27
    public async Task FDA25_AC4_GivenRegulatedPmAndAccuracyCheck_WhenEditedAndListed_ThenProposalAndCalibrationDueKept()
    {
        var (w, ref01, th12, pm, _) = await ScheduledAsync("r6-25a4");
        var proposals = await R2Pm.ProposalRowsAsync(fx, w.Org, pm);
        var edit = await R2Pm.EditAsync(w.Priya, pm, i => i["completesCalibrationKind"] = "accuracy_check");
        Assert.Equal("calibration", R9Calc.S(await R2Pm.PmRowAsync(fx, w.Org, pm), "completes_calibration_kind"));
        Assert.True(!edit.IsSuccessStatusCode || await R2Pm.ProposalRowsAsync(fx, w.Org, pm) > proposals, $"the change goes through change control: {(int)edit.StatusCode}");

        var cal = await RecordOkAsync(w.Priya, LatePass(th12.Id, w.PriyaId, ref01.Id));
        await R9Calc.OkAsync(await ApproveAsync(w.Dana, cal), "approve the calibration");
        var check = await RecordOkAsync(w.Priya, Body(th12.Id, w.PriyaId, Ext(Recently, ref01.Id, kind: "accuracy_check"), nextDue: "2027-03-27", points: PassPoint()));
        await R9Calc.OkAsync(await ApproveAsync(w.Dana, check), "approve the accuracy check");
        var rows = (await R9Calc.ListAsync(w.Priya, $"{Calibration}?assetId={th12.Id}")).Where(r => R9Calc.S(r, "nextDue") is not null and not "null").ToList();
        Assert.Contains(rows, r => R9Calc.S(r, "nextDue") == "2027-08-27");
        Assert.Equal("2027-08-27", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT next_due::text FROM app.calibration_record WHERE asset_id = @a AND state = 'approved' AND coalesce(to_jsonb(calibration_record) ->> 'record_kind', 'calibration') = 'calibration' ORDER BY performed_on DESC, approved_at DESC LIMIT 1",
            ("a", th12.Id))));
    }

    [Fact] // FDA-25-AC5 (isolation with a control): Bravo's approval completes only Bravo's cycle (Alpha's stays open); Ravi gets the unknown-id 404 body on the Alpha PM and record; control: Dana reads the record (200)
    public async Task FDA25_AC5_GivenBravoApproval_WhenAlphaRead_ThenUntouchedAnd404()
    {
        var (w, ref01, th12, pm, _) = await ScheduledAsync("r6-25a5", regulated: false);
        var rec = await RecordOkAsync(w.Priya, LatePass(th12.Id, w.PriyaId, ref01.Id));
        var nadia = await E.BravoAsync(fx, "r6-25a5");
        await ApproveSetAsync(fx, nadia);
        var bref = await InstrumentAsync(fx, nadia, "REF-01", name: "Reference thermometer");
        var bth = await InstrumentAsync(fx, nadia, "TH-12");
        var bpm = await ActivePmAsync(nadia, await PmInputAsync(fx, nadia, await JobPlanAsync(nadia), [bth.Id], "calibration"));
        await InstanceAsync(fx, nadia, bpm, bth.Id, new DateOnly(2027, 3, 1));
        var brec = await RecordOkAsync(nadia.Priya, LatePass(bth.Id, nadia.PriyaId, bref.Id));
        await R9Calc.OkAsync(await ApproveAsync(nadia.Dana, brec), "Nadia's organization approves its record");
        Assert.Equal(1L, await CompletedCyclesAsync(fx, nadia.Org, bpm, bth.Id));
        Assert.Equal(0L, await CompletedCyclesAsync(fx, w.Org, pm, th12.Id));

        await E.SameNotFoundAsync(() => w.Ravi.GetAsync($"{Pm}/{Guid.CreateVersion7()}"), () => w.Ravi.GetAsync($"{Pm}/{pm}"), "Ravi reads the PM");
        await E.SameNotFoundAsync(() => ViewAsync(w.Ravi, Guid.CreateVersion7()), () => ViewAsync(w.Ravi, rec), "Ravi reads the record");
        await R9Calc.OkAsync(await ViewAsync(w.Dana, rec), "control: Dana reads the record");
    }
}
