using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R2, FLT-26 (red first): occurred-at and recorded-at, the late flag with a required reason, the future tolerance and "ran before the
/// report" (contract 1, 6; D2; F1215). The layout occurrence block (late_margin_minutes 60, future_tolerance_minutes 2) is the default; the site
/// setting fleet.dvir.late_margin_minutes overrides it; workorders.late_margin_minutes is never read. recordedAt is the application clock.
/// </summary>
public sealed class FleetR2Flt26Tests(TestDatabase fx)
{
    private const string NoSignal = "No signal at the north yard; written in the office";

    [Fact] // FLT-26-AC1: at 18:40 (00:40 UTC the next day) a defect report occurred 14:10 without a reason is 422 fleet_dvir_late_reason_required and writes nothing; with the reason it is saved late_entry true, occurred 14:10, recorded 18:40, records.dvir.late_entered
    public async Task FLT26_AC1_GivenReportForFourHoursAgo_WhenNoReasonThenReason_Then422ThenLate()
    {
        var d = await DvirWorldAsync(fx, "26a1");
        await MoveAsync(fx, d.W, At(3, 8, 18, 40));
        await R9Calc.RefusedAsync(await PostAsync(d.Jamal.Client, DvirBody(d.T114, At(3, 8, 14, 10), [TireBulge], d.Jamal.Pin)), 422, LateReasonRequired, null, "late without a reason");
        Assert.Equal(0L, await DvirCountAsync(fx, d.Org));

        var answer = await PostedAsync(d.Jamal.Client, DvirBody(d.T114, At(3, 8, 14, 10), [TireBulge], d.Jamal.Pin, lateReason: NoSignal), "late with a reason");
        var id = IdOf(answer);
        var row = (await RecordRowAsync(fx, d.Org, id)).Split('|');
        Assert.Equal(("true", NoSignal), (row[1], row[2]));
        Assert.Equal(At(3, 8, 14, 10), await OccurredAtAsync(fx, d.Org, id));
        Assert.Equal(Iso(At(3, 8, 18, 40)), Iso(R5.At(answer["recordedAt"])));
        Assert.Equal(true, (bool?)answer["lateEntry"]);
        Assert.Equal(1L, await AuditAboutAsync(fx, d.Org, LateEntered, id));
        Assert.Contains(NoSignal, await PayloadAsync(fx, d.Org, LateEntered, id), StringComparison.Ordinal);
    }

    [Fact] // FLT-26-AC2 boundary: with margin 60, occurred 17:40 saved 18:40 is not late (exactly 60 is not more) and needs no reason; occurred 17:39 is late and needs one
    public async Task FLT26_AC2_GivenMargin60_WhenExactlySixtyAndSixtyOne_ThenNotLateThenLate()
    {
        var d = await DvirWorldAsync(fx, "26a2");
        await MoveAsync(fx, d.W, At(3, 8, 18, 40));
        var onTime = await PostedAsync(d.Jamal.Client, DvirBody(d.T114, At(3, 8, 17, 40), null, d.Jamal.Pin), "exactly 60 minutes");
        Assert.Equal("false", (await RecordRowAsync(fx, d.Org, IdOf(onTime))).Split('|')[1]);
        await R9Calc.RefusedAsync(await PostAsync(d.Jamal.Client, DvirBody(d.T114, At(3, 8, 17, 39), null, d.Jamal.Pin)), 422, LateReasonRequired, null, "61 minutes without a reason");
        var late = await PostedAsync(d.Jamal.Client, DvirBody(d.T114, At(3, 8, 17, 39), null, d.Jamal.Pin, lateReason: "Wrote it after the yard check"), "61 minutes with a reason");
        Assert.Equal("true", (await RecordRowAsync(fx, d.Org, IdOf(late))).Split('|')[1]);
    }

    [Fact] // FLT-26-AC3 (negative): server time 18:40: occurred 18:50 is 422 fleet_dvir_future_time; occurred 18:42 (inside the 2-minute tolerance) is accepted; a body recordedAt is refused 422 or ignored, and the stored recorded time is the server time
    public async Task FLT26_AC3_GivenFutureTimeAndBodyRecordedAt_WhenPosted_ThenRefusedOrServerTime()
    {
        var d = await DvirWorldAsync(fx, "26a3");
        await MoveAsync(fx, d.W, At(3, 8, 18, 40));
        await R9Calc.RefusedAsync(await PostAsync(d.Jamal.Client, DvirBody(d.T114, At(3, 8, 18, 50), null, d.Jamal.Pin)), 422, FutureTime, null, "ten minutes in the future");
        await R9Calc.RefusedAsync(await PostAsync(d.Jamal.Client, DvirBody(d.T114, At(3, 8, 18, 43), null, d.Jamal.Pin)), 422, FutureTime, null, "three minutes in the future");
        Assert.Equal(0L, await DvirCountAsync(fx, d.Org));
        await PostedAsync(d.Jamal.Client, DvirBody(d.T114, At(3, 8, 18, 42), null, d.Jamal.Pin), "two minutes ahead (tolerance)");

        var res = await PostAsync(d.Jamal.Client, DvirBody(d.T114, At(3, 8, 18, 30), null, d.Jamal.Pin, change: b => b["recordedAt"] = Iso(At(3, 8, 18, 30))));
        if ((int)res.StatusCode == 422) return;
        var answer = await R12Rec.CreatedAsync(res, "a body recordedAt is ignored");
        Assert.Equal(Iso(At(3, 8, 18, 40)), Iso(R5.At(answer["recordedAt"])));
    }

    [Fact] // FLT-26-AC4: a meter reading by Jamal at 16:05 on 8 March; on 9 March 07:30 a defect report occurred 8 March 14:10 with a late reason: accepted (earlier day), used_before_report true, the hold still placed, the shop lead and the fleet manager notified (fleet_dvir_late_after_use), records.dvir.late_after_use_flagged names the meter reading
    public async Task FLT26_AC4_GivenMeterReadingAfterOccurredAt_WhenReportedNextDay_ThenRanBeforeReportFlaggedAndNotified()
    {
        var d = await DvirWorldAsync(fx, "26a4");
        var sofia = await ShopLeadAsync(fx, d.W, "SofiaLead");
        var harriet = await FleetManagerAsync(fx, d.W, "Harriet");
        var odometer = await OdometerAsync(fx, d.Org, d.T114);
        await MoveAsync(fx, d.W, At(3, 8, 16, 6));
        await R9Calc.OkAsync(await ReadingAsync(d.Jamal.Client, odometer, 182455m, At(3, 8, 16, 5)), "Jamal reads the odometer at 16:05");

        await MoveAsync(fx, d.W, At(3, 9, 7, 30));
        var answer = await PostedAsync(d.Jamal.Client, DvirBody(d.T114, At(3, 8, 14, 10), [TireBulge], d.Jamal.Pin, lateReason: "Forgot to file it before leaving the yard"),
            "the report for yesterday");
        var id = IdOf(answer);
        Assert.Equal(true, (bool?)answer["usedBeforeReport"]);
        Assert.Contains("true", (await StoredFieldsAsync(fx, d.Org, id))["used_before_report"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(1L, await ActiveHoldsAsync(fx, d.Org, d.T114));
        Assert.Equal(1L, await NoticesAsync(fx, d.Org, LateAfterUseNotice, sofia.Id));
        Assert.Equal(1L, await NoticesAsync(fx, d.Org, LateAfterUseNotice, harriet.Id));
        Assert.Equal(0L, await NoticesAsync(fx, d.Org, LateAfterUseNotice, d.Jamal.Id));
        var flagged = await PayloadAsync(fx, d.Org, LateAfterUse, id);
        Assert.Contains("meter_reading", flagged, StringComparison.Ordinal);
    }

    [Fact] // FLT-26-AC5: workorders.late_margin_minutes 15 and the Fleet margin 60: a work order entered 30 minutes late is late (needs its reason), a DVIR 30 minutes late is not; changing the Fleet margin to 20 through the approved setting makes the DVIR late and changes no work-order behaviour
    public async Task FLT26_AC5_GivenTwoMargins_WhenThirtyMinutesLate_ThenOrderLateDvirNotUntilFleetSettingChanges()
    {
        var d = await DvirWorldAsync(fx, "26a5");
        var location = Guid.Parse(await fx.AsAppAsync(d.Org, c => Sql.ScalarAsync<string>(c, "SELECT location_id::text FROM app.asset WHERE id = @a", ("a", d.T114))));
        var type = await fx.ListValueAsync(d.Org, "Work order type", "corrective");
        var priority = await fx.ListValueAsync(d.Org, "Work order priority", "routine");
        await MoveAsync(fx, d.W, At(3, 8, 18, 40));
        Task<HttpResponseMessage> OrderAsync(DateTimeOffset occurred) => R9Calc.OpPostAsync(d.Dana, Wo, new Dictionary<string, object?>
        {
            ["id"] = null, ["title"] = "Replace mirror bracket", ["description"] = "QA order (Run 13 R2)", ["typeId"] = type, ["priorityId"] = priority,
            ["locationId"] = location, ["assetIds"] = new[] { d.T114 }, ["dueDate"] = null, ["estimatedHours"] = null, ["estimatedCost"] = null, ["contactUserId"] = null,
            ["plannedWork"] = null, ["occurredAt"] = Iso(occurred), ["lateReason"] = null,
        });
        var woLate = await OrderAsync(At(3, 8, 18, 10));
        Assert.Equal(422, (int)woLate.StatusCode);
        // Developer fix after green run 3: the existing work order refusal names the rule by its code (late_reason_required), not a field key
        var woText = await woLate.Content.ReadAsStringAsync();
        Assert.True(woText.Contains("lateReason", StringComparison.OrdinalIgnoreCase) || woText.Contains("late_reason", StringComparison.OrdinalIgnoreCase)
            || woText.Contains("late-reason", StringComparison.OrdinalIgnoreCase), woText);
        var dvir = await PostedAsync(d.Jamal.Client, DvirBody(d.T114, At(3, 8, 18, 10), null, d.Jamal.Pin), "DVIR 30 minutes late");
        Assert.Equal("false", (await RecordRowAsync(fx, d.Org, IdOf(dvir))).Split('|')[1]);

        await SettingAsync(d.W, LateMargin, 20, d.North);
        await R9Calc.RefusedAsync(await PostAsync(d.Jamal.Client, DvirBody(d.T114, At(3, 8, 18, 10), null, d.Jamal.Pin)), 422, LateReasonRequired, null, "30 minutes with the Fleet margin 20");
        await R9Calc.OkAsync(await OrderAsync(At(3, 8, 18, 26)), "a work order 14 minutes back is still on time (margin 15 unchanged)");
        var stillLate = await OrderAsync(At(3, 8, 18, 10));
        Assert.Equal(422, (int)stillLate.StatusCode);
    }

    [Fact] // FLT-26-AC6: Alpha's late report: Bravo's user and an Alpha user whose sites exclude Depot North list late_entry = true and see no row (the unknown-site 404 for Depot North); the direct read is the unknown-id 404
    public async Task FLT26_AC6_GivenLateReport_WhenBravoOrOutOfSiteFilters_ThenNoRowAnd404()
    {
        var d = await DvirWorldAsync(fx, "26a6");
        await MoveAsync(fx, d.W, At(3, 8, 18, 40));
        var id = IdOf(await PostedAsync(d.Jamal.Client, DvirBody(d.T114, At(3, 8, 14, 10), [TireBulge], d.Jamal.Pin, lateReason: NoSignal), "late report"));
        var bravo = await BravoFleetAsync(fx, d.W, "26a6");
        var bravoShop = await R4P.PersonAsync(fx, bravo, "BravoShop", [], "pack_records.view", "assets.view");
        var southShop = await R4P.PersonAsync(fx, d.W.X, "SouthShop", [d.South], "pack_records.view", "assets.view");
        foreach (var c in new[] { bravoShop.Client, southShop.Client })
        {
            var res = await c.GetAsync(ShopListPath(d.North, late: true));
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == HttpStatusCode.NotFound || (res.IsSuccessStatusCode && !text.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase)),
                $"the late list for Depot North shows nothing: {(int)res.StatusCode} {text}");
            Assert.DoesNotContain(id.ToString(), text, StringComparison.OrdinalIgnoreCase);
            await SameNotFoundAsync(() => c.GetAsync($"{R2Pack.PackRecords}/{Guid.CreateVersion7()}"), () => c.GetAsync($"{R2Pack.PackRecords}/{id}"), "direct read");
        }
    }

    [Fact] // FLT-26-AC6 NC1/NC2: the Alpha shop lead at Depot North sees the late report; filtering lateEntry = true answers exactly that row (an on-time report also exists)
    public async Task NC1_FLT26_AC6_GivenShopLead_WhenFilteringLate_ThenOneRow()
    {
        var d = await DvirWorldAsync(fx, "26a6n");
        var sofia = await ShopLeadAsync(fx, d.W, "SofiaLead");
        await MoveAsync(fx, d.W, At(3, 8, 18, 40));
        var late = IdOf(await PostedAsync(d.Jamal.Client, DvirBody(d.T114, At(3, 8, 14, 10), [TireBulge], d.Jamal.Pin, lateReason: NoSignal), "late report"));
        // Developer fix after green run 3: T-114 is held by the late report's defect, so the on-time no-defect report is of another Depot North vehicle (FLT-30 AC1)
        await NoDefectReportAsync(d.Jamal, await TruckAsync(fx, d.W, "T-120", company: "AF-120"));
        var all = await R9Calc.ListAsync(sofia.Client, ShopListPath(d.North)); // NC1
        Assert.Contains(all, i => R9Calc.G(i, "id") == late);
        var onlyLate = await R9Calc.ListAsync(sofia.Client, ShopListPath(d.North, late: true)); // NC2
        Assert.Equal([late], onlyLate.Select(i => R9Calc.G(i, "id") ?? Guid.Empty).ToArray());
    }
}
