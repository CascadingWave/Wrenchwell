using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R4 carry-overs and hardening (CO-R5-2 AC1, AC3; K238 leftovers; K239 retention / F119): CSE-25 print and CSV halves (no part cost for a
/// caller without work_orders.view_costs in the order read the print view uses, and the list CSV needs the export verb and shows cost columns
/// only with view_costs); O1/O2 on the PM schedule import (an export-limited caller's Site B row changes nothing and the Site B target stays);
/// every Run 5 table registered as a retention record type (never purged except stock_reservation) and a legal hold placeable on a Run 5
/// record; the Reorder off toggle and the vendor contact edit (K238). Red until R4 exists.
/// </summary>
public sealed class R4CarryOverTests(TestDatabase fx)
{
    /// <summary>Every Run 5 table (M059-M063 and the R4 count / calibration tables) except the derived stock_balance and the job heartbeat (K239).</summary>
    public static readonly string[] Run5Tables =
    [
        "unit_of_measure", "part", "part_supplier_number", "part_uom_conversion", "part_storeroom_setting", "part_cost", "stock_location", "stock_transaction",
        "stock_reservation", "part_alternate", "part_class_suitability", "part_attachment", "stock_transfer", "stock_transfer_line", "part_line_review",
        "vendor", "vendor_contact", "vendor_insurance_certificate", "part_vendor", "part_price", "requisition", "requisition_line", "requisition_decision",
        "purchase_order", "purchase_order_line", "purchase_order_revision", "purchase_order_send_record", "po_receipt", "po_receipt_line",
        "count_sheet", "count_line", "calibration_record", "calibration_point",
    ];

    [Fact] // CO-2-AC1 (CSE-25): a Technician without view_costs reads the order (the print view's source) and its part lines with no cost key, and the list CSV is 403 without the export verb; an exporter without view_costs gets no cost column; the administrator gets both
    public async Task CO2_AC1_GivenNoViewCosts_WhenOrderPrintedOrExported_ThenNoPartCost()
    {
        var w = await WoAsync(fx, "r4-cse25");
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, room);
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 2m), "issue");
        var tec = await R3bQa.UserAsync(fx, w.X, "TEC", "r4cse25", w.I.SiteA);
        var exporter = await w.I.RoleUserAsync(fx, "r4cse25exp", "work_orders.view", "work_orders.export");
        string[] costKeys = ["unitCostUsd", "lineCostUsd", "partsCost", "costUsd"];

        var order = await StatusAsync(await tec.Client.GetAsync($"{WorkOrders}/{wo}"), HttpStatusCode.OK, "technician reads the order");
        Assert.Empty(AllKeys(order).Intersect(costKeys));
        Assert.Empty(AllKeys(await LinesNodeAsync(tec.Client, wo)).Intersect(costKeys));
        Assert.Contains(AllKeys(await LinesNodeAsync(w.Admin, wo)), k => k == "unitCostUsd");

        Assert.Equal(HttpStatusCode.Forbidden, (await tec.Client.GetAsync($"{WorkOrders}/export.csv")).StatusCode);
        var plain = await CsvAsync(exporter.Client, $"{WorkOrders}/export.csv");
        Assert.Equal(HttpStatusCode.OK, plain.Status);
        Assert.DoesNotContain("cost", plain.Header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("cost", (await CsvAsync(w.Admin, $"{WorkOrders}/export.csv")).Header, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // CO-2-AC3 (O1/O2): a caller who views Sites A and B, exports at Site A only and may create and edit previews the administrator's export row of a Site B-only PM: no update and no proposal, no error naming the Site B schedule; the Site B target stays live; the administrator (export at both) sees the row unchanged
    public async Task CO2_AC3_GivenExportLimitedImporter_WhenSiteBRowPreviewed_ThenTreatedAsUnknownAndNothingChanged()
    {
        var c = await R2Pm.SetupAsync(fx, "r5r4-o1o2");
        var name = "QAO1 " + Guid.NewGuid().ToString("N")[..8] + " Site B only";
        var pm = R1b.Id(await R2Pm.ActiveAsync(c, R2Pm.Input(c, name: name, targets: [R2Pm.AssetTarget(c.X.Site2Asset, c.Site2)])));
        var rows = R4Pm.Csv.Parse(await R4Pm.ExportOkAsync(c.Admin, q: name));
        var file = R4Pm.Csv.Write([rows[0], Assert.Single(rows.Skip(1), r => r.Length > 1)]);
        var user = await RF2.ViewAbExportAAsync(fx, c, "r4o1o2", "scheduling.create", "scheduling.edit");

        var report = await R4Pm.PreviewOkAsync(user.Client, file, "o1o2.csv");

        Assert.Equal(0, R4Pm.N(report, "updates"));
        Assert.Equal(0, R4Pm.N(report, "proposals"));
        Assert.DoesNotContain(R4Pm.Errors(report), e => e.ToJsonString().Contains(name, StringComparison.Ordinal));
        var admin = await R4Pm.PreviewOkAsync(c.Admin, file, "o1o2-admin.csv");
        Assert.Empty(R4Pm.Errors(admin));
        Assert.Equal(0, R4Pm.N(admin, "updates") + R4Pm.N(admin, "creates"));
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.pm_target WHERE pm_schedule_id = @p AND asset_id = @a AND removed_at IS NULL",
            ("p", pm), ("a", c.X.Site2Asset)));
    }

    [Fact] // K239 / INV s.21 / PUR s.15: every Run 5 table is a retention record type; purge is supported only for stock_reservation
    public async Task K239_GivenRecordTypes_WhenRead_ThenEveryRun5TableRegisteredWithPurgeFlags()
    {
        await using var super = await fx.OpenAsync(DbRole.Super);
        var rows = (await Sql.RowsAsync(super, "SELECT table_name || '|' || purge_supported FROM rules.record_type")).Select(r => r.Split('|'))
            .GroupBy(r => r[0].Contains('.', StringComparison.Ordinal) ? r[0][(r[0].IndexOf('.', StringComparison.Ordinal) + 1)..] : r[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First()[1], StringComparer.Ordinal);

        var missing = Run5Tables.Where(t => !rows.ContainsKey(t)).ToList();
        Assert.True(missing.Count == 0, "Run 5 tables not registered as record types: " + string.Join(", ", missing));
        var purgeable = Run5Tables.Where(t => string.Equals(rows[t], "true", StringComparison.OrdinalIgnoreCase) || rows[t] == "True").ToList();
        Assert.Equal(["stock_reservation"], purgeable);
    }

    [Fact] // F119 / K239: a legal hold can be placed on a Run 5 record (a vendor)
    public async Task K239_GivenVendor_WhenLegalHoldPlaced_ThenAccepted()
    {
        var x = await CtxAsync(fx, "r4-hold");
        var v = await VendorAsync(x);

        var res = await x.Admin.PostAsync($"{Inv.Api}/records/holds", new { scopeKind = "record", scopeRecordId = v, reason = "Supplier dispute, keep all records (QA)" });

        Assert.True(res.IsSuccessStatusCode, $"a hold on a Run 5 record: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    [Fact] // K238 (INV-20 Reorder off): PUT .../storerooms/{storeroomId}/reorder {reorderOff: true} turns the stocking row's reorder off; a user without inventory.edit is 403
    public async Task K238_GivenStockingRow_WhenReorderOffToggled_ThenStoredAndGated()
    {
        var x = await CtxAsync(fx, "r4-leftovers");
        var part = await PartAsync(x);
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        await OkAsync(await StockingAsync(x.Admin, part, room, 2m, 10m), "stocking row");
        var viewer = await x.RoleUserAsync(fx, "r4roview", "inventory.view");
        var path = $"{Inv.Api}/inventory/parts/{part}/storerooms/{room}/reorder";

        Assert.Equal(HttpStatusCode.Forbidden, (await OpPutAsync(viewer.Client, path, new Dictionary<string, object?> { ["reorderOff"] = true })).StatusCode);
        await OkAsync(await OpPutAsync(x.Admin, path, new Dictionary<string, object?> { ["reorderOff"] = true }), "reorder off");

        Assert.False(await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<bool>(c, "SELECT reorder_enabled FROM app.part_storeroom_setting WHERE part_id = @p AND storeroom_id = @r", ("p", part), ("r", room))));
    }

    [Fact] // K238 (INV-22 contact edit): PUT /purchasing/vendors/{id}/contacts/{contactId} changes the contact; the new address is never in an audit payload
    public async Task K238_GivenContact_WhenEdited_ThenStoredAndAddressNotAudited()
    {
        var x = await CtxAsync(fx, "r4-leftovers");
        var v = await VendorAsync(x);
        await OkAsync(await AddContactAsync(x.Admin, v, "Ari Desk (synthetic)", "ari.desk@vendor-qa.test"), "contact");
        var contact = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.vendor_contact WHERE vendor_id = @v", ("v", v)));
        var email = $"ari.{Guid.NewGuid().ToString("N")[..6]}@vendor-qa.test";
        var seq = await MaxSeqAsync(fx, x.Org);

        await OkAsync(await OpPutAsync(x.Admin, $"{Vendors}/{v}/contacts/{contact}", new Dictionary<string, object?>
        {
            ["name"] = "Ari Desk (synthetic)", ["role"] = "Orders", ["email"] = email, ["phone"] = "+1 555 0199", ["isPrimary"] = true, ["notes"] = null,
        }), "edit contact");

        Assert.Equal(email, S(await RowAsync(fx, x.Org, "vendor_contact", contact), "email"));
        Assert.DoesNotContain(email, await PurchasingAuditTextSinceAsync(fx, x.Org, seq), StringComparison.OrdinalIgnoreCase);
    }
}
