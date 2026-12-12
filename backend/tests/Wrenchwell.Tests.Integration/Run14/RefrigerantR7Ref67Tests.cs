using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R7;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R7, REF-67 (QA H30, red first): the refrigerant reports carry their formula and rules (V1), the appliance rates show exceeds, unknown
/// (never zero) and the labelled shadow row, the 30/60/90 inspection buckets, isolation by site and organization, the imported rows outside the
/// totals until accepted and a replay-safe export. The content half of AC1 and AC4 (formula_text, rules_text, the tripwire, no rank or claim) is
/// structural (Run14RoundR7Tests). Illustrative test parameter sets only (the LeakWorld approved demo sets).
/// </summary>
public sealed class RefrigerantR7Ref67Tests(TestDatabase fx)
{
    [Fact] // REF-67-AC1 (source acceptance): each of the eight definitions runs at Plant 1 with a non-empty formulaText and rulesText, and the CSV of ref.appliance_rates begins "Formula:"
    public async Task REF67_AC1_GivenEightDefinitions_WhenOpenedAndExported_ThenFormulaShown()
    {
        var l = await LeakWorldAsync(fx, "7r67a1");
        foreach (var code in EightReports)
        {
            var run = await RunOkAsync(l.Dana, code, l.W.Plant1);
            var (formula, rules) = FormulaOf(run);
            Assert.False(string.IsNullOrWhiteSpace(formula), $"REF-67-AC1: {code} carries formulaText: {run.ToJsonString()[..Math.Min(400, run.ToJsonString().Length)]}");
            Assert.False(string.IsNullOrWhiteSpace(rules), $"REF-67-AC1: {code} carries rulesText");
        }

        var csv = await l.Dana.GetAsync(CsvPath(AppliancesRates, l.W.Plant1));
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        var first = (await csv.Content.ReadAsStringAsync()).TrimStart((char)0xFEFF).Split('\n')[0];
        Assert.StartsWith("Formula:", first, StringComparison.Ordinal);
    }

    [Fact] // REF-67-AC2: RTU-4 (120 lb) exceeds after 18 lb, RTU-7 (blank full charge) reads unknown and never 0, the shadow row of RTU-4 is labelled "shadow, not the record", and no column is a rank or score
    public async Task REF67_AC2_GivenExceedingUnknownAndShadow_WhenRatesRun_ThenStatesAndLabel()
    {
        var l = await LeakWorldAsync(fx, "7r67a2", charge: "120.000");
        await ApproveShadowAsync(l.W);
        var rtu7 = await LeakApplianceAsync(fx, l.W, "RTU-7 circuit", charge: null);
        await AddOkAsync(l, Date(3, 2), "18.0000");
        await AddOkAsync(l, Date(3, 2), "2.5000", hour: 11, c: null);
        var run = await RunOkAsync(l.Dana, AppliancesRates, l.W.Plant1);
        var rtu4Rows = RowsNaming(run, l.A);
        Assert.Contains(rtu4Rows, r => Cell(r, "state") == "exceeds" && Cell(r, "method_label") != ShadowLabel);
        Assert.Contains(rtu4Rows, r => Cell(r, "method_label") == ShadowLabel);
        var unknown = RowsNaming(run, rtu7);
        Assert.NotEmpty(unknown);
        Assert.All(unknown, r => Assert.Equal("unknown", Cell(r, "state")));
        Assert.All(unknown, r => Assert.NotEqual("0", (Cell(r, "rate") ?? Cell(r, "rate_display") ?? string.Empty).Trim().TrimEnd('%').Split('.')[0]));
        Assert.DoesNotContain(Columns(run), k => RankWords.Any(w => k.Contains(w, StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain(Columns(run), k => k == "rate_percent_exact");
    }

    [Fact] // REF-67-AC3: the scheduled appliance falls in the bucket its next inspection date gives from today (site-local), an appliance with no schedule is absent
    public async Task REF67_AC3_GivenScheduleAndNoSchedule_WhenInspectionsDueRun_ThenBucketedAndAbsent()
    {
        var s = await R14R5.QuarterlyWorldAsync(fx, "7r67a3");
        var coord = await R14R5.CoordAsync(fx, s.L);
        await R14R5.StartedAsync(fx, s, coord, R14R5.Quarterly, s.F.AddDays(2)); // as REF48_AC3
        var none = await LeakApplianceAsync(fx, s.L.W, "NOSCHED-1 circuit");
        var next = DateOnly.Parse((await R14R5.LiveInstanceAsync(fx, s.Org, s.A, R14R5.Quarterly)).Next, System.Globalization.CultureInfo.InvariantCulture);
        var today = next.AddDays(-20);
        Now = T(today, 9);
        var run = await RunOkAsync(s.L.Dana, InspectionsDue, s.L.W.Plant1);
        var rows = RowsNaming(run, s.A);
        Assert.Single(rows);
        Assert.Equal("30", Cell(rows[0], "bucket"));
        Assert.Empty(RowsNaming(run, none));
        Now = T(next.AddDays(-45), 9);
        Assert.Equal("60", Cell(RowsNaming(await RunOkAsync(s.L.Dana, InspectionsDue, s.L.W.Plant1), s.A).Single(), "bucket"));
        Now = T(next.AddDays(-80), 9);
        Assert.Equal("90", Cell(RowsNaming(await RunOkAsync(s.L.Dana, InspectionsDue, s.L.W.Plant1), s.A).Single(), "bucket"));
    }

    [Fact] // REF-67-AC5: a Plant 1 only refrigerant.view user sees Plant 1 rows only, a Bravo administrator none of Alpha, an Alpha appliance id in the query is the unknown 404 for Bravo; NC1 Plant 1 user 200, NC2 Alpha admin sees both
    public async Task REF67_AC5_GivenTwoSitesAndBravo_WhenRatesRun_ThenScoped()
    {
        var l = await LeakWorldAsync(fx, "7r67a5", alsoPlant2: true);
        var p2 = await LeakApplianceAsync(fx, l.W, "PLANT2-1 circuit", site: l.W.Plant2);
        var p1User = await WithVerbsAsync(fx, l.W, "P1View", [l.W.Plant1], "refrigerant.view", "reports.view", "assets.view");
        var bravo = await BravoWorldAsync(fx, "7r67a5");
        var nc1 = await RunOkAsync(p1User.Client, AppliancesRates, l.W.Plant1);
        Assert.NotEmpty(RowsNaming(nc1, l.A));
        var all = await RunOkAsync(p1User.Client, AppliancesRates);
        Assert.Empty(RowsNaming(all, p2));
        var admin = await RunOkAsync(l.Dana, AppliancesRates);
        Assert.NotEmpty(RowsNaming(admin, l.A));
        Assert.NotEmpty(RowsNaming(admin, p2));
        var b = await RunAsync(bravo.Dana, AppliancesRates);
        if (b.IsSuccessStatusCode) Assert.DoesNotContain(l.A.ToString(), await b.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        await SameNotFoundAsync(() => bravo.Dana.GetAsync($"{Compliance}/{AppliancesRates}?applianceId={Guid.CreateVersion7()}"),
            () => bravo.Dana.GetAsync($"{Compliance}/{AppliancesRates}?applianceId={l.A}"), "an Alpha appliance in Bravo's report");
    }

    [Fact] // REF-67-AC6: a pending imported 18 lb and an accepted 6 lb: the additions totals include 6 lb only and list the 18 lb as "not yet accepted for calculation"; the export requested five times with one operation id writes one export audit row and the same answer
    public async Task REF67_AC6_GivenPendingAndAcceptedImports_WhenAdditionsRun_ThenAcceptedOnlyAndReplaySafe()
    {
        var l = await LeakWorldAsync(fx, "7r67a6", charge: "120.000");
        var sam = await WithVerbsAsync(fx, l.W, "SamR", [l.W.Plant1], "refrigerant.view", "refrigerant.create", AcceptVerb, "refrigerant.import", "imports.view", "imports.create", "reports.view");
        var tag = await TagAsync(fx, l.Org, l.A);
        Now = T(Date(10, 1), 9);
        await CommittedAsync(l.Dana, HistoryCsv((tag, Date(3, 10), 18, 0, "R-404A", "leak_service", "line 1"), (tag, Date(4, 10), 6, 0, "R-404A", "leak_service", "line 2")));
        var staged = await StagedAsync(fx, l.Org, l.A);
        var six = staged.Single(s => s.Split('|')[2].StartsWith("6", StringComparison.Ordinal));
        await R9Calc.OkAsync(await AcceptAsync(sam.Client, RowId(six)), "Sam accepts the 6 lb row");
        var run = await RunOkAsync(l.Dana, AdditionsByPeriod, l.W.Plant1);
        var text = run.ToJsonString();
        Assert.Contains(NotYetAccepted, text, StringComparison.Ordinal);
        var totals = RowsNaming(run, l.A).Where(r => Cell(r, "includes_imported") is "true" or "accepted").Select(r => Cell(r, "pounds") ?? Cell(r, "total_pounds")).ToList();
        Assert.DoesNotContain(totals, t => t is not null && t.StartsWith("24", StringComparison.Ordinal));
        var op = Guid.NewGuid().ToString();
        var seq = await R12Rec.SeqAsync(fx, l.Org);
        var bodies = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var res = await R9Calc.OpPostAsync(l.Dana, ReportsBase + "/exports", new Dictionary<string, object?> { ["savedReportId"] = null, ["reportCode"] = AdditionsByPeriod, ["siteId"] = l.W.Plant1, ["filter"] = null }, op);
            Assert.True(res.IsSuccessStatusCode, $"the export request {i}: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
            bodies.Add(R9Calc.Id(System.Text.Json.Nodes.JsonNode.Parse(await res.Content.ReadAsStringAsync())!.AsObject()).ToString());
        }

        Assert.Single(bodies.Distinct());
        Assert.Equal(1L, await fx.CountAsync(l.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action LIKE 'reporting.export%'", ("s", seq)));
    }
}
