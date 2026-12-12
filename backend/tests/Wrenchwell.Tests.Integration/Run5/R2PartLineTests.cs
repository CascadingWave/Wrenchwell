using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R2a, work order part lines against real stock (WOM-21-R5, INV-15, INV-02/03 at the line, INV-04 at the point of work, INV-16 on the
/// line; r2_design.md sections 2, 3). Catalogue line add with the suitability refusal, reserve full and short (backorder), reserved for other
/// orders, issue within the line, refusals on closed and cancelled orders, return restock and scrap, substitute approved vs unapproved,
/// not-used, cancel and close releasing reservations, cost omission, allowedActions and the hazard fields. Assumptions Q1-Q14 (R5Support,
/// R5R2Support). Every test makes its own part and storeroom, so shared-org state never decides a result. Red until R2a exists.
/// </summary>
public sealed class R2PartLineTests(TestDatabase fx)
{
    private Task<Wo> WAsync() => WoAsync(fx, "partline");

    private static async Task<Guid> TxOfLineAsync(TestDatabase fx, Guid org, Guid line, string kind) =>
        await fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.stock_transaction WHERE source_id = @l AND kind = @k ORDER BY recorded_at LIMIT 1", ("l", line), ("k", kind)));

    // ============================================================================ add (WOM-21-R5-AC1, INV-03)

    [Fact] // WOM-21-R5-AC1 / INV-03-AC3: a catalogue line stores part_id, Planned, the part's description, no reservation until asked; added audited; the view shows availability
    public async Task WOM21_R5_AC1_GivenCataloguePart_WhenLineAdded_ThenPartIdPlannedAndAudited()
    {
        var w = await WAsync();
        var (part, room, _) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var wo = await OrderAsync(fx, w);
        var seq = await MaxSeqAsync(fx, w.Org);

        var line = Id(await OkAsync(await AddLineAsync(w.Admin, wo, LineBody(part, 2m, room)), "add catalogue line"));

        var row = await LineRowAsync(fx, w.Org, line);
        Assert.Equal(part.ToString(), S(row, "part_id"));
        Assert.Equal("planned", S(row, "state"));
        Assert.Equal("Deep groove ball bearing 6204 (synthetic)", S(row, "description"));
        Assert.Equal(2m, Dec(row, "quantity"));
        Assert.Equal(0L, await ActiveForLineAsync(fx, w.Org, line));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, LineAdded, seq));
        var view = await LineViewAsync(w.Admin, wo, line);
        Assert.Equal(part.ToString(), S(view, "partId"));
        Assert.Equal("available", S(StockOf(view), "state"));
    }

    [Fact] // INV-03-AC2 / INV-03-AC4 / contract 3: a part listed only for motors, and a part marked not suitable for pumps, are refused on a pump order (422 part_not_suitable_for_class); no line stored; control: an unrestricted part adds
    public async Task INV03_AC2_GivenUnsuitablePart_WhenAddedToPumpOrder_Then422AndNoLine()
    {
        var w = await WAsync();
        var (motorsOnly, room, _) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var notForPumps = await PartAsync(w.I);
        await OkAsync(await SetSuitabilityAsync(w.Admin, motorsOnly, w.X.S.MotorClass, true), "suitable for motors only");
        await OkAsync(await SetSuitabilityAsync(w.Admin, notForPumps, w.X.S.PumpClass, false), "not suitable for pumps");
        var wo = await OrderAsync(fx, w);

        var a = await RefusedAsync(await AddLineAsync(w.Admin, wo, LineBody(motorsOnly, 1m, room)), 422, "part_not_suitable_for_class", "unlisted class");
        await RefusedAsync(await AddLineAsync(w.Admin, wo, LineBody(notForPumps, 1m, room)), 422, "part_not_suitable_for_class", "explicitly not suitable");
        Assert.Matches("(?i)class|suitable", a.ToJsonString());
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order_part_line WHERE work_order_id = @w", ("w", wo)));

        await OkAsync(await AddLineAsync(w.Admin, wo, LineBody(await PartAsync(w.I), 1m, room)), "unrestricted part"); // control
    }

    // ============================================================================ reserve (INV-15-AC1/AC2/AC4, WOM-21-R5-AC2)

    [Fact] // INV-15-AC1 / WOM-21-R5-AC2: 5 on hand, a line of 2 reserved: one active reservation of 2 in the storeroom, line Reserved, on hand still 5; reservation.created and partline.reserved audited; INV-15-AC2: a retry with the same key and a second request leave one reservation of 2
    public async Task INV15_AC1_GivenFiveOnHand_WhenLineOfTwoReserved_ThenOneActiveReservationAndAudited()
    {
        var w = await WAsync();
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, room);
        var seq = await MaxSeqAsync(fx, w.Org);
        var op = Guid.NewGuid().ToString();

        var first = await ReserveAsync(w.Admin, wo, line, op);
        var firstText = await first.Content.ReadAsStringAsync();
        Assert.True(first.IsSuccessStatusCode, $"reserve: {(int)first.StatusCode} {firstText}");

        var r = Assert.Single(await ReservationsAsync(fx, w.Org, line));
        Assert.Equal("active", S(r, "state"));
        Assert.Equal(2m, Dec(r, "quantity"));
        Assert.Equal(room.ToString(), S(r, "storeroom_id"));
        Assert.Equal("reserved", S(await LineRowAsync(fx, w.Org, line), "state"));
        Assert.Equal(5m, await OnHandAsync(fx, w.Org, part, main));
        Assert.Equal(2m, await HeldAsync(fx, w.Org, part, room));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, ReservationCreated, seq));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, LineReserved, seq));
        var view = await LineViewAsync(w.Admin, wo, line);
        Assert.Equal(2m, Dec(view, "reservedQuantity"));
        Assert.Equal(0m, Dec(view, "backorderQuantity"));

        var replay = await ReserveAsync(w.Admin, wo, line, op);
        Assert.Equal(first.StatusCode, replay.StatusCode);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(firstText), JsonNode.Parse(await replay.Content.ReadAsStringAsync())), "the replay answers the first body");
        var again = await ReserveAsync(w.Admin, wo, line);
        Assert.True(again.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"a second reserve of a fully reserved line: {(int)again.StatusCode}");
        Assert.Single(await ReservationsAsync(fx, w.Org, line));
        Assert.Equal(2m, await HeldAsync(fx, w.Org, part, room));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, ReservationCreated, seq));
    }

    [Fact] // INV-15-AC4 / contract 3: 3 available and a line of 5: 3 reserved, backorder 2, reserve_requested, "short" availability, the order still saves; 0 available: 200 with backorder 1, no reservation row, line stays Planned
    public async Task INV15_AC4_GivenShortStock_WhenReserved_ThenPartialReservationAndBackorder()
    {
        var w = await WAsync();
        var (part, room, _) = await StockedAsync(fx, w.I, w.I.SiteA, 3m);
        var (none, emptyRoom, _) = await StockedAsync(fx, w.I, w.I.SiteA, 0m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 5m, room);
        var zero = await CatalogueLineAsync(w.Admin, wo, none, 1m, emptyRoom);

        await OkAsync(await ReserveAsync(w.Admin, wo, line), "reserve short");
        await OkAsync(await ReserveAsync(w.Admin, wo, zero), "reserve with nothing available (backorder, not an error)");

        Assert.Equal(3m, Dec(Assert.Single(await ReservationsAsync(fx, w.Org, line)), "quantity"));
        var row = await LineRowAsync(fx, w.Org, line);
        Assert.Equal("reserved", S(row, "state"));
        Assert.Equal("true", S(row, "reserve_requested"));
        var view = await LineViewAsync(w.Admin, wo, line);
        Assert.Equal(3m, Dec(view, "reservedQuantity"));
        Assert.Equal(2m, Dec(view, "backorderQuantity"));
        Assert.Equal("short", S(StockOf(view), "state"));

        Assert.Empty(await ReservationsAsync(fx, w.Org, zero));
        var zeroRow = await LineRowAsync(fx, w.Org, zero);
        Assert.Equal("planned", S(zeroRow, "state"));
        Assert.Equal("true", S(zeroRow, "reserve_requested"));
        Assert.Equal(1m, Dec(await LineViewAsync(w.Admin, wo, zero), "backorderQuantity"));
        Assert.Equal(0m, await HeldAsync(fx, w.Org, none, emptyRoom));
    }

    // ============================================================================ issue (INV-15-AC5, WOM-21-R5-AC3, contract 2)

    [Fact] // contract 2 (StockPost.ReservationLineId): 2 on hand both reserved by order A; issuing 1 to order B is 409 reserved_for_other_orders with otherOrders 1 and posts nothing; control: A issues its 2
    public async Task INV15_Contract2_GivenStockReservedByOtherOrder_WhenIssued_Then409ReservedForOtherOrders()
    {
        var w = await WAsync();
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 2m);
        var woA = await OrderAsync(fx, w, title: "Order A (R5 R2)");
        var woB = await OrderAsync(fx, w, title: "Order B (R5 R2)");
        var lineA = await CatalogueLineAsync(w.Admin, woA, part, 2m, room);
        var lineB = await CatalogueLineAsync(w.Admin, woB, part, 1m, room);
        await OkAsync(await ReserveAsync(w.Admin, woA, lineA), "reserve A");

        var refused = await RefusedAsync(await IssueAsync(w.Admin, woB, lineB, main, 1m), 409, "reserved_for_other_orders", "issue to B");
        Assert.Equal(1m, Num(refused, "otherOrders") ?? Num((refused["extensions"] as JsonObject) ?? [], "otherOrders"));
        Assert.Equal(0L, await OrderLedgerAsync(fx, w.Org, woB));
        Assert.Equal(2m, await OnHandAsync(fx, w.Org, part, main));

        await OkAsync(await IssueAsync(w.Admin, woA, lineA, main, 2m), "A issues its own reservation"); // control
        Assert.Equal(0m, await OnHandAsync(fx, w.Org, part, main));
    }

    [Fact] // INV-15-AC5 / WOM-21-R5-AC3: a Reserved line of 2: issuing 3 is 422 quantity_exceeds_line; issuing 2 writes one issue row of -2 for the order and line, the line is Issued with issue_transaction_id, bin and unit cost, the reservation Fulfilled, on hand 5 -> 3; stock.issued, reservation.fulfilled, partline.issued audited; one more is 422
    public async Task INV15_AC5_GivenReservedLine_WhenIssued_ThenLedgerRowLineIssuedReservationFulfilled()
    {
        var w = await WAsync();
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, room);
        await OkAsync(await ReserveAsync(w.Admin, wo, line), "reserve");

        await RefusedAsync(await IssueAsync(w.Admin, wo, line, main, 3m), 422, "quantity_exceeds_line", "issue over the line");
        Assert.Equal(0L, await OrderLedgerAsync(fx, w.Org, wo));

        var seq = await MaxSeqAsync(fx, w.Org);
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 2m), "issue 2");

        var tx = await TxOfLineAsync(fx, w.Org, line, "issue");
        Assert.Equal($"issue|-2.0000|{wo}|work_order_part_line|{line}", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT kind || '|' || quantity_base::text || '|' || work_order_id || '|' || source_type || '|' || source_id FROM app.stock_transaction WHERE id = @t", ("t", tx))));
        var row = await LineRowAsync(fx, w.Org, line);
        Assert.Equal("issued", S(row, "state"));
        Assert.Equal(2m, Dec(row, "issued_quantity"));
        Assert.Equal(tx.ToString(), S(row, "issue_transaction_id"));
        Assert.Equal(main.ToString(), S(row, "bin_id"));
        Assert.Equal(2.5m, Dec(row, "unit_cost_usd"));
        var r = Assert.Single(await ReservationsAsync(fx, w.Org, line));
        Assert.Equal("fulfilled", S(r, "state"));
        Assert.Equal(2m, Dec(r, "fulfilled_quantity"));
        Assert.Equal(3m, await OnHandAsync(fx, w.Org, part, main));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, Issued, seq));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, ReservationFulfilled, seq));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, LineIssued, seq));

        await RefusedAsync(await IssueAsync(w.Admin, wo, line, main, 1m), 422, "quantity_exceeds_line", "a third unit on a line of 2");
        Assert.Equal(1L, await OrderLedgerAsync(fx, w.Org, wo));
    }

    // ============================================================================ return (INV-15-AC10, WOM-21-R5-AC4)

    [Fact] // INV-15-AC10 / WOM-21-R5-AC4: an Issued line of 3: return 1 restock (+1 return row linked to the issue), return 1 as scrap (return + scrap rows), returning 2 more is 422 return_exceeds_issued, the last 1 makes the line Returned; stock.returned and stock.scrapped audited
    public async Task INV15_AC10_GivenIssuedLine_WhenReturnedAndScrapped_ThenLinkedRowsAndReturnExceedsIssued()
    {
        var w = await WAsync();
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var reason = await ReasonAsync(fx, w.Org);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 3m, room);
        await OkAsync(await ReserveAsync(w.Admin, wo, line), "reserve");
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 3m), "issue 3");
        var issue = await TxOfLineAsync(fx, w.Org, line, "issue");
        var seq = await MaxSeqAsync(fx, w.Org);

        await OkAsync(await ReturnAsync(w.Admin, wo, line, ReturnBody(1m, "restock")), "return 1 restock");
        Assert.Equal($"1.0000|{issue}|{main}", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT quantity_base::text || '|' || return_of_transaction_id || '|' || bin_id FROM app.stock_transaction WHERE source_id = @l AND kind = 'return'", ("l", line))));
        Assert.Equal(3m, await OnHandAsync(fx, w.Org, part, main));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, Returned, seq));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, LineReturned, seq));

        await OkAsync(await ReturnAsync(w.Admin, wo, line, ReturnBody(1m, "scrap", reasonCodeId: reason, reasonText: "Damaged on fitting (QA)")), "return 1 as scrap");
        Assert.Equal(2L, await OrderLedgerAsync(fx, w.Org, wo, "return"));
        Assert.Equal(1L, await OrderLedgerAsync(fx, w.Org, wo, "scrap"));
        Assert.Equal(3m, await OnHandAsync(fx, w.Org, part, main)); // +1 then -1
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, Scrapped, seq));
        Assert.Equal(2m, Dec(await LineRowAsync(fx, w.Org, line), "returned_quantity"));

        await RefusedAsync(await ReturnAsync(w.Admin, wo, line, ReturnBody(2m, "restock")), 422, "return_exceeds_issued", "return over the issued net");
        Assert.Equal(2L, await OrderLedgerAsync(fx, w.Org, wo, "return"));

        await OkAsync(await ReturnAsync(w.Admin, wo, line, ReturnBody(1m, "restock")), "return the last one");
        var row = await LineRowAsync(fx, w.Org, line);
        Assert.Equal("returned", S(row, "state"));
        Assert.Equal(3m, Dec(row, "returned_quantity"));
        Assert.Equal(4m, await OnHandAsync(fx, w.Org, part, main));
    }

    // ============================================================================ substitute (INV-02, WOM-21-R5-AC5, A1)

    [Fact] // INV-02-AC6 / WOM-21-R5-AC5: an approved alternate B substitutes for A on a Reserved line without override: part_id B, substituted_for_part_id A, A's reservation released; partline.substituted audited and NOT inventory.stock.substituted
    public async Task INV02_AC6_GivenApprovedAlternate_WhenSubstituted_ThenLineRecordsAAndReservationReleased()
    {
        var w = await WAsync();
        var (a, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 2m);
        var b = await PartAsync(w.I);
        await ReceiveOkAsync(w.Admin, b, main, 2m, w.I.Each, 3m);
        await ApprovedAlternateAsync(fx, w.I, a, b);
        var tec = await R3bQa.UserAsync(fx, w.X, "TEC", "r5sub", w.I.SiteA);
        var wo = await R5aQa.InProgressAsync(fx, w.X, tec);
        var line = await CatalogueLineAsync(w.Admin, wo, a, 1m, room);
        await OkAsync(await ReserveAsync(w.Admin, wo, line), "reserve A");
        var seq = await MaxSeqAsync(fx, w.Org);

        await OkAsync(await SubstituteAsync(tec.Client, wo, line, b), "substitute the approved alternate");

        var row = await LineRowAsync(fx, w.Org, line);
        Assert.Equal(b.ToString(), S(row, "part_id"));
        Assert.Equal(a.ToString(), S(row, "substituted_for_part_id"));
        Assert.Equal(0m, await HeldAsync(fx, w.Org, a, room));
        Assert.Contains(await ReservationsAsync(fx, w.Org, line), r => S(r, "part_id") == a.ToString() && S(r, "state") == "released");
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, LineSubstituted, seq));
        Assert.Equal(0L, await AuditSinceAsync(fx, w.Org, Substituted, seq));
    }

    [Fact] // INV-02-AC4/AC5 / contract 3 / A1: an unapproved pair: the technician (no inventory.override) is refused 409 alternate_not_approved, line unchanged; the administrator without a reason is refused; with a reason it succeeds and inventory.stock.substituted is audited; an unrelated part is refused
    public async Task INV02_AC4_GivenUnapprovedAlternate_WhenSubstituted_ThenOverrideAndReasonNeeded()
    {
        var w = await WAsync();
        var (a, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 2m);
        var b = await PartAsync(w.I);
        var unrelated = await PartAsync(w.I);
        await ReceiveOkAsync(w.Admin, b, main, 2m, w.I.Each);
        await OkAsync(await AddAlternateAsync(w.Admin, a, b), "add, not approved");
        var tec = await R3bQa.UserAsync(fx, w.X, "TEC", "r5usub", w.I.SiteA);
        var wo = await R5aQa.InProgressAsync(fx, w.X, tec);
        var line = await CatalogueLineAsync(w.Admin, wo, a, 1m, room);
        await OkAsync(await ReserveAsync(w.Admin, wo, line), "reserve A");
        var seq = await MaxSeqAsync(fx, w.Org);

        await RefusedAsync(await SubstituteAsync(tec.Client, wo, line, b), 409, "alternate_not_approved", "technician, unapproved");
        var noReason = await SubstituteAsync(w.Admin, wo, line, b, reason: null);
        Assert.True((int)noReason.StatusCode is 409 or 422, $"override without a reason is refused: {(int)noReason.StatusCode}");
        var other = await SubstituteAsync(w.Admin, wo, line, unrelated);
        Assert.True((int)other.StatusCode is 409 or 422, $"an unrelated part is not an alternate: {(int)other.StatusCode}");
        Assert.Equal(a.ToString(), S(await LineRowAsync(fx, w.Org, line), "part_id"));
        Assert.Equal(1m, await HeldAsync(fx, w.Org, a, room));
        Assert.Equal(0L, await AuditSinceAsync(fx, w.Org, LineSubstituted, seq));

        await OkAsync(await SubstituteAsync(w.Admin, wo, line, b, "Supervisor approved the bearing swap (QA)"), "override with a reason");
        var row = await LineRowAsync(fx, w.Org, line);
        Assert.Equal(b.ToString(), S(row, "part_id"));
        Assert.Equal(a.ToString(), S(row, "substituted_for_part_id"));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, Substituted, seq));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, LineSubstituted, seq));
    }

    // ============================================================================ not used, cancel, close (WOM-21-R5-AC6, INV-15-AC8/AC11/AC13)

    [Fact] // contract 3 (not-used): a Reserved line marked not used is not_used and its reservation released (reservation.released audited); held falls to 0
    public async Task WOM21_R5_AC6_GivenReservedLine_WhenMarkedNotUsed_ThenReleased()
    {
        var w = await WAsync();
        var (part, room, _) = await StockedAsync(fx, w.I, w.I.SiteA, 4m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, room);
        await OkAsync(await ReserveAsync(w.Admin, wo, line), "reserve");
        var seq = await MaxSeqAsync(fx, w.Org);

        await OkAsync(await NotUsedAsync(w.Admin, wo, line), "not used");

        Assert.Equal("not_used", S(await LineRowAsync(fx, w.Org, line), "state"));
        Assert.Equal("released", S(Assert.Single(await ReservationsAsync(fx, w.Org, line)), "state"));
        Assert.Equal(0m, await HeldAsync(fx, w.Org, part, room));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, ReservationReleased, seq));
    }

    [Fact] // WOM-21-R5-AC6 / INV-15-AC11 / INV-15-AC8 / contract 3: cancel turns the Planned and Reserved lines not_used and releases (order_cancelled) in the same request; the Issued line is untouched; an issue afterwards is 409 and posts nothing; a return on the cancelled order is allowed (fork)
    public async Task INV15_AC11_GivenPlannedReservedAndIssuedLines_WhenCancelled_ThenReleasedIssuedKept()
    {
        var w = await WAsync();
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 10m);
        var wo = await OrderAsync(fx, w);
        var planned = await CatalogueLineAsync(w.Admin, wo, part, 2m, room);
        var reserved = await CatalogueLineAsync(w.Admin, wo, part, 2m, room);
        var issued = await CatalogueLineAsync(w.Admin, wo, part, 1m, room);
        await OkAsync(await ReserveAsync(w.Admin, wo, reserved), "reserve");
        await OkAsync(await ReserveAsync(w.Admin, wo, issued), "reserve the issued line");
        await OkAsync(await IssueAsync(w.Admin, wo, issued, main, 1m), "issue 1");
        var seq = await MaxSeqAsync(fx, w.Org);

        await CancelOrderAsync(fx, w, wo);

        Assert.Equal("not_used", S(await LineRowAsync(fx, w.Org, planned), "state"));
        Assert.Equal("not_used", S(await LineRowAsync(fx, w.Org, reserved), "state"));
        Assert.Equal("issued", S(await LineRowAsync(fx, w.Org, issued), "state"));
        var released = Assert.Single(await ReservationsAsync(fx, w.Org, reserved));
        Assert.Equal("released|order_cancelled", S(released, "state") + "|" + S(released, "released_reason"));
        Assert.Equal(0m, await HeldAsync(fx, w.Org, part, room));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, ReservationReleased, seq));
        Assert.Equal(2L, await AuditSinceAsync(fx, w.Org, LineReleased, seq));

        var after = await IssueAsync(w.Admin, wo, reserved, main, 1m);
        Assert.Equal(HttpStatusCode.Conflict, after.StatusCode);
        Assert.Equal(1L, await OrderLedgerAsync(fx, w.Org, wo));

        await OkAsync(await ReturnAsync(w.Admin, wo, issued, ReturnBody(1m, "restock")), "return on a cancelled order");
        Assert.Equal(1L, await OrderLedgerAsync(fx, w.Org, wo, "return"));
    }

    [Fact] // WOM-21-R5-AC6 / INV-15-AC13 / INV-15-AC8: closing releases the Reserved line (not_used, order_closed) before the seal and keeps the Issued line; nothing stays reserved on the sealed order; an issue afterwards is 409 use_addendum and posts nothing
    public async Task INV15_AC13_GivenReservedAndIssuedLines_WhenClosed_ThenReleasedBeforeSealAndIssueUseAddendum()
    {
        var w = await WAsync();
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 6m);
        Guid reserved = default, issued = default;
        var wo = await ClosedOrderAsync(fx, w, async o =>
        {
            reserved = await CatalogueLineAsync(w.Admin, o, part, 2m, room);
            issued = await CatalogueLineAsync(w.Admin, o, part, 1m, room);
            await OkAsync(await ReserveAsync(w.Admin, o, reserved), "reserve");
            await OkAsync(await ReserveAsync(w.Admin, o, issued), "reserve the issued line");
            await OkAsync(await IssueAsync(w.Admin, o, issued, main, 1m), "issue 1");
        });

        Assert.Equal("not_used", S(await LineRowAsync(fx, w.Org, reserved), "state"));
        Assert.Equal("issued", S(await LineRowAsync(fx, w.Org, issued), "state"));
        var r = Assert.Single(await ReservationsAsync(fx, w.Org, reserved));
        Assert.Equal("released|order_closed", S(r, "state") + "|" + S(r, "released_reason"));
        Assert.Equal(0L, await fx.CountAsync(w.Org, """
            SELECT count(*) FROM app.stock_reservation r JOIN app.work_order_part_line l ON l.org_id = r.org_id AND l.id = r.work_order_part_line_id
            WHERE l.work_order_id = @w AND r.state IN ('active','flagged_aged')
            """, ("w", wo)));
        Assert.Equal(0m, await HeldAsync(fx, w.Org, part, room));

        await RefusedAsync(await IssueAsync(w.Admin, wo, reserved, main, 1m), 409, "use_addendum", "issue on a closed order");
        Assert.Equal(1L, await OrderLedgerAsync(fx, w.Org, wo));
        Assert.Equal(5m, await OnHandAsync(fx, w.Org, part, main));
    }

    // ============================================================================ view (costs, allowedActions, hazard)

    [Fact] // WOM-21-R5-AC8 / INV-15-AC5 (cost visible only with view_costs): after an issue the administrator sees unitCostUsd 2.5; the technician's part line view carries no cost field and no cost figure
    public async Task WOM21_R5_AC8_GivenIssuedLine_WhenReadWithoutViewCosts_ThenNoCostField()
    {
        var w = await WAsync();
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var tec = await R3bQa.UserAsync(fx, w.X, "TEC", "r5cost", w.I.SiteA);
        var wo = await R5aQa.InProgressAsync(fx, w.X, tec);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, room);
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 2m), "issue");

        Assert.Equal(2.5m, Dec(await LineViewAsync(w.Admin, wo, line), "unitCostUsd"));
        var text = (await LinesNodeAsync(tec.Client, wo))!.ToJsonString();
        Assert.DoesNotMatch("(?i)\"[a-z]*cost[a-z]*\"\\s*:", text);
        // Developer, Run 7 fix round 3 full regression (disclosed test edit): timestamps are blanked first, a time such as ...:02.542817
        // carries the digits 2.5 and made this assertion fail by chance; the cost figure check itself is unchanged
        var withoutTimes = System.Text.RegularExpressions.Regex.Replace(text, @"""\d{4}-\d{2}-\d{2}T[^""]*""", "\"t\"");
        Assert.DoesNotContain("2.5", withoutTimes, StringComparison.Ordinal);
        Assert.Contains(line.ToString(), text, StringComparison.Ordinal); // detector control: the line is in the answer
    }

    [Fact] // contract 3 (allowedActions is the server's decision): Planned offers reserve and not_used but not unreserve or return; Reserved offers unreserve and issue but not reserve; fully Issued offers return but not reserve or substitute; the auditor is offered nothing
    public async Task WOM21_R5_AllowedActions_GivenLineStates_WhenRead_ThenServerDecides()
    {
        var w = await WAsync();
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var aud = await R3bQa.UserAsync(fx, w.X, "AUD", "r5aud");
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 1m, room);

        var planned = AllowedOf(await LineViewAsync(w.Admin, wo, line));
        Assert.Contains("reserve", planned);
        Assert.Contains("not_used", planned);
        Assert.DoesNotContain("unreserve", planned);
        Assert.DoesNotContain("return", planned);

        await OkAsync(await ReserveAsync(w.Admin, wo, line), "reserve");
        var reserved = AllowedOf(await LineViewAsync(w.Admin, wo, line));
        Assert.Contains("unreserve", reserved);
        Assert.Contains("issue", reserved);
        Assert.DoesNotContain("reserve", reserved);

        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 1m), "issue");
        var issued = AllowedOf(await LineViewAsync(w.Admin, wo, line));
        Assert.Contains("return", issued);
        Assert.DoesNotContain("reserve", issued);
        Assert.DoesNotContain("substitute", issued);

        Assert.Empty(AllowedOf(await LineViewAsync(aud.Client, wo, line)));
    }

    [Fact] // INV-04-AC2 / INV-04-AC5 / contract 3 (INV-RS-d): a hazardous part with no sheet shows hazardous true and sdsFileId null; after an SDS upload the line names the current sheet; the issue is not blocked by the hazard
    public async Task INV04_AC2_GivenHazardousPart_WhenLineRead_ThenHazardAndSdsInView()
    {
        var w = await WAsync();
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 3m, hazardous: true);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 1m, room);

        var before = await LineViewAsync(w.Admin, wo, line);
        Assert.True((bool?)before["hazardous"]);
        Assert.Null(S(before, "sdsFileId"));

        var upload = await OkAsync(await UploadAsync(w.Admin, part, "sds", Pdf("R2 line sheet")), "upload SDS");
        var ids = new[] { S(upload, "id"), S(upload, "fileId"), S(upload, "fileObjectId") }.Where(s => s is not null).ToArray();
        var after = await LineViewAsync(w.Admin, wo, line);
        Assert.Contains(S(after, "sdsFileId"), ids);

        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 1m), "issue of a hazardous part is not blocked");
    }

    // ============================================================================ negative (WOM-21-R5-AC12, contract 2)

    [Fact] // WOM-21-R5-AC12 / INV-15-AC15: the auditor's reserve and issue are 403; org B's reserve/issue of A's line answer 404 with the body of a missing record; a Site A technician on a Site B order 404; unauthenticated 401; an issue without X-Client-Operation-Id 400 operation_id_required; nothing posted or reserved
    public async Task WOM21_R5_AC12_GivenNoRightOtherOrgOrSite_WhenReservingOrIssuing_ThenRefused()
    {
        var w = await WAsync();
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var aud = await R3bQa.UserAsync(fx, w.X, "AUD", "r5neg");
        var tecA = await R3bQa.UserAsync(fx, w.X, "TEC", "r5nega", w.I.SiteA);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 1m, room);

        await StatusAsync(await ReserveAsync(aud.Client, wo, line), HttpStatusCode.Forbidden, "auditor reserve");
        await StatusAsync(await IssueAsync(aud.Client, wo, line, main, 1m), HttpStatusCode.Forbidden, "auditor issue");

        var b = await WoAsync(fx, "partline-other");
        var missing = Guid.CreateVersion7();
        Assert.Equal(await NotFoundBodyAsync(await ReserveAsync(b.Admin, missing, missing), "B missing line"), await NotFoundBodyAsync(await ReserveAsync(b.Admin, wo, line), "B reserves A's line"));
        Assert.Equal(await NotFoundBodyAsync(await IssueAsync(b.Admin, missing, missing, missing, 1m), "B missing issue"),
            await NotFoundBodyAsync(await IssueAsync(b.Admin, wo, line, main, 1m), "B issues A's line"));

        var woB = await OrderAsync(fx, w, assets: [w.X.Site2Asset], location: w.X.S.Site2Room, title: "Depot compressor job (R5 R2)");
        var (partB, roomB, mainB) = await StockedAsync(fx, w.I, w.I.SiteB, 2m);
        var lineB = await CatalogueLineAsync(w.Admin, woB, partB, 1m, roomB);
        await StatusAsync(await IssueAsync(tecA.Client, woB, lineB, mainB, 1m), HttpStatusCode.NotFound, "Site A technician on a Site B order");

        Assert.Equal(HttpStatusCode.Unauthorized, (await IssueAsync(new ApiClient(fx.Api), wo, line, main, 1m)).StatusCode);
        await RefusedAsync(await LineActionAsync(w.Admin, wo, line, "issue", IssueBody(main, 1m), noOp: true), 400, "operation_id_required", "no operation id");

        Assert.Equal(0L, await OrderLedgerAsync(fx, w.Org, wo));
        Assert.Equal(0L, await OrderLedgerAsync(fx, w.Org, woB));
        Assert.Equal(0L, await ActiveForLineAsync(fx, w.Org, line));
    }

    // ============================================================================ BOM suggestions (WOM-21-R5-AC11, AST-20-R5-AC4)

    [Fact] // WOM-21-R5-AC11 / AST-20-R5-AC4: an asset whose BOM links an active part and a retired part: the suggestions offer the active part only; nothing is added or reserved by reading them
    public async Task WOM21_R5_AC11_GivenLinkedBom_WhenSuggestionsRead_ThenActivePartsOfferedNothingReserved()
    {
        var w = await WAsync();
        var asset = await R6aQa.RiskAssetAsync(w.X, "BOM pump R5", false, null);
        var active = await PartAsync(w.I);
        var retired = await PartAsync(w.I);
        foreach (var p in new[] { active, retired })
        {
            var bom = Id(await StatusAsync(await w.Admin.PostAsync($"{Inv.Api}/assets/{asset}/bom", new { partDescription = "Seal kit (synthetic)", quantity = 1m, note = (string?)null }),
                HttpStatusCode.Created, "bom line"));
            await OkAsync(await w.Admin.PostAsync($"{Inv.Api}/assets/{asset}/bom/{bom}/link", new { partId = p }), "link bom line");
        }

        await OkAsync(await TransitionAsync(w.Admin, retired, "retire"), "retire");
        var wo = await OrderAsync(fx, w, assets: [asset], title: "BOM pump job (R5 R2)");

        var offered = await ListAsync(w.Admin, $"{WorkOrders}/{wo}/part-lines/bom-suggestions");
        Assert.Contains(offered, o => S(o, "partId") == active.ToString());
        Assert.DoesNotContain(offered, o => S(o, "partId") == retired.ToString());
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order_part_line WHERE work_order_id = @w", ("w", wo)));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.stock_reservation WHERE part_id = @p", ("p", active)));
    }
}
