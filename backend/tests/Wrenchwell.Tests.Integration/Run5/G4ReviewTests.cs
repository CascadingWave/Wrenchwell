using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Gate 4 self-close code review (82af6db...b1af7e5), fixer F1: reservation remainders of partly issued lines end on close, cancel and full
/// return (R1, audited); a substitute carries the line quantity over exactly into its own base unit (R2); release audits keep the state
/// before the release (R3); the project roll-up applies the same parts-cost cutover as the order cost (R4); an issue from a storeroom other
/// than the line's reservation storeroom is refused (R5); readiness aggregates the need per part (R6); the reserved-for-other-orders guard
/// counts active bins only and also guards override posts (R7); a PM keeps an unchanged line to a part retired since (R8). Each test fails on
/// the code before the fix and passes after it; every test owns its organization (key).
/// </summary>
public sealed class G4ReviewTests(TestDatabase fx)
{
    private const string PartLineReleased = "workorders.partline.released";

    // ------------------------------------------------------------------------------------------- R1 remainders

    [Fact] // R1: a line of 3 reserved, 1 issued: closing the order ends the remainder of 2 (released, audited); nothing stays held
    public async Task R1_GivenPartlyIssuedLine_WhenOrderClosed_ThenRemainderReleased()
    {
        var w = await WoAsync(fx, "g4r-close");
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        Guid line = default;
        var seq = 0L;
        await ClosedOrderAsync(fx, w, async o =>
        {
            line = await CatalogueLineAsync(w.Admin, o, part, 3m, room, reserve: true);
            await OkAsync(await IssueAsync(w.Admin, o, line, main, 1m), "issue 1 of 3");
            Assert.Equal(2m, await HeldAsync(fx, w.Org, part, room));
            seq = await MaxSeqAsync(fx, w.Org);
        });

        Assert.Equal(0L, await ActiveForLineAsync(fx, w.Org, line));
        Assert.Equal(0m, await HeldAsync(fx, w.Org, part, room));
        Assert.True(await AuditSinceAsync(fx, w.Org, ReservationReleased, seq) >= 1, "the remainder's release is audited");
    }

    [Fact] // R1: the same line on a cancelled order: the remainder ends with the cancel
    public async Task R1_GivenPartlyIssuedLine_WhenOrderCancelled_ThenRemainderReleased()
    {
        var w = await WoAsync(fx, "g4r-cancel");
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 3m, room, reserve: true);
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 1m), "issue 1 of 3");

        await CancelOrderAsync(fx, w, wo);

        Assert.Equal(0L, await ActiveForLineAsync(fx, w.Org, line));
        Assert.Equal(0m, await HeldAsync(fx, w.Org, part, room));
    }

    [Fact] // R1: the line's issued unit is fully returned (state returned): its remainder ends too
    public async Task R1_GivenPartlyIssuedLine_WhenFullyReturned_ThenRemainderReleased()
    {
        var w = await WoAsync(fx, "g4r-return");
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 3m, room, reserve: true);
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 1m), "issue 1 of 3");

        await OkAsync(await ReturnAsync(w.Admin, wo, line, ReturnBody(1m, "restock", main)), "return the 1");

        Assert.Equal("returned", S(await LineRowAsync(fx, w.Org, line), "state"));
        Assert.Equal(0L, await ActiveForLineAsync(fx, w.Org, line));
        Assert.Equal(0m, await HeldAsync(fx, w.Org, part, room));
    }

    // ------------------------------------------------------------------------------------------- R3 before state

    [Fact] // R3: cancelling an order with a Reserved line audits the release with the state BEFORE it (reserved), not the state the release left (planned)
    public async Task R3_GivenReservedLine_WhenOrderCancelled_ThenReleaseAuditKeepsReservedBefore()
    {
        var w = await WoAsync(fx, "g4r-before");
        var (part, room, _) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var wo = await OrderAsync(fx, w);
        await CatalogueLineAsync(w.Admin, wo, part, 2m, room, reserve: true);
        var seq = await MaxSeqAsync(fx, w.Org);

        await CancelOrderAsync(fx, w, wo);

        var old = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT old_value->>'state' FROM audit.audit_event WHERE action = @a AND seq > @s ORDER BY seq LIMIT 1", ("a", PartLineReleased), ("s", seq)));
        Assert.Equal("reserved", old);
    }

    // ------------------------------------------------------------------------------------------- R2 substitute quantity

    [Fact] // R2: a line of 2 cases (12 each) substituted by an each-based alternate becomes 24 each; an alternate whose base unit has no conversion is refused 422 and the line is unchanged
    public async Task R2_GivenCaseLine_WhenSubstituted_ThenQuantityConvertedExactly()
    {
        var w = await WoAsync(fx, "g4r-subst");
        var (a, room, _) = await StockedAsync(fx, w.I, w.I.SiteA, 30m);
        Assert.True((await ConversionAsync(w.Admin, a, w.I.Case, 12m)).IsSuccessStatusCode, "case of 12");
        var b = await PartAsync(w.I);
        var pound = await PartAsync(w.I, w.I.Lb);
        await OkAsync(await AddAlternateAsync(w.Admin, a, b), "alternate b");
        await OkAsync(await AddAlternateAsync(w.Admin, a, pound), "alternate by weight");
        var wo = await OrderAsync(fx, w);
        var line = Id(await StatusAsync(await AddLineAsync(w.Admin, wo, LineBody(a, 2m, room, unit: w.I.Case)), HttpStatusCode.Created, "2 cases"));

        var refused = await SubstituteAsync(w.Admin, wo, line, pound, "Weighed bulk instead (QA)");
        Assert.Equal(422, (int)refused.StatusCode);
        Assert.Equal(a.ToString(), S(await LineRowAsync(fx, w.Org, line), "part_id"));

        await OkAsync(await SubstituteAsync(w.Admin, wo, line, b, "Single units in stock (QA)"), "substitute b");

        var row = await LineRowAsync(fx, w.Org, line);
        Assert.Equal(b.ToString(), S(row, "part_id"));
        Assert.Equal(24m, decimal.Parse(S(row, "quantity")!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(w.I.Each.ToString(), S(row, "unit_id"));
    }

    // ------------------------------------------------------------------------------------------- R5 reservation storeroom

    [Fact] // R5: a line reserved in storeroom A answers 409 reserved_in_other_storeroom on an issue from storeroom B (nothing moves); the issue from A goes through
    public async Task R5_GivenReservationInA_WhenIssuedFromB_Then409AndFromAOk()
    {
        var w = await WoAsync(fx, "g4r-room");
        var (part, roomA, mainA) = await StockedAsync(fx, w.I, w.I.SiteA, 3m);
        var (_, mainB) = await StoreroomAsync(fx, w.I, w.I.SiteA);
        await ReceiveOkAsync(w.Admin, part, mainB, 3m, w.I.Each, 2.5m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, roomA, reserve: true);

        await RefusedAsync(await IssueAsync(w.Admin, wo, line, mainB, 2m), 409, "reserved_in_other_storeroom", "issue from B");

        Assert.Equal(3m, await OnHandAsync(fx, w.Org, part, mainB));
        await OkAsync(await IssueAsync(w.Admin, wo, line, mainA, 2m), "issue from A");
        Assert.Equal(1m, await OnHandAsync(fx, w.Org, part, mainA));
        Assert.Equal(0m, await HeldAsync(fx, w.Org, part, roomA));
    }

    // ------------------------------------------------------------------------------------------- R6 readiness

    [Fact] // R6: two unreserved lines of 3 of one part with 4 available: each fits alone, not together: parts readiness is not_ok
    public async Task R6_GivenTwoLinesOfOnePart_WhenTogetherShort_ThenReadinessNotOk()
    {
        var w = await WoAsync(fx, "g4r-ready");
        var (part, room, _) = await StockedAsync(fx, w.I, w.I.SiteA, 4m);
        var wo = await OrderAsync(fx, w);
        await CatalogueLineAsync(w.Admin, wo, part, 3m, room);
        await CatalogueLineAsync(w.Admin, wo, part, 3m, room);

        var readiness = await fx.RunAsync(w.Org, sp => sp.GetRequiredService<IPartsAvailability>().ReadinessAsync([wo]));

        Assert.Equal("not_ok", readiness[wo].State);
    }

    // ------------------------------------------------------------------------------------------- R7 guard

    [Fact] // R7: stock in a CLOSED bin does not count for the reserved-for-other-orders guard: another order holds 2 of the 2 usable units, so issuing 2 is refused
    public async Task R7_GivenStockInClosedBin_WhenOthersReservationsCovered_ThenRefused()
    {
        var w = await WoAsync(fx, "g4r-closed-bin");
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 2m);
        var spare = await BinAsync(w.I, room);
        await ReceiveOkAsync(w.Admin, part, spare, 3m, w.I.Each, 2.5m);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.stock_location SET status = 'closed', closed_at = now(), closed_by = created_by, closed_reason = 'QA closed' WHERE id = @b",
            ("b", spare));
        var holder = await OrderAsync(fx, w, title: "Holds the stock (QA)");
        await CatalogueLineAsync(w.Admin, holder, part, 2m, room, reserve: true);
        Assert.Equal(2m, await HeldAsync(fx, w.Org, part, room));
        var other = await OrderAsync(fx, w, title: "Wants the stock (QA)");
        var line = await CatalogueLineAsync(w.Admin, other, part, 2m, room);

        await RefusedAsync(await IssueAsync(w.Admin, other, line, main, 2m), 409, "reserved_for_other_orders", "issue the reserved units");

        Assert.Equal(2m, await OnHandAsync(fx, w.Org, part, main));
    }

    [Fact] // R7: an override post never takes other orders' reservations: with negative stock allowed, an override issue of 3 against 2 units reserved for another order is refused
    public async Task R7_GivenOverride_WhenOthersReservationsWouldBeTaken_ThenRefused()
    {
        var w = await WoAsync(fx, "g4r-override");
        var settings = Inv.Api + "/inventory/settings";
        var draft = Guid.Parse(S(await StatusAsync(await w.Admin.PutAsync(settings, new { allowNegativeStock = true, reason = "Overrides allowed (QA)" }),
            HttpStatusCode.Accepted, "draft"), "draftId")!);
        await OkAsync(await w.I.Admin2.PostAsync($"{settings}/drafts/{draft}/approve", null), "approve");
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 2m);
        var holder = await OrderAsync(fx, w, title: "Holds the stock (QA)");
        await CatalogueLineAsync(w.Admin, holder, part, 2m, room, reserve: true);
        var other = await OrderAsync(fx, w, title: "Wants more (QA)");
        var line = await CatalogueLineAsync(w.Admin, other, part, 3m, room);

        var res = await LineActionAsync(w.Admin, other, line, "issue", IssueBody(main, 3m, overrideReason: "Urgent breakdown (QA)", withOverride: true));

        await RefusedAsync(res, 409, "reserved_for_other_orders", "override issue over another order's reservation");
        Assert.Equal(2m, await OnHandAsync(fx, w.Org, part, main));
    }

    // ------------------------------------------------------------------------------------------- R4 roll-up cutover

    [Fact] // R4: before the parts-cost cutover (an organization version of inventory.costing in the future) the order cost and the project roll-up agree: parts not available
    public async Task R4_GivenFutureCutover_WhenProjectRollupRead_ThenPartsNotAvailableLikeOrderCost()
    {
        var c = await R8.CtxAsync(fx, "g4r-rollup");
        var w = new Wo(await ForWoAsync(fx, c.X), c.X);
        var p = await R8.ProjectAsync(c);
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 4m, cost: 10m);
        var wo = await OrderAsync(fx, w);
        await R8.LinkOkAsync(w.Admin, p, wo);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, room);
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 2m), "issue 2 at 10");
        var admin = w.X.O.Org.AdminId;
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO rules.rule_set (org_id, id, name, version, source_citation, effective_from, status, approved_by, approved_at, created_by, updated_by)
            VALUES (@o, uuidv7(), 'inventory.costing', 99, 'QA: cutover not reached', DATE '2020-01-01', 'approved', @a, now(), @a, @a)
            """, ("o", w.Org), ("a", admin));
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO rules.rule_value (org_id, id, rule_set_id, rule_key, value_kind, value_text, effective_from, created_by, updated_by)
            SELECT @o, uuidv7(), id, 'parts_cost_cutover', 'text', '2099-01-01T00:00:00Z', DATE '2020-01-01', @a, @a
            FROM rules.rule_set WHERE org_id = @o AND name = 'inventory.costing' AND version = 99
            """, ("o", w.Org), ("a", admin));

        var cost = await StatusAsync(await w.Admin.GetAsync($"{WorkOrders}/{wo}/cost"), HttpStatusCode.OK, "order cost");
        var rollup = await R8.RollupOkAsync(c.Admin, p);

        Assert.False((bool?)cost["partsIncluded"] ?? false, "the order cost leaves parts out before the cutover");
        // the roll-up sums the KNOWN orders' parts (WOM-62-R5): this order's 20.00 is not known before the cutover, so 0 with one order not available
        Assert.Equal(0m, R8.Num(rollup, "partsCost", "partsCostUsd"));
        Assert.Equal(1m, R8.Num(rollup, "partsNotAvailableCount"));
        Assert.Contains("not available for 1 order", ((string?)rollup["partsNote"] ?? string.Empty).ToLowerInvariant(), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------- R8 PM part lines

    [Fact] // R8: a PM line naming a part retired after it was saved is kept on an unchanged save; a NEW line naming the retired part is still refused
    public async Task R8_GivenLineToPartRetiredSince_WhenPmSavedUnchanged_ThenAcceptedAndNewLineRefused()
    {
        var c = await R3Pm.CtxAsync(fx, "g4r-pm-retired");
        var inv = await ForWoAsync(fx, c.X);
        var part = await PartAsync(inv);
        var code = await UnitCodeAsync(c.Admin, inv.Each);
        var body = R3Pm.Body(c, await R3Pm.NewAssetAsync(c), R2Pm.Monthly(R3Pm.TodayIn(R1b.Chicago).AddDays(20)), lead: 7);
        body["partLines"] = new List<Dictionary<string, object?>>
        {
            new() { ["id"] = null, ["itemCode"] = null, ["description"] = "Drive belt B-88 (synthetic)", ["quantity"] = 2m, ["unit"] = code, ["partId"] = part },
        };
        var pm = R1b.Id(await R2Pm.CreateOkAsync(c.Admin, body));
        await OkAsync(await TransitionAsync(c.Admin, part, "retire"), "retire the part");

        // the saved lines are sent back as they are (ids and part included), so the save re-validates them
        static List<Dictionary<string, object?>> SavedLines(JsonObject view) => R1b.Items(view, "partLines").Select(l => new Dictionary<string, object?>
        {
            ["id"] = l["id"]?.DeepClone(), ["itemCode"] = l["itemCode"]?.DeepClone(), ["description"] = l["description"]?.DeepClone(), ["quantity"] = l["quantity"]?.DeepClone(),
            ["unit"] = l["unit"]?.DeepClone(), ["partId"] = l["partId"]?.DeepClone(),
        }).ToList();
        var saved = SavedLines(await R2Pm.ViewAsync(c.Admin, pm));
        Assert.Single(saved);
        var kept = await R2Pm.EditAsync(c.Admin, pm, i => { i["description"] = "Unchanged lines, new wording (QA)"; i["partLines"] = saved; });
        Assert.True(kept.IsSuccessStatusCode, $"an unchanged line to a retired part is kept: {(int)kept.StatusCode} {await kept.Content.ReadAsStringAsync()}");

        var more = SavedLines(await R2Pm.ViewAsync(c.Admin, pm));
        more.Add(new Dictionary<string, object?> { ["id"] = null, ["itemCode"] = null, ["description"] = "Second belt (synthetic)", ["quantity"] = 1m, ["unit"] = code, ["partId"] = part });
        var added = await R2Pm.EditAsync(c.Admin, pm, i => i["partLines"] = more);
        Assert.True((int)added.StatusCode is 409 or 422, $"a new line to the retired part is refused: {(int)added.StatusCode}");
    }
}
