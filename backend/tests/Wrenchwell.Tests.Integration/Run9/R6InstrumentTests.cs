using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run3.R4aQa;
using static Wrenchwell.Tests.Integration.Run9.R6Q;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R6 PEN-45 (instrument on a reading; readings by instrument and date range; the calibration impact list by reading; SAF-45a to c), red
/// first. Contract: R6Support.cs T1, T6. Instruments are assets with measuring_instrument true (INV-30); calibration is the Run 5 record (recorded
/// by A, approved by B). Dates of 2026 run in 2027 at South (America/Chicago). Isolation (AC4) is in Run9R6IsolationTests. Synthetic data only.
/// </summary>
public sealed class R6InstrumentTests(TestDatabase fx)
{
    private const string CoolerStep = "Cooler temperature";

    private sealed record I(R9Calc.Ctx X, AssetRef Th07, AssetRef C04, Guid DegC, Guid Template);

    private async Task<I> SetupAsync(string key, bool inspection = false)
    {
        var x = await R2Pack.OrgAsync(fx, "r6i-" + key);
        Now = Mar(1, 8);
        var (degc, _) = await UnitsAsync(fx, x);
        var th07 = await InstrumentAsync(fx, x, x.South, "TH-07", new DateOnly(2027, 1, 10), new DateOnly(2027, 9, 30));
        var cls = await fx.ClassAsync(x.Org, "Walk-in cooler " + Hex(4));
        var c04 = await AssetAsync(fx, x, x.South, "Cooler C-04", "C-04", cls);
        var (t, _) = await PublishedAsync(x.AdminA, Unique(inspection ? "Cooler inspection" : "Cooler check"),
            [NumberStep(CoolerStep, degc, null, "none", 2.0m, 8.0m), Step("text", "Door seal note")], kind: inspection ? "inspection" : "checklist",
            producesInspectionRecord: inspection ? true : null, attachments: [Attach("asset_class", cls, true)]);
        return new I(x, th07, c04, degc, t);
    }

    private async Task<Guid> OrderAsync(I i, DateTimeOffset at)
    {
        Now = at;
        var wo = await OrderOnAsync(fx, i.X, [i.C04], type: "routine_pm");
        await StartAsync(i.X.AdminA, wo);
        return wo;
    }

    [Fact] // PEN-45-AC1: 4.2 recorded 2027-03-12 09:40 Chicago naming TH-07: the March query lists one row with the order number, the step, 4.2, local 2027-03-12 09:40 and the performer; the April query lists none
    public async Task PEN45_AC1_GivenReadingWithInstrument_WhenQueriedByRange_ThenListedOnlyInItsMonth()
    {
        var i = await SetupAsync("ac1");
        var wo = await OrderAsync(i, Mar(11, 8));
        Now = Mar(12, 9, 40);
        var step = await StepIdAsync(i.X.AdminA, wo, CoolerStep);
        var rec = await R9Calc.OkAsync(await RecordStepAsync(i.X.AdminA, wo, step, "done", value: "4.2", instrument: i.Th07.Id), "4.2 with TH-07");
        Assert.Equal(i.Th07.Id, R9Calc.G(rec, "instrumentAssetId"));
        var row = Assert.Single(await ReadingsOkAsync(i.X.AdminA, i.Th07.Id, "2027-03-01", "2027-03-31"));
        Assert.Equal(wo, R9Calc.G(row, "workOrderId"));
        Assert.Equal((string?)(await WoQa.ViewAsync(i.X.AdminA, wo))["number"], R9Calc.S(row, "workOrderNumber"));
        Assert.Equal(CoolerStep, R9Calc.S(row, "stepName"));
        Assert.Equal(4.2m, decimal.Parse(R9Calc.S(row, "value")!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("2027-03-12 09:40", R9Calc.S(row, "occurredAtLocal"));
        Assert.Equal("work_order_step", R9Calc.S(row, "source"));
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(row, "performerName")));
        Assert.Empty(await ReadingsOkAsync(i.X.AdminA, i.Th07.Id, "2027-04-01", "2027-04-30"));
        Assert.Equal(i.Th07.Id.ToString(), (string?)(await StepDbRowAsync(fx, i.X.Org, step))["instrument_asset_id"]);
    }

    [Fact] // PEN-45-AC1: an inspection reading (insert-only, copied from the step at completion) made with TH-07 on 2027-03-20 is in the March list with source inspection_reading
    public async Task PEN45_AC1_GivenInspectionReading_WhenQueried_ThenListedAsInspectionReading()
    {
        var i = await SetupAsync("ac1i", inspection: true);
        var wo = await OrderAsync(i, Mar(19, 8));
        Now = Mar(20, 10);
        await R9Calc.OkAsync(await RecordStepAsync(i.X.AdminA, wo, await StepIdAsync(i.X.AdminA, wo, CoolerStep), "done", value: "5.0", instrument: i.Th07.Id), "inspection step with TH-07");
        await RecordOkAsync(i.X.AdminA, wo, await StepIdAsync(i.X.AdminA, wo, "Door seal note"), "done", value: "Seal intact");
        Now = Mar(20, 11);
        Assert.True((await R6aQa.CompleteViaCloseoutAsync(i.X.AdminA, wo)).IsSuccessStatusCode, "the inspection order completes (the inspection record is written)");
        Assert.Equal(1L, await fx.CountAsync(i.X.Org, "SELECT count(*) FROM app.inspection_reading WHERE instrument_asset_id = @t", ("t", i.Th07.Id)));
        var rows = await ReadingsOkAsync(i.X.AdminA, i.Th07.Id, "2027-03-01", "2027-03-31");
        Assert.Contains(rows, r => R9Calc.S(r, "source") == "inspection_reading" && R9Calc.G(r, "workOrderId") == wo);
    }

    [Fact] // PEN-45-AC2: P-9 (not an instrument) 422 not_a_measuring_instrument; TH-02 overdue since 2027-02-28 without a reason 422 instrument_reason_required, with the reason stored; TH-07 on a text step 422 step_not_a_reading; refused requests store nothing
    public async Task PEN45_AC2_GivenWrongAssetOverdueAndWrongStep_WhenNamed_ThenExactRefusalsOrReasonStored()
    {
        var i = await SetupAsync("ac2");
        var p9 = await AssetAsync(fx, i.X, i.X.South, "Pump P-9", "P-9");
        var th02 = await InstrumentAsync(fx, i.X, i.X.South, "TH-02", new DateOnly(2027, 1, 5), new DateOnly(2027, 2, 28));
        var wo = await OrderAsync(i, Mar(12, 8));
        var number = await StepIdAsync(i.X.AdminA, wo, CoolerStep);
        var text = await StepIdAsync(i.X.AdminA, wo, "Door seal note");
        Now = Mar(12, 9);
        await R9Calc.RefusedAsync(await RecordStepAsync(i.X.AdminA, wo, number, "done", value: "4.0", instrument: p9.Id), 422, NotAnInstrument, NotAnInstrumentText, "a pump");
        await R9Calc.RefusedAsync(await RecordStepAsync(i.X.AdminA, wo, number, "done", value: "4.0", instrument: th02.Id), 422, ReasonRequiredCode, ReasonRequiredText, "overdue without a reason");
        await R9Calc.RefusedAsync(await RecordStepAsync(i.X.AdminA, wo, text, "done", value: "Seal intact", instrument: i.Th07.Id), 422, NotAReading, NotAReadingText, "a text step");
        Assert.Equal("pending", (string?)(await StepAsync(i.X.AdminA, wo, CoolerStep))["result"]);
        Assert.Equal(0L, await AuditAsync(fx, i.X.Org, InstrumentNamed));

        await R9Calc.OkAsync(await RecordStepAsync(i.X.AdminA, wo, number, "done", value: "4.0", instrument: th02.Id, instrumentReason: "spare unit, calibrated one at the other plant"), "overdue with a reason");
        Assert.Equal("spare unit, calibrated one at the other plant", (string?)(await StepDbRowAsync(fx, i.X.Org, number))["instrument_reason"]);
        Assert.Contains("spare unit", await AuditTextAsync(fx, i.X.Org, InstrumentNamed, number), StringComparison.Ordinal);
    }

    [Fact] // PEN-45 query bounds: from after to is 422 range_invalid; more than 366 days 422 range_too_long; exactly 366 days answers 200 (boundary)
    public async Task PEN45_GivenBadRanges_WhenQueried_Then422()
    {
        var i = await SetupAsync("rng");
        await R9Calc.RefusedAsync(await ReadingsAsync(i.X.AdminA, i.Th07.Id, "2027-03-31", "2027-03-01"), 422, RangeInvalid, null, "from after to");
        await R9Calc.RefusedAsync(await ReadingsAsync(i.X.AdminA, i.Th07.Id, "2026-01-01", "2027-03-01"), 422, RangeTooLong, null, "over 366 days");
        Assert.Equal(HttpStatusCode.OK, (await ReadingsAsync(i.X.AdminA, i.Th07.Id, "2026-03-01", "2027-03-01")).StatusCode);
    }

    [Fact] // PEN-45-AC3: TH-07 good on 2027-01-10, failed (as found out of tolerance) on 2027-03-25; readings naming TH-07 on 2027-02-14 (order not listing TH-07) and 2027-04-02: the impact list shows the 2027-02-14 order, not the 2027-04-02 one, and no longer says "not listed on the order is not shown"
    public async Task PEN45_AC3_GivenFailedCalibration_WhenImpactRead_ThenReadingsByInstrumentListed()
    {
        var i = await SetupAsync("ac3");
        var feb = await OrderAsync(i, Chi(2027, 2, 13, 8));
        Now = Chi(2027, 2, 14, 10);
        await R9Calc.OkAsync(await RecordStepAsync(i.X.AdminA, feb, await StepIdAsync(i.X.AdminA, feb, CoolerStep), "done", value: "4.1", instrument: i.Th07.Id), "February reading");
        var apr = await OrderAsync(i, Chi(2027, 4, 1, 8));
        Now = Chi(2027, 4, 2, 10);
        await R9Calc.OkAsync(await RecordStepAsync(i.X.AdminA, apr, await StepIdAsync(i.X.AdminA, apr, CoolerStep), "done", value: "4.3", instrument: i.Th07.Id), "April reading");
        Now = Chi(2027, 4, 3, 10);
        var failed = await CalibrateAsync(i.X, i.Th07.Id, new DateOnly(2027, 3, 25), new DateOnly(2027, 9, 25), 10.20m);
        var view = await Inv.CalViewAsync(i.X.AdminA, failed);
        var impacted = R9Calc.Items(view["impactedWorkOrders"]);
        Assert.Contains(impacted, w => R9Calc.Id(w) == feb);
        Assert.DoesNotContain(impacted, w => R9Calc.Id(w) == apr);
        Assert.DoesNotContain(OldImpactLimitation, (string?)view["impactNote"] ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact] // PEN-45-AC5: with workorders.reading.instrument_named refused the step result is not saved; on success the event carries the step, TH-07 and the actor
    public async Task PEN45_AC5_GivenAuditFailure_WhenRecorded_ThenNotSavedAndOnSuccessAudited()
    {
        var i = await SetupAsync("ac5");
        var wo = await OrderAsync(i, Mar(12, 8));
        var step = await StepIdAsync(i.X.AdminA, wo, CoolerStep);
        Now = Mar(12, 9, 40);
        var failed = await R9Calc.WithAuditRefusedAsync(fx, i.X.Org, InstrumentNamed, () => RecordStepAsync(i.X.AdminA, wo, step, "done", value: "4.2", instrument: i.Th07.Id));
        Assert.False(failed.IsSuccessStatusCode, $"the recording fails with the audit refused: {(int)failed.StatusCode}");
        Assert.Equal("pending", (string?)(await StepDbRowAsync(fx, i.X.Org, step))["result"]);
        await R9Calc.OkAsync(await RecordStepAsync(i.X.AdminA, wo, step, "done", value: "4.2", instrument: i.Th07.Id), "record");
        var text = await AuditTextAsync(fx, i.X.Org, InstrumentNamed, step);
        Assert.Contains(i.Th07.Id.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await AuditNamingAsync(fx, i.X.Org, InstrumentNamed, step));
    }

    [Fact] // PEN-45-AC6: the instrument of an inspection reading cannot be changed at the database (insert-only); a closed order's step change is refused (addendum only); after an addendum naming TH-02 with "wrong gauge chosen" the TH-07 query marks the reading amended and the TH-02 query lists it
    public async Task PEN45_AC6_GivenRecordedInstrument_WhenChanged_ThenInsertOnlyAndAddendumKeepsBoth()
    {
        var i = await SetupAsync("ac6");
        var th02 = await InstrumentAsync(fx, i.X, i.X.South, "TH-02", new DateOnly(2027, 1, 12), new DateOnly(2027, 9, 30));
        var wo = await OrderAsync(i, Mar(12, 8));
        var step = await StepIdAsync(i.X.AdminA, wo, CoolerStep);
        Now = Mar(12, 9, 40);
        await R9Calc.OkAsync(await RecordStepAsync(i.X.AdminA, wo, step, "done", value: "4.2", instrument: i.Th07.Id), "record with TH-07");
        await CloseBySqlAsync(fx, wo);
        var change = await RecordStepAsync(i.X.AdminA, wo, step, "done", value: "4.2", instrument: th02.Id);
        Assert.False(change.IsSuccessStatusCode, $"a closed order's step is not changed in place: {(int)change.StatusCode}");
        Assert.Contains("addendum", await TextAsync(change), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(i.Th07.Id.ToString(), (string?)(await StepDbRowAsync(fx, i.X.Org, step))["instrument_asset_id"]);

        Now = Mar(13, 9);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(i.X.AdminA, $"{WoApi}/{wo}/addenda", new
        {
            reason = "wrong gauge chosen", targetKind = "work_order_step", targetId = step, fieldName = "instrument_asset_id", newValue = th02.Id.ToString(),
            body = (string?)null, costImpactNote = (string?)null, correctionRequestId = (Guid?)null, signature = (object?)null, occurredAt = (DateTimeOffset?)null,
        }), "addendum naming TH-02");
        var old = Assert.Single(await ReadingsOkAsync(i.X.AdminA, i.Th07.Id, "2027-03-01", "2027-03-31"));
        Assert.Equal("true", R9Calc.S(old, "amended"));
        var corrected = Assert.Single(await ReadingsOkAsync(i.X.AdminA, th02.Id, "2027-03-01", "2027-03-31"));
        Assert.Equal("wrong gauge chosen", R9Calc.S(corrected, "instrumentReason"));
    }

    [Fact] // PEN-45-AC6 (SAF-45c): app.inspection_reading stays insert-only for the new column: an UPDATE of instrument_asset_id as ww_app fails (tg_reject_update)
    public async Task PEN45_AC6_GivenInspectionReading_WhenInstrumentUpdated_ThenDatabaseRefuses()
    {
        var i = await SetupAsync("ac6i", inspection: true);
        var wo = await OrderAsync(i, Mar(19, 8));
        Now = Mar(20, 10);
        await R9Calc.OkAsync(await RecordStepAsync(i.X.AdminA, wo, await StepIdAsync(i.X.AdminA, wo, CoolerStep), "done", value: "5.0", instrument: i.Th07.Id), "inspection step with TH-07");
        await RecordOkAsync(i.X.AdminA, wo, await StepIdAsync(i.X.AdminA, wo, "Door seal note"), "done", value: "Seal intact");
        Assert.True((await R6aQa.CompleteViaCloseoutAsync(i.X.AdminA, wo)).IsSuccessStatusCode, "complete");
        var ex = await fx.AsAppAsync(i.X.Org, c => R9Calc.TryAsync(c, "UPDATE app.inspection_reading SET instrument_asset_id = NULL WHERE instrument_asset_id = @t", ("t", i.Th07.Id)));
        Assert.NotNull(ex);
        Assert.Equal(1L, await fx.CountAsync(i.X.Org, "SELECT count(*) FROM app.inspection_reading WHERE instrument_asset_id = @t", ("t", i.Th07.Id)));
    }
}
