using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16R2;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 review fix round (orchestrator review R1 at 5ea3deeb: OR4), the invoice void replayed by its operation key. Red first against a8e11da8.
/// The platform client-operation middleware answers a retry while its app.idempotency_key row exists (Run16RoundR2ReplayTests pins that, green);
/// the gap is the SERVICE: VoidAsync calls RequireOperationKey and discards the key, so once the middleware row is gone (the 720 h retention sweep,
/// simulated by deleting the row as the Run 8 R1a/R2 tests do) the same operation is answered 409 invoice_already_voided. RecordAsync already
/// replays from vendor_invoice.idempotency_key; the void must replay the same way (review OR4: "same operation id returns the voided view 200").
/// CONTRACT (Developer): a void retried with the operation id of the void that voided the invoice, by the same person on the same order, answers
/// 200 with the voided view and writes nothing (no second purchasing.invoice.voided row, the row changed once). Where the void's key is stored
/// (a column, or the audit row's operation key) is the Developer's choice. A NEW operation id on a voided invoice stays 409 (R2 pin, unchanged).
/// </summary>
public sealed class Run16RoundFixORInvoiceTests(TestDatabase fx)
{
    // Expected red (a8e11da8): the retry after the middleware row is gone answers 409 invoice_already_voided (VoidAsync has no key replay).
    [Fact] // OR4: a void, its middleware key swept, the same operation id sent again: 200 with the voided view (same id, state voided, the first reason), one voided audit row, the row changed once
    public async Task OR4_GivenVoidedInvoice_WhenSameOperationRetriedAfterKeySweep_Then200VoidedViewAndNothingWritten()
    {
        var x = await CtxAsync(fx, "r16-or4-void");
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var inv = await RecordIdAsync(x.Admin, chain.Po, Number(), 40.00m);
        var op = Guid.NewGuid().ToString();
        var seq = await MaxSeqAsync(fx, x.Org);
        const string reason = "Duplicate of the emailed copy (QA OR4)";
        await StatusAsync(await VoidAsync(x.Admin, chain.Po, inv, reason, op), HttpStatusCode.OK, "the void");
        var row = await InvoiceRowAsync(fx, x.Org, inv);

        // the middleware's stored answer is gone (retention sweep); the service must recognise its own operation
        var swept = await fx.SuperExecAsync("DELETE FROM app.idempotency_key WHERE idempotency_key = @k", ("k", op));
        Assert.True(swept >= 1, "set-up: the void's client-operation row existed and was swept");

        var again = await VoidAsync(x.Admin, chain.Po, inv, reason, op);
        var body = await again.Content.ReadAsStringAsync();
        Assert.True(again.StatusCode == HttpStatusCode.OK, $"the same void operation is answered with the voided view (200), got {(int)again.StatusCode}: {body}");
        var v = System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject();
        Assert.Equal(inv, Id(v));
        Assert.Equal("voided", (string?)v["state"]);
        Assert.Equal(reason, (string?)v["voidReason"]);
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, Voided, seq));
        Assert.Equal(row, await InvoiceRowAsync(fx, x.Org, inv));
    }

    // Expected red (a8e11da8): as above, 409 invoice_already_voided; the control (a NEW operation id) is 409 today and stays 409.
    [Fact] // OR4 (negative control): after the sweep, ANOTHER person replaying the first void's operation id, or the voider with a new id, is never answered with a replay: 409 invoice_already_voided or 422 operation_id_reused; one voided row
    public async Task OR4_GivenVoidedInvoice_WhenOtherPersonOrNewOperation_ThenNoReplay()
    {
        var x = await CtxAsync(fx, "r16-or4-neg");
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        var inv = await RecordIdAsync(x.Admin, chain.Po, Number(), 40.00m);
        var op = Guid.NewGuid().ToString();
        var seq = await MaxSeqAsync(fx, x.Org);
        await StatusAsync(await VoidAsync(x.Admin, chain.Po, inv, "Vendor billed the wrong PO (QA OR4)", op), HttpStatusCode.OK, "the void");
        await fx.SuperExecAsync("DELETE FROM app.idempotency_key WHERE idempotency_key = @k", ("k", op));

        // the voider's own retry is the positive leg (the red reason): 200
        Assert.Equal(HttpStatusCode.OK, (await VoidAsync(x.Admin, chain.Po, inv, "Vendor billed the wrong PO (QA OR4)", op)).StatusCode);
        // a new operation id: still the already-voided refusal
        Assert.Equal(HttpStatusCode.Conflict, (await VoidAsync(x.Admin, chain.Po, inv, "Vendor billed the wrong PO (QA OR4)")).StatusCode);
        // another person (Admin2) with the first operation id: never the first person's replay
        var other = await VoidAsync(x.Admin2, chain.Po, inv, "Vendor billed the wrong PO (QA OR4)", op);
        Assert.True(other.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity,
            $"another person's reuse of the operation id is 409 or 422, got {(int)other.StatusCode}: {await other.Content.ReadAsStringAsync()}");
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, Voided, seq));
    }
}
