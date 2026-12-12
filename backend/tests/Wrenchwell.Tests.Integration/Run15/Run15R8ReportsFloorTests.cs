using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15h;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;
using G7 = Wrenchwell.Tests.Integration.Run15.R15g;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R8, FDA-54 (the eight pack reports: definition version and formula text beside each, the core calibration report's latest_result
/// column, sanitation done against due with cancelled orders listed openly, open corrective actions; caller's sites only; a Food-off site an
/// empty report; F1612 pack_food_* sources, reports 7 and 8 reuse R5's sources) and FDA-55 (the Food floor list GET /food/floor: one read
/// composition, no write; an Auditor or a user with no assignment sees an empty list; pack off, invisible site and foreign site are the same
/// 404). Red first. Contract: R15h H1, H8, H9. The tap-count case (FDA-55-AC2) is a frontend E2E (Playwright) item, outside these backend
/// layers (disclosed). Synthetic data only; fixed dates (2027).
/// </summary>
public sealed class Run15R8ReportsFloorTests(TestDatabase fx)
{
    /// <summary>Reports 3 to 8 of FDA-54 (codes; reports 1 and 2 are the core calibration report and history).</summary>
    private static readonly string[] FoodReports =
        [RepSanitation, RepCorrective, RepReviews, F6.RepSkips, E.RepWarnings, E.RepApprovals];

    // ============================================================================ FDA-54

    [Fact] // FDA-54-AC1: each Food report of the row is listed with its formula text and definition version, runs for Plant 1 and exports through the report export route; the core calibration report carries the latest_result column
    public async Task FDA54_AC1_GivenFoodReports_WhenListedRunAndExported_ThenVersionFormulaAndExport()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-54a1");
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        await ApprovedAsync(w, t101.Id, ref01.Id);
        foreach (var code in FoodReports)
        {
            var item = await ListItemAsync(w.Dana, E.C(w, code));
            Assert.True(item is not null, $"FDA-54: the report {code} is listed");
            Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(item, "formulaText")), $"{code} carries its formula text");
            Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(item, "definitionVersion")), $"{code} carries its definition version");
            await E.ReportAsync(w.Dana, E.C(w, code), w.Plant1);
            var csv = await w.Dana.GetAsync($"{V1}/reports/{E.C(w, code)}/export.csv?siteId={w.Plant1}");
            Assert.True(csv.IsSuccessStatusCode, $"{code} exports through the report export route: {(int)csv.StatusCode}");
        }

        var (_, rows) = await E.ReportAsync(w.Dana, "cmp_calibration", w.Plant1);
        Assert.Contains(rows, r => r.ToJsonString().Contains("latestResult", StringComparison.Ordinal) || r.ToJsonString().Contains("latest_result", StringComparison.Ordinal));
    }

    [Fact] // FDA-54-AC2: two sanitation orders in the window, one cancelled: report 3 lists BOTH (the cancelled one in its own state, never removed from the list) and states its counting rule
    public async Task FDA54_AC2_GivenCancelledSanitationOrder_WhenReportRun_ThenListedOpenly()
    {
        var w = await E.WorldAsync(fx, "r8-54a2");
        var cv3 = await E.AssetAsync(fx, w, "Conveyor 3", "CV-3");
        await R6Q.OrderOnAsync(fx, w.X, [cv3], w.Priya, type: F6.SanitationType, title: "SAN-54-A");
        var cancelled = await R6Q.OrderOnAsync(fx, w.X, [cv3], w.Priya, type: F6.SanitationType, title: "SAN-54-B");
        await R12Lock.CancelledBySqlAsync(fx, cancelled);
        var (body, rows) = await E.ReportAsync(w.Dana, E.C(w, RepSanitation), w.Plant1);
        Assert.Equal(1, E.RowsNaming(rows, "SAN-54-A"));
        var b = Assert.Single(rows, r => r.ToJsonString().Contains("SAN-54-B", StringComparison.Ordinal));
        Assert.Contains("cancel", b.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        var item = await ListItemAsync(w.Dana, E.C(w, RepSanitation));
        Assert.Contains("cancel", R9Calc.S(item, "formulaText") ?? body.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FDA-54-AC3 (negative, isolation): Alpha's open corrective action is a row of report 4 for Plant 1; Plant 2 (Food off) answers 404 (F1707); Nadia (Bravo) asking for Alpha's site gets the unknown-site 404 body and her own report lists only Bravo's action
    public async Task FDA54_AC3_GivenPackOffAndBravo_WhenCorrectiveReportRun_ThenScopedRows()
    {
        var w = await E.WorldAsync(fx, "r8-54a3");
        var p = await G7.PeopleAsync(fx, w);
        var ca = await G7.CreateOkAsync(p.Tom.Client, CaBody(w, "CA-54-ALPHA", Now.AddMinutes(-5)), "Alpha's open corrective action");
        await G7.OpenAsync(p.Tom.Client, ca);
        var (_, alpha) = await E.ReportAsync(w.Priya, E.C(w, RepCorrective), w.Plant1);
        Assert.Equal(1, E.RowsNaming(alpha, "CA-54-ALPHA"));
        // Run 15 R8 (disclosed amendment, F1707): a site where Food is off answers 404 for a Food report (FLT-18-AC4 pack-off rule), not an empty 200.
        var off = await w.Priya.GetAsync(E.ReportPath(E.C(w, RepCorrective), w.Plant2));
        Assert.True(off.StatusCode == System.Net.HttpStatusCode.NotFound, $"Plant 2 (Food off) answers 404: {(int)off.StatusCode} {await off.Content.ReadAsStringAsync()}");
        var b = await E.BravoAsync(fx, "r8-54a3");
        var bp = await G7.PeopleAsync(fx, b);
        var bca = await G7.CreateOkAsync(bp.Tom.Client, CaBody(b, "CA-54-BRAVO", Now.AddMinutes(-5)), "Bravo's open corrective action");
        await G7.OpenAsync(bp.Tom.Client, bca);
        await E.SameNotFoundAsync(() => b.Priya.GetAsync(E.ReportPath(E.C(b, RepCorrective), Guid.CreateVersion7())), () => b.Priya.GetAsync(E.ReportPath(E.C(b, RepCorrective), w.Plant1)),
            "Nadia runs report 4 for Alpha's site");
        var (_, own) = await E.ReportAsync(b.Priya, E.C(b, RepCorrective), null);
        Assert.Equal(1, E.RowsNaming(own, "CA-54-BRAVO"));
        Assert.Equal(0, E.RowsNaming(own, "CA-54-ALPHA"));
    }

    // ============================================================================ FDA-55

    [Fact] // FDA-55-AC1: Priya's draft calibration of T-101 is an item of HER floor list at Plant 1 (kind, state words, a link) and not of Dana's; the read writes nothing
    public async Task FDA55_AC1_GivenDraftCalibration_WhenFloorRead_ThenOnlyForItsRecorder()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-55a1");
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        var draft = await F6.RecordOkAsync(w.Priya, F6.PassBody(t101.Id, w.PriyaId, ref01.Id), "Priya's draft calibration");
        var before = await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE action NOT LIKE '%.viewed' AND action NOT LIKE '%.read'");
        var mine = await FloorItemsAsync(w.Priya, w.Plant1);
        var hit = Assert.Single(mine, i => i.ToJsonString().Contains(draft.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(hit, "kind")), "the item names its kind");
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(hit, "state")), "the item carries state words");
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(hit, "link")), "the item links to its existing screen");
        Assert.DoesNotContain(await FloorItemsAsync(w.Dana, w.Plant1), i => i.ToJsonString().Contains(draft.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(before, await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE action NOT LIKE '%.viewed' AND action NOT LIKE '%.read'"));
    }

    [Fact] // FDA-55-AC3 (negative, isolation): the staff Auditor sees an empty list; Ravi (Plant 2 only) at Plant 1, Plant 2 with Food off and Nadia (Bravo) at Alpha's Plant 1 all get the unknown-site 404 body; control: Priya reads Plant 1 (200)
    public async Task FDA55_AC3_GivenAuditorOtherSitePackOffAndBravo_WhenFloorRead_ThenEmptyOrSame404()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "r8-55a3");
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        await F6.RecordOkAsync(w.Priya, F6.PassBody(t101.Id, w.PriyaId, ref01.Id), "Priya's draft");
        var (_, auditor) = await UserAsync(fx, w.X, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Auditor, "Ravi", w.Plant1);
        Assert.Empty(await FloorItemsAsync(auditor, w.Plant1));
        var unknown = await Run5.Inv.NotFoundBodyAsync(await FloorAsync(w.Priya, Guid.CreateVersion7()), "an unknown site");
        Assert.Equal(unknown, await Run5.Inv.NotFoundBodyAsync(await FloorAsync(w.Ravi, w.Plant1), "Ravi at Plant 1"));
        Assert.Equal(unknown, await Run5.Inv.NotFoundBodyAsync(await FloorAsync(w.Priya, w.Plant2), "Plant 2 with Food off"));
        var b = await E.BravoAsync(fx, "r8-55a3");
        Assert.Equal(unknown, await Run5.Inv.NotFoundBodyAsync(await FloorAsync(b.Priya, w.Plant1), "Nadia at Alpha's Plant 1"));
        Assert.NotEmpty(await FloorItemsAsync(w.Priya, w.Plant1));
    }
}
