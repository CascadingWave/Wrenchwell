using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R1, RPT-14 (customer targets, trend and RAG; contract 6): POST /targets stores one kpi_target row with the direction copied from the
/// KPI (down -> lower_is_better, up -> higher_is_better), audited reporting.kpi.target_set with the old and new value; a new target in the
/// same scope closes the previous one (effective_to = new effective_from - 1, one unit of work) and the history lists both; asset class
/// targets are 422 scope_not_supported, a KPI with direction none 422 kpi_no_direction, a negative value 422 target_value_invalid, a past
/// date 422 target_effective_date_past (contract codes win over the AC's "effective_from_past"); setting needs reports.edit AND the KPI's
/// source verb at the site (org-wide: at all sites; a site outside the source verb is 404) and view_costs for a cost KPI; RAG comes from
/// rule data reporting.rag.amber_band_pct (10) for both directions (RQ4: on the trend point). Red until R1 exists.
/// </summary>
public sealed class R1TargetTests(TestDatabase fx)
{
    private Task<long> TargetCountAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.kpi_target");

    [Fact] // RPT-14-AC1 / AC3: a Site A target of 10 for backlog (down) is one row, lower_is_better, set by the administrator, audited with old none and new 10, scope and date; a second target of 8 ten days later closes the first (effective_to the day before), is audited old 10 new 8, and the history lists both
    public async Task RPT14_AC1_AC3_GivenAdministrator_WhenTargetsSetTwice_ThenRowsHistoryAndAudit()
    {
        var c = await CtxAsync(fx, "tgt-set");
        var today = await TodayAsync(fx, c.Org);
        var seq = await SeqAsync(fx, c.Org);

        await Inv.OkAsync(await SetTargetAsync(c.Admin, Backlog, c.SiteA, 10m, today.AddDays(1), "Plant goal Q1 (QA)"), "set 10");
        Assert.Equal($"10.0000|lower_is_better|{Day(today.AddDays(1))}|null|{c.AdminId}|Plant goal Q1 (QA)", Assert.Single(await fx.AsAppAsync(c.Org, cn => Sql.RowsAsync(cn, """
            SELECT value::text, direction, effective_from::text, coalesce(effective_to::text, 'null'), set_by::text, note FROM app.kpi_target WHERE site_id = @s
            """, ("s", c.SiteA)))));
        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, TargetSet, seq));
        var first = await AuditTextAsync(fx, c.Org, TargetSet, seq);
        foreach (var part in new[] { "10", c.SiteA.ToString(), Day(today.AddDays(1)) }) Assert.Contains(part, first, StringComparison.OrdinalIgnoreCase);

        var seq2 = await SeqAsync(fx, c.Org);
        await Inv.OkAsync(await SetTargetAsync(c.Admin, Backlog, c.SiteA, 8m, today.AddDays(10)), "set 8");
        Assert.Equal([$"{Day(today.AddDays(1))}|{Day(today.AddDays(9))}", $"{Day(today.AddDays(10))}|null"], await fx.AsAppAsync(c.Org, cn => Sql.RowsAsync(cn,
            "SELECT effective_from::text, coalesce(effective_to::text, 'null') FROM app.kpi_target WHERE site_id = @s ORDER BY effective_from", ("s", c.SiteA))));
        var second = await AuditTextAsync(fx, c.Org, TargetSet, seq2);
        Assert.Contains("10", second, StringComparison.Ordinal);
        Assert.Contains("8", second, StringComparison.Ordinal);

        var history = await Inv.ListAsync(c.Admin, $"{Targets}?kpi={Backlog}&siteId={c.SiteA}&history=true");
        Assert.Equal(2, history.Length);
        Assert.Contains(history, t => N(t, "value") == 10m);
        Assert.Contains(history, t => N(t, "value") == 8m);
    }

    [Fact] // RPT-14-AC3 / AC9 / contract 6 refusals: a past date 422 target_effective_date_past; an assetClassId 422 scope_not_supported; a negative value 422 target_value_invalid; nothing stored
    public async Task RPT14_AC3_AC9_GivenInvalidTargets_WhenSet_ThenEachRefusedAndNothingStored()
    {
        var c = await CtxAsync(fx, "tgt-refuse");
        var today = await TodayAsync(fx, c.Org);

        await Inv.RefusedAsync(await SetTargetAsync(c.Admin, Backlog, c.SiteA, 10m, today.AddDays(-1)), 422, TargetEffectivePast, "back-dated target");
        await Inv.RefusedAsync(await SetTargetAsync(c.Admin, Backlog, c.SiteA, 10m, today.AddDays(1), assetClassId: c.X.S.PumpClass), 422, ScopeNotSupported, "asset class target");
        await Inv.RefusedAsync(await SetTargetAsync(c.Admin, Backlog, c.SiteA, -1m, today.AddDays(1)), 422, TargetValueInvalid, "negative target");
        Assert.Equal(0L, await TargetCountAsync(c.Org));
    }

    [Fact] // RPT-14 / C-14: a KPI whose direction is none accepts no target (422 kpi_no_direction) and nothing is stored
    public async Task RPT14_C14_GivenKpiWithoutDirection_WhenTargetSet_Then422NoDirection()
    {
        var c = await CtxAsync(fx, "tgt-nodir");
        var code = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string?>(cn, "SELECT code FROM app.kpi_definition WHERE direction = 'none' AND NOT needs_cost ORDER BY code LIMIT 1"));
        if (code is null)
        {
            // RQ7 setup: no seeded KPI has direction none in this build; give one non-cost KPI that direction in this organization only
            code = SlowMovers;
            await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_definition SET direction = 'none' WHERE org_id = @o AND code = @c", ("o", c.Org), ("c", code));
        }

        await Inv.RefusedAsync(await SetTargetAsync(c.Admin, code, null, 5m, (await TodayAsync(fx, c.Org)).AddDays(1)), 422, NoDirection, $"target on {code}");
        Assert.Equal(0L, await TargetCountAsync(c.Org));
    }

    [Fact] // RPT-14-AC5 / C-07: reports.view+export (no edit) is 403; reports.edit without work_orders.view is 403; reports.edit with work_orders.view at Site A only: Site B is 404, an org-wide target 403 (needs all sites), Site A succeeds; nothing else stored
    public async Task RPT14_AC5_GivenEditorsWithPartialSourceVerb_WhenTargetsSet_ThenSiteAndVerbGates()
    {
        var c = await CtxAsync(fx, "tgt-perm");
        var eff = (await TodayAsync(fx, c.Org)).AddDays(2);
        var viewer = await c.BaselineAsync(fx, "tgtaud", BaselineRoles.Auditor);
        var noSource = await c.PermsAsync(fx, "tgtnosrc", [], "reports.view", "reports.edit", "reports.export");
        var siteA = await c.PermsAsync(fx, "tgtsitea", [c.SiteA], "reports.view", "reports.edit", "reports.export", "work_orders.view");

        Assert.Equal(HttpStatusCode.Forbidden, (await SetTargetAsync(viewer.Client, Backlog, c.SiteA, 10m, eff)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SetTargetAsync(noSource.Client, Backlog, c.SiteA, 10m, eff)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SetTargetAsync(siteA.Client, Backlog, c.SiteB, 10m, eff)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SetTargetAsync(siteA.Client, Backlog, null, 10m, eff)).StatusCode);
        Assert.Equal(0L, await TargetCountAsync(c.Org));

        await Inv.OkAsync(await SetTargetAsync(siteA.Client, Backlog, c.SiteA, 10m, eff), "Site A editor sets Site A");
        Assert.Equal(1L, await TargetCountAsync(c.Org));
        Assert.DoesNotContain(await Inv.ListAsync(siteA.Client, $"{Targets}?kpi={Backlog}&history=true"), t => S(t, "siteId") == c.SiteB.ToString());
    }

    [Fact] // RPT-14 / contract 6: a target on a cost KPI (cost.downtime, needs_cost) needs work_orders.view_costs as well: refused (403) without it, accepted with it
    public async Task RPT14_Contract6_GivenCostKpi_WhenEditorWithoutViewCostsSets_Then403()
    {
        var c = await CtxAsync(fx, "tgt-cost");
        var eff = (await TodayAsync(fx, c.Org)).AddDays(2);
        var noCost = await c.PermsAsync(fx, "tgtnocost", [], "reports.view", "reports.edit", "reports.export", "work_orders.view", "assets.view");
        var withCost = await c.PermsAsync(fx, "tgtcost", [], "reports.view", "reports.edit", "reports.export", "work_orders.view", "assets.view", "work_orders.view_costs");

        Assert.Equal(HttpStatusCode.Forbidden, (await SetTargetAsync(noCost.Client, Downtime, c.SiteA, 500m, eff)).StatusCode);
        Assert.Equal(0L, await TargetCountAsync(c.Org));
        await Inv.OkAsync(await SetTargetAsync(withCost.Client, Downtime, c.SiteA, 500m, eff), "with view_costs");
    }

    // ================================================================================================ RAG from rule data (AC4) and no target (AC2)

    /// <summary>A target set today through the API, then back-dated as test setup (RQ7) so it is in force for closed periods.</summary>
    private async Task BackdatedTargetAsync(Ctx c, string code, decimal value, DateOnly from)
    {
        await Inv.OkAsync(await SetTargetAsync(c.Admin, code, c.SiteA, value, await TodayAsync(fx, c.Org)), $"set {code} {value}");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_target SET effective_from = @f WHERE org_id = @o AND site_id = @s AND effective_to IS NULL",
            ("f", from), ("o", c.Org), ("s", c.SiteA));
    }

    private static void AssertRag(JsonObject trend, DateOnly day, string? expected)
    {
        var p = Point(trend, day);
        Assert.True(p is not null, $"point {Day(day)} listed: {trend.ToJsonString()}");
        Assert.True(S(p, "rag") == expected, $"point {Day(day)} rag {expected ?? "null"}: {p!.ToJsonString()}");
    }

    [Fact] // RPT-14-AC4 (lower is better): band 10 percent from rule data, backlog target 10 at Site A: values 9, 10.5 and 12 read on, near (10.5 <= 11) and off; the trend lists the target
    public async Task RPT14_AC4_GivenLowerIsBetterTarget_WhenTrendRead_ThenOnNearOff()
    {
        var c = await CtxAsync(fx, "tgt-rag-down");
        var today = await TodayAsync(fx, c.Org);
        await PlantSnapshotAsync(fx, c.Org, Backlog, c.SiteA, today.AddDays(-5), 9m);
        await PlantSnapshotAsync(fx, c.Org, Backlog, c.SiteA, today.AddDays(-4), 10.5m);
        await PlantSnapshotAsync(fx, c.Org, Backlog, c.SiteA, today.AddDays(-3), 12m);
        await BackdatedTargetAsync(c, Backlog, 10m, today.AddDays(-10));

        var trend = await TrendOkAsync(c.Admin, Backlog, c.SiteA);
        AssertRag(trend, today.AddDays(-5), "on");
        AssertRag(trend, today.AddDays(-4), "near");
        AssertRag(trend, today.AddDays(-3), "off");
        Assert.Contains(Inv.Items(trend["target"]), t => N(t, "value") == 10m);
    }

    [Fact] // RPT-14-AC4 (higher is better): a direction-up KPI with target 95: values 96, 90 and 80 read on, near (90 >= 85.5) and off
    public async Task RPT14_AC4_GivenHigherIsBetterTarget_WhenTrendRead_ThenOnNearOff()
    {
        var c = await CtxAsync(fx, "tgt-rag-up");
        var today = await TodayAsync(fx, c.Org);
        var code = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string?>(cn, "SELECT code FROM app.kpi_definition WHERE direction = 'up' AND NOT needs_cost ORDER BY code LIMIT 1"));
        Assert.True(code is not null, "a seeded KPI is higher-is-better (direction up)");
        await PlantSnapshotAsync(fx, c.Org, code!, c.SiteA, today.AddDays(-5), 96m);
        await PlantSnapshotAsync(fx, c.Org, code!, c.SiteA, today.AddDays(-4), 90m);
        await PlantSnapshotAsync(fx, c.Org, code!, c.SiteA, today.AddDays(-3), 80m);
        await BackdatedTargetAsync(c, code!, 95m, today.AddDays(-10));
        Assert.Equal("higher_is_better", await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT direction FROM app.kpi_target WHERE effective_to IS NULL")));

        var trend = await TrendOkAsync(c.Admin, code!, c.SiteA);
        AssertRag(trend, today.AddDays(-5), "on");
        AssertRag(trend, today.AddDays(-4), "near");
        AssertRag(trend, today.AddDays(-3), "off");
    }

    [Fact] // RPT-14-AC2 / AC1: without a target in force (overdue has none; backlog's target starts today) the points carry no RAG and the trend's target list is empty for overdue
    public async Task RPT14_AC2_GivenNoTargetInForce_WhenTrendRead_ThenNoRag()
    {
        var c = await CtxAsync(fx, "tgt-none");
        var today = await TodayAsync(fx, c.Org);
        await PlantSnapshotAsync(fx, c.Org, Overdue, c.SiteA, today.AddDays(-2), 4m);
        await PlantSnapshotAsync(fx, c.Org, Backlog, c.SiteA, today.AddDays(-2), 4m);
        await Inv.OkAsync(await SetTargetAsync(c.Admin, Backlog, c.SiteA, 3m, today.AddDays(1)), "a future backlog target");

        var overdue = await TrendOkAsync(c.Admin, Overdue, c.SiteA);
        AssertRag(overdue, today.AddDays(-2), null);
        Assert.Empty(Inv.Items(overdue["target"]));
        AssertRag(await TrendOkAsync(c.Admin, Backlog, c.SiteA), today.AddDays(-2), null); // earlier periods: no target in force
    }

    [Fact] // RPT-14-AC10 (append-only): as ww_app the value, direction or effective date of a target cannot be changed (guard WW... or 42501) and DELETE is 42501; the row is unchanged
    public async Task RPT14_AC10_GivenTargetRow_WhenRawUpdateOrDeleteAsApp_ThenRefused()
    {
        var c = await CtxAsync(fx, "tgt-immutable");
        await Inv.OkAsync(await SetTargetAsync(c.Admin, Backlog, c.SiteA, 10m, (await TodayAsync(fx, c.Org)).AddDays(1)), "set");
        var before = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT to_jsonb(t)::text FROM app.kpi_target t"));

        foreach (var set in new[] { "value = 99", "direction = 'higher_is_better'", "effective_from = effective_from - 30" })
        {
            var ex = await fx.AsAppAsync(c.Org, cn => Sql.RaisesAsync(cn, $"UPDATE app.kpi_target SET {set}, row_version = row_version + 1"));
            Assert.True(ex.SqlState is ['W', 'W', ..] or Npgsql.PostgresErrorCodes.InsufficientPrivilege, $"SET {set}: {ex.SqlState} {ex.MessageText}");
        }

        Assert.Equal(Npgsql.PostgresErrorCodes.InsufficientPrivilege, (await fx.AsAppAsync(c.Org, cn => Sql.RaisesAsync(cn, "DELETE FROM app.kpi_target"))).SqlState);
        Assert.Equal(before, await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT to_jsonb(t)::text FROM app.kpi_target t")));
    }

    [Fact] // K297 (R1b E2E rerun finding): re-setting a target with the same start date replaces it; the replaced row (empty window) is not listed as current, only in history
    public async Task K297_GivenTargetResetOnSameStartDate_WhenListed_ThenOnlyTheNewValueIsCurrent()
    {
        var c = await CtxAsync(fx, "tgt-same-start");
        var from = (await TodayAsync(fx, c.Org)).AddDays(1);
        await Inv.OkAsync(await SetTargetAsync(c.Admin, Backlog, null, 35m, from), "first");
        await Inv.OkAsync(await SetTargetAsync(c.Admin, Backlog, null, 36m, from), "same start date");

        var current = await Inv.ListAsync(c.Admin, $"/api/v1/reports/targets?kpi={Backlog}");
        var row = Assert.Single(current, t => (string?)t["effectiveFrom"] == from.ToString("yyyy-MM-dd") && t["siteId"] is null);
        Assert.Equal(36m, (decimal)row["value"]!);
        var history = await Inv.ListAsync(c.Admin, $"/api/v1/reports/targets?kpi={Backlog}&history=true");
        Assert.Equal(2, history.Count(t => (string?)t["effectiveFrom"] == from.ToString("yyyy-MM-dd") && t["siteId"] is null));
    }
}
