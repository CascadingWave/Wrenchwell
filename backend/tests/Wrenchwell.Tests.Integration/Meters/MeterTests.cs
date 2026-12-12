using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Infrastructure.R5Meters;

namespace Wrenchwell.Tests.Integration.Meters;

/// <summary>
/// Meters and readings through the API (round R5): AST-22 scenarios 1 to 6, PLT-34 AC1, AC2, AC3, AC5 and AC6, the
/// reasons for a decrease (rollover, replaced, correction), automatic rollover, retire, and the AST-25 S1 timeline
/// source (readings collapsed to daily aggregates). Every state change asserts its one audit event.
/// </summary>
public sealed class MeterTests(TestDatabase fx)
{
    private static DateTimeOffset Now => DateTimeOffset.UtcNow;

    [Fact] // AST-22 S1: a meter with unit hours and kind cumulative is saved; its unit is fixed once readings exist
    public async Task AST22_S1_GivenAsset_WhenMeterAddedWithUnitHours_ThenSavedAndUnitFixedOnceReadingsExist()
    {
        var c = await fx.NewAssetAsync();
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Running hours", c.Hours));
        Assert.Equal(1, await fx.AuditCountAsync(c.Org.Org.OrgId, "meter.created", meter));
        var m = await SummaryAsync(c.Admin, meter);
        Assert.Equal("cumulative", (string)m["kind"]!);
        Assert.Equal("hours", (string)m["unitCode"]!);
        Assert.Equal(1, (int)m["currentEpochNo"]!);

        // before readings the unit may change; after, it may not (service 422 and the database trigger)
        var changed = await R2.OkJsonAsync(await c.Admin.PutAsync($"/api/v1/meters/{meter}", new { name = "Running hours", unitValueId = c.Miles, source = "manual", rowVersion = (int)m["rowVersion"]! }));
        Assert.Equal("miles", (string)changed["meter"]!["unitCode"]!);
        await R2.OkJsonAsync(await c.Admin.PutAsync($"/api/v1/meters/{meter}", new { name = "Running hours", unitValueId = c.Hours, source = "manual", rowVersion = (int)changed["meter"]!["rowVersion"]! }));
        Assert.Equal(3, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @e AND action LIKE 'meter.%'", ("e", meter)));
        await ReadAsync(c.Admin, meter, 10m, Now.AddHours(-1));
        var rv = (int)(await SummaryAsync(c.Admin, meter))["rowVersion"]!;
        var refused = await c.Admin.PutAsync($"/api/v1/meters/{meter}", new { name = "Running hours", unitValueId = c.Miles, source = "manual", rowVersion = rv });
        await R4.AssertProblemFieldAsync(refused, "unitValueId");
        Assert.Equal("hours", (string)(await SummaryAsync(c.Admin, meter))["unitCode"]!);
        var trigger = await fx.AsAppAsync(c.Org.Org.OrgId, conn => Sql.RaisesAsync(conn, "UPDATE app.meter SET unit_value_id = @u, row_version = row_version + 1 WHERE id = @m", ("u", c.Miles), ("m", meter)));
        Assert.Equal("WW003", trigger.SqlState);
    }

    [Fact] // AST-22 S1 negative paths: missing name, kind, unit; a rollover on a gauge; a duplicate name; unauthenticated and malformed calls
    public async Task AST22_S1_GivenInvalidMeter_WhenAdded_ThenRefusedAndNothingWritten()
    {
        var c = await fx.NewAssetAsync();
        await R4.AssertProblemFieldAsync(await c.Admin.PostAsync($"/api/v1/assets/{c.Asset}/meters", Meter("  ", c.Hours)), "name");
        await R4.AssertProblemFieldAsync(await c.Admin.PostAsync($"/api/v1/assets/{c.Asset}/meters", new { name = "X", kind = "sideways", unitValueId = c.Hours, source = "manual" }), "kind");
        await R4.AssertProblemFieldAsync(await c.Admin.PostAsync($"/api/v1/assets/{c.Asset}/meters", new { name = "X", kind = "gauge", source = "manual" }), "unitValueId");
        await R4.AssertProblemFieldAsync(await c.Admin.PostAsync($"/api/v1/assets/{c.Asset}/meters", Meter("X", c.Hours, "gauge", 1000m)), "rolloverValue");
        await R4.AssertProblemFieldAsync(await c.Admin.PostAsync($"/api/v1/assets/{c.Asset}/meters", Meter(new string('x', 101), c.Hours)), "name");
        await CreateMeterAsync(c.Admin, c.Asset, Meter("Hours", c.Hours));
        await R4.AssertProblemFieldAsync(await c.Admin.PostAsync($"/api/v1/assets/{c.Asset}/meters", Meter(" hours ", c.Hours)), "name");
        Assert.Equal(1, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM app.meter WHERE asset_id = @a", ("a", c.Asset)));

        var anonymous = new ApiClient(fx.Api);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/v1/assets/{c.Asset}/meters")).StatusCode);
        var malformed = await c.Admin.PostAsync($"/api/v1/assets/{c.Asset}/meters", "not an object");
        Assert.True(malformed.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity, $"malformed body answered {(int)malformed.StatusCode}");
        Assert.Equal(1, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM app.meter WHERE asset_id = @a", ("a", c.Asset)));
    }

    [Fact] // AST-22 S2 / PLT-34 AC3: 1200 then 1100: flagged decrease, not current, a data-quality item; a correction supersedes it and clears the item
    public async Task AST22_S2_GivenCumulativeAt1200_When1100Arrives_ThenFlaggedNotCurrentAndDataQualityItem()
    {
        var c = await fx.NewAssetAsync();
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours));
        var first = await ReadAsync(c.Admin, meter, 1200m, Now.AddHours(-3));
        var low = await ReadAsync(c.Admin, meter, 1100m, Now.AddHours(-2));
        Assert.Equal("accepted", (string)low["outcome"]!);
        Assert.Equal(["decrease"], low["flags"]!.AsArray().Select(f => (string)f!));
        Assert.False((bool)low["current"]!);
        var lowId = Guid.Parse((string)low["readingId"]!);
        Assert.Equal(1, await fx.AuditCountAsync(c.Org.Org.OrgId, "meter_reading.recorded", lowId));

        var s = await SummaryAsync(c.Admin, meter);
        Assert.Equal(1200m, Num(s["current"]!["value"]));
        Assert.Equal(1, (int)s["needsReasonCount"]!);
        Assert.Equal(1, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM app.data_quality_item WHERE kind = 'meter_decrease' AND subject_id = @a AND status = 'open'", ("a", c.Asset)));

        // a reason is required to make it count: correction to 1250 supersedes it; the original stays
        await R4.AssertProblemFieldAsync(await c.Admin.PostAsync($"/api/v1/meter-readings/{lowId}/resolve", new { reason = "correction" }), "correctedValue");
        await R4.AssertProblemFieldAsync(await c.Admin.PostAsync($"/api/v1/meter-readings/{lowId}/resolve", new { reason = "because" }), "reason");
        var fixedR = await R2.OkJsonAsync(await c.Admin.PostAsync($"/api/v1/meter-readings/{lowId}/resolve", new { reason = "correction", correctedValue = 1250m, note = "Digits swapped" }));
        Assert.True((bool)fixedR["current"]!);
        Assert.Equal(1250m, Num((await SummaryAsync(c.Admin, meter))["current"]!["value"]));
        Assert.Equal(1, await fx.AuditCountAsync(c.Org.Org.OrgId, "meter_reading.resolved", lowId));
        Assert.Equal(1, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM app.meter_reading WHERE id = @r", ("r", lowId)));
        Assert.Equal(1, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM app.data_quality_item WHERE kind = 'meter_decrease' AND subject_id = @a AND status = 'resolved'", ("a", c.Asset)));
        Assert.Equal(0, (int)(await SummaryAsync(c.Admin, meter))["needsReasonCount"]!);

        // a resolved (superseded) reading cannot be resolved again; an unflagged reading needs no reason
        await R4Assets.ProblemAsync(await c.Admin.PostAsync($"/api/v1/meter-readings/{lowId}/resolve", new { reason = "correction", correctedValue = 1300m }), HttpStatusCode.Conflict);
        await R4Assets.ProblemAsync(await c.Admin.PostAsync($"/api/v1/meter-readings/{(string)first["readingId"]!}/resolve", new { reason = "rollover" }), HttpStatusCode.Conflict);
    }

    [Fact] // AST-22 S2: a decrease explained as a replaced meter starts a new epoch and total life continues
    public async Task AST22_S2_GivenDecrease_WhenReasonIsReplaced_ThenNewEpochAndLifetimeContinues()
    {
        var c = await fx.NewAssetAsync();
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours));
        await ReadAsync(c.Admin, meter, 500m, Now.AddHours(-3));
        var low = await ReadAsync(c.Admin, meter, 3m, Now.AddHours(-2));
        var res = await R2.OkJsonAsync(await c.Admin.PostAsync($"/api/v1/meter-readings/{(string)low["readingId"]!}/resolve", new { reason = "replaced", note = "Hour meter swapped" }));
        Assert.True((bool)res["current"]!);
        var d = await DetailAsync(c.Admin, meter);
        Assert.Equal(2, d["epochs"]!.AsArray().Count);
        Assert.Equal("replacement", (string)d["epochs"]![1]!["reason"]!);
        Assert.Equal(3m, Num(d["meter"]!["current"]!["value"]));
        Assert.Equal(500m, Num(d["meter"]!["current"]!["lifetimeValue"]));
        var next = await ReadAsync(c.Admin, meter, 10m, Now.AddHours(-1));
        Assert.Empty(next["flags"]!.AsArray());
        Assert.Equal(507m, Num((await SummaryAsync(c.Admin, meter))["current"]!["lifetimeValue"]));
    }

    [Fact] // AST-22 S3 / PLT-34 AC1: the same reading posted again returns the first; the same key with a different payload is 409
    public async Task AST22_S3_GivenReadingWithSourceRef_WhenPostedAgain_ThenOneRowAndSecondCallReturnsFirst()
    {
        var c = await fx.NewAssetAsync();
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours));
        var at = Now.AddMinutes(-30);
        var first = await ReadAsync(c.Admin, meter, 42.5m, at, "R1");
        var again = await PostReadingAsync(c.Admin, meter, 42.5m, at, "R1");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var body = await R2.OkJsonAsync(again);
        Assert.Equal("duplicate", (string)body["outcome"]!);
        Assert.Equal((string)first["readingId"]!, (string)body["readingId"]!);
        await R4Assets.ProblemAsync(await PostReadingAsync(c.Admin, meter, 43m, at, "R1"), HttpStatusCode.Conflict);
        await R4Assets.ProblemAsync(await PostReadingAsync(c.Admin, meter, 42.5m, at.AddMinutes(1), "R1"), HttpStatusCode.Conflict);
        Assert.Equal(1, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", meter)));
        Assert.Equal(1, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM audit.audit_event WHERE action = 'meter_reading.recorded' AND entity_id = @r", ("r", Guid.Parse((string)first["readingId"]!))));
    }

    [Fact] // AST-22 S4: readings at 08:00 and 10:00, then 09:00 arrives last: inserted in order, deltas recomputed, current is still the latest observed
    public async Task AST22_S4_GivenReadingsAt8And10_When9ArrivesLast_ThenInOrderAndCurrentIsLatest()
    {
        var c = await fx.NewAssetAsync();
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours));
        var day = Now.AddDays(-1);
        var t8 = new DateTimeOffset(day.Year, day.Month, day.Day, 8, 0, 0, TimeSpan.Zero);
        await ReadAsync(c.Admin, meter, 100m, t8);
        var ten = await ReadAsync(c.Admin, meter, 120m, t8.AddHours(2));
        var nine = await ReadAsync(c.Admin, meter, 110m, t8.AddHours(1));
        Assert.Empty(nine["flags"]!.AsArray());
        Assert.False((bool)nine["current"]!);
        Assert.Equal((string)ten["readingId"]!, (string)(await SummaryAsync(c.Admin, meter))["current"]!["id"]!);

        var rows = await ReadingsAsync(c.Admin, meter);
        Assert.Equal([120m, 110m, 100m], rows.Select(r => (decimal)r!["value"]!));
        Assert.Equal([10m, 10m, null], rows.Select(r => Num(r!["delta"])));

        // an out-of-order reading that does not fit (above the later one) is a conflict: stored, flagged, not counted
        var bad = await ReadAsync(c.Admin, meter, 130m, t8.AddMinutes(90));
        Assert.Equal(["conflict"], bad["flags"]!.AsArray().Select(f => (string)f!));
        Assert.Equal(120m, Num((await SummaryAsync(c.Admin, meter))["current"]!["value"]));
    }

    [Fact] // AST-22 S5 / PLT-34 AC2: a reading observed a day ahead is rejected beyond the skew tolerance, not clamped; inside the tolerance it is accepted and flagged
    public async Task AST22_S5_GivenNow_WhenReadingObservedOneDayAhead_ThenRejectedAndNotClamped()
    {
        var c = await fx.NewAssetAsync();
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours));
        var refused = await PostReadingAsync(c.Admin, meter, 10m, Now.AddDays(1));
        await R4.AssertProblemFieldAsync(refused, "observedAt");
        Assert.Equal(0, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", meter)));

        var near = await ReadAsync(c.Admin, meter, 10m, Now.AddSeconds(60));
        Assert.Equal(["future_time"], near["flags"]!.AsArray().Select(f => (string)f!));
        Assert.True((bool)near["current"]!);

        // boundary checklist for the value: negative cumulative, missing value
        await R4.AssertProblemFieldAsync(await PostReadingAsync(c.Admin, meter, -1m, Now.AddMinutes(-1)), "value");
        await R4.AssertProblemFieldAsync(await c.Admin.PostAsync($"/api/v1/meters/{meter}/readings", new { observedAt = Now }), "value");
    }

    [Fact] // AST-22 S6: Replace meter starts a new epoch and total life continues
    public async Task AST22_S6_GivenMeterWithReadings_WhenReplaced_ThenNewEpochAndTotalLifeContinues()
    {
        var c = await fx.NewAssetAsync();
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours));
        await ReadAsync(c.Admin, meter, 4100m, Now.AddHours(-5));
        await ReadAsync(c.Admin, meter, 4120m, Now.AddHours(-4));
        var rv = (int)(await SummaryAsync(c.Admin, meter))["rowVersion"]!;
        await R4.AssertProblemFieldAsync(await c.Admin.PostAsync($"/api/v1/meters/{meter}/replace", new { replacedAt = Now.AddHours(-3), initialValue = 0m, rowVersion = rv }), "reason");
        await R4.AssertProblemFieldAsync(await c.Admin.PostAsync($"/api/v1/meters/{meter}/replace", new { replacedAt = Now.AddHours(-6), initialValue = 0m, reason = "x", rowVersion = rv }), "replacedAt");
        var d = await R2.OkJsonAsync(await c.Admin.PostAsync($"/api/v1/meters/{meter}/replace", new { replacedAt = Now.AddHours(-3), initialValue = 0m, reason = "Gauge failed", rowVersion = rv }));
        Assert.Equal(1, await fx.AuditCountAsync(c.Org.Org.OrgId, "meter.replaced", meter));
        Assert.Equal(2, (int)d["meter"]!["currentEpochNo"]!);
        Assert.Equal(2, d["epochs"]!.AsArray().Count);
        Assert.Equal(4120m, Num(d["meter"]!["current"]!["lifetimeValue"]));

        var after = await ReadAsync(c.Admin, meter, 5m, Now.AddHours(-2));
        Assert.Empty(after["flags"]!.AsArray()); // 5 after a new register at 0 is not a decrease
        var s = await SummaryAsync(c.Admin, meter);
        Assert.Equal(5m, Num(s["current"]!["value"]));
        Assert.Equal(4125m, Num(s["current"]!["lifetimeValue"]));

        // a late reading for the old register (observed before the swap) goes to epoch 1 and is judged against epoch 1
        var late = await ReadAsync(c.Admin, meter, 4125m, Now.AddMinutes(-210));
        Assert.Empty(late["flags"]!.AsArray());
        var rows = await ReadingsAsync(c.Admin, meter);
        Assert.Equal(1, (int)rows.Single(r => (string)r!["id"]! == (string)late["readingId"]!)!["epochNo"]!);
        Assert.Equal(4125m, Num((await SummaryAsync(c.Admin, meter))["current"]!["lifetimeValue"]));
    }

    [Fact] // rollover: a cumulative meter wrapping past its rollover value is a rollover (new epoch), not a decrease
    public async Task AST22_Rollover_GivenOdometerNearTop_WhenItWraps_ThenRolloverEpochAndLifetimeContinues()
    {
        var c = await fx.NewAssetAsync();
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Odometer", c.Miles, rollover: 100_000m));
        await ReadAsync(c.Admin, meter, 99_950m, Now.AddHours(-3));
        var wrapped = await ReadAsync(c.Admin, meter, 30m, Now.AddHours(-2));
        Assert.True((bool)wrapped["rollover"]!);
        Assert.Empty(wrapped["flags"]!.AsArray());
        var d = await DetailAsync(c.Admin, meter);
        Assert.Equal("rollover", (string)d["epochs"]![1]!["reason"]!);
        Assert.Equal(100_030m, Num(d["meter"]!["current"]!["lifetimeValue"]));
        Assert.Equal(0, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM app.data_quality_item WHERE kind = 'meter_decrease' AND subject_id = @a", ("a", c.Asset)));
        var rows = await ReadingsAsync(c.Admin, meter);
        Assert.Equal(80m, Num(rows[0]!["delta"]));

        // at or above the rollover value is refused; a lower reading far from the top is a decrease
        await R4.AssertProblemFieldAsync(await PostReadingAsync(c.Admin, meter, 100_000m, Now.AddMinutes(-90)), "value");
        var low = await ReadAsync(c.Admin, meter, 10m, Now.AddHours(-1));
        Assert.Equal(["decrease"], low["flags"]!.AsArray().Select(f => (string)f!));

        // the user explains it as a rollover: a new epoch with the register size added
        var res = await R2.OkJsonAsync(await c.Admin.PostAsync($"/api/v1/meter-readings/{(string)low["readingId"]!}/resolve", new { reason = "rollover" }));
        Assert.True((bool)res["rollover"]!);
        Assert.Equal(200_010m, Num((await SummaryAsync(c.Admin, meter))["current"]!["lifetimeValue"]));
    }

    [Fact] // PLT-34 AC1, AC2, AC5: a batch answers accepted, duplicate or rejected with reasons; another organization's meter is rejected not found; no meters.create is 403
    public async Task PLT34_AC1_GivenBatch_WhenPostedTwice_ThenStoredOnceAndOutcomesListed()
    {
        var c = await fx.NewAssetAsync();
        var other = await fx.NewAssetAsync("mtr-other");
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours, source: "api"));
        var foreign = await CreateMeterAsync(other.Admin, other.Asset, Meter("Run hours", other.Hours, source: "api"));
        var t = Now.AddHours(-1);
        object Item(Guid m, decimal v, DateTimeOffset at, string key) => new { meterId = m, value = v, observedAt = at, sourceRef = key };
        var batch = new
        {
            readings = new[]
            {
                Item(meter, 10m, t, "plc-1"), Item(meter, 11m, t.AddMinutes(10), "plc-2"), Item(meter, 10m, t, "plc-1"), Item(foreign, 5m, t, "plc-3"),
                Item(Ids.New(), 5m, t, "plc-4"), Item(meter, 12m, Now.AddDays(1), "plc-5"),
            },
        };
        var res = await R2.OkJsonAsync(await c.Admin.PostAsync("/api/v1/meter-readings", batch));
        var outcomes = res["results"]!.AsArray().Select(r => ((string)r!["outcome"]!, (string?)r["code"])).ToList();
        Assert.Equal([("accepted", null), ("accepted", null), ("duplicate", null), ("rejected", "not_found"), ("rejected", "not_found"), ("rejected", "future_time")], outcomes);
        Assert.Equal(2, (int)res["accepted"]!);
        Assert.Equal(1, (int)res["duplicates"]!);
        Assert.Equal(3, (int)res["rejected"]!);
        Assert.Equal(res["results"]![3]!["message"]!.ToJsonString(), res["results"]![4]!["message"]!.ToJsonString()); // no hint the foreign meter exists

        var again = await R2.OkJsonAsync(await c.Admin.PostAsync("/api/v1/meter-readings", batch));
        Assert.Equal(0, (int)again["accepted"]!);
        Assert.Equal(3, (int)again["duplicates"]!);
        Assert.Equal(2, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", meter)));
        Assert.Equal(0, await fx.CountAsync(other.Org.Org.OrgId, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", foreign)));
        Assert.Equal(0, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m AND source_ref = 'plc-5'", ("m", meter)));

        // AC5: a principal without meters.create gets 403; the single-reading route answers another organization's meter with 404
        var email = $"auditor-{Guid.NewGuid():N}@{c.Org.Org.Code}.test";
        await fx.CreateUserAsync(c.Org.Org.OrgId, "Ari Auditor", email, BaselineRoles.Auditor);
        var auditor = await fx.SessionAsync(c.Org.Org.Code, email);
        Assert.Equal(HttpStatusCode.Forbidden, (await auditor.PostAsync("/api/v1/meter-readings", batch)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostReadingAsync(auditor, meter, 13m, Now)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await auditor.GetAsync($"/api/v1/meters/{meter}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostReadingAsync(c.Admin, foreign, 13m, Now)).StatusCode);

        // negative checklist: empty batch, missing meter id, missing key and time on the machine route, unauthenticated
        await R4.AssertProblemFieldAsync(await c.Admin.PostAsync("/api/v1/meter-readings", new { readings = Array.Empty<object>() }), "readings");
        var noKey = await R2.OkJsonAsync(await c.Admin.PostAsync("/api/v1/meter-readings", new { readings = new object[] { new { meterId = meter, value = 1m }, new { value = 1m } } }));
        Assert.All(noKey["results"]!.AsArray(), r => Assert.Equal("rejected", (string)r!["outcome"]!));
        var anonymous = new ApiClient(fx.Api);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/v1/meter-readings", batch)).StatusCode);
    }

    [Fact] // PLT-34 AC6: a correction writes a superseding row; the original remains, with its audit trail
    public async Task PLT34_AC6_GivenWrongReading_WhenCorrected_ThenSupersedingRowAndOriginalRemains()
    {
        var c = await fx.NewAssetAsync();
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours));
        await ReadAsync(c.Admin, meter, 100m, Now.AddHours(-2));
        var wrong = await ReadAsync(c.Admin, meter, 1500m, Now.AddHours(-1));
        var wrongId = Guid.Parse((string)wrong["readingId"]!);
        await R4.AssertProblemFieldAsync(await c.Admin.PostAsync($"/api/v1/meter-readings/{wrongId}/correct", new { value = 150m }), "note");
        var corrected = await R2.OkJsonAsync(await c.Admin.PostAsync($"/api/v1/meter-readings/{wrongId}/correct", new { value = 150m, note = "Extra zero typed" }));
        Assert.True((bool)corrected["current"]!);
        var rows = await ReadingsAsync(c.Admin, meter);
        var original = rows.Single(r => (string)r!["id"]! == wrongId.ToString())!;
        var copy = rows.Single(r => (string?)r!["supersedesReadingId"] == wrongId.ToString())!;
        Assert.True((bool)original["superseded"]!);
        Assert.Equal(1500m, Num(original["value"]));
        Assert.Equal(150m, Num(copy["value"]));
        Assert.Equal(50m, Num(copy["delta"]));
        Assert.StartsWith("Correction: Extra zero typed", (string)copy["flagReason"]!);
        Assert.Equal(1, await fx.AuditCountAsync(c.Org.Org.OrgId, "meter_reading.corrected", wrongId));
        Assert.Equal(1, await fx.AuditCountAsync(c.Org.Org.OrgId, "meter_reading.recorded", wrongId));

        // readings are never updated or deleted by the application role
        var upd = await fx.AsAppAsync(c.Org.Org.OrgId, conn => Sql.RaisesAsync(conn, "UPDATE app.meter_reading SET value = 1 WHERE id = @r", ("r", wrongId)));
        Assert.Equal("42501", upd.SqlState);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await c.Admin.SendAsync(HttpMethod.Delete, $"/api/v1/meters/{meter}", null)).StatusCode);
    }

    [Fact] // retire, never delete: a retired meter keeps its history and takes no readings
    public async Task AST22_GivenMeter_WhenRetired_ThenHistoryKeptAndReadingsRefused()
    {
        var c = await fx.NewAssetAsync();
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours));
        var keepAt = Now.AddHours(-1);
        await ReadAsync(c.Admin, meter, 10m, keepAt, "keep-1");
        var rv = (int)(await SummaryAsync(c.Admin, meter))["rowVersion"]!;
        await R4.AssertProblemFieldAsync(await c.Admin.PostAsync($"/api/v1/meters/{meter}/retire", new { rowVersion = rv }), "reason");
        var d = await R2.OkJsonAsync(await c.Admin.PostAsync($"/api/v1/meters/{meter}/retire", new { reason = "Asset converted", rowVersion = rv }));
        Assert.Equal("retired", (string)d["meter"]!["status"]!);
        Assert.Equal(1, await fx.AuditCountAsync(c.Org.Org.OrgId, "meter.retired", meter));
        await R4Assets.ProblemAsync(await PostReadingAsync(c.Admin, meter, 11m, Now), HttpStatusCode.Conflict);
        Assert.Equal(HttpStatusCode.OK, (await PostReadingAsync(c.Admin, meter, 10m, keepAt, "keep-1")).StatusCode); // a replay still answers the original
        Assert.Single(await ReadingsAsync(c.Admin, meter));
        Assert.Contains((await R2.OkJsonAsync(await c.Admin.GetAsync($"/api/v1/assets/{c.Asset}/meters")))["meters"]!.AsArray(), m => (string)m!["id"]! == meter.ToString());
    }

    [Fact] // AST-25 S1: readings on the asset timeline are collapsed to daily aggregates; the meter source is available, not listed as missing
    public async Task AST25_S1_GivenMeterReadingsOnTwoDays_WhenTimelineOpens_ThenOneEventPerMeterPerDay()
    {
        var c = await fx.NewAssetAsync();
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours));
        var noon = new DateTimeOffset(Now.UtcDateTime.Date, TimeSpan.Zero).AddDays(-3).AddHours(17); // midday in the America/Chicago test site
        await ReadAsync(c.Admin, meter, 100m, noon);
        await ReadAsync(c.Admin, meter, 104m, noon.AddHours(1));
        await ReadAsync(c.Admin, meter, 108m, noon.AddHours(2));
        await ReadAsync(c.Admin, meter, 120m, noon.AddDays(1));
        await ReadAsync(c.Admin, meter, 90m, noon.AddDays(1).AddHours(1)); // flagged decrease: left out of the aggregate

        var page = await R2.OkJsonAsync(await c.Admin.GetAsync($"/api/v1/timeline/assets/{c.Asset}?eventType=meter_reading"));
        Assert.Contains("meter_reading", page["availableTypes"]!.AsArray().Select(t => (string)t!));
        Assert.DoesNotContain("meter_reading", page["notYetAvailableTypes"]!.AsArray().Select(t => (string)t!));
        var items = page["items"]!.AsArray();
        Assert.Equal(2, items.Count);
        Assert.Equal("Run hours: 1 reading, latest 120 Hours, +12 Hours in the day", (string)items[0]!["summary"]!);
        Assert.Equal("Run hours: 3 readings, latest 108 Hours", (string)items[1]!["summary"]!);
        Assert.Equal("Ada Admin", (string?)items[0]!["actorName"]); // the day's latest reading's recorder, resolved by the timeline service

        // the daily aggregates endpoint agrees (site zone days)
        var daily = await R2.OkJsonAsync(await c.Admin.GetAsync($"/api/v1/meters/{meter}/daily"));
        Assert.Equal(2, (int)daily["total"]!);
        Assert.Equal(3, (int)daily["items"]![1]!["readings"]!);
        Assert.Equal(8m, Num(daily["items"]![1]!["usage"]));
        Assert.Equal(12m, Num(daily["items"]![0]!["usage"]));

        // filter by date range: only the first day
        var day1 = DateOnly.FromDateTime(noon.ToOffset(TimeSpan.FromHours(-5)).DateTime);
        var filtered = await R2.OkJsonAsync(await c.Admin.GetAsync($"/api/v1/timeline/assets/{c.Asset}?eventType=meter_reading&from={day1:yyyy-MM-dd}&to={day1:yyyy-MM-dd}"));
        Assert.Single(filtered["items"]!.AsArray());
    }

    [Fact] // site scope (negative): a user whose sites exclude the asset's site gets 404 for its meters, like a missing record
    public async Task AST22_GivenMeterOutsideSiteScope_WhenUserRequestsIt_ThenNotFound()
    {
        var c = await fx.NewAssetAsync();
        var meter = await CreateMeterAsync(c.Admin, c.Asset, Meter("Run hours", c.Hours));
        var email = $"planner-{Guid.NewGuid():N}@{c.Org.Org.Code}.test";
        await fx.CreateUserAsync(c.Org.Org.OrgId, "Site Two Planner", email, BaselineRoles.Planner, [c.Structure.Site2]);
        var planner = await fx.SessionAsync(c.Org.Org.Code, email);
        Assert.Equal(HttpStatusCode.NotFound, (await planner.GetAsync($"/api/v1/meters/{meter}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await planner.GetAsync($"/api/v1/assets/{c.Asset}/meters")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostReadingAsync(planner, meter, 1m, Now)).StatusCode);
        Assert.Equal(0, await fx.CountAsync(c.Org.Org.OrgId, "SELECT count(*) FROM app.meter_reading WHERE meter_id = @m", ("m", meter)));
    }
}
