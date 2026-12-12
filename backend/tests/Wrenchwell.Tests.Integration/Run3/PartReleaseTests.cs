using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R7aQa;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R7a, WOM-21 AC2 (SF-31 built the conservative way, F129): cancelling an order marks its planned part lines not_used in the same
/// transaction, calls the release seam once per line (a no-op until the inventory run) and writes one workorders.partline.released per
/// line; used lines are untouched; nothing changes on a Closed order. Assumption H13 (R7aQa). Regression: cancel without part lines is
/// unchanged.
/// </summary>
public sealed class PartReleaseTests(TestDatabase fx)
{
    private async Task<(Ctx X, R3bQa.U Tec, Guid Wo)> WithPartsAsync(string key, params string[] parts)
    {
        var x = await SetupAsync(fx, key);
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "r7aprt", x.O.Org.SiteId);
        var wo = await R5aQa.InProgressAsync(fx, x, tec);
        foreach (var p in parts) await R5aQa.CreatedOrOkAsync(await R5aQa.AddPartAsync(tec.Client, wo, R5aQa.PartBody(p, 1m)), "add part " + p);
        return (x, tec, wo);
    }

    private Task<long> SameRequestAsReleaseAsync(Guid org, Guid wo) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event r JOIN audit.audit_event c ON c.request_id = r.request_id
            WHERE r.action = 'workorders.partline.released' AND c.action = 'workorders.workorder.cancelled' AND c.entity_id = @w
              AND (r.entity_id = @w OR r.entity_id IN (SELECT id FROM app.work_order_part_line WHERE work_order_id = @w))
            """, ("w", wo));

    [Fact] // WOM-21-AC2: two part lines, cancel with a reason: both not_used, one released event per line, written with the cancel (same request)
    public async Task WOM21_AC2_GivenTwoPartLines_WhenCancelled_ThenLinesNotUsedAndOneReleasedEachInSameTransaction()
    {
        var (x, _, wo) = await WithPartsAsync("r7a-rel-ac2", "Mechanical seal 35 mm", "V-belt B-80");

        await StepAsync(x.Admin, wo, "cancel", reasonId: await CancelReasonAsync(fx, x.Org), reasonText: "Duplicate of another order");

        Assert.Equal("cancelled", await fx.DbStatusAsync(x.Org, wo));
        Assert.Equal("Mechanical seal 35 mm=not_used,V-belt B-80=not_used", await PartStatesAsync(fx, x.Org, wo));
        Assert.Equal(2L, await AuditAsync(fx, x.Org, PartReleased, wo));
        Assert.Equal(2L, await SameRequestAsReleaseAsync(x.Org, wo));
        var parts = R5aQa.Items(await R5aQa.OkNodeAsync(await R5aQa.PartsAsync(x.Admin, wo), "parts after cancel"));
        Assert.All(parts, p => Assert.Equal("not_used", (string?)p["state"]));
    }

    [Fact] // F129: a used line is untouched; only the planned one is released
    public async Task WOM21_AC2_GivenUsedAndPlannedLines_WhenCancelled_ThenOnlyPlannedReleased()
    {
        var (x, tec, wo) = await WithPartsAsync("r7a-rel-used", "Bearing 6205", "Gasket kit");
        var bearing = R5aQa.Items(await R5aQa.OkNodeAsync(await R5aQa.PartsAsync(tec.Client, wo), "parts")).Single(p => (string?)p["description"] == "Bearing 6205");
        await R5aQa.CreatedOrOkAsync(await R5aQa.PutPartAsync(tec.Client, wo, Id(bearing), "used", 1m, Rv(bearing)), "mark used");

        await StepAsync(x.Admin, wo, "cancel", reasonId: await CancelReasonAsync(fx, x.Org));

        Assert.Equal("Bearing 6205=used,Gasket kit=not_used", await PartStatesAsync(fx, x.Org, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, PartReleased, wo));
    }

    [Fact] // WOM-21-AC2 through bulk cancel (F123: each order with the single action's rules): the lines are released the same way
    public async Task WOM21_AC2_GivenPartLines_WhenBulkCancelled_ThenReleasedTheSameWay()
    {
        var (x, _, wo) = await WithPartsAsync("r7a-rel-bulk", "Coupling insert");

        var bulk = await BulkOkAsync(x.Admin, "cancel", [wo], new { reasonId = await CancelReasonAsync(fx, x.Org), reasonText = "Not needed" });

        Assert.Equal("applied", Outcome(bulk, wo));
        Assert.Equal("Coupling insert=not_used", await PartStatesAsync(fx, x.Org, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, PartReleased, wo));
    }

    [Fact] // F129 "on a Closed order nothing changes": cancel is refused, the lines stay as they were, nothing released
    public async Task WOM21_GivenClosedOrderWithLines_WhenCancelAttempted_ThenRefusedAndNothingReleased()
    {
        var c = await R6bQa.ClosedAsync(fx, "r7a-rel-closed");
        var states = await PartStatesAsync(fx, c.X.Org, c.Wo);

        var res = await MoveAsync(c.X.Admin, c.Wo, Transition("cancel", await R3bQa.RvAsync(c.X.Admin, c.Wo), await CancelReasonAsync(fx, c.X.Org)));
        Assert.True((int)res.StatusCode is 409 or 422, $"cancel of a Closed order is refused: {(int)res.StatusCode}");
        Assert.Equal("closed", await fx.DbStatusAsync(c.X.Org, c.Wo));
        Assert.Equal(states, await PartStatesAsync(fx, c.X.Org, c.Wo));
        Assert.Equal(0L, await AuditAsync(fx, c.X.Org, PartReleased, c.Wo));
    }

    [Fact] // regression: cancel without part lines is unchanged - cancelled, one cancelled event with the reason, no released event
    public async Task WOM21_Regression_GivenNoPartLines_WhenCancelled_ThenAsBefore()
    {
        var x = await SetupAsync(fx, "r7a-rel-none");
        var (wo, _) = await OrderInAsync(fx, x, "approved");

        var view = await StepAsync(x.Admin, wo, "cancel", reasonId: await CancelReasonAsync(fx, x.Org));

        Assert.Equal("cancelled", (string?)view["status"]);
        Assert.Equal(1L, await fx.StatusEventsAsync(x.Org, wo, "cancel"));
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.cancelled", wo));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, PartReleased, wo));
    }

    [Fact] // WOM-21-AC4 still holds after M043 (part line state widened): organization B cannot read A's lines (404)
    public async Task WOM21_AC4_GivenCancelledOrderLines_WhenOtherOrgReads_Then404()
    {
        var (x, _, wo) = await WithPartsAsync("r7a-rel-iso", "Filter cartridge");
        await StepAsync(x.Admin, wo, "cancel", reasonId: await CancelReasonAsync(fx, x.Org));
        var b = await SetupAsync(fx, "r7a-rel-iso-b");
        Assert.Equal(HttpStatusCode.NotFound, (await R5aQa.PartsAsync(b.Admin, wo)).StatusCode);
    }
}
