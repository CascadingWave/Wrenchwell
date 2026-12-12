using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R2Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R2, RPT-27 (budgets; contract 2: app.report_budget in M070, routes GET/POST /reports/budgets, POST /reports/budgets/{id}/retire,
/// GET /reports/budgets/vs-actual). QA assumptions (contract 2 names no field): RB1 the write body is {siteId, periodStart (first of the month),
/// category, amountUsd, note, reason}; a POST for a live key REPLACES it (retire previous + insert, contract 2; the entry's 409 is superseded)
/// with reporting.budget.set carrying old and new amounts; RB2 vs-actual takes siteId and month (the first day, yyyy-MM-dd) and answers rows
/// (bare array or {rows}/{items}) of {category, budgetUsd, actualUsd, varianceUsd, variancePct, notSetUp} with a "total" row; RB3 variance =
/// actual minus budget (the entry's fixture: other -300.00, total -300.00). Permissions (C-07): reports.administer PLUS work_orders.view_costs at
/// the site for set, retire and read. Red until R2 exists.
/// </summary>
public sealed class R2BudgetTests(TestDatabase fx)
{
    private static readonly DateOnly March = new(2026, 3, 1);

    private static Dictionary<string, object?> Body(Guid site, string category, decimal amount, DateOnly? period = null, string? reason = null) => new()
    {
        ["siteId"] = site, ["periodStart"] = Day(period ?? March), ["category"] = category, ["amountUsd"] = amount, ["note"] = "Plant plan (QA)", ["reason"] = reason,
    };

    private static Task<HttpResponseMessage> SetAsync(ApiClient c, Dictionary<string, object?> body) => WriteAsync(c, Budgets, body);

    private static async Task<JsonObject> SetOkAsync(ApiClient c, Dictionary<string, object?> body) => await Inv.OkAsync(await SetAsync(c, body), "set budget");

    private Task<long> LiveRowsAsync(Guid org, Guid site) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.report_budget WHERE site_id = @s AND retired_at IS NULL", ("s", site));

    private static JsonObject[] Rows(JsonNode? n) => n is JsonArray a ? [.. a.OfType<JsonObject>()] : Inv.Items(n);

    private static async Task<JsonObject[]> VsActualAsync(ApiClient c, Guid site, DateOnly month)
    {
        var res = await c.GetAsync($"{VsActual}?siteId={site}&month={Day(month)}");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"vs-actual: {(int)res.StatusCode} {text}");
        return Rows(JsonNode.Parse(text));
    }

    private static JsonObject Cat(JsonObject[] rows, string category) =>
        rows.SingleOrDefault(r => S(r, "category") == category) ?? throw new Xunit.Sdk.XunitException($"category {category} listed: {new JsonArray(rows.Select(r => (JsonNode)Clone(r)).ToArray()).ToJsonString()}");

    // ================================================================================================ AC1 set

    [Fact] // RPT-27-AC1: an Administrator enters March 2026 labor 10000.00, parts 4000.00, other 1000.00: three live rows (period_start 2026-03-01, created_by), three reporting.budget.set events; a Supervisor (reports.view, create, export, view_costs, no administer) is refused 403 and nothing is stored
    public async Task RPT27_AC1_GivenAdministrator_WhenBudgetsEntered_ThenRowsAndEventsAndSupervisorRefused()
    {
        var c = await CtxAsync(fx, "r2-bud-set");
        var seq = await SeqAsync(fx, c.Org);
        foreach (var (cat, amount) in new[] { ("labor", 10000.00m), ("parts", 4000.00m), ("other", 1000.00m) })
            await SetOkAsync(c.Admin, Body(c.SiteA, cat, amount));

        Assert.Equal(3L, await LiveRowsAsync(c.Org, c.SiteA));
        Assert.Equal(3L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.report_budget WHERE period_start = @p AND created_by = @a", ("p", March), ("a", c.AdminId)));
        Assert.Equal(3L, await AuditSinceAsync(fx, c.Org, BudgetSet, seq));
        Assert.Contains("10000", await AuditTextAsync(fx, c.Org, BudgetSet, seq), StringComparison.Ordinal);

        var sup = await c.BaselineAsync(fx, "budsup", BaselineRoles.Supervisor);
        Assert.Equal(HttpStatusCode.Forbidden, (await SetAsync(sup.Client, Body(c.SiteB, "labor", 5.00m))).StatusCode);
        Assert.Equal(0L, await LiveRowsAsync(c.Org, c.SiteB));
    }

    [Fact] // RPT-27-AC1 / C-07: reports.administer WITHOUT work_orders.view_costs at the site is refused for set and read; view_costs at Site A only is refused (404 or 403) for Site B
    public async Task RPT27_AC1_GivenAdministerWithoutCostRight_WhenSetOrRead_ThenRefused()
    {
        var c = await CtxAsync(fx, "r2-bud-perm");
        var noCost = await c.PermsAsync(fx, "budnocost", [], "reports.view", "reports.administer", "work_orders.view");
        var siteA = await c.PermsAsync(fx, "budsitea", [c.SiteA], "reports.view", "reports.administer", "work_orders.view", "work_orders.view_costs");

        Assert.Equal(HttpStatusCode.Forbidden, (await SetAsync(noCost.Client, Body(c.SiteA, "labor", 10.00m))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noCost.Client.GetAsync($"{Budgets}?siteId={c.SiteA}&from=2026-01-01&to=2026-12-31")).StatusCode);
        Assert.Contains((await SetAsync(siteA.Client, Body(c.SiteB, "labor", 10.00m))).StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.Forbidden });
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.report_budget"));
        await SetOkAsync(siteA.Client, Body(c.SiteA, "labor", 10.00m));
        Assert.Equal(1L, await LiveRowsAsync(c.Org, c.SiteA));
    }

    // ================================================================================================ AC2 / AC3 / AC8 budget vs actual

    [Fact] // RPT-27-AC2 / AC8: March budgets 10000 / 4000 / 1000 against actuals labor 9400.00 (one order frozen 2026-04-01 03:30 UTC = 31 March 22:30 CDT counts in March), parts 4600.00, other 700.00: labor -600.00 (-6.0 percent), parts +600.00 (+15.0), other -300.00 (-30.0), total budget 15000.00, actual 14700.00, variance -300.00 (-2.0 percent); an order frozen 1 April 01:00 CDT is April's
    public async Task RPT27_AC2_GivenBudgetsAndFrozenActuals_WhenVsActualRead_ThenEntryVariances()
    {
        var f = await FixtureAsync(fx, "bud-vs", ownSite: false);
        var c = f.C;
        foreach (var (cat, amount) in new[] { ("labor", 10000.00m), ("parts", 4000.00m), ("other", 1000.00m) })
            await SetOkAsync(c.Admin, Body(c.SiteA, cat, amount));
        var (a, _) = await AssetAsync(fx, f, "Budget pump");
        JsonObject Cost(DateTimeOffset at, decimal labor, decimal? parts, decimal other) => new()
        {
            ["labor_cost"] = labor, ["parts_cost"] = parts, ["other_cost"] = other, ["total_cost"] = labor + (parts ?? 0m) + other, ["cost_frozen_at"] = at,
            ["first_completed_at"] = at.AddHours(-1), ["first_closed_at"] = at,
        };
        await OrderAsync(fx, f, Cost(new DateTimeOffset(2026, 3, 10, 15, 0, 0, TimeSpan.Zero), 9000.00m, 4600.00m, 700.00m), Line(a));
        await OrderAsync(fx, f, Cost(new DateTimeOffset(2026, 4, 1, 3, 30, 0, TimeSpan.Zero), 400.00m, 0.00m, 0.00m), Line(a));
        await OrderAsync(fx, f, Cost(new DateTimeOffset(2026, 4, 1, 6, 0, 0, TimeSpan.Zero), 999.00m, 0.00m, 0.00m), Line(a));

        var rows = await VsActualAsync(c.Admin, c.SiteA, March);

        void Is(string cat, decimal budget, decimal actual, decimal variance, decimal pct)
        {
            var r = Cat(rows, cat);
            Assert.True(N(r, "budgetUsd") == budget && N(r, "actualUsd") == actual && N(r, "varianceUsd") == variance, $"{cat}: {r.ToJsonString()}");
            Assert.True(Math.Round(N(r, "variancePct") ?? 999m, 1, MidpointRounding.AwayFromZero) == pct, $"{cat} percent {pct}: {r.ToJsonString()}");
        }

        Is("labor", 10000.00m, 9400.00m, -600.00m, -6.0m);
        Is("parts", 4000.00m, 4600.00m, 600.00m, 15.0m);
        Is("other", 1000.00m, 700.00m, -300.00m, -30.0m);
        Is("total", 15000.00m, 14700.00m, -300.00m, -2.0m);
    }

    [Fact] // RPT-27-AC3: Site B without budgets reads notSetUp (no variance, never 0.00); a parts budget of 0.00 with actual 120.00 shows variance +120.00 and no percent (zero budget)
    public async Task RPT27_AC3_GivenNoBudgetAndZeroBudget_WhenVsActualRead_ThenNotSetUpAndNoPercent()
    {
        var f = await FixtureAsync(fx, "bud-zero", ownSite: false);
        var c = f.C;
        await SetOkAsync(c.Admin, Body(c.SiteA, "parts", 0.00m));
        var (a, _) = await AssetAsync(fx, f, "Zero budget pump");
        await OrderAsync(fx, f, new JsonObject
        {
            ["labor_cost"] = 0.00m, ["parts_cost"] = 120.00m, ["other_cost"] = 0.00m, ["total_cost"] = 120.00m, ["cost_frozen_at"] = new DateTimeOffset(2026, 3, 12, 15, 0, 0, TimeSpan.Zero),
            ["first_completed_at"] = new DateTimeOffset(2026, 3, 12, 14, 0, 0, TimeSpan.Zero), ["first_closed_at"] = new DateTimeOffset(2026, 3, 12, 15, 0, 0, TimeSpan.Zero),
        }, Line(a));

        var parts = Cat(await VsActualAsync(c.Admin, c.SiteA, March), "parts");
        Assert.True(N(parts, "varianceUsd") == 120.00m && parts["variancePct"] is null, $"zero budget: variance +120.00, no percent: {parts.ToJsonString()}");

        var siteB = await VsActualAsync(c.Admin, c.SiteB, March);
        Assert.NotEmpty(siteB);
        Assert.All(siteB, r => Assert.True(B(r, "notSetUp") == true && r["varianceUsd"] is null && r["budgetUsd"] is null, $"Site B not set up: {r.ToJsonString()}"));
    }

    // ================================================================================================ AC4 replace and retire

    [Fact] // RPT-27-AC4: replacing labor 10000.00 by 10500.00 (with a reason) retires the old row and inserts the new one in one unit of work; reporting.budget.set carries old 10000.00, new 10500.00 and the reason; retire with a reason sets retired_at and keeps the row (reporting.budget.retired); retire without a reason is 422; no DELETE route
    public async Task RPT27_AC4_GivenLiveBudget_WhenReplacedAndRetired_ThenHistoryKeptAndAudited()
    {
        var c = await CtxAsync(fx, "r2-bud-edit");
        await SetOkAsync(c.Admin, Body(c.SiteA, "labor", 10000.00m));
        var seq = await SeqAsync(fx, c.Org);

        var replaced = await SetOkAsync(c.Admin, Body(c.SiteA, "labor", 10500.00m, reason: "Second shift added (QA)"));

        Assert.Equal(1L, await LiveRowsAsync(c.Org, c.SiteA));
        Assert.Equal(2L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.report_budget WHERE site_id = @s AND category = 'labor'", ("s", c.SiteA)));
        var text = await AuditTextAsync(fx, c.Org, BudgetSet, seq);
        Assert.True(text.Contains("10000", StringComparison.Ordinal) && text.Contains("10500", StringComparison.Ordinal) && text.Contains("Second shift added (QA)", StringComparison.Ordinal),
            $"old, new and reason audited: {text}");

        var id = Inv.Id(replaced);
        await Inv.RefusedAsync(await WriteAsync(c.Admin, $"{Budgets}/{id}/retire", new { reason = (string?)null }), 422, "reason_required", "retire without a reason");
        var seq2 = await SeqAsync(fx, c.Org);
        await Inv.OkAsync(await WriteAsync(c.Admin, $"{Budgets}/{id}/retire", new { reason = "Budget withdrawn by finance (QA)" }), "retire");
        Assert.Equal(0L, await LiveRowsAsync(c.Org, c.SiteA));
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.report_budget WHERE id = @id AND retired_at IS NOT NULL", ("id", id)));
        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, BudgetRetired, seq2));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await c.Admin.SendAsync(HttpMethod.Delete, $"{Budgets}/{id}", null)).StatusCode);
    }

    // ================================================================================================ AC5 invalid input

    [Theory] // RPT-27-AC5 / contract 6: a negative amount and a three-decimal amount are 422 budget_amount_invalid, a mid-month period 422 budget_period_invalid, an unknown category 422 budget_category_invalid; nothing is stored
    [InlineData("labor", "-1.00", "2026-03-01", BudgetAmountInvalid)]
    [InlineData("labor", "10.005", "2026-03-01", BudgetAmountInvalid)]
    [InlineData("labor", "10.00", "2026-03-15", BudgetPeriodInvalid)]
    [InlineData("fuel", "10.00", "2026-03-01", BudgetCategoryInvalid)]
    public async Task RPT27_AC5_GivenInvalidInput_WhenSet_Then422AndNothingStored(string category, string amount, string period, string code)
    {
        var c = await CtxAsync(fx, "r2-bud-bad");
        var body = Body(c.SiteA, category, decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), DateOnly.Parse(period, System.Globalization.CultureInfo.InvariantCulture));
        var before = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.report_budget");

        await Inv.RefusedAsync(await SetAsync(c.Admin, body), 422, code, $"{category} {amount} {period}");

        Assert.Equal(before, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.report_budget"));
    }

    [Fact] // RPT-27 read: GET /reports/budgets lists the live rows of the site in the range (Site A March labor), never another site's
    public async Task RPT27_Read_GivenBudgetsAtTwoSites_WhenListed_ThenSiteRowsOnly()
    {
        var c = await CtxAsync(fx, "r2-bud-list");
        await SetOkAsync(c.Admin, Body(c.SiteA, "labor", 100.00m));
        await SetOkAsync(c.Admin, Body(c.SiteB, "labor", 200.00m));

        var rows = await Inv.ListAsync(c.Admin, $"{Budgets}?siteId={c.SiteA}&from=2026-01-01&to=2026-12-31");

        Assert.Single(rows);
        Assert.Equal(100.00m, N(rows[0], "amountUsd"));
    }
}
