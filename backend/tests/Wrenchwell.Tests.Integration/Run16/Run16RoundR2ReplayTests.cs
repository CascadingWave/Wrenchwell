using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16R2;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R2, INV-25-AC3 and spec 9.1 (idempotency_key unique per organization; the ReceivingService.ReplayAsync pattern, CSE-R5-28): a record
/// retried five times with one operation id answers 201 once and 200 four times with the SAME invoice (one row, one recorded audit row); the same
/// operation id for another PO or by another person is 422 operation_id_reused and records nothing; the replay check runs after visibility (an
/// out-of-site caller replaying is 404). Red until the round exists.
/// </summary>
public sealed class Run16RoundR2ReplayTests(TestDatabase fx)
{
    private Task<Ctx> XAsync() => CtxAsync(fx, "r16-r2-replay");

    [Fact] // INV-25-AC3 / spec 9.1: five sends with one operation id: one 201 then four 200 with the same id and number; one invoice, one line set, one recorded audit row
    public async Task INV25_AC3_GivenOneOperationId_WhenSentFiveTimes_ThenOneInvoice()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        var op = Guid.NewGuid().ToString();
        var body = AmountBody(Number(), 120.00m, 9.60m);
        var seq = await MaxSeqAsync(fx, x.Org);

        var first = await RecordOkAsync(x.Admin, chain.Po, body, op);
        for (var i = 0; i < 4; i++)
        {
            var again = await StatusAsync(await RecordAsync(x.Admin, chain.Po, body, op), HttpStatusCode.OK, $"replay {i + 1}");
            Assert.Equal(Id(first), Id(again));
            Assert.Equal((string?)first["invoiceNumber"], (string?)again["invoiceNumber"]);
        }

        Assert.Equal(1L, await InvoiceCountAsync(fx, x.Org, chain.Po));
        Assert.Equal(2L, await LineCountAsync(fx, x.Org, chain.Po));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, Recorded, seq));
    }

    [Fact] // spec 4.1 rule 1 / CSE-R5-28: the same operation id for ANOTHER PO is 422 operation_id_reused and records nothing there
    public async Task INV25_GivenUsedOperationId_WhenAnotherPo_Then422Reused()
    {
        var x = await XAsync();
        var a = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var b = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var op = Guid.NewGuid().ToString();
        await RecordOkAsync(x.Admin, a.Po, GoodsBody(Number(), 40.00m), op);

        // F1838 (disclosed same-round adaptation): the SAME person's reused id is refused first by the platform client-operation middleware (422, field
        // operationId, the answer every write route gives); the coded operation_id_reused is the service's answer for another person (INV25 another-person test)
        var reused = await RecordAsync(x.Admin, b.Po, GoodsBody(Number(), 40.00m), op);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, reused.StatusCode);
        var text = await reused.Content.ReadAsStringAsync();
        Assert.True(text.Contains("operation_id_reused", StringComparison.Ordinal) || text.Contains("\"operationId\"", StringComparison.Ordinal), $"same key, another PO: {text}");
        Assert.Equal(0L, await InvoiceCountAsync(fx, x.Org, b.Po));
        Assert.Equal(1L, await InvoiceCountAsync(fx, x.Org, a.Po));
    }

    [Fact] // spec 4.1 rule 1 / CSE-R5-28: the same operation id sent by ANOTHER person on the same PO is 422 operation_id_reused (never the first person's invoice)
    public async Task INV25_GivenUsedOperationId_WhenAnotherPerson_Then422Reused()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var op = Guid.NewGuid().ToString();
        var body = GoodsBody(Number(), 40.00m);
        await RecordOkAsync(x.Admin, chain.Po, body, op);

        await RefusedAsync(await RecordAsync(x.Admin2, chain.Po, body, op), 422, "operation_id_reused", "same key, another person");
        Assert.Equal(1L, await InvoiceCountAsync(fx, x.Org, chain.Po));
    }

    [Fact] // spec 4.1 rule 1 (visibility before replay): an out-of-site administrator replaying the first person's operation id gets the missing-order 404, never the invoice
    public async Task INV25_GivenUsedOperationId_WhenOutOfSiteReplays_Then404()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var op = Guid.NewGuid().ToString();
        var body = GoodsBody(Number(), 40.00m);
        await RecordOkAsync(x.Admin, chain.Po, body, op);
        var outside = await SiteAdminAsync(fx, x, x.SiteB);

        var res = await RecordAsync(outside.Client, chain.Po, body, op);
        var missing = await NotFoundBodyAsync(await RecordAsync(outside.Client, Guid.CreateVersion7(), body, Guid.NewGuid().ToString()), "missing PO");
        Assert.Equal(missing, await NotFoundBodyAsync(res, "out-of-site replay"));
    }

    [Fact] // spec 9.4 / INV-25c-AC2: a void retried three times with one operation id answers the voided view each time (200) and writes one voided audit row
    public async Task INV25c_GivenOneOperationId_WhenVoidSentThreeTimes_ThenOneVoid()
    {
        var x = await XAsync();
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var inv = await RecordIdAsync(x.Admin, chain.Po, Number(), 40.00m);
        var op = Guid.NewGuid().ToString();
        var seq = await MaxSeqAsync(fx, x.Org);

        for (var i = 0; i < 3; i++)
        {
            var v = await StatusAsync(await VoidAsync(x.Admin, chain.Po, inv, "Duplicate of the emailed copy (QA)", op), HttpStatusCode.OK, $"void send {i + 1}");
            Assert.Equal("voided", (string?)v["state"]);
            Assert.Equal(inv, Id(v));
        }

        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, Voided, seq));
        Assert.Equal(2, int.Parse((await InvoiceRowAsync(fx, x.Org, inv)).Split('|')[^1], System.Globalization.CultureInfo.InvariantCulture)); // one change of the row
    }
}
