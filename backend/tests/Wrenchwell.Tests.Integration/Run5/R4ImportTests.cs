using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R4, imports through the existing framework (INV-33-AC1-AC6, AC9, AC11; r4_design.md K233): templates parts and stock_levels
/// (Inventory) and vendors (Purchasing). Dry run stores nothing; stock_levels posts an opening when the part has no ledger row, a delta adjust
/// (reason "Import") when it has, nothing when unchanged; a storeroom outside the caller's import sites is the row error storeroom_not_found,
/// worded exactly like an unknown storeroom; max rows from rule inventory.import max_rows; formula cells stored as text and neutralised on
/// export; undo while nothing later depends on the batch. Columns come from GET /imports/templates (Q27). Red until R4 exists.
/// </summary>
public sealed class R4ImportTests(TestDatabase fx)
{
    private Task<Ctx> XAsync() => CtxAsync(fx, "r4-import");

    private static string Pn(string prefix = "IMP") => Unique(prefix);

    private Task<string> RoomCodeAsync(Guid org, Guid room) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT code FROM app.stock_location WHERE id = @r", ("r", room)));

    private Task<long> PartsByNumberAsync(Guid org, string number) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.part WHERE lower(btrim(part_number)) = lower(btrim(@n))", ("n", number));

    private Task<Guid> PartIdAsync(Guid org, string number) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.part WHERE part_number = @n", ("n", number)));

    private Task<string[]> LedgerAsync(Guid org, Guid part) =>
        fx.AsAppAsync(org, async c => (await Sql.RowsAsync(c, "SELECT kind || '|' || quantity_base::text FROM app.stock_transaction WHERE part_id = @p ORDER BY recorded_at", ("p", part))).ToArray());

    private static Dictionary<string, string?> PartRow(string number, string unitCode, string description = "Hex bolt M10 x 40 (synthetic)") =>
        Cells(("part_number", number), ("description", description), ("base_unit_code", unitCode), ("hazardous", "no"));

    private static Dictionary<string, string?> StockRow(string number, string storeroomCode, string quantity) =>
        Cells(("part_number", number), ("storeroom_code", storeroomCode), ("quantity", quantity), ("reason", "Opening count (QA)"));

    [Fact] // INV-33-AC1 / AC2: a parts dry run with 2 good rows and one unknown unit stores nothing and lists the bad row; the clean file commits 2 parts and one inventory.import.committed; a row differing only by case and spaces from an existing part creates no second part
    public async Task INV33_AC1_GivenPartsFile_WhenDryRunThenCommitted_ThenNothingThenParts()
    {
        var x = await XAsync();
        var each = await UnitCodeAsync(x.Admin, x.Each);
        string a = Pn(), b = Pn();
        var withBad = await TemplateCsvAsync(x.Admin, "parts", PartRow(a, each), PartRow(b, each), PartRow(Pn(), "NOSUCHUNIT"));

        var batch = R5Imports.Id(await R5Imports.StageAsync(x.Admin, "parts", withBad, "parts.csv"));
        await R5Imports.DryRunAsync(x.Admin, batch);
        Assert.Equal(0L, await PartsByNumberAsync(x.Org, a));
        Assert.Single(await R5Imports.RowsAsync(x.Admin, batch, "error"));

        var seq = await MaxSeqAsync(fx, x.Org);
        await ImportOkAsync(x.Admin, "parts", await TemplateCsvAsync(x.Admin, "parts", PartRow(a, each), PartRow(b, each)));
        Assert.Equal(1L, await PartsByNumberAsync(x.Org, a));
        Assert.Equal(1L, await PartsByNumberAsync(x.Org, b));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, ImportCommittedInv, seq));

        var twin = await TemplateCsvAsync(x.Admin, "parts", PartRow("  " + a.ToLowerInvariant() + " ", each));
        var again = R5Imports.Id(await R5Imports.StageAsync(x.Admin, "parts", twin, "parts-twin.csv"));
        await R5Imports.DryRunAsync(x.Admin, again);
        Assert.Equal(1L, await PartsByNumberAsync(x.Org, a));
    }

    [Fact] // INV-33-AC6: an imported description starting with = is stored as text (unchanged) and the parts export prefixes it so a spreadsheet does not evaluate it; the export is UTF-8 with BOM
    public async Task INV33_AC6_GivenFormulaCell_WhenImportedAndExported_ThenTextAndNeutralised()
    {
        var x = await XAsync();
        var each = await UnitCodeAsync(x.Admin, x.Each);
        var number = Pn("FRM");
        await ImportOkAsync(x.Admin, "parts", await TemplateCsvAsync(x.Admin, "parts", PartRow(number, each, "=HYPERLINK(1) seal kit")));

        Assert.Equal("=HYPERLINK(1) seal kit", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT description FROM app.part WHERE part_number = @n", ("n", number))));
        var csv = await CsvAsync(x.Admin, $"{Inv.Api}/inventory/parts/export.csv");
        Assert.Equal(HttpStatusCode.OK, csv.Status);
        Assert.True(HasBom(csv.Bytes), "the export starts with a UTF-8 BOM");
        Assert.Contains("'=HYPERLINK(1) seal kit", csv.Text, StringComparison.Ordinal);
    }

    [Fact] // INV-33-AC3 / AC4 / K233: stock_levels 12.5 for a part with no ledger row posts ONE opening of 12.5 (stock.opened); the same file again posts nothing (unchanged); 15 posts one adjust of +2.5; never 25
    public async Task INV33_AC3_GivenStockLevels_WhenImportedThreeTimes_ThenOpeningUnchangedDelta()
    {
        var x = await XAsync();
        var part = await PartAsync(x);
        var number = S(await GetPartAsync(x.Admin, part), "partNumber")!;
        var (room, main) = await StoreroomAsync(fx, x, x.SiteA);
        var code = await RoomCodeAsync(x.Org, room);
        var seq = await MaxSeqAsync(fx, x.Org);
        var file = await TemplateCsvAsync(x.Admin, "stock_levels", StockRow(number, code, "12")); // Developer (K245): the test part's unit takes 0 decimals

        var (first, _) = await ImportOkAsync(x.Admin, "stock_levels", file);
        var firstRows = await ImportRowsAsync(x.Admin, first); // Developer: name the row outcome when the ledger is empty
        Assert.True(firstRows.All(r => S(r, "outcome") is "created" or "updated"), string.Join("; ", firstRows.Select(r => S(r, "outcome") + ": " + MessagesOf(r))));
        Assert.Equal(["opening|12.0000"], await LedgerAsync(x.Org, part));
        Assert.Equal(12m, await OnHandAsync(fx, x.Org, part, main));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, StockOpenedEv, seq));

        var (same, _) = await ImportOkAsync(x.Admin, "stock_levels", file);
        Assert.All(await ImportRowsAsync(x.Admin, same), r => Assert.Equal("unchanged", S(r, "outcome")));
        Assert.Single(await LedgerAsync(x.Org, part));

        await ImportOkAsync(x.Admin, "stock_levels", await TemplateCsvAsync(x.Admin, "stock_levels", StockRow(number, code, "15")));
        Assert.Equal(["opening|12.0000", "adjust|3.0000"], await LedgerAsync(x.Org, part));
        Assert.Equal(15m, await OnHandAsync(fx, x.Org, part, main));
    }

    [Fact] // INV-33-AC9 / CO-2-AC3 / K233: an importer limited to Site A: a Site B storeroom row is an error worded exactly like an unknown storeroom (storeroom_not_found, not revealed); nothing is posted
    public async Task INV33_AC9_GivenSiteAImporter_WhenSiteBStoreroomRow_ThenSameErrorAsUnknown()
    {
        var x = await XAsync();
        var part = await PartAsync(x);
        var number = S(await GetPartAsync(x.Admin, part), "partNumber")!;
        var (roomB, _) = await StoreroomAsync(fx, x, x.SiteB);
        var codeB = await RoomCodeAsync(x.Org, roomB);
        const string Ghost = "NOSUCHROOM";
        var importer = await SiteRoleUserAsync(fx, x, "r4impA", [x.SiteA], "imports.view", "imports.create", "inventory.view", "inventory.import", "inventory.export");

        var batch = R5Imports.Id(await R5Imports.StageAsync(importer.Client, "stock_levels",
            await TemplateCsvAsync(x.Admin, "stock_levels", StockRow(number, codeB, "3"), StockRow(number, Ghost, "3")), "levels.csv"));
        await R5Imports.DryRunAsync(importer.Client, batch);

        var rows = await ImportRowsAsync(importer.Client, batch);
        Assert.All(rows, r => Assert.Equal("error", S(r, "outcome")));
        var b = MessagesOf(rows.Single(r => r["rawValues"]?["storeroom_code"]?.ToString() == codeB)).Replace(codeB, "X", StringComparison.Ordinal);
        var g = MessagesOf(rows.Single(r => r["rawValues"]?["storeroom_code"]?.ToString() == Ghost)).Replace(Ghost, "X", StringComparison.Ordinal);
        Assert.Equal(g, b);
        Assert.Contains("storeroom", b, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, part));
    }

    [Fact] // K233: with rule inventory.import max_rows 2 a three-row file is refused (at upload or run) and nothing is posted
    public async Task INV33_K233_GivenMaxRowsTwo_WhenThreeRowsImported_ThenRefused()
    {
        var x = await CtxAsync(fx, "r4-import-max");
        await OrgRulesAsync(fx, x, "inventory.import", ("max_rows", 2));
        var each = await UnitCodeAsync(x.Admin, x.Each);
        string[] numbers = [Pn(), Pn(), Pn()];
        var csv = await TemplateCsvAsync(x.Admin, "parts", [.. numbers.Select(n => PartRow(n, each))]);

        var staged = await R5Imports.UploadAsync(x.Admin, "parts", csv, "three.csv");
        if (staged.IsSuccessStatusCode)
        {
            var batch = R5Imports.Id((await R2.OkJsonAsync(staged)));
            var run = await R5Imports.RunAsync(x.Admin, batch, "commit");
            Assert.False(run.IsSuccessStatusCode && await PartsByNumberAsync(x.Org, numbers[0]) > 0, $"three rows over max_rows 2 must not commit: {(int)run.StatusCode}");
        }
        else
        {
            Assert.Equal(422, (int)staged.StatusCode);
        }

        Assert.Equal(0L, await PartsByNumberAsync(x.Org, numbers[0]));
    }

    [Fact] // INV-33 undo rules: an opening batch with no later transaction undoes (on hand back to 0, the opening reversed); after a later receipt the undo is refused
    public async Task INV33_Undo_GivenOpeningBatch_WhenUndoneBeforeAndAfterLaterTransaction_ThenAllowedThenRefused()
    {
        var x = await XAsync();
        var p1 = await PartAsync(x);
        var p2 = await PartAsync(x);
        var (room, main) = await StoreroomAsync(fx, x, x.SiteA);
        var code = await RoomCodeAsync(x.Org, room);
        var (free, _) = await ImportOkAsync(x.Admin, "stock_levels", await TemplateCsvAsync(x.Admin, "stock_levels", StockRow(S(await GetPartAsync(x.Admin, p1), "partNumber")!, code, "4")));
        var (used, _) = await ImportOkAsync(x.Admin, "stock_levels", await TemplateCsvAsync(x.Admin, "stock_levels", StockRow(S(await GetPartAsync(x.Admin, p2), "partNumber")!, code, "4")));
        await ReceiveOkAsync(x.Admin, p2, main, 1m, x.Each, 2m);

        await OkAsync(await UndoImportAsync(x.Admin, free), "undo the unused batch");
        Assert.Equal(0m, await OnHandAsync(fx, x.Org, p1, main));
        var refused = await UndoImportAsync(x.Admin, used);
        Assert.False(refused.IsSuccessStatusCode, $"undo after a later transaction is refused: {(int)refused.StatusCode}");
        Assert.Equal(5m, await OnHandAsync(fx, x.Org, p2, main));
    }

    [Fact] // INV-33-AC2 / K233: a vendors file creates the vendor (contact, tax id write-only) with purchasing.import.committed; a status other than active is a row error; undo is blocked once the vendor has a requisition
    public async Task INV33_AC2_GivenVendorsFile_WhenCommitted_ThenVendorAndUndoBlockedByRequisition()
    {
        var x = await XAsync();
        var name = VendorName("Imported Fasteners");
        var seq = await MaxSeqAsync(fx, x.Org);
        var csv = await TemplateCsvAsync(x.Admin, "vendors",
            Cells(("vendor_name", name), ("status", "active"), ("payment_terms", "Net 45"), ("tax_id", "11-2223334"), ("contact_name", "Kim Orders (synthetic)"),
                ("contact_email", "kim.orders@vendor-qa.test")),
            Cells(("vendor_name", VendorName("Closed Supplies")), ("status", "inactive")));

        var batch = R5Imports.Id(await R5Imports.StageAsync(x.Admin, "vendors", csv, "vendors.csv"));
        await R5Imports.DryRunAsync(x.Admin, batch);
        Assert.Single(await R5Imports.RowsAsync(x.Admin, batch, "error"));
        await R5Imports.CommitAsync(x.Admin, batch, skip: true);

        var vendor = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.vendor WHERE name = @n", ("n", name)));
        Assert.NotEqual(Guid.Empty, vendor);
        Assert.Equal("11-2223334", S(await RowAsync(fx, x.Org, "vendor", vendor), "tax_id"));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, ImportCommittedPur, seq));
        Assert.DoesNotContain("11-2223334", await AuditTextSinceAsync(fx, x.Org, ImportCommittedPur, seq), StringComparison.Ordinal);

        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        await ReqAsync(x.Admin, ReqBody(x.SiteA, vendor, ReqLine(await PartAsync(x), 1m, 2m, room)));
        Assert.False((await UndoImportAsync(x.Admin, batch)).IsSuccessStatusCode, "undo is blocked once the vendor has a requisition");
        Assert.Equal("active", S(await RowAsync(fx, x.Org, "vendor", vendor), "status"));
    }

    [Fact] // INV-33-AC10: a user with inventory.view only (no import verb) cannot stage a parts file (403); another organization reads A's batch as 404
    public async Task INV33_AC10_GivenViewOnlyAndOtherOrg_WhenImporting_Then403And404()
    {
        var x = await XAsync();
        var other = await CtxAsync(fx, "r4-import-b");
        var viewer = await x.RoleUserAsync(fx, "r4impview", "inventory.view", "imports.view");
        var csv = await TemplateCsvAsync(x.Admin, "parts", PartRow(Pn(), await UnitCodeAsync(x.Admin, x.Each)));
        var (batch, _) = await ImportOkAsync(x.Admin, "parts", csv);

        var res = await R5Imports.UploadAsync(viewer.Client, "parts", csv, "parts.csv");
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Admin.GetAsync($"{Inv.Api}/imports/{batch}")).StatusCode);
    }
}
