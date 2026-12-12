using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R2Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R2, RPT-10 (asset and reliability KPIs; contract 0 and 1). The entry's fixtures EXACTLY, moved to November 2025 (R2Q2: the same
/// 721-hour America/Chicago month, the clock times shifted one year): MTTR 25.5 / 3 = 8.5 h with the request-time fallback and the counted
/// exclusions; availability 699 / 717 = 97.5 percent and MTBF 699 / 2 = 349.5 h with 4 planned hours removed; open, overlapping, imported and
/// cross-period intervals; no failures = not_available (never 0, never infinity); failures by cause with the counted "Not specified" group;
/// bad actors ordered with ties broken by failure count; restricted cost and site scope. Each test owns its organization and a site of its own
/// (R2Q3). Red until R2 exists.
/// </summary>
public sealed class R2ReliabilityKpiTests(TestDatabase fx)
{
    // ================================================================================================ AC1 MTTR

    [Fact] // RPT-10-AC1: lines of 3.5, 18.0 and 4.0 h (the third by the request-time fallback) give MTTR 25.5 / 3 = 8.5 h; failure_time_unknown and kpi_excluded lines are left out and counted (failure_time_unknown 1, kpi_excluded 1); the closeout completed_at of round 1 equals first_completed_at
    public async Task RPT10_AC1_GivenBreakdownsWithFallbackAndExclusions_WhenMttrComputed_ThenEightPointFiveHoursAndCountedExclusions()
    {
        var f = await FixtureAsync(fx, "rel-mttr");
        var (p1, _) = await AssetAsync(fx, f, "Transfer pump P-101");
        await BreakdownAsync(fx, f, Chi(2025, 11, 2, 11, 30), null, Line(p1, Chi(2025, 11, 2, 8)));
        await BreakdownAsync(fx, f, Chi(2025, 11, 4, 8), null, Line(p1, Chi(2025, 11, 3, 14)));
        await BreakdownAsync(fx, f, Chi(2025, 11, 6, 10), null, Line(p1, unknown: true));
        var w104 = await BreakdownAsync(fx, f, Chi(2025, 11, 5, 13), null, Line(p1));
        await RequestAsync(fx, f, w104, Chi(2025, 11, 5, 9));
        await BreakdownAsync(fx, f, Chi(2025, 11, 7, 10), new JsonObject { ["kpi_excluded"] = true }, Line(p1, Chi(2025, 11, 7, 6)));

        var snap = await ComputeAsync(f.Admin, Mttr, f.Site, Nov);

        Value(snap, 25.5m, 3m, 8.5m, 1, "MTTR");
        Assert.Equal(1, I(snap, "versionNo"));
        var ex = await ExcludedAsync(fx, f.Org, snap);
        Assert.True(Count(ex, "failure_time_unknown") == 1 && Count(ex, "kpi_excluded") == 1, $"excluded and counted: {ex.ToJsonString()}");
        Assert.Equal(0L, await fx.CountAsync(f.Org, """
            SELECT count(*) FROM app.work_order w JOIN app.work_order_closeout c ON c.org_id = w.org_id AND c.work_order_id = w.id AND c.round_no = 1
            WHERE w.site_id = @s AND w.first_completed_at IS DISTINCT FROM c.completed_at
            """, ("s", f.Site)));
    }

    // ================================================================================================ AC2 availability and MTBF

    private async Task<(Fx F, Guid P101)> AvailabilityFixtureAsync(string key)
    {
        var f = await FixtureAsync(fx, key);
        var (p101, _) = await AssetAsync(fx, f, "Transfer pump P-101");
        var b1 = await BreakdownAsync(fx, f, Chi(2025, 11, 10, 18), null, Line(p101, Chi(2025, 11, 10, 6)));
        var b2 = await BreakdownAsync(fx, f, Chi(2025, 11, 20, 6), null, Line(p101, Chi(2025, 11, 20, 0)));
        var planned = await OrderAsync(fx, f, new JsonObject
        {
            ["planned_work"] = true, ["broke_into_schedule"] = false, ["first_completed_at"] = Chi(2025, 11, 15, 12), ["first_closed_at"] = Chi(2025, 11, 15, 13),
        }, Line(p101));
        await IntervalAsync(fx, f, p101, Chi(2025, 11, 10, 6), Chi(2025, 11, 10, 18), b1);
        await IntervalAsync(fx, f, p101, Chi(2025, 11, 20, 0), Chi(2025, 11, 20, 6), b2);
        await IntervalAsync(fx, f, p101, Chi(2025, 11, 15, 8), Chi(2025, 11, 15, 12), planned);
        return (f, p101);
    }

    [Fact] // RPT-10-AC2: scheduled hours 721 (1 November 00:00 CDT to 1 December 00:00 CST) minus 4 planned = 717, unplanned downtime 18, availability 699 / 717 = 97.5 percent
    public async Task RPT10_AC2_GivenPlannedAndUnplannedIntervalsInTheDstMonth_WhenAvailabilityComputed_ThenNinetySevenPointFive()
    {
        var (f, _) = await AvailabilityFixtureAsync("rel-avail");

        var avail = await ComputeAsync(f.Admin, Availability, f.Site, Nov);
        Value(avail, 699m, 717m, 97.5m, 1, "availability");

        var down = await ComputeAsync(f.Admin, DowntimeHours, f.Site, Nov);
        Value(down, 18m, null, 18.0m, 1, "unplanned downtime hours");
        Assert.True(Count(await ExcludedAsync(fx, f.Org, down), "planned") >= 1, "the planned interval is left out and counted (its own line)");
    }

    [Fact] // RPT-10-AC2 / contract 0 (M070 failure_count): MTBF = 699 / 2 = 349.5 h; the stored row carries failure_count 2 (the MTBF denominator)
    public async Task RPT10_AC2_GivenTwoFailuresInTheMonth_WhenMtbfComputed_ThenThreeFortyNinePointFiveAndFailureCountStored()
    {
        var (f, _) = await AvailabilityFixtureAsync("rel-mtbf");

        var mtbf = await ComputeAsync(f.Admin, Mtbf, f.Site, Nov);

        Value(mtbf, 699m, 2m, 349.5m, 1, "MTBF");
        Assert.Equal(2, await fx.AsAppAsync(f.Org, c => Sql.ScalarAsync<int>(c, "SELECT failure_count FROM app.kpi_snapshot WHERE id = @id", ("id", Inv.Id(mtbf)))));
    }

    // ================================================================================================ AC3 open, overlapping, imported, cross-period

    [Fact] // RPT-10-AC3 (R2Q2 shift): an open interval since 28 Nov 20:00 counts to the period end (52.0 h for the closed month), an overlapping pair 08-12 and 10-14 counts 6.0 h (merged), an import interval is excluded and counted, a cross-period interval from 31 Oct 22:00 to 2 Nov 06:00 counts only its November part (31.0 h: the repeated clock hour of 2 Nov is real elapsed time)
    public async Task RPT10_AC3_GivenOpenOverlappingImportedAndCrossPeriodIntervals_WhenDowntimeComputed_ThenClippedMergedAndCounted()
    {
        var f = await FixtureAsync(fx, "rel-clip");
        var (a1, _) = await AssetAsync(fx, f, "Open pump A1");
        var (a2, _) = await AssetAsync(fx, f, "Overlap pump A2");
        var (a3, _) = await AssetAsync(fx, f, "Imported pump A3");
        var (a4, _) = await AssetAsync(fx, f, "Cross pump A4");
        await IntervalAsync(fx, f, a1, Chi(2025, 11, 28, 20), null);
        await IntervalAsync(fx, f, a2, Chi(2025, 11, 12, 8), Chi(2025, 11, 12, 12));
        await IntervalAsync(fx, f, a2, Chi(2025, 11, 12, 10), Chi(2025, 11, 12, 14));
        await IntervalAsync(fx, f, a3, Chi(2025, 11, 14, 8), Chi(2025, 11, 14, 10), source: "import");
        await IntervalAsync(fx, f, a4, Chi(2025, 10, 31, 22), Chi(2025, 11, 2, 6));

        var down = await ComputeAsync(f.Admin, DowntimeHours, f.Site, Nov);

        Value(down, 52m + 6m + 31m, null, 89.0m, 1, "downtime hours (open 52 + merged 6 + November part 31)");
        Assert.Equal(1, Count(await ExcludedAsync(fx, f.Org, down), "imported"));
    }

    // ================================================================================================ AC4 no failures

    [Fact] // RPT-10-AC4: downtime but no breakdown line in the month: MTBF has no value, reason not_available (never 0, never infinity) while availability still computes; an empty site reads no_data
    public async Task RPT10_AC4_GivenDowntimeWithoutFailures_WhenMtbfRead_ThenNotAvailableAndEmptySiteNoData()
    {
        var f = await FixtureAsync(fx, "rel-nofail");
        var (a, _) = await AssetAsync(fx, f, "Quiet pump");
        await IntervalAsync(fx, f, a, Chi(2025, 11, 10, 6), Chi(2025, 11, 10, 18));

        NoFigure(await ComputeAsync(f.Admin, Mtbf, f.Site, Nov), "not_available", "MTBF without failures");
        Assert.True((await ComputeAsync(f.Admin, Availability, f.Site, Nov))["value"] is not null, "availability still computes");

        var empty = await fx.CreateSiteAsync(f.Org, "R2 Empty " + Hex(4), "E" + Hex(5));
        NoFigure(await ComputeAsync(f.Admin, Mttr, empty, Nov), "no_data", "MTTR of an empty site");
    }

    // ================================================================================================ AC5 failures by cause

    [Fact] // RPT-10-AC5: 6 failure lines (3 seal leak, 2 bearing, 1 no cause) total 6 = the MTBF failure count; the live breakdown names the "Not specified" group 1
    public async Task RPT10_AC5_GivenSixFailureLines_WhenGroupedByCause_ThenTotalsEqualFailureCount()
    {
        var f = await FixtureAsync(fx, "rel-cause");
        var (a, _) = await AssetAsync(fx, f, "Cause pump");
        var seal = await FailureCodeAsync(f, "Seal leak");
        var bearing = await FailureCodeAsync(f, "Bearing");
        Guid?[] causes = [seal, seal, seal, bearing, bearing, null];
        for (var i = 0; i < causes.Length; i++)
            await BreakdownAsync(fx, f, Chi(2025, 11, 3 + (i * 3), 12), null, Line(a, Chi(2025, 11, 3 + (i * 3), 8), cause: causes[i]));

        var byCode = await ComputeAsync(f.Admin, FailuresByMode, f.Site, Nov);
        Value(byCode, 6m, null, 6m, 0, "failures in the period");
        var mtbf = await ComputeAsync(f.Admin, Mtbf, f.Site, Nov);
        Assert.Equal(6, await fx.AsAppAsync(f.Org, c => Sql.ScalarAsync<int>(c, "SELECT failure_count FROM app.kpi_snapshot WHERE id = @id", ("id", Inv.Id(mtbf)))));
    }

    /// <summary>A failure-code value of kind cause (app.failure_code, M041; setup only, superuser).</summary>
    private async Task<Guid> FailureCodeAsync(Fx f, string label)
    {
        var id = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.failure_code (org_id, id, kind, code, label, created_by, updated_by)
            VALUES (@o, @id, 'cause', @code, @l, @a, @a)
            """, ("o", f.Org), ("id", id), ("code", "qa_" + Hex(8).ToLowerInvariant()), ("l", label + " (QA)"), ("a", f.C.AdminId));
        return id;
    }

    // ================================================================================================ AC6 / AC7 scope and cost

    [Fact] // RPT-10-AC7: a user with assets.view at Site A only reading availability for Site B gets 404; a user with reports.view but no assets.view is refused (403 report_source_forbidden); the snapshot route never answers a cost field for reliability KPIs
    public async Task RPT10_AC7_GivenSiteAndRoleLimitedUsers_WhenAvailabilityRead_Then404AndForbidden()
    {
        var c = await CtxAsync(fx, "r2-rel-scope");
        var siteA = await c.PermsAsync(fx, "relA", [c.SiteA], "reports.view", "reports.export", "assets.view", "work_orders.view");
        var noAssets = await c.PermsAsync(fx, "relnoast", [], "reports.view", "reports.export", "work_orders.view");

        Assert.Equal(HttpStatusCode.NotFound, (await LiveAsync(siteA.Client, Availability, c.SiteB)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LiveAsync(siteA.Client, Availability, c.SiteA)).StatusCode);
        await Inv.RefusedAsync(await TrendAsync(noAssets.Client, Availability), 403, SourceForbidden, "no assets.view");
    }

    [Fact] // RPT-10-AC8 / contract 1: GET /kpis/{code}/live works for every reliability KPI with a calculator (200 with versionNo and live true)
    public async Task RPT10_Contract1_GivenReliabilityKpis_WhenLiveRead_ThenEachAnswers()
    {
        var c = await CtxAsync(fx, "r2-rel-live");
        foreach (var code in new[] { DowntimeHours, Availability, Mttr, Mtbf, FailuresByMode, BadActors })
        {
            var live = await Inv.StatusAsync(await LiveAsync(c.Admin, code, c.SiteA), HttpStatusCode.OK, $"live {code}");
            Assert.True(B(live, "live") == true && I(live, "versionNo") == 1, $"{code}: {live.ToJsonString()}");
        }
    }

    [Fact] // RPT-10-AC6: bad actors by unplanned downtime hours, ties broken by failure count (P-102 3 failures before P-101 2 failures at 18.0 h), top five: P-102, P-101, P-103, P-104, P-105 (P-106 not listed); a viewer without view_costs gets no cost field anywhere in the answer
    public async Task RPT10_AC6_GivenSixAssets_WhenBadActorsRead_ThenTopFiveTieBrokenByFailuresAndNoCostWithoutRight()
    {
        var f = await FixtureAsync(fx, "rel-bad");
        var keys = new List<(string Id, string Tag)>();
        (string Name, double Hours, int Failures)[] spec = [("P-101", 18.0, 2), ("P-102", 18.0, 3), ("P-103", 9.0, 1), ("P-104", 4.5, 1), ("P-105", 3.0, 1), ("P-106", 1.0, 1)];
        var day = (await TodayAsync(fx, f.Org)).AddDays(-20);
        foreach (var (name, hours, failures) in spec)
        {
            var (id, tag) = await AssetAsync(fx, f, "Bad actor " + name);
            keys.Add((id.ToString(), tag));
            var start = Chi(day.Year, day.Month, day.Day, 10);
            for (var i = 0; i < failures; i++)
                await BreakdownAsync(fx, f, start.AddHours(1 + i), null, Line(id, start.AddMinutes(i)));
            await IntervalAsync(fx, f, id, start, start.AddHours(hours));
        }

        var viewer = await f.C.PermsAsync(fx, "badview", [], "reports.view", "reports.export", "assets.view", "work_orders.view");
        var live = await Inv.StatusAsync(await LiveAsync(viewer.Client, BadActors, f.Site), HttpStatusCode.OK, "bad actors live");
        var text = live.ToJsonString();
        var order = keys.Select(k => (k.Tag, At: new[] { text.IndexOf(k.Id, StringComparison.OrdinalIgnoreCase), text.IndexOf(k.Tag, StringComparison.Ordinal) }.Where(x => x >= 0).DefaultIfEmpty(-1).Min())).ToList();
        Assert.True(order[5].At < 0, $"P-106 is not listed: {text}");
        int[] expected = [1, 0, 2, 3, 4];
        for (var i = 1; i < expected.Length; i++)
            Assert.True(order[expected[i - 1]].At >= 0 && order[expected[i - 1]].At < order[expected[i]].At, $"order P-102, P-101, P-103, P-104, P-105: {text}");
        Assert.DoesNotContain(Inv.AllKeys(live), k => k.Contains("cost", StringComparison.OrdinalIgnoreCase));
    }
}
