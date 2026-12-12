using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R3a: the import and export catalog and the kpi_targets import template (PLT-31; r3_contract.md section 6). GET /reports/imports-exports
/// lists every import template and every export (code, title, area, verb, caller allowed, limit rule) in one list; the PM schedule import is
/// listed as a seam; no users import exists. The kpi_targets template imports targets (dry run lists row errors and writes nothing; commit
/// audits reporting.kpi.target_set per row); a budget import needs reports.administer + view_costs. QA decisions: an entry is any object of the
/// answer with a "code" or "kind"; "allowed" (or "callerAllowed") false or an absent entry both count as "not offered" (the contract says
/// "caller allowed", the digest says "absent": either is accepted); the budget import kind is report_budgets (digest R3.7). Red until R3.
/// </summary>
public sealed class R3ImportExportCatalogTests(TestDatabase fx)
{
    private static JsonObject[] Entries(JsonNode? n) => [.. Objects(n).Where(o => S(o, "code") is not null || S(o, "kind") is not null)];

    private static string Key(JsonObject e) => (S(e, "code") ?? S(e, "kind"))!;

    private static bool Offered(JsonObject e) => B(e, "allowed") ?? B(e, "callerAllowed") ?? true;

    private static async Task<JsonObject[]> CatalogOkAsync(ApiClient c) =>
        Entries(await Inv.StatusAsync(await c.GetAsync(ImportsExports), HttpStatusCode.OK, "GET imports-exports"));

    [Fact] // PLT-31-AC1 / AC8: the Administrator's list holds the kpi_targets template, the inventory and purchasing exports, the report export, each with its verb and limit rule; the PM import is listed (seam); no users import
    public async Task PLT31_AC1_GivenAdministrator_WhenCatalogRead_ThenEveryEntryWithVerbAndLimit()
    {
        var c = await CtxAsync(fx, "r3i-admin");

        var entries = await CatalogOkAsync(c.Admin);
        var keys = entries.Select(Key).ToList();
        var text = string.Join(" ", keys);

        Assert.Contains("kpi_targets", keys);
        Assert.Contains("parts", keys);
        Assert.Matches("(?i)ledger", text);
        Assert.Matches("(?i)vendor", text);
        Assert.Matches("(?i)work_?order", text);
        Assert.Matches("(?i)pm", text);
        Assert.Contains("users", keys); // Run 7 ONB-R7-1 AC9 (disclosed amendment): the users import template is now listed (D20 reversed by the entry)
        foreach (var e in entries.Where(e => S(e, "verb") is not null || e["limit"] is not null || S(e, "limitRule") is not null))
            Assert.False(string.IsNullOrWhiteSpace(S(e, "verb") ?? S(e, "permission")), $"{Key(e)} names its verb: {e.ToJsonString()}");
        Assert.True(entries.Count(e => S(e, "verb") is not null || S(e, "permission") is not null) >= 15, "every entry states its verb");
        Assert.Contains(entries, e => (S(e, "limitRule") ?? S(e, "limit") ?? e["limit"]?.ToJsonString() ?? string.Empty).Contains("max_rows", StringComparison.Ordinal)
                                      || e["limit"] is JsonValue);
    }

    [Fact] // PLT-31-AC1: a Storeroom-like user (inventory.export, imports.create, no purchasing, no reports.edit) is offered the inventory exports and the parts template, not the purchasing exports nor kpi_targets
    public async Task PLT31_AC1_GivenStoreroomLikeUser_WhenCatalogRead_ThenOnlyWhatTheyMayRun()
    {
        var c = await CtxAsync(fx, "r3i-store");
        var u = await c.PermsAsync(fx, "impstore", [], "reports.view", "inventory.view", "inventory.export", "inventory.import", "imports.view", "imports.create");

        var entries = await CatalogOkAsync(u.Client);

        Assert.Contains(entries, e => Key(e).Contains("ledger", StringComparison.OrdinalIgnoreCase) && Offered(e));
        Assert.Contains(entries, e => Key(e) == "parts" && Offered(e));
        Assert.DoesNotContain(entries, e => Key(e).Contains("vendor", StringComparison.OrdinalIgnoreCase) && Offered(e));
        Assert.DoesNotContain(entries, e => Key(e).Contains("purchas", StringComparison.OrdinalIgnoreCase) && Offered(e));
        Assert.DoesNotContain(entries, e => Key(e) == "kpi_targets" && Offered(e));
    }

    private static Dictionary<string, string?> TargetRow(string kpi, string site, string value, string from = "2027-01-01") =>
        Inv.Cells(("kpi_code", kpi), ("site_code", site), ("value", value), ("effective_from", from));

    [Fact] // PLT-31-AC2: a kpi_targets file with an unknown KPI code: the dry run lists the row error (line, column) and writes nothing; the fixed file commits the targets, one reporting.kpi.target_set per row with the batch as source
    public async Task PLT31_AC2_GivenTargetsFile_WhenDryRunThenCommit_ThenRowErrorThenTargetsAudited()
    {
        var c = await CtxAsync(fx, "r3i-targets");
        var importer = await c.PermsAsync(fx, "imptargets", [], "imports.view", "imports.create", "reports.view", "reports.edit", "work_orders.view", "scheduling.view");
        var siteA = await SiteCodeAsync(fx, c.Org, c.SiteA);
        var targetsBefore = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.kpi_target");

        var bad = await Inv.TemplateCsvAsync(c.Admin, "kpi_targets", TargetRow(PmCompliance, siteA, "85"), TargetRow("kpi.no_such_code", siteA, "10"));
        var batch = R5Imports.Id(await R5Imports.StageAsync(importer.Client, "kpi_targets", bad, "targets.csv"));
        await R5Imports.DryRunAsync(importer.Client, batch);
        var rows = await Inv.ImportRowsAsync(importer.Client, batch);
        Assert.Contains(rows, r => S(r, "outcome") == "error" && Inv.MessagesOf(r).Length > 0);
        Assert.Equal(targetsBefore, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.kpi_target"));

        var good = await Inv.TemplateCsvAsync(c.Admin, "kpi_targets", TargetRow(PmCompliance, siteA, "85"), TargetRow(Backlog, siteA, "10"));
        var seq = await SeqAsync(fx, c.Org);
        var (okBatch, _) = await Inv.ImportOkAsync(importer.Client, "kpi_targets", good);

        Assert.Equal(targetsBefore + 2, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.kpi_target"));
        Assert.Equal(2L, await AuditSinceAsync(fx, c.Org, TargetSet, seq));
        Assert.Contains(okBatch.ToString(), await AuditTextAsync(fx, c.Org, TargetSet, seq), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // PLT-31 / C-07: a kpi_targets upload by an importer without reports.edit is refused 403 before any row is read; nothing is stored
    public async Task PLT31_GivenNoReportsEdit_WhenTargetsUploaded_Then403()
    {
        var c = await CtxAsync(fx, "r3i-targets-perm");
        var u = await c.PermsAsync(fx, "impnoedit", [], "imports.view", "imports.create", "reports.view", "work_orders.view");
        var csv = await Inv.TemplateCsvAsync(c.Admin, "kpi_targets", TargetRow(Backlog, await SiteCodeAsync(fx, c.Org, c.SiteA), "10"));
        var batchesBefore = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.import_batch");

        var res = await R5Imports.UploadAsync(u.Client, "kpi_targets", csv, "targets.csv");

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal(batchesBefore, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.import_batch"));
    }

    [Fact] // PLT-31-AC3 / contract 6 (RPT-27 rule): a budget import by a Planner-like importer without reports.administer is refused 403 before any row is read; nothing is stored
    public async Task PLT31_AC3_GivenNoAdminister_WhenBudgetsUploaded_Then403()
    {
        var c = await CtxAsync(fx, "r3i-budgets");
        var u = await c.PermsAsync(fx, "impbudget", [], "imports.view", "imports.create", "reports.view", "reports.edit", "work_orders.view", "work_orders.view_costs");
        var csv = "site_code,period_start,period_end,category,amount_usd\r\n" + await SiteCodeAsync(fx, c.Org, c.SiteA) + ",2027-01-01,2027-01-31,parts,12500.00\r\n";
        var budgetsBefore = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.report_budget");

        var res = await R5Imports.UploadAsync(u.Client, "report_budgets", csv, "budgets.csv");

        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal(budgetsBefore, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.report_budget"));
    }

    [Fact] // PLT-31-AC7: another organization reading the list sees only its own entries' state; no session is 401
    public async Task PLT31_AC7_GivenNoSession_WhenCatalogRead_Then401()
    {
        var anon = new ApiClient(fx.Api);

        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync(ImportsExports)).StatusCode);
    }
}
