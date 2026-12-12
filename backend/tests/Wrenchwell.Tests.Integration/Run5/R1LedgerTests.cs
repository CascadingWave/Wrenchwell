using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R1a, INV-11 (append-only stock ledger: receive, adjust, scrap, reverse; reasons; no direct quantity edit; idempotent retry; the
/// parallel last unit) and INV-10-AC2/AC3 (on hand is the ledger sum, exact decimals). The parallel test uses /inventory/stock/scrap (R1 has no
/// work order issue route; the coordinator's ruling: R2 adds the parallel issue test). Deterministic: the 30-operation sequence uses a fixed
/// seed. Red until the Inventory module exists.
/// </summary>
public sealed class R1LedgerTests(TestDatabase fx)
{
    private Task<Ctx> CtxAsync() => Inv.CtxAsync(fx, "ledger");

    private async Task<(Ctx X, Guid Part, Guid Bin, Guid? Reason)> SetupAsync(Guid? unit = null)
    {
        var x = await CtxAsync();
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        return (x, await PartAsync(x, unit), main, await ReasonAsync(fx, x.Org));
    }

    [Fact] // INV-11-AC1: receiving 12 each at 2.5000 with "found stock" appends one receive row of +12.0000 (actor, bin, cost snapshot), balance 12, moving average 2.5000, audited inventory.stock.received
    public async Task INV11_AC1_GivenActivePartAndBin_WhenReceived_ThenOneRowBalanceAverageAndAudit()
    {
        var (x, part, bin, _) = await SetupAsync();
        var seq = await MaxSeqAsync(fx, x.Org);

        var body = await StatusAsync(await ReceiveAsync(x.Admin, ReceiveBody(part, bin, 12m, x.Each, 2.5m, "found stock")), HttpStatusCode.Created, "receive");
        Assert.NotNull(body["transaction"]);
        Assert.NotNull(body["balance"]);

        Assert.Equal(["receive|12.0000|2.5000|manual|human|" + x.O.Org.AdminId], await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT kind || '|' || quantity_base::text || '|' || unit_cost_usd::text || '|' || source_type || '|' || actor_kind || '|' || actor_user_id FROM app.stock_transaction WHERE part_id = @p",
            ("p", part))));
        Assert.Equal(12m, await OnHandAsync(fx, x.Org, part, bin));
        Assert.Equal("2.5000", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT average_unit_cost_usd::text FROM app.part_cost WHERE part_id = @p", ("p", part))));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, Received, seq));

        // F-14 moving average: 12 more at 3.5000 -> 3.0000 in the same transaction
        await ReceiveOkAsync(x.Admin, part, bin, 12m, x.Each, 3.5m);
        Assert.Equal("3.0000", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT average_unit_cost_usd::text FROM app.part_cost WHERE part_id = @p", ("p", part))));
    }

    [Theory] // INV-11-AC3: an adjust or scrap with no reason, or whitespace only, is 422 and writes no row; with a reason the row is appended and audited
    [InlineData("adjust")]
    [InlineData("scrap")]
    public async Task INV11_AC3_GivenAdjustOrScrap_WhenReasonMissing_Then422NoRow_AndWithReasonAuditedRow(string kind)
    {
        var (x, part, bin, reason) = await SetupAsync();
        await ReceiveOkAsync(x.Admin, part, bin, 10m, x.Each);
        var post = kind == "adjust" ? (Func<ApiClient, Dictionary<string, object?>, Task<HttpResponseMessage>>)((c, b) => AdjustAsync(c, b)) : (c, b) => ScrapAsync(c, b);
        var qty = kind == "adjust" ? -2m : 2m;

        await StatusAsync(await post(x.Admin, AdjustBody(part, bin, qty, x.Each, null, null)), (HttpStatusCode)422, $"{kind} without reason");
        await StatusAsync(await post(x.Admin, AdjustBody(part, bin, qty, x.Each, null, "   ")), (HttpStatusCode)422, $"{kind} whitespace reason");
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, part));

        var seq = await MaxSeqAsync(fx, x.Org);
        await StatusAsync(await post(x.Admin, AdjustBody(part, bin, qty, x.Each, reason)), HttpStatusCode.Created, $"{kind} with reason");
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, part, kind));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, kind == "adjust" ? Adjusted : Scrapped, seq));
        Assert.Equal(8m, await OnHandAsync(fx, x.Org, part, bin));
        Assert.Equal("-2.0000", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT quantity_base::text FROM app.stock_transaction WHERE part_id = @p AND kind = @k", ("p", part), ("k", kind))));
    }

    [Fact] // INV-11-AC5: a wrong receive of 12 is reversed: a -12 adjust row points at the original (untouched), audited inventory.stock.reversed; a second reversal is 409 already_reversed; a reversal of the reversal 409 cannot_reverse_reversal
    public async Task INV11_AC5_GivenReceive_WhenReversed_ThenLinkedRow_AndSecondAndReversalOfReversalRefused()
    {
        var (x, part, bin, reason) = await SetupAsync();
        var original = await ReceiveOkAsync(x.Admin, part, bin, 12m, x.Each);
        var before = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(t)::text FROM app.stock_transaction t WHERE id = @t", ("t", original)));
        var seq = await MaxSeqAsync(fx, x.Org);

        var reversal = TxId(await StatusAsync(await ReverseAsync(x.Admin, original, reason), HttpStatusCode.Created, "reverse"));

        Assert.Equal($"adjust|-12.0000|{original}|{bin}", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT kind || '|' || quantity_base::text || '|' || reverses_transaction_id || '|' || bin_id FROM app.stock_transaction WHERE id = @t", ("t", reversal))));
        Assert.Equal(before, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(t)::text FROM app.stock_transaction t WHERE id = @t", ("t", original))));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, Reversed, seq));
        Assert.Equal(0m, await OnHandAsync(fx, x.Org, part, bin));

        await RefusedAsync(await ReverseAsync(x.Admin, original, reason), 409, "already_reversed", "second reversal");
        await RefusedAsync(await ReverseAsync(x.Admin, reversal, reason), 409, "cannot_reverse_reversal", "reversal of a reversal");
        Assert.Equal(2L, await LedgerRowsAsync(fx, x.Org, part));
    }

    [Fact] // INV-11-AC6 / INV-12-AC2: reversing a receive of 12 of which 10 were scrapped is 409 insufficient_stock; original and balance unchanged
    public async Task INV11_AC6_GivenConsumedReceipt_WhenReversed_ThenInsufficientStock()
    {
        var (x, part, bin, reason) = await SetupAsync();
        var original = await ReceiveOkAsync(x.Admin, part, bin, 12m, x.Each);
        await StatusAsync(await ScrapAsync(x.Admin, AdjustBody(part, bin, 10m, x.Each, reason)), HttpStatusCode.Created, "scrap 10");

        await RefusedAsync(await ReverseAsync(x.Admin, original, reason), 409, "insufficient_stock", "reverse consumed receipt");
        Assert.Equal(2m, await OnHandAsync(fx, x.Org, part, bin));
        Assert.Equal(2L, await LedgerRowsAsync(fx, x.Org, part));
    }

    [Fact] // INV-10-AC2: after 30 deterministic receive/scrap/adjust operations the balance equals the tracked figure and the SUM of the ledger (every balance row of the part)
    public async Task INV10_AC2_GivenThirtyOperations_WhenBalanceRead_ThenEqualsLedgerSum()
    {
        var (x, part, bin, reason) = await SetupAsync();
        var room = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT parent_id FROM app.stock_location WHERE id = @b", ("b", bin)));
        var bin2 = await BinAsync(x, room);
        var rng = new Random(20261107);
        var expected = new Dictionary<Guid, decimal> { [bin] = 0m, [bin2] = 0m };

        for (var i = 0; i < 30; i++)
        {
            var b = rng.Next(2) == 0 ? bin : bin2;
            var op = expected[b] < 2m ? 0 : rng.Next(3);
            var q = rng.Next(1, 6);
            switch (op)
            {
                case 0:
                    await ReceiveOkAsync(x.Admin, part, b, q, x.Each);
                    expected[b] += q;
                    break;
                case 1:
                    q = (int)Math.Min(q, expected[b]);
                    await StatusAsync(await ScrapAsync(x.Admin, AdjustBody(part, b, q, x.Each, reason)), HttpStatusCode.Created, $"scrap {q}");
                    expected[b] -= q;
                    break;
                default:
                    var signed = rng.Next(2) == 0 ? q : -(int)Math.Min(q, expected[b]);
                    await StatusAsync(await AdjustAsync(x.Admin, AdjustBody(part, b, signed, x.Each, reason)), HttpStatusCode.Created, $"adjust {signed}");
                    expected[b] += signed;
                    break;
            }
        }

        Assert.Equal(30L, await LedgerRowsAsync(fx, x.Org, part));
        Assert.Equal(expected[bin], await OnHandAsync(fx, x.Org, part, bin));
        Assert.Equal(expected[bin2], await OnHandAsync(fx, x.Org, part, bin2));
        Assert.Equal(0L, await fx.CountAsync(x.Org, """
            SELECT count(*) FROM app.stock_balance b
            WHERE b.part_id = @p AND b.on_hand <> (SELECT coalesce(sum(t.quantity_base), 0) FROM app.stock_transaction t WHERE t.part_id = b.part_id AND t.bin_id = b.bin_id)
            """, ("p", part)));
        Assert.Equal(2L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_balance WHERE part_id = @p", ("p", part))); // detector control
    }

    [Fact] // INV-11-AC4: as ww_app UPDATE and DELETE on stock_transaction, INSERT/UPDATE on stock_balance and TRUNCATE are refused (42501 or the WW triggers); control: the rows are unchanged
    public async Task INV11_AC4_GivenWwApp_WhenLedgerOrBalanceWrittenDirectly_ThenRefused()
    {
        var (x, part, bin, _) = await SetupAsync();
        var tx = await ReceiveOkAsync(x.Admin, part, bin, 4m, x.Each);

        async Task<PostgresException> Raise(string sql) => await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, sql, ("t", tx), ("p", part), ("b", bin), ("o", x.Org)));
        static void Refused(PostgresException ex, string what) =>
            Assert.True(ex.SqlState == PostgresErrorCodes.InsufficientPrivilege || ex.SqlState.StartsWith("WW", StringComparison.Ordinal), $"{what}: {ex.SqlState} {ex.MessageText}");

        Refused(await Raise("UPDATE app.stock_transaction SET quantity_base = 400 WHERE id = @t"), "UPDATE ledger");
        Refused(await Raise("DELETE FROM app.stock_transaction WHERE id = @t"), "DELETE ledger");
        Refused(await Raise("TRUNCATE app.stock_transaction"), "TRUNCATE ledger");
        Refused(await Raise("UPDATE app.stock_balance SET on_hand = 400 WHERE part_id = @p AND bin_id = @b"), "UPDATE balance");
        Refused(await Raise("INSERT INTO app.stock_balance (org_id, part_id, bin_id, on_hand) VALUES (@o, @p, uuidv7(), 5)"), "INSERT balance");
        Refused(await Raise("DELETE FROM app.stock_balance WHERE part_id = @p"), "DELETE balance");

        // even the owner is stopped by the append-only trigger on UPDATE (WW001)
        await using var owner = await fx.OpenAsync(DbRole.Super);
        var trig = await Sql.RaisesAsync(owner, "UPDATE app.stock_transaction SET reason_text = 'tamper' WHERE id = @t", ("t", tx));
        Assert.StartsWith("WW", trig.SqlState, StringComparison.Ordinal);

        Assert.Equal(4m, await OnHandAsync(fx, x.Org, part, bin));
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, part));
    }

    [Fact] // INV-11-AC9: a ledger row with actor kind 'ai' is refused by the CHECK (23514); control: kind 'human' passes the same insert
    public async Task INV11_AC9_GivenAiActorKind_WhenLedgerRowInserted_ThenCheckRefuses()
    {
        var (x, part, bin, _) = await SetupAsync();
        const string sql = """
            INSERT INTO app.stock_transaction (org_id, id, kind, part_id, bin_id, site_id, quantity_base, entered_quantity, entered_unit_id, source_type,
              idempotency_key, actor_user_id, actor_kind, created_by)
            VALUES (@o, uuidv7(), 'receive', @p, @b, @s, 1, 1, @u, 'manual', @k, @a, @kind, @a)
            """;
        async Task<PostgresException?> Try(string kind) => await fx.AsAppAsync(x.Org, async c =>
        {
            try
            {
                await Sql.ExecAsync(c, sql, ("o", x.Org), ("p", part), ("b", bin), ("s", x.SiteA), ("u", x.Each), ("k", Guid.NewGuid().ToString() + ":1"), ("a", x.O.Org.AdminId), ("kind", kind));
                return null;
            }
            catch (PostgresException ex)
            {
                return ex;
            }
        });

        Assert.Equal(PostgresErrorCodes.CheckViolation, (await Try("ai"))?.SqlState);
        Assert.Null(await Try("human")); // rolled back
    }

    [Fact] // INV-01-AC6 / INV-10-AC3: ten receipts of 0.1 lb through the API give exactly 1.0000 on hand (numeric text, no drift)
    public async Task INV10_AC3_GivenTenReceiptsOfPointOne_WhenOnHandRead_ThenExactlyOne()
    {
        var x = await CtxAsync();
        var (_, bin) = await StoreroomAsync(fx, x, x.SiteA);
        var part = await PartAsync(x, x.Lb);

        for (var i = 0; i < 10; i++) await ReceiveOkAsync(x.Admin, part, bin, 0.1m, x.Lb);

        Assert.Equal("1.0000", await OnHandTextAsync(fx, x.Org, part, bin));
        var stock = await ListAsync(x.Admin, $"{Parts}/{part}/stock");
        Assert.Equal(1.0000m, Num(stock.Single(s => (string?)s["binId"] == bin.ToString()), "onHand"));
    }

    [Fact] // contract 4: a stock post without X-Client-Operation-Id is refused 400 operation_id_required and nothing is posted
    public async Task INV11_AC8_GivenNoOperationId_WhenPosted_Then400OperationIdRequired()
    {
        var (x, part, bin, _) = await SetupAsync();

        await RefusedAsync(await OpPostAsync(x.Admin, $"{Stock}/receive", ReceiveBody(part, bin, 1m, x.Each), noOp: true), 400, "operation_id_required", "no op id");
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, part));
    }

    [Fact] // INV-11-AC8: the identical request retried with the same X-Client-Operation-Id returns the first status and body (Idempotent-Replayed), leaves ONE ledger row and ONE audit row; the same key with another body is 422
    public async Task INV11_AC8_GivenSameOperationId_WhenRetried_ThenSameAnswerOneRowOneAudit_AndOtherBodyRefused()
    {
        var (x, part, bin, _) = await SetupAsync();
        var op = Guid.NewGuid().ToString();
        var body = ReceiveBody(part, bin, 3m, x.Each);
        var seq = await MaxSeqAsync(fx, x.Org);

        var first = await ReceiveAsync(x.Admin, body, op);
        var firstText = await first.Content.ReadAsStringAsync();
        var second = await ReceiveAsync(x.Admin, body, op);
        var secondText = await second.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(first.StatusCode, second.StatusCode);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(firstText), JsonNode.Parse(secondText)), $"same body: {firstText} vs {secondText}");
        Assert.True(second.Headers.Contains("Idempotent-Replayed"), "the replay is marked");
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, part));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, Received, seq));
        Assert.Equal(3m, await OnHandAsync(fx, x.Org, part, bin));

        await StatusAsync(await ReceiveAsync(x.Admin, ReceiveBody(part, bin, 4m, x.Each), op), (HttpStatusCode)422, "same key, other body");
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, part));
    }

    [Fact] // INV-11-AC7 / INV-12-AC6: 8 parallel scraps of the last unit (different keys): exactly one 201, seven 409 insufficient_stock; on hand 0, never negative; one scrap row
    public async Task INV11_AC7_GivenLastUnit_WhenEightParallelScraps_ThenExactlyOneSucceeds()
    {
        var (x, part, bin, reason) = await SetupAsync();
        await ReceiveOkAsync(x.Admin, part, bin, 1m, x.Each);
        var clients = Enumerable.Range(0, 8).Select(_ => x.Admin.Clone(fx.Api)).ToList();
        using var start = new ManualResetEventSlim(false);

        var tasks = clients.Select(c => Task.Run(async () =>
        {
            start.Wait();
            var res = await ScrapAsync(c, AdjustBody(part, bin, 1m, x.Each, reason));
            return (res.StatusCode, Text: await res.Content.ReadAsStringAsync());
        })).ToList();
        start.Set();
        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Created));
        var refused = results.Where(r => r.StatusCode != HttpStatusCode.Created).ToList();
        Assert.Equal(7, refused.Count);
        Assert.All(refused, r =>
        {
            Assert.True(r.StatusCode == HttpStatusCode.Conflict, $"refusal: {(int)r.StatusCode} {r.Text}");
            Assert.Equal("insufficient_stock", (string?)JsonNode.Parse(r.Text)?["code"]);
        });
        Assert.Equal(0m, await OnHandAsync(fx, x.Org, part, bin));
        Assert.Equal(1L, await LedgerRowsAsync(fx, x.Org, part, "scrap"));
    }

    [Fact] // INV-11-AC10: a receipt against another organization's part or bin answers 404 with the body of a missing record and posts nothing
    public async Task INV11_AC10_GivenOtherOrgPartOrBin_WhenPosted_Then404SameBody()
    {
        var (x, part, bin, _) = await SetupAsync();
        var y = await Inv.CtxAsync(fx, "ledger-other");
        var (_, binY) = await StoreroomAsync(fx, y, y.SiteA);
        var partY = await PartAsync(y);

        var missing = await NotFoundBodyAsync(await ReceiveAsync(x.Admin, ReceiveBody(Guid.CreateVersion7(), bin, 1m, x.Each)), "missing part");
        Assert.Equal(missing, await NotFoundBodyAsync(await ReceiveAsync(x.Admin, ReceiveBody(partY, bin, 1m, x.Each)), "other org part"));
        var missingBin = await NotFoundBodyAsync(await ReceiveAsync(x.Admin, ReceiveBody(part, Guid.CreateVersion7(), 1m, x.Each)), "missing bin");
        Assert.Equal(missingBin, await NotFoundBodyAsync(await ReceiveAsync(x.Admin, ReceiveBody(part, binY, 1m, x.Each)), "other org bin"));
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, part));
        Assert.Equal(0L, await LedgerRowsAsync(fx, y.Org, partY));
    }

    [Fact] // INV-11 / CO-1-AC3: a Technician (inventory.view only) cannot receive or adjust (403, nothing posted)
    public async Task CO1_AC3_GivenTechnician_WhenPosting_Then403()
    {
        var (x, part, bin, reason) = await SetupAsync();
        var tech = await x.TechnicianAsync(fx);

        await StatusAsync(await ReceiveAsync(tech.Client, ReceiveBody(part, bin, 1m, x.Each)), HttpStatusCode.Forbidden, "technician receive");
        await StatusAsync(await AdjustAsync(tech.Client, AdjustBody(part, bin, 1m, x.Each, reason)), HttpStatusCode.Forbidden, "technician adjust");
        Assert.Equal(0L, await LedgerRowsAsync(fx, x.Org, part));
    }
}
