using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run16.R16R2;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R2 isolation (spec 8; INV-25-AC3, INV-25a-AC2, INV-25b-AC3, INV-25c-AC3; QA, red first until M289 and M290 exist): app.vendor_invoice and
/// app.vendor_invoice_line are tenant tables under FORCE RLS: Bravo's application role reads none of Alpha's rows (NC1_ control: Alpha reads its
/// own), a copy of Alpha's row inserted under Bravo's context is refused 42501 (policy WITH CHECK; the BEFORE INSERT trigger refusing first with
/// WW001 is also a refusal), a row of Bravo's organization pointing at Alpha's purchase order or invoice is refused (23503, or WW001 from the
/// vendor / order-line trigger that cannot see Alpha's parent), and Alpha's own valid copy passes the policy (NC2_ control). Route level: Bravo's
/// administrator gets the missing-record 404 on record, read, list, attach, download and void of Alpha's order and invoice, writes nothing in
/// either organization, and the cross-order list shows Bravo nothing of Alpha. Rows are produced through the product routes, never by the harness.
/// </summary>
public sealed class Run16InvoiceIsolationTests(TestDatabase fx)
{
    private const string Invoice = "vendor_invoice";
    private const string InvoiceLine = "vendor_invoice_line";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static (Ctx A, Chain Chain, Guid Inv)? alpha;

    /// <summary>Alpha with one received PO and one invoice (goods + tax lines, a document attached); built once per run.</summary>
    private async Task<(Ctx A, Chain Chain, Guid Inv)> AlphaAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (alpha is { } hit) return hit;
            var a = await CtxAsync(fx, "r16-r2-iso-a");
            var chain = await ReceivedPoAsync(fx, a, 4m, 10.00m, 4m);
            var inv = Id(await RecordOkAsync(a.Admin, chain.Po, AmountBody(Number("ISO"), 40.00m, 3.20m)));
            await OkAsync(await AttachAsync(a.Admin, chain.Po, inv), "attach");
            alpha = (a, chain, inv);
            return alpha.Value;
        }
        finally
        {
            Gate.Release();
        }
    }

    private Task<Ctx> BravoAsync() => CtxAsync(fx, "r16-r2-iso-b");

    public static TheoryData<string> Tables() => new() { Invoice, InvoiceLine };

    private static Action<JsonObject> OwnValid(string table) => table switch
    {
        // a copy must not repeat the number (recorded numbers are unique per vendor) or the replay key; it carries no document
        Invoice => o =>
        {
            o["invoice_number"] = Number("ISO-COPY");
            o["idempotency_key"] = Guid.NewGuid().ToString();
            o["file_object_id"] = null;
        },
        // a line copy takes a free line number of the same invoice
        _ => o => o["line_no"] = 900 + Random.Shared.Next(1, 99),
    };

    // ------------------------------------------------------------------------------------------- read

    [Theory] // spec 8: Bravo's application role sees none of Alpha's rows of each new table; each table forces row-level security
    [MemberData(nameof(Tables))]
    public async Task ISO_GivenAlphaRows_WhenReadUnderBravo_ThenHidden(string table)
    {
        var (a, _, _) = await AlphaAsync();
        var b = await BravoAsync();
        Assert.Equal(0L, await fx.CountAsync(b.Org, $"SELECT count(*) FROM app.{table} WHERE org_id = @o", ("o", a.Org)));
        Assert.Equal(0L, await fx.AsAppAsync(null, c => Sql.ScalarAsync<long>(c, $"SELECT count(*) FROM app.{table}"))); // no organization in scope: nothing
        Assert.Equal("true", await fx.AsAppAsync(a.Org, c => Sql.ScalarAsync<string>(c, $"SELECT relforcerowsecurity::text FROM pg_class WHERE oid = 'app.{table}'::regclass")));
    }

    [Fact] // NC1_ (control): Alpha's own context reads its invoice
    public async Task NC1_GivenAlphaInvoice_WhenReadUnderAlpha_ThenVisible()
    {
        Assert.Equal("vendor_invoice", Invoice); // names the table for the Run 6 D22 isolation-coverage scan (NC1_ and NC2_ both)
        var (a, _, inv) = await AlphaAsync();
        Assert.Equal(1L, await fx.CountAsync(a.Org, "SELECT count(*) FROM app.vendor_invoice WHERE id = @i", ("i", inv)));
    }

    [Fact] // NC1_ (control): Alpha's own context reads its invoice lines (goods and tax)
    public async Task NC1_GivenAlphaInvoiceLines_WhenReadUnderAlpha_ThenVisible()
    {
        Assert.Equal("vendor_invoice_line", InvoiceLine);
        var (a, _, inv) = await AlphaAsync();
        Assert.True(await fx.CountAsync(a.Org, "SELECT count(*) FROM app.vendor_invoice_line WHERE vendor_invoice_id = @i", ("i", inv)) >= 2);
    }

    // ------------------------------------------------------------------------------------------- write

    [Theory] // spec 8: a copy of Alpha's row inserted under Bravo's context is refused (42501 policy WITH CHECK, or WW001 from the BEFORE INSERT trigger first)
    [MemberData(nameof(Tables))]
    public async Task ISO_GivenBravoContext_WhenInsertingAlphaRow_ThenRefused42501(string table)
    {
        var (a, _, _) = await AlphaAsync();
        var b = await BravoAsync();
        var json = await R9Calc.RowCopyAsync(fx, a.Org, table, OwnValid(table));
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(b.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: false));
        Assert.True(ex is PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege or "WW001" }, $"{table}: expected 42501 (or WW001), got {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    [Theory] // spec 8: a row of Bravo's organization that points at Alpha's purchase order / invoice (wrong-org parent) is refused (23503, or WW001 from the parent check trigger)
    [MemberData(nameof(Tables))]
    public async Task ISO_GivenBravoRow_WhenPointingAtAlphaParent_ThenRefused23503(string table)
    {
        var (a, _, _) = await AlphaAsync();
        var b = await BravoAsync();
        var json = await R9Calc.RowCopyAsync(fx, a.Org, table, o =>
        {
            OwnValid(table)(o);
            o["org_id"] = b.Org.ToString();
            foreach (var actor in new[] { "created_by", "updated_by" })
                if (o.ContainsKey(actor)) o[actor] = b.O.Org.AdminId.ToString();
        });
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(b.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: false));
        Assert.True(ex is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation or "WW001" },
            $"{table}: a Bravo row pointing at Alpha's parent is refused (23503 or WW001), got {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    [Fact] // NC2_ (control): Alpha's own valid copy of its invoice (another number and key) inserted under Alpha's context is not refused by the policy (rolled back)
    public async Task NC2_GivenAlphaContext_WhenInsertingOwnInvoice_ThenNotRefused()
    {
        Assert.Equal("vendor_invoice", Invoice);
        await OwnInsertPassesAsync(Invoice);
    }

    [Fact] // NC2_ (control): Alpha's own copy of an invoice line (another line number) inserted under Alpha's context is not refused (rolled back)
    public async Task NC2_GivenAlphaContext_WhenInsertingOwnInvoiceLine_ThenNotRefused()
    {
        Assert.Equal("vendor_invoice_line", InvoiceLine);
        await OwnInsertPassesAsync(InvoiceLine);
    }

    private async Task OwnInsertPassesAsync(string table)
    {
        var (a, _, _) = await AlphaAsync();
        var json = await R9Calc.RowCopyAsync(fx, a.Org, table, OwnValid(table));
        var sql = await R9Calc.InsertCopySqlAsync(fx, table);
        var ex = await Record.ExceptionAsync(() => fx.AsAppAsync(a.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: false)); // rolled back
        Assert.True(ex is null, $"{table}: own insert passes the policy: {(ex as PostgresException)?.SqlState} {ex?.Message}");
    }

    [Theory] // spec 8: Bravo's application role cannot update Alpha's rows (0 rows touched; Alpha's row unchanged)
    [MemberData(nameof(Tables))]
    public async Task ISO_GivenBravoContext_WhenUpdatingAlphaRow_ThenNothingTouched(string table)
    {
        var (a, _, inv) = await AlphaAsync();
        var b = await BravoAsync();
        var before = await InvoiceRowAsync(fx, a.Org, inv);
        var touched = await fx.AsAppAsync(b.Org, async c =>
        {
            try
            {
                return (await Sql.ExecAsync(c, table == Invoice
                    ? "UPDATE app.vendor_invoice SET state = 'voided', voided_at = now(), voided_by = created_by, void_reason = 'Bravo (QA)', row_version = row_version + 1 WHERE org_id = @o"
                    : "UPDATE app.vendor_invoice_line SET amount_usd = 0 WHERE org_id = @o", ("o", a.Org))).ToString(System.Globalization.CultureInfo.InvariantCulture) + " rows";
            }
            catch (PostgresException e)
            {
                return e.SqlState;
            }
        });
        Assert.True(touched is "0 rows" or PostgresErrorCodes.InsufficientPrivilege, $"{table}: {touched}");
        Assert.Equal(before, await InvoiceRowAsync(fx, a.Org, inv));
    }

    // ------------------------------------------------------------------------------------------- routes (cross-org write and read paths)

    [Fact] // INV-25-AC3 / INV-25c-AC3 / spec 8: Bravo's administrator gets the missing-record 404 on record, list, read, attach, download and void of Alpha's order and invoice; nothing is written in either organization; Bravo's cross-order list shows none of Alpha's invoices
    public async Task ISO_GivenAlphaOrder_WhenBravoUsesEveryRoute_Then404AndNothingWritten()
    {
        var (a, chain, inv) = await AlphaAsync();
        var b = await BravoAsync();
        var rowBefore = await InvoiceRowAsync(fx, a.Org, inv);
        var countBefore = await InvoiceCountAsync(fx, a.Org, chain.Po);
        var missing = await NotFoundBodyAsync(await RecordAsync(b.Admin, Guid.CreateVersion7(), GoodsBody(Number(), 5.00m)), "missing order");

        Assert.Equal(missing, await NotFoundBodyAsync(await RecordAsync(b.Admin, chain.Po, GoodsBody(Number(), 5.00m)), "record on Alpha's order"));
        Assert.Equal(missing, await NotFoundBodyAsync(await b.Admin.GetAsync(Invoices(chain.Po)), "list Alpha's invoices"));
        Assert.Equal(missing, await NotFoundBodyAsync(await GetInvoiceAsync(b.Admin, chain.Po, inv), "read Alpha's invoice"));
        Assert.Equal(missing, await NotFoundBodyAsync(await AttachAsync(b.Admin, chain.Po, inv), "attach to Alpha's invoice"));
        Assert.Equal(missing, await NotFoundBodyAsync(await b.Admin.GetAsync(Content(chain.Po, inv)), "download Alpha's document"));
        Assert.Equal(missing, await NotFoundBodyAsync(await VoidAsync(b.Admin, chain.Po, inv), "void Alpha's invoice"));

        Assert.Equal(rowBefore, await InvoiceRowAsync(fx, a.Org, inv));
        Assert.Equal(countBefore, await InvoiceCountAsync(fx, a.Org, chain.Po));
        Assert.Equal(0L, await fx.CountAsync(b.Org, "SELECT count(*) FROM app.vendor_invoice WHERE purchase_order_id = @p", ("p", chain.Po)));
        Assert.DoesNotContain(await ListAsync(b.Admin, AllInvoices), r => Id(r) == inv);
        Assert.DoesNotContain(await ListAsync(b.Admin, $"{AllInvoices}?vendorId={chain.Vendor}"), r => Id(r) == inv);
    }

    [Fact] // NC1_ (route control): Alpha's administrator reads the same invoice and document Bravo cannot
    public async Task NC1_GivenAlphaInvoice_WhenAlphaUsesRoutes_ThenServed()
    {
        var (a, chain, inv) = await AlphaAsync();
        await InvoiceViewAsync(a.Admin, chain.Po, inv);
        Assert.Equal(HttpStatusCode.OK, (await a.Admin.GetAsync(Content(chain.Po, inv))).StatusCode);
        Assert.Contains(await ListAsync(a.Admin, $"{AllInvoices}?vendorId={chain.Vendor}"), r => Id(r) == inv);
    }
}
