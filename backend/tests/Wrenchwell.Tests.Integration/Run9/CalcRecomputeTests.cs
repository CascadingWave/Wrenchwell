using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R9Calc;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1a (QA, red first): recompute in occurred-at order (PEN-09-AC1, the recompute half of AC3, AC6, AC8). The series "unit-12" of
/// running_total v1 (window 365 days, limit "10.000", half away from zero, scale 3) at site South; runs are posted on the pinned 2027-04-10
/// host (R9Calc C1) and the recompute job runs on the same clock (C5). The clock halves (AC2, AC4, AC5 and the clock part of AC3) are the next
/// QA batch. Synthetic data only. Red until R1.
/// </summary>
public sealed class CalcRecomputeTests(TestDatabase fx)
{
    private const string Series = "unit-12";

    private sealed record Chain(Ctx X, Guid R1, Guid R3, Guid R2, JsonObject R2View);

    /// <summary>The PEN-09-AC1 chain: R1 "5.000" on 2027-02-01, R3 "4.000" on 2027-04-01, then the late R2 "3.000" on 2027-03-01.</summary>
    private async Task<Chain> ChainAsync(string key)
    {
        var x = await CtxAsync(fx, key);
        await SeriesSetAsync(x);
        var r1 = await SeriesRunAsync(x, "5.000", On(2027, 2, 1));
        Assert.Equal("5.000", Result(r1, "total"));
        var r3 = await SeriesRunAsync(x, "4.000", On(2027, 4, 1));
        Assert.Equal("9.000", Result(r3, "total"));
        var r2 = await SeriesRunAsync(x, "3.000", On(2027, 3, 1));
        return new Chain(x, Id(r1), Id(r3), Id(r2), r2);
    }

    private static async Task<JsonObject[]> SeriesAsync(ApiClient c) => await ListAsync(c, $"{Runs}?seriesKey={Series}");

    private Task<long> SupersessionsOfAsync(Guid org, Guid run) =>
        CountAsync(fx, org, "SELECT count(*) FROM app.calc_run WHERE supersedes_run_id = @r", ("r", run));

    private Task<string> RequestStateAsync(Guid org, Guid trigger) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.calc_recompute_request WHERE trigger_run_id = @t", ("t", trigger)));

    // ============================================================================ PEN-09-AC1

    [Fact] // PEN-09-AC1: the late R2 has total "8.000" (prior R1); a pending recompute request names R2; after the job R3 is superseded by R3b "12.000" (priors R1 and R2); R1 and R3 are unchanged; run.superseded is audited
    public async Task PEN09_AC1_GivenLateEntry_WhenRecomputeRuns_ThenLaterRunSupersededInOccurredOrder()
    {
        var c = await ChainAsync("p9ac1");
        var x = c.X;
        Assert.Equal("8.000", Result(c.R2View, "total"));
        Assert.Equal(new[] { c.R1 }, Guids(c.R2View["priorRunIds"]));
        var pending = await ListAsync(x.AdminA, $"{Recompute}?state=pending");
        var req = pending.SingleOrDefault(r => G(r, "triggerRunId") == c.R2);
        Assert.True(req is not null, "a pending recompute request for the late run R2 (written with it)");
        Assert.Equal(Series, S(req, "seriesKey"));
        var r3Before = await GetRunAsync(x.AdminA, c.R3);

        await RecomputeAsync(x.Org);

        var chain = await SeriesAsync(x.AdminA);
        var r3b = chain.SingleOrDefault(r => G(r, "supersedesRunId") == c.R3);
        Assert.True(r3b is not null, $"R3 is superseded by R3b: {new JsonArray([.. chain.Select(r => r.DeepClone())]).ToJsonString()}");
        Assert.Equal("12.000", Result(r3b!, "total"));
        Assert.Equal("4.000", S(r3b!["inputs"], "quantity"));
        Assert.Equal(new[] { c.R1, c.R2 }.Order(), Guids(r3b["priorRunIds"]).Order());
        Assert.Equal("system_job", S(r3b, "actorKind"));
        Assert.StartsWith("Recomputed after late entry", S(r3b, "correctionReason") ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal(S(r3Before, "occurredAt"), S(r3b, "occurredAt")); // the business time stays the occurred time, not the recompute time

        var r1 = await GetRunAsync(x.AdminA, c.R1);
        var r3 = await GetRunAsync(x.AdminA, c.R3);
        Assert.Equal("5.000", Result(r1, "total"));
        Assert.Equal("9.000", Result(r3, "total"));
        Assert.Equal(S(r3Before, "resultHash"), S(r3, "resultHash"));
        Assert.Equal(Id(r3b), G(r3, "supersededByRunId"));
        Assert.Equal(0L, await SupersessionsOfAsync(x.Org, c.R1)); // R1 is earlier than the late entry: never recomputed
        Assert.Equal(0L, await SupersessionsOfAsync(x.Org, c.R2));
        Assert.True(await AuditAsync(fx, x.Org, RunSuperseded, Id(r3b)) + await AuditAsync(fx, x.Org, RunSuperseded, c.R3) >= 1, "calculations.run.superseded is audited");
        Assert.Equal("done", await RequestStateAsync(x.Org, c.R2));
    }

    [Fact] // PEN-09-AC1 order: with a fourth run R4 "1.000" on 2027-04-05, the late R2 makes the job supersede R3 then R4 in occurred-at order (R3b written before R4b), R4b "13.000"
    public async Task PEN09_AC1_GivenTwoLaterRuns_WhenRecomputeRuns_ThenSupersededInOccurredAtOrder()
    {
        var x = await CtxAsync(fx, "p9ord");
        await SeriesSetAsync(x);
        var r1 = Id(await SeriesRunAsync(x, "5.000", On(2027, 2, 1)));
        var r3 = Id(await SeriesRunAsync(x, "4.000", On(2027, 4, 1)));
        var r4 = await SeriesRunAsync(x, "1.000", On(2027, 4, 5));
        Assert.Equal("10.000", Result(r4, "total"));
        var r2 = Id(await SeriesRunAsync(x, "3.000", On(2027, 3, 1)));

        await RecomputeAsync(x.Org);

        var chain = await SeriesAsync(x.AdminA);
        var r3b = chain.Single(r => G(r, "supersedesRunId") == r3);
        var r4b = chain.Single(r => G(r, "supersedesRunId") == Id(r4));
        Assert.Equal("12.000", Result(r3b, "total"));
        Assert.Equal("13.000", Result(r4b, "total"));
        Assert.True(await FirstSeqAsync(fx, x.Org, Id(r3b)) < await FirstSeqAsync(fx, x.Org, Id(r4b)), "R3b (occurred 2027-04-01) is written before R4b (occurred 2027-04-05)");
        Assert.Equal(0L, await SupersessionsOfAsync(x.Org, r1));
        Assert.Equal(0L, await SupersessionsOfAsync(x.Org, r2));
    }

    [Fact] // PEN-09-AC1 control: a run that is NOT earlier than the latest of its series writes no recompute request (only late entries are recomputed)
    public async Task PEN09_AC1_Control_GivenInOrderEntries_WhenStored_ThenNoRecomputeRequest()
    {
        var x = await CtxAsync(fx, "p9in");
        await SeriesSetAsync(x);
        await SeriesRunAsync(x, "5.000", On(2027, 2, 1));
        await SeriesRunAsync(x, "3.000", On(2027, 3, 1));
        Assert.Equal(0L, await CountAsync(fx, x.Org, "SELECT count(*) FROM app.calc_recompute_request"));
    }

    // ============================================================================ PEN-09-AC3 (recompute half)

    [Fact] // PEN-09-AC3: a re-run of the recompute job (retry after a crash) creates no second R3b; a second recompute request for the same trigger run is refused by the unique key
    public async Task PEN09_AC3_GivenRecomputeRunTwice_WhenRerun_ThenOneSupersessionAndUniqueRequest()
    {
        var c = await ChainAsync("p9ac3");
        var x = c.X;
        await RecomputeAsync(x.Org);
        await RecomputeAsync(x.Org);
        Assert.Equal(1L, await SupersessionsOfAsync(x.Org, c.R3));

        // reset the request to pending (the cursor reset / crash case, superuser setup only) and run again: the unique supersession index makes the retry find the existing R3b
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.calc_recompute_request SET state = 'pending', done_at = NULL WHERE org_id = @o AND trigger_run_id = @t", ("o", x.Org), ("t", c.R2));
        await RecomputeAsync(x.Org);
        Assert.Equal(1L, await SupersessionsOfAsync(x.Org, c.R3));

        var sql = await InsertCopySqlAsync(fx, "calc_recompute_request");
        var json = await RowCopyAsync(fx, x.Org, "calc_recompute_request", o => { o["state"] = "pending"; o["done_at"] = null; }, "trigger_run_id = @t", ("t", c.R2));
        var copy = await fx.AsAppAsync(x.Org, conn => TryAsync(conn, sql, ("j", json)));
        Assert.True(copy?.SqlState == PostgresErrorCodes.UniqueViolation, $"a second request for the same trigger run is refused 23505: {copy?.SqlState} {copy?.MessageText}");
    }

    // ============================================================================ PEN-09-AC6

    [Fact] // PEN-09-AC6 (negative): on 2027-04-10 a run occurred 2027-04-12 (beyond the clock-skew allowance) is refused 422 "The event time is in the future" and nothing is stored; control: a run occurred earlier the same day is stored
    public async Task PEN09_AC6_GivenOccurredAtInFuture_WhenPosted_Then422NothingStored()
    {
        var x = await CtxAsync(fx, "p9ac6");
        await SeriesSetAsync(x);
        var body = RunBody(Total, new Dictionary<string, object?> { ["quantity"] = "1.000" }, On(2027, 4, 12), x.South, SeriesCode, Series);
        await RefusedAsync(await PostRunAsync(x.AdminA, body), 422, null, "The event time is in the future", "occurred 2027-04-12");
        Assert.Equal(0L, await RunRowsAsync(fx, x.Org));
        Assert.Equal(0L, await CountAsync(fx, x.Org, "SELECT count(*) FROM app.calc_recompute_request"));

        await RunOkAsync(x.AdminA, RunBody(Total, new Dictionary<string, object?> { ["quantity"] = "1.000" }, Now.AddHours(-1), x.South, SeriesCode, Series), "control: an hour ago");
        Assert.Equal(1L, await RunRowsAsync(fx, x.Org));
    }

    // ============================================================================ PEN-09-AC8

    [Fact] // PEN-09-AC8: two Worker instances process the same pending request at once: exactly one supersession of R3 exists and calculations.recompute.completed is written once, in the transaction marking the request done
    public async Task PEN09_AC8_GivenTwoWorkers_WhenBothProcess_ThenOneSupersessionAndOneCompletedEvent()
    {
        var c = await ChainAsync("p9ac8");
        var x = c.X;
        var request = await fx.AsAppAsync(x.Org, conn => Sql.ScalarAsync<Guid>(conn, "SELECT id FROM app.calc_recompute_request WHERE trigger_run_id = @t", ("t", c.R2)));
        Assert.NotEqual(Guid.Empty, request);

        await RecomputeAsync(x.Org, times: 2);

        Assert.Equal(1L, await SupersessionsOfAsync(x.Org, c.R3));
        Assert.Equal("done", await RequestStateAsync(x.Org, c.R2));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, RecomputeCompleted));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, RecomputeCompleted, request));
    }

    [Fact] // PEN-09-AC8: with a forced audit failure on calculations.recompute.completed the request stays pending and no supersession is kept; control: once the audit can be written the job completes it
    public async Task PEN09_AC8_GivenForcedAuditFailure_WhenJobRuns_ThenRequestStaysPending()
    {
        var c = await ChainAsync("p9ac8f");
        var x = c.X;
        await WithAuditRefusedAsync(fx, x.Org, RecomputeCompleted, async () =>
        {
            var ex = await Record.ExceptionAsync(() => RecomputeAsync(x.Org)); // the job logs and swallows, or throws: either way nothing commits
            _ = ex;
            return true;
        });

        Assert.Equal("pending", await RequestStateAsync(x.Org, c.R2));
        Assert.Equal(0L, await SupersessionsOfAsync(x.Org, c.R3));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, RecomputeCompleted));

        await RecomputeAsync(x.Org);
        Assert.Equal("done", await RequestStateAsync(x.Org, c.R2));
        Assert.Equal(1L, await SupersessionsOfAsync(x.Org, c.R3));
    }

    [Fact] // PEN-09 / spec 4: the recompute job is registered in the per-organization Worker loop (OrganizationJobs.RunCycleAsync)
    public void PEN09_GivenOrganizationJobs_WhenRead_ThenRecomputeJobRegistered()
    {
        Assert.True(RecomputeJobType() is not null, "CalculationRecomputeJob exists in Wrenchwell.Hosting");
        Assert.Matches(@"CalculationRecomputeJobs?\.RunInScopeAsync\(", OrganizationJobsSource());
    }
}
