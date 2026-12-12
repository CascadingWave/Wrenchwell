using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Inventory;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Gate 4 fix loop, fixer F3 (cse_r5_report.md; g4_fix_brief.md K250, K253): the export row cap (CSE-R5-20: rules inventory.export / purchasing.export
/// max_rows, 422 export_too_large, nothing recorded), the parts import storeroom scope (CSE-R5-39: import AND edit sites), the count export scope
/// (CSE-R5-40: view intersected with export), the requisition estimate gate on the export (CSE-R5-41 / K250) and the purchase order export prices for
/// purchasing.approve holders (K250 export side), and the inventory notice recipients (CSE-R5-44: the verb AND inventory.view at the site).
/// Each test fails on the code before the fix and passes after it.
/// </summary>
public sealed class G4ImportExportTests(TestDatabase fx)
{
    private const string Pe = Inv.Api + "/purchasing";

    private Task<string> RoomCodeAsync(Guid org, Guid room) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT code FROM app.stock_location WHERE id = @r", ("r", room)));

    private static async Task AssertTooLargeAsync(HttpResponseMessage res, string path)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == 422, $"{path} over the cap answers 422: {(int)res.StatusCode} {body}");
        Assert.Contains("export-too-large", body, StringComparison.Ordinal);
    }

    /// <summary>A second role holding <paramref name="permissions"/> at <paramref name="sites"/>, assigned to the user; a fresh session is returned.</summary>
    private async Task<ApiClient> AddRoleAsync(Ctx x, U u, Guid[] sites, params string[] permissions)
    {
        var role = await OkAsync(await x.Admin.PostAsync($"{Inv.Api}/roles",
            new { name = $"QA G4F3 {Guid.NewGuid():N}"[..28], description = "G4 F3 extra role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null }), "create role");
        await OkAsync(await x.Admin.PostAsync($"{Inv.Api}/users/{u.Id}/role-assignments",
            new { roleId = Id(role), allSites = sites.Length == 0, siteIds = sites, reason = "QA G4 F3 extra grant" }), "assign role");
        return await fx.SessionAsync(x.Code, u.Email);
    }

    [Fact] // CSE-R5-20 / K253: over inventory.export max_rows the parts, stock and ledger exports answer 422 export_too_large and record no export event
    public async Task CSE20_GivenInventoryCap_WhenExportOverCap_Then422AndNoEvent()
    {
        var x = await CtxAsync(fx, "g4f3-cap-inv");
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, await PartAsync(x), main, 1m, x.Each, 2m);
        await ReceiveOkAsync(x.Admin, await PartAsync(x), main, 1m, x.Each, 2m);
        await OrgRulesAsync(fx, x, "inventory.export", ("max_rows", 1));
        var seq = await MaxSeqAsync(fx, x.Org);

        foreach (var path in new[] { $"{Inv.Api}/inventory/parts/export.csv", $"{Inv.Api}/inventory/stock/export.csv", $"{Inv.Api}/inventory/ledger/export.csv" })
            await AssertTooLargeAsync(await x.Admin.GetAsync(path), path);

        Assert.Equal(0L, await AuditSinceAsync(fx, x.Org, ExportCreated, seq));
        await OrgRulesAsync(fx, x, "inventory.export", ("max_rows", 50000));
        Assert.Equal(HttpStatusCode.OK, (await CsvAsync(x.Admin, $"{Inv.Api}/inventory/parts/export.csv")).Status);
    }

    [Fact] // CSE-R5-20 sibling (count sheet export, K253): over the cap the count export is refused too (never truncated)
    public async Task CSE20_GivenCountSheets_WhenExportOverCap_Then422()
    {
        var x = await CtxAsync(fx, "g4f3-cap-cnt");
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        await PlannedCountAsync(x.Admin, room, await PartAsync(x));
        await OrgRulesAsync(fx, x, "inventory.export", ("max_rows", 0));

        await AssertTooLargeAsync(await x.Admin.GetAsync($"{Inv.Api}/inventory/counts/export.csv"), "counts export");
    }

    [Fact] // CSE-R5-20 / K253 (purchasing side): over purchasing.export max_rows the vendors and requisitions exports answer 422 export_too_large
    public async Task CSE20_GivenPurchasingCap_WhenExportOverCap_Then422()
    {
        var x = await CtxAsync(fx, "g4f3-cap-pur");
        await VendorAsync(x);
        await VendorAsync(x);
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        await ReqAsync(x.Admin, ReqBody(x.SiteA, null, ReqLine(await PartAsync(x), 1m, 2m, room)));
        await OrgRulesAsync(fx, x, "purchasing.export", ("max_rows", 0));
        var seq = await MaxSeqAsync(fx, x.Org);

        await AssertTooLargeAsync(await x.Admin.GetAsync($"{Pe}/vendors/export.csv"), "vendors export");
        await AssertTooLargeAsync(await x.Admin.GetAsync($"{Pe}/requisitions/export.csv"), "requisitions export");
        Assert.Equal(0L, await AuditSinceAsync(fx, x.Org, ExportCreatedPurchasing, seq));
    }

    [Fact] // CSE-R5-39 (K233, INV-33-AC9): an importer who may edit parts everywhere but import only at Site A: a Site B storeroom on a parts row is worded exactly like an unknown storeroom
    public async Task CSE39_GivenImportAtSiteAOnly_WhenPartsRowNamesSiteBStoreroom_ThenSameErrorAsUnknown()
    {
        var x = await CtxAsync(fx, "g4f3-imp39");
        var (roomB, _) = await StoreroomAsync(fx, x, x.SiteB);
        var codeB = await RoomCodeAsync(x.Org, roomB);
        const string Ghost = "NOSUCHROOM";
        var u = await SiteRoleUserAsync(fx, x, "g4imp39", [], "imports.view", "imports.create", "inventory.view", "inventory.create", "inventory.edit");
        var client = await AddRoleAsync(x, u, [x.SiteA], "inventory.view", "inventory.import");
        var each = await UnitCodeAsync(x.Admin, x.Each);
        string a = Unique("G4A"), b = Unique("G4B");
        var csv = await TemplateCsvAsync(x.Admin, "parts",
            Cells(("part_number", a), ("description", "Seal kit (synthetic)"), ("base_unit_code", each), ("storeroom_code", codeB), ("min_quantity", "2")),
            Cells(("part_number", b), ("description", "Seal kit (synthetic)"), ("base_unit_code", each), ("storeroom_code", Ghost), ("min_quantity", "2")));

        var batch = R5Imports.Id(await R5Imports.StageAsync(client, "parts", csv, "parts-g4.csv"));
        await R5Imports.DryRunAsync(client, batch);

        var rows = await ImportRowsAsync(client, batch);
        Assert.All(rows, r => Assert.Equal("error", S(r, "outcome")));
        var mb = MessagesOf(rows.Single(r => r["rawValues"]?["storeroom_code"]?.ToString() == codeB)).Replace(codeB, "X", StringComparison.Ordinal);
        var mg = MessagesOf(rows.Single(r => r["rawValues"]?["storeroom_code"]?.ToString() == Ghost)).Replace(Ghost, "X", StringComparison.Ordinal);
        Assert.Equal(mg, mb);
    }

    [Fact] // CSE-R5-40: a caller who views Site A only but holds inventory.export everywhere exports only Site A's count sheets (view intersected with export)
    public async Task CSE40_GivenViewAOnlyExportAll_WhenCountsExported_ThenSiteBSheetAbsent()
    {
        var x = await CtxAsync(fx, "g4f3-cnt40");
        var (roomA, _) = await StoreroomAsync(fx, x, x.SiteA);
        var (roomB, _) = await StoreroomAsync(fx, x, x.SiteB);
        var sheetA = S(await CountViewAsync(x.Admin, await PlannedCountAsync(x.Admin, roomA, await PartAsync(x))), "number")!;
        var sheetB = S(await CountViewAsync(x.Admin, await PlannedCountAsync(x.Admin, roomB, await PartAsync(x))), "number")!;
        var u = await SiteRoleUserAsync(fx, x, "g4cnt40", [x.SiteA], "inventory.view");
        var client = await AddRoleAsync(x, u, [], "inventory.export");

        var csv = await CsvAsync(client, $"{Inv.Api}/inventory/counts/export.csv");

        Assert.Equal(HttpStatusCode.OK, csv.Status);
        Assert.Contains(sheetA, csv.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(sheetB, csv.Text, StringComparison.Ordinal);
    }

    [Fact] // CSE-R5-41 / K250: the requisitions export carries the estimated total only for the requester and holders of create, approve or order; view + export sees no estimate
    public async Task CSE41_GivenViewExportOnly_WhenRequisitionsExported_ThenNoEstimate()
    {
        var x = await CtxAsync(fx, "g4f3-req41");
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        await ReqAsync(x.Admin, ReqBody(x.SiteA, null, ReqLine(await PartAsync(x), 3m, 6.1234m, room)));
        var plain = await x.RoleUserAsync(fx, "g4req41", "purchasing.view", "purchasing.export");

        var view = await CsvAsync(plain.Client, $"{Pe}/requisitions/export.csv");
        var admin = await CsvAsync(x.Admin, $"{Pe}/requisitions/export.csv");

        Assert.Equal(HttpStatusCode.OK, view.Status);
        Assert.DoesNotContain("estimate", view.Header, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("18.37", view.Text, StringComparison.Ordinal);
        Assert.Contains("estimate", admin.Header, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // K250 (export side): a purchasing.approve holder without purchasing.order sees the purchase order prices in the export, as on the screens
    public async Task K250_GivenApproveHolder_WhenOrdersExported_ThenPrices()
    {
        var x = await CtxAsync(fx, "g4f3-po250");
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var req = await ApprovedReqAsync(x, await VendorAsync(x), ReqLine(await PartAsync(x), 3m, 6.1234m, room));
        await OkAsync(await CreatePoAsync(x.Admin, req), "PO");
        var approver = await x.RoleUserAsync(fx, "g4po250", "purchasing.view", "purchasing.export", "purchasing.approve");

        var csv = await CsvAsync(approver.Client, $"{Pe}/orders/export.csv");

        Assert.Equal(HttpStatusCode.OK, csv.Status);
        Assert.Contains("price", csv.Header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("6.1234", csv.Text, StringComparison.Ordinal);
    }

    [Fact] // CSE-R5-44: the storeroom notice recipients (stock expiring, calibration due, reservation and transfer aged) hold inventory.receive AND inventory.view at the site
    public async Task CSE44_GivenReceiveWithoutView_WhenRecipientsComputed_ThenExcluded()
    {
        var x = await CtxAsync(fx, "g4f3-not44");
        var blind = await SiteRoleUserAsync(fx, x, "g4not44a", [x.SiteA], "inventory.receive");
        var seeing = await SiteRoleUserAsync(fx, x, "g4not44b", [x.SiteA], "inventory.receive", "inventory.view");

        var to = await fx.Services.GetRequiredService<IUnitOfWork>().RunAsync(x.Org, sp => sp.GetRequiredService<InventoryR4Support>().StoreroomUsersAsync(x.SiteA, CancellationToken.None));

        Assert.DoesNotContain(blind.Id, to);
        Assert.Contains(seeing.Id, to);
    }
}
