using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.Rpt;
using Machine = Wrenchwell.Tests.Integration.Infrastructure.R6;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R1, RPT-05 (reports respect site and role permissions) as far as R1 reaches it: the reports area in the four places seen through the
/// database (baseline grants of every baseline role, also for an EXISTING organization upgraded by TenantBaselineUpgrades, O6), the server's
/// own access decision (GET /reports/access), "necessary, not sufficient" on the KPI library, trend and live routes (A11 catalog rule plus the
/// KPI's source verb), site scope inside the query, cost omitted (absent, never zero) for a mixed-site caller and for a service account, the
/// purchasing price rule's server signal, the operator realm refused, and cross-organization 404 with the missing-record body. Contract
/// sections 2, 3, 6, 7 and 9 bind (they win over the AC text: a mixed-site caller loses cost for the whole result, Gate 3 Q3). Reports
/// themselves, dashboards and exports arrive in later rounds (AC2 catalog/export, AC5 prices on a report, AC9 dashboards are reached only
/// through the R1 surfaces here). Red until R1 exists.
/// </summary>
public sealed class R1ReportAccessTests(TestDatabase fx)
{
    private static readonly string[] AllVerbs = ["view", "create", "edit", "approve", "export", "administer"];

    /// <summary>Contract 2 / D2 baseline grants in the reports area (roles holding nothing are absent).</summary>
    private static readonly string[] ExpectedGrants = BuildExpected();

    private static string[] BuildExpected()
    {
        var map = new Dictionary<string, string[]>
        {
            [BaselineRoles.Administrator] = AllVerbs,
            [BaselineRoles.Supervisor] = ["view", "create", "export"],
            [BaselineRoles.Planner] = ["view", "create"],
            [BaselineRoles.Auditor] = ["view", "export"],
            [BaselineRoles.Storeroom] = ["view"],
            [BaselineRoles.Technician] = ["view"],
        };
        return [.. map.SelectMany(kv => kv.Value.Select(v => $"{kv.Key}:reports.{v}")).Order(StringComparer.Ordinal)];
    }

    private const string GrantsSql = """
        SELECT r.name || ':' || p.area || '.' || p.action
        FROM app.role r JOIN app.role_permission rp ON rp.role_id = r.id AND rp.effective_to IS NULL JOIN platform.permission p ON p.id = rp.permission_id
        WHERE r.baseline AND p.area = 'reports'
        ORDER BY 1
        """;

    private Task<List<string>> GrantsAsync(Guid org) => fx.AsAppAsync(org, c => Sql.RowsAsync(c, GrantsSql));

    private static List<string> Sorted(IEnumerable<string> rows) => [.. rows.Order(StringComparer.Ordinal)];

    // ================================================================================================ AC1 four places, baseline grants, O6

    [Fact] // RPT-05-AC1: platform.permission holds reports.view..administer (existing verbs, no CHECK widening); a new organization's baseline roles hold exactly the D2 grants; Requester and Operator/Driver hold none
    public async Task RPT05_AC1_GivenNewOrganization_WhenRoleCatalogRead_ThenBaselineReportGrants()
    {
        var o = await R2.OrgAsync(fx, "r6r1-acc-new");
        await using (var owner = await fx.OpenAsync(DbRole.Owner))
        {
            Assert.Equal(AllVerbs.Order(StringComparer.Ordinal), await Sql.RowsAsync(owner, "SELECT action FROM platform.permission WHERE area = 'reports' ORDER BY action COLLATE \"C\""));
        }

        Assert.Equal(ExpectedGrants, Sorted(await GrantsAsync(o.Org.OrgId)));
        Assert.DoesNotContain(await GrantsAsync(o.Org.OrgId), g => g.StartsWith(BaselineRoles.Requester + ":", StringComparison.Ordinal) || g.StartsWith(BaselineRoles.OperatorDriver + ":", StringComparison.Ordinal));
    }

    [Fact] // RPT-05-AC1 / O6: an organization provisioned before Run 6 (no reports grants, no KPI library) gains exactly the D2 grants (by the system actor) and the 50 seeded KPIs at version 1 through TenantBaselineUpgrades; a custom role is untouched; a second run adds nothing
    public async Task RPT05_AC1_O6_GivenOrganizationWithoutRun6Rows_WhenBaselineUpgradeRuns_ThenGrantsAndLibraryAddedIdempotently()
    {
        var o = await R2.OrgAsync(fx, "r6r1-acc-old");
        var org = o.Org.OrgId;
        var admin = await fx.AdminAsync(o);
        var custom = await RoleAsync(admin, "o6custom", "assets.view");

        // simulate an organization provisioned before Run 6 (superuser, triggers off, test setup only; the product never deletes these rows)
        await using (var super = await fx.OpenAsync(DbRole.Super))
        {
            await using var tx = await super.BeginTransactionAsync();
            await Sql.ExecAsync(super, "SET LOCAL session_replication_role = replica");
            await Sql.ExecAsync(super, "DELETE FROM app.role_permission rp USING platform.permission p WHERE rp.org_id = @o AND p.id = rp.permission_id AND p.area = 'reports'", ("o", org));
            foreach (var t in new[] { "kpi_snapshot", "kpi_target", "kpi_definition_version", "kpi_definition" })
                await Sql.ExecAsync(super, $"DELETE FROM app.{t} WHERE org_id = @o", ("o", org));
            await tx.CommitAsync();
        }

        Assert.Empty(await GrantsAsync(org));
        Assert.Equal(0L, await fx.CountAsync(org, "SELECT count(*) FROM app.kpi_definition"));

        await TenantBaselineUpgrades.RunAsync(fx.Services, CancellationToken.None);

        Assert.Equal(ExpectedGrants, Sorted(await GrantsAsync(org)));
        Assert.Equal([SystemActor.Id.ToString()], await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT DISTINCT rp.granted_by::text FROM app.role_permission rp JOIN platform.permission p ON p.id = rp.permission_id WHERE p.area = 'reports'
            """)));
        Assert.Equal((long)SeededKpis, await fx.CountAsync(org, "SELECT count(*) FROM app.kpi_definition"));
        Assert.Equal((long)SeededKpis, await fx.CountAsync(org, "SELECT count(*) FROM app.kpi_definition_version WHERE version_no = 1 AND status = 'approved'"));
        Assert.Equal(["assets.view"], await fx.AsAppAsync(org, c => Sql.RowsAsync(c,
            "SELECT p.area || '.' || p.action FROM app.role_permission rp JOIN platform.permission p ON p.id = rp.permission_id WHERE rp.role_id = @r", ("r", custom))));

        // second run and the provisioning entry point: nothing added, nothing duplicated
        await TenantBaselineUpgrades.RunAsync(fx.Services, CancellationToken.None);
        await fx.RunAsync(org, async sp => { await sp.GetRequiredService<ITenantProvisioning>().EnsureTenantBaselineAsync("ignored"); return true; });
        Assert.Equal(ExpectedGrants, Sorted(await GrantsAsync(org)));
        Assert.Equal((long)SeededKpis, await fx.CountAsync(org, "SELECT count(*) FROM app.kpi_definition"));
        Assert.Equal((long)SeededKpis, await fx.CountAsync(org, "SELECT count(*) FROM app.kpi_definition_version"));
    }

    // ================================================================================================ the server's access decision (contract 2)

    [Fact] // RPT-05 / contract 2 (A11): GET /reports/access is the server's decision per caller: Administrator everything and costs all; Supervisor catalog and export (no drafting); Planner catalog (create), no export; Auditor catalog and export, no approval
    public async Task RPT05_A11_GivenBaselineRoles_WhenAccessRead_ThenServerDecisionPerRole()
    {
        var c = await CtxAsync(fx, "acc-roles");
        var admin = await AccessOkAsync(c.Admin);
        foreach (var k in new[] { "dashboards", "catalog", "draftKpi", "approveKpi", "editTargets", "export" }) Assert.True(B(admin, k) == true, $"administrator {k}: {admin.ToJsonString()}");
        Assert.Equal("all", S(admin, "viewCosts"));

        var sup = await AccessOkAsync((await c.BaselineAsync(fx, "accsup", BaselineRoles.Supervisor)).Client);
        Assert.True(B(sup, "catalog") == true && B(sup, "export") == true, sup.ToJsonString());
        Assert.True(B(sup, "draftKpi") == false && B(sup, "approveKpi") == false && B(sup, "editTargets") == false, sup.ToJsonString());

        var pln = await AccessOkAsync((await c.BaselineAsync(fx, "accpln", BaselineRoles.Planner)).Client);
        Assert.True(B(pln, "catalog") == true && B(pln, "export") == false && B(pln, "draftKpi") == false, pln.ToJsonString());

        var aud = await AccessOkAsync((await c.BaselineAsync(fx, "accaud", BaselineRoles.Auditor)).Client);
        Assert.True(B(aud, "catalog") == true && B(aud, "export") == true && B(aud, "approveKpi") == false && B(aud, "draftKpi") == false, aud.ToJsonString());
    }

    [Fact] // RPT-05 RS / A11 (necessary, not sufficient): reports.view alone (Technician, Storeroom) = dashboards only: access says catalog false, GET /kpis and a definition are 403; Requester (no reports grant) is 403 on /access and /kpis
    public async Task RPT05_A11_GivenViewOnlyAndNoGrant_WhenLibraryRead_ThenDashboardsOnlyOr403()
    {
        var c = await CtxAsync(fx, "acc-viewonly");
        foreach (var (key, role) in new[] { ("acctec", BaselineRoles.Technician), ("accsto", BaselineRoles.Storeroom) })
        {
            var u = await c.BaselineAsync(fx, key, role);
            var a = await AccessOkAsync(u.Client);
            Assert.True(B(a, "dashboards") == true && B(a, "catalog") == false && B(a, "draftKpi") == false, $"{role}: {a.ToJsonString()}");
            Assert.Equal(HttpStatusCode.Forbidden, (await u.Client.GetAsync(Kpis)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await KpiAsync(u.Client, Backlog)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await TrendAsync(u.Client, Backlog)).StatusCode);
        }

        var req = await c.BaselineAsync(fx, "accreq", BaselineRoles.Requester);
        Assert.Equal(HttpStatusCode.Forbidden, (await AccessAsync(req.Client)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await req.Client.GetAsync(Kpis)).StatusCode);
    }

    [Fact] // RPT-05-AC2: reports.view+create+export without work_orders.view: the definition reads (it holds no data) but the trend and live value of a work order KPI are 403 report_source_forbidden; work_orders.view without reports.*: every reports route is 403
    public async Task RPT05_AC2_GivenReportsVerbsWithoutSourceVerb_WhenTrendOrLiveRead_Then403SourceForbidden()
    {
        var c = await CtxAsync(fx, "acc-source");
        var noSource = await c.PermsAsync(fx, "accnosrc", [], "reports.view", "reports.create", "reports.export");
        var noReports = await c.PermsAsync(fx, "accnorpt", [], "work_orders.view");

        await Inv.OkAsync(await KpiAsync(noSource.Client, Backlog), "the definition reads without a source verb (RPT-08 permissions)");
        await Inv.RefusedAsync(await TrendAsync(noSource.Client, Backlog), 403, SourceForbidden, "trend without work_orders.view");
        await Inv.RefusedAsync(await LiveAsync(noSource.Client, Backlog, c.SiteA), 403, SourceForbidden, "live without work_orders.view");

        foreach (var path in new[] { Access, Kpis, $"{Kpis}/{Backlog}", TrendPath(Backlog), Settings, Targets })
            Assert.True((await noReports.Client.GetAsync(path)).StatusCode == HttpStatusCode.Forbidden, $"GET {path} needs reports.view");
    }

    // ================================================================================================ AC3 site scope inside the query

    [Fact] // RPT-05-AC3: work_orders.view at Site A only: the live value and trend of Site B answer 404 with the missing-record body (same as an unknown site), Site A answers, and the roll-up is labelled "Your sites (1 of 2)"
    public async Task RPT05_AC3_GivenSourceVerbAtSiteAOnly_WhenSiteBRequested_Then404MissingBody()
    {
        var c = await CtxAsync(fx, "acc-site");
        var u = await c.PermsAsync(fx, "accsitea", [c.SiteA], "reports.view", "reports.export", "work_orders.view");

        var missing = await Inv.NotFoundBodyAsync(await TrendAsync(u.Client, Backlog, Guid.CreateVersion7()), "trend of an unknown site");
        Assert.Equal(missing, await Inv.NotFoundBodyAsync(await TrendAsync(u.Client, Backlog, c.SiteB), "trend of Site B"));
        Assert.Equal(HttpStatusCode.NotFound, (await LiveAsync(u.Client, Backlog, c.SiteB)).StatusCode);
        await Inv.OkAsync(await LiveAsync(u.Client, Backlog, c.SiteA), "live at Site A");
        Assert.Equal("Your sites (1 of 2)", S(await TrendOkAsync(u.Client, Backlog), "scopeLabel"));
        Assert.Equal("All sites", S(await TrendOkAsync(c.Admin, Backlog), "scopeLabel"));
    }

    [Fact] // RPT-05-AC10: a two-site caller's live roll-up counts only open orders at its sites; a site-A caller's live value never includes Site B's orders
    public async Task RPT05_AC10_GivenOrdersAtBothSites_WhenSiteLimitedCallerReadsLive_ThenOnlyOwnSitesCounted()
    {
        var c = await CtxAsync(fx, "acc-rollup");
        await OrderAtAsync(fx, c, siteB: false);
        await OrderAtAsync(fx, c, siteB: true);
        await OrderAtAsync(fx, c, siteB: true);
        var u = await c.PermsAsync(fx, "accrolla", [c.SiteA], "reports.view", "reports.export", "work_orders.view");

        var a = N(await Inv.OkAsync(await LiveAsync(u.Client, Backlog, c.SiteA), "live A"), "value");
        var all = N(await Inv.OkAsync(await LiveAsync(c.Admin, Backlog), "live all (administrator)"), "value");
        var mine = N(await Inv.OkAsync(await LiveAsync(u.Client, Backlog), "live, no site filter (site-A caller)"), "value");
        Assert.Equal(1m, a);
        Assert.Equal(3m, all);
        Assert.Equal(a, mine);
    }

    // ================================================================================================ AC4 / AC6 cost omitted

    private async Task<(Ctx C, DateOnly Day)> CostOrgAsync()
    {
        var c = await CtxAsync(fx, "acc-cost");
        var day = (await TodayAsync(fx, c.Org)).AddDays(-3);
        if (await fx.CountAsync(c.Org, "SELECT count(*) FROM app.kpi_snapshot") == 0)
        {
            await PlantSnapshotAsync(fx, c.Org, Downtime, c.SiteA, day, 1250.00m);
            await PlantSnapshotAsync(fx, c.Org, Downtime, c.SiteB, day, 300.00m);
            await PlantSnapshotAsync(fx, c.Org, Downtime, null, day, 1550.00m);
        }

        return (c, day);
    }

    private static readonly string[] CostSources = ["reports.view", "reports.export", "work_orders.view", "assets.view"];

    private static void AssertRestricted(JsonObject trend, DateOnly day, string who)
    {
        var p = Point(trend, day);
        Assert.True(p is not null, $"{who}: the period is listed: {trend.ToJsonString()}");
        Assert.True(p!["value"] is null && p["numerator"] is null && p["denominator"] is null, $"{who}: cost fields absent, never zero: {p.ToJsonString()}");
        Assert.Equal("restricted", S(p, "reasonCode"));
    }

    [Fact] // RPT-05-AC4 (Gate 3 Q3): view_costs at Site A only and the source verbs at both sites: the cost KPI's roll-up carries no value (absent, reasonCode restricted) and access says viewCosts "some"; no view_costs anywhere: restricted and "none"; the administrator sees the value
    public async Task RPT05_AC4_GivenMixedSiteCostCaller_WhenCostKpiTrendRead_ThenValueAbsentForWholeResult()
    {
        var (c, day) = await CostOrgAsync();
        var mixed = await c.MixedAsync(fx, "accmix", CostSources, ["work_orders.view_costs"]);
        var none = await c.PermsAsync(fx, "accnocost", [], CostSources);

        AssertRestricted(await TrendOkAsync(mixed.Client, Downtime), day, "mixed-site caller");
        Assert.Equal("some", S(await AccessOkAsync(mixed.Client), "viewCosts"));
        AssertRestricted(await TrendOkAsync(none.Client, Downtime), day, "no view_costs");
        Assert.Equal("none", S(await AccessOkAsync(none.Client), "viewCosts"));

        var adminPoint = Point(await TrendOkAsync(c.Admin, Downtime), day);
        Assert.True(N(adminPoint, "value") is > 0m, $"the administrator (view_costs everywhere) sees the value: {adminPoint?.ToJsonString()}");
    }

    [Fact] // RPT-05-AC6 / RS1: a key with reports.view, reports.export and the source verbs, created by an administrator holding view_costs, reads the cost KPI with no value (restricted) and access viewCosts "none"; reports.approve, reports.create and work_orders.view_costs are refused as key scopes (422, errors.scopes); a key-like query parameter is refused before anything else
    public async Task RPT05_AC6_GivenServiceAccountKey_WhenCostKpiRead_ThenNeverCostAndExtraScopesRefused()
    {
        var (c, day) = await CostOrgAsync();
        var account = await Machine.ServiceAccountAsync(c.Admin, c.AdminId, "BI reader " + Guid.NewGuid().ToString("N")[..6], CostSources);
        var key = (string)(await Machine.KeyAsync(c.Admin, account, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), CostSources))["key"]!;
        using var http = Machine.Machine(fx, key);

        var trend = (JsonNode.Parse(await (await http.GetAsync(TrendPath(Downtime, periods: 31))).Content.ReadAsStringAsync()) as JsonObject)!;
        AssertRestricted(trend, day, "service account key");
        var access = await http.GetAsync(Access);
        Assert.Equal(HttpStatusCode.OK, access.StatusCode);
        Assert.Equal("none", S(JsonNode.Parse(await access.Content.ReadAsStringAsync()), "viewCosts"));

        foreach (var scope in new[] { "reports.approve", "reports.administer", "reports.create", "work_orders.view_costs" })
        {
            var body = await R4Assets.ProblemAsync(await c.Admin.PostAsync("/api/v1/service-accounts",
                new { name = "Scope probe " + Guid.NewGuid().ToString("N")[..6], purpose = "QA", ownerUserId = c.AdminId, scopes = new[] { "reports.view", scope } }), (HttpStatusCode)422);
            Assert.True(body["errors"]?["scopes"] is not null, $"{scope} is refused with errors.scopes: {body.ToJsonString()}");
        }

        // the existing query-string refusal (Pipeline ApiKeyMiddleware) answers 422 before the reports route runs (the AC says 400; disk says 422)
        Assert.Equal((HttpStatusCode)422, (await http.GetAsync($"{Access}?api_key={Uri.EscapeDataString(key)}")).StatusCode);
    }

    // ================================================================================================ AC5 purchasing prices (server signal only in R1)

    [Fact] // RPT-05-AC5 / K250: view_costs does not reveal purchasing prices: the access decision of a work_orders.view_costs-only caller never claims purchasing; a purchasing.order caller's KPI routes still need the KPI source verb (R1 has no priced dataset; the price columns arrive with the purchasing reports)
    public async Task RPT05_AC5_GivenViewCostsOnly_WhenAccessRead_ThenNoPriceAuthorityImplied()
    {
        var c = await CtxAsync(fx, "acc-price");
        var costs = await c.PermsAsync(fx, "accvc", [], "reports.view", "reports.export", "work_orders.view", "work_orders.view_costs");
        var buyer = await c.PermsAsync(fx, "accbuy", [], "reports.view", "reports.export", "purchasing.view", "purchasing.order");

        Assert.Equal("all", S(await AccessOkAsync(costs.Client), "viewCosts"));
        Assert.Equal("none", S(await AccessOkAsync(buyer.Client), "viewCosts")); // purchasing.order is a price right, never a cost right
        await Inv.RefusedAsync(await TrendAsync(buyer.Client, Backlog), 403, SourceForbidden, "a buyer without work_orders.view");
    }

    // ================================================================================================ AC7 operator realm, AC8 cross-org

    [Fact] // RPT-05-AC7 / PLT-43: a signed-in hosted operator gets no tenant report data from any /api/v1/reports route (401 or 404, never 200)
    public async Task RPT05_AC7_GivenOperatorRealm_WhenReportsRoutesCalled_ThenRefused()
    {
        var op = await fx.AdminAsync();
        foreach (var path in new[] { Access, Kpis, $"{Kpis}/{Backlog}", TrendPath(Backlog), Settings, Targets })
        {
            var res = await op.Client.GetAsync(path);
            Assert.True(res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound or HttpStatusCode.Forbidden, $"operator GET {path}: {(int)res.StatusCode}");
            Assert.DoesNotContain(Backlog, await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }

    [Fact] // RPT-05-AC8: organization B asks for A's site in trend, live and target reads, and for A's target id: 404 with the missing-record body; no A id appears in B's lists; A's own reads work (control)
    public async Task RPT05_AC8_GivenOrgB_WhenOrgAIdsRequested_Then404AndNoLeak()
    {
        var a = await CtxAsync(fx, "acc-xorg-a");
        var b = await CtxAsync(fx, "acc-xorg-b");
        var today = await TodayAsync(fx, a.Org);
        var target = await Inv.OkAsync(await SetTargetAsync(a.Admin, Backlog, a.SiteA, 12m, today.AddDays(2)), "A sets a target");
        var targetId = S(target, "id");

        var missing = await Inv.NotFoundBodyAsync(await TrendAsync(b.Admin, Backlog, Guid.CreateVersion7()), "unknown site");
        Assert.Equal(missing, await Inv.NotFoundBodyAsync(await TrendAsync(b.Admin, Backlog, a.SiteA), "B reads A's site trend"));
        Assert.Equal(HttpStatusCode.NotFound, (await LiveAsync(b.Admin, Backlog, a.SiteA)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Targets}?kpi={Backlog}&siteId={a.SiteA}&history=true")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SetTargetAsync(b.Admin, Backlog, a.SiteA, 5m, today.AddDays(2))).StatusCode);

        var bTargets = await Inv.ListAsync(b.Admin, $"{Targets}?kpi={Backlog}&history=true");
        Assert.DoesNotContain(bTargets, t => S(t, "id") == targetId);
        var aIds = await fx.AsAppAsync(a.Org, cn => Sql.RowsAsync(cn, "SELECT id::text FROM app.kpi_definition_version"));
        var bBody = await (await KpiAsync(b.Admin, Backlog)).Content.ReadAsStringAsync();
        Assert.DoesNotContain(aIds, id => bBody.Contains(id, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(await Inv.ListAsync(a.Admin, $"{Targets}?kpi={Backlog}&history=true"), t => S(t, "id") == targetId); // control
    }
}
