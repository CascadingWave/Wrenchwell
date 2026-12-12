using System.Globalization;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15h;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;
using G7 = Wrenchwell.Tests.Integration.Run15.R15g;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 Gate 4 live walkthrough defects (red first). D20 (FDA-54-AC1): the core report cmp_calibration (report 1 of the eight Food reports,
/// spec R8 3.6) showed no formula text and no definition version, in the list item and in the run answer. D22 (FDA-49-AC1): the record retention
/// panel answered "No end date" and no citation for a Food record whose only slot already had its anchor and end date, until the Worker's daily
/// stamp pass ran; the read must answer the computed retain-until (the stamping pass's own rule) with the policy citation and its unverified
/// label, and must never write a stamp. Synthetic data only; fixed dates (2027).
/// </summary>
public sealed class Run15G4WalkDefectTests(TestDatabase fx)
{
    private const string V1Path = "/api/v1";

    private static string Ymd(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact] // D20, FDA-54-AC1: cmp_calibration carries its formula text and definition version in the list item, the run answer and the export preamble
    public async Task D20_GivenCalibrationReport_WhenListedRunAndExported_ThenFormulaAndVersionShown()
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, "g4d-d20");
        var t101 = await FoodInstrumentAsync(fx, w, "T-101");
        await ApprovedAsync(w, t101.Id, ref01.Id);

        var item = await ListItemAsync(w.Dana, "cmp_calibration");
        Assert.True(item is not null, "cmp_calibration is listed");
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(item, "formulaText")), $"the list item carries its formula text: {item!.ToJsonString()}");
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(item, "definitionVersion")), "the list item carries its definition version");

        var run = await R9Calc.OkAsync(await w.Dana.GetAsync($"{V1Path}/reports/compliance/cmp_calibration?siteId={w.Plant1}"), "run cmp_calibration");
        var formula = R9Calc.S(run, "formulaText");
        Assert.False(string.IsNullOrWhiteSpace(formula), $"the run answer carries its formula text: {run.ToJsonString()[..Math.Min(400, run.ToJsonString().Length)]}");
        Assert.Equal(R9Calc.S(item, "definitionVersion"), R9Calc.S(run, "definitionVersion"));
        Assert.Equal(R9Calc.S(item, "formulaText"), formula);
        // the formula states what is counted and no verdict (product rule: facts and counts, never a compliance claim; no regulation text)
        foreach (var word in new[] { "compliant", "compliance", "certified", "CFR", "meets" })
            Assert.DoesNotContain(word, formula!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(R9Calc.Items(run["rows"]), r => r.ToJsonString().Contains("T-101", StringComparison.Ordinal));

        var csv = await w.Dana.GetAsync($"{V1Path}/reports/cmp_calibration/export.csv?siteId={w.Plant1}");
        var text = await csv.Content.ReadAsStringAsync();
        Assert.True(csv.IsSuccessStatusCode, $"export: {(int)csv.StatusCode} {text}");
        Assert.StartsWith("Formula: ", text.TrimStart('﻿', '"'), StringComparison.Ordinal);
    }

    [Fact] // D22, FDA-49-AC1: before any stamp pass, a Food record's retention panel answers the computed retain-until, the citation and unverified; the read writes no stamp
    public async Task D22_GivenFoodRecordNotYetStamped_WhenRetentionRead_ThenComputedUntilWithCitation()
    {
        var w = await E.WorldAsync(fx, "g4d-d22");
        var p = await G7.PeopleAsync(fx, w);
        var id = await G7.CreateOkAsync(p.Tom.Client, CaBody(w, "CA-G4D-22", Now.AddMinutes(-5)), "a Food record");
        var expected = Ymd((await CreatedSiteDateAsync(fx, w.Org, "pack_record", id)).AddYears(2));

        var panel = await R9Calc.OkAsync(await w.Priya.GetAsync($"{PackRecords}/{id}/retention"), "the retention panel before any pass");
        var json = panel.ToJsonString();
        Assert.Equal(expected, R9Calc.S(panel, "retainUntil"));
        Assert.Equal("computed", R9Calc.S(panel, "status"));
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(panel, "citation")), $"the citation of the applicable policy: {json}");
        Assert.Contains("unverified", R9Calc.S(panel, "citation")!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("No end date", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("not recorded yet", json, StringComparison.OrdinalIgnoreCase);

        // never a stamp from a read
        Assert.Empty(await StampsAsync(fx, w.Org, id));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM rules.retention_anchor_stamp WHERE record_id = @i", ("i", id)));

        // the pass then records the same date (the read's figure is the pass's figure)
        await Run9.R2Pack.PassAsync(w.Priya, Now);
        Assert.Contains(await StampsAsync(fx, w.Org, id), s => s.StartsWith(expected, StringComparison.Ordinal));
        var after = await R9Calc.OkAsync(await w.Priya.GetAsync($"{PackRecords}/{id}/retention"), "the retention panel after the pass");
        Assert.Equal(expected, R9Calc.S(after, "retainUntil"));
        Assert.NotEqual("computed", R9Calc.S(after, "status"));
    }
}
