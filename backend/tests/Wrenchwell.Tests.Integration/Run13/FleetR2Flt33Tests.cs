using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R2, FLT-33 (red first): "my reports today" (D3). GET /fleet/dvir/mine?siteId=&amp;date= lists the caller's own reports whose occurred-at
/// falls on the site-local day (America/Chicago), 50 per page, never another driver's; the post answers nextAction another_vehicle_prompt; two
/// reports of one vehicle on one day are allowed; reads write no audit row.
/// </summary>
public sealed class FleetR2Flt33Tests(TestDatabase fx)
{
    [Fact] // FLT-33-AC1: Jamal's report for T-114 at 12:10 and for T-120 at 18:20 on 8 March: the second answer carries nextAction another_vehicle_prompt; GET /fleet/dvir/mine?date=8 March lists both with their holds count
    public async Task FLT33_AC1_GivenTwoVehicles_WhenListingTheDay_ThenBothWithHoldsAndPrompt()
    {
        var d = await DvirWorldAsync(fx, "33a1");
        var t120 = await TruckAsync(fx, d.W, "T-120", company: "AF-120");
        await MoveAsync(fx, d.W, At(3, 8, 12, 10));
        var first = IdOf(await DefectReportAsync(d.Jamal, d.T114, TireBulge));
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        var answer = await NoDefectReportAsync(d.Jamal, t120);
        Assert.Equal(AnotherVehicle, R9Calc.S(answer, "nextAction"));
        var mine = await MineAsync(d.Jamal.Client, d.North, D(3, 8));
        Assert.Equal([first, IdOf(answer)], mine.Select(i => R9Calc.G(i, "id") ?? Guid.Empty).ToArray());
        Assert.Equal(("1", "0"), (R9Calc.S(mine[0], "holdsActive") ?? string.Empty, R9Calc.S(mine[1], "holdsActive") ?? string.Empty));
    }

    [Fact] // FLT-33-AC2: occurred 8 March 23:50 Chicago (05:50 UTC on 9 March) and 9 March 00:10 local: the list of 8 March has only the 23:50 report (site-local day, not UTC)
    public async Task FLT33_AC2_GivenReportsAroundMidnight_WhenListingTheDay_ThenSiteLocalDay()
    {
        var d = await DvirWorldAsync(fx, "33a2");
        var t120 = await TruckAsync(fx, d.W, "T-120", company: "AF-120");
        await MoveAsync(fx, d.W, At(3, 9, 0, 20));
        var late = IdOf(await PostedAsync(d.Jamal.Client, DvirBody(d.T114, At(3, 8, 23, 50), null, d.Jamal.Pin), "23:50"));
        await PostedAsync(d.Jamal.Client, DvirBody(t120, At(3, 9, 0, 10), null, d.Jamal.Pin), "00:10");
        var mine = await MineAsync(d.Jamal.Client, d.North, D(3, 8));
        Assert.Equal([late], mine.Select(i => R9Calc.G(i, "id") ?? Guid.Empty).ToArray());
        Assert.Single(await MineAsync(d.Jamal.Client, d.North, D(3, 9)));
    }

    [Fact] // FLT-33-AC3 (negative): Amara's report on 8 March is not in Jamal's list; her older report (no longer the vehicle's last) is the unknown-id 404 for Jamal; a list request naming her user id is refused 422 (no user parameter exists)
    public async Task FLT33_AC3_GivenAmarasReports_WhenJamalListsAndReads_ThenOwnOnlyAnd404And422()
    {
        var d = await DvirWorldAsync(fx, "33a3");
        var amara = await BadgeDriverAsync(fx, d.W.X, d.Dana, "Amara", d.North, AmaraPin);
        var ken = await BadgeDriverAsync(fx, d.W.X, d.Dana, "Ken", d.North, "8642");
        var t120 = await TruckAsync(fx, d.W, "T-120", company: "AF-120");
        await MoveAsync(fx, d.W, At(3, 8, 9));
        var amaras = IdOf(await NoDefectReportAsync(amara, t120));
        await MoveAsync(fx, d.W, At(3, 8, 11));
        await NoDefectReportAsync(ken, t120); // Amara's is no longer T-120's last report
        await NoDefectReportAsync(d.Jamal, d.T114);
        var mine = await MineAsync(d.Jamal.Client, d.North, D(3, 8));
        Assert.DoesNotContain(mine, i => R9Calc.G(i, "id") == amaras);
        await SameNotFoundAsync(() => d.Jamal.Client.GetAsync(ReportPath(Guid.CreateVersion7())), () => d.Jamal.Client.GetAsync(ReportPath(amaras)), "Jamal reads Amara's older report");
        await R9Calc.RefusedAsync(await d.Jamal.Client.GetAsync(MinePath(d.North, D(3, 8)) + "&userId=" + amara.Id), 422, null, null, "a list by user id");
    }

    [Fact] // FLT-33-AC4: Bravo's badge driver and an Alpha driver of Depot South listing the day for Depot North get the unknown-site 404 body and no rows
    public async Task FLT33_AC4_GivenBravoAndOutOfSiteDrivers_WhenListingNorth_ThenSame404()
    {
        var d = await DvirWorldAsync(fx, "33a4", alsoSouth: true);
        await MoveAsync(fx, d.W, At(3, 8, 12, 10));
        await NoDefectReportAsync(d.Jamal, d.T114);
        var bravo = await BravoFleetAsync(fx, d.W, "33a4");
        var colin = await BadgeDriverAsync(fx, bravo, bravo.AdminA, "Colin", bravo.South, "1357");
        var south = await BadgeDriverAsync(fx, d.W.X, d.Dana, "Southie", d.South, "2468");
        foreach (var who in new[] { colin, south })
            await SameNotFoundAsync(() => who.Client.GetAsync(MinePath(Guid.CreateVersion7(), D(3, 8))), () => who.Client.GetAsync(MinePath(d.North, D(3, 8))), who.Name + " lists Depot North");
    }

    [Fact] // FLT-33-AC4 NC1/NC2: Jamal lists Depot North for 8 March (2 rows) and with the default date (the same 2 rows)
    public async Task NC1_FLT33_AC4_GivenJamal_WhenListingWithAndWithoutDate_ThenSameTwoRows()
    {
        var d = await DvirWorldAsync(fx, "33a4n");
        var t120 = await TruckAsync(fx, d.W, "T-120", company: "AF-120");
        await MoveAsync(fx, d.W, At(3, 8, 12, 10));
        await NoDefectReportAsync(d.Jamal, d.T114);
        await MoveAsync(fx, d.W, At(3, 8, 18, 20));
        await NoDefectReportAsync(d.Jamal, t120);
        var dated = (await MineAsync(d.Jamal.Client, d.North, D(3, 8))).Select(i => R9Calc.G(i, "id")).ToList(); // NC1
        var today = (await MineAsync(d.Jamal.Client, d.North, null)).Select(i => R9Calc.G(i, "id")).ToList(); // NC2
        Assert.Equal(2, dated.Count);
        Assert.Equal(dated, today);
    }

    [Fact] // FLT-33-AC5: a second report for T-114 at 17:30 with a defect after the 12:10 one: both exist, the second places its hold, the first is unchanged, no 409
    public async Task FLT33_AC5_GivenSameVehicleTwice_WhenPosted_ThenBothAndFirstUnchanged()
    {
        var d = await DvirWorldAsync(fx, "33a5");
        await MoveAsync(fx, d.W, At(3, 8, 12, 10));
        var first = IdOf(await NoDefectReportAsync(d.Jamal, d.T114));
        var before = await fx.AsAppAsync(d.Org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(p)::text FROM app.pack_record p WHERE id = @r", ("r", first)));
        await MoveAsync(fx, d.W, At(3, 8, 17, 30));
        await DefectReportAsync(d.Jamal, d.T114, TireBulge);
        Assert.Equal(2L, await DvirCountAsync(fx, d.Org, d.T114));
        Assert.Equal(1L, await ActiveHoldsAsync(fx, d.Org, d.T114));
        Assert.Equal(before, await fx.AsAppAsync(d.Org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(p)::text FROM app.pack_record p WHERE id = @r", ("r", first))));
    }

    [Fact] // FLT-33-AC6: list calls write no audit row (no records.dvir.* or fleet.* event); 51 reports of the day answer 50 rows on the first page
    public async Task FLT33_AC6_GivenListCalls_WhenRun_ThenNoAuditAndCappedAtFifty()
    {
        var d = await DvirWorldAsync(fx, "33a6");
        await MoveAsync(fx, d.W, At(3, 8, 12, 10));
        var first = IdOf(await NoDefectReportAsync(d.Jamal, d.T114));
        var insert = await R2Pack.InsertCopySqlAsync(fx, "app", "pack_record");
        for (var i = 0; i < 50; i++)
            await fx.SuperExecWithoutTriggersAsync(insert, ("j", await R9Calc.RowCopyAsync(fx, d.Org, "pack_record", null, "id = @r", ("r", first))));
        var seq = await R12Rec.SeqAsync(fx, d.Org);
        var page = await MineAsync(d.Jamal.Client, d.North, D(3, 8));
        Assert.Equal(50, page.Length);
        await d.Jamal.Client.GetAsync(MinePath(d.North, null));
        Assert.DoesNotContain(await R12Rec.AuditSinceAsync(fx, d.Org, seq), r => r.StartsWith("records.dvir", StringComparison.Ordinal) || r.StartsWith("fleet.", StringComparison.Ordinal));
    }
}
