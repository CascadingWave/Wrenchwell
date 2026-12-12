using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run13.F4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Gate 4 Compliance/Security pass (red first, STAGED: not compiled, not run). CS13-1 and CS13-2: the Run 13 return-to-service stops are
/// applied on two of the four return paths only. The asset status route (AssetService.Status.cs:134-143) and the work order's "Return to
/// service" (CloseoutOutOfService.cs:98-99) run the open official order check (FLT-48-AC2, no override) and the overdue regulated decision
/// (FLT-42, block with no override for a public-road vehicle). Two other paths put the vehicle back in service without either:
/// P1. the work order downtime "back up" (POST /work-orders/{id}/downtime down=false; AssetService.WorkOrderDowntime.cs:20-35), reachable
///     whenever the vehicle went out of service by the status route or by downtime (no out-of-service episode, so EnsureNoOpenEpisodeAsync passes);
/// P2. verify-and-close, remote verify and self-certification (CloseoutService.cs:293, :541, :596 -> CloseoutOutOfService.cs:134-153 ->
///     ReturnEpisodesAsync :843-853): DecideWorkOrderReturnAsync has no order or overdue check, only EnsureWorkOrderReturnAsync (:328) does.
/// An official order reuses an open status (FleetR4OrderGate.cs:24-27, episode_reused), so both set-ups are the FLT-48-AC6 situation.
/// Seams: the FLT-48 world (FleetR4Flt48Tests.OrderWorldAsync, copied), the FLT-42 world (FleetR3Flt42Tests), R5aQa.DowntimeAsync, R6aQa closeout.
/// </summary>
public sealed class G4CsReturnPathTests(TestDatabase fx)
{
    private sealed record Ow(Pi P, R2Pack.Person Gina, Guid T114);

    private async Task<Ow> OrderWorldAsync(string key)
    {
        var p = await R4WorldAsync(fx, "g4cs" + key);
        var gina = await GinaAsync(fx, p.W);
        var t114 = await F2.TruckAsync(fx, p.W, "T-114");
        await MoveAsync(fx, p.W, At(3, 10, 8, 15));
        return new Ow(p, gina, t114);
    }

    private Task<Oos> OrderAsync(Ow o, string title = "OOS-G4CS") => OrderWithRepairsAsync(fx, o.P.W, o.Gina.Client, o.T114, At(3, 10, 8, 15), title);

    private Task<R2Pack.Person> PatAsync(Ow o) =>
        R4P.PersonAsync(fx, o.P.X, "Pat", [o.P.North], "assets.view", "assets.edit", "work_orders.view", "work_orders.edit", "work_orders.verify", "work_orders.verify_remote");

    [Fact] // CS13-1 P1 (Tier 1 candidate: weakens a legal hard stop, 49 CFR 396.9(c) order): vehicle out of service by the status route, the order is recorded (status reused), the fleet manager marks it "back up" on a repair work order -> 409 official_order_open, still out of service
    public async Task CS13_1_GivenOpenOrderOnReusedStatus_WhenDowntimeBackUp_Then409OrderOpen()
    {
        var o = await OrderWorldAsync("1p1");
        await OutOfServiceAsync(fx, o.P.W, o.T114); // status route: not an out-of-service episode
        var order = await OrderAsync(o);
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, o.P.Org, o.T114));
        await MoveAsync(fx, o.P.W, At(3, 10, 10));

        var res = await R5aQa.DowntimeAsync(o.Gina.Client, order.Orders[0], o.T114, down: false);
        await RefusedAsync(res, 409, OfficialOrderOpen, "downtime back up while the official order is open");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, o.P.Org, o.T114));
        Assert.True(await AuditAboutAsync(fx, o.P.Org, ReturnRefusedOrder, o.T114) >= 1, "assets.outofservice.return_refused_order");
    }

    [Fact] // CS13-1 P1 control: the same downtime back up with no order on the vehicle still succeeds (the fix must not block ordinary downtime)
    public async Task CS13_1_NC_GivenNoOrder_WhenDowntimeBackUp_ThenInService()
    {
        var o = await OrderWorldAsync("1p1n");
        var wo = await F3.OrderAsync(fx, o.P.W, o.T114, await TypeAsync(fx, o.P.Org, "corrective"), "Air system repair");
        await R5aQa.DowntimeOkAsync(o.P.Dana, wo, o.T114, down: true, reasonId: await fx.ListValueAsync(o.P.Org, "Out-of-service reason", "breakdown"));
        await MoveAsync(fx, o.P.W, At(3, 10, 10));
        await R5aQa.DowntimeOkAsync(o.P.Dana, wo, o.T114, down: false);
        Assert.Equal("in_service", await AssetStatusAsync(fx, o.P.Org, o.T114));
    }

    [Fact] // CS13-1 P2 (Tier 1 candidate): vehicle out of service on a work order (an episode), the order is recorded (episode reused), the work order is completed and verified-and-closed by another person -> 409 official_order_open at the completion (self-certify) or at the verify; the vehicle stays out of service and nothing is returned
    public async Task CS13_1_GivenOpenOrderOnReusedEpisode_WhenVerifiedAndClosed_Then409OrderOpen()
    {
        var o = await OrderWorldAsync("1p2");
        var wo = await F3.OrderAsync(fx, o.P.W, o.T114, await TypeAsync(fx, o.P.Org, "corrective"), "Air system repair");
        await StartAsync(o.P.Dana, wo);
        await R6aQa.OkOrCreatedAsync(await R6aQa.OutOfServiceAsync(o.P.Dana, wo, o.T114, await fx.ListValueAsync(o.P.Org, "Out-of-service reason", "breakdown")),
            "out of service on the work order");
        var order = await OrderAsync(o);
        Assert.Matches("\"episode_reused\":\\s*true", await PayloadAsync(fx, o.P.Org, SetByOrder, o.T114));
        var pat = await PatAsync(o);
        await MoveAsync(fx, o.P.W, At(3, 11, 9));

        // G4 copy-in (test set-up only): a low-risk order self-certifies, and a self-certification needs its reason (422 selfCertReason otherwise)
        var body = await R6aQa.CloseoutBodyForAsync(o.P.Dana, wo, "found");
        var complete = await R6aQa.CompleteAsync(o.P.Dana, wo, body);
        if ((int)complete.StatusCode == 422 && (await complete.Content.ReadAsStringAsync()).Contains("selfCertReason", StringComparison.Ordinal))
        {
            body["selfCertReason"] = "Low-risk air line fitting replaced and leak-checked";
            complete = await R6aQa.CompleteAsync(o.P.Dana, wo, body);
        }
        var refusedAtComplete = complete.StatusCode == HttpStatusCode.Conflict;
        if (!refusedAtComplete)
        {
            await R6aQa.OkOrCreatedAsync(complete, "complete the work order");
            var mode = (string?)(await R6aQa.CloseoutRowAsync(fx, o.P.Org, wo))["verification_mode"];
            if (mode != "self_certify")
                await RefusedAsync(await R6aQa.VerifyAsync(pat.Client, wo), 409, OfficialOrderOpen, "verify and close while the official order is open");
        }
        else
        {
            await RefusedAsync(complete, 409, OfficialOrderOpen, "self-certification while the official order is open");
        }

        Assert.Equal("out_of_service", await AssetStatusAsync(fx, o.P.Org, o.T114));
        Assert.Equal(0L, await R6aQa.AuditAsync(fx, o.P.Org, R6aQa.CloseoutReturnedToService, wo));
        Assert.NotEqual(Guid.Empty, order.Record);
    }

    [Fact] // CS13-2 P1 (Tier 1 candidate: weakens the FLT-42 block for a public-road vehicle, 49 CFR 396.17(c) source): TRK-205 with fleet_public_road and an overdue bus test, out of service by the status route; downtime back up on a work order -> 409 return_blocked_overdue_regulated, still out of service, refusal audited
    public async Task CS13_2_GivenPublicRoadOverdue_WhenDowntimeBackUp_Then409Blocked()
    {
        var p = await InspectionWorldAsync(fx, "g4cs2p1");
        var trk205 = await BusAsync(fx, p.W, "TRK-205");
        await R9Calc.OkAsync(await FlagAsync(p.Dana, trk205, PublicRoadFlag, "Runs the public road shuttle route"), "fleet_public_road");
        var bus = await BusPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        var inst = await InstanceOkAsync(fx, p.Org, bus, trk205);
        await InstanceDueAsync(fx, inst.Id, Date(12, 10));
        await OutOfServiceSinceAsync(fx, p.W, trk205, At(11, 20, 9));
        var wo = await F3.OrderAsync(fx, p.W, trk205, await TypeAsync(fx, p.Org, "corrective"), "Exit window latch");
        await MoveAsync(fx, p.W, At(12, 20, 10));

        await RefusedAsync(await R5aQa.DowntimeAsync(p.Dana, wo, trk205, down: false), 409, ReturnBlocked, "downtime back up with an overdue bus test");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, p.Org, trk205));
        Assert.True(await AuditAboutAsync(fx, p.Org, RtsRefused, trk205) >= 1, "assets.returntoservice.refused");
    }

    [Fact] // CS13-2 P1 warn mode: TRK-101 (not public road) with an overdue periodic PM, out of service by the status route; downtime back up without a reason -> 409 overdue_regulated_reason_required (no silent return, no missing supervisor notice)
    public async Task CS13_2_GivenWarnModeOverdue_WhenDowntimeBackUp_Then409ReasonRequired()
    {
        var p = await InspectionWorldAsync(fx, "g4cs2w");
        var pm = await PeriodicPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        var inst = await InstanceOkAsync(fx, p.Org, pm, p.Trk101);
        await InstanceDueAsync(fx, inst.Id, Date(12, 15));
        await OutOfServiceSinceAsync(fx, p.W, p.Trk101, At(11, 20, 9));
        var wo = await F3.OrderAsync(fx, p.W, p.Trk101, await TypeAsync(fx, p.Org, "corrective"), "Air system repair");
        await MoveAsync(fx, p.W, At(12, 20, 10));

        await RefusedAsync(await R5aQa.DowntimeAsync(p.Dana, wo, p.Trk101, down: false), 409, OverdueReasonRequired, "downtime back up with an overdue periodic inspection");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, p.Org, p.Trk101));
    }
}
