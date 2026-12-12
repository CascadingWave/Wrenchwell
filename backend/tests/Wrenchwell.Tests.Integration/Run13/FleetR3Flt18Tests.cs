using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R3, FLT-18 (red first): the schedule completeness check list, report definition fleet.pm_coverage ("Schedule completeness") over the
/// new source pack_pm_coverage (a live read of app.asset, app.pm_instance and the PM targets; nothing stored). Rows: assetNumber, class, site,
/// status, finding (no_operation | no_due_date), pms [{name, kind}], earliestDue (QA seam, P2 and spec 5). QA reading (raised at Gate 4): the
/// shipped periodic PM targets the whole vehicle class, so after the sweep every vehicle has an operation; "TRK-102 with no active PM" is set
/// up by retiring its instance of the pack PM, and "TRK-103 with a meter-triggered PM and no estimated next due" by clearing its next due date
/// (set-up SQL, never asserted).
/// </summary>
public sealed class FleetR3Flt18Tests(TestDatabase fx)
{
    private sealed record Cov(Pi P, Guid Trk102, Guid Trk103, Guid Pm, string Code);

    private async Task<Cov> CoverageAsync(string key, bool alsoSouth = false)
    {
        var p = await InspectionWorldAsync(fx, key, At(1, 20, 8), alsoSouth);
        var trk102 = await VehicleAsync(fx, p.W, "TRK-102");
        var trk103 = await VehicleAsync(fx, p.W, "TRK-103");
        var pm = await PeriodicPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 21, 5));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.pm_instance SET state = 'retired', row_version = row_version + 1 WHERE pm_schedule_id = @p AND asset_id = @a",
            ("p", pm), ("a", trk102));
        await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.pm_instance SET next_due_local_date = NULL, effective_due_local_date = NULL, row_version = row_version + 1 WHERE pm_schedule_id = @p AND asset_id = @a",
            ("p", pm), ("a", trk103));
        await MoveAsync(fx, p.W, At(2, 1, 9));
        return new Cov(p, trk102, trk103, pm, await ReportCodeAsync(p.Dana, CoverageTitle));
    }

    [Fact] // FLT-18-AC1: run on 1 February: TRK-102 listed no_operation, TRK-103 listed no_due_date, TRK-101 (an active PM with a due date) not listed; each row shows asset, class, site, status and the PM kind
    public async Task FLT18_AC1_GivenThreeVehicles_WhenScheduleCompletenessRuns_ThenBothGapsListed()
    {
        var c = await CoverageAsync("18a1");
        var rows = await RowsAsync(c.P.Dana, c.Code);
        Assert.Equal("no_operation", R9Calc.S(RowOfTag(rows, "TRK-102"), "finding"));
        var r103 = RowOfTag(rows, "TRK-103");
        Assert.Equal("no_due_date", R9Calc.S(r103, "finding"));
        Assert.Null(RowOfTag(rows, "TRK-101"));
        foreach (var col in new[] { "class", "site", "status" }) Assert.False(string.IsNullOrEmpty(R9Calc.S(r103, col)), $"the row shows {col}");
        Assert.Contains("inspection_periodic", r103!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // FLT-18-AC2: a retired vehicle TRK-090 and a pump of another class with no PM are not listed (retired and other classes are out of scope)
    public async Task FLT18_AC2_GivenRetiredVehicleAndPump_WhenReportRuns_ThenNeitherListed()
    {
        var c = await CoverageAsync("18a2");
        var trk090 = await VehicleAsync(fx, c.P.W, "TRK-090");
        await R6Q.RetireAsync(fx, c.P.X, trk090);
        var pump = await R2Pack.AssetAsync(fx, c.P.X, c.P.North, "Coolant pump", "PMP-1");
        var rows = await RowsAsync(c.P.Dana, c.Code);
        Assert.Null(RowOfTag(rows, "TRK-090"));
        Assert.DoesNotContain(rows, r => r.ToJsonString().Contains(pump.ToString(), StringComparison.OrdinalIgnoreCase) || (R9Calc.S(r, "assetNumber") ?? string.Empty).StartsWith("PMP-1", StringComparison.Ordinal));
        Assert.NotNull(RowOfTag(rows, "TRK-102")); // control: the report still lists the gap
    }

    [Fact] // FLT-18-AC3: TRK-102 gets an active instance with next due 15 March on 2 February: the next run no longer lists it (live read, no second schedule)
    public async Task FLT18_AC3_GivenGapClosed_WhenReportRunsAgain_ThenVehicleGone()
    {
        var c = await CoverageAsync("18a3");
        Assert.NotNull(RowOfTag(await RowsAsync(c.P.Dana, c.Code), "TRK-102"));
        await MoveAsync(fx, c.P.W, At(2, 2, 9));
        // set-up (never asserted): the planner's new active PM for TRK-102 is modelled as its instance active again with next due 15 March
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.pm_instance SET state = 'waiting', next_due_local_date = @d, effective_due_local_date = @d, row_version = row_version + 1 WHERE pm_schedule_id = @p AND asset_id = @a
            """, ("d", Date(3, 15)), ("p", c.Pm), ("a", c.Trk102));
        var again = await RowsAsync(c.P.Dana, c.Code);
        Assert.Null(RowOfTag(again, "TRK-102"));
        Assert.NotNull(RowOfTag(again, "TRK-103"));
    }

    [Fact] // FLT-18-AC4: no reports.view is 403; a user limited to Depot South sees no Depot North row; the pack-off site and Bravo answer the unknown-report 404 body
    public async Task FLT18_AC4_GivenNoVerbOtherSitePackOffAndBravo_WhenRun_Then403EmptyAnd404()
    {
        var c = await CoverageAsync("18a4");
        var noVerb = await R4P.PersonAsync(fx, c.P.X, "Nora", [c.P.North], "assets.view");
        await R9Calc.RefusedAsync(await RunAsync(noVerb.Client, c.Code), 403, null, null, "no reports.view");
        var southOnly = await R4P.PersonAsync(fx, c.P.X, "Sid", [c.P.South], "reports.view", "assets.view", "scheduling.view");
        var res = await RunAsync(southOnly.Client, c.Code);
        if (res.StatusCode == HttpStatusCode.OK)
            Assert.DoesNotContain("TRK-10", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        else
            await NotFoundAsync(res, "the Depot South user (pack off at Depot South)");
        var unknown = await NotFoundAsync(await RunAsync(c.P.Dana, "fleet_qa_unknown_" + Hex(4)), "unknown report");
        Assert.Equal(unknown, await NotFoundAsync(await RunAsync(c.P.Dana, c.Code, c.P.South), "the pack-off site"));
        var bravo = await BravoAsync(fx, "18a4");
        Assert.Equal(unknown, await NotFoundAsync(await RunAsync(bravo.AdminA, c.Code), "Bravo runs Alpha's definition"));
    }

    [Fact] // FLT-18-AC4 negative controls: NC1 the Alpha administrator runs the report and sees its own rows; NC2 the Alpha export succeeds
    public async Task FLT18_AC4_NC_GivenAlphaAdministrator_WhenRunAndExport_ThenServed()
    {
        var c = await CoverageAsync("18a4n");
        Assert.NotNull(RowOfTag(await RowsAsync(c.P.Dana, c.Code), "TRK-102"));
        var export = await ExportAsync(c.P.Dana, c.Code);
        Assert.True(export.StatusCode == HttpStatusCode.OK, $"NC2 export: {(int)export.StatusCode} {await export.Content.ReadAsStringAsync()}");
    }

    [Fact] // FLT-18-AC5: the CSV export writes the existing export audit row before streaming and lists the same two findings as the screen
    public async Task FLT18_AC5_GivenExport_WhenStarted_ThenAuditedAndSameFindings()
    {
        var c = await CoverageAsync("18a5");
        var before = await R9Calc.AuditAsync(fx, c.P.Org, ExportCreated);
        var res = await ExportAsync(c.P.Dana, c.Code);
        var csv = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"export: {(int)res.StatusCode} {csv}");
        Assert.Equal(before + 1, await R9Calc.AuditAsync(fx, c.P.Org, ExportCreated));
        Assert.Contains("TRK-102", csv, StringComparison.Ordinal);
        Assert.Contains("TRK-103", csv, StringComparison.Ordinal);
        Assert.Contains("no_operation", csv, StringComparison.Ordinal);
        Assert.Contains("no_due_date", csv, StringComparison.Ordinal);
        Assert.DoesNotContain("TRK-101", csv, StringComparison.Ordinal);
    }
}
