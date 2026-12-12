using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13b.HR1;
using static Wrenchwell.Tests.Integration.Run13b.HR2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13b;

/// <summary>
/// Run 13b R2, the impairment board and history (HCF-28), red first: GET /healthcare/impairments/board (open and restored) and /history
/// (closed) answer {items} with the source columns (camelCase: id or recordId, number, site, building, system, startAt, elapsedMinutes, status,
/// overLimit, internalLimitPassed, response, noResponseRecorded, restoredAt, closedAt, signedBy, late) computed at read; filters siteId,
/// buildingId (the location subtree), systemAssetId, from, to (start_at date range, site-local), overLimit, noResponse; an invalid range is
/// 422; the export goes through the existing catalog export (healthcare.export required, no formula-leading cell, audited); a site with the pack
/// off or outside the caller's sites yields no rows in the same shape as an unknown site.
/// </summary>
public sealed class HealthcareR2BoardTests(TestDatabase fx)
{
    [Fact] // HCF-28-AC1: A open from 08:00, B open and over, C closed and signed; at 19:00 the board lists A and B (not C), A 660 minutes over, each with its response state; C is in the history with duration, response and signed_by
    public async Task HCF28_AC1_GivenOpenOverAndClosed_WhenBoardRead_ThenOpenOnBoardClosedInHistory()
    {
        var i = await ImpWorldAsync(fx, "28a1", At(6, 15, 5));
        var sysB = await SystemAsync(fx, i.W, i.Level3, "SP-E3B");
        var sysC = await SystemAsync(fx, i.W, i.Level3, "SP-E3C");
        var c = await RestoredAsync(fx, i, At(6, 15, 6), At(6, 15, 7), open: OpenBody(i, At(6, 15, 6), asset: sysC));
        Now = At(6, 15, 7, 10);
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, i.Ravi, c, 1), "Ravi verifies C");
        Now = At(6, 15, 7, 15);
        var b = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 7, 10), asset: sysB));
        await R9Calc.OkAsync(await RespondAsync(i.Dana.Client, b, ResponseBody(Evacuated, i.Ravi.Id, i.Dana.Id, At(6, 15, 7, 14))), "B is evacuated");
        Now = At(6, 15, 8, 2);
        var a = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));

        Now = At(6, 15, 19);
        var board = await RowsAsync(i.Ravi.Client, Query(Board, i.Site));
        var ra = RowOf(board, a);
        var rb = RowOf(board, b);
        Assert.NotNull(ra);
        Assert.NotNull(rb);
        Assert.Null(RowOf(board, c));
        Assert.Equal("660", R9Calc.S(ra, "elapsedMinutes"));
        Assert.Equal("true", R9Calc.S(ra, "overLimit"));
        Assert.Equal("true", R9Calc.S(ra, "noResponseRecorded"));
        Assert.Equal(((long)(At(6, 15, 19) - At(6, 15, 7, 10)).TotalMinutes).ToString(System.Globalization.CultureInfo.InvariantCulture), R9Calc.S(rb, "elapsedMinutes"));
        Assert.Equal(Evacuated, R9Calc.S(rb, "response"));
        Assert.Equal("false", R9Calc.S(rb, "noResponseRecorded"));

        var history = await RowsAsync(i.Ravi.Client, Query(History, i.Site));
        var rc = RowOf(history, c);
        Assert.NotNull(rc);
        Assert.Null(RowOf(history, a));
        Assert.Equal("60", R9Calc.S(rc, "elapsedMinutes"));
        Assert.False(string.IsNullOrEmpty(R9Calc.S(rc, "signedBy")), "the history names who signed: " + rc!.ToJsonString());
        Assert.Equal(NotRequired, R9Calc.S(rc, "response"));
        NoClaim(board.Select(r => r.ToJsonString()).Aggregate(string.Empty, string.Concat) + rc.ToJsonString(), "the board and history rows");
    }

    [Fact] // HCF-28-AC2: twelve records across North and South, East Wing and Tower, SP-E3 and others: site + building + system + June range + over limit + no response lists exactly the matching ones; an inverted range is 422
    public async Task HCF28_AC2_GivenTwelveRecords_WhenAllFilters_ThenExactlyMatchingAnd422OnBadRange()
    {
        var i = await ImpWorldAsync(fx, "28a2", At(5, 31, 7), alsoPlant2: true);
        var w = i.W;
        var tower = await fx.LocationAsync(w.Org, w.Plant1, "Tower " + Hex(4));
        var towerFloor = await fx.LocationAsync(w.Org, tower, "Tower level 2 " + Hex(4));
        var spt1 = await SystemAsync(fx, w, towerFloor, "SP-T1");
        var spe4 = await SystemAsync(fx, w, i.Level3, "SP-E4");
        var southBuilding = await fx.LocationAsync(w.Org, w.Plant2, "South Wing " + Hex(4));
        var southSystem = await SystemAsync(fx, w, southBuilding, "SP-S1");

        async Task<Guid> OpenAt(DateTimeOffset start, Guid? asset = null, Guid? location = null, Guid? site = null)
        {
            Now = start.AddMinutes(2);
            return await OpenOkAsync(i.Admin, OpenBody(i, start, asset: asset ?? i.Sprinkler, location: location ?? i.Level3, site: site), "open at " + Iso(start));
        }

        var r11 = await OpenAt(At(5, 31, 8)); // out of range (before June)
        var r1 = await OpenAt(At(6, 2, 8)); // MATCH
        var r2 = await OpenAt(At(6, 3, 8));
        await R9Calc.OkAsync(await RespondAsync(i.Admin, r2, ResponseBody(Evacuated, i.Ravi.Id, i.Dana.Id, At(6, 3, 8, 5))), "r2 has a response");
        var r3 = await OpenAt(At(6, 4, 8));
        Now = At(6, 4, 9, 2);
        await R9Calc.OkAsync(await RestoreAsync(i.Admin, r3, RestoreBody(At(6, 4, 9))), "r3 restored within the limit");
        var r5 = await OpenAt(At(6, 5, 8)); // MATCH
        var r6 = await OpenAt(At(6, 6, 8), spt1, towerFloor); // Tower
        var r7 = await OpenAt(At(6, 7, 8), i.Sprinkler, towerFloor); // Tower location
        var r8 = await OpenAt(At(6, 8, 8), spe4); // another system
        var r9 = await OpenAt(At(6, 9, 8), southSystem, southBuilding, w.Plant2); // South
        var r10 = await OpenAt(At(6, 10, 8), southSystem, southBuilding, w.Plant2); // South
        var r12 = await OpenAt(At(6, 16, 8)); // MATCH once restored over the limit
        Now = At(6, 16, 20, 2);
        await R9Calc.OkAsync(await RestoreAsync(i.Admin, r12, RestoreBody(At(6, 16, 20))), "r12 restored over the limit");
        var r4 = await OpenAt(At(7, 1, 8)); // out of range (July)

        Now = At(7, 2, 12);
        var all = await RowsAsync(i.Admin, Query(Board));
        foreach (var r in new[] { r1, r2, r3, r4, r5, r6, r7, r8, r9, r10, r11, r12 }) Assert.NotNull(RowOf(all, r));
        var rows = await RowsAsync(i.Admin, Query(Board, w.Plant1, i.EastWing, i.Sprinkler, Dy(6, 1), Dy(6, 30), overLimit: true, noResponse: true));
        var got = rows.Select(r => Guid.Parse(R9Calc.S(r, "id") ?? R9Calc.S(r, "recordId")!)).ToHashSet();
        Assert.Equal(new HashSet<Guid> { r1, r5, r12 }, got);
        var independent = await fx.CountAsync(w.Org, """
            SELECT count(*) FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id
            WHERE t.code = @t AND r.status IN ('open', 'restored') AND r.org_id = @o AND r.asset_id = @a AND r.location_node_id = @l
              AND r.occurred_at >= @f AND r.occurred_at < @to AND NOT EXISTS (SELECT 1 FROM app.pack_record_entry e WHERE e.pack_record_id = r.id AND e.entry_kind = 'response')
              AND coalesce((r.fields->>'over_limit')::boolean, r.occurred_at < @now - make_interval(hours => @h)) = true
            """, ("t", ImpType), ("o", w.Org), ("a", i.Sprinkler), ("l", i.Level3), ("f", At(6, 1, 0).UtcDateTime), ("to", At(7, 1, 0).UtcDateTime), ("now", Now.UtcDateTime), ("h", LimitHours()));
        Assert.Equal(independent, got.Count);

        await R9Calc.RefusedAsync(await i.Admin.GetAsync(Query(Board, w.Plant1, from: Dy(6, 30), to: Dy(6, 1))), 422, null, null, "an inverted date range");
        await R9Calc.RefusedAsync(await i.Admin.GetAsync(Query(Board, w.Plant1, from: "not-a-date")), 422, null, null, "a malformed date");
    }

    [Fact] // HCF-28-AC3: Ravi (healthcare.export) exports the last 365 days of history through the export service: an audit row names him, no cell starts with a formula character; an auditor with healthcare.view only is refused 403
    public async Task HCF28_AC3_GivenExportRight_WhenHistoryExported_ThenSanitizedAndLogged()
    {
        var i = await ImpWorldAsync(fx, "28a3", At(6, 15, 5));
        var c = await RestoredAsync(fx, i, At(6, 15, 6), At(6, 15, 7),
            open: OpenBody(i, At(6, 15, 6), reason: "=HYPERLINK(\"http://example.invalid\") valve shut", noAsset: true, systemLabel: "=SUM(A1:A2) riser"));
        Now = At(6, 15, 7, 10);
        await R9Calc.OkAsync(await R3Sig.SignAsync(fx, i.Ravi, c, 1), "Ravi verifies");
        var auditor = await VerbPersonAsync(fx, i, "Auditor", i.Site, "healthcare.view", "reports.view", "reports.export", "pack_records.view");

        Now = At(6, 16, 9);
        var seq = await R12Rec.SeqAsync(fx, i.Org);
        var path = $"{Reports}/{HistoryReport}/export.csv?siteId={i.Site}&from={Dy(6, 16, -1)}&to={Dy(6, 16)}";
        var res = await i.Ravi.Client.GetAsync(path);
        var csv = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"Ravi exports: {(int)res.StatusCode} {csv}");
        Assert.Contains("riser", csv, StringComparison.Ordinal);
        foreach (var cell in csv.Split('\n').SelectMany(l => l.Split(',')).Select(x => x.Trim().Trim('"')))
            Assert.False(cell.Length > 1 && "=+-@".Contains(cell[0], StringComparison.Ordinal) && !char.IsDigit(cell[1]), "no formula-leading cell: " + cell);
        Assert.True(await fx.CountAsync(i.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND actor_id = @u AND action LIKE '%export%'", ("s", seq), ("u", i.Ravi.Id)) >= 1,
            "the export is audited naming Ravi");
        await R9Calc.RefusedAsync(await auditor.Client.GetAsync(path), 403, null, null, "the auditor without healthcare.export exports");
    }

    [Fact] // HCF-28-AC4 (negative): pack off at South and Ravi scoped to North: the board for South has no rows and the same answer as an unknown site; the report run for the pack-off site answers 404 as an unknown report
    public async Task HCF28_AC4_GivenPackOffSiteAndScopedCaller_WhenRead_ThenEmptyAsUnknown()
    {
        var i = await ImpWorldAsync(fx, "28a4");
        Now = At(6, 15, 8, 2);
        _ = await OpenOkAsync(i.Dana.Client, OpenBody(i, At(6, 15, 8)));
        Now = At(6, 15, 9);
        var south = await i.Ravi.Client.GetAsync(Query(Board, i.W.Plant2));
        var unknown = await i.Ravi.Client.GetAsync(Query(Board, Guid.CreateVersion7()));
        Assert.Equal(unknown.StatusCode, south.StatusCode);
        var southText = await south.Content.ReadAsStringAsync();
        if (south.IsSuccessStatusCode) Assert.Empty(R9Calc.Items(System.Text.Json.Nodes.JsonNode.Parse(southText)!["items"]));
        Assert.DoesNotContain("Main", southText, StringComparison.Ordinal);
        Assert.Equal(await NotFoundAsync(await i.Admin.GetAsync(ReportPath("qa_no_such_report_" + Hex(4), i.W.Plant2)), "an unknown report"),
            await NotFoundAsync(await i.Admin.GetAsync(ReportPath(BoardReport, i.W.Plant2)), "the board report at the pack-off site"));
        Assert.Single(await RowsAsync(i.Ravi.Client, Query(Board, i.Site))); // control: the North row is served
    }
}
