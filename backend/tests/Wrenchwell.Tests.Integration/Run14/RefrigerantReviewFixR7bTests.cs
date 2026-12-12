using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R7;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R7 review fixes b (QA H32 brief to H30, red first against d87c5d92; the Orchestrator's R7 review findings FXR7-1 to FXR7-6). Test code
/// only. Disclosed set-up SQL (never asserted): FXR7-2 moves the accepted row's date before the site's method takes effect (superuser, without
/// triggers: the row is otherwise immutable); FXR7-3 copies one appliance 510 times at Plant 2 (tags AAA-..., sorting before every other tag);
/// FXR7-6 copies one staged row 1000 or 1001 times. Calculation integrity, report completeness and the import path are the classes under test.
/// </summary>
public sealed class RefrigerantReviewFixR7bTests(TestDatabase fx)
{
    // ------------------------------------------------------------------------------------------- shared

    private static string Rolling => R14R2.Rolling;

    /// <summary>The rate of the latest current (not superseded, not voided) rolling run of the appliance's series.</summary>
    private async Task<string> LatestRateAsync(Guid org, Guid appliance) =>
        (await RunsAsync(fx, org, appliance)).Select(Cells).Where(c => c[0] == Rolling && c[6] == "true" && c[7] != "true").Select(c => c[4]).LastOrDefault() ?? "none";

    private static Dictionary<string, object?> Late(LW l, Guid appliance, string lb, DateOnly on)
    {
        var b = AddBody(appliance, l.Type, lb, T(on, 10), lateReason: "Paper log found after the fact (QA)");
        return b;
    }

    private async Task<R2Pack.Person> SamAsync(LW l) =>
        await WithVerbsAsync(fx, l.W, "SamR", [l.W.Plant1, l.W.Plant2], "refrigerant.view", "refrigerant.create", AcceptVerb, "refrigerant.import", "imports.view", "imports.create");

    // ------------------------------------------------------------------------------------------- FXR7-1

    [Fact] // FXR7-1 (calculation integrity, concurrency): a late run committed while the worker recomputes the series (after it read the later runs, before Done) is still counted: after the worker settles, the newest rolling result of each appliance equals that of a twin posted in order; looped to show the window
    public async Task FXR7_1_GivenLateRunDuringRecompute_WhenSettled_ThenRestatedAsInOrder()
    {
        var l = await LeakWorldAsync(fx, "7fx71", method: "rolling_average");
        var pairs = new List<(Guid Target, Guid Twin)>();
        for (var i = 0; i < 10; i++)
        {
            var target = await LeakApplianceAsync(fx, l.W, $"RACE{i} circuit");
            var twin = await LeakApplianceAsync(fx, l.W, $"TWIN{i} circuit");
            foreach (var (d, lb) in new[] { (Date(2, 1), "2.0000"), (Date(2, 10), "3.0000"), (Date(2, 15), "4.0000"), (Date(2, 20), "5.0000"), (Date(3, 1), "6.0000") })
                await AddOkAsync(l, d, lb, appliance: twin);
            foreach (var (d, lb) in new[] { (Date(2, 1), "2.0000"), (Date(2, 20), "5.0000"), (Date(3, 1), "6.0000") })
                await AddOkAsync(l, d, lb, appliance: target);
            Now = T(Date(3, 2), 9);
            await R12Rec.CreatedAsync(await PostAsync(l.Dana, Late(l, target, "3.0000", Date(2, 10))), "the first late entry (queues the recompute)");
            // the race: the worker recomputes the series while a second late entry of the same series commits
            var worker = Task.Run(() => R9Calc.RecomputeAsync(l.Org));
            var post = PostAsync(l.Dana, Late(l, target, "4.0000", Date(2, 15)));
            await Task.WhenAll(worker, post);
            Assert.Equal(HttpStatusCode.Created, (await post).StatusCode);
            pairs.Add((target, twin));
        }

        for (var k = 0; k < 3; k++) await R9Calc.RecomputeAsync(l.Org); // settle: every pending request is done
        var lost = new List<string>();
        foreach (var (t, w) in pairs)
        {
            var (rt, rw) = (await LatestRateAsync(l.Org, t), await LatestRateAsync(l.Org, w));
            if (rt != rw) lost.Add($"{t}: {rt} vs twin {rw}");
        }

        Assert.True(lost.Count == 0, $"FXR7-1: a late run committed inside the recompute window was never restated ({lost.Count} of {pairs.Count}): {string.Join("; ", lost)}");
        Assert.Equal(0L, await fx.CountAsync(l.Org, "SELECT count(*) FROM app.calc_recompute_request WHERE state = 'pending'"));
    }

    // ------------------------------------------------------------------------------------------- FXR7-2

    [Fact] // FXR7-2: an accepted imported row with no calc run whose method no longer resolves on its date: the job does NOT mark its request done silently; it stays pending or fails visibly (failed state, last_error or calculations.recompute.failed)
    public async Task FXR7_2_GivenAcceptedRowWithoutMethod_WhenRecomputed_ThenNotSilentlyDone()
    {
        var l = await LeakWorldAsync(fx, "7fx72", charge: "120.000");
        var sam = await SamAsync(l);
        Now = T(Date(10, 1), 9);
        await CommittedAsync(l.Dana, HistoryCsv((await TagAsync(fx, l.Org, l.A), Date(3, 10), 6, 0, "R-404A", "leak_service", "invoice 77")));
        var row = RowId((await StagedAsync(fx, l.Org, l.A)).Single());
        await R9Calc.OkAsync(await AcceptAsync(sam.Client, row), "a second person accepts");
        // set-up (disclosed): the row's date moves before the site's method took effect (B), so the method no longer resolves for it
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.imported_history_row SET occurred_on = @d WHERE id = @r", ("d", B.AddDays(-30)), ("r", row));
        var request = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT recompute_request_id::text FROM app.imported_history_row WHERE id = @r", ("r", row)));
        var seq = await R12Rec.SeqAsync(fx, l.Org);
        await R9Calc.RecomputeAsync(l.Org);
        var state = await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT state || '|' || coalesce(last_error, '') FROM app.calc_recompute_request WHERE id = @q::uuid", ("q", request)));
        var failedAudit = await fx.CountAsync(l.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action = 'calculations.recompute.failed'", ("s", seq));
        Assert.False(state.StartsWith("done|", StringComparison.Ordinal), $"FXR7-2: the request of an accepted row that cannot be counted is not silently done: {state}");
        Assert.True(state.StartsWith("pending|", StringComparison.Ordinal) || state.StartsWith("failed|", StringComparison.Ordinal) && (state.Length > 7 || failedAudit > 0), $"pending or a visible failure: {state}, failed audits {failedAudit}");
        Assert.Equal("null", await fx.AsAppAsync(l.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(calc_run_id::text, 'null') FROM app.imported_history_row WHERE id = @r", ("r", row))));
    }

    // ------------------------------------------------------------------------------------------- FXR7-3

    /// <summary>Set-up SQL (disclosed): <paramref name="n"/> copies of the appliance <paramref name="template"/> (same class, location, parent) with tags AAA-0001..., created a year earlier.</summary>
    private Task BulkAppliancesAsync(Guid template, int n) =>
        fx.SuperExecWithoutTriggersAsync($$"""
            DO $$
            DECLARE cols text; sel text;
            BEGIN
              SELECT string_agg(quote_ident(column_name), ', ' ORDER BY ordinal_position), string_agg('a.' || quote_ident(column_name), ', ' ORDER BY ordinal_position)
                INTO cols, sel
                FROM information_schema.columns
               WHERE table_schema = 'app' AND table_name = 'asset' AND is_generated = 'NEVER' AND generation_expression IS NULL
                 AND column_name NOT IN ('id', 'tag', 'name', 'short_code', 'serial_number', 'external_key', 'created_at', 'updated_at', 'row_version');
              EXECUTE format('INSERT INTO app.asset (id, tag, name, short_code, serial_number, external_key, created_at, updated_at, row_version, %s)
                              SELECT uuidv7(), ''AAA-'' || lpad(g::text, 4, ''0''), ''AAA bulk circuit '' || g, ''AQ'' || substr(md5(random()::text), 1, 10) || g, NULL, NULL,
                                     now() - interval ''365 days'', now() - interval ''365 days'', 1, %s
                                FROM app.asset a CROSS JOIN generate_series(1, {{n}}) g WHERE a.id = %L', cols, sel, '{{template}}');
            END $$;
            """);

    [Theory] // FXR7-3: with 510 appliances at Plant 2 sorting first, each refrigerant report run for Plant 1 still lists the Plant 1 appliance (the site filter before any cap), and a Plant 2 run lists all 510 or sets truncated
    [InlineData(AppliancesRates)]
    [InlineData(InspectionsDue)]
    [InlineData(AdditionsByPeriod)]
    [InlineData(DataQuality)]
    public async Task FXR7_3_GivenMoreThan500Appliances_WhenReportsRun_ThenSiteFilteredBeforeCapAndTruncationShown(string report)
    {
        var l = await LeakWorldAsync(fx, "7fx73" + report.Replace("ref.", string.Empty).Replace("ref_", string.Empty)[..4], alsoPlant2: true, charge: null);
        var template = await LeakApplianceAsync(fx, l.W, "BULK template circuit", site: l.W.Plant2);
        await BulkAppliancesAsync(template, 510);
        await AddOkAsync(l, Date(3, 1), "2.0000"); // the Plant 1 appliance has an addition (additions), a result (rates) and no full charge (data quality)
        // H32 triage (disclosed alignment): the template (tag AP-..., sorting AFTER the 510 AAA- copies) gets an addition at Plant 2, so a cap applied
        // before the site's own rows would drop it from the Plant 2 additions run
        Now = T(Date(3, 1), 8); // H32 triage 2 (disclosed): the Plant 2 method starts on the site-local today (a past start date is refused), before the 11:00 addition
        await MethodOkAsync(l.W, l.W.Plant2, "annualizing", Date(3, 1));
        await AddOkAsync(l, Date(3, 1), "1.0000", appliance: template, hour: 11);
        Now = T(Date(3, 2), 9);
        var p1 = await RunOkAsync(l.Dana, report, l.W.Plant1);
        if (report != InspectionsDue) // the inspections report lists scheduled appliances only: the Plant 1 appliance has none
            Assert.True(RowsNaming(p1, l.A).Length > 0, $"FXR7-3: {report} for Plant 1 lists the Plant 1 appliance (site filter before the cap): total {p1["total"]}, truncated {p1["truncated"]}");
        var p2 = await RunOkAsync(l.Dana, report, l.W.Plant2);
        // H32 triage (disclosed alignment): the run pages its rows (default page size 50, no pageSize sent), so completeness is read on total, not
        // on the rows of the first page; truncated is the runner's flag past its own row cap (511 rows are under it)
        var total = (int?)p2["total"] ?? Rows(p2).Length;
        switch (report)
        {
            case DataQuality or AppliancesRates:
                Assert.True((bool?)p2["truncated"] == true || total >= 511, $"FXR7-3: {report} for Plant 2 (511 appliances) counts them all or sets truncated: total {total}, truncated {p2["truncated"]}");
                break;
            case AdditionsByPeriod:
                Assert.True(total >= 1, $"FXR7-3: the Plant 2 additions include the template's addition although 510 appliances sort before it: total {total}");
                break;
            default: // inspections: no bulk appliance has a live schedule; the product guarantees only an answer whose total is the rows that have data (0)
                Assert.Equal(0, total);
                break;
        }
    }

    // ------------------------------------------------------------------------------------------- FXR7-4 and FXR7-5

    private static string? RowErrorsText(List<JsonObject> rows) => string.Join("\n", rows.Select(r => r.ToJsonString()));

    [Fact] // FXR7-4: a line of 10000000000 lb (numeric(14,4) cannot hold it) is a row error with a message on pounds; the dry run and the commit with bad rows skipped both answer 200 and nothing is staged for it
    public async Task FXR7_4_GivenHugeQuantity_WhenDryRunAndCommit_ThenRowErrorNo500()
    {
        var l = await LeakWorldAsync(fx, "7fx74", charge: "120.000");
        Now = T(Date(10, 1), 9);
        var tag = await TagAsync(fx, l.Org, l.A);
        var csv = HistoryHeader + "\n" + $"{tag},{Ds(Date(3, 10))},10000000000,0,R-404A,leak_service,,huge\n" + $"{tag},{Ds(Date(3, 11))},2,0,R-404A,leak_service,,fine\n";
        var batch = await StageHistoryAsync(l.Dana, csv);
        var dry = await StepAsync(l.Dana, batch, "dry-run");
        Assert.True(dry.StatusCode == HttpStatusCode.OK, $"FXR7-4: the dry run answers 200: {(int)dry.StatusCode} {await dry.Content.ReadAsStringAsync()}");
        var errors = await R5Imports.RowsAsync(l.Dana, batch, "error");
        Assert.Single(errors);
        Assert.Contains("pounds", RowErrorsText(errors), StringComparison.OrdinalIgnoreCase);
        var commit = await R5Imports.RunAsync(l.Dana, batch, "commit", skipBadRows: true);
        Assert.True(commit.StatusCode == HttpStatusCode.OK, $"FXR7-4: the commit answers 200: {(int)commit.StatusCode} {await commit.Content.ReadAsStringAsync()}");
        Assert.Single(await StagedAsync(fx, l.Org, l.A));
    }

    [Fact] // FXR7-5: the dry run's pounds by appliance counts only the rows that are not errors: a future-dated, a bad-type, a bad-reason and a duplicate line add nothing, and a retired appliance gets no line
    public async Task FXR7_5_GivenErrorRows_WhenDryRun_ThenPoundsByApplianceCountsValidRowsOnly()
    {
        var l = await LeakWorldAsync(fx, "7fx75", charge: "120.000");
        var retired = await LeakApplianceAsync(fx, l.W, "RETIRED circuit");
        Now = T(Date(10, 1), 9);
        var tag = await TagAsync(fx, l.Org, l.A);
        var retiredTag = await TagAsync(fx, l.Org, retired);
        await CommittedAsync(l.Dana, HistoryCsv((tag, Date(2, 1), 3, 0, "R-404A", "leak_service", "earlier file")));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.asset SET status = 'retired', retired_at = now() WHERE id = @a", ("a", retired)); // set-up (disclosed)
        var csv = HistoryHeader + "\n"
                  + $"{tag},{Ds(Date(3, 10))},2,0,R-404A,leak_service,,valid\n"
                  + $"{tag},{Ds(Date(12, 30))},5,0,R-404A,leak_service,,future\n"
                  + $"{tag},{Ds(Date(3, 12))},7,0,,leak_service,,no type\n"
                  + $"{tag},{Ds(Date(3, 13))},11,0,R-404A,not_a_reason,,bad reason\n"
                  + $"{tag},{Ds(Date(2, 1))},3,0,R-404A,leak_service,,earlier file\n"
                  + $"{retiredTag},{Ds(Date(3, 14))},13,0,R-404A,leak_service,,retired\n";
        var batch = await StageHistoryAsync(l.Dana, csv);
        var dry = await R9Calc.OkAsync(await StepAsync(l.Dana, batch, "dry-run"), "the dry run");
        var text = dry.ToJsonString();
        var m = Regex.Match(text, $@"Pounds by appliance: {Regex.Escape(tag)} ([0-9.]+) lb in this file");
        Assert.True(m.Success, $"the comparison line of {tag}: {text[..Math.Min(800, text.Length)]}");
        Assert.Equal("2", decimal.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture).ToString("0.####", CultureInfo.InvariantCulture));
        Assert.DoesNotMatch(new Regex($@"Pounds by appliance: {Regex.Escape(retiredTag)} "), text);
    }

    // ------------------------------------------------------------------------------------------- FXR7-6

    /// <summary>Set-up SQL (disclosed): <paramref name="n"/> copies of the staged row <paramref name="template"/> (pending, a year earlier), each with its own row number and hash.</summary>
    private Task BulkRowsAsync(Guid template, int n, int offset) =>
        fx.SuperExecWithoutTriggersAsync($$"""
            DO $$
            DECLARE cols text; sel text;
            BEGIN
              SELECT string_agg(quote_ident(column_name), ', ' ORDER BY ordinal_position), string_agg('r.' || quote_ident(column_name), ', ' ORDER BY ordinal_position)
                INTO cols, sel
                FROM information_schema.columns
               WHERE table_schema = 'app' AND table_name = 'imported_history_row' AND is_generated = 'NEVER' AND generation_expression IS NULL
                 AND column_name NOT IN ('id', 'row_no', 'row_hash', 'occurred_on');
              EXECUTE format('INSERT INTO app.imported_history_row (id, row_no, row_hash, occurred_on, %s)
                              SELECT uuidv7(), {{offset}} + g, encode(sha256((''{{template}}'' || g)::bytea), ''hex''), r.occurred_on - 300, %s
                                FROM app.imported_history_row r CROSS JOIN generate_series(1, {{n}}) g WHERE r.id = %L', cols, sel, '{{template}}');
            END $$;
            """);

    [Fact] // FXR7-6: ImportedHistoryService.ListAsync: 1000 older rows at Plant 2 where the pack is then switched off do not push the Plant 1 row out (the inactive-site filter before the 1000 cap); with more than 1000 visible rows the answer says it is truncated
    public async Task FXR7_6_GivenManyRowsAtInactiveSite_WhenListed_ThenFilterBeforeCapAndTruncation()
    {
        var l = await LeakWorldAsync(fx, "7fx76", alsoPlant2: true, charge: "120.000");
        var p2 = await LeakApplianceAsync(fx, l.W, "P2HIST circuit", site: l.W.Plant2);
        Now = T(Date(10, 1), 9);
        await CommittedAsync(l.Dana, HistoryCsv((await TagAsync(fx, l.Org, p2), Date(3, 1), 1, 0, "R-404A", "leak_service", "plant 2 template")));
        await CommittedAsync(l.Dana, HistoryCsv((await TagAsync(fx, l.Org, l.A), Date(3, 2), 2, 0, "R-404A", "leak_service", "plant 1 row")));
        var p1Row = RowId((await StagedAsync(fx, l.Org, l.A)).Single());
        await BulkRowsAsync(RowId((await StagedAsync(fx, l.Org, p2)).Single()), 1000, 1000);
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(l.Dana, l.W.PackId, "off", l.W.Plant2, "Plant 2 leaves the program (QA)", Confirmations(HvacRoot())), "the pack off at Plant 2");
        // the route answers an array as built (the endpoint comment names {items, truncated}); read as text and as either shape
        var listed = await l.Dana.GetAsync(ImportedHistory);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.True((await listed.Content.ReadAsStringAsync()).Contains(p1Row.ToString(), StringComparison.OrdinalIgnoreCase),
            "FXR7-6: the Plant 1 row is listed although 1000 earlier rows sit at Plant 2 where the pack is off (the site filter before the cap)");
        await BulkRowsAsync(p1Row, 1000, 5000);
        var many = await l.Dana.GetAsync(ImportedHistory);
        var node = JsonNode.Parse(await many.Content.ReadAsStringAsync());
        Assert.True(node is JsonObject o && (bool?)o["truncated"] == true,
            $"FXR7-6: more than 1000 visible rows: the answer says truncated (an object with truncated true), got {(node is JsonArray a ? $"an array of {a.Count}" : node?.ToJsonString()[..Math.Min(200, node.ToJsonString().Length)])}");
    }
}
