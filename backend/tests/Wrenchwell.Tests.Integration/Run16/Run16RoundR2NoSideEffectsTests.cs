using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16;
using static Wrenchwell.Tests.Integration.Run16.R16R2;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R2, spec 4.1 rule 8 and test 11 (product rule: an invoice never changes stock or a posted cost; INV-25c-AC3): the row count and a
/// content hash (R16.HashAsync, md5 of the ordered jsonb rows, org-scoped as ww_app) of stock_transaction, stock_balance, part_cost,
/// part_cost_layer, work_order_part_line, work_order_closeout, purchase_order, purchase_order_line, po_receipt, po_receipt_line and part_price
/// are identical before and after a record, after the document attach and after the void (the organization runs on FIFO too, so layers exist).
/// Red until the round exists.
/// </summary>
public sealed class Run16RoundR2NoSideEffectsTests(TestDatabase fx)
{
    private static readonly string[] Tables =
    [
        "stock_transaction", "stock_balance", "part_cost", "part_cost_layer", "work_order_part_line", "work_order_closeout", "purchase_order", "purchase_order_line",
        "po_receipt", "po_receipt_line", "part_price",
    ];

    private async Task<string[]> SnapshotAsync(Guid org)
    {
        var all = new List<string>();
        foreach (var t in Tables)
        {
            var count = await fx.CountAsync(org, $"SELECT count(*) FROM app.{t}");
            all.Add($"{t}:{count}:{await HashAsync(fx, org, $"SELECT to_jsonb(r)::text FROM app.{t} r")}");
        }

        return [.. all];
    }

    [Fact] // spec 4.1 rule 8 / test 11 / INV-25c-AC3: record (lines form with a PO line link), attach and void leave every stock, cost, order, receipt and price row byte-identical
    public async Task INV25_GivenFifoOrgWithReceipts_WhenRecordAttachVoid_ThenNothingElseChanges()
    {
        var x = await CtxAsync(fx, "r16-r2-noside");
        await SwitchAsync(x, "fifo"); // the R1 layers exist for the received part
        var chain = await ReceivedPoAsync(fx, x, 10m, 12.00m, 10m);
        var before = await SnapshotAsync(x.Org);

        var inv = Id(await RecordOkAsync(x.Admin, chain.Po, LinesBody(Number(), [
            Line("goods", 130.00m, "Bearings at the invoiced price", chain.PoLine, 10m), Line("freight", 12.00m, "Freight"), Line("tax", 10.40m, "Tax"),
        ])));
        Assert.Equal(before, await SnapshotAsync(x.Org));

        await OkAsync(await AttachAsync(x.Admin, chain.Po, inv), "attach");
        Assert.Equal(before, await SnapshotAsync(x.Org));

        await VoidOkAsync(x.Admin, chain.Po, inv);
        Assert.Equal(before, await SnapshotAsync(x.Org));
    }

    [Fact] // spec 4.1 rule 8: a record on a CLOSED order (RC1) changes nothing either (the late invoice posts no cost)
    public async Task INV25_GivenClosedOrder_WhenLateInvoiceRecorded_ThenNothingElseChanges()
    {
        var x = await CtxAsync(fx, "r16-r2-noside");
        var chain = await ReceivedPoAsync(fx, x, 4m, 10.00m, 4m);
        await OkAsync(await ClosePoAsync(x.Admin, chain.Po), "close");
        var before = await SnapshotAsync(x.Org);

        await RecordOkAsync(x.Admin, chain.Po, AmountBody(Number(), 44.00m, 3.52m));

        Assert.Equal(before, await SnapshotAsync(x.Org));
    }
}
