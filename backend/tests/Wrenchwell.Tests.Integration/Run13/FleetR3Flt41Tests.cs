using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R3, FLT-41 (red first): state or equivalent program inspections as the pack record state_program_inspection (not regulated, closing
/// status "recorded", closed by a person through POST /pack-records/{id}/status; 422 fields_invalid naming a missing required field) and the
/// rule set assets.validity.state_program_inspection (end_of_month_plus_months, 12, lead 30) through the existing derived validity; the record
/// does NOT advance the periodic PM by default (contract 6). The reminder is the existing DerivedValidityJobs (assets.validity.reminded once).
/// </summary>
public sealed class FleetR3Flt41Tests(TestDatabase fx)
{
    private const string Program = "State annual inspection";

    private static Dictionary<string, object?> Fields(DateOnly? performed, Guid? scan, string program = Program)
    {
        var f = new Dictionary<string, object?> { ["performed_on"] = performed is { } d ? R5.Iso(d) : null, ["program_name"] = program };
        if (scan is { } s) f["scan"] = s.ToString();
        return f;
    }

    private async Task<Guid> ClosedRecordAsync(Pi p, Guid asset, DateOnly performed, DateTimeOffset closeAt, string title = "SPI-0001")
    {
        await MoveAsync(fx, p.W, closeAt);
        var scan = await ScanAsync(fx, p.W, asset, title + " scan");
        var rec = await ReportAsync(p.Luis.Client, p.North, asset, Fields(performed, scan), title, StateProgram);
        await R9Calc.OkAsync(await R2Pack.StatusAsync(p.Luis.Client, rec, "recorded"), $"close {title}");
        return rec;
    }

    private static string EndOfFebruary(int yearOffset) => R5.Iso(new DateOnly(R5.Y + yearOffset, 2, DateTime.DaysInMonth(R5.Y + yearOffset, 2)));

    [Fact] // FLT-41-AC1: performed 14 March with the program and a scan, closed 15 March: valid through 31 March Y+1, assets.validity.derived, the validity view shows the program name and date
    public async Task FLT41_AC1_GivenClosedStateProgramRecord_WhenDerived_ThenEndOfMonthPlusTwelve()
    {
        var p = await InspectionWorldAsync(fx, "41a1");
        await ClosedRecordAsync(p, p.Trk101, Date(3, 14), At(3, 15, 10));
        Assert.Equal([R5.Iso(Date(3, 31, 1))], await CurrentValidityAsync(fx, p.Org, p.Trk101, StateProgram));
        Assert.True(await AuditAboutAsync(fx, p.Org, ValidityDerived, p.Trk101) >= 1, "assets.validity.derived");
        var view = (await ValidityViewAsync(p.Dana, p.Trk101)).ToJsonString();
        Assert.Contains(Program, view, StringComparison.Ordinal);
        Assert.Contains(R5.Iso(Date(3, 14)), view, StringComparison.Ordinal);
    }

    [Fact] // FLT-41-AC2: a record performed 10 February derives the end of February Y+1 (29 in a leap year); the first record corrected by addendum to 2 April ("wrong date keyed") is superseded by 30 April Y+1, the original value staying beside the addendum
    public async Task FLT41_AC2_GivenFebruaryAndAddendum_WhenProcessed_ThenMonthEndAndSuperseded()
    {
        var p = await InspectionWorldAsync(fx, "41a2");
        var trk102 = await VehicleAsync(fx, p.W, "TRK-102");
        var first = await ClosedRecordAsync(p, p.Trk101, Date(3, 14), At(3, 15, 10));
        await ClosedRecordAsync(p, trk102, Date(2, 10), At(3, 15, 11), "SPI-0002");
        Assert.Equal([EndOfFebruary(1)], await CurrentValidityAsync(fx, p.Org, trk102, StateProgram));

        await MoveAsync(fx, p.W, At(4, 3, 9));
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(p.Luis.Client, first, "performed_on", R5.Iso(Date(4, 2)), "wrong date keyed"), "correct performed_on");
        Assert.Equal([R5.Iso(Date(4, 30, 1))], await CurrentValidityAsync(fx, p.Org, p.Trk101, StateProgram));
        Assert.Contains(await ValidityRowsAsync(fx, p.Org, p.Trk101, StateProgram), r => r.Split('|')[1] == "superseded");
        Assert.True(await AuditAboutAsync(fx, p.Org, ValiditySuperseded, p.Trk101) >= 1, "assets.validity.superseded");
        Assert.Equal(R5.Iso(Date(3, 14)), Str(await StoredFieldsAsync(fx, p.Org, first), "performed_on"));
    }

    [Fact] // FLT-41-AC3 (negative): closing a record with no scan is 422 fields_invalid naming scan, nothing is derived and the record stays open
    public async Task FLT41_AC3_GivenNoScan_WhenClosed_Then422NothingDerived()
    {
        var p = await InspectionWorldAsync(fx, "41a3");
        await MoveAsync(fx, p.W, At(3, 15, 10));
        var rec = await ReportAsync(p.Luis.Client, p.North, p.Trk101, Fields(Date(3, 14), null), "SPI-NOSCAN", StateProgram);
        await RefusedAsync(await R2Pack.StatusAsync(p.Luis.Client, rec, "recorded"), 422, FieldsInvalid, "close without scan", "scan");
        Assert.Empty(await ValidityRowsAsync(fx, p.Org, p.Trk101, StateProgram));
        Assert.Equal("false", (await RecordStateAsync(fx, p.Org, rec)).Split('|')[2]);
    }

    [Fact] // FLT-41-AC4: the reminder sweep on 1 March Y+1 (lead 30 before 31 March) writes one assets.validity.reminded row and one notice; a second run the same day writes none
    public async Task FLT41_AC4_GivenLeadReached_WhenSweepRunsTwice_ThenOneReminder()
    {
        var p = await InspectionWorldAsync(fx, "41a4");
        // Developer fix after green run 2: the validity reminder goes to the Supervisor/Approver holders who view assets at the site (Run 9 R6); the
        // world has none, so a supervisor of Depot North is added (otherwise nothing is claimed and no row is written)
        await R6Q.SupervisorAsync(fx, p.X, p.North, "Sam");
        await ClosedRecordAsync(p, p.Trk101, Date(3, 14), At(3, 15, 10));
        await R6Q.DerivedValidityJobAsync(p.Org, At(3, 1, 7, yearOffset: 1));
        Assert.Equal(1L, await AuditAboutAsync(fx, p.Org, ValidityReminded, p.Trk101));
        await R6Q.DerivedValidityJobAsync(p.Org, At(3, 1, 15, yearOffset: 1));
        Assert.Equal(1L, await AuditAboutAsync(fx, p.Org, ValidityReminded, p.Trk101));
    }

    [Fact] // FLT-41-AC5: with the periodic PM's maximum 10 January Y+1 the closed state program record leaves the PM unchanged and the vehicle shows the state program valid through 31 March Y+1 beside it
    public async Task FLT41_AC5_GivenStateProgramRecord_WhenPmRead_ThenPmUnchanged()
    {
        var p = await InspectionWorldAsync(fx, "41a5");
        var pm = await PeriodicPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        await SignedReportAsync(fx, p, Date(1, 10), FourPass);
        var before = await InstanceOkAsync(fx, p.Org, pm, p.Trk101);
        Assert.Equal(R5.Iso(Date(1, 10, 1)), before.HardMax);
        await ClosedRecordAsync(p, p.Trk101, Date(3, 14), At(3, 15, 10));
        Assert.Equal(before, await InstanceOkAsync(fx, p.Org, pm, p.Trk101));
        Assert.Equal(1L, await CompletedCyclesAsync(fx, p.Org, pm, p.Trk101));
        Assert.Contains(R5.Iso(Date(3, 31, 1)), (await ValidityViewAsync(p.Dana, p.Trk101)).ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // FLT-41-AC6: Bravo and an Alpha user outside Depot North reading the validity and the record get the unknown-id 404 bodies
    public async Task FLT41_AC6_GivenOtherOrgOrOutOfSite_WhenValidityAndRecordRead_Then404()
    {
        var p = await InspectionWorldAsync(fx, "41a6");
        var rec = await ClosedRecordAsync(p, p.Trk101, Date(3, 14), At(3, 15, 10));
        var bravo = await F2.BravoFleetAsync(fx, p.W, "41a6");
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (p.X.OutOfSite, "out of site") })
        {
            await SameNotFoundAsync(() => c.GetAsync(ValidityPath(Guid.CreateVersion7())), () => c.GetAsync(ValidityPath(p.Trk101)), who + " validity");
            await SameNotFoundAsync(() => c.GetAsync($"{R2Pack.PackRecords}/{Guid.CreateVersion7()}"), () => c.GetAsync($"{R2Pack.PackRecords}/{rec}"), who + " record");
        }
    }

    [Fact] // FLT-41-AC6 negative controls: NC1 an Alpha user reads 31 March Y+1; NC2 an Alpha user closes a second record (200)
    public async Task FLT41_AC6_NC_GivenAlpha_WhenReadAndClose_ThenServed()
    {
        var p = await InspectionWorldAsync(fx, "41a6n");
        await ClosedRecordAsync(p, p.Trk101, Date(3, 14), At(3, 15, 10));
        Assert.Contains(R5.Iso(Date(3, 31, 1)), (await ValidityViewAsync(p.Dana, p.Trk101)).ToJsonString(), StringComparison.Ordinal); // NC1
        var trk102 = await VehicleAsync(fx, p.W, "TRK-102");
        await ClosedRecordAsync(p, trk102, Date(3, 14), At(3, 15, 11), "SPI-0002"); // NC2
    }
}
