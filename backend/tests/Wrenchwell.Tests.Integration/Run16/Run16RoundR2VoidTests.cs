using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16R2;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R2, INV-25c (spec 4.4, 9.3; RC3; RS1; SA-R16-10): void with a reason of 3 to 300 characters (PurchasingText.Reason: 422
/// reason_required); recorded -> voided with voided_at (DB clock), voided_by and void_reason; a second void is 409 invoice_already_voided; the
/// row, its lines and its document are kept; there is no delete route and the application role cannot delete or un-void (WW001 final); the
/// number is freed (also in Run16RoundR2NumberUniquenessTests); two clerks voiding at once give one 200 and one 409; the recorder may void
/// their own invoice (RS1 lean). Red until the round exists.
/// </summary>
public sealed class Run16RoundR2VoidTests(TestDatabase fx)
{
    private Task<Ctx> XAsync() => CtxAsync(fx, "r16-r2-void");

    private async Task<(Ctx X, Chain Chain, Guid Inv)> InvoiceWithDocumentAsync()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var inv = Id(await RecordOkAsync(x.Admin, chain.Po, AmountBody(Number(), 40.00m, 3.20m)));
        await OkAsync(await AttachAsync(x.Admin, chain.Po, inv), "attach");
        return (x, chain, inv);
    }

    [Fact] // INV-25c-AC1 / RS1: the recorder voids their own invoice with a reason: 200 voided view (voidedBy, voidReason, voidedAt); the row, both lines and the document are kept and still served; the PO state is unchanged
    public async Task INV25c_AC1_GivenRecordedInvoice_WhenVoidedWithReason_ThenVoidedAndKept()
    {
        var (x, chain, inv) = await InvoiceWithDocumentAsync();
        var lines = await LinesAsync(fx, x.Org, inv);
        var file = await FileIdAsync(fx, x.Org, inv);
        var state = await PoStateAsync(fx, x.Org, chain.Po);

        var v = await VoidOkAsync(x.Admin, chain.Po, inv, "  Vendor billed the wrong PO (QA)  ");

        Assert.Equal("voided", (string?)v["state"]);
        Assert.Equal("Vendor billed the wrong PO (QA)", (string?)v["voidReason"]);
        Assert.Equal(x.O.Org.AdminId.ToString(), (string?)v["voidedBy"]);
        Assert.NotNull((string?)v["voidedAt"]);
        Assert.Equal($"voided|40.00|0.00|3.20|43.20|true|{x.O.Org.AdminId}|Vendor billed the wrong PO (QA)|3", await InvoiceRowAsync(fx, x.Org, inv));
        Assert.Equal(lines, await LinesAsync(fx, x.Org, inv));
        Assert.Equal(file, await FileIdAsync(fx, x.Org, inv));
        Assert.Equal(HttpStatusCode.OK, (await x.Admin.GetAsync(Content(chain.Po, inv))).StatusCode);
        Assert.Equal("voided", (string?)(await InvoiceViewAsync(x.Admin, chain.Po, inv))["state"]);
        Assert.Equal(state, await PoStateAsync(fx, x.Org, chain.Po));
        // voided_at is the database clock (within a minute of the database's now)
        Assert.True(await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<bool>(c, "SELECT abs(extract(epoch FROM now() - voided_at)) < 60 FROM app.vendor_invoice WHERE id = @i", ("i", inv))));
    }

    public static TheoryData<string?> BadReasons() => new() { (string?)null, "", "  ", "ab", " ab ", new string('r', 301) };

    [Theory] // INV-25c-AC2 / SA-R16-10: a reason of fewer than 3 (after trim) or more than 300 characters is 422 reason_required; the invoice stays recorded
    [MemberData(nameof(BadReasons))]
    public async Task INV25c_AC2_GivenBadReason_WhenVoided_Then422ReasonRequired(string? reason)
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var inv = await RecordIdAsync(x.Admin, chain.Po, Number(), 40.00m);
        await RefusedAsync(await VoidAsync(x.Admin, chain.Po, inv, reason), 422, "reason_required", $"reason '{reason}'");
        Assert.StartsWith("recorded|", await InvoiceRowAsync(fx, x.Org, inv));
    }

    [Fact] // INV-25c-AC2 boundaries: a reason of exactly 3 characters is accepted; one of exactly 300 is accepted on another invoice
    public async Task INV25c_GivenBoundaryReasons_WhenVoided_ThenAccepted()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        await VoidOkAsync(x.Admin, chain.Po, await RecordIdAsync(x.Admin, chain.Po, Number(), 40.00m), "Dup");
        await VoidOkAsync(x.Admin, chain.Po, await RecordIdAsync(x.Admin, chain.Po, Number(), 40.00m), new string('r', 300));
    }

    [Fact] // INV-25c-AC2: voiding a voided invoice (a new operation id) is 409 invoice_already_voided; the first reason and voider stay
    public async Task INV25c_AC2_GivenVoidedInvoice_WhenVoidedAgain_Then409()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var inv = await RecordIdAsync(x.Admin, chain.Po, Number(), 40.00m);
        await VoidOkAsync(x.Admin, chain.Po, inv, "First reason (QA)");
        await RefusedAsync(await VoidAsync(x.Admin2, chain.Po, inv, "Second reason (QA)"), 409, "invoice_already_voided", "second void");
        Assert.Contains("|First reason (QA)|", await InvoiceRowAsync(fx, x.Org, inv));
    }

    [Fact] // INV-25c-AC2 / spec 9.3: two clerks void the same invoice at once: one 200 and one 409 invoice_already_voided; one voided audit row; the row changed once
    public async Task INV25c_AC2_GivenTwoClerks_WhenVoidAtOnce_ThenOneVoid()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var inv = await RecordIdAsync(x.Admin, chain.Po, Number(), 40.00m);
        var seq = await MaxSeqAsync(fx, x.Org);

        var results = await Task.WhenAll(VoidAsync(x.Admin, chain.Po, inv, "Clerk one (QA)"), VoidAsync(x.Admin2, chain.Po, inv, "Clerk two (QA)"));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], results.Select(r => r.StatusCode).OrderBy(s => (int)s).ToArray());
        await RefusedAsync(results.Single(r => r.StatusCode == HttpStatusCode.Conflict), 409, "invoice_already_voided", "the second clerk");
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, Voided, seq));
        Assert.EndsWith("|2", await InvoiceRowAsync(fx, x.Org, inv));
    }

    [Fact] // INV-25c-AC1 / spec 4.4: no delete route exists (DELETE on the invoice is 404 or 405 and the row stays); as ww_app a DELETE of an invoice or a line, an un-void and an edit of a voided invoice are refused
    public async Task INV25c_GivenVoidedInvoice_WhenDeletedOrRevived_ThenRefused()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var inv = await RecordIdAsync(x.Admin, chain.Po, Number(), 40.00m);
        var del = await x.Admin.DeleteAsync(Invoice(chain.Po, inv), ApiClient.Op(Guid.NewGuid().ToString()));
        Assert.True(del.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"no delete route: {(int)del.StatusCode}");
        await VoidOkAsync(x.Admin, chain.Po, inv);

        var delInv = await R16.TryAsAppAsync(fx, x.Org, "DELETE FROM app.vendor_invoice WHERE id = @i", ("i", inv));
        Assert.True(delInv?.SqlState is "WW002" or "WW001" or PostgresErrorCodes.InsufficientPrivilege, $"an invoice is never deleted: {delInv?.SqlState}");
        var delLine = await R16.TryAsAppAsync(fx, x.Org, "DELETE FROM app.vendor_invoice_line WHERE vendor_invoice_id = @i", ("i", inv));
        Assert.True(delLine?.SqlState is "WW002" or "WW001" or PostgresErrorCodes.InsufficientPrivilege, $"a line is never deleted: {delLine?.SqlState}");
        var revive = await R16.TryAsAppAsync(fx, x.Org,
            "UPDATE app.vendor_invoice SET state = 'recorded', voided_at = NULL, voided_by = NULL, void_reason = NULL, row_version = row_version + 1 WHERE id = @i", ("i", inv));
        Assert.True(revive?.SqlState == "WW001", $"a void is final (WW001): {revive?.SqlState} {revive?.MessageText}");
        var edit = await R16.TryAsAppAsync(fx, x.Org, "UPDATE app.vendor_invoice SET note = 'edited (QA)', row_version = row_version + 1 WHERE id = @i", ("i", inv));
        Assert.True(edit?.SqlState == "WW001", $"a voided invoice never changes (WW001): {edit?.SqlState}");
        Assert.Equal(1L, await InvoiceCountAsync(fx, x.Org, chain.Po));
    }

    [Fact] // RC3: a recorded invoice is never edited by the application role (number, amount or date: WW001); a line is never updated
    public async Task INV25c_RC3_GivenRecordedInvoice_WhenEditedAsApp_ThenRefused()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var inv = await RecordIdAsync(x.Admin, chain.Po, Number(), 40.00m);
        foreach (var set in new[] { "invoice_number = 'EDITED-1'", "goods_total_usd = 41.00, total_usd = 41.00", "invoice_date = DATE '2026-11-01'", "note = 'changed'" })
        {
            var e = await R16.TryAsAppAsync(fx, x.Org, $"UPDATE app.vendor_invoice SET {set}, row_version = row_version + 1 WHERE id = @i", ("i", inv));
            Assert.True(e?.SqlState is "WW001" or "WW003", $"{set}: refused (WW001): {e?.SqlState} {e?.MessageText}");
        }

        var line = await R16.TryAsAppAsync(fx, x.Org, "UPDATE app.vendor_invoice_line SET amount_usd = 1.00 WHERE vendor_invoice_id = @i", ("i", inv));
        Assert.True(line is not null, "an invoice line is never updated");
        Assert.StartsWith("recorded|40.00|", await InvoiceRowAsync(fx, x.Org, inv));
    }
}
