using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R3a: the report builder (RPT-02; r3_contract.md sections 0 and 3; QA decision R3Q4). An allow-listed composer: no SQL text from the
/// client; unknown column 422 column_unknown; a cost column without the cost verb 422 column_cost_forbidden; an out-of-site site filter 404;
/// a date column with a text operator 422 operator_invalid; group-by and aggregates; the row cap from rule reporting.query (truncated said);
/// reports.create needed (403). The query timeout (422 query_timeout) is proved structurally (statement_timeout from reporting.query
/// timeout_seconds, Run6RoundR3Tests) because a deterministic slow query is not feasible here. Red until R3 exists.
/// </summary>
public sealed class R3BuilderTests(TestDatabase fx)
{
    private const string Wo = "ds_work_orders";

    private static decimal SumOf(JsonObject[] rows, string pattern) =>
        rows.Sum(r => r.Where(kv => System.Text.RegularExpressions.Regex.IsMatch(kv.Key, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .Select(kv => kv.Value is JsonValue v && v.TryGetValue<decimal>(out var d) ? d : 0m).FirstOrDefault());

    private async Task<(R2Fix.Fx F, Inv.U Planner)> PlannerAsync(string key)
    {
        var f = await R2Fix.FixtureAsync(fx, "r3b-" + key, ownSite: false);
        var planner = await f.C.PermsAsync(fx, "builder", [f.C.SiteA], "reports.view", "reports.create", "work_orders.view");
        return (f, planner);
    }

    [Fact] // RPT-02-AC1: group by priority with count and sum(estimated_hours) over status in (approved, scheduled): counts sum to the 6 filtered Site A orders, hours to 12; live; only the Site A rows of a Site A planner
    public async Task RPT02_AC1_GivenOpenOrders_WhenGroupedByPriority_ThenCountsSumToFilteredOrders()
    {
        var (f, planner) = await PlannerAsync("group");
        await OpenOrdersAsync(fx, f, 4, siteB: false);
        await OpenOrdersAsync(fx, f, 2, siteB: false, new JsonObject { ["status"] = "scheduled" });
        // Run 6 test fix: an on_hold order carries prior_status (ck_work_order_hold_prior)
        await OpenOrdersAsync(fx, f, 1, siteB: false, new JsonObject { ["status"] = "on_hold", ["prior_status"] = "approved" });
        await OpenOrdersAsync(fx, f, 3, siteB: true);

        var res = await BuildAsync(planner.Client, Spec(Wo, ["priority"], [F("status", "in", new[] { "approved", "scheduled" })], groupBy: "priority",
            aggregates: [new { column = "number", fn = "count" }, new { column = "estimated_hours", fn = "sum" }]));
        var run = await Inv.StatusAsync(res, HttpStatusCode.OK, "grouped builder run");
        var rows = RunRows(run);

        Assert.NotEmpty(rows);
        Assert.Equal(6m, SumOf(rows, "count"));
        Assert.Equal(12m, SumOf(rows, "sum|hours"));
        Assert.True(B(run, "live") == true, "a builder run is live");
    }

    [Fact] // RPT-02-AC2 / orchestrator ruling: a body carrying SQL text is refused (422 or 400), a column named "status; drop table x" is 422 column_unknown; nothing runs
    public async Task RPT02_AC2_GivenSqlTextOrInjectedColumn_WhenPosted_ThenRefused()
    {
        var (_, planner) = await PlannerAsync("nosql");
        var withSql = Spec(Wo, ["number"]);
        withSql["sql"] = "select * from app.app_user";
        var withExpr = Spec(Wo, ["number"]);
        withExpr["expression"] = "1=1 OR true";

        var a = await BuildAsync(planner.Client, withSql);
        var b = await BuildAsync(planner.Client, withExpr);

        Assert.True((int)a.StatusCode is 422 or 400, $"a sql property is refused: {(int)a.StatusCode} {await a.Content.ReadAsStringAsync()}");
        Assert.True((int)b.StatusCode is 422 or 400, $"a raw expression property is refused: {(int)b.StatusCode} {await b.Content.ReadAsStringAsync()}");
        await RefusedCodeAsync(await BuildAsync(planner.Client, Spec(Wo, ["status; drop table x"])), 422, "column_unknown", "injected column");
        await RefusedCodeAsync(await BuildAsync(planner.Client, Spec(Wo, ["number"], [F("status; drop table x", "eq", "approved")])), 422, "column_unknown", "injected filter column");
    }

    [Fact] // K322 (R3b E2E finding): the asset dataset's Status column declares the M008 vocabulary, so an unknown value (e.g. "active") is 422 filter_value_invalid and a valid one runs
    public async Task K322_GivenAssetStatusFilter_WhenUnknownOrValidValue_Then422OrRuns()
    {
        var f = await R2Fix.FixtureAsync(fx, "r3b-k322", ownSite: false);
        var planner = await f.C.PermsAsync(fx, "builder", [f.C.SiteA], "reports.view", "reports.create", "assets.view");
        await RefusedCodeAsync(await BuildAsync(planner.Client, Spec("ds_assets", ["asset_number"], [F("status", "eq", "active")])), 422, "filter_value_invalid", "unknown asset status");
        var ok = await BuildAsync(planner.Client, Spec("ds_assets", ["asset_number"], [F("status", "eq", "in_service")]));
        Assert.True(ok.IsSuccessStatusCode, $"in_service runs: {(int)ok.StatusCode} {await ok.Content.ReadAsStringAsync()}");
    }

    [Fact] // RPT-02-AC3 / orchestrator ruling: an unknown column is 422 column_unknown; contains on a date column is 422 operator_invalid; no partial result
    public async Task RPT02_AC3_GivenUnknownColumnOrBadOperator_WhenRun_Then422Named()
    {
        var (_, planner) = await PlannerAsync("validate");

        var unknown = await RefusedCodeAsync(await BuildAsync(planner.Client, Spec(Wo, ["number", "no_such_column"])), 422, "column_unknown", "unknown column");
        var op = await RefusedCodeAsync(await BuildAsync(planner.Client, Spec(Wo, ["number"], [F("due_date", "contains", "2026")])), 422, "operator_invalid", "contains on a date");
        await RefusedCodeAsync(await BuildAsync(planner.Client, Spec("ds_no_such_dataset", ["number"])), 422, "dataset", "unknown dataset");

        Assert.DoesNotContain("\"rows\"", unknown, StringComparison.Ordinal);
        Assert.DoesNotContain("\"rows\"", op, StringComparison.Ordinal);
    }

    [Fact] // RPT-02-AC4 / orchestrator ruling: a cost column without work_orders.view_costs is 422 column_cost_forbidden (stock average_unit_cost); the Administrator gets it
    public async Task RPT02_AC4_GivenCostColumnWithoutVerb_WhenRun_Then422CostForbidden()
    {
        var c = await CtxAsync(fx, "r3b-cost");
        var x = c.I;
        var (_, main) = await Inv.StoreroomAsync(fx, x, x.SiteA);
        await Inv.ReceiveOkAsync(x.Admin, await Inv.PartAsync(x), main, 2m, x.Each, 3.3333m);
        var plain = await c.PermsAsync(fx, "costless", [], "reports.view", "reports.create", "inventory.view");

        await RefusedCodeAsync(await BuildAsync(plain.Client, Spec("ds_stock", ["part", "on_hand", "average_unit_cost"])), 422, "column_cost_forbidden", "cost column without the verb");
        var ok = await Inv.StatusAsync(await BuildAsync(c.Admin, Spec("ds_stock", ["part", "on_hand", "average_unit_cost"])), HttpStatusCode.OK, "administrator cost column");
        Assert.Contains("3.3333", ok.ToJsonString(), StringComparison.Ordinal);
        // the same spec without the cost column runs for the caller (the picker simply has no cost column)
        await Inv.StatusAsync(await BuildAsync(plain.Client, Spec("ds_stock", ["part", "on_hand"])), HttpStatusCode.OK, "no cost column");
    }

    [Fact] // RPT-02-AC5 / orchestrator ruling: a Site B site filter of a Site A caller answers 404 (missing-record body), never an empty result
    public async Task RPT02_AC5_GivenOutOfSiteFilter_WhenRun_Then404()
    {
        var (f, planner) = await PlannerAsync("site");
        await OpenOrdersAsync(fx, f, 1, siteB: true);

        var cross = await Inv.NotFoundBodyAsync(await BuildAsync(planner.Client, Spec(Wo, ["number"], [F("site", "eq", f.C.SiteB)])), "Site B filter");
        var missing = await Inv.NotFoundBodyAsync(await BuildAsync(planner.Client, Spec(Wo, ["number"], [F("site", "eq", Guid.CreateVersion7())])), "unknown site filter");

        Assert.Equal(missing, cross);
    }

    [Fact] // RPT-02-AC6 / C-08: with reporting.query max_rows 2, three matching rows answer 2 rows, total 3, truncated (rule data, not a literal)
    public async Task RPT02_AC6_GivenRowCapRule_WhenMoreRowsMatch_ThenTruncated()
    {
        var (f, planner) = await PlannerAsync("cap");
        await OpenOrdersAsync(fx, f, 3, siteB: false);
        await RulesAsync(fx, f.C, "reporting.query", ("max_rows", 2), ("timeout_seconds", 15));

        var run = await Inv.StatusAsync(await BuildAsync(planner.Client, Spec(Wo, ["number", "status"])), HttpStatusCode.OK, "capped run");

        Assert.Equal(2, RunRows(run).Length);
        Assert.True(I(run, "total") == 3 && B(run, "truncated") == true && I(run, "maxRows") == 2, $"truncated with total and cap: {run.ToJsonString()}");
    }

    [Fact] // RPT-02-AC9: a caller with reports.view but not reports.create is refused 403 and nothing is stored; no session is 401
    public async Task RPT02_AC9_GivenNoCreateVerb_WhenBuilderPosted_Then403()
    {
        var (f, _) = await PlannerAsync("perm");
        var viewer = await f.C.PermsAsync(fx, "builderview", [], "reports.view", "work_orders.view");
        var anon = new ApiClient(fx.Api);

        Assert.Equal(HttpStatusCode.Forbidden, (await BuildAsync(viewer.Client, Spec(Wo, ["number"]))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await BuildAsync(anon, Spec(Wo, ["number"]))).StatusCode);
        Assert.Equal(0L, await fx.CountAsync(f.Org, "SELECT count(*) FROM app.saved_report"));
    }

    [Fact] // RPT-02-AC10: the builder spec reproducing RW-WO-01 (open orders) returns the same rows as the catalog run for the same caller
    public async Task RPT02_AC10_GivenSpecOfCatalogReport_WhenBothRun_ThenSameRows()
    {
        var (f, planner) = await PlannerAsync("sibling");
        await OpenOrdersAsync(fx, f, 3, siteB: false);
        await OpenOrdersAsync(fx, f, 1, siteB: false, new JsonObject { ["status"] = "closed" });

        var catalog = await RunOkAsync(planner.Client, "RW-WO-01");
        var built = await Inv.StatusAsync(await BuildAsync(planner.Client, Spec(Wo, ["number"],
            [F("status", "in", new[] { "draft", "pending_approval", "approved", "planned", "scheduled", "in_progress", "on_hold" })])), HttpStatusCode.OK, "builder twin");

        static string[] Numbers(JsonObject run) => [.. RunRows(run).Select(r => S(r, "number") ?? string.Empty).Order(StringComparer.Ordinal)];
        Assert.Equal(Numbers(catalog), Numbers(built));
        Assert.Equal(3, Numbers(built).Length);
    }
}
