using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R3a: the report catalog, viewer runs and report exports (RPT-01, RPT-23; r3_contract.md sections 0 and 2; QA decisions R3Q1 to R3Q5 in
/// R6R3Support). The catalog equals the Reporting spec section 13 codes (parsed from the spec, never a literal count); it is filtered by the
/// caller's verbs (a report the caller cannot source is ABSENT, not disabled); a run is site-scoped (out-of-site filter 404); cost and price
/// columns are ABSENT without the right (a mixed-site caller sees none); the row cap answers truncated; an export needs reports.export plus the
/// source export verb, streams, and writes one reporting.export.created (code, filter, row count, cost flag). Red until R3 exists.
/// </summary>
public sealed class R3CatalogTests(TestDatabase fx)
{
    private const string WoOpen = "RW-WO-01";
    private const string Stock = "RW-PT-01";
    private const string OpenPos = "RW-PU-01";
    private const string CostByOrder = "RW-CO-01";

    [Fact] // RPT-01 / orchestrator R3 ruling: the Administrator's catalog holds exactly the spec section-13 codes, each with title, family, description, source verb and export flag
    public async Task RPT01_GivenAdministrator_WhenCatalogRead_ThenEqualsSpecSection13()
    {
        var c = await CtxAsync(fx, "r3c-cat");
        var spec = SpecCodes();
        Assert.True(spec.Length >= 24, $"the spec table parses ({spec.Length} codes)");

        var items = await CatalogAsync(c.Admin);
        var codes = items.Select(i => S(i, "code")!).Distinct().Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(spec.Order(StringComparer.Ordinal).ToArray(), codes);
        foreach (var i in items)
        {
            var code = S(i, "code");
            Assert.False(string.IsNullOrWhiteSpace(S(i, "title")), $"{code}: title");
            Assert.False(string.IsNullOrWhiteSpace(S(i, "description")), $"{code}: one-paragraph description");
            Assert.False(string.IsNullOrWhiteSpace(S(i, "sourceVerb")), $"{code}: sourceVerb declared");
            Assert.True(B(i, "canExport") is not null, $"{code}: canExport flag");
        }
    }

    [Fact] // RPT-01-AC1: a caller with work, scheduling, assets and data-quality view but no purchasing, inventory or cost right sees no PU, PT or CO report (absent, not greyed)
    public async Task RPT01_AC1_GivenNoPurchasingInventoryOrCost_WhenCatalogRead_ThenThoseReportsAbsent()
    {
        var c = await CtxAsync(fx, "r3c-verbs");
        // Run 6 K315 (A11 binding): the catalog needs reports.view plus a catalog verb (create, export, approve or administer)
        var sup = await c.PermsAsync(fx, "catsup", [c.SiteA], "reports.view", "reports.export", "work_orders.view", "scheduling.view", "assets.view", "data_quality.view");

        var codes = await CatalogCodesAsync(sup.Client);

        Assert.Contains(WoOpen, codes);
        Assert.Contains("RW-PM-01", codes);
        Assert.DoesNotContain(codes, x => x.StartsWith("RW-PU-", StringComparison.Ordinal));
        Assert.DoesNotContain(codes, x => x.StartsWith("RW-PT-", StringComparison.Ordinal));
        Assert.DoesNotContain(codes, x => x.StartsWith("RW-CO-", StringComparison.Ordinal));
        // the whole response never names an absent report (absent, not disabled)
        var raw = await (await sup.Client.GetAsync(Catalog)).Content.ReadAsStringAsync();
        Assert.DoesNotContain(OpenPos, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(CostByOrder, raw, StringComparison.Ordinal);
    }

    [Fact] // RPT-01-AC2: 40 open orders at Site A and 25 at Site B: a Site A caller gets 40, a Site B filter 404 (missing-record body); the Administrator 65; a 65-row run answers within 5 s (performance floor)
    public async Task RPT01_AC2_GivenOrdersAtTwoSites_WhenSiteACallerRuns_Then40AndSiteBFilter404()
    {
        var f = await R2Fix.FixtureAsync(fx, "r3c-site", ownSite: false);
        await OpenOrdersAsync(fx, f, 40, siteB: false);
        await OpenOrdersAsync(fx, f, 25, siteB: true);
        // Run 6 K315 (A11 binding): a viewer run needs a catalog verb as well
        var siteA = await f.C.PermsAsync(fx, "runsitea", [f.C.SiteA], "reports.view", "reports.export", "work_orders.view");

        var mine = await RunOkAsync(siteA.Client, WoOpen);
        var sw = Stopwatch.StartNew();
        var all = await RunOkAsync(f.Admin, WoOpen);
        sw.Stop();
        var cross = await Inv.NotFoundBodyAsync(await siteA.Client.GetAsync(RunPath(WoOpen, $"siteId={f.C.SiteB}")), "Site B filter");
        var missing = await Inv.NotFoundBodyAsync(await siteA.Client.GetAsync(RunPath(WoOpen, $"siteId={Guid.CreateVersion7()}")), "unknown site filter");

        Assert.True(I(mine, "total") == 40, $"Site A caller: 40 rows: {I(mine, "total")}");
        Assert.True(I(all, "total") == 65, $"Administrator: 65 rows: {I(all, "total")}");
        Assert.Equal(missing, cross);
        Assert.True(B(mine, "live") == true || mine["live"] is not null, "a live report says so (no as-of)");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"65-row run in {sw.Elapsed.TotalMilliseconds:0} ms");
    }

    [Fact] // RPT-01-AC3 / RPT-23-AC3: stock on hand for a caller without view_costs has no cost column (absent, not zero) in the run and the CSV; the Administrator's has them; the cost-by-order report is absent from the caller's catalog
    public async Task RPT01_AC3_GivenNoViewCosts_WhenStockReportRunAndExported_ThenCostColumnsAbsent()
    {
        var c = await CtxAsync(fx, "r3c-cost");
        var x = c.I;
        var (_, main) = await Inv.StoreroomAsync(fx, x, x.SiteA);
        await Inv.ReceiveOkAsync(x.Admin, await Inv.PartAsync(x), main, 3m, x.Each, 7.3456m);
        var plain = await c.PermsAsync(fx, "stockplain", [], "reports.view", "reports.export", "inventory.view", "inventory.export");

        var run = await RunOkAsync(plain.Client, Stock);
        var full = await RunOkAsync(c.Admin, Stock);
        var seq = await SeqAsync(fx, c.Org);
        var csv = await StreamedCsvAsync(plain.Client, ExportPath(Stock));

        Assert.Empty(CostCols(run));
        Assert.DoesNotContain("7.3456", run.ToJsonString(), StringComparison.Ordinal);
        Assert.NotEmpty(CostCols(full));
        Assert.Empty(CostHeaders(csv.Header));
        Assert.DoesNotContain("7.3456", csv.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(CostByOrder, await CatalogCodesAsync(plain.Client));
        Assert.Equal(1L, await AuditSinceAsync(fx, c.Org, ExportCreatedRpt, seq));
        Assert.Matches("(?i)\"?cost[a-z_]*\"?\\s*:\\s*false", await AuditTextAsync(fx, c.Org, ExportCreatedRpt, seq));
    }

    [Fact] // RPT-01-AC4 (K250): open purchase orders for a caller with purchasing.view and view_costs but not order or approve has no price or total column; state, vendor and expected date show
    public async Task RPT01_AC4_GivenNoOrderOrApprove_WhenPurchaseOrdersRun_ThenPricesAbsent()
    {
        var c = await CtxAsync(fx, "r3c-price");
        await Inv.PoChainAsync(fx, c.I, 2m, 6.1234m);
        // Run 6 K315 (A11 binding): catalog verb reports.export added (no purchasing order/approve: the intent is kept)
        var u = await c.PermsAsync(fx, "poprice", [], "reports.view", "reports.export", "purchasing.view", "work_orders.view", "work_orders.view_costs");

        var run = await RunOkAsync(u.Client, OpenPos);
        var full = await RunOkAsync(c.Admin, OpenPos);

        Assert.Empty(CostCols(run, price: true));
        Assert.DoesNotContain("6.1234", run.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(ColKeys(run), k => Norm(k).Contains("state", StringComparison.Ordinal));
        Assert.Contains(ColKeys(run), k => Norm(k).Contains("vendor", StringComparison.Ordinal));
        Assert.NotEmpty(CostCols(full, price: true));
    }

    [Fact] // RPT-23 / spec 11.2 (mixed sites): a caller with view_costs at Site A only, reading both sites, sees no cost column (the right must hold at every site in scope)
    public async Task RPT23_GivenViewCostsAtOneSiteOnly_WhenStockRunAcrossSites_ThenCostColumnsAbsent()
    {
        var c = await CtxAsync(fx, "r3c-mixed");
        var x = c.I;
        var (_, mainA) = await Inv.StoreroomAsync(fx, x, x.SiteA);
        var (_, mainB) = await Inv.StoreroomAsync(fx, x, x.SiteB);
        await Inv.ReceiveOkAsync(x.Admin, await Inv.PartAsync(x), mainA, 1m, x.Each, 2.5m);
        await Inv.ReceiveOkAsync(x.Admin, await Inv.PartAsync(x), mainB, 1m, x.Each, 2.5m);
        // Run 6 K315 (A11 binding): catalog verb reports.export added everywhere; view_costs stays Site A only
        var mixed = await c.MixedAsync(fx, "stockmixed", ["reports.view", "reports.export", "inventory.view"], ["work_orders.view_costs"]);

        var run = await RunOkAsync(mixed.Client, Stock);

        Assert.Empty(CostCols(run));
        Assert.True(I(run, "total") >= 2, $"both sites' rows are listed: {I(run, "total")}");
    }

    [Fact] // RPT-02-AC6 (viewer half) / contract 0: reporting.query max_rows 2 and 3 rows: 2 rows, total 3, truncated true, maxRows 2 (rule data, not a literal)
    public async Task RPT23_GivenQueryCapTwo_WhenThreeRowsRun_ThenTruncatedFlagged()
    {
        var f = await R2Fix.FixtureAsync(fx, "r3c-trunc", ownSite: false);
        await OpenOrdersAsync(fx, f, 3, siteB: false);
        await RulesAsync(fx, f.C, "reporting.query", ("max_rows", 2), ("timeout_seconds", 15));

        var run = await RunOkAsync(f.Admin, WoOpen);

        Assert.Equal(2, RunRows(run).Length);
        Assert.True(I(run, "total") == 3, $"total 3: {run.ToJsonString()}");
        Assert.True(B(run, "truncated") == true, "truncated is said, never a silent cut");
        Assert.True(I(run, "maxRows") == 2, "maxRows from rule data");
    }

    [Fact] // RPT-23-AC1 / AC5: a Supervisor (reports.export + work_orders.export) exports RW-WO-01 filtered to approved: streamed, BOM, exactly the filtered rows, a formula title neutralised, one reporting.export.created with code, filter, row count and cost false
    public async Task RPT23_AC1_GivenSupervisor_WhenWorkOrdersReportExported_ThenStreamedFilteredNeutralisedAndOneEvent()
    {
        var f = await R2Fix.FixtureAsync(fx, "r3c-export", ownSite: false);
        await OpenOrdersAsync(fx, f, 2, siteB: false, new JsonObject { ["title"] = "=1+1 pump seal (QA)" });
        await OpenOrdersAsync(fx, f, 1, siteB: false, new JsonObject { ["status"] = "scheduled" });
        var sup = await f.C.PermsAsync(fx, "rptexp", [f.C.SiteA], "reports.view", "reports.export", "work_orders.view", "work_orders.export");

        var seq = await SeqAsync(fx, f.Org);
        var csv = await StreamedCsvAsync(sup.Client, ExportPath(WoOpen, "status=approved"));

        Assert.Equal(2, csv.DataRows);
        Assert.Contains("'=1+1 pump seal (QA)", csv.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(",=1+1", csv.Text, StringComparison.Ordinal);
        Assert.Equal(1L, await AuditSinceAsync(fx, f.Org, ExportCreatedRpt, seq));
        var payload = await AuditTextAsync(fx, f.Org, ExportCreatedRpt, seq);
        Assert.Contains(WoOpen, payload, StringComparison.Ordinal);
        Assert.Contains("approved", payload, StringComparison.Ordinal);
        Assert.Matches("(?i)row_?count\"?\\s*:\\s*2\\b", payload);
        Assert.Matches("(?i)\"?cost[a-z_]*\"?\\s*:\\s*false", payload);
        Assert.DoesNotContain("pump seal", payload, StringComparison.Ordinal);
    }

    [Fact] // RPT-23-AC2: reports.view only, and reports.export without work_orders.export, are refused 403 with no event; both verbs succeed
    public async Task RPT23_AC2_GivenMissingEitherVerb_WhenExported_Then403AndNoEvent()
    {
        var f = await R2Fix.FixtureAsync(fx, "r3c-verbs2", ownSite: false);
        await OpenOrdersAsync(fx, f, 1, siteB: false);
        var viewOnly = await f.C.PermsAsync(fx, "rptview", [], "reports.view", "work_orders.view", "work_orders.export");
        var noSource = await f.C.PermsAsync(fx, "rptnosrc", [], "reports.view", "reports.export", "work_orders.view");
        var both = await f.C.PermsAsync(fx, "rptboth", [], "reports.view", "reports.export", "work_orders.view", "work_orders.export");
        var seq = await SeqAsync(fx, f.Org);

        Assert.Equal(HttpStatusCode.Forbidden, (await viewOnly.Client.GetAsync(ExportPath(WoOpen))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noSource.Client.GetAsync(ExportPath(WoOpen))).StatusCode);
        Assert.Equal(0L, await AuditSinceAsync(fx, f.Org, ExportCreatedRpt, seq));
        await StreamedCsvAsync(both.Client, ExportPath(WoOpen));
        Assert.Equal(1L, await AuditSinceAsync(fx, f.Org, ExportCreatedRpt, seq));
    }

    [Fact] // RPT-23-AC4 / PLT-31-AC4: a report export over reporting.export max_rows answers 422 export_too_large (rowCount 2, maxRows 1) before any byte and writes no event
    public async Task RPT23_AC4_GivenCapOne_WhenTwoRowReportExported_Then422BeforeFirstByte()
    {
        var f = await R2Fix.FixtureAsync(fx, "r3c-cap", ownSite: false);
        await OpenOrdersAsync(fx, f, 2, siteB: false);
        await CapAllAsync(fx, f.C, 1);
        var seq = await SeqAsync(fx, f.Org);

        await TooLargeAsync(await f.Admin.GetAsync(ExportPath(WoOpen)), 2, 1, "report export over the cap");

        Assert.Equal(0L, await AuditSinceAsync(fx, f.Org, ExportCreatedRpt, seq));
    }

    [Fact] // RPT-23-AC8 / RPT-01-AC8: a Site B filter of a Site A exporter answers 404 with no file and no event; an unknown report code is 404
    public async Task RPT23_AC8_GivenOutOfSiteFilterOrUnknownCode_WhenExportedOrRun_Then404()
    {
        var f = await R2Fix.FixtureAsync(fx, "r3c-scope", ownSite: false);
        await OpenOrdersAsync(fx, f, 1, siteB: true);
        var siteA = await f.C.PermsAsync(fx, "expsitea", [f.C.SiteA], "reports.view", "reports.export", "work_orders.view", "work_orders.export");
        var seq = await SeqAsync(fx, f.Org);

        Assert.Equal(HttpStatusCode.NotFound, (await siteA.Client.GetAsync(ExportPath(WoOpen, $"siteId={f.C.SiteB}"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await f.Admin.GetAsync(RunPath("RW-XX-99"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await f.Admin.GetAsync(ExportPath("RW-XX-99"))).StatusCode);
        Assert.Equal(0L, await AuditSinceAsync(fx, f.Org, ExportCreatedRpt, seq));
    }

    [Fact] // RPT-01-AC6 / spec 13 RW-CM-06: the permit log is "Not set up" with its reason: never a zero or an empty table
    public async Task RPT01_AC6_GivenPermitLog_WhenRun_ThenNotSetUpWithReason()
    {
        var c = await CtxAsync(fx, "r3c-notsetup");

        var item = (await CatalogAsync(c.Admin)).Single(i => S(i, "code") == "RW-CM-06");
        var res = await c.Admin.GetAsync(RunPath("RW-CM-06"));
        var body = await res.Content.ReadAsStringAsync();

        Assert.True(B(item, "available") == false, $"RW-CM-06 is listed as not available: {item.ToJsonString()}");
        Assert.False(string.IsNullOrWhiteSpace(S(item, "reason")), "the reason is stated");
        Assert.Contains("Not set up", body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"total\":0", body.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact] // RPT-01-AC8: another organization running a report sees only its own rows (the code is global, the rows are tenant data); no pack or plan flag hides a report
    public async Task RPT01_AC8_GivenOtherOrganization_WhenSameReportRun_ThenOnlyOwnRows()
    {
        var fa = await R2Fix.FixtureAsync(fx, "r3c-iso-a", ownSite: false);
        var fb = await R2Fix.FixtureAsync(fx, "r3c-iso-b", ownSite: false);
        await OpenOrdersAsync(fx, fa, 3, siteB: false);

        var runB = await RunOkAsync(fb.Admin, WoOpen);
        var runA = await RunOkAsync(fa.Admin, WoOpen);

        Assert.True(I(runB, "total") == 0, $"organization B sees none of A's orders: {I(runB, "total")}");
        Assert.True(I(runA, "total") == 3, "negative control: A sees its three orders");
    }
}
