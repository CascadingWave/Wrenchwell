using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R1, RPT-07 (live lists, snapshot-backed analytics with "as of") and the RPT-14 trend read (contract 7): KpiSnapshotJob writes, for
/// each KPI with a calculator (wo.backlog_open, wo.overdue_count), one current row per (KPI, scope, site, period kind, period start) for
/// closed site-local days plus the tenant roll-up row, under the version in force at the period end; a second run and two concurrent runs
/// write nothing; a new KPI version never rewrites a stored row (O7); a recompute by reports.administer inserts a NEW row pointing back
/// with supersedes_id and compute_reason (no UPDATE grant, A3) and is audited reporting.snapshot.recomputed; an open period is 422
/// snapshot_period_open; ww_app cannot UPDATE or DELETE a snapshot (42501: no grant; the AC's "UPDATE changes 0 rows" is superseded by
/// contract 4 "NO UPDATE grant"); the trend carries asOf, versionNo and, for a caller without the source verb at all sites, the sum of the
/// visible site rows labelled "Your sites (n of m)" (never the tenant row); 61 periods is 422; live values come from the calculator.
/// The job is found by name (RQ6). Each test owns its organization. Red until R1 exists.
/// </summary>
public sealed class R1SnapshotTests(TestDatabase fx)
{
    private const string CurrentRows = """
        SELECT d.code || '|' || s.scope_kind || '|' || coalesce(s.site_id::text, 'all') || '|' || s.period_kind || '|' || s.period_start::text
        FROM app.kpi_snapshot s JOIN app.kpi_definition d ON d.org_id = s.org_id AND d.id = s.kpi_definition_id
        WHERE NOT EXISTS (SELECT 1 FROM app.kpi_snapshot n WHERE n.org_id = s.org_id AND n.supersedes_id = s.id)
        ORDER BY 1
        """;

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, (Ctx C, DateOnly Yesterday)> Ran = [];

    /// <summary>An organization with open orders at both sites (two at A, one at B, one draft at A) and one forced job run (cached per key).</summary>
    private async Task<(Ctx C, DateOnly Yesterday)> JobOrgAsync(string key)
    {
        await Gate.WaitAsync();
        try
        {
            if (Ran.TryGetValue(key, out var hit)) return hit;
            var c = await CtxAsync(fx, key);
            await OrderAtAsync(fx, c, siteB: false);
            await OrderAtAsync(fx, c, siteB: false);
            await OrderAtAsync(fx, c, siteB: false, status: "draft");
            await OrderAtAsync(fx, c, siteB: true);
            await RunSnapshotJobAsync(fx, c.Org);
            var r = (c, (await TodayAsync(fx, c.Org)).AddDays(-1));
            Ran[key] = r;
            return r;
        }
        finally
        {
            Gate.Release();
        }
    }

    // ================================================================================================ AC1 job, idempotent

    [Fact] // RPT-07-AC1: after one run yesterday (site-local) has one current row per computed KPI for Site A, Site B and the roll-up, each under version 1, with computed_at and value-or-reason; KPIs without a calculator have no row; a second run and two concurrent runs write nothing
    public async Task RPT07_AC1_GivenTwoSites_WhenJobRunsThenAgainThenConcurrently_ThenOneRowPerKeyIdempotent()
    {
        var (c, y) = await JobOrgAsync("snap-job");
        var rows = await fx.AsAppAsync(c.Org, cn => Sql.RowsAsync(cn, CurrentRows));
        foreach (var code in Computed)
        {
            foreach (var scope in new[] { $"site|{c.SiteA}", $"site|{c.SiteB}", "all|all" })
                Assert.Contains($"{code}|{scope}|day|{Day(y)}", rows);
        }

        Assert.Equal(rows.Count, rows.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(0L, await fx.CountAsync(c.Org, """
            SELECT count(*) FROM app.kpi_snapshot s JOIN app.kpi_definition d ON d.org_id = s.org_id AND d.id = s.kpi_definition_id WHERE d.code = ANY(@c)
            """, ("c", Deferred))); // K308: a KPI without a calculator (the deferred set) has no row
        Assert.Equal(0L, await fx.CountAsync(c.Org, """
            SELECT count(*) FROM app.kpi_snapshot s JOIN app.kpi_definition_version v ON v.org_id = s.org_id AND v.id = s.kpi_definition_version_id
            WHERE v.version_no <> 1 OR v.kpi_definition_id <> s.kpi_definition_id OR s.computed_at IS NULL OR ((s.value IS NULL) <> (s.reason_code IS NOT NULL))
               OR (s.scope_kind = 'all') <> (s.site_id IS NULL) OR s.supersedes_id IS NOT NULL
            """));

        var count = await SnapshotCountAsync(fx, c.Org);
        await RunSnapshotJobAsync(fx, c.Org);
        Assert.Equal(count, await SnapshotCountAsync(fx, c.Org));
        await RunSnapshotJobAsync(fx, c.Org, times: 2);
        Assert.Equal(count, await SnapshotCountAsync(fx, c.Org));
    }

    // ================================================================================================ AC5 / O7 a new version never rewrites history

    [Fact] // RPT-07-AC5 / RPT-08-AC4 / O7: a v2 of the overdue KPI approved effective today leaves every stored overdue row byte-identical after the next run (still version 1, same values); no row is recomputed by the version change
    public async Task RPT07_AC5_GivenStoredRows_WhenNewVersionTakesEffectAndJobRuns_ThenHistoryUnchanged()
    {
        var (c, _) = await JobOrgAsync("snap-o7");
        var before = await SnapshotJsonAsync(fx, c.Org, Overdue);
        Assert.NotEqual("[]", before);

        await DraftAndApproveAsync(c, Overdue, "grace_days", 2, await TodayAsync(fx, c.Org));
        await RunSnapshotJobAsync(fx, c.Org);

        Assert.Equal(before, await SnapshotJsonAsync(fx, c.Org, Overdue));
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.kpi_snapshot WHERE supersedes_id IS NOT NULL"));
    }

    // ================================================================================================ AC4 recompute keeps history

    [Fact] // RPT-07-AC4: an administrator recomputes yesterday at Site A with a reason: a NEW row supersedes the old (compute_reason, same version 1), the old row is unchanged and still current for nothing else; reporting.snapshot.recomputed carries the reason; a second recompute chains; reason too short 422; an Auditor 403; today (open) 422 snapshot_period_open
    public async Task RPT07_AC4_GivenClosedDay_WhenRecomputedWithReason_ThenNewRowSupersedesAndAudited()
    {
        var (c, y) = await JobOrgAsync("snap-recompute");
        var today = await TodayAsync(fx, c.Org);
        const string OldRow = """
            SELECT s.id FROM app.kpi_snapshot s JOIN app.kpi_definition d ON d.org_id = s.org_id AND d.id = s.kpi_definition_id
            WHERE d.code = @c AND s.site_id = @s AND s.period_kind = 'day' AND s.period_start = @p AND s.supersedes_id IS NULL
            """;
        var old = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<Guid>(cn, OldRow, ("c", Backlog), ("s", c.SiteA), ("p", y)));
        Assert.NotEqual(Guid.Empty, old);
        var oldJson = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT to_jsonb(s)::text FROM app.kpi_snapshot s WHERE id = @id", ("id", old)));
        var auditor = await c.BaselineAsync(fx, "snapaud", BaselineRoles.Auditor);

        Assert.Equal(HttpStatusCode.Forbidden, (await RecomputeAsync(auditor.Client, Backlog, c.SiteA, y)).StatusCode);
        Assert.Equal((HttpStatusCode)422, (await RecomputeAsync(c.Admin, Backlog, c.SiteA, y, reason: "abc")).StatusCode);
        Assert.Equal((HttpStatusCode)422, (await RecomputeAsync(c.Admin, Backlog, c.SiteA, y, reason: null)).StatusCode);
        await Inv.RefusedAsync(await RecomputeAsync(c.Admin, Backlog, c.SiteA, today), 422, PeriodOpen, "today is open");

        var seq = await SeqAsync(fx, c.Org);
        await Inv.OkAsync(await RecomputeAsync(c.Admin, Backlog, c.SiteA, y, "Late closeout entered (QA)"), "recompute");

        var fresh = await fx.AsAppAsync(c.Org, cn => Sql.RowsAsync(cn, """
            SELECT s.compute_reason || '|' || v.version_no || '|' || s.period_start::text FROM app.kpi_snapshot s
            JOIN app.kpi_definition_version v ON v.org_id = s.org_id AND v.id = s.kpi_definition_version_id WHERE s.supersedes_id = @old
            """, ("old", old)));
        Assert.Equal([$"Late closeout entered (QA)|1|{Day(y)}"], fresh);
        Assert.Equal(oldJson, await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT to_jsonb(s)::text FROM app.kpi_snapshot s WHERE id = @id", ("id", old))));
        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, SnapshotRecomputed, seq));
        Assert.Contains("Late closeout entered (QA)", await AuditTextAsync(fx, c.Org, SnapshotRecomputed, seq), StringComparison.Ordinal);

        await Inv.OkAsync(await RecomputeAsync(c.Admin, Backlog, c.SiteA, y, "Second correction (QA)"), "recompute again");
        Assert.Equal(1L, await fx.CountAsync(c.Org, """
            SELECT count(*) FROM app.kpi_snapshot s WHERE s.supersedes_id = (SELECT id FROM app.kpi_snapshot WHERE supersedes_id = @old) AND s.compute_reason = 'Second correction (QA)'
            """, ("old", old)));
        var rows = await fx.AsAppAsync(c.Org, cn => Sql.RowsAsync(cn, CurrentRows));
        Assert.Equal(rows.Count, rows.Distinct(StringComparer.Ordinal).Count()); // still one current row per key
    }

    [Fact] // RPT-07-AC8 / A3: as ww_app, UPDATE and DELETE of kpi_snapshot are refused (42501: no UPDATE and no DELETE grant); the rows remain
    public async Task RPT07_AC8_GivenSnapshotRows_WhenRawUpdateOrDeleteAsApp_ThenRefused()
    {
        var (c, _) = await JobOrgAsync("snap-job");
        var before = await SnapshotCountAsync(fx, c.Org);
        Assert.True(before > 0, "the job wrote rows");

        var upd = await fx.AsAppAsync(c.Org, cn => Sql.RaisesAsync(cn, "UPDATE app.kpi_snapshot SET value = 0"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, upd.SqlState);
        var del = await fx.AsAppAsync(c.Org, cn => Sql.RaisesAsync(cn, "DELETE FROM app.kpi_snapshot"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, del.SqlState);
        Assert.Equal(before, await SnapshotCountAsync(fx, c.Org));
    }

    // ================================================================================================ trend (RPT-07-AC2, AC6; RPT-14-AC6, AC7)

    [Fact] // RPT-07-AC2: the administrator's trend of backlog carries asOf, scopeLabel "All sites", and yesterday's point with the roll-up row's value, version 1 and computedAt
    public async Task RPT07_AC2_GivenJobRows_WhenAdministratorReadsTrend_ThenAsOfVersionAndRollupValue()
    {
        var (c, y) = await JobOrgAsync("snap-job");
        var trend = await TrendOkAsync(c.Admin, Backlog);
        Assert.False(string.IsNullOrWhiteSpace(S(trend, "asOf")), $"asOf: {trend.ToJsonString()}");
        Assert.Equal("All sites", S(trend, "scopeLabel"));

        var p = Point(trend, y);
        Assert.True(p is not null, $"yesterday is a point: {trend.ToJsonString()}");
        Assert.Equal(1, I(p, "versionNo"));
        Assert.False(string.IsNullOrWhiteSpace(S(p, "computedAt")));
        var stored = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<decimal?>(cn, """
            SELECT s.value FROM app.kpi_snapshot s JOIN app.kpi_definition d ON d.org_id = s.org_id AND d.id = s.kpi_definition_id
            WHERE d.code = @c AND s.scope_kind = 'all' AND s.period_kind = 'day' AND s.period_start = @p AND NOT EXISTS (SELECT 1 FROM app.kpi_snapshot n WHERE n.supersedes_id = s.id)
            """, ("c", Backlog), ("p", y)));
        Assert.Equal(stored, N(p, "value"));
    }

    [Fact] // RPT-07-AC6 / RPT-14-AC7 / F10: planted rows A 7, B 3 and a tenant row 999: a caller with work_orders.view at Site A only reads 7 labelled "Your sites (1 of 2)" (never the tenant row, never B), Site B's trend is 404; the administrator reads "All sites"
    public async Task RPT07_AC6_GivenSiteLimitedCaller_WhenTrendRead_ThenSumOfVisibleSitesOnly()
    {
        var c = await CtxAsync(fx, "snap-limited");
        var day = (await TodayAsync(fx, c.Org)).AddDays(-6);
        if (await SnapshotCountAsync(fx, c.Org) == 0)
        {
            await PlantSnapshotAsync(fx, c.Org, Overdue, c.SiteA, day, 7m);
            await PlantSnapshotAsync(fx, c.Org, Overdue, c.SiteB, day, 3m);
            await PlantSnapshotAsync(fx, c.Org, Overdue, null, day, 999m); // deliberately not the sum: proves the restricted path never reads it
        }

        var u = await c.PermsAsync(fx, "snapsitea", [c.SiteA], "reports.view", "reports.export", "work_orders.view");
        var mine = await TrendOkAsync(u.Client, Overdue);
        Assert.Equal("Your sites (1 of 2)", S(mine, "scopeLabel"));
        Assert.Equal(7m, N(Point(mine, day), "value"));
        Assert.DoesNotContain(Inv.Items(mine["points"]), p => N(p, "value") is 999m or 10m);
        Assert.Equal(HttpStatusCode.NotFound, (await TrendAsync(u.Client, Overdue, c.SiteB)).StatusCode);
        Assert.Equal(7m, N(Point(await TrendOkAsync(u.Client, Overdue, c.SiteA), day), "value"));

        Assert.Equal("All sites", S(await TrendOkAsync(c.Admin, Overdue), "scopeLabel"));
        Assert.Equal(3m, N(Point(await TrendOkAsync(c.Admin, Overdue, c.SiteB), day), "value"));
    }

    [Fact] // RPT-14-AC6 / RPT-06: 60 periods is the largest window accepted; 61 is 422; a missing period is a gap (no invented zero)
    public async Task RPT14_AC6_GivenTrendWindow_WhenSixtyAndSixtyOneRequested_ThenSixtyAcceptedSixtyOne422()
    {
        var c = await CtxAsync(fx, "snap-window");
        var day = (await TodayAsync(fx, c.Org)).AddDays(-4);
        if (await SnapshotCountAsync(fx, c.Org) == 0) await PlantSnapshotAsync(fx, c.Org, Overdue, c.SiteA, day, 2m);

        var sixty = await TrendOkAsync(c.Admin, Overdue, c.SiteA, periods: 60);
        Assert.Equal((HttpStatusCode)422, (await TrendAsync(c.Admin, Overdue, c.SiteA, periods: 61)).StatusCode);
        Assert.Equal(2m, N(Point(sixty, day), "value"));
        var gap = Point(sixty, day.AddDays(-1));
        Assert.True(gap is null || (gap["value"] is null && S(gap, "reasonCode") is not null), $"a day without a snapshot is a gap, never 0: {gap?.ToJsonString()}");
    }

    // ================================================================================================ live values (RPT-07 mode 1)

    [Fact] // RPT-07 / contract 7: live backlog at Site A counts the two open orders (the draft is excluded), Site B the one; a KPI without a calculator is refused; a user without work_orders.view is 403
    public async Task RPT07_Live_GivenOpenOrders_WhenLiveRead_ThenCalculatorValueNow()
    {
        var c = await CtxAsync(fx, "snap-live");
        if (await fx.CountAsync(c.Org, "SELECT count(*) FROM app.work_order") == 0)
        {
            await OrderAtAsync(fx, c, siteB: false);
            await OrderAtAsync(fx, c, siteB: false);
            await OrderAtAsync(fx, c, siteB: false, status: "draft");
            await OrderAtAsync(fx, c, siteB: true);
        }

        Assert.Equal(2m, N(await Inv.OkAsync(await LiveAsync(c.Admin, Backlog, c.SiteA), "live A"), "value"));
        Assert.Equal(1m, N(await Inv.OkAsync(await LiveAsync(c.Admin, Backlog, c.SiteB), "live B"), "value"));
        await Inv.OkAsync(await LiveAsync(c.Admin, Overdue, c.SiteA), "live overdue");
        Assert.False((await LiveAsync(c.Admin, "wo.cycle_time", c.SiteA)).IsSuccessStatusCode, "a KPI without a calculator (deferred, K308) has no live value");
        var noSource = await c.PermsAsync(fx, "livenosrc", [], "reports.view", "reports.export");
        Assert.Equal(HttpStatusCode.Forbidden, (await LiveAsync(noSource.Client, Backlog, c.SiteA)).StatusCode);
    }

    [Fact] // RPT-07-AC3 (regression): the work order list is live: an order created a second ago is on it (no snapshot, no cache)
    public async Task RPT07_AC3_GivenNewOrder_WhenListRead_ThenOnItImmediately()
    {
        var c = await CtxAsync(fx, "snap-list");
        var id = await OrderAtAsync(fx, c, siteB: false);
        var list = await Inv.ListAsync(c.Admin, "/api/v1/work-orders?pageSize=100");
        Assert.Contains(list, w => Inv.Id(w) == id);
    }

    [Fact] // K296 (R1b E2E fix, sibling paths): the trend returns only targets that apply to a period of its window: a target starting after the last closed period is not returned; once it applies inside the window it is
    public async Task K296_GivenTargetOutsideThenInsideWindow_WhenTrendRead_ThenOnlyTheApplyingTargetReturned()
    {
        var c = await CtxAsync(fx, "snap-target-window");
        var today = await TodayAsync(fx, c.Org);
        await PlantSnapshotAsync(fx, c.Org, Backlog, c.SiteA, today.AddDays(-2), 4m);
        await Inv.OkAsync(await SetTargetAsync(c.Admin, Backlog, c.SiteA, 10m, today.AddDays(1)), "target from tomorrow");

        var outside = await TrendOkAsync(c.Admin, Backlog, c.SiteA, periods: 7);
        Assert.Empty(outside["target"]!.AsArray());

        // RQ7 setup: time passes (the target now applies from inside the window)
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_target SET effective_from = @f WHERE org_id = @o AND effective_to IS NULL", ("f", today.AddDays(-5)), ("o", c.Org));
        var inside = await TrendOkAsync(c.Admin, Backlog, c.SiteA, periods: 7);
        Assert.Single(inside["target"]!.AsArray());
    }
}
