using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R2Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R2, RPT-18 (data-quality dashboard; contract 3: GET /reports/data-quality -> {asOf null, live true, byKind [{kind, label, open,
/// oldestDays}], bySite, ageBuckets, trend, notSetUp [{key, label "Not set up (WOM-46)"}]}). Live counts by kind (meter_outlier included: the
/// tenth kind), by site (from the subject asset) and by age in the SITE zone (an item detected at 03:00 UTC belongs to the previous Chicago
/// day), acknowledged items apart, the three WOM-46 tiles "Not set up", scope following the service (assets.view sites; a non-asset subject only
/// with every site), reports.view + a catalog verb + data_quality.view. QA assumption RD1: an age bucket item carries a label and an
/// open (or count) number, in the order 0-7, 8-30, 31-90, 91+; the acknowledged count is a top-level "acknowledged"; RD2 the
/// work-order measures of AC4 (dq_breakdown_no_code, dq_breakdown_no_time) are items {key, open|count} of "measures" (or "workOrders"). Ages are relative to today as the entry's are. Red until R2 exists.
/// </summary>
public sealed class R2DataQualityTests(TestDatabase fx)
{
    private static readonly string[] Viewer = ["reports.view", "reports.export", "data_quality.view", "assets.view"];

    private Task ItemAsync(Ctx c, string kind, Guid subject, DateTimeOffset detected, string status = "open", string subjectType = "asset") =>
        InsertAsync(fx, "data_quality_item", new JsonObject
        {
            ["org_id"] = c.Org, ["id"] = Guid.CreateVersion7(), ["kind"] = kind, ["subject_type"] = subjectType, ["subject_id"] = subject, ["detected_at"] = detected,
            ["detected_by_kind"] = "rule", ["status"] = status, ["status_reason"] = status == "open" ? null : "Checked by the planner (QA)",
            ["created_by"] = c.AdminId, ["updated_by"] = c.AdminId, ["created_at"] = detected,
        });

    /// <summary>A fresh asset at Site A (Room 1) or Site B (Garage): one live item per (kind, subject) is the floor rule (uq_data_quality_item_live).</summary>
    private static Task<Guid> AssetAtAsync(Ctx c, bool siteB = false) =>
        R4Assets.CreateAssetAsync(c.Admin, R4Assets.NewAsset(siteB ? c.X.S.MotorClass : c.X.S.PumpClass, siteB ? c.X.S.Site2Room : c.X.S.Room1, Guid.NewGuid().ToString("N"), "DQ-" + Hex(8)));

    private static async Task<JsonObject> DashboardAsync(ApiClient c, string query = "") =>
        await Inv.StatusAsync(await c.GetAsync(DataQuality + query), HttpStatusCode.OK, "GET /reports/data-quality");

    private static int Open(JsonObject board, string kind) =>
        Inv.Items(board["byKind"]).Where(k => S(k, "kind") == kind).Select(k => I(k, "open") ?? 0).SingleOrDefault();

    private static int Bucket(JsonObject b) => I(b, "open") ?? I(b, "count") ?? -1;

    /// <summary>The instant N site-local days before today at noon in Chicago.</summary>
    private static DateTimeOffset DaysAgo(DateOnly today, int days)
    {
        var d = today.AddDays(-days);
        return Chi(d.Year, d.Month, d.Day, 12);
    }

    [Fact] // RPT-18-AC1: Site A open items: duplicate_serial at 03:00 UTC yesterday (site-local the day before: 2 days old), 10 and 45 days; catch_all_asset 5 and 100 days; meter_outlier 1 day; Site B 4 missing_field; 2 acknowledged at Site A. A Site A viewer reads duplicate_serial 3, catch_all_asset 2, meter_outlier 1, ages 0-7: 3, 8-30: 1, 31-90: 1, 91+: 1, no Site B items, live with no as-of
    public async Task RPT18_AC1_GivenItemsAtTwoSites_WhenSiteAViewerReads_ThenCountsByKindAndSiteLocalAge()
    {
        var c = await CtxAsync(fx, "r2-dq-counts");
        var today = await TodayAsync(fx, c.Org);
        var a = new List<Guid>();
        for (var i = 0; i < 3; i++) a.Add(await AssetAtAsync(c));
        var yesterday = today.AddDays(-1);
        await ItemAsync(c, "duplicate_serial", a[0], new DateTimeOffset(yesterday.Year, yesterday.Month, yesterday.Day, 3, 0, 0, TimeSpan.Zero));
        await ItemAsync(c, "duplicate_serial", a[1], DaysAgo(today, 10));
        await ItemAsync(c, "duplicate_serial", a[2], DaysAgo(today, 45));
        await ItemAsync(c, "catch_all_asset", a[0], DaysAgo(today, 5));
        await ItemAsync(c, "catch_all_asset", a[1], DaysAgo(today, 100));
        await ItemAsync(c, "meter_outlier", a[0], DaysAgo(today, 1));
        for (var i = 0; i < 4; i++) await ItemAsync(c, "missing_field", await AssetAtAsync(c, siteB: true), DaysAgo(today, 3));
        for (var i = 0; i < 2; i++) await ItemAsync(c, "similar_name", a[i], DaysAgo(today, 3), status: "acknowledged");
        var viewer = await c.PermsAsync(fx, "dqa", [c.SiteA], Viewer);

        var board = await DashboardAsync(viewer.Client);

        Assert.Equal(3, Open(board, "duplicate_serial"));
        Assert.Equal(2, Open(board, "catch_all_asset"));
        Assert.Equal(1, Open(board, "meter_outlier"));
        Assert.Equal(0, Open(board, "missing_field"));
        Assert.Equal(0, Open(board, "similar_name"));
        Assert.Equal([3, 1, 1, 1], Inv.Items(board["ageBuckets"]).Select(Bucket).ToArray());
        Assert.True(B(board, "live") == true && board["asOf"] is null, $"live, no as-of: {board.ToJsonString()}");
        Assert.DoesNotContain(c.SiteB.ToString(), Inv.Items(board["bySite"]).Select(s => S(s, "siteId")));
        Assert.True(I(board, "acknowledged") == 2, $"acknowledged, not fixed: 2, shown apart: {board.ToJsonString()}");
    }

    [Fact] // RPT-18-AC3 / change set 6: the placeholder-notes, parts-not-issued and required-fields tiles read "Not set up (WOM-46)" (three, never 0); an item of a kind with no label is shown under its raw code and counted
    public async Task RPT18_AC3_GivenNoWom46_WhenDashboardRead_ThenThreeNotSetUpTiles()
    {
        var c = await CtxAsync(fx, "r2-dq-notsetup");
        var board = await DashboardAsync(c.Admin);

        var tiles = Inv.Items(board["notSetUp"]);
        Assert.Equal(3, tiles.Length);
        Assert.All(tiles, t => Assert.True((S(t, "label") ?? string.Empty).Contains("Not set up", StringComparison.Ordinal) && (S(t, "label") ?? string.Empty).Contains("WOM-46", StringComparison.Ordinal),
            $"tile label: {t.ToJsonString()}"));
        Assert.All(tiles, t => Assert.True(t["value"] is null && t["open"] is null, $"no figure on a not-set-up tile: {t.ToJsonString()}"));
    }

    [Fact] // RPT-18-AC5: a viewer with data_quality.view and assets.view at Site A only never sees an item with a non-asset subject (that needs every site) nor Site B items; a user without data_quality.view is refused (403); an administrator sees the non-asset item
    public async Task RPT18_AC5_GivenScopedViewers_WhenDashboardRead_ThenScopeFollowsTheService()
    {
        var c = await CtxAsync(fx, "r2-dq-scope");
        var today = await TodayAsync(fx, c.Org);
        await ItemAsync(c, "import_warning", Guid.CreateVersion7(), DaysAgo(today, 2), subjectType: "import_batch");
        await ItemAsync(c, "tag_reuse", c.X.Site2Asset, DaysAgo(today, 2));
        var siteA = await c.PermsAsync(fx, "dqsa", [c.SiteA], Viewer);
        var noDq = await c.PermsAsync(fx, "dqno", [], "reports.view", "reports.export", "assets.view");

        var board = await DashboardAsync(siteA.Client);
        Assert.Equal(0, Open(board, "import_warning"));
        Assert.Equal(0, Open(board, "tag_reuse"));
        Assert.Equal(HttpStatusCode.Forbidden, (await noDq.Client.GetAsync(DataQuality)).StatusCode);
        Assert.Equal(1, Open(await DashboardAsync(c.Admin), "import_warning"));
        Assert.Equal(1, Open(await DashboardAsync(c.Admin), "tag_reuse"));
    }

    [Fact] // RPT-18-AC2 / AC8: the trend comes from dq.open_by_kind snapshots (as of); a live count moves with an acknowledgement through the existing service (it leaves the open count) while the dashboard performs no write
    public async Task RPT18_AC2_GivenSnapshotsAndAnAcknowledgement_WhenRead_ThenTrendFromSnapshotsAndLiveCountMoves()
    {
        var c = await CtxAsync(fx, "r2-dq-trend");
        var today = await TodayAsync(fx, c.Org);
        for (var i = 3; i >= 1; i--) await PlantSnapshotAsync(fx, c.Org, DqOpen, null, today.AddDays(-i), 8 - i);
        await ItemAsync(c, "duplicate_serial", await AssetAtAsync(c), DaysAgo(today, 4));
        await ItemAsync(c, "duplicate_serial", await AssetAtAsync(c), DaysAgo(today, 4));
        var audits = await fx.CountAsync(c.Org, "SELECT count(*) FROM audit.audit_event");

        var board = await DashboardAsync(c.Admin);
        var trend = board["trend"] is JsonObject t ? Inv.Items(t["points"]) : Inv.Items(board["trend"]);
        Assert.Equal([5m, 6m, 7m], trend.Select(p => N(p, "value") ?? -1m).TakeLast(3).ToArray());
        Assert.Equal(2, Open(board, "duplicate_serial"));
        Assert.Equal(audits, await fx.CountAsync(c.Org, "SELECT count(*) FROM audit.audit_event"));

        await fx.SuperExecWithoutTriggersAsync("UPDATE app.data_quality_item SET status = 'acknowledged', status_reason = 'Known duplicate (QA)' WHERE org_id = @o AND id = (SELECT id FROM app.data_quality_item WHERE org_id = @o LIMIT 1)",
            ("o", c.Org));
        Assert.Equal(1, Open(await DashboardAsync(c.Admin), "duplicate_serial"));
    }

    [Fact] // RPT-18-AC4: 5 closed unplanned orders: 2 with no failure code on any line, 1 with failure_time_unknown, 1 with a code and a time, 1 kpi_excluded without a code: the dashboard (or its work-order measures) shows no-code 2 with kpi_excluded 1 counted and no-time 1; no order is modified
    public async Task RPT18_AC4_GivenUnplannedOrders_WhenFailureCodeAndTimeMeasuresRead_ThenTwoAndOne()
    {
        var f = await FixtureAsync(fx, "dq-wo", ownSite: false);
        var (a, _) = await AssetAsync(fx, f, "DQ pump");
        var code = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.failure_code (org_id, id, kind, code, label, created_by, updated_by) VALUES (@o, @id, 'cause', @c, 'Seal leak (QA)', @a, @a)
            """, ("o", f.Org), ("id", code), ("c", "qa_" + Hex(8).ToLowerInvariant()), ("a", f.C.AdminId));
        var at = DateTimeOffset.UtcNow.AddDays(-3);
        var level = new JsonObject { ["closeout_level"] = "breakdown", ["first_completed_at"] = at, ["first_closed_at"] = at };
        await OrderAsync(fx, f, level, Line(a, at.AddHours(-2)));
        await OrderAsync(fx, f, level, Line(a, at.AddHours(-2)));
        await OrderAsync(fx, f, level, Line(a, unknown: true, cause: code));
        await OrderAsync(fx, f, level, Line(a, at.AddHours(-2), cause: code));
        await OrderAsync(fx, f, Merge(level, new JsonObject { ["kpi_excluded"] = true }), Line(a, at.AddHours(-2)));
        var rv = await fx.CountAsync(f.Org, "SELECT coalesce(sum(row_version), 0) FROM app.work_order WHERE site_id = @s", ("s", f.Site));

        var text = (await DashboardAsync(f.Admin)).ToJsonString();

        Assert.Contains("breakdown_no_code", text, StringComparison.Ordinal);
        Assert.Contains("breakdown_no_time", text, StringComparison.Ordinal);
        var board = JsonNode.Parse(text) as JsonObject;
        var measures = Inv.AllKeys(board).Contains("measures") ? Inv.Items(board!["measures"]) : Inv.Items(board!["workOrders"]);
        int Of(string key) => measures.Where(m => (S(m, "key") ?? S(m, "kind") ?? string.Empty).EndsWith(key, StringComparison.Ordinal)).Select(m => I(m, "open") ?? I(m, "count") ?? I(m, "value") ?? -1).SingleOrDefault(-1);
        Assert.Equal(2, Of("breakdown_no_code"));
        Assert.Equal(1, Of("breakdown_no_time"));
        Assert.Equal(rv, await fx.CountAsync(f.Org, "SELECT coalesce(sum(row_version), 0) FROM app.work_order WHERE site_id = @s", ("s", f.Site)));
    }
}
