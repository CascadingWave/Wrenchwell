using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R3Pm;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R4c, the two closing gaps (dev_scratch\briefs\qa_r4c.md): K75 (PMS-20 AC5 outlier flag on meter readings, M050) and K76 (PMS-03 AC4
/// hard maximum breach recorded on pm_cycle, M050). Written before the code: the new PmCycleFact member is read from the cycles route as JSON
/// (hardMaxBreachedAt), the new column through SQL (to_jsonb of pm_cycle), the new rule values through RuleLookup (the rule set that holds the
/// key is found by SQL, so no set name is hard-coded). Assumptions G1-G6 (R3Support), B1-B5 (R2Support), R1-R5 (R4Support), M1-M4
/// (PmMeterTests, M3 now superseded by K75); also:
/// O1. The outlier rule keys end in "outlier_delta_factor" and "outlier_min_readings" (a platform rule set row, org_id null; the highest
///     version wins); the factor may be fractional and is read as a number, the minimum as an integer.
/// O2. "Previous counted readings" includes the meter's first reading; the tests post enough steady readings (at least min + 1 after the first)
///     that counting readings or deltas gives the same verdict, and fewer than min - 1 after the first for the not-flagged case.
/// O3. An outlier is resolved through the existing Meters resolve path (POST /meter-readings/{id}/resolve) with reason "correction" and the
///     same value (the reading confirmed as true); the superseding reading is accepted unflagged and counts for the PM meter trigger.
/// O4. The duplicate half of PMS-20 AC5 uses the API reading route, which accepts sourceRef (R5Meters.Reading); both posts answer 2xx.
/// O5. K76 set-up (G3): after the first sweep generates the regulated cycle, its hard_max_local_date (and the instance's
///     hard_max_due_local_date) is moved to yesterday when it is not already in the past, as the superuser with triggers off, so a sweep
///     "now" runs past the hard maximum; this is set-up only, never asserted as product behaviour.
/// Red until R4c exists.
/// </summary>
public sealed class PmR4GapTests(TestDatabase fx)
{
    private const decimal Step = 10m;

    private static DateOnly T => TodayIn(Chicago);

    private static DateTimeOffset Ago(double minutes) => DateTimeOffset.UtcNow.AddMinutes(-minutes);

    // ------------------------------------------------------------------------------------------- helpers

    /// <summary>O1: the value of a platform rule whose key ends in <paramref name="key"/>, read through RuleLookup (never a literal).</summary>
    private async Task<decimal> RuleNumberAsync(Guid org, string key)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT json_build_object('set', s.name, 'key', v.rule_key)::text
            FROM rules.rule_value v JOIN rules.rule_set s ON s.id = v.rule_set_id
            WHERE s.org_id IS NULL AND (v.rule_key = @k OR v.rule_key LIKE '%.' || @k)
            ORDER BY s.version DESC LIMIT 1
            """, ("k", key)));
        var found = (JsonNode.Parse(Assert.Single(rows)) as JsonObject)!; // O1: the key is in the platform rule data (system seed, K75)
        var set = (string)found["set"]!;
        var fullKey = (string)found["key"]!;
        return await fx.RunAsync(org, async sp => (await sp.GetRequiredService<RuleLookup>().GetAsync(set, fullKey)).Number
                                                  ?? throw new InvalidOperationException($"Rule {set}/{fullKey} is not a number."));
    }

    private async Task<(decimal Factor, int MinReadings)> OutlierRulesAsync(Guid org)
    {
        var factor = await RuleNumberAsync(org, "outlier_delta_factor");
        var min = (int)await RuleNumberAsync(org, "outlier_min_readings");
        Assert.True(factor > 1m, $"outlier_delta_factor {factor} (rule data)");
        Assert.True(min >= 2, $"outlier_min_readings {min} (rule data)");
        return (factor, min);
    }

    /// <summary>A context, a new asset with a new hour meter and a first reading <paramref name="baseline"/> two hours ago.</summary>
    private async Task<(R2Pm.Ctx C, Guid Asset, Guid Meter)> MeteredAsync(string key, decimal baseline)
    {
        var c = await CtxAsync(fx, key);
        var asset = await NewAssetAsync(c);
        var (meter, _) = await R4Pm.MeterAsync(fx, c, asset);
        await R4Pm.ReadAsync(c.Admin, meter, baseline, Ago(120));
        return (c, asset, meter);
    }

    /// <summary>Activates a meter PM (one meter trigger) on the asset and runs a first sweep (R5); returns the PM and its instance.</summary>
    private async Task<(Guid Pm, Guid Instance)> MeterPmAsync(R2Pm.Ctx c, Guid asset, Guid meter, decimal interval)
    {
        var view = await ActivateAsync(fx, c, R4Pm.BodyWith(c, asset, [R4Pm.MeterTrigger(meter, interval)]));
        await R4Pm.SweepAsync(c.Org);
        return (R1b.Id(view), InstanceId(view));
    }

    private Task<long> OutlierRowAsync(Guid org, Guid reading) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.meter_reading WHERE id = @r AND 'outlier' = ANY(flags) AND flag_reason IS NOT NULL", ("r", reading));

    private static DateTimeOffset Instant(JsonNode? n) => DateTimeOffset.Parse((string)n!, CultureInfo.InvariantCulture);

    // ============================================================================ K75 / PMS-20 AC5 outlier

    [Fact] // PMS-20-AC5 / K75 / O1-O3: steady deltas of 10 (at least outlier_min_readings + 1 after the first reading), then a reading whose delta is above outlier_delta_factor x the average delta (rule data): it is stored with flags [outlier] and a flag_reason; a sweep generates nothing from it although it reaches baseline + interval; resolved through the Meters resolve path it counts: the next sweep generates exactly one order
    public async Task PMS20_AC5_GivenTypicalDeltasThenTenfoldJump_WhenPosted_ThenStoredFlaggedOutlierAndNotConsumedUntilResolved()
    {
        const decimal baseline = 1_000m;
        var (c, asset, meter) = await MeteredAsync("r4c-outlier-jump", baseline);
        var (factor, min) = await OutlierRulesAsync(c.Org);
        var steady = Math.Max(4, min + 1);
        var interval = steady * Step + Step / 2; // the steady readings stop just short of the due; the outlier passes it
        var (pm, instance) = await MeterPmAsync(c, asset, meter, interval);

        var value = baseline;
        for (var i = 1; i <= steady; i++)
        {
            value += Step;
            var r = await R4Pm.ReadAsync(c.Admin, meter, value, Ago(100 - i * (70.0 / steady)));
            Assert.DoesNotContain("outlier", R4Pm.Flags(r));
        }

        await R4Pm.SweepAsync(c.Org);
        Assert.Empty(await CyclesAsync(fx, c.Org, pm));

        var jump = value + Step * factor + Step * (factor / 2m) + Step; // delta well above factor x the average delta (Step)
        Assert.True(jump >= baseline + interval, "the outlier alone reaches the due value");
        var outlier = await R4Pm.ReadAsync(c.Admin, meter, jump, Ago(20));
        var outlierId = R4Pm.ReadingId(outlier);

        Assert.Contains("outlier", R4Pm.Flags(outlier));
        Assert.Equal(1L, await OutlierRowAsync(c.Org, outlierId));

        await R4Pm.SweepAsync(c.Org);

        Assert.Empty(await CyclesAsync(fx, c.Org, pm));
        Assert.Empty(await OrdersAsync(fx, c.Org, pm));
        var state = Assert.Single(await R4Pm.InstanceMetersAsync(fx, c.Org, instance));
        Assert.NotEqual(jump, R4Pm.DecN(state["last_reading_value"]));

        await R1b.OkAsync(await R4Pm.ResolveAsync(c.Admin, outlierId, "correction", jump, "Checked on the hour meter: the value is right (synthetic)"), "resolve the outlier");
        await R4Pm.SweepAsync(c.Org);

        Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Single(await OrdersAsync(fx, c.Org, pm));
        await R4Pm.SweepAsync(c.Org);
        Assert.Single(await OrdersAsync(fx, c.Org, pm)); // no duplicate
    }

    [Fact] // PMS-20-AC5 / K75 / O2: with fewer than outlier_min_readings previous readings a very large delta is NOT flagged (no outlier flag, no flag_reason) and counts at once: a meter PM whose due it passes generates one order on the next sweep
    public async Task PMS20_AC5_GivenFewReadings_WhenLargeDelta_ThenNotFlagged()
    {
        const decimal baseline = 1_000m;
        var (c, asset, meter) = await MeteredAsync("r4c-outlier-few", baseline);
        var (factor, min) = await OutlierRulesAsync(c.Org);
        var (pm, _) = await MeterPmAsync(c, asset, meter, 100m);

        var value = baseline;
        for (var i = 1; i <= min - 2; i++) // the first reading + (min - 2) = min - 1 previous readings
        {
            value += Step;
            await R4Pm.ReadAsync(c.Admin, meter, value, Ago(100 - i * 5));
        }

        var big = value + Step * factor * 5m + 100m;
        var reading = await R4Pm.ReadAsync(c.Admin, meter, big, Ago(20));

        Assert.DoesNotContain("outlier", R4Pm.Flags(reading));
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.meter_reading WHERE id = @r AND 'outlier' = ANY(flags)", ("r", R4Pm.ReadingId(reading))));

        await R4Pm.SweepAsync(c.Org);

        Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Single(await OrdersAsync(fx, c.Org, pm));
    }

    [Fact] // PMS-20-AC5 (duplicate half, existing Meters behaviour) / O4: the same API reading (same sourceRef) posted twice answers 2xx both times and is stored once
    public async Task PMS20_AC5_GivenSameSourceRefTwice_WhenPosted_ThenOneReadingStored()
    {
        var (c, _, meter) = await MeteredAsync("r4c-dup-ref", 500m);
        var key = "qa-r4c-dup-" + Guid.NewGuid().ToString("N")[..8];
        var at = Ago(10);

        var first = await R5Meters.PostReadingAsync(c.Admin, meter, 520m, at, key);
        var again = await R5Meters.PostReadingAsync(c.Admin, meter, 520m, at, key);

        Assert.True(first.IsSuccessStatusCode && again.IsSuccessStatusCode, $"both posts answer 2xx ({(int)first.StatusCode}, {(int)again.StatusCode})");
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m AND source_ref = @k", ("m", meter), ("k", key)));
        Assert.Equal(2L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", meter))); // the first reading + one
    }

    // ============================================================================ K76 / PMS-03 AC4 hard maximum breach recorded

    [Fact] // PMS-03-AC4 / K76 / O5: a regulated PM whose open cycle is past its hard maximum: a sweep sets pm_cycle.hard_max_breached_at; the instance is Overdue, the PM still Active, the order still open, the cycle still open; a sweep a day later leaves hard_max_breached_at unchanged; GET /scheduling/pm/cycles returns hardMaxBreachedAt equal to the stored instant
    public async Task PMS03_AC4_GivenRegulatedPastHardMax_WhenSweptTwice_ThenBreachRecordedOnceAndPmNotCancelled()
    {
        var c = await CtxAsync(fx, "r4c-hardmax-breach");
        var due = T.AddDays(-3);
        var pm = R1b.Id(await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 14, regulated: true)));
        await BackdateAsync(fx, pm, due, due.AddDays(-40));
        await SweepAsync(c.Org);

        var generated = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        var cycleId = Gid(generated, "id");
        var wo = Gid(Assert.Single(await OrdersAsync(fx, c.Org, pm)), "id");
        var yesterday = T.AddDays(-1);
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.pm_cycle SET hard_max_local_date = @m WHERE id = @c AND (hard_max_local_date IS NULL OR hard_max_local_date >= @t)
            """, ("m", yesterday), ("c", cycleId), ("t", T));
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.pm_instance SET hard_max_due_local_date = @m WHERE pm_schedule_id = @p AND (hard_max_due_local_date IS NULL OR hard_max_due_local_date >= @t)
            """, ("m", yesterday), ("p", pm), ("t", T));
        var before = DateTimeOffset.UtcNow.AddMinutes(-5);

        await SweepAsync(c.Org);

        var breached = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.True(Dn(breached, "hard_max_local_date") is { } max && max < T, $"set-up: the hard maximum {S(breached, "hard_max_local_date")} is past");
        Assert.NotNull(breached["hard_max_breached_at"]);
        var at = Instant(breached["hard_max_breached_at"]);
        Assert.InRange(at, before.AddDays(-1), DateTimeOffset.UtcNow.AddMinutes(5));
        Assert.Equal(PmCycleOutcomes.Open, S(breached, "outcome"));
        Assert.Equal(PmInstanceStates.Overdue, S(Assert.Single(await InstancesAsync(fx, c.Org, pm)), "state"));
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.pm_schedule WHERE id = @p AND state = @s", ("p", pm), ("s", PmStates.Active)));
        var status = S(await OrderRowAsync(fx, c.Org, wo), "status");
        Assert.DoesNotContain(status, new[] { "cancelled", "declined", "completed", "closed" });

        await SweepAsync(c.Org, Morning(T.AddDays(1)));

        var later = (await CyclesAsync(fx, c.Org, pm)).Single(x => Gid(x, "id") == cycleId);
        Assert.Equal(at, Instant(later["hard_max_breached_at"]));
        Assert.Equal(PmCycleOutcomes.Open, S(later, "outcome"));
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.pm_schedule WHERE id = @p AND state = @s", ("p", pm), ("s", PmStates.Active)));
        Assert.DoesNotContain(S(await OrderRowAsync(fx, c.Org, wo), "status"), new[] { "cancelled", "declined", "completed", "closed" });

        var fact = (await FactsOkAsync(c.Admin, pm)).Single(f => Gid(f, "id") == cycleId);
        Assert.NotNull(fact["hardMaxBreachedAt"]);
        Assert.True((Instant(fact["hardMaxBreachedAt"]) - at).Duration() < TimeSpan.FromMilliseconds(1), $"the route returns the stored instant ({fact["hardMaxBreachedAt"]}, {at:O})");
    }
}
