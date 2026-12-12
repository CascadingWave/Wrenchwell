using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R2, the R1 carries on the library card and the trend (contract 0 and 1): RPT-08 AC6 (the card's latest carries the excluded counts
/// by reason and the SERVER-built line "7 records excluded (imported 5, excluded flag 2)"; a version with include_imported true counts the
/// imported orders and still excludes the flagged ones) and RPT-08 AC4 / C-04 (a trend window spanning two versions carries mixedRules true
/// and the markers "Definition vN from yyyy-MM-dd"; a window inside one version carries mixedRules false and its marker). Version dates are
/// back-dated and snapshot rows planted for setup only (RQ7). Floor fact (M043 ck_work_order_imported): an imported order is ALWAYS
/// kpi_excluded and source import, so the fixture's imported orders carry both flags and the count must name them once, under "imported";
/// whether include_imported can count them at all is an open ruling (reported). Red until R2 exists.
/// </summary>
public sealed class R2CardsTests(TestDatabase fx)
{
    // ================================================================================================ RPT-08 AC6

    [Fact] // RPT-08-AC6: 8 open orders at Site A (5 imported, 2 kpi_excluded, 1 plain), open since before yesterday: after the job the backlog card's latest reads value 1, excluded {imported 5, kpi_excluded 2} and excludedText "7 records excluded (imported 5, excluded flag 2)"; a version with include_imported true in force yesterday recomputes to 6 with only the 2 flagged excluded
    public async Task RPT08_AC6_GivenImportedAndFlaggedOrders_WhenCardRead_ThenExcludedCountsAndServerText()
    {
        var c = await CtxAsync(fx, "r2-card-excl");
        var ids = new List<Guid>();
        for (var i = 0; i < 8; i++) ids.Add(await OrderAtAsync(fx, c, siteB: false));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order_status_event SET occurred_at = occurred_at - interval '3 days' WHERE org_id = @o AND work_order_id = ANY(@w)",
            ("o", c.Org), ("w", ids.ToArray()));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET created_at = created_at - interval '3 days' WHERE org_id = @o AND id = ANY(@w)", ("o", c.Org), ("w", ids.ToArray()));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET imported = true, source = 'import', kpi_excluded = true WHERE org_id = @o AND id = ANY(@w)", ("o", c.Org), ("w", ids.Take(5).ToArray()));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET kpi_excluded = true WHERE org_id = @o AND id = ANY(@w)", ("o", c.Org), ("w", ids.Skip(5).Take(2).ToArray()));
        await RunSnapshotJobAsync(fx, c.Org);

        var card = (await KpiListAsync(c.Admin)).Single(k => S(k, "code") == Backlog);
        var latest = card["latest"] as JsonObject;
        Assert.True(latest is not null && N(latest, "value") == 1m, $"latest value 1: {card.ToJsonString()}");
        var excluded = latest!["excluded"] as JsonObject;
        Assert.True(excluded is not null && I(excluded, "imported") == 5 && I(excluded, "kpi_excluded") == 2, $"excluded counts: {latest.ToJsonString()}");
        Assert.Equal("7 records excluded (imported 5, excluded flag 2)", S(latest, "excludedText"));

        var today = await TodayAsync(fx, c.Org);
        var v2 = await DraftAndApproveAsync(c, Backlog, "include_imported", true, today);
        await BackdateAsync(c, Backlog, v2, today.AddDays(-2));
        var snap = await Inv.StatusAsync(await RecomputeAsync(c.Admin, Backlog, c.SiteA, today.AddDays(-1)), HttpStatusCode.OK, "recompute under include_imported");
        Assert.True(N(snap, "value") == 6m && I(snap, "versionNo") == v2, $"imported counted, flagged still excluded: {snap.ToJsonString()}");
        var stored = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<string>(cn, "SELECT excluded::text FROM app.kpi_snapshot WHERE id = @id", ("id", Inv.Id(snap))));
        var ex = JsonNode.Parse(stored) as JsonObject;
        Assert.True(I(ex, "kpi_excluded") == 2 && (I(ex, "imported") ?? 0) == 0, $"stored excluded: {stored}");
    }

    private async Task BackdateAsync(Ctx c, string code, int no, DateOnly from)
    {
        var v1 = await VersionIdAsync(fx, c.Org, code, 1);
        var vn = await VersionIdAsync(fx, c.Org, code, no);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_definition_version SET effective_from = @f, effective_to = NULL WHERE org_id = @o AND id = @v", ("f", from), ("o", c.Org), ("v", vn));
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.kpi_definition_version SET effective_from = @f0, effective_to = @t WHERE org_id = @o AND id = @v",
            ("f0", from.AddDays(-60)), ("t", from.AddDays(-1)), ("o", c.Org), ("v", v1));
    }

    // ================================================================================================ RPT-08 AC4 / C-04

    /// <summary>A planted day snapshot of <paramref name="code"/> at <paramref name="site"/> under version <paramref name="no"/> (RQ7).</summary>
    private async Task PlantAsync(Ctx c, string code, int no, DateOnly day, decimal value)
    {
        var def = await DefinitionIdAsync(fx, c.Org, code);
        var ver = await VersionIdAsync(fx, c.Org, code, no);
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.kpi_snapshot (org_id, id, kpi_definition_id, kpi_definition_version_id, scope_kind, site_id, period_kind, period_start, period_end,
                numerator, denominator, value, reason_code, excluded, excluded_count, not_available_count, computed_at, created_by)
            VALUES (@o, @id, @d, @v, 'site', @s, 'day', @p, @p, @val, NULL, @val, NULL, '{}'::jsonb, 0, 0, now() - interval '1 hour', @by)
            """, ("o", c.Org), ("id", Guid.CreateVersion7()), ("d", def), ("v", ver), ("s", c.SiteA), ("p", day), ("val", value), ("by", SystemActor.Id));
    }

    [Fact] // RPT-08-AC4 / C-04: version 2 of the overdue rule in force from three days ago: a 7-day Site A trend spanning both versions carries mixedRules true and the markers "Definition v1 from <date>" and "Definition v2 from <date>"; each point keeps its own version; a 2-day window inside version 2 carries mixedRules false and the v2 marker
    public async Task RPT08_AC4_GivenTrendSpanningTwoVersions_WhenRead_ThenMixedRulesAndDefinitionMarkers()
    {
        var c = await CtxAsync(fx, "r2-card-mixed");
        var today = await TodayAsync(fx, c.Org);
        var v2 = await DraftAndApproveAsync(c, Overdue, "grace_days", 2, today);
        var from2 = today.AddDays(-3);
        await BackdateAsync(c, Overdue, v2, from2);
        for (var d = 7; d >= 1; d--) await PlantAsync(c, Overdue, today.AddDays(-d) >= from2 ? v2 : 1, today.AddDays(-d), d);

        var wide = await TrendOkAsync(c.Admin, Overdue, c.SiteA, "day", 7);
        Assert.True(B(wide, "mixedRules") == true, $"mixed rules over two versions: {wide.ToJsonString()}");
        var labels = Inv.Items(wide["definitionMarkers"]).Select(m => S(m, "label")).ToList();
        Assert.Contains($"Definition v{v2} from {Day(from2)}", labels);
        Assert.Contains(labels, l => l is not null && l.StartsWith("Definition v1 from ", StringComparison.Ordinal));
        Assert.Equal(v2, I(Point(wide, today.AddDays(-1)), "versionNo"));
        Assert.Equal(1, I(Point(wide, today.AddDays(-5)), "versionNo"));

        var narrow = await TrendOkAsync(c.Admin, Overdue, c.SiteA, "day", 2);
        Assert.True(B(narrow, "mixedRules") == false, $"one version: no mixed rules: {narrow.ToJsonString()}");
        Assert.Contains($"Definition v{v2} from {Day(from2)}", Inv.Items(narrow["definitionMarkers"]).Select(m => S(m, "label")));
    }
}
