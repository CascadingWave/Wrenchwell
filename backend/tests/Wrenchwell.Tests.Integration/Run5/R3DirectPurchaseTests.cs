using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R3a, direct purchase (INV-18-AC1, AC3, AC5, AC9; r3_design.md sections 3 (RQ11) and 4 (IDirectPurchaseCost, implemented in Work)): a direct
/// requisition needs exactly one work order and one line; recording the purchase of an Approved direct requisition makes it Ordered and adds a
/// part line of source direct, state used, with the actual cost on the order - no stock_transaction row; a closed order refuses it with 409
/// use_addendum. Requested by the administrator, approved by the second administrator. Assumptions Q15, Q18 (R5R3Support). Red until R3a exists.
/// </summary>
public sealed class R3DirectPurchaseTests(TestDatabase fx)
{
    private Task<Wo> WAsync() => WoAsync(fx, "r3-direct");

    private Task<long> DirectReqsAsync(Wo w) => fx.CountAsync(w.Org, "SELECT count(*) FROM app.requisition WHERE kind = 'direct'");

    private Task<long> DirectLinesAsync(Wo w, Guid wo) => fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order_part_line WHERE work_order_id = @w AND source = 'direct'", ("w", wo));

    private async Task<Guid> ApprovedDirectAsync(Wo w, Guid wo)
    {
        var req = await ReqAsync(w.Admin, DirectBody(w.I.SiteA, wo, DirectLine()));
        await OkAsync(await SubmitAsync(w.Admin, req), "submit direct");
        await OkAsync(await ApproveReqAsync(w.I.Admin2, req), "approve direct");
        return req;
    }

    [Fact] // INV-18-AC1 (negative): a direct requisition with two lines, or with no work order, is refused (422) and nothing is stored
    public async Task INV18_AC1_GivenTwoLinesOrNoOrder_WhenDirectCreated_Then422AndNothingStored()
    {
        var w = await WAsync();
        var wo = await OrderAsync(fx, w);
        var before = await DirectReqsAsync(w);

        var two = await CreateReqAsync(w.Admin, DirectBody(w.I.SiteA, wo, DirectLine(), DirectLine(12m, "Clamp set (synthetic)")));
        Assert.Equal(422, (int)two.StatusCode);
        var none = await CreateReqAsync(w.Admin, DirectBody(w.I.SiteA, null, DirectLine()));
        Assert.Equal(422, (int)none.StatusCode);

        Assert.Equal(before, await DirectReqsAsync(w));
    }

    [Fact] // INV-18-AC3: recording the purchase at 42.5000 makes the requisition Ordered and adds ONE direct part line (state used, unit cost 42.5000, line cost 42.50) to the order; no ledger row; ordered and partline.added audited
    public async Task INV18_AC3_GivenApprovedDirect_WhenPurchaseRecorded_ThenDirectLineWithCostAndNoStock()
    {
        var w = await WAsync();
        var wo = await OrderAsync(fx, w);
        var req = await ApprovedDirectAsync(w, wo);
        var seq = await MaxSeqAsync(fx, w.Org);

        await OkAsync(await RecordPurchaseAsync(w.Admin, req, 42.5m), "record purchase");

        Assert.Equal("ordered", await ReqStateAsync(fx, w.Org, req));
        var line = (await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c,
            "SELECT state || '|' || unit_cost_usd::text || '|' || line_cost_usd::text FROM app.work_order_part_line WHERE work_order_id = @w AND source = 'direct'", ("w", wo)))).Single();
        Assert.Equal("used|42.50|42.50", line); // Developer (K224): work_order_part_line.unit_cost_usd is numeric(14,2) since M039 (frozen); the 4-place price stays on the PO line
        Assert.Equal(0L, await OrderLedgerAsync(fx, w.Org, wo));
        Assert.True(await AuditSinceAsync(fx, w.Org, RequisitionOrdered, seq) >= 1);
        Assert.True(await AuditSinceAsync(fx, w.Org, LineAdded, seq) >= 1);
    }

    [Fact] // INV-18-AC9: the record-purchase action retried with the same X-Client-Operation-Id leaves one direct part line
    public async Task INV18_AC9_GivenSameOperationId_WhenRecordPurchaseRetried_ThenOneLine()
    {
        var w = await WAsync();
        var wo = await OrderAsync(fx, w);
        var req = await ApprovedDirectAsync(w, wo);
        var op = Guid.NewGuid().ToString();

        await OkAsync(await RecordPurchaseAsync(w.Admin, req, 42.5m, op: op), "record");
        var retry = await RecordPurchaseAsync(w.Admin, req, 42.5m, op: op);

        Assert.True(retry.IsSuccessStatusCode, $"the retry answers the first result: {(int)retry.StatusCode}");
        Assert.Equal(1L, await DirectLinesAsync(w, wo));
    }

    [Fact] // INV-18-AC5: an Approved direct requisition whose order was closed meanwhile is refused 409 use_addendum on record-purchase; no part line, the requisition stays Approved
    public async Task INV18_AC5_GivenClosedOrder_WhenPurchaseRecorded_Then409UseAddendum()
    {
        var w = await WAsync();
        var wo = await OrderAsync(fx, w);
        var req = await ApprovedDirectAsync(w, wo);
        await R5aQa.CloseInDbAsync(fx, w.Org, wo);

        await RefusedAsync(await RecordPurchaseAsync(w.Admin, req, 42.5m), 409, "use_addendum", "record purchase on a closed order");

        Assert.Equal(0L, await DirectLinesAsync(w, wo));
        Assert.Equal("approved", await ReqStateAsync(fx, w.Org, req));
    }
}
