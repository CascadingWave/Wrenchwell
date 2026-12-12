using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 R1a, CO-R7-9 (CSE-R6-13 a,b; CSE-R5-27 amount half; rulings register row CO-R7-9; RS11, D24), red first:
/// (a) a held receipt line's approval level applies the purchasing.approval rows of category "any" AND of the PO line's category (through
///     purchase_order_line.requisition_line_id to requisition_line.category_id; a row matches by the category id string or its code, the
///     RequiredLevelAsync matcher); (b) the amount tested is max(this line's value, the summed open HELD value of the same PO line), computed
///     under the order lock; a group with an unknown price needs administer; a decline is not level-gated; the receipt view shows the same
///     level the decision uses. Each test owns its organization (Inv.CtxAsync key); rule rows are the organization's own next version
///     (Inv.OrgRulesAsync, the Run 6 R1/R4 way). Setup the product forbids (a category on a requisition line after approval, a held direct
///     purchase line, an unknown price) is done as the superuser with triggers off (setup only). Synthetic data only.
/// </summary>
public sealed class HeldValueBandTests(TestDatabase fx)
{
    private static Dictionary<string, object?> Row(string category, decimal over, string level) =>
        new() { ["category"] = category, ["over_amount_usd"] = over, ["required_level"] = level };

    private Task BandsAsync(Ctx x, params Dictionary<string, object?>[] rows) =>
        OrgRulesAsync(fx, x, "purchasing.approval", ("rows", rows.Cast<object>().ToArray()), ("approval_always_required", true), ("split_window_hours", 24));

    private static Task<U> ApproveOnlyAsync(TestDatabase fx, Ctx x, string key = "r7h-approver") =>
        x.RoleUserAsync(fx, key, "purchasing.view", "purchasing.approve", "inventory.view");

    private static Task<U> AdministerAsync(TestDatabase fx, Ctx x, string key = "r7h-padmin") =>
        x.RoleUserAsync(fx, key, "purchasing.view", "purchasing.approve", "purchasing.administer", "inventory.view");

    /// <summary>A new value of one of the organization's configuration lists (an inventory list when there is one) with a unique code: the "Safety" category.</summary>
    private async Task<(Guid Id, string Code)> CategoryAsync(Ctx x)
    {
        var id = Guid.CreateVersion7();
        var code = "qa_safety_" + Guid.NewGuid().ToString("N")[..8];
        var n = await fx.SuperExecAsync("""
            INSERT INTO app.config_list_value (org_id, id, list_id, code, label, created_by, updated_by)
            SELECT @o, @id, l.id, @code, 'Safety (QA synthetic)', @a, @a FROM app.config_list l WHERE l.org_id = @o
            ORDER BY (l.owning_area = 'inventory') DESC, l.id LIMIT 1
            """, ("o", x.Org), ("id", id), ("code", code), ("a", x.O.Org.AdminId));
        Assert.Equal(1, n);
        return (id, code);
    }

    /// <summary>Setup: the requisition line(s) of <paramref name="req"/> carry <paramref name="category"/> (the PO line category, via requisition_line_id).</summary>
    private Task<int> CategoriseAsync(Ctx x, Guid req, Guid category) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.requisition_line SET category_id = @c WHERE org_id = @o AND requisition_id = @r", ("c", category), ("o", x.Org), ("r", req));

    /// <summary>
    /// A sent PO of one line (<paramref name="perLine"/> x <paramref name="lines"/> units ordered at 95.0000) and ONE receipt holding
    /// <paramref name="lines"/> price-variance lines of <paramref name="perLine"/> units at 100.0000 each (so each line is worth perLine x 100 USD).
    /// </summary>
    private async Task<(Chain Chain, Guid[] Lines, Guid Receipt, U Receiver)> HeldGroupAsync(Ctx x, int lines, decimal perLine, string receiverKey = "r7h-receiver")
    {
        var chain = await PoChainAsync(fx, x, perLine * lines, 95m);
        var receiver = await ReceiverAsync(fx, x, receiverKey);
        var body = Enumerable.Range(0, lines).Select(_ => RcvLine(chain.PoLine, perLine, chain.Main, 100m)).ToArray();
        await OkAsync(await PoReceiveAsync(receiver.Client, chain.Po, null, body), $"receive {lines} held lines");
        var rows = await ReceiptLinesAsync(fx, x.Org, chain.Po);
        Assert.Equal(lines, rows.Length);
        Assert.All(rows, r => Assert.Equal("held", S(r, "state")));
        return (chain, [.. rows.Select(Id)], Guid.Parse(S(rows[0], "po_receipt_id")!), receiver);
    }

    private Task<string?> StateAsync(Ctx x, Guid line) => RowAsync(fx, x.Org, "po_receipt_line", line).ContinueWith(t => S(t.Result, "state"));

    // ================================================================================================ AC1 (a) category row governs a held line

    [Fact] // CO-R7-9-AC1: rows {Safety code, over 100, administer} and {any, over 5000, administer}; a PO line whose requisition line is Safety; a held line of 300.00 USD: approve-only is 403 needs_administer (line stays held), a purchasing administrator approves it
    public async Task CO_R7_9_AC1_GivenCategoryRowOverHeldValue_WhenApproveOnlyApproves_Then403AndAdministerApproves()
    {
        var x = await CtxAsync(fx, "r7-held-ac1");
        var (cat, code) = await CategoryAsync(x);
        await BandsAsync(x, Row(code, 100m, "administer"), Row("any", 5000m, "administer"));
        var (chain, lines, _, _) = await HeldGroupAsync(x, 1, 3m);
        await CategoriseAsync(x, chain.Req, cat);
        var a = await ApproveOnlyAsync(fx, x);
        var b = await AdministerAsync(fx, x);

        await R3Fix.RefusedCodeAsync(await ApproveHeldAsync(a.Client, lines[0]), 403, "needs_administer", "approve-only on a 300.00 USD held line of a Safety PO line (Safety row over 100)");
        Assert.Equal("held", await StateAsync(x, lines[0]));

        await OkAsync(await ApproveHeldAsync(b.Client, lines[0]), "purchasing administrator approves");
        Assert.Equal("accepted", await StateAsync(x, lines[0]));
    }

    [Fact] // CO-R7-9-AC1 sibling: the category row matches by the category ID string too (the RequiredLevelAsync matcher), and a PO line of ANOTHER category (none) is governed by "any" only: approve-only approves the uncategorised 300.00 USD line
    public async Task CO_R7_9_AC1_GivenCategoryRowById_WhenOtherCategoryLineApproved_ThenOnlyAnyRowApplies()
    {
        var x = await CtxAsync(fx, "r7-held-ac1b");
        var (cat, _) = await CategoryAsync(x);
        await BandsAsync(x, Row(cat.ToString(), 100m, "administer"), Row("any", 5000m, "administer"));
        var (safety, safetyLines, _, _) = await HeldGroupAsync(x, 1, 3m);
        await CategoriseAsync(x, safety.Req, cat);
        var (_, plainLines, _, _) = await HeldGroupAsync(x, 1, 3m);
        var a = await ApproveOnlyAsync(fx, x);

        await R3Fix.RefusedCodeAsync(await ApproveHeldAsync(a.Client, safetyLines[0]), 403, "needs_administer", "approve-only on a Safety line (row keyed by the category id)");
        await OkAsync(await ApproveHeldAsync(a.Client, plainLines[0]), "approve-only on an uncategorised 300.00 USD line (only the any row over 5000 applies)");
        Assert.Equal("accepted", await StateAsync(x, plainLines[0]));
    }

    // ================================================================================================ AC2 (b) open held value is summed

    [Fact] // CO-R7-9-AC2: an any row over 1000 needs administer; three held lines of 400.00 USD on ONE PO line (open held 1200): approve-only approving the first is 403 needs_administer; after one line is declined (open held 800) the same user approves
    public async Task CO_R7_9_AC2_GivenThreeHeldLinesSummingOverBand_WhenApproveOnlyApproves_Then403UntilOneDeclined()
    {
        var x = await CtxAsync(fx, "r7-held-ac2");
        await BandsAsync(x, Row("any", 1000m, "administer"));
        var (_, lines, _, _) = await HeldGroupAsync(x, 3, 4m);
        var a = await ApproveOnlyAsync(fx, x);

        await R3Fix.RefusedCodeAsync(await ApproveHeldAsync(a.Client, lines[0]), 403, "needs_administer", "approve-only, open held value 1200.00 USD on the PO line");
        Assert.Equal("held", await StateAsync(x, lines[0]));

        await OkAsync(await DeclineHeldAsync(a.Client, lines[2]), "decline one line (not level-gated)");
        Assert.Equal("returned", await StateAsync(x, lines[2]));

        await OkAsync(await ApproveHeldAsync(a.Client, lines[0]), "approve-only, open held value now 800.00 USD");
        Assert.Equal("accepted", await StateAsync(x, lines[0]));
    }

    [Fact] // CO-R7-9-AC2 sibling (ruling: only lines currently Held count): accepted lines of the same PO line do not count; after the administrator accepts two of three 400.00 lines the remaining one (400) is approved by approve-only
    public async Task CO_R7_9_AC2_GivenAcceptedSiblings_WhenLastHeldLineApproved_ThenOnlyHeldLinesCount()
    {
        var x = await CtxAsync(fx, "r7-held-ac2b");
        await BandsAsync(x, Row("any", 1000m, "administer"));
        var (_, lines, _, _) = await HeldGroupAsync(x, 3, 4m);
        var a = await ApproveOnlyAsync(fx, x);
        var b = await AdministerAsync(fx, x);

        await OkAsync(await ApproveHeldAsync(b.Client, lines[0]), "administrator accepts line 1");
        await OkAsync(await ApproveHeldAsync(b.Client, lines[1]), "administrator accepts line 2");

        await OkAsync(await ApproveHeldAsync(a.Client, lines[2]), "approve-only on the last held 400.00 USD line (accepted siblings do not count)");
        Assert.Equal("accepted", await StateAsync(x, lines[2]));
    }

    // ================================================================================================ AC3 (b) concurrency, under the order lock

    [Fact] // CO-R7-9-AC3: two held lines of 600.00 USD on one PO line, band over 1000 needs administer; two approve-only users approve one line each at the same moment (Task.WhenAll), 10 times: neither ever succeeds (both 403 needs_administer), both lines stay held
    public async Task CO_R7_9_AC3_GivenTwoHeldLinesSummingOverBand_WhenTwoApproveOnlyUsersDecideConcurrently_ThenNeitherSucceeds()
    {
        var x = await CtxAsync(fx, "r7-held-ac3");
        await BandsAsync(x, Row("any", 1000m, "administer"));
        var a1 = await ApproveOnlyAsync(fx, x, "r7h-approver1");
        var a2 = await ApproveOnlyAsync(fx, x, "r7h-approver2");

        for (var round = 1; round <= 10; round++)
        {
            var (_, lines, _, _) = await HeldGroupAsync(x, 2, 6m);
            using var barrier = new SemaphoreSlim(0, 2);
            async Task<HttpResponseMessage> Go(ApiClient c, Guid line)
            {
                await barrier.WaitAsync();
                return await ApproveHeldAsync(c, line);
            }

            var t1 = Go(a1.Client, lines[0]);
            var t2 = Go(a2.Client, lines[1]);
            barrier.Release(2);
            var answers = await Task.WhenAll(t1, t2);

            var ok = answers.Count(r => r.IsSuccessStatusCode);
            Assert.True(ok == 0, $"round {round}: neither approve-only approval may succeed (open held 1200.00 USD over the 1000 band); successes: {ok}, statuses: "
                + string.Join(", ", answers.Select(r => (int)r.StatusCode)));
            foreach (var r in answers) await R3Fix.RefusedCodeAsync(r, 403, "needs_administer", $"round {round}");
            Assert.Equal("held", await StateAsync(x, lines[0]));
            Assert.Equal("held", await StateAsync(x, lines[1]));
        }
    }

    [Fact] // CO-R7-9-AC3 control: the same group (two held lines of 600.00 USD, band over 1000 administer) is approved line by line by a purchasing administrator: both accepted
    public async Task CO_R7_9_AC3_GivenTwoHeldLinesOverBand_WhenAdministratorApprovesSequentially_ThenBothAccepted()
    {
        var x = await CtxAsync(fx, "r7-held-ac3c");
        await BandsAsync(x, Row("any", 1000m, "administer"));
        var (_, lines, _, _) = await HeldGroupAsync(x, 2, 6m);
        var b = await AdministerAsync(fx, x);

        await OkAsync(await ApproveHeldAsync(b.Client, lines[0]), "administrator approves line 1");
        await OkAsync(await ApproveHeldAsync(b.Client, lines[1]), "administrator approves line 2");
        Assert.Equal("accepted", await StateAsync(x, lines[0]));
        Assert.Equal("accepted", await StateAsync(x, lines[1]));
    }

    // ================================================================================================ AC4 unknown price, direct purchase

    [Fact] // CO-R7-9-AC4: two held lines of 400.00 USD on one PO line, one of them with neither received nor ordered price (planted); approve-only approving the PRICED line is 403 needs_administer (the group's value is unknown: R4_04 extended to the group)
    public async Task CO_R7_9_AC4_GivenGroupWithUnknownPrice_WhenApproveOnlyApprovesPricedLine_Then403()
    {
        var x = await CtxAsync(fx, "r7-held-ac4");
        await BandsAsync(x, Row("any", 5000m, "administer"));
        var (_, lines, _, _) = await HeldGroupAsync(x, 2, 4m);
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.po_receipt_line SET received_unit_price_usd = NULL, ordered_unit_price_usd = NULL, row_version = row_version + 1 WHERE org_id = @o AND id = @l
            """, ("o", x.Org), ("l", lines[1])); // setup: the second line's price is unknown
        var a = await ApproveOnlyAsync(fx, x);

        await R3Fix.RefusedCodeAsync(await ApproveHeldAsync(a.Client, lines[0]), 403, "needs_administer", "approve-only on a priced line of a group with an unknown price");
        Assert.Equal("held", await StateAsync(x, lines[0]));
    }

    [Fact] // CO-R7-9-AC4: a held direct-purchase receipt line (planted: direct purchases record accepted since K254) of 300.00 USD whose requisition line is Safety; row {Safety code, over 100, administer}: approve-only is 403 needs_administer (its own value against its requisition line category)
    public async Task CO_R7_9_AC4_GivenHeldDirectPurchaseLineOfSafetyCategory_WhenApproveOnlyApproves_Then403()
    {
        var w = await WoAsync(fx, "r7-held-ac4d");
        var x = w.I;
        var (cat, code) = await CategoryAsync(x);
        await BandsAsync(x, Row(code, 100m, "administer"), Row("any", 5000m, "administer"));
        var wo = await OrderAsync(fx, w);
        var req = await ReqAsync(w.Admin, DirectBody(x.SiteA, wo, DirectLine(300m)));
        await OkAsync(await SubmitAsync(w.Admin, req), "submit direct");
        await OkAsync(await ApproveReqAsync(x.Admin2, req), "approve direct");
        await OkAsync(await RecordPurchaseAsync(w.Admin, req, 300m), "record the direct purchase");
        await CategoriseAsync(x, req, cat);
        var line = Id(Assert.Single(await DirectLinesAsync(x, req)));
        await fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.po_receipt_line SET state = 'held', hold_reason = 'price_variance', decided_by = NULL, decided_at = NULL, decision_reason = NULL,
              row_version = row_version + 1 WHERE org_id = @o AND id = @l
            """, ("o", x.Org), ("l", line)); // setup: a held direct-purchase line
        var a = await ApproveOnlyAsync(fx, x);

        await R3Fix.RefusedCodeAsync(await ApproveHeldAsync(a.Client, line), 403, "needs_administer", "approve-only on a held 300.00 USD direct-purchase line of the Safety category");
        Assert.Equal("held", await StateAsync(x, line));
    }

    private async Task<JsonObject[]> DirectLinesAsync(Ctx x, Guid req) =>
        [.. (await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, """
            SELECT to_jsonb(l)::text FROM app.po_receipt_line l JOIN app.po_receipt r ON r.org_id = l.org_id AND r.id = l.po_receipt_id WHERE r.requisition_id = @r
            """, ("r", req)))).Select(t => (JsonNode.Parse(t) as JsonObject)!)];

    // ================================================================================================ AC5 siblings (the shared matcher keeps requisition results)

    [Fact] // CO-R7-9-AC5: requisition bands are unchanged by the extracted matcher: a 300.00 USD requisition with a Safety line under {Safety code, over 100, administer} is 403 needs_administer for approve-only and approved by an administrator; an uncategorised 300.00 USD requisition is approved by approve-only ("any" over 5000)
    public async Task CO_R7_9_AC5_GivenCategoryAndAnyRows_WhenRequisitionsApproved_ThenSameLevelsAsBefore()
    {
        var x = await CtxAsync(fx, "r7-held-ac5");
        var (cat, code) = await CategoryAsync(x);
        await BandsAsync(x, Row(code, 100m, "administer"), Row("any", 5000m, "administer"));
        var vendor = await VendorAsync(x);
        var (room, _) = await StoreroomAsync(fx, x, x.SiteA);
        var safetyLine = ReqLine(await PartAsync(x), 3m, 100m, room);
        safetyLine["categoryId"] = cat;
        var safety = await ReqAsync(x.Admin, ReqBody(x.SiteA, vendor, safetyLine));
        await OkAsync(await SubmitAsync(x.Admin, safety), "submit Safety requisition");
        var plain = await ReqAsync(x.Admin, ReqBody(x.SiteA, vendor, ReqLine(await PartAsync(x), 3m, 100m, room)));
        await OkAsync(await SubmitAsync(x.Admin, plain), "submit plain requisition");
        var a = await x.RoleUserAsync(fx, "r7h-reqapprover", "purchasing.view", "purchasing.approve", "inventory.view");
        var b = await x.RoleUserAsync(fx, "r7h-reqadmin", "purchasing.view", "purchasing.approve", "purchasing.administer", "inventory.view");

        await R3Fix.RefusedCodeAsync(await ApproveReqAsync(a.Client, safety, splitAcknowledged: true), 403, "needs_administer", "approve-only on a Safety requisition over the Safety row");
        await OkAsync(await ApproveReqAsync(b.Client, safety, splitAcknowledged: true), "administrator approves the Safety requisition");
        await OkAsync(await ApproveReqAsync(a.Client, plain, splitAcknowledged: true), "approve-only approves the uncategorised requisition");
    }

    // ================================================================================================ AC6 display agrees with decision, isolation

    [Fact] // CO-R7-9-AC6: the receipt view of three held 400.00 USD lines (band any over 1000 administer): approve-only reads requiredLevel administer and canDecide false (the decision answers 403), the administrator reads requiredLevel administer and canDecide true; another organization's administrator gets 404 for the receipt and the approve
    public async Task CO_R7_9_AC6_GivenHeldGroup_WhenReceiptViewed_ThenShownLevelEqualsDecisionAndOtherOrg404()
    {
        var x = await CtxAsync(fx, "r7-held-ac6");
        await BandsAsync(x, Row("any", 1000m, "administer"));
        var (_, lines, receipt, _) = await HeldGroupAsync(x, 3, 4m);
        var a = await ApproveOnlyAsync(fx, x);
        var b = await AdministerAsync(fx, x);
        var other = await CtxAsync(fx, "r7-held-ac6-orgb");

        foreach (var (who, client, canDecide) in new[] { ("approve-only", a.Client, false), ("administrator", b.Client, true) })
        {
            var view = await StatusAsync(await client.GetAsync($"{Inv.Api}/purchasing/receipts/{receipt}"), HttpStatusCode.OK, $"GET receipt as {who}");
            var lineView = Items(view["lines"]).Single(l => Id(l) == lines[0]);
            var decision = lineView["decision"] as JsonObject ?? throw new Xunit.Sdk.XunitException("the receipt line carries a decision: " + lineView.ToJsonString());
            Assert.True(string.Equals((string?)decision["requiredLevel"], "administer", StringComparison.OrdinalIgnoreCase),
                $"{who}: the shown level is the summed group's level (administer): {decision.ToJsonString()}");
            Assert.Equal(canDecide, (bool?)decision["canDecide"] ?? false);
        }

        await R3Fix.RefusedCodeAsync(await ApproveHeldAsync(a.Client, lines[0]), 403, "needs_administer", "approve-only decision agrees with the shown level");
        Assert.Equal(HttpStatusCode.NotFound, (await other.Admin.GetAsync($"{Inv.Api}/purchasing/receipts/{receipt}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ApproveHeldAsync(other.Admin, lines[0])).StatusCode);
        Assert.Equal("held", await StateAsync(x, lines[0]));
    }
}
