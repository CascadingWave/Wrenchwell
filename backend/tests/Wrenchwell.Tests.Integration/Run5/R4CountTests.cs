using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R4, cycle counts (INV-28, CN1-CN8; r4_design.md K230, K231 and section 5): blind counter views carry no system quantity (counter view
/// and the review GET for a counter, even after approval), approval by a person who counted no line (409 approver_is_counter), an
/// over-threshold line needs a recount unless the approver waives with a note, reject flags lines for a round-2 recount that keeps round 1,
/// post writes one adjust per non-zero variance (variance = counted - expected, expected = on hand now minus movements after counted_at) with
/// source count_line and is idempotent, 409 count_invalid_transition, 404 out of site / other organization, 403 without inventory.count.
/// The administrator counts; the second administrator (counted nothing) approves and posts (Q25). Stock is 10 at 2.50 in the MAIN bin unless
/// stated. Assumptions Q24, Q25 (R5R4Support). Red until R4 exists.
/// </summary>
public sealed class R4CountTests(TestDatabase fx)
{
    private const string Waive = "Shelf recounted by hand with the supervisor (QA)";

    private Task<Ctx> XAsync() => CtxAsync(fx, "r4-count");

    private async Task<(Ctx X, Guid Part, Guid Room, Guid Main)> StockAsync(decimal onHand = 10m)
    {
        var x = await XAsync();
        var part = await PartAsync(x);
        var (room, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, onHand, x.Each, 2.5m);
        return (x, part, room, main);
    }

    [Fact] // INV-28-AC2 / CN1-CN3 / K230: an ad hoc blind sheet (CNT-, Planned > In progress > Submitted); the counter's sheet view and the counter's review GET carry no snapshot, expected or variance; the approver's review GET carries them
    public async Task INV28_AC2_GivenBlindSheet_WhenCounterReads_ThenNoSystemQuantity()
    {
        var (x, part, room, _) = await StockAsync();
        var plan = await StatusAsync(await PlanCountAsync(x.Admin, room, parts: [part]), HttpStatusCode.Created, "plan");
        var sheet = Id(plan);
        Assert.StartsWith("CNT-", S(plan, "number"), StringComparison.Ordinal);
        Assert.Equal("planned", await CountStateAsync(fx, x.Org, sheet));

        await OkAsync(await CountActionAsync(x.Admin, sheet, "start"), "start");
        Assert.Equal("in_progress", await CountStateAsync(fx, x.Org, sheet));
        var view = await CountViewAsync(x.Admin, sheet);
        Assert.Empty(SystemQuantityKeys(view));
        Assert.DoesNotContain("10.0000", view.ToJsonString(), StringComparison.Ordinal);
        var line = Assert.Single(Items(view["lines"]));
        await OkAsync(await CountLineAsync(x.Admin, sheet, Id(line), 9m), "count 9");
        await OkAsync(await CountActionAsync(x.Admin, sheet, "submit"), "submit");
        Assert.Equal("submitted", await CountStateAsync(fx, x.Org, sheet));

        var counterReview = await CountReviewAsync(x.Admin, sheet);
        if (counterReview.IsSuccessStatusCode) Assert.Empty(SystemQuantityKeys(await OkAsync(counterReview, "counter review")));
        else Assert.True((int)counterReview.StatusCode is 403 or 409, $"the counter's review: {(int)counterReview.StatusCode}");
        Assert.Empty(SystemQuantityKeys(await CountViewAsync(x.Admin, sheet)));
        var approverReview = await OkAsync(await CountReviewAsync(x.Admin2, sheet), "approver review");
        Assert.NotEmpty(SystemQuantityKeys(approverReview));
        Assert.Contains("10", approverReview.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // INV-28-AC5 / CN4 / K231: the counter (who holds inventory.count) approving is 409 approver_is_counter and the sheet stays Submitted; the second administrator approves (count.approved audited); after approval the counter still sees no system quantity
    public async Task INV28_AC5_GivenCounter_WhenApproving_Then409ApproverIsCounterAndOtherApproves()
    {
        var (x, part, room, _) = await StockAsync();
        var (sheet, _) = await SubmittedCountAsync(x.Admin, room, _ => 10m, part);
        var seq = await MaxSeqAsync(fx, x.Org);

        await RefusedAsync(await ApproveCountAsync(x.Admin, sheet, Waive), 409, "approver_is_counter", "counter approves");
        Assert.Equal("submitted", await CountStateAsync(fx, x.Org, sheet));

        await OkAsync(await ApproveCountAsync(x.Admin2, sheet, Waive), "another person approves");

        Assert.Equal("approved", await CountStateAsync(fx, x.Org, sheet));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, CountApprovedEv, seq));
        Assert.Empty(SystemQuantityKeys(await CountViewAsync(x.Admin, sheet)));
        var review = await CountReviewAsync(x.Admin, sheet);
        if (review.IsSuccessStatusCode) Assert.Empty(SystemQuantityKeys(await OkAsync(review, "counter review after approval")));
    }

    [Fact] // INV-28-AC4 / K231 (recount_over_threshold): 100 on hand counted 90 (10 percent, over 2 percent): approve without a waive note is refused and the sheet stays Submitted; with a note it is Approved
    public async Task INV28_AC4_GivenOverThresholdLine_WhenApprovedWithoutWaiveNote_ThenRefusedThenAcceptedWithNote()
    {
        var (x, part, room, _) = await StockAsync(100m);
        var (sheet, _) = await SubmittedCountAsync(x.Admin, room, _ => 90m, part);

        var bare = await ApproveCountAsync(x.Admin2, sheet);
        Assert.True((int)bare.StatusCode is 409 or 422, $"approve over threshold without a note: {(int)bare.StatusCode}");
        Assert.Equal("submitted", await CountStateAsync(fx, x.Org, sheet));

        await OkAsync(await ApproveCountAsync(x.Admin2, sheet, Waive), "approve with a waive note");
        Assert.Equal("approved", await CountStateAsync(fx, x.Org, sheet));
    }

    [Fact] // INV-28-AC6 / CN5 / CN6: reject with a reason flagging the line: Rejected (count.rejected audited); recount: In progress with a round-2 line flagged recount; round 1 is kept
    public async Task INV28_AC6_GivenSubmitted_WhenRejectedForRecount_ThenRoundTwoLineAndRoundOneKept()
    {
        var (x, part, room, _) = await StockAsync();
        var (sheet, lines) = await SubmittedCountAsync(x.Admin, room, _ => 4m, part);
        var line = Id(Assert.Single(lines));
        var seq = await MaxSeqAsync(fx, x.Org);

        var bare = await RejectCountAsync(x.Admin2, sheet, null, line);
        Assert.True((int)bare.StatusCode is 400 or 422, $"reject without a reason: {(int)bare.StatusCode}");
        await OkAsync(await RejectCountAsync(x.Admin2, sheet, "Count looks short; recount bin MAIN (QA)", line), "reject");
        Assert.Equal("rejected", await CountStateAsync(fx, x.Org, sheet));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, CountRejectedEv, seq));

        await OkAsync(await CountActionAsync(x.Admin, sheet, "recount"), "recount");

        Assert.Equal("in_progress", await CountStateAsync(fx, x.Org, sheet));
        var rows = await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT round::text || '|' || coalesce(counted_quantity::text, '') FROM app.count_line WHERE sheet_id = @s ORDER BY round", ("s", sheet)));
        Assert.Equal(["1|4.0000", "2|"], rows);
        Assert.Contains(await CountLinesAsync(x.Admin, sheet), l => (int?)l["round"] == 2);
    }

    [Fact] // INV-28-AC7 / AC11 / CN7: counted 7 of 10: post writes ONE adjust of -3 with source count_line; on hand 7; the post retried with the same operation id answers 2xx and writes nothing; a new post writes nothing either
    public async Task INV28_AC7_GivenApprovedShortCount_WhenPostedTwice_ThenOneAdjustOfMinusThree()
    {
        var (x, part, room, main) = await StockAsync();
        var (sheet, _) = await SubmittedCountAsync(x.Admin, room, _ => 7m, part);
        await OkAsync(await ApproveCountAsync(x.Admin2, sheet, Waive), "approve");
        var seq = await MaxSeqAsync(fx, x.Org);
        var op = Guid.NewGuid().ToString();

        await OkAsync(await PostCountAsync(x.Admin2, sheet, op), "post");
        var retry = await PostCountAsync(x.Admin2, sheet, op);
        Assert.True(retry.IsSuccessStatusCode, $"the retried post answers the first result: {(int)retry.StatusCode}");
        var again = await PostCountAsync(x.Admin2, sheet);
        Assert.True(again.IsSuccessStatusCode || again.StatusCode == HttpStatusCode.Conflict, $"a second post: {(int)again.StatusCode}");

        Assert.Equal("posted", await CountStateAsync(fx, x.Org, sheet));
        Assert.Equal(["-3.0000"], await CountAdjustsAsync(fx, x.Org, sheet));
        Assert.Equal(7m, await OnHandAsync(fx, x.Org, part, main));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, CountPostedEv, seq));
        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, Adjusted, seq));
    }

    [Fact] // INV-28-AC8 / K231: snapshot 10, 2 scrapped after the start and before counting, counted 8: the post adjusts nothing (8 = 10 - 2) and on hand stays 8
    public async Task INV28_AC8_GivenMovementBeforeCounting_WhenPosted_ThenNoAdjust()
    {
        var (x, part, room, main) = await StockAsync();
        var sheet = await PlannedCountAsync(x.Admin, room, part);
        await OkAsync(await CountActionAsync(x.Admin, sheet, "start"), "start (snapshot 10)");
        await StatusAsync(await ScrapAsync(x.Admin, AdjustBody(part, main, 2m, x.Each, await ReasonAsync(fx, x.Org))), HttpStatusCode.Created, "scrap 2");
        var line = Assert.Single(await CountLinesAsync(x.Admin, sheet));
        await OkAsync(await CountLineAsync(x.Admin, sheet, Id(line), 8m), "count 8");
        await OkAsync(await CountActionAsync(x.Admin, sheet, "submit"), "submit");
        await OkAsync(await ApproveCountAsync(x.Admin2, sheet, Waive), "approve");

        await OkAsync(await PostCountAsync(x.Admin2, sheet), "post");

        Assert.Empty(await CountAdjustsAsync(fx, x.Org, sheet));
        Assert.Equal(8m, await OnHandAsync(fx, x.Org, part, main));
    }

    [Fact] // INV-28-AC8 / K231 (expected = on hand now minus movements after counted_at): counted 10, then 2 scrapped after the count: the post adjusts nothing; the scrap is not lost (on hand 8)
    public async Task INV28_AC8_GivenMovementAfterCount_WhenPosted_ThenAdjustIsCountedMinusExpected()
    {
        var (x, part, room, main) = await StockAsync();
        var sheet = await PlannedCountAsync(x.Admin, room, part);
        await OkAsync(await CountActionAsync(x.Admin, sheet, "start"), "start");
        var line = Assert.Single(await CountLinesAsync(x.Admin, sheet));
        await OkAsync(await CountLineAsync(x.Admin, sheet, Id(line), 10m), "count 10");
        await StatusAsync(await ScrapAsync(x.Admin, AdjustBody(part, main, 2m, x.Each, await ReasonAsync(fx, x.Org))), HttpStatusCode.Created, "scrap 2 after the count");
        await OkAsync(await CountActionAsync(x.Admin, sheet, "submit"), "submit");
        await OkAsync(await ApproveCountAsync(x.Admin2, sheet, Waive), "approve");

        await OkAsync(await PostCountAsync(x.Admin2, sheet), "post");

        Assert.Empty(await CountAdjustsAsync(fx, x.Org, sheet));
        Assert.Equal(8m, await OnHandAsync(fx, x.Org, part, main));
    }

    [Fact] // INV-28-AC9 / AC11: post of an In progress sheet is 409 count_invalid_transition and writes nothing; a line save retried with the same operation id leaves one counted value
    public async Task INV28_AC9_GivenInProgressSheet_WhenPosted_Then409CountInvalidTransition()
    {
        var (x, part, room, _) = await StockAsync();
        var sheet = await PlannedCountAsync(x.Admin, room, part);
        await OkAsync(await CountActionAsync(x.Admin, sheet, "start"), "start");
        var line = Id(Assert.Single(await CountLinesAsync(x.Admin, sheet)));
        var op = Guid.NewGuid().ToString();
        await OkAsync(await CountLineAsync(x.Admin, sheet, line, 6m, op), "count 6");
        Assert.True((await CountLineAsync(x.Admin, sheet, line, 6m, op)).IsSuccessStatusCode, "the retried line save answers the first result");

        await RefusedAsync(await PostCountAsync(x.Admin2, sheet), 409, "count_invalid_transition", "post in progress");

        Assert.Empty(await CountAdjustsAsync(fx, x.Org, sheet));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.count_line WHERE sheet_id = @s", ("s", sheet)));
        await OkAsync(await CountActionAsync(x.Admin, sheet, "cancel", new Dictionary<string, object?> { ["reason"] = "Planned in error (QA)" }), "cancel");
        await RefusedAsync(await CountActionAsync(x.Admin, sheet, "start"), 409, "count_invalid_transition", "start a cancelled sheet");
    }

    [Fact] // INV-28-AC10: a Site A user reads a Site B sheet as 404 like a missing one, another organization too; a user with inventory.view only is 403 on plan; nothing is stored
    public async Task INV28_AC10_GivenOutOfSiteOtherOrgAndNoVerb_WhenRequested_Then404And403()
    {
        var x = await XAsync();
        var other = await CtxAsync(fx, "r4-count-b");
        var part = await PartAsync(x);
        var (roomB, mainB) = await StoreroomAsync(fx, x, x.SiteB);
        await ReceiveOkAsync(x.Admin, part, mainB, 3m, x.Each, 2.5m);
        var sheet = await PlannedCountAsync(x.Admin, roomB, part);
        var siteA = await SiteRoleUserAsync(fx, x, "r4cntA", [x.SiteA], "inventory.view", "inventory.count");
        var viewer = await x.RoleUserAsync(fx, "r4cntview", "inventory.view");
        var missing = await NotFoundBodyAsync(await siteA.Client.GetAsync($"{Counts}/{Guid.CreateVersion7()}"), "missing");

        Assert.Equal(missing, await NotFoundBodyAsync(await siteA.Client.GetAsync($"{Counts}/{sheet}"), "out of site"));
        Assert.Equal(HttpStatusCode.NotFound, (await CountActionAsync(siteA.Client, sheet, "start")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Admin.GetAsync($"{Counts}/{sheet}")).StatusCode);
        var before = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.count_sheet");
        Assert.Equal(HttpStatusCode.Forbidden, (await PlanCountAsync(viewer.Client, roomB, parts: [part])).StatusCode);
        Assert.Equal(before, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.count_sheet"));
        Assert.Equal("planned", await CountStateAsync(fx, x.Org, sheet));
    }
}
