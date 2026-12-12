using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 review fix round 1 (orchestrator; Runs/Run5/work/reviews/verify_fd24899.md C1, C3, C4, C5, C6, C7, S1). Each finding has a test that is red
/// against fd24899 and green after the fix, plus a sibling-path test that holds on both:
/// C1 a latest approved FAIL calibration never reads current / due_soon (even with a future next due, or a next due refused or dropped);
/// C7 a latest approved fail record without next due gives one overdue calibration_due reminder per recipient through PMS-22 (deduped);
/// C3 a removed draft transfer line is not in transit after the ship (part view, IPartsAvailability, reorder position);
/// C4 unreserve with an empty, 1-character or 600-character reason never answers 500 (200 with the manual default, or 422);
/// C5 the expiry date of a HELD receipt line survives the approval onto the ledger receive row and reaches the stock_lot reminder;
/// C6 a return after two issues at 10 and 20 is costed at the line's weighted average issued cost (15), line cost and moving average agree;
/// S1 a purchasing.view-only user sees no price-bearing value anywhere in a revised order, a receipt or a requisition.
/// Inv.Api is written qualified (a Wrenchwell.Tests.Integration.Api namespace exists). Synthetic data only.
/// </summary>
public sealed class RF1ReviewFixTests(TestDatabase fx)
{
    private static DateOnly T => R3Pm.TodayIn(R1b.Chicago);

    /// <summary>The R4JobTests pattern: 09:00 Chicago today, or one minute from now when that is later.</summary>
    private static DateTimeOffset RemindAt()
    {
        var morning = R3Pm.Morning(T);
        var soon = DateTimeOffset.UtcNow.AddMinutes(1);
        return morning > soon ? morning : soon;
    }

    private sealed record Cal(R2Pm.Ctx C, Ctx I, U Performer);

    private async Task<Cal> CalCtxAsync(string key)
    {
        var c = await R3Pm.CtxAsync(fx, key);
        var inv = await ForWoAsync(fx, c.X);
        var performer = await inv.RoleUserAsync(fx, "rf1perf", "inventory.view", "inventory.create", "inventory.edit", "assets.view");
        return new Cal(c, inv, performer);
    }

    private async Task<Guid> InstrumentAsync(Cal k)
    {
        var asset = await R3Pm.NewAssetAsync(k.C);
        await OkAsync(await SetInstrumentAsync(k.C.Admin, asset), "flag the instrument");
        return asset;
    }

    private async Task<string?> AssetStatusAsync(Cal k, Guid asset) =>
        S(await StatusAsync(await k.C.Admin.GetAsync($"{Inv.Api}/assets/{asset}"), HttpStatusCode.OK, "GET asset"), "calibrationStatus");

    private async Task<string[]> ListStatusesAsync(Cal k, Guid asset) =>
        [.. (await ListAsync(k.C.Admin, $"{Calibration}?assetId={asset}")).Where(r => S(r, "assetId") == asset.ToString()).Select(r => S(r, "status") ?? string.Empty)];

    /// <summary>A fail record (as-found 10.08, as-left 10.07) with next due = today + 180; if the server refuses the next due on a fail (422) it is recorded without one.</summary>
    private async Task<Guid> FailRecordAsync(Cal k, Guid asset)
    {
        var body = CalBody(asset, k.Performer.Id, T, T.AddDays(180), points: CalPoint(10.08m, 10.07m));
        var res = await RecordCalAsync(k.C.Admin, body);
        if ((int)res.StatusCode == 422)
        {
            var refused = await StatusAsync(res, (HttpStatusCode)422, "fail with next due");
            Assert.Equal("next_due_not_allowed_on_fail", S(refused, "code"));
            res = await RecordCalAsync(k.C.Admin, CalBody(asset, k.Performer.Id, T, noNextDue: true, points: CalPoint(10.08m, 10.07m)));
        }

        var rec = await StatusAsync(res, HttpStatusCode.Created, "record the fail");
        Assert.Equal("fail", S(rec, "result"));
        return Id(rec);
    }

    private static bool NotOverdue(string? status) => status is not ("overdue" or "failed");

    // ============================================================================ C1

    [Fact] // C1: the latest approved record is a FAIL with a future next due (or with the next due refused): the asset and the calibration list read overdue (or failed), never current or due_soon
    public async Task C1_GivenLatestApprovedFailWithFutureNextDue_WhenStatusRead_ThenOverdueNeverCurrent()
    {
        var k = await CalCtxAsync("rf1-c1");
        var asset = await InstrumentAsync(k);
        var rec = await FailRecordAsync(k, asset);
        await OkAsync(await ApproveCalAsync(k.I.Admin2, rec), "approve the fail");

        var status = await AssetStatusAsync(k, asset);
        Assert.False(NotOverdue(status), $"asset calibrationStatus after an approved fail: {status}");
        var listed = await ListStatusesAsync(k, asset);
        Assert.NotEmpty(listed);
        Assert.All(listed, s => Assert.False(NotOverdue(s), $"calibration list status after an approved fail: {s}"));
    }

    [Fact] // C1: a fail draft edited to carry a next due is refused 422 next_due_not_allowed_on_fail or stored; either way, once approved, the instrument reads overdue (or failed)
    public async Task C1_GivenFailDraftEditedWithNextDue_WhenApproved_ThenStatusOverdue()
    {
        var k = await CalCtxAsync("rf1-c1-edit");
        var asset = await InstrumentAsync(k);
        var body = CalBody(asset, k.Performer.Id, T, noNextDue: true, points: CalPoint(10.08m, 10.07m));
        var rec = Id(await RecordCalOkAsync(k.C.Admin, body));
        body["nextDue"] = Day(T.AddDays(180));
        body["rowVersion"] = (int?)(await RowAsync(fx, k.C.Org, "calibration_record", rec))["row_version"];

        var edit = await OpPutAsync(k.C.Admin, $"{Calibration}/{rec}", body);
        var text = await edit.Content.ReadAsStringAsync();
        Assert.True(edit.IsSuccessStatusCode || (int)edit.StatusCode == 422, $"edit of a fail draft with a next due: {(int)edit.StatusCode} {text}");
        if ((int)edit.StatusCode == 422) Assert.Equal("next_due_not_allowed_on_fail", (string?)JsonNode.Parse(text)?["code"]);
        await OkAsync(await ApproveCalAsync(k.I.Admin2, rec), "approve");

        var status = await AssetStatusAsync(k, asset);
        Assert.False(NotOverdue(status), $"asset calibrationStatus after an approved fail: {status}");
    }

    [Fact] // C1 sibling: the latest approved record is a PASS with next due today + 180: the asset and the list read current
    public async Task C1_Sibling_GivenLatestApprovedPass_WhenStatusRead_ThenCurrent()
    {
        var k = await CalCtxAsync("rf1-c1-pass");
        var asset = await InstrumentAsync(k);
        var rec = Id(await RecordCalOkAsync(k.C.Admin, CalBody(asset, k.Performer.Id, T, T.AddDays(180), points: CalPoint(10.01m))));
        await OkAsync(await ApproveCalAsync(k.I.Admin2, rec), "approve the pass");

        Assert.Equal("current", await AssetStatusAsync(k, asset));
        Assert.All(await ListStatusesAsync(k, asset), s => Assert.Equal("current", s));
    }

    // ============================================================================ C7

    private Task<long> CalDueNoticesAsync(Guid org) => NoticesAsync(fx, org, "calibration_due");

    [Fact] // C7: the latest approved record is a fail without next due: the PMS-22 job sends calibration_due for it (one reminder per recipient, logged for the record); a second run adds nothing
    public async Task C7_GivenLatestApprovedFailWithoutNextDue_WhenReminderJobRunsTwice_ThenOneOverdueReminderPerRecipient()
    {
        var k = await CalCtxAsync("rf1-c7");
        var asset = await InstrumentAsync(k);
        var rec = Id(await RecordCalOkAsync(k.C.Admin, CalBody(asset, k.Performer.Id, T, noNextDue: true, points: CalPoint(10.08m, 10.07m))));
        await OkAsync(await ApproveCalAsync(k.I.Admin2, rec), "approve the fail");
        const string Log = "SELECT count(*) FROM app.reminder_log WHERE item_type = 'calibration_record' AND item_id = @r";

        await R3Pm.RemindAsync(k.C.Org, RemindAt());
        var logged = await fx.CountAsync(k.C.Org, Log, ("r", rec));
        var notices = await CalDueNoticesAsync(k.C.Org);
        await R3Pm.RemindAsync(k.C.Org, RemindAt());

        Assert.True(logged >= 1, "the fail record without next due is reminded");
        Assert.True(notices >= 1, "a calibration_due notice is sent");
        Assert.Equal(0L, await fx.CountAsync(k.C.Org, """
            SELECT count(*) - count(DISTINCT (recipient_user_id, threshold)) FROM app.reminder_log WHERE item_type = 'calibration_record' AND item_id = @r
            """, ("r", rec)));
        Assert.Equal(logged, await fx.CountAsync(k.C.Org, Log, ("r", rec)));
        Assert.Equal(notices, await CalDueNoticesAsync(k.C.Org));
    }

    [Fact] // C7 sibling: an approved pass with next due in 14 days is still reminded once per recipient (logged for the record), deduped on a second run
    public async Task C7_Sibling_GivenPassDueInFourteenDays_WhenReminderJobRunsTwice_ThenReminded()
    {
        var k = await CalCtxAsync("rf1-c7-pass");
        var asset = await InstrumentAsync(k);
        var rec = Id(await RecordCalOkAsync(k.C.Admin, CalBody(asset, k.Performer.Id, T, T.AddDays(14), points: CalPoint(10.01m))));
        await OkAsync(await ApproveCalAsync(k.I.Admin2, rec), "approve the pass");
        const string Log = "SELECT count(*) FROM app.reminder_log WHERE item_type = 'calibration_record' AND item_id = @r";

        await R3Pm.RemindAsync(k.C.Org, RemindAt());
        var logged = await fx.CountAsync(k.C.Org, Log, ("r", rec));
        await R3Pm.RemindAsync(k.C.Org, RemindAt());

        Assert.True(logged >= 1, "the pass record is reminded");
        Assert.Equal(logged, await fx.CountAsync(k.C.Org, Log, ("r", rec)));
    }

    // ============================================================================ C3

    private async Task<(Ctx X, Guid Kept, Guid Removed, Guid ToRoom)> ShippedWithRemovedLineAsync(string key)
    {
        var x = await CtxAsync(fx, key);
        var kept = await PartAsync(x);
        var removed = await PartAsync(x);
        var (from, fromMain) = await StoreroomAsync(fx, x, x.SiteA);
        var (to, toMain) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, kept, fromMain, 5m, x.Each, 2m);
        await ReceiveOkAsync(x.Admin, removed, fromMain, 5m, x.Each, 2m);
        var t = await CreateTransferOkAsync(x.Admin, from, to, TransferLine(kept, fromMain, toMain, 3m), TransferLine(removed, fromMain, toMain, 2m));
        var keptLine = Items(t["lines"]).Single(l => S(l, "partId") == kept.ToString());
        await OkAsync(await OpPutAsync(x.Admin, $"{Transfers}/{Id(t)}", new Dictionary<string, object?>
        {
            ["fromStoreroomId"] = from, ["toStoreroomId"] = to, ["reference"] = "QA-TRF", ["note"] = null,
            ["lines"] = new List<Dictionary<string, object?>>
            {
                new() { ["lineId"] = Id(keptLine), ["partId"] = kept, ["fromBinId"] = fromMain, ["toBinId"] = toMain, ["quantity"] = 3m },
            },
            ["rowVersion"] = (int?)t["rowVersion"],
        }), "remove the second draft line");
        await OkAsync(await ShipAsync(x.Admin, Id(t)), "ship");
        return (x, kept, removed, to);
    }

    private async Task<decimal> AvailabilityInTransitAsync(Ctx x, Guid part)
    {
        var rows = await fx.RunAsync(x.Org, sp => sp.GetRequiredService<IPartsAvailability>().ForPartsAsync(x.SiteA, [part]));
        return rows.Where(r => r.PartId == part).Sum(r => r.InTransit);
    }

    [Fact] // C3: a draft line removed before the ship is not in transit: the part view, IPartsAvailability and the reorder suggestion of the destination read 0 in transit, so the position is not inflated
    public async Task C3_GivenRemovedDraftLine_WhenShipped_ThenRemovedPartNotInTransit()
    {
        var (x, _, removed, to) = await ShippedWithRemovedLineAsync("rf1-c3");
        await OkAsync(await StockingAsync(x.Admin, removed, to, 5m, 20m), "stocking levels at the destination");

        Assert.Equal(0m, Num(await GetPartAsync(x.Admin, removed), "inTransit"));
        Assert.Equal(0m, await AvailabilityInTransitAsync(x, removed));
        var row = (await SuggestionAsync(x.Admin, removed, to))!;
        Assert.Equal(0m, Num(row, "inTransit"));
        Assert.Equal(20m, Num(row, "suggestedBase"));
    }

    [Fact] // C3 sibling: the kept line's part is in transit with its quantity (3) in the part view and IPartsAvailability
    public async Task C3_Sibling_GivenKeptLine_WhenShipped_ThenItsQuantityInTransit()
    {
        var (x, kept, _, _) = await ShippedWithRemovedLineAsync("rf1-c3-kept");

        Assert.Equal(3m, Num(await GetPartAsync(x.Admin, kept), "inTransit"));
        Assert.Equal(3m, await AvailabilityInTransitAsync(x, kept));
    }

    // ============================================================================ C4

    private async Task<(Wo W, Guid Wo, Guid Line)> ReservedLineAsync()
    {
        var w = await WoAsync(fx, "rf1-c4");
        var (part, room, _) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, room, reserve: true);
        Assert.Equal(1L, await ActiveForLineAsync(fx, w.Org, line));
        return (w, wo, line);
    }

    [Theory] // C4: unreserve with an empty, 1-character or 600-character reason never answers 500: 200 with the manual default (the reservation released) or 422 (still active)
    [InlineData("")]
    [InlineData("x")]
    [InlineData("600")]
    public async Task C4_GivenBadReason_WhenUnreserved_ThenNever500(string reason)
    {
        var (w, wo, line) = await ReservedLineAsync();
        var code = reason == "600" ? new string('r', 600) : reason;

        var res = await LineActionAsync(w.Admin, wo, line, "unreserve", new Dictionary<string, object?> { ["reasonCode"] = code });

        Assert.True(res.StatusCode is HttpStatusCode.OK or HttpStatusCode.UnprocessableEntity, $"unreserve with a {code.Length}-character reason: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        if (res.StatusCode == HttpStatusCode.OK)
        {
            var r = Assert.Single(await ReservationsAsync(fx, w.Org, line));
            Assert.Equal("released|manual", S(r, "state") + "|" + S(r, "released_reason"));
        }
        else
        {
            Assert.Equal(1L, await ActiveForLineAsync(fx, w.Org, line));
        }
    }

    [Fact] // C4 sibling: unreserve with the normal reason code "manual" releases the reservation (200)
    public async Task C4_Sibling_GivenNormalReason_WhenUnreserved_ThenReleased()
    {
        var (w, wo, line) = await ReservedLineAsync();

        await OkAsync(await LineActionAsync(w.Admin, wo, line, "unreserve", new Dictionary<string, object?> { ["reasonCode"] = ReservationReasons.Manual }), "unreserve");

        Assert.Equal("released|manual", string.Join("|", (await ReservationsAsync(fx, w.Org, line)).Select(r => S(r, "state") + "|" + S(r, "released_reason"))));
    }

    // ============================================================================ C5

    private async Task<(R2Pm.Ctx C, Ctx I, Chain Po, U Receiver)> ShelfLifePoAsync(string key, decimal quantity)
    {
        var c = await R3Pm.CtxAsync(fx, key);
        var inv = await ForWoAsync(fx, c.X);
        var part = Id(await PartOkAsync(inv.Admin, PartBody(inv.Each, shelfLifeDays: 30)));
        var store = await StoreroomAsync(fx, inv, c.Site);
        var po = await PoChainAsync(fx, inv, quantity, 5m, part, store);
        return (c, inv, po, await ReceiverAsync(fx, inv));
    }

    private static Dictionary<string, object?> Dated(Dictionary<string, object?> line, DateOnly expires)
    {
        line["expiresOn"] = Day(expires);
        return line;
    }

    private Task<string[]> ReceiveRowsAsync(Guid org, Guid part) =>
        fx.AsAppAsync(org, async cn => (await Sql.RowsAsync(cn,
            "SELECT quantity_base::text || '|' || coalesce(expires_on::text, '') FROM app.stock_transaction WHERE part_id = @p AND kind = 'receive' ORDER BY recorded_at", ("p", part))).ToArray());

    [Fact] // C5: 2 of 2 received at 5.25 (price beyond tolerance) with an expiry date is held whole; approving the hold posts the receive row with that expires_on, and the PMS-22 job sends stock_expiring for the lot (deduped)
    public async Task C5_GivenHeldLineWithExpiry_WhenApproved_ThenLedgerRowCarriesExpiryAndLotReminded()
    {
        var (c, inv, po, receiver) = await ShelfLifePoAsync("rf1-c5", 2m);
        var expires = T.AddDays(5);
        await OkAsync(await PoReceiveAsync(receiver.Client, po.Po, null, Dated(RcvLine(po.PoLine, 2m, po.Main, 5.25m), expires)), "receive at 5.25 with expiry");
        var held = Assert.Single(await ReceiptLinesAsync(fx, c.Org, po.Po));
        Assert.Equal("held", S(held, "state"));
        Assert.Empty(await ReceiveRowsAsync(c.Org, po.Part));

        await OkAsync(await ApproveHeldAsync(inv.Admin2, Id(held)), "approve the hold");

        Assert.Equal([$"2.0000|{Day(expires)}"], await ReceiveRowsAsync(c.Org, po.Part));
        await R3Pm.RemindAsync(c.Org, RemindAt());
        var first = await NoticesAsync(fx, c.Org, "stock_expiring");
        await R3Pm.RemindAsync(c.Org, RemindAt());
        Assert.True(first >= 1, "the approved lot is reminded");
        Assert.Equal(first, await NoticesAsync(fx, c.Org, "stock_expiring"));
    }

    [Fact] // C5 (over-receipt): 3 received on a line of 2 with an expiry date: the accepted 2 and, after approval, the held excess 1 both post receive rows with the expiry date
    public async Task C5_GivenOverReceiptWithExpiry_WhenExcessApproved_ThenBothRowsCarryExpiry()
    {
        var (c, inv, po, receiver) = await ShelfLifePoAsync("rf1-c5-over", 2m);
        var expires = T.AddDays(40);
        await OkAsync(await PoReceiveAsync(receiver.Client, po.Po, null, Dated(RcvLine(po.PoLine, 3m, po.Main), expires)), "receive 3 of 2 with expiry");
        var held = (await ReceiptLinesAsync(fx, c.Org, po.Po)).Single(l => S(l, "state") == "held");

        await OkAsync(await ApproveHeldAsync(inv.Admin2, Id(held)), "approve the excess");

        Assert.Equal([$"2.0000|{Day(expires)}", $"1.0000|{Day(expires)}"], await ReceiveRowsAsync(c.Org, po.Part));
    }

    [Fact] // C5 sibling: a receipt within tolerance with an expiry date posts its receive row with that expires_on at once
    public async Task C5_Sibling_GivenAcceptedReceiptWithExpiry_WhenReceived_ThenRowCarriesExpiry()
    {
        var (c, _, po, receiver) = await ShelfLifePoAsync("rf1-c5-ok", 2m);
        var expires = T.AddDays(40);

        await OkAsync(await PoReceiveAsync(receiver.Client, po.Po, null, Dated(RcvLine(po.PoLine, 2m, po.Main), expires)), "receive 2 with expiry");

        Assert.Equal([$"2.0000|{Day(expires)}"], await ReceiveRowsAsync(c.Org, po.Part));
    }

    // ============================================================================ C6

    private Task<string> ReturnRowAsync(Guid org, Guid part) =>
        fx.AsAppAsync(org, cn => Sql.ScalarAsync<string>(cn, "SELECT quantity_base::text || '|' || unit_cost_usd::text FROM app.stock_transaction WHERE part_id = @p AND kind = 'return'", ("p", part)));

    [Fact] // C6: issued 1 at 10.00 then 1 at 20.00 (a receipt at 20 moves the average between the issues), returned 1: the return row is costed 15.0000, the line cost is 15.00 and the moving average is 15.0000
    public async Task C6_GivenTwoIssuesAtDifferentCosts_WhenOneReturned_ThenCreditAtWeightedAverage()
    {
        var w = await WoAsync(fx, "rf1-c6");
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 1m, cost: 10m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, room);
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 1m), "issue 1 at 10");
        await ReceiveOkAsync(w.Admin, part, main, 1m, w.I.Each, 20m);
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 1m), "issue 1 at 20");

        await OkAsync(await ReturnAsync(w.Admin, wo, line, ReturnBody(1m, "restock", main)), "return 1");

        Assert.Equal("1.0000|15.0000", await ReturnRowAsync(w.Org, part));
        Assert.Equal(15.00m, Dec(await LineRowAsync(fx, w.Org, line), "line_cost_usd"));
        Assert.Equal(15.0000m, await AverageCostAsync(fx, w.Org, part));
    }

    [Fact] // C6 sibling: issued 2 at a single cost (10.00), returned 1: the credit is 10.0000, the line cost 10.00, the moving average 10.0000
    public async Task C6_Sibling_GivenOneIssueCost_WhenOneReturned_ThenCreditAtThatCost()
    {
        var w = await WoAsync(fx, "rf1-c6-single");
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 2m, cost: 10m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, room);
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 2m), "issue 2 at 10");

        await OkAsync(await ReturnAsync(w.Admin, wo, line, ReturnBody(1m, "restock", main)), "return 1");

        Assert.Equal("1.0000|10.0000", await ReturnRowAsync(w.Org, part));
        Assert.Equal(10.00m, Dec(await LineRowAsync(fx, w.Org, line), "line_cost_usd"));
        Assert.Equal(10.0000m, await AverageCostAsync(fx, w.Org, part));
    }

    // ============================================================================ S1

    private static readonly HashSet<string> PriceKeys = new(StringComparer.Ordinal)
    {
        "unitPriceUsd", "amountUsd", "totalUsd", "approvedTotalUsd", "priceUsd", "estimatedUnitPriceUsd", "estimatedTotalUsd",
    };

    /// <summary>Every property of the JSON (recursive) named like a price (the list above or any key ending in Usd) that carries a non-null value.</summary>
    private static List<string> PriceValues(JsonNode? node, string path = "$")
    {
        var found = new List<string>();
        switch (node)
        {
            case JsonObject o:
                foreach (var (key, value) in o)
                {
                    if ((PriceKeys.Contains(key) || key.EndsWith("Usd", StringComparison.Ordinal)) && value is not null) found.Add($"{path}.{key}={value.ToJsonString()}");
                    found.AddRange(PriceValues(value, $"{path}.{key}"));
                }

                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++) found.AddRange(PriceValues(a[i], $"{path}[{i}]"));
                break;
        }

        return found;
    }

    private const decimal Price = 5.4321m;

    private async Task<(Ctx X, Chain Po, Guid Receipt, U Viewer)> RevisedAsync(string key)
    {
        var x = await CtxAsync(fx, key);
        var po = await PoChainAsync(fx, x, 10m, Price);
        await OkAsync(await RevisePoAsync(x.Admin, po.Po, po.PoLine, 9m), "revise 10 to 9");
        var receiver = await ReceiverAsync(fx, x);
        var receipt = Id(await OkAsync(await PoReceiveAsync(receiver.Client, po.Po, null, RcvLine(po.PoLine, 4m, po.Main)), "receive 4"));
        var viewer = await x.RoleUserAsync(fx, "rf1s1view", "purchasing.view", "inventory.view");
        return (x, po, receipt, viewer);
    }

    private static void NoPrice(JsonNode? node, string what)
    {
        var hits = PriceValues(node);
        Assert.True(hits.Count == 0, $"{what}: price-bearing values for a purchasing.view-only user: " + string.Join("; ", hits));
        var text = node?.ToJsonString() ?? string.Empty;
        Assert.DoesNotContain("5.4321", text, StringComparison.Ordinal);
        Assert.DoesNotContain("unit_price", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("amount_usd", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // S1 (K250 / CSE-R5-12): a purchasing.view-only user (no order, no approve, not the requester) reads a REVISED order with no price-bearing value anywhere, revisions included
    public async Task S1_GivenViewOnlyUser_WhenRevisedOrderRead_ThenNoPriceAnywhere()
    {
        var (_, po, _, viewer) = await RevisedAsync("rf1-s1");

        var view = await PoViewAsync(viewer.Client, po.Po);

        Assert.NotEmpty(Items(view["revisions"]));
        NoPrice(view, "GET purchase order");
    }

    [Fact] // S1: the same view-only user reads the receipt, the order's receipts and the requisition with no price-bearing value
    public async Task S1_GivenViewOnlyUser_WhenReceiptAndRequisitionRead_ThenNoPriceAnywhere()
    {
        var (_, po, receipt, viewer) = await RevisedAsync("rf1-s1-rcv");

        NoPrice(await StatusAsync(await viewer.Client.GetAsync($"{Receipts}/{receipt}"), HttpStatusCode.OK, "GET receipt"), "GET receipt");
        NoPrice(JsonNode.Parse(await (await viewer.Client.GetAsync($"{Receipts}?orderId={po.Po}")).Content.ReadAsStringAsync()), "GET order receipts");
        NoPrice(await ReqViewAsync(viewer.Client, po.Req), "GET requisition");
    }

    [Fact] // S1 sibling: a purchasing.order holder (the administrator) sees the revision totals and the line price
    public async Task S1_Sibling_GivenOrderHolder_WhenRevisedOrderRead_ThenRevisionTotalsShown()
    {
        var (x, po, _, _) = await RevisedAsync("rf1-s1-order");

        var view = await PoViewAsync(x.Admin, po.Po);

        var revision = Items(view["revisions"]).First();
        Assert.NotNull(Num(revision, "totalAfterUsd"));
        Assert.NotNull(Num(revision, "totalBeforeUsd"));
        Assert.Contains("5.4321", view.ToJsonString(), StringComparison.Ordinal);
    }
}
