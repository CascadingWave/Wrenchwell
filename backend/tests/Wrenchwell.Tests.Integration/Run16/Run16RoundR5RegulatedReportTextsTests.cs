using System.Text.Json.Nodes;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run13;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5, FX16-32 (F1711, ruling RS-R5-9; spec R5 4.2): the shipped regulated_records content 1.0.5 gives each of the eight report definitions
/// definition_version "1" and a formula_text; the list item (GET /reports/compliance), the run answer (GET /reports/compliance/{code}) and the CSV
/// preamble (GET /reports/{code}/export.csv, first line "Formula: ...") carry them, as the Food reports do (ComplianceReports.cs:345-350,
/// PackSourceReports.cs:75-110). Content discipline (AC3, SA-R16-28): the one file is bumped in place to 1.0.5; the loader refuses 1.0.5 re-loaded
/// with other bytes. The "site pinned to 1.0.4 keeps 1.0.4" half is the loader's generic pin rule, already proven by Run15R5ContentTests FDA-02-AC3
/// (a fresh test database holds only the shipped 1.0.5, so 1.0.4 cannot be reconstructed byte-exactly here). World: R15c E1 (2027-01-18,
/// regulated_records on, administrator A holds audit.view and the report verbs). Red first: AC1 (no formula and no version today); AC3 is a pin of
/// the loader once 1.0.5 ships. The structural half (wording, keys, version) is Run16RoundR5Tests S1.
/// </summary>
public sealed class Run16RoundR5RegulatedReportTextsTests(TestDatabase fx)
{
    private const string V1 = "/api/v1";

    public static readonly string[] Codes =
    [
        "regulated_records.signatures_by_signer", "regulated_records.awaiting_signature", "regulated_records.signers", "regulated_records.failed_signings",
        "regulated_records.credential_events", "regulated_records.access_reviews", "regulated_records.verification_runs", "regulated_records.inspection_copies",
    ];

    [Fact] // FX16-32-AC1 (red first): every one of the eight list items carries a non-empty formulaText and definitionVersion "1"
    public async Task FX16_32_AC1_GivenPackOn_WhenListed_ThenEachItemHasFormulaAndVersion()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-rt1");
        foreach (var code in Codes)
        {
            var item = await R15h.ListItemAsync(w.X.AdminA, code);
            Assert.True(item is not null, $"{code} is listed for the administrator");
            Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(item, "formulaText")), $"{code} list item formulaText: {item!.ToJsonString()}");
            Assert.Equal("1", R9Calc.S(item, "definitionVersion"));
        }
    }

    [Fact] // FX16-32-AC1 (red first): the run answer of each code carries the same formulaText and definitionVersion as its list item
    public async Task FX16_32_AC1_GivenPackOn_WhenEachRun_ThenRunCarriesTheSameTexts()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-rt2");
        foreach (var code in Codes)
        {
            var item = await R15h.ListItemAsync(w.X.AdminA, code);
            var run = await R9Calc.OkAsync(await w.X.AdminA.GetAsync($"{V1}/reports/compliance/{code}?siteId={w.X.South}&from=2027-01-01&to=2027-01-31"), "run " + code);
            var formula = R9Calc.S(run, "formulaText");
            Assert.False(string.IsNullOrWhiteSpace(formula), $"{code} run formulaText: {run.ToJsonString()[..Math.Min(300, run.ToJsonString().Length)]}");
            Assert.Equal(R9Calc.S(item, "formulaText"), formula);
            Assert.Equal("1", R9Calc.S(run, "definitionVersion"));
        }
    }

    [Fact] // FX16-32-AC1 (red first): the CSV of the signatures report and of the failed signings report opens with "Formula: " and the list item's text
    public async Task FX16_32_AC1_GivenPackOn_WhenExported_ThenPreambleStartsWithFormula()
    {
        var w = await R15c.WorldAsync(fx, "r16-r5-rt3");
        foreach (var code in new[] { "regulated_records.signatures_by_signer", "regulated_records.failed_signings" })
        {
            var formula = R9Calc.S(await R15h.ListItemAsync(w.X.AdminA, code), "formulaText");
            var csv = await w.X.AdminA.GetAsync($"{V1}/reports/{code}/export.csv?siteId={w.X.South}&from=2027-01-01&to=2027-01-31");
            var text = await csv.Content.ReadAsStringAsync();
            Assert.True(csv.IsSuccessStatusCode, $"{code} export: {(int)csv.StatusCode} {text}");
            var first = text.TrimStart('﻿').Split('\n')[0].Trim('\r', '"');
            Assert.StartsWith("Formula: ", first, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(formula), code + " list formula");
            Assert.Contains(formula!, text, StringComparison.Ordinal);
        }
    }

    [Fact] // FX16-32-AC1 (isolation): Bravo's administrator with the pack on lists the same eight texts (content is platform data) and no Alpha row appears in a run
    public async Task FX16_32_AC1_GivenTwoOrganizations_WhenListed_ThenSameTextsAndNoForeignRows()
    {
        var a = await R15c.WorldAsync(fx, "r16-r5-rt4");
        var b = await R15c.WorldAsync(fx, "r16-r5-rt4b");
        foreach (var code in Codes)
        {
            var ia = await R15h.ListItemAsync(a.X.AdminA, code);
            var ib = await R15h.ListItemAsync(b.X.AdminA, code);
            Assert.Equal(R9Calc.S(ia, "formulaText"), R9Calc.S(ib, "formulaText"));
            Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(ib, "formulaText")), code + " formula for Bravo");
        }

        var run = await b.X.AdminA.GetAsync($"{V1}/reports/compliance/regulated_records.signers?siteId={b.X.South}");
        var body = await run.Content.ReadAsStringAsync();
        foreach (var id in new[] { a.Dana.Id, a.Rosalie.Id }) Assert.DoesNotContain(id.ToString(), body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // FX16-32-AC3 (pin once 1.0.5 ships): the shipped file loads (loaded or unchanged) as 1.0.5; the same version with an edited formula text is refused pack_content_changed_in_place and the stored hash stays
    public async Task FX16_32_AC3_GivenShipped105_WhenReloadedWithOtherBytes_ThenRefusedInPlace()
    {
        var packId = await R15.RrLoadedAsync(fx);
        Assert.NotEqual(Guid.Empty, packId);
        var file = Path.Combine(R15.ShippedRrFolder, "regulated_records.pack.json");
        var root = (JsonNode.Parse(await File.ReadAllTextAsync(file)) as JsonObject)!;
        Assert.Equal("1.0.5", (string?)root["content"]?["version"]);
        var id = await R12Pack.ContentVersionIdAsync(fx, "regulated_records", "1.0.5");
        Assert.NotEqual(Guid.Empty, id);

        var defs = (root["content"]!["report_definitions"] as JsonArray)!.OfType<JsonObject>().ToList();
        defs[0]["formula_text"] = (string?)defs[0]["formula_text"] + " (edited in place by QA)";
        var outcome = await F13.LoadTextAsync("regulated_records", root.ToJsonString());
        Assert.True(outcome.Outcome == PackFileOutcome.Refused, "1.0.5 with other bytes is refused: " + R12Pack.Show(outcome));
        Assert.Equal(R12Pack.ChangedInPlace, outcome.Code);
        Assert.Equal(id, await R12Pack.ContentVersionIdAsync(fx, "regulated_records", "1.0.5"));
    }
}
