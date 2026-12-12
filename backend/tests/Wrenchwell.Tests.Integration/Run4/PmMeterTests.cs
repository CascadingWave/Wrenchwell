using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R3Pm;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R4, meter triggers (PMS-04, PMS-20, PMS-07 AC1 with a real meter trigger, PMS-03 AC2 meter hard max overlay; spec 5.2, 5.4, 7.11,
/// 14 E9/E10; Addendum D7; forks K57, K58, K63). Readings go through the Meters module API as it is (no change to its write path); the PM
/// sweep consumes accepted readings since the org's meter cursor (pm_source_cursor), and keeps the per-instance meter state in
/// pm_instance_meter. Assumptions G1-G6, B1-B5, R1-R5; also:
/// M1. The baseline of a new meter PM is the meter's current reading at activation (no completion yet), so next_due_value = that + interval.
/// M2. The meter cycle key starts "m:" and carries the due value; fired_by holds the meter trigger id; trigger_kind is meter.
/// M3. The blocking flags of the Meters module are "decrease" and "conflict" (ReadingFlags.Blocking); there is no "outlier" flag on disk, so
///     PMS-20 AC5's outlier half is covered with the conflict flag (contract gap reported to the Developer).
/// M4. Forecast numbers are compared with tolerance (rolling average over the observed times of the epoch's accepted readings); the
///     forecast is display only: a sweep at a time past the forecast date generates nothing without a reading.
/// Red until the round exists.
/// </summary>
public sealed class PmMeterTests(TestDatabase fx)
{
    private static DateOnly T => TodayIn(Chicago);

    private static DateTimeOffset Ago(double minutes) => DateTimeOffset.UtcNow.AddMinutes(-minutes);

    /// <summary>A context, a new asset with a new hour meter (optional rollover) and a first reading <paramref name="baseline"/> two hours ago.</summary>
    private async Task<(R2Pm.Ctx C, Guid Asset, Guid Meter, string MeterName)> MeteredAsync(string key, decimal baseline, decimal? rollover = null, Guid? asset = null)
    {
        var c = await CtxAsync(fx, key);
        var a = asset ?? await NewAssetAsync(c);
        var (meter, name) = await R4Pm.MeterAsync(fx, c, a, rollover);
        await R4Pm.ReadAsync(c.Admin, meter, baseline, Ago(120));
        return (c, a, meter, name);
    }

    /// <summary>Activates a meter PM (one meter trigger) on the asset and runs a first sweep (R5); returns the PM, the instance and the trigger.</summary>
    private async Task<(Guid Pm, Guid Instance, Guid Trigger)> MeterPmAsync(R2Pm.Ctx c, Guid asset, Guid meter, decimal interval, bool regulated = false, Guid? site = null,
        IEnumerable<Dictionary<string, object?>>? more = null)
    {
        var triggers = new List<Dictionary<string, object?>> { R4Pm.MeterTrigger(meter, interval) };
        if (more is not null) triggers.AddRange(more);
        var body = R4Pm.BodyWith(c, asset, triggers, site: site);
        if (regulated) R2Pm.Regulated(body, 1, "months");
        var view = await ActivateAsync(fx, c, body);
        await R4Pm.SweepAsync(c.Org);
        return (R1b.Id(view), InstanceId(view), R4Pm.MeterTriggerId(view));
    }

    private Task<JsonObject[]> Orders(R2Pm.Ctx c, Guid pm) => OrdersAsync(fx, c.Org, pm);

    private async Task<JsonObject> MeterStateAsync(R2Pm.Ctx c, Guid instance) => Assert.Single(await R4Pm.InstanceMetersAsync(fx, c.Org, instance));

    // ============================================================================ PMS-04 AC1 reached once; the cursor

    [Fact] // PMS-04-AC1 / K57 / M1 M2: interval 5,000 h from 12,000: pm_instance_meter baseline 12,000, next due 17,000, epoch 1; readings 17,000, 17,010 and 17,020 make exactly ONE cycle and order (trigger_kind meter, key m:...17000, fired_by the meter trigger) and the generated audit names the first reading; later sweeps, two concurrent sweeps and a restart add nothing; the meter cursor is set
    public async Task PMS04_AC1_GivenIntervalReached_WhenThreeReadingsArrive_ThenExactlyOneOrderAndCursorNeverReconsumes()
    {
        var (c, asset, meter, _) = await MeteredAsync("r4r4-mtr-once", 12_000m);
        var (pm, instance, trigger) = await MeterPmAsync(c, asset, meter, 5_000m);
        var state = await MeterStateAsync(c, instance);
        Assert.Equal(12_000m, R4Pm.Dec(state["baseline_value"]));
        Assert.Equal(17_000m, R4Pm.Dec(state["next_due_value"]));
        Assert.Equal(1, (int)state["epoch_no"]!);
        Assert.Empty(await Orders(c, pm));

        await R4Pm.ReadAsync(c.Admin, meter, 17_000m, Ago(30));
        await R4Pm.ReadAsync(c.Admin, meter, 17_010m, Ago(20));
        await R4Pm.ReadAsync(c.Admin, meter, 17_020m, Ago(10));
        await R4Pm.SweepAsync(c.Org);

        Assert.Single(await Orders(c, pm));
        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal("meter", S(cycle, "trigger_kind"));
        Assert.StartsWith("m:", S(cycle, "cycle_key"), StringComparison.Ordinal);
        Assert.Contains("17000", S(cycle, "cycle_key"), StringComparison.Ordinal);
        Assert.Equal([trigger.ToString()], cycle["fired_by"]!.AsArray().Select(n => (string)n!));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.CycleGenerated, pm));
        Assert.Contains("17000", await AuditTextAsync(fx, c.Org, SchedulingEvents.CycleGenerated, pm), StringComparison.Ordinal);
        var cursor = Assert.Single(await R4Pm.CursorAsync(fx, c.Org, "meter"));
        Assert.NotNull(cursor["last_position_at"]);

        await R4Pm.SweepAsync(c.Org);
        await R4Pm.SweepConcurrentlyAsync(c.Org);
        await SweepAsync(c.Org); // another provider, another scope: a restart

        Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Single(await Orders(c, pm));
        var after = Assert.Single(await R4Pm.CursorAsync(fx, c.Org, "meter"));
        Assert.True(DateTimeOffset.Parse(S(after, "last_position_at")!, System.Globalization.CultureInfo.InvariantCulture)
                    >= DateTimeOffset.Parse(S(cursor, "last_position_at")!, System.Globalization.CultureInfo.InvariantCulture), "the cursor never goes back");
    }

    // ============================================================================ PMS-20 AC1-AC5 flags, rollover, replacement, corrections, imports

    [Fact] // PMS-20-AC1 / E9: last 10,000, interval 200: 9,800 arrives flagged decrease; the sweep does not consume it (no cycle, the state never holds 9,800); resolved as a correction to 10,250 the reading counts: the next sweep makes one cycle
    public async Task PMS20_AC1_GivenLowerReading_WhenFlagged_ThenNotConsumedUntilResolved()
    {
        var (c, asset, meter, _) = await MeteredAsync("r4r4-mtr-lower", 10_000m);
        var (pm, instance, _) = await MeterPmAsync(c, asset, meter, 200m);

        var low = await R4Pm.ReadAsync(c.Admin, meter, 9_800m, Ago(30));
        Assert.Contains("decrease", R4Pm.Flags(low));
        await R4Pm.SweepAsync(c.Org);

        Assert.Empty(await CyclesAsync(fx, c.Org, pm));
        Assert.NotEqual(9_800m, R4Pm.DecN((await MeterStateAsync(c, instance))["last_reading_value"]));

        await R1b.OkAsync(await R4Pm.ResolveAsync(c.Admin, R4Pm.ReadingId(low), "correction", 10_250m), "resolve as correction");
        await R4Pm.SweepAsync(c.Org);

        Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Single(await Orders(c, pm));
    }

    [Fact] // PMS-20-AC2: a meter rolling over at 100,000 at 99,900 with interval 200 (due at 100,100): 50 after the wrap (100,050) makes nothing, 120 (100,120) makes one cycle: the interval math continues across the rollover without a gap
    public async Task PMS20_AC2_GivenRollover_WhenNextReadingsArrive_ThenMathContinuesAcrossTheWrap()
    {
        var (c, asset, meter, _) = await MeteredAsync("r4r4-mtr-rollover", 99_900m, rollover: 100_000m);
        var (pm, _, _) = await MeterPmAsync(c, asset, meter, 200m);

        var wrapped = await R4Pm.ReadAsync(c.Admin, meter, 50m, Ago(30));
        Assert.True((bool?)wrapped["rollover"] ?? false, $"the reading wraps: {wrapped.ToJsonString()}");
        await R4Pm.SweepAsync(c.Org);
        Assert.Empty(await CyclesAsync(fx, c.Org, pm));

        await R4Pm.ReadAsync(c.Admin, meter, 120m, Ago(20));
        await R4Pm.SweepAsync(c.Org);

        Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Single(await Orders(c, pm));
    }

    [Fact] // PMS-20-AC3 / PMS-04-AC4 / E9: baseline 4,100, interval 500, 4,300 read, then the meter is REPLACED (new epoch at 0): readings 0 and 5 make no cycle (never from 0); the state moves to epoch 2 with the remaining 300 carried (next due 300); the old series stays visible (epoch 1 readings listed); 310 in epoch 2 makes one cycle
    public async Task PMS20_AC3_GivenReplacedMeter_WhenZeroThenSmallReadings_ThenNoSpuriousCycleAndBaselineCarried()
    {
        var (c, asset, meter, _) = await MeteredAsync("r4r4-mtr-replaced", 4_100m);
        var (pm, instance, _) = await MeterPmAsync(c, asset, meter, 500m);
        await R4Pm.ReadAsync(c.Admin, meter, 4_300m, Ago(40));

        await R1b.OkAsync(await R4Pm.ReplaceMeterAsync(c.Admin, meter, Ago(35)), "replace meter");
        await R4Pm.ReadAsync(c.Admin, meter, 0m, Ago(30));
        await R4Pm.ReadAsync(c.Admin, meter, 5m, Ago(25));
        await R4Pm.SweepAsync(c.Org);

        Assert.Empty(await CyclesAsync(fx, c.Org, pm));
        var state = await MeterStateAsync(c, instance);
        Assert.Equal(2, (int)state["epoch_no"]!);
        Assert.Equal(300m, R4Pm.Dec(state["next_due_value"]));
        var readings = await R5Meters.ReadingsAsync(c.Admin, meter);
        Assert.True(readings.Count(r => (int?)r!["epochNo"] == 1) >= 2, "the old series stays visible");

        var after = await R4Pm.ReadAsync(c.Admin, meter, 310m, Ago(10));
        if (R4Pm.Flags(after).Contains("outlier"))
        {
            // R4c K75: after the replacement readings 0, 0, 5 the rise to 310 is far above the epoch's average rise, so it is held as an
            // outlier; confirmed through the Meters resolve path it counts (this test is about the carried due, not the outlier rule)
            await R1b.OkAsync(await R4Pm.ResolveAsync(c.Admin, R4Pm.ReadingId(after), "correction", 310m, "Checked on the new meter (synthetic)"), "confirm 310");
        }

        await R4Pm.SweepAsync(c.Org);

        Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Single(await Orders(c, pm));
    }

    [Fact] // PMS-20-AC4: readings imported through the CSV import (kind meter_readings) count like any accepted reading: 560 then 610 against a due of 600 make one cycle
    public async Task PMS20_AC4_GivenImportedReadings_WhenSwept_ThenTheyCount()
    {
        var (c, asset, meter, name) = await MeteredAsync("r4r4-mtr-import", 500m);
        var (pm, _, _) = await MeterPmAsync(c, asset, meter, 100m);
        var tag = await AssetTagAsync(fx, c.Org, asset);

        await R4Pm.ImportReadingsAsync(c.Admin, tag!, name, ("QA-IMP-1-" + Guid.NewGuid().ToString("N")[..6], 560m, Ago(30)), ("QA-IMP-2-" + Guid.NewGuid().ToString("N")[..6], 610m, Ago(20)));
        Assert.Equal(2L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m AND source = 'csv'", ("m", meter)));
        await R4Pm.SweepAsync(c.Org);

        Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Single(await Orders(c, pm));
    }

    [Fact] // PMS-04-AC5 / PMS-20-AC4 / E10: an accepted 1,050 below the due 1,100 makes nothing; a correction to 1,150 (superseding row; the original kept; meter_reading.corrected audited) is re-evaluated: one cycle; another sweep makes no duplicate
    public async Task PMS04_AC5_GivenCorrectionAcrossTheTarget_WhenSwept_ThenReevaluatedOnceWithoutDuplicate()
    {
        var (c, asset, meter, _) = await MeteredAsync("r4r4-mtr-correct", 1_000m);
        var (pm, _, _) = await MeterPmAsync(c, asset, meter, 100m);
        var reading = await R4Pm.ReadAsync(c.Admin, meter, 1_050m, Ago(30));
        await R4Pm.SweepAsync(c.Org);
        Assert.Empty(await CyclesAsync(fx, c.Org, pm));

        await R1b.OkAsync(await R4Pm.CorrectAsync(c.Admin, R4Pm.ReadingId(reading), 1_150m), "correct the reading");
        await R4Pm.SweepAsync(c.Org);
        await R4Pm.SweepAsync(c.Org);

        Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Single(await Orders(c, pm));
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.meter_reading WHERE id = @r", ("r", R4Pm.ReadingId(reading))));
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'meter_reading.corrected' AND entity_id = @r", ("r", R4Pm.ReadingId(reading))));
    }

    [Fact] // PMS-20-AC5 / M3: an out-of-order reading that does not fit (flag conflict) above the due is stored and NOT consumed (no cycle); the same API reading (same sourceRef) posted twice is stored once; when it reaches the due one cycle is made
    public async Task PMS20_AC5_GivenConflictAndDuplicateReadings_WhenSwept_ThenConflictUnusedAndDuplicateCountedOnce()
    {
        var (c, asset, meter, _) = await MeteredAsync("r4r4-mtr-dup", 1_000m);
        var (pm, _, _) = await MeterPmAsync(c, asset, meter, 100m);
        await R4Pm.ReadAsync(c.Admin, meter, 1_050m, Ago(60));
        await R4Pm.ReadAsync(c.Admin, meter, 1_060m, Ago(20));
        var conflict = await R4Pm.ReadAsync(c.Admin, meter, 1_200m, Ago(40));
        Assert.Contains("conflict", R4Pm.Flags(conflict));
        await R4Pm.SweepAsync(c.Org);
        Assert.Empty(await CyclesAsync(fx, c.Org, pm));

        var key = "qa-dup-" + Guid.NewGuid().ToString("N")[..8];
        var at = Ago(10);
        var first = await R5Meters.PostReadingAsync(c.Admin, meter, 1_100m, at, key);
        var again = await R5Meters.PostReadingAsync(c.Admin, meter, 1_100m, at, key);
        Assert.True(first.IsSuccessStatusCode && again.IsSuccessStatusCode, $"both posts answer 2xx ({(int)first.StatusCode}, {(int)again.StatusCode})");
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m AND source_ref = @k", ("m", meter), ("k", key)));
        await R4Pm.SweepAsync(c.Org);

        Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Single(await Orders(c, pm));
    }

    // ============================================================================ PMS-04 AC4 / PMS-07 AC3 suppress while open; count_from

    [Fact] // PMS-04-AC4 / PMS-07-AC3 / K57: while the meter order is open a reading far past the next due makes nothing (no second order); on completion the baseline becomes the reading at completion (count_from actual_reading) and next due = baseline + interval
    public async Task PMS04_AC4_GivenOpenMeterOrder_WhenMeterPassesAgain_ThenNothingUntilCompletedThenBaselineFromCompletionReading()
    {
        var (c, asset, meter, _) = await MeteredAsync("r4r4-mtr-open", 1_000m);
        var (pm, instance, _) = await MeterPmAsync(c, asset, meter, 100m);
        await R4Pm.ReadAsync(c.Admin, meter, 1_105m, Ago(30));
        await R4Pm.SweepAsync(c.Org);
        var wo = Gid(Assert.Single(await Orders(c, pm)), "id");

        await R4Pm.ReadAsync(c.Admin, meter, 1_400m, Ago(20));
        await R4Pm.SweepAsync(c.Org);

        Assert.Single(await Orders(c, pm));
        Assert.DoesNotContain(await CyclesAsync(fx, c.Org, pm), x => S(x, "outcome") == PmCycleOutcomes.Open && S(x, "work_order_id") != wo.ToString());

        await CompleteOkAsync(c.Admin, wo);

        var state = await MeterStateAsync(c, instance);
        Assert.Equal(1_400m, R4Pm.Dec(state["baseline_value"]));
        Assert.Equal(1_500m, R4Pm.Dec(state["next_due_value"]));
    }

    // ============================================================================ PMS-04 AC3 / PMS-03 AC2 hard maximum overlay

    [Fact] // PMS-04-AC3 / PMS-03-AC2 / spec 5.2 "hard maximum in parallel": a regulated meter PM whose meter interval is not reached becomes due when its calendar maximum date arrives (set-up moves the maximum to yesterday, G3): one order is generated, due no later than the maximum
    public async Task PMS04_AC3_GivenRegulatedMeterPmNotReached_WhenHardMaximumArrives_ThenOrderGenerated()
    {
        var (c, asset, meter, _) = await MeteredAsync("r4r4-mtr-hardmax", 1_000m);
        var (pm, instance, _) = await MeterPmAsync(c, asset, meter, 10_000m, regulated: true);
        Assert.Empty(await Orders(c, pm));
        var max = T.AddDays(-1);
        Assert.Equal(1, await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.pm_instance SET hard_max_due_local_date = @m, effective_due_local_date = @m, activated_local_date = @a WHERE id = @i
            """, ("m", max), ("a", max.AddMonths(-1)), ("i", instance)));

        await R4Pm.SweepAsync(c.Org);

        Assert.Single(await Orders(c, pm));
        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.True(D(cycle, "due_local_date") <= max, $"due {S(cycle, "due_local_date")} no later than the maximum {max}");
        Assert.Contains(S(cycle, "trigger_kind"), new[] { "hard_max", "calendar" });
    }

    // ============================================================================ PMS-07 AC1 meter and calendar, first reached

    [Fact] // PMS-07-AC1 / spec 5.4 with a real meter trigger: a monthly calendar due in 40 days and a meter trigger (interval 100 from 500): 600 makes ONE cycle fired by the meter trigger only; on completion the calendar keeps its anchor (next due unchanged) and the meter rebases to the completion reading (baseline 600, next 700)
    public async Task PMS07_AC1_GivenMeterAndCalendarTriggers_WhenMeterReachedFirst_ThenOneCycleFiredByMeterAndOthersRebase()
    {
        var (c, asset, meter, _) = await MeteredAsync("r4r4-mtr-or", 500m);
        var due = T.AddDays(40);
        var (pm, instance, meterTrigger) = await MeterPmAsync(c, asset, meter, 100m, more: [R2Pm.Trigger(R2Pm.Monthly(due))]);

        await R4Pm.ReadAsync(c.Admin, meter, 600m, Ago(20));
        await R4Pm.SweepAsync(c.Org);

        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal([meterTrigger.ToString()], cycle["fired_by"]!.AsArray().Select(n => (string)n!));
        Assert.Equal("meter", S(cycle, "trigger_kind"));
        var wo = Gid(Assert.Single(await Orders(c, pm)), "id");

        await CompleteOkAsync(c.Admin, wo);

        Assert.Equal(due, D(await InstanceRowAsync(fx, c.Org, instance), "next_due_local_date"));
        var state = await MeterStateAsync(c, instance);
        Assert.Equal(600m, R4Pm.Dec(state["baseline_value"]));
        Assert.Equal(700m, R4Pm.Dec(state["next_due_value"]));
    }

    // ============================================================================ PMS-04 AC2 / K58 forecast

    [Fact] // PMS-04-AC2 / K58 / spec 7.11: readings 1,000 (10 days ago), 1,100 (5 days ago), 1,200 (now): the meter forecast item carries the trigger, meter, instance, asset, interval 500, next due 1,700, current 1,200, a usage rate of about 20 a day, a forecast date about 25 days out, the site zone and enoughData true; a sweep two days after the forecast date generates nothing (the forecast is never the due test)
    public async Task PMS04_AC2_GivenUsageHistory_WhenForecastRead_ThenLabelledDataAndNeverTheDueTest()
    {
        var c = await CtxAsync(fx, "r4r4-mtr-forecast");
        var asset = await NewAssetAsync(c);
        var (meter, name) = await R4Pm.MeterAsync(fx, c, asset);
        await R4Pm.ReadAsync(c.Admin, meter, 1_000m, DateTimeOffset.UtcNow.AddDays(-10));
        await R4Pm.ReadAsync(c.Admin, meter, 1_100m, DateTimeOffset.UtcNow.AddDays(-5));
        await R4Pm.ReadAsync(c.Admin, meter, 1_200m, Ago(60));
        var (pm, instance, trigger) = await MeterPmAsync(c, asset, meter, 500m);

        var item = Assert.Single(await R4Pm.MeterForecastOkAsync(c.Admin, pm));

        Assert.Equal(trigger.ToString(), (string?)item["triggerId"]);
        Assert.Equal(meter.ToString(), (string?)item["meterId"]);
        Assert.Equal(name, (string?)item["meterName"]);
        Assert.Equal(instance.ToString(), (string?)item["instanceId"]);
        Assert.Equal(asset.ToString(), (string?)item["assetId"]);
        Assert.Equal(500m, R4Pm.Dec(item["interval"]));
        Assert.Equal(1_700m, R4Pm.Dec(item["nextDueValue"]));
        Assert.Equal(1_200m, R4Pm.Dec(item["currentValue"]));
        Assert.True((bool)item["enoughData"]!);
        var rate = R4Pm.Dec(item["ratePerDay"]);
        Assert.InRange(rate, 10m, 40m);
        var forecast = R1b.ParseDay(item["forecastDate"]);
        Assert.InRange(forecast, T.AddDays(10), T.AddDays(50));
        Assert.Equal(Chicago, (string?)item["siteTzId"]);
        Assert.Equal(0, (int)item["flaggedReadings"]!);

        await R4Pm.SweepAsync(c.Org, Morning(forecast.AddDays(2)));

        Assert.Empty(await CyclesAsync(fx, c.Org, pm));
        Assert.Empty(await Orders(c, pm));
    }

    [Fact] // PMS-04-AC2 / K58: with fewer than 2 accepted readings in the epoch the forecast says not enough data (enoughData false, no forecast date, no rate); a flagged reading is counted in flaggedReadings (PMS-20 panel)
    public async Task PMS04_AC2_GivenOneReading_WhenForecastRead_ThenNotEnoughDataAndFlaggedCounted()
    {
        var (c, asset, meter, _) = await MeteredAsync("r4r4-mtr-forecast-thin", 800m);
        var (pm, _, _) = await MeterPmAsync(c, asset, meter, 200m);

        var item = Assert.Single(await R4Pm.MeterForecastOkAsync(c.Admin, pm));
        Assert.False((bool)item["enoughData"]!);
        Assert.Null(item["forecastDate"]);

        await R4Pm.ReadAsync(c.Admin, meter, 700m, Ago(10)); // flagged decrease
        var again = Assert.Single(await R4Pm.MeterForecastOkAsync(c.Admin, pm));
        Assert.False((bool)again["enoughData"]!);
        Assert.Equal(1, (int)again["flaggedReadings"]!);
    }

    // ============================================================================ PMS-04 AC6 / PMS-20 AC6 scope and isolation; validation

    [Fact] // PMS-04-AC6 / PMS-20-AC6: a meter PM at Site B: a Site-A-only Planner gets 404 on its forecast and on the PM; another organization gets 404; organization B's sweep reads none of A's readings (A's crossing reading still makes nothing until A's own sweep, which makes one cycle)
    public async Task PMS04_AC6_GivenMeterPmAtSiteB_WhenOutOfScopeCallersAndOtherOrgSweep_Then404AndNoCrossOrgConsumption()
    {
        var c = await CtxAsync(fx, "r4r4-mtr-scope");
        var (meter, _) = await R4Pm.MeterAsync(fx, c, c.X.Site2Asset);
        await R4Pm.ReadAsync(c.Admin, meter, 2_000m, Ago(120));
        var (pm, _, _) = await MeterPmAsync(c, c.X.Site2Asset, meter, 100m, site: c.Site2);
        var siteA = await R2Pm.UserAsync(fx, c, "PLN", "mtrscope", c.Site);
        var other = await CtxAsync(fx, "r4r4-mtr-scope-b");

        await R2Pm.NotFoundAsync(await R4Pm.MeterForecastAsync(siteA.Client, pm), "Site A user reads a Site B meter forecast");
        await R2Pm.NotFoundAsync(await R2Pm.GetAsync(siteA.Client, pm), "Site A user reads a Site B PM");
        await R2Pm.NotFoundAsync(await R4Pm.MeterForecastAsync(other.Admin, pm), "other organization reads the forecast");
        Assert.Single(await R4Pm.MeterForecastOkAsync(c.Admin, pm)); // control

        await R4Pm.ReadAsync(c.Admin, meter, 2_150m, Ago(10));
        await R4Pm.SweepAsync(other.Org);
        Assert.Empty(await CyclesAsync(fx, c.Org, pm));

        await R4Pm.SweepAsync(c.Org);
        Assert.Single(await CyclesAsync(fx, c.Org, pm));
    }

    [Fact] // spec 5.2 / K63 negative path: a meter trigger without meterId, with interval 0 or negative, with an unknown countFrom, with a meter of another asset or of another organization answers 422 naming params.&lt;field&gt;; nothing is saved
    public async Task K63_GivenInvalidMeterTriggerParams_WhenSaved_Then422NamingTheParam()
    {
        var c = await CtxAsync(fx, "r4r4-mtr-invalid");
        var asset = await NewAssetAsync(c);
        var (meter, _) = await R4Pm.MeterAsync(fx, c, asset);
        var (elsewhere, _) = await R4Pm.MeterAsync(fx, c, await NewAssetAsync(c));
        var other = await CtxAsync(fx, "r4r4-mtr-invalid-b");
        var (foreign, _) = await R4Pm.MeterAsync(fx, other, await NewAssetAsync(other));

        async Task RefusedAsync(string what, Dictionary<string, object?> trigger, string field)
        {
            var body = R4Pm.BodyWith(c, asset, [trigger]);
            await R1b.FieldErrorAsync(await R2Pm.CreateAsync(c.Admin, body), what, "params." + field, field);
            Assert.Equal(0L, await R2Pm.PmRowsByNameAsync(fx, c.Org, (string)body["name"]!));
        }

        var noMeter = R4Pm.MeterTrigger(meter, 100m);
        ((Dictionary<string, object?>)noMeter["params"]!).Remove(R4Pm.PMeterId);
        await RefusedAsync("meter trigger without a meter", noMeter, R4Pm.PMeterId);
        await RefusedAsync("interval 0", R4Pm.MeterTrigger(meter, 0m), R4Pm.PInterval);
        await RefusedAsync("negative interval", R4Pm.MeterTrigger(meter, -5m), R4Pm.PInterval);
        await RefusedAsync("unknown count-from", R4Pm.MeterTrigger(meter, 100m, countFrom: "sometimes"), R4Pm.PCountFrom);
        await RefusedAsync("meter of another asset", R4Pm.MeterTrigger(elsewhere, 100m), R4Pm.PMeterId);
        await RefusedAsync("meter of another organization", R4Pm.MeterTrigger(foreign, 100m), R4Pm.PMeterId);

        var ok = R4Pm.BodyWith(c, asset, [R4Pm.MeterTrigger(meter, 100m, countFrom: "due_value", suppressWhileOpen: true)]);
        var view = await R2Pm.CreateOkAsync(c.Admin, ok); // control
        var p = R2Pm.TriggersOf(view).Single()["params"]!;
        Assert.Equal(meter.ToString(), (string?)p[R4Pm.PMeterId]);
        Assert.Equal("due_value", (string?)p[R4Pm.PCountFrom]);
    }
}
