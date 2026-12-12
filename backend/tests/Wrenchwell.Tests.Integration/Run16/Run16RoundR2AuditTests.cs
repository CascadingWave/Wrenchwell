using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run16.R16R2;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R2 audit (spec 6; P6; Q5): purchasing.invoice.recorded, purchasing.invoice.document_attached and purchasing.invoice.voided are written
/// through IAuditWriter with entity type vendor_invoice, the invoice id, and the PO's site id; payloads carry the number, the order number and
/// the totals (recorded), the file id, name, type and size (document_attached), and the void reason in the reason column (voided). Each is
/// written in the SAME transaction as its change: with the audit row refused (R9Calc.WithAuditRefusedAsync, a temporary CHECK) the change
/// rolls back (no invoice; no document link; still recorded). The PO's own events are not written. Red until the round exists.
/// </summary>
public sealed class Run16RoundR2AuditTests(TestDatabase fx)
{
    private Task<Ctx> XAsync() => CtxAsync(fx, "r16-r2-audit");

    [Fact] // spec 6: the three events, three segments each, entity vendor_invoice, entity id = invoice id, site id = the PO's site; payload values; the void reason in the reason column; no purchasing.order.* event from the invoice actions
    public async Task INV25_GivenRecordAttachVoid_WhenAudited_ThenThreeEventsWithSiteAndPayload()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        var site = await PoSiteAsync(fx, x.Org, chain.Po);
        var poNumber = await PoNumberAsync(fx, x.Org, chain.Po);
        var number = Number("AUD");
        var seq = await MaxSeqAsync(fx, x.Org);

        var inv = Id(await RecordOkAsync(x.Admin, chain.Po, AmountBody(number, 120.00m, 9.60m)));
        await OkAsync(await AttachAsync(x.Admin, chain.Po, inv, Pdf("audit check (synthetic)"), "aud.pdf"), "attach");
        await VoidOkAsync(x.Admin, chain.Po, inv, "Recorded on the wrong order (QA)");

        foreach (var name in new[] { Recorded, DocumentAttached, Voided }) Assert.Equal(3, name.Split('.').Length);

        var recorded = Assert.Single(await AuditRowsAsync(fx, x.Org, Recorded, inv));
        Assert.StartsWith($"{EntityType}|{site}|", recorded);
        Assert.Contains(number, recorded, StringComparison.Ordinal);
        Assert.Contains(poNumber, recorded, StringComparison.Ordinal);
        Assert.Contains("129.6", recorded, StringComparison.Ordinal);

        var attached = Assert.Single(await AuditRowsAsync(fx, x.Org, DocumentAttached, inv));
        Assert.StartsWith($"{EntityType}|{site}|", attached);
        Assert.Contains((await FileIdAsync(fx, x.Org, inv))!.Value.ToString(), attached, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("aud.pdf", attached, StringComparison.Ordinal);

        var voided = Assert.Single(await AuditRowsAsync(fx, x.Org, Voided, inv));
        Assert.StartsWith($"{EntityType}|{site}|", voided);
        Assert.EndsWith("|Recorded on the wrong order (QA)", voided);

        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE seq > @s AND action LIKE 'purchasing.order.%'", ("s", seq)));
    }

    [Fact] // spec 6 / P6: with the recorded audit row refused the record fails (non-2xx) and NO invoice or line exists afterwards; the control without the refusal succeeds
    public async Task INV25_GivenAuditRefused_WhenRecorded_ThenRolledBack()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, Recorded, () => RecordAsync(x.Admin, chain.Po, GoodsBody(Number(), 120.00m)));
        Assert.False(res.IsSuccessStatusCode, $"the record fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(0L, await InvoiceCountAsync(fx, x.Org, chain.Po));
        Assert.Equal(0L, await LineCountAsync(fx, x.Org, chain.Po));
        await RecordOkAsync(x.Admin, chain.Po, GoodsBody(Number(), 120.00m)); // control
    }

    [Fact] // spec 6 / P6: with the document_attached audit row refused the attach fails and the invoice keeps no document
    public async Task INV25a_GivenAuditRefused_WhenAttached_ThenRolledBack()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var inv = await RecordIdAsync(x.Admin, chain.Po, Number(), 40.00m);
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, DocumentAttached, () => AttachAsync(x.Admin, chain.Po, inv));
        Assert.False(res.IsSuccessStatusCode, $"the attach fails with its audit row: {(int)res.StatusCode}");
        Assert.Null(await FileIdAsync(fx, x.Org, inv));
    }

    [Fact] // spec 6 / P6: with the voided audit row refused the void fails and the invoice is still recorded (row version unchanged)
    public async Task INV25c_GivenAuditRefused_WhenVoided_ThenRolledBack()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var inv = await RecordIdAsync(x.Admin, chain.Po, Number(), 40.00m);
        var before = await InvoiceRowAsync(fx, x.Org, inv);
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, Voided, () => VoidAsync(x.Admin, chain.Po, inv));
        Assert.False(res.IsSuccessStatusCode, $"the void fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(before, await InvoiceRowAsync(fx, x.Org, inv));
        Assert.Equal(HttpStatusCode.OK, (await VoidAsync(x.Admin, chain.Po, inv)).StatusCode); // control
    }
}
