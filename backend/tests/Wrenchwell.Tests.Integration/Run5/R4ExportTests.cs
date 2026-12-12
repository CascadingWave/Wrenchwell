using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R4, exports with their own verbs (INV-33-AC6-AC8, AC10; r4_design.md K234 and section 5): every export is text/csv with a UTF-8 BOM
/// and writes ONE inventory.export.created / purchasing.export.created event carrying the filter and the row count and never a row; the
/// export verb is needed in addition to view (403); part cost columns only with the PartService cost gate (work_orders.view_costs); vendor
/// contact email and phone only with purchasing.edit as well; the tax id never; purchase orders one row per line with prices only for
/// purchasing.order holders. Red until R4 exists.
/// </summary>
public sealed class R4ExportTests(TestDatabase fx)
{
    private const string Pe = Inv.Api + "/purchasing";

    public static TheoryData<string> InventoryExports() =>
        new($"{Inv.Api}/inventory/parts/export.csv", $"{Inv.Api}/inventory/stock/export.csv", $"{Inv.Api}/inventory/ledger/export.csv", $"{Inv.Api}/inventory/counts/export.csv",
            $"{Inv.Api}/inventory/calibration/export.csv");

    public static TheoryData<string> PurchasingExports() =>
        new($"{Pe}/vendors/export.csv", $"{Pe}/orders/export.csv", $"{Pe}/requisitions/export.csv", $"{Pe}/receipts/export.csv");

    private Task<Ctx> XAsync() => CtxAsync(fx, "r4-export");

    [Theory] // INV-33-AC7 / K234: each inventory export answers text/csv with a BOM and writes exactly one inventory.export.created with a row count; a user with inventory.view only is 403
    [MemberData(nameof(InventoryExports))]
    public async Task INV33_AC7_GivenInventoryExport_WhenDownloaded_ThenCsvOneAuditAndOwnVerb(string path)
    {
        var x = await XAsync();
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 2m, x.Each, 3m);
        var viewer = await x.RoleUserAsync(fx, "r4expview", "inventory.view", "purchasing.view");
        var seq = await MaxSeqAsync(fx, x.Org);

        var csv = await CsvAsync(x.Admin, path);

        Assert.Equal(HttpStatusCode.OK, csv.Status);
        Assert.Equal("text/csv", csv.MediaType);
        Assert.True(HasBom(csv.Bytes), $"{path} starts with a UTF-8 BOM");
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, ExportCreated, seq));
        Assert.Contains("row_count", await AuditTextSinceAsync(fx, x.Org, ExportCreated, seq), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync(path)).StatusCode);
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, ExportCreated, seq));
    }

    [Theory] // INV-33-AC7 / K234: each purchasing export answers text/csv with a BOM and writes exactly one purchasing.export.created; a user with purchasing.view only is 403
    [MemberData(nameof(PurchasingExports))]
    public async Task INV33_AC7_GivenPurchasingExport_WhenDownloaded_ThenCsvOneAuditAndOwnVerb(string path)
    {
        var x = await XAsync();
        await PoChainAsync(fx, x, 2m, 4m);
        var viewer = await x.RoleUserAsync(fx, "r4expview", "inventory.view", "purchasing.view");
        var seq = await MaxSeqAsync(fx, x.Org);

        var csv = await CsvAsync(x.Admin, path);

        Assert.Equal(HttpStatusCode.OK, csv.Status);
        Assert.Equal("text/csv", csv.MediaType);
        Assert.True(HasBom(csv.Bytes), $"{path} starts with a UTF-8 BOM");
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, ExportCreatedPurchasing, seq));
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.GetAsync(path)).StatusCode);
    }

    [Fact] // INV-33-AC8 / K234: the parts export of an exporter without work_orders.view_costs has no cost column and no cost figure; the administrator's has them; the audit payload carries no part number (no rows)
    public async Task INV33_AC8_GivenNoViewCosts_WhenPartsExported_ThenNoCostColumns()
    {
        var x = await XAsync();
        var part = await PartAsync(x);
        var number = S(await GetPartAsync(x.Admin, part), "partNumber")!;
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 2m, x.Each, 7.3456m);
        var exporter = await x.RoleUserAsync(fx, "r4expinv", "inventory.view", "inventory.export");
        var seq = await MaxSeqAsync(fx, x.Org);

        var plain = await CsvAsync(exporter.Client, $"{Inv.Api}/inventory/parts/export.csv");
        var full = await CsvAsync(x.Admin, $"{Inv.Api}/inventory/parts/export.csv");

        Assert.Equal(HttpStatusCode.OK, plain.Status);
        Assert.Contains(number, plain.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("cost", plain.Header, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("7.3456", plain.Text, StringComparison.Ordinal);
        Assert.Contains("cost", full.Header, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(number, await AuditTextSinceAsync(fx, x.Org, ExportCreated, seq), StringComparison.Ordinal);
    }

    [Fact] // K234: vendor contact email and phone only for an exporter who also holds purchasing.edit; the tax id is never exported
    public async Task INV33_K234_GivenVendorExport_WhenExportedWithAndWithoutEdit_ThenContactsGatedAndTaxIdNever()
    {
        var x = await XAsync();
        var v = Id(await OkAsync(await CreateVendorAsync(x.Admin, VendorName("Export Bearings"), taxId: "55-6667778"), "vendor"));
        var email = $"exp.{Guid.NewGuid().ToString("N")[..6]}@vendor-qa.test";
        await OkAsync(await AddContactAsync(x.Admin, v, "Jo Export (synthetic)", email, primary: true), "contact");
        var plainUser = await x.RoleUserAsync(fx, "r4expven", "purchasing.view", "purchasing.export");
        var editUser = await x.RoleUserAsync(fx, "r4expvenedit", "purchasing.view", "purchasing.export", "purchasing.edit");

        var plain = await CsvAsync(plainUser.Client, $"{Pe}/vendors/export.csv");
        var edit = await CsvAsync(editUser.Client, $"{Pe}/vendors/export.csv");
        var admin = await CsvAsync(x.Admin, $"{Pe}/vendors/export.csv");

        Assert.DoesNotContain(email, plain.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("555 0100", plain.Text, StringComparison.Ordinal);
        Assert.Contains(email, edit.Text, StringComparison.OrdinalIgnoreCase);
        Assert.All(new[] { plain, edit, admin }, f =>
        {
            Assert.DoesNotContain("55-6667778", f.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("tax", f.Header, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact] // K234: the purchase order export is one row per line; prices and totals only for a purchasing.order holder
    public async Task INV33_AC8_GivenTwoLinePo_WhenExported_ThenRowPerLineAndPricesGated()
    {
        var x = await XAsync();
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var req = await ApprovedReqAsync(x, await VendorAsync(x), ReqLine(await PartAsync(x), 3m, 6.1234m, room), ReqLine(await PartAsync(x), 2m, 8.4321m, room));
        await OkAsync(await CreatePoAsync(x.Admin, req), "PO");
        var po = Assert.Single(await PoIdsAsync(fx, x.Org, req));
        var number = await PoNumberAsync(fx, x.Org, po);
        var exporter = await x.RoleUserAsync(fx, "r4exppo", "purchasing.view", "purchasing.export");

        var plain = await CsvAsync(exporter.Client, $"{Pe}/orders/export.csv");
        var full = await CsvAsync(x.Admin, $"{Pe}/orders/export.csv");

        Assert.Equal(2, full.Text.Split('\n').Count(l => l.Contains(number, StringComparison.Ordinal)));
        Assert.Contains("6.1234", full.Text, StringComparison.Ordinal);
        Assert.Equal(2, plain.Text.Split('\n').Count(l => l.Contains(number, StringComparison.Ordinal)));
        Assert.DoesNotContain("6.1234", plain.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("price", plain.Header, StringComparison.OrdinalIgnoreCase);
    }
}
