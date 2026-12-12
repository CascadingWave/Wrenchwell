using System.Globalization;
using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run14.R14R5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R5, REF-55 (red first, PARTIAL; RR7, RR11, RR12; spec 3.6, 4, 5): the person-run chronic-leaker batch for a closed calendar year.
/// Scenario mapping (V1): the entries' 2027 is Y (the year of the additions), the batch runs on 3 Jan Y+1; RC-301 is the leak world's appliance.
/// QA seams beyond the R14R5 header: (C1) the results are app.calc_run rows of calculation_name chronic_leaker_annual (shadow
/// chronic_leaker_annual_shadow) whose series_key is 'appliance:&lt;id&gt;' (RC3; the bare id is accepted too, SA-38) and inputs->>'year' the year;
/// results state, state_reason, percent_exact, flagged; emitted_events carries chronic_leaker_flagged. (C2) The parameter sets
/// refrigerant.84_106.chronic_leaker and refrigerant.82_157.chronic_leaker are DRAFT sets materialized at switch-on and approved by Ines
/// (R14R2.ApproveSetsAsync). (C3) The restatement of AC4 is a superseding run written when a PERSON reruns the batch after R3's recompute
/// (F1352: no job writes a regulated record or starts a regulated clock); the old run stays readable. (C4) The batch service is found by name
/// (ChronicLeakerBatchService.RunAsync, ids [site]) for the non-person refusals.
/// </summary>
public sealed class RefrigerantR5Ref55Tests(TestDatabase fx)
{
    private static int Y => Date(1, 1).Year;

    private static DateTimeOffset RunDay => T(Date(1, 3, 1), 9);

    private async Task<(LW L, R2Pack.Person Marcus)> ChronicWorldAsync(string key, bool approveChronic = true, bool with82 = false, bool alsoPlant2 = false)
    {
        var codes = new List<string> { SetCode("84_106", Comfort, "annualizing"), SeasonalSet };
        if (with82) codes.Add(SetCode("82_157", Comfort, "annualizing"));
        // F1433 extended (Developer decision, disclosed set-up, never asserted): the second person approves the chronic set AND its shadow set, so a
        // record run and a preview can be stored; only the organization the AC needs on a draft set keeps both unapproved (approveChronic false)
        if (approveChronic) codes.AddRange([ChronicReport84Set, ChronicReport84Set + "_shadow"]);
        if (approveChronic && with82) codes.AddRange([ChronicReport82Set, ChronicReport82Set + "_shadow"]);
        var l = await LeakWorldAsync(fx, "55" + key, approve: [.. codes], alsoPlant2: alsoPlant2);
        return (l, await CoordAsync(fx, l, "MarcusB", release: false));
    }

    /// <summary>"id|state|state_reason|percent_exact|flagged|emitted events|superseded" of the chronic runs (C1) of the appliance for the year, oldest first.</summary>
    private Task<List<string>> ChronicRunsAsync(Guid org, Guid appliance, int year, string calc = ChronicCalc) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT r.id::text, coalesce(r.results->>'state', ''), coalesce(r.results->>'state_reason', ''), coalesce(r.results->>'percent_exact', ''),
                   coalesce(r.results->>'flagged', ''), coalesce(array_to_string(r.emitted_events, ','), ''),
                   (EXISTS (SELECT 1 FROM app.calc_run s WHERE s.org_id = r.org_id AND s.supersedes_run_id = r.id))::text
            FROM app.calc_run r WHERE r.calculation_name = @n AND r.series_key IN (@k1, @k2) AND coalesce(r.inputs->>'year', '') = @y ORDER BY r.created_at, r.id
            """, ("n", calc), ("k1", "appliance:" + appliance), ("k2", appliance.ToString()), ("y", year.ToString(CultureInfo.InvariantCulture))));

    private async Task<string[]> CurrentChronicAsync(Guid org, Guid appliance, int year)
    {
        var rows = (await ChronicRunsAsync(org, appliance, year)).Select(r => r.Split('|')).Where(p => p[6] == "false").ToList();
        Assert.True(rows.Count == 1, $"C1: one current {ChronicCalc} run of {appliance} for {year}, found {rows.Count}");
        return rows[0];
    }

    private Task<long> ChronicClocksAsync(Guid org) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_clock k JOIN app.clock_template t ON t.org_id = k.org_id AND t.id = k.clock_template_id WHERE t.code LIKE 'ref8%.chronic_report'");

    private static async Task RunOkAsync(ApiClient c, Guid site, int year, string what = "the batch") =>
        await R9Calc.OkAsync(await ChronicRunAsync(c, site, year), what);

    [Fact] // REF-55-AC1: RC-301 (100 lb, 84.106, set approved), 70 lb on 10 Feb and 60 lb on 14 Sep of 2027; Marcus runs the 2027 batch on 2028-01-03: flagged (130 percent), chronic_leaker_flagged emitted, a statement draft with one review task and the ref84.chronic_report clock (start 2027-12-31, due 2028-03-01), calculations.chronicleaker.batch_run written
    public async Task REF55_AC1_Given130PercentYear_WhenBatchRun_ThenFlaggedStatementAndMarchClock()
    {
        var (l, marcus) = await ChronicWorldAsync("a1");
        await AddOkAsync(l, Date(2, 10), "70.0000");
        await AddOkAsync(l, Date(9, 14), "60.0000");
        Now = RunDay;
        await RunOkAsync(marcus.Client, l.W.Plant1, Y);
        var run = await CurrentChronicAsync(l.Org, l.A, Y);
        Assert.Equal("flagged", run[1]);
        Assert.Equal(130m, decimal.Parse(run[3], CultureInfo.InvariantCulture));
        Assert.Contains(ChronicFlaggedEvent, run[5], StringComparison.Ordinal);
        var row = (await ChronicRowsAsync(marcus.Client, l.W.Plant1, Y)).FirstOrDefault(r => R9Calc.G(r, "applianceId") == l.A);
        Assert.True(row is not null, "the list answers the appliance's row");
        Assert.Equal("flagged", R9Calc.S(row, "state"));
        var statements = await RecRowsAsync(fx, l.Org, StatementType, l.A);
        var st = Assert.Single(statements).Split('|');
        Assert.Equal($"chronic:{l.A:D}:{Y}", st[1]);
        Assert.Equal("draft", st[3]);
        var clock = await ChainClockAsync(fx, l.Org, Guid.Parse(st[0]), ChronicReport);
        Assert.Equal([Ds(Date(12, 31)), Ds(Date(3, 1, 1)), "running"], [clock.Start, clock.Due, clock.Status]);
        Assert.Equal(1L, await ReviewTasksAsync(fx, l.Org, ChronicReport));
        Assert.Equal(1L, await AuditAsync(fx, l.Org, ChronicBatchRun));
    }

    [Fact] // REF-55-AC2: RC-302 80 lb + 100 lb flagged (exactly 125, gte); RC-303 80 lb + 99.999 lb not_flagged (percent_exact 124.99875); RC-304 14.999 lb not_required; RC-305 15.000 lb + 20 lb flagged; an 82.157 appliance of 49.9 lb not_required (minimum 50 from the set)
    public async Task REF55_AC2_GivenBoundaries_WhenBatchRun_ThenExactStates()
    {
        var (l, marcus) = await ChronicWorldAsync("a2", with82: true);
        var rc302 = await OtherApplianceAsync(fx, l, "RC-302 circuit", charge: "80.000");
        var rc303 = await OtherApplianceAsync(fx, l, "RC-303 circuit", charge: "80.000");
        var rc304 = await OtherApplianceAsync(fx, l, "RC-304 circuit", charge: "14.999");
        var rc305 = await OtherApplianceAsync(fx, l, "RC-305 circuit", charge: "15.000");
        var rc82 = await OtherApplianceAsync(fx, l, "RC-82 circuit", ruleSet: "rule_82_157", charge: "49.900");
        await AddOkAsync(l, Date(4, 1), "100.0000", appliance: rc302);
        await AddOkAsync(l, Date(4, 2), "99.9990", appliance: rc303);
        await AddOkAsync(l, Date(4, 3), "5.0000", appliance: rc304);
        await AddOkAsync(l, Date(4, 4), "20.0000", appliance: rc305);
        await AddOkAsync(l, Date(4, 5), "30.0000", appliance: rc82);
        Now = RunDay;
        await RunOkAsync(marcus.Client, l.W.Plant1, Y);
        Assert.Equal("flagged", (await CurrentChronicAsync(l.Org, rc302, Y))[1]);
        var r303 = await CurrentChronicAsync(l.Org, rc303, Y);
        Assert.Equal("not_flagged", r303[1]);
        Assert.Equal(124.99875m, decimal.Parse(r303[3], CultureInfo.InvariantCulture));
        Assert.Equal("not_required", (await CurrentChronicAsync(l.Org, rc304, Y))[1]);
        Assert.Equal("flagged", (await CurrentChronicAsync(l.Org, rc305, Y))[1]);
        Assert.Equal("not_required", (await CurrentChronicAsync(l.Org, rc82, Y))[1]);
        Assert.Equal(0L, await RecCountAsync(fx, l.Org, StatementType, rc303));
        Assert.Equal(1L, await RecCountAsync(fx, l.Org, StatementType, rc302));
    }

    [Fact] // REF-55-AC3: RC-306 with additions and a blank full charge is unknown "full charge unknown", no flag, no clock, in the unknown group; an organization whose chronic set is still DRAFT gets unknown "parameter set not approved" for every result and no error
    public async Task REF55_AC3_GivenUnknownChargeOrDraftSet_WhenBatchRun_ThenUnknownNeverZero()
    {
        var (l, marcus) = await ChronicWorldAsync("a3");
        var rc306 = await OtherApplianceAsync(fx, l, "RC-306 circuit", charge: null);
        await AddOkAsync(l, Date(5, 6), "40.0000", appliance: rc306);
        Now = RunDay;
        await RunOkAsync(marcus.Client, l.W.Plant1, Y);
        var r = await CurrentChronicAsync(l.Org, rc306, Y);
        Assert.Equal("unknown", r[1]);
        Assert.Contains("full charge unknown", r[2], StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual("true", r[4]);
        Assert.Equal(0L, await RecCountAsync(fx, l.Org, StatementType, rc306));
        var row = (await ChronicRowsAsync(marcus.Client, l.W.Plant1, Y)).FirstOrDefault(x => R9Calc.G(x, "applianceId") == rc306);
        Assert.Equal("unknown", R9Calc.S(row, "state"));

        var (d, dm) = await ChronicWorldAsync("a3d", approveChronic: false);
        await AddOkAsync(d, Date(2, 10), "130.0000");
        Now = RunDay;
        var res = await ChronicRunAsync(dm.Client, d.W.Plant1, Y);
        Assert.True(res.IsSuccessStatusCode, $"a draft set is no error: {(int)res.StatusCode} {await BodyAsync(res)}");
        // F1433 (Developer decision, disclosed test alignment): a run is stored only against an APPROVED parameter set (calc_run.parameter_set_id),
        // so the stored-run reads of this class run on worlds whose chronic set the second person approved in set-up; the draft-set organization
        // is answered without a stored run: the batch answer and the list say unknown "parameter set not approved", and nothing is stored
        var text = await BodyAsync(res);
        Assert.Contains("parameter set not approved", text, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await ChronicRunsAsync(d.Org, d.A, Y));
        var listed = (await ChronicRowsAsync(dm.Client, d.W.Plant1, Y)).FirstOrDefault(x => R9Calc.G(x, "applianceId") == d.A);
        Assert.Equal("unknown", R9Calc.S(listed, "state"));
        Assert.Equal(0L, await ChronicClocksAsync(d.Org));
    }

    [Fact] // REF-55-AC4: a late 30 lb dated 2027-12-20 posted 2028-02-10 on RC-307 (120 lb on 100 lb, not flagged) restates it flagged and its clock starts once (start 2027-12-31, due 2028-03-01); RC-301's full charge corrected so it falls to 110 percent: the old result stays visible, the new one is not_flagged, its clock is neither restarted nor closed
    public async Task REF55_AC4_GivenRestatement_WhenRerun_ThenClockNotRestarted()
    {
        var (l, marcus) = await ChronicWorldAsync("a4");
        var rc307 = await OtherApplianceAsync(fx, l, "RC-307 circuit");
        await AddOkAsync(l, Date(2, 10), "130.0000");
        await AddOkAsync(l, Date(3, 3), "60.0000", appliance: rc307);
        await AddOkAsync(l, Date(8, 3), "60.0000", appliance: rc307);
        Now = RunDay;
        await RunOkAsync(marcus.Client, l.W.Plant1, Y);
        Assert.Equal("not_flagged", (await CurrentChronicAsync(l.Org, rc307, Y))[1]);
        var statement = Guid.Parse((await RecRowsAsync(fx, l.Org, StatementType, l.A)).Single().Split('|')[0]);
        var clock = await ChainClockAsync(fx, l.Org, statement, ChronicReport);

        Now = T(Date(2, 10, 1), 9);
        await ExceedAsync(l, T(Date(12, 20), 10), rc307, "30.0000", lateReason: "Found on the paper log at year end");
        await SetAttrOkAsync(l.Dana, l.A, FullCharge, "118.182", Ds(B.AddDays(-1)), "correction", "Nameplate re-read: charge was mistyped");
        await RecomputeAsync(l.Org);
        Now = T(Date(2, 11, 1), 9);
        await RunOkAsync(marcus.Client, l.W.Plant1, Y, "the person reruns the batch (C3)");

        Assert.Equal("flagged", (await CurrentChronicAsync(l.Org, rc307, Y))[1]);
        var st307 = Guid.Parse((await RecRowsAsync(fx, l.Org, StatementType, rc307)).Single().Split('|')[0]);
        var k307 = await ChainClockAsync(fx, l.Org, st307, ChronicReport);
        Assert.Equal([Ds(Date(12, 31)), Ds(Date(3, 1, 1))], [k307.Start, k307.Due]);

        var all301 = (await ChronicRunsAsync(l.Org, l.A, Y)).Select(r => r.Split('|')).ToList();
        Assert.Contains(all301, p => p[1] == "flagged" && p[6] == "true");
        Assert.Equal("not_flagged", (await CurrentChronicAsync(l.Org, l.A, Y))[1]);
        var after = await ChainClockAsync(fx, l.Org, statement, ChronicReport);
        Assert.Equal([clock.Id.ToString(), "running", clock.Start, clock.Due], [after.Id.ToString(), after.Status, after.Start, after.Due]);
        Assert.Equal(1L, await RecCountAsync(fx, l.Org, StatementType, l.A));
    }

    [Fact] // REF-55-AC5: a rule, an AI session, an API key and an import batch calling the batch are 403 calculation_actor_not_allowed with calculations.run.refused; a preview for 2028 on 2028-06-01 runs the shadow labelled "not the record", no event, no clock; a record-mode run for 2028 is 422 year_not_closed
    public async Task REF55_AC5_GivenNonPersonsAndPreview_WhenRun_ThenRefusedAndShadowOnly()
    {
        var (l, marcus) = await ChronicWorldAsync("a5");
        await AddOkAsync(l, Date(2, 10), "130.0000");
        // QA H23 (disclosed set-up, F1409 clock mix): a key issued on the run day would outlast 365 days from the wall-clock business date (422) and a
        // key issued earlier expires before the run day (401), so the API key asks at world time for the year before, already closed then; the
        // refusal asserted is the actor check (403), never the key's own expiry
        var refusedBefore = await AuditAsync(fx, l.Org, RunRefused);
        var keyHttp = await KeyClientAsync(fx, l.W, "refrigerant.view", "refrigerant.create", "refrigerant.edit", "assets.view", "pack_records.view", "pack_records.create",
            "pack_records.edit", "calculations.view");
        var keyReq = new HttpRequestMessage(HttpMethod.Post, ChronicRuns) { Content = System.Net.Http.Json.JsonContent.Create(new { siteId = l.W.Plant1, year = Y - 1, mode = "record" }) };
        var key = await keyHttp.SendAsync(keyReq);
        Now = RunDay;
        foreach (var (kind, source) in new[] { (ActorKind.Rule, "rule"), (ActorKind.Ai, "ai"), (ActorKind.SystemJob, "import_batch") })
        {
            var ex = await R12Rec.InvokeAsync(l.Org, kind, Guid.CreateVersion7(), source, "ChronicLeakerBatchService", "RunAsync", new { siteId = l.W.Plant1, year = Y, mode = "record" }, [l.W.Plant1]);
            Assert.True(Is403(ex, CalcActorNotAllowed), $"{kind}/{source} is refused calculation_actor_not_allowed: {R12Rec.Show(ex)}");
        }

        Assert.Equal(HttpStatusCode.Forbidden, key.StatusCode);
        Assert.True(await AuditAsync(fx, l.Org, RunRefused) >= refusedBefore + 4, "calculations.run.refused for each non-person");
        Assert.Empty(await ChronicRunsAsync(l.Org, l.A, Y));

        Now = T(Date(6, 1, 1), 9);
        var preview = await ChronicRunAsync(marcus.Client, l.W.Plant1, Y + 1, "shadow");
        var text = await BodyAsync(preview);
        Assert.True(preview.IsSuccessStatusCode, "the preview runs: " + text);
        Assert.Contains("not the record", text, StringComparison.OrdinalIgnoreCase);
        var shadow = await ChronicRunsAsync(l.Org, l.A, Y + 1, ChronicCalcShadow);
        Assert.NotEmpty(shadow);
        Assert.All(shadow, s => Assert.Equal(string.Empty, s.Split('|')[5]));
        Assert.Equal(0L, await ChronicClocksAsync(l.Org));
        Assert.Equal(0L, await RecCountAsync(fx, l.Org, StatementType));
        await IsCodeAsync(await ChronicRunAsync(marcus.Client, l.W.Plant1, Y + 1), 422, YearNotClosed, "a record-mode run of the open year");
    }

    [Fact] // REF-55-AC6: Marcus runs the batch twice and two coordinators run it at the same moment: no duplicate result, statement, task or clock, the second call returns the existing run ids; a failing audit writer rolls the batch back
    public async Task REF55_AC6_GivenRepeatAndRace_WhenRun_ThenOnceAndAtomic()
    {
        var (l, marcus) = await ChronicWorldAsync("a6");
        var elena = await CoordAsync(fx, l, "ElenaB", release: false);
        await AddOkAsync(l, Date(2, 10), "130.0000");
        Now = RunDay;
        var first = await R9Calc.OkAsync(await ChronicRunAsync(marcus.Client, l.W.Plant1, Y), "first run");
        var second = await R9Calc.OkAsync(await ChronicRunAsync(marcus.Client, l.W.Plant1, Y), "second run");
        Assert.Contains((await ChronicRunsAsync(l.Org, l.A, Y)).Single().Split('|')[0], second.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(first["runIds"]?.ToJsonString(), second["runIds"]?.ToJsonString());
        await Task.WhenAll(ChronicRunAsync(marcus.Client, l.W.Plant1, Y), ChronicRunAsync(elena.Client, l.W.Plant1, Y));
        Assert.Single(await ChronicRunsAsync(l.Org, l.A, Y));
        Assert.Equal(1L, await RecCountAsync(fx, l.Org, StatementType, l.A));
        Assert.Equal(1L, await ChronicClocksAsync(l.Org));
        Assert.Equal(1L, await ReviewTasksAsync(fx, l.Org, ChronicReport));

        var (f, fm) = await ChronicWorldAsync("a6f");
        await AddOkAsync(f, Date(2, 10), "130.0000");
        Now = RunDay;
        var failed = await R9Calc.WithAuditRefusedAsync(fx, f.Org, ChronicBatchRun, () => ChronicRunAsync(fm.Client, f.W.Plant1, Y));
        Assert.False(failed.IsSuccessStatusCode, $"the batch fails with its batch_run row refused: {(int)failed.StatusCode}");
        Assert.Empty(await ChronicRunsAsync(f.Org, f.A, Y));
        Assert.Equal(0L, await RecCountAsync(fx, f.Org, StatementType));
        Assert.Equal(0L, await ChronicClocksAsync(f.Org));
    }

    [Fact] // REF-55-AC7: Bravo's administrator and an Alpha user whose sites exclude Plant 1 reading the list or running the batch for Alpha's site get the 404 of a missing site, no appliance or percent; NC1 Marcus reads (200), NC2 Marcus runs (200)
    public async Task REF55_AC7_GivenOtherOrgAndSite_WhenReadOrRun_ThenSame404()
    {
        var (l, marcus) = await ChronicWorldAsync("a7", alsoPlant2: true);
        await AddOkAsync(l, Date(2, 10), "130.0000");
        Now = RunDay;
        await RunOkAsync(marcus.Client, l.W.Plant1, Y, "NC2: Marcus runs the batch");
        var bravo = await BravoWorldAsync(fx, "55a7");
        var p2 = await CoordAsync(fx, l, "Ravi5", release: false, site: l.W.Plant2);
        foreach (var (who, c) in new[] { ("Bravo", bravo.Dana), ("Plant 2 only", p2.Client) })
        {
            await SameNotFoundAsync(() => c.GetAsync($"{Chronic}?siteId={Guid.CreateVersion7()}&year={Y}"), () => c.GetAsync($"{Chronic}?siteId={l.W.Plant1}&year={Y}"), $"{who} lists");
            await SameNotFoundAsync(() => ChronicRunAsync(c, Guid.CreateVersion7(), Y), () => ChronicRunAsync(c, l.W.Plant1, Y), $"{who} runs");
        }

        Assert.Single(await ChronicRunsAsync(l.Org, l.A, Y));
        var rows = await ChronicRowsAsync(marcus.Client, l.W.Plant1, Y); // NC1
        Assert.Contains(rows, r => R9Calc.G(r, "applianceId") == l.A);
    }
}
