using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using static Wrenchwell.Tests.Integration.Run6.R3Fix;
using static Wrenchwell.Tests.Integration.Run6.Rpt;

namespace Wrenchwell.Tests.Integration.Run6;

/// <summary>
/// Run 6 R3a: saved reports (RPT-02-AC1, AC5, AC7, AC9; RPT-01; r3_contract.md sections 0 and 3). Save, edit, share and retire with their
/// events (reporting.report.saved / shared / retired); the spec is stored, never rows; sharing never widens data (the VIEWER's access applies:
/// a Site A viewer of a shared cost report sees no cost column and only own-site rows); retire only: DELETE /reports/saved/{id} is 405 with the
/// record-specific refusal and security.delete_denied; another organization gets 404; reports.view without reports.create is 403. Red until R3.
/// </summary>
public sealed class R3SavedReportTests(TestDatabase fx)
{
    private static readonly string[] StockCols = ["part", "storeroom", "on_hand", "average_unit_cost", "stock_value"];

    [Fact] // RPT-02-AC1 / SR1-SR4: save (spec stored, no rows; reporting.report.saved), edit with row version (saved again), share with a role (reporting.report.shared; listed for that role), retire (reporting.report.retired; hidden)
    public async Task RPT02_AC1_GivenSavedReport_WhenEditedSharedRetired_ThenEachAuditedAndListsFollow()
    {
        var f = await R2Fix.FixtureAsync(fx, "r3s-life", ownSite: false);
        var orders = await OpenOrdersAsync(fx, f, 2, siteB: false);
        var number = await fx.AsAppAsync(f.Org, c => Sql.ScalarAsync<string>(c, "SELECT number FROM app.work_order WHERE id = @w", ("w", orders[0])));
        var supervisor = await f.C.BaselineAsync(fx, "r3ssup", BaselineRoles.Supervisor);
        var seq = await SeqAsync(fx, f.Org);
        var name = "Open by priority " + R2Fix.Hex(4);

        var id = await SaveOkAsync(f.Admin, name, Spec("ds_work_orders", ["number", "priority", "status"]));
        Assert.Equal(1L, await AuditSinceAsync(fx, f.Org, ReportSaved, seq));
        Assert.Contains(name, await AuditTextAsync(fx, f.Org, ReportSaved, seq), StringComparison.Ordinal);
        var spec = await fx.AsAppAsync(f.Org, c => Sql.ScalarAsync<string>(c, "SELECT spec::text FROM app.saved_report WHERE id = @i", ("i", id)));
        Assert.DoesNotContain(number, spec, StringComparison.Ordinal);

        var view = await Inv.StatusAsync(await f.Admin.GetAsync($"{Saved}/{id}"), HttpStatusCode.OK, "GET saved report");
        await Inv.OkAsync(await PutOpAsync(f.Admin, $"{Saved}/{id}", new Dictionary<string, object?>
        {
            ["name"] = name + " v2", ["description"] = "Edited (QA)", ["dataset"] = "ds_work_orders", ["spec"] = Spec("ds_work_orders", ["number", "status"]), ["rowVersion"] = I(view, "rowVersion") ?? 1,
        }), "edit saved report");
        Assert.Equal(2L, await AuditSinceAsync(fx, f.Org, ReportSaved, seq));

        Assert.DoesNotContain(await Inv.ListAsync(supervisor.Client, Saved), r => Inv.Id(r) == id);
        await Inv.OkAsync(await ShareAsync(f.Admin, $"{Saved}/{id}", [await RoleIdAsync(fx, f.Org, BaselineRoles.Supervisor)]), "share with the Supervisor role");
        Assert.Equal(1L, await AuditSinceAsync(fx, f.Org, ReportShared, seq));
        Assert.Contains(await Inv.ListAsync(supervisor.Client, Saved), r => Inv.Id(r) == id);

        await Inv.OkAsync(await RetireAsync(f.Admin, $"{Saved}/{id}"), "retire");
        Assert.Equal(1L, await AuditSinceAsync(fx, f.Org, ReportRetired, seq));
        Assert.DoesNotContain(await Inv.ListAsync(f.Admin, Saved), r => Inv.Id(r) == id);
        Assert.Equal(1L, await fx.CountAsync(f.Org, "SELECT count(*) FROM app.saved_report WHERE id = @i AND retired_at IS NOT NULL", ("i", id)));
    }

    [Fact] // RPT-02-AC5 / RPT-22-AC2 / contract 0 "sharing never widens data" (K315): a shared stock report with cost columns: a Site A viewer without view_costs sees no cost column and only Site A rows; a Site B filter is 404; the baseline Technician is 403 (A11)
    public async Task RPT02_AC5_GivenSharedCostReport_WhenSiteAViewerRuns_ThenNoCostAndOwnSiteOnly()
    {
        // Run 6 K315 (A11 binding): a saved-report run needs reports.view plus a catalog verb, so the baseline Technician (reports.view
        // only) is refused 403 (asserted below); the never-widens check moved to a Site A viewer of a custom role holding reports.export
        // and inventory.view but not work_orders.view_costs (QA choice, stated in the report)
        var c = await CtxAsync(fx, "r3s-widen");
        var x = c.I;
        var (_, mainA) = await Inv.StoreroomAsync(fx, x, x.SiteA);
        var (_, mainB) = await Inv.StoreroomAsync(fx, x, x.SiteB);
        await Inv.ReceiveOkAsync(x.Admin, await Inv.PartAsync(x), mainA, 2m, x.Each, 9.8765m);
        await Inv.ReceiveOkAsync(x.Admin, await Inv.PartAsync(x), mainB, 2m, x.Each, 9.8765m);
        var tech = await c.BaselineAsync(fx, "r3stech", BaselineRoles.Technician, c.SiteA);
        var viewer = await c.PermsAsync(fx, "r3sviewa", [c.SiteA], "reports.view", "reports.export", "inventory.view");
        var viewerRole = await fx.AsAppAsync(c.Org, cn => Sql.ScalarAsync<Guid>(cn, "SELECT role_id FROM app.role_assignment WHERE user_id = @u LIMIT 1", ("u", viewer.Id)));
        var id = await SaveOkAsync(c.Admin, "Stock value (QA) " + R2Fix.Hex(4), Spec("ds_stock", StockCols));
        await Inv.OkAsync(await ShareAsync(c.Admin, $"{Saved}/{id}", [viewerRole, await RoleIdAsync(fx, c.Org, BaselineRoles.Technician)]), "share with the viewer and Technician roles");

        var adminRun = await Inv.StatusAsync(await c.Admin.GetAsync($"{Saved}/{id}/run"), HttpStatusCode.OK, "administrator run");
        var viewRun = await Inv.StatusAsync(await viewer.Client.GetAsync($"{Saved}/{id}/run"), HttpStatusCode.OK, "Site A viewer run of the shared report");

        Assert.NotEmpty(CostCols(adminRun));
        Assert.True(I(adminRun, "total") == 2, $"administrator: both sites: {adminRun.ToJsonString()}");
        Assert.Empty(CostCols(viewRun));
        Assert.DoesNotContain("9.8765", viewRun.ToJsonString(), StringComparison.Ordinal);
        Assert.True(I(viewRun, "total") == 1, $"viewer: Site A row only: {viewRun.ToJsonString()}");
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.Client.GetAsync($"{Saved}/{id}/run?siteId={c.SiteB}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.Client.GetAsync($"{Saved}/{id}/run")).StatusCode); // A11: reports.view alone
    }

    [Fact] // RPT-02-AC7 / contract 0: DELETE /reports/saved/{id} is 405 with the record-specific refusal and one security.delete_denied; the report remains; another organization's DELETE is 404 with no event of its own
    public async Task RPT02_AC7_GivenSavedReport_WhenDeleteSent_Then405RecordSpecificAndOtherOrg404()
    {
        var a = await CtxAsync(fx, "r3s-del-a");
        var b = await CtxAsync(fx, "r3s-del-b");
        var id = await SaveOkAsync(a.Admin, "Kept report (QA) " + R2Fix.Hex(4), Spec("ds_work_orders", ["number"]));

        await DeleteRefusedAsync(fx, a.Org, a.Admin, $"{Saved}/{id}", id, "DELETE saved report");
        var other = await DeleteAsync(b.Admin, $"{Saved}/{id}");

        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", DeleteDenied)));
        Assert.Equal(1L, await fx.CountAsync(a.Org, "SELECT count(*) FROM app.saved_report WHERE id = @i AND retired_at IS NULL", ("i", id)));
    }

    [Fact] // RPT-02-AC9: organization B reading, running or editing an organization A saved report id gets 404 (same body as a missing id); reports.view without reports.create is 403 and nothing is stored
    public async Task RPT02_AC9_GivenOtherOrgOrNoCreate_WhenSavedReportUsed_Then404Or403()
    {
        var a = await CtxAsync(fx, "r3s-iso-a");
        var b = await CtxAsync(fx, "r3s-iso-b");
        var id = await SaveOkAsync(a.Admin, "Org A report (QA) " + R2Fix.Hex(4), Spec("ds_work_orders", ["number"]));
        var viewer = await a.PermsAsync(fx, "savedview", [], "reports.view", "work_orders.view");
        var before = await fx.CountAsync(a.Org, "SELECT count(*) FROM app.saved_report");

        var cross = await Inv.NotFoundBodyAsync(await b.Admin.GetAsync($"{Saved}/{id}"), "other org GET");
        var missing = await Inv.NotFoundBodyAsync(await b.Admin.GetAsync($"{Saved}/{Guid.CreateVersion7()}"), "missing GET");
        Assert.Equal(missing, cross);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Saved}/{id}/run")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Saved}/{id}/export")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RetireAsync(b.Admin, $"{Saved}/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SaveAsync(viewer.Client, "Not allowed (QA)", Spec("ds_work_orders", ["number"]))).StatusCode);
        Assert.Equal(before, await fx.CountAsync(a.Org, "SELECT count(*) FROM app.saved_report"));
    }

    [Fact] // RPT-02 SR1 negative floor: a missing name and an unknown column are refused 422 and nothing is stored; a 81-character name is refused
    public async Task RPT02_GivenInvalidSave_WhenPosted_Then422AndNothingStored()
    {
        var c = await CtxAsync(fx, "r3s-invalid");
        var before = await fx.CountAsync(c.Org, "SELECT count(*) FROM app.saved_report");

        Assert.Equal(422, (int)(await SaveAsync(c.Admin, "", Spec("ds_work_orders", ["number"]))).StatusCode);
        Assert.Equal(422, (int)(await SaveAsync(c.Admin, "   ", Spec("ds_work_orders", ["number"]))).StatusCode);
        Assert.Equal(422, (int)(await SaveAsync(c.Admin, new string('n', 81), Spec("ds_work_orders", ["number"]))).StatusCode);
        await RefusedCodeAsync(await SaveAsync(c.Admin, "Bad column (QA)", Spec("ds_work_orders", ["no_such_column"])), 422, "column_unknown", "save with an unknown column");

        Assert.Equal(before, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.saved_report"));
    }

    [Fact] // RPT-23 (saved report export): a saved report export streams with one reporting.export.created and needs reports.export (its owner without it is 403)
    public async Task RPT23_GivenSavedReport_WhenExported_ThenStreamedOneEventAndVerbNeeded()
    {
        var f = await R2Fix.FixtureAsync(fx, "r3s-export", ownSite: false);
        await OpenOrdersAsync(fx, f, 2, siteB: false);
        var id = await SaveOkAsync(f.Admin, "Export me (QA) " + R2Fix.Hex(4), Spec("ds_work_orders", ["number", "status"]));
        var planner = await f.C.PermsAsync(fx, "savednoexp", [], "reports.view", "reports.create", "work_orders.view", "work_orders.export");
        var own = await SaveOkAsync(planner.Client, "Planner own (QA) " + R2Fix.Hex(4), Spec("ds_work_orders", ["number"]));
        var seq = await SeqAsync(fx, f.Org);

        var csv = await StreamedCsvAsync(f.Admin, $"{Saved}/{id}/export");

        Assert.Equal(2, csv.DataRows);
        Assert.Equal(1L, await AuditSinceAsync(fx, f.Org, ExportCreatedRpt, seq));
        Assert.Equal(HttpStatusCode.Forbidden, (await planner.Client.GetAsync($"{Saved}/{own}/export")).StatusCode);
    }
}
