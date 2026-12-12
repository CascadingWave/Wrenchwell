using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run4.R3Pm;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R4 sibling (K78; spec 7.10, PMS-17, PMS-10 AC6): the look-ahead shows the next meter cycle of each active meter trigger as a Forecast
/// row (forecast true, triggerKind meter) on the meter forecast date when that date falls inside the horizon, so the parts demand forecast
/// counts a meter-only PM's part lines; and GET /scheduling/pm?state=all lists every state. Assumptions G1-G6, B1-B5, R1-R5; also:
/// L1. The forecast date of the look-ahead row equals the forecastDate of GET /scheduling/pm/{id}/meter-forecast (same rolling rate, K58).
/// L2. Readings are posted before activation (as PmMeterTests' forecast test does): the baseline is the current reading (M1), so
///     next due = current + interval and the forecast date = today + ceil(interval / rate).
/// L3. "Not enough data" (enoughData false: fewer than 2 counted readings) gives no look-ahead row and no parts demand for a meter-only PM
///     (a meter-only PM has no calendar trigger, so no calendar rows either).
/// L4. The slow-rise series has usage_rate_readings readings (rule data read through RuleLookup), one a day, an even rise a day, so the
///     rolling rate is the same whatever the window and no reading is an outlier.
/// </summary>
public sealed class PmLookaheadMeterSiblingTests(TestDatabase fx)
{
    private static DateOnly T => TodayIn(Chicago);

    private static string Code(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

    private static JsonObject? ItemOf(JsonObject forecast, string code) => R1b.Items(forecast).SingleOrDefault(i => (string?)i["itemCode"] == code);

    private static JsonObject[] RowsOf(JsonObject[] lookahead, Guid pm) => [.. lookahead.Where(x => (string?)x["pmScheduleId"] == pm.ToString())];

    /// <summary>Activates a meter-only PM (one meter trigger, one part line with <paramref name="code"/>) on the asset and runs a first sweep; returns the PM id.</summary>
    private async Task<Guid> MeterOnlyPmAsync(R2Pm.Ctx c, Guid asset, Guid meter, decimal interval, string code, decimal quantity)
    {
        var body = R4Pm.BodyWith(c, asset, [R4Pm.MeterTrigger(meter, interval)]);
        body["partLines"] = new List<Dictionary<string, object?>> { R4Pm.PartLine("Oil filter OF-7", quantity, "each", code) };
        var pm = R1b.Id(await ActivateAsync(fx, c, body));
        await R4Pm.SweepAsync(c.Org);
        return pm;
    }

    // ============================================================================ forecast row inside the horizon; not enough data

    [Fact] // K78 / PMS-17 / L1-L3: readings 1,000 (10 days ago), 1,100 (5 days ago), 1,200 (now), interval 500 (forecast about 25 days out): look-ahead 90 lists ONE row of the meter-only PM with forecast true, triggerKind meter, due = the meter forecast date, not generated; the parts forecast 90 counts its part (1 cycle, quantity 3, first due = that date); nothing is generated
    public async Task K78_GivenMeterOnlyPmWithForecastInsideHorizon_WhenLookaheadAndPartsForecastRead_ThenForecastRowAndPartCounted()
    {
        var c = await CtxAsync(fx, "r4-la-meter-in");
        var asset = await NewAssetAsync(c);
        var (meter, _) = await R4Pm.MeterAsync(fx, c, asset);
        await R4Pm.ReadAsync(c.Admin, meter, 1_000m, DateTimeOffset.UtcNow.AddDays(-10));
        await R4Pm.ReadAsync(c.Admin, meter, 1_100m, DateTimeOffset.UtcNow.AddDays(-5));
        await R4Pm.ReadAsync(c.Admin, meter, 1_200m, DateTimeOffset.UtcNow.AddMinutes(-60));
        var code = Code("OF");
        var pm = await MeterOnlyPmAsync(c, asset, meter, 500m, code, 3m);
        var meterForecast = Assert.Single(await R4Pm.MeterForecastOkAsync(c.Admin, pm));
        Assert.True((bool)meterForecast["enoughData"]!, $"precondition: enough data {meterForecast.ToJsonString()}");
        var date = R1b.ParseDay(meterForecast["forecastDate"]);
        Assert.InRange(date, T, T.AddDays(90));

        var row = Assert.Single(RowsOf(await LookaheadOkAsync(c.Admin, 90), pm));
        Assert.True((bool)row["forecast"]!);
        Assert.Equal(PmTriggerKinds.Meter, (string?)row["triggerKind"]);
        Assert.Equal(date, R1b.ParseDay(row["due"]));
        Assert.False((bool)row["alreadyGenerated"]!);
        Assert.Null(row["latestAllowed"]);
        Assert.Equal(asset.ToString(), (string?)row["assetId"]);

        var parts = await R4Pm.PartsForecastOkAsync(c.Admin, 90);
        var item = ItemOf(parts, code);
        Assert.True(item is not null, $"the meter-only PM's part is in the parts forecast: {parts.ToJsonString()}");
        Assert.Equal(1, (int)item!["cycles"]!);
        Assert.Equal(3m, R4Pm.Dec(item["quantity"]));
        Assert.Equal(date, R1b.ParseDay(item["firstDue"]));
        Assert.Empty(await OrdersAsync(fx, c.Org, pm));
        Assert.Equal(0L, await R4Pm.PmOrderPartLineCountAsync(fx, c.Org, pm));
    }

    [Fact] // K78 / L3: a meter-only PM whose meter has a single reading (enoughData false, no forecast date) has no look-ahead row at 90 days and its part is absent from the parts forecast at 90 days
    public async Task K78_GivenMeterOnlyPmWithNotEnoughData_WhenLookaheadAndPartsForecastRead_ThenAbsentFromBoth()
    {
        var c = await CtxAsync(fx, "r4-la-meter-thin");
        var asset = await NewAssetAsync(c);
        var (meter, _) = await R4Pm.MeterAsync(fx, c, asset);
        await R4Pm.ReadAsync(c.Admin, meter, 800m, DateTimeOffset.UtcNow.AddMinutes(-120));
        var code = Code("TH");
        var pm = await MeterOnlyPmAsync(c, asset, meter, 200m, code, 1m);
        var meterForecast = Assert.Single(await R4Pm.MeterForecastOkAsync(c.Admin, pm));
        Assert.False((bool)meterForecast["enoughData"]!, $"precondition: not enough data {meterForecast.ToJsonString()}");
        Assert.Null(meterForecast["forecastDate"]);

        Assert.Empty(RowsOf(await LookaheadOkAsync(c.Admin, 90), pm));
        Assert.Null(ItemOf(await R4Pm.PartsForecastOkAsync(c.Admin, 90), code));
    }

    // ============================================================================ horizon boundary

    [Fact] // K78 / L4: usage_rate_readings readings (rule data), one a day rising 2 a day, interval 120: the forecast date is about 60 days out (between 31 and 90): absent from look-ahead 30 and parts forecast 30, present (forecast, meter) in look-ahead 90 and parts forecast 90
    public async Task K78_GivenMeterForecastBeyond30Days_WhenLookahead30And90Read_ThenOnlyInThe90DayHorizon()
    {
        var c = await CtxAsync(fx, "r4-la-meter-slow");
        var asset = await NewAssetAsync(c);
        var (meter, _) = await R4Pm.MeterAsync(fx, c, asset);
        var window = await R4Pm.RuleIntAsync(fx, c.Org, PmRuleKeys.UsageRateReadings);
        Assert.True(window >= 2, $"usage_rate_readings {window} (rule data)");
        const decimal risePerDay = 2m;
        var now = DateTimeOffset.UtcNow.AddMinutes(-60);
        for (var k = window - 1; k >= 0; k--)
        {
            await R4Pm.ReadAsync(c.Admin, meter, 1_000m + (risePerDay * (window - 1 - k)), now.AddDays(-k));
        }

        var code = Code("SL");
        var pm = await MeterOnlyPmAsync(c, asset, meter, 60m * risePerDay, code, 2m);
        var meterForecast = Assert.Single(await R4Pm.MeterForecastOkAsync(c.Admin, pm));
        Assert.True((bool)meterForecast["enoughData"]!, $"precondition: enough data {meterForecast.ToJsonString()}");
        var date = R1b.ParseDay(meterForecast["forecastDate"]);
        Assert.InRange(date, T.AddDays(31), T.AddDays(90));

        Assert.Empty(RowsOf(await LookaheadOkAsync(c.Admin, 30), pm));
        Assert.Null(ItemOf(await R4Pm.PartsForecastOkAsync(c.Admin, 30), code));

        var row = Assert.Single(RowsOf(await LookaheadOkAsync(c.Admin, 90), pm));
        Assert.True((bool)row["forecast"]!);
        Assert.Equal(PmTriggerKinds.Meter, (string?)row["triggerKind"]);
        Assert.Equal(date, R1b.ParseDay(row["due"]));
        var item = ItemOf(await R4Pm.PartsForecastOkAsync(c.Admin, 90), code);
        Assert.NotNull(item);
        Assert.Equal(2m, R4Pm.Dec(item!["quantity"]));
    }

    // ============================================================================ list state=all

    [Fact] // R4 list: an active and a retired PM under one prefix: GET /scheduling/pm?state=all lists both; no state lists both (unchanged: every state); state=retired and state=active keep one each
    public async Task List_GivenActiveAndRetiredPms_WhenStateAllOrNoState_ThenEveryState()
    {
        var c = await CtxAsync(fx, "r4-list-state-all");
        var prefix = "QAL" + Guid.NewGuid().ToString("N")[..8];
        string N(string s) => prefix + " " + s;
        await R2Pm.ActiveAsync(c, R2Pm.Input(c, name: N("active"), targets: [R2Pm.AssetTarget(await NewAssetAsync(c), c.Site)]));
        var retired = R1b.Id(await R2Pm.ActiveAsync(c, R2Pm.Input(c, name: N("retired"), targets: [R2Pm.AssetTarget(await NewAssetAsync(c), c.Site)])));
        await R1b.OkAsync(await R2Pm.RetireAsync(c.Admin, retired), "retire");
        var q = "q=" + Uri.EscapeDataString(prefix);

        async Task<string[]> NamesAsync(string query) =>
            [.. R1b.Items(await R1b.OkAsync(await c.Admin.GetAsync($"{R4Pm.Pm}?{query}"), "list " + query)).Select(x => (string)x["name"]!).Order(StringComparer.Ordinal)];

        Assert.Equal(new[] { N("active"), N("retired") }, await NamesAsync(q + "&state=" + PmStates.AnyState));
        Assert.Equal(new[] { N("active"), N("retired") }, await NamesAsync(q));
        Assert.Equal(new[] { N("retired") }, await NamesAsync(q + "&state=retired"));
        Assert.Equal(new[] { N("active") }, await NamesAsync(q + "&state=" + PmStates.Active));
    }
}
