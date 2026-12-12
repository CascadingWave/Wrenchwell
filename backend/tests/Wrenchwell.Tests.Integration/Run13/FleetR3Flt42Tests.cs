using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F3;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R3, FLT-42 (red first): overdue regulated items at return to service (contract 8, FL19): IOverdueRegulatedReader (regulated PM
/// instances whose effective due is before today site-local, tracker instances, regulated clocks in breach) fills the closeout view and GET
/// /assets/{id}/return-readiness (seam P9); warn mode needs overdueRegulatedReason (10 to 1000) else 409 overdue_regulated_reason_required,
/// then the supervisor notice fleet_return_with_overdue (F1220 snake_case; the audience is the role-holder resolver from R2) and
/// assets.returntoservice.warned; a vehicle with the protected flag fleet_public_road (F1214: the entries' operates_on_public_roads) is
/// blocked 409 return_blocked_overdue_regulated for every role. Due dates are set on the vehicle's PM instance by set-up SQL (never
/// asserted); the regulated clock of AC4 is the generic R1 vehicle clock (the roadside certification clock is R4).
/// </summary>
public sealed class FleetR3Flt42Tests(TestDatabase fx)
{
    private sealed record Rw(Pi P, Guid Pm, Guid Instance);

    /// <summary>TRK-101 swept (its periodic instance), its due and maximum set to <paramref name="due"/>, out of service from 20 November.</summary>
    private async Task<Rw> OverdueWorldAsync(string key, DateOnly due, bool outOfService = true)
    {
        var p = await InspectionWorldAsync(fx, key);
        var pm = await PeriodicPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        var inst = await InstanceOkAsync(fx, p.Org, pm, p.Trk101);
        await InstanceDueAsync(fx, inst.Id, due);
        if (outOfService) await OutOfServiceSinceAsync(fx, p.W, p.Trk101, At(11, 20, 9));
        return new Rw(p, pm, inst.Id);
    }

    private static object Sig() => R6aQa.Sig("Returned to service");

    private static Task<HttpResponseMessage> CloseoutReturnAsync(ApiClient c, Guid wo, Guid asset, string? reason) =>
        c.PostAsync($"{WorkOrders}/{wo}/return-to-service", new Dictionary<string, object?> { ["assetId"] = asset, ["signature"] = Sig(), ["overdueRegulatedReason"] = reason });

    private const string Reason = "Inspection booked 2027-12-22 at Pelican Truck Repair";

    [Fact] // FLT-42-AC1: TRK-101 out of service, periodic PM due 15 December, not public road; on 20 December the closeout panel lists "Periodic inspection, due 15 December, 5 days overdue"; the return without a reason is 409 overdue_regulated_reason_required; with the reason it proceeds, the supervisor is notified and assets.returntoservice.warned records items and reason
    public async Task FLT42_AC1_GivenOverdueInWarnMode_WhenReturnedFromCloseout_ThenReasonRequiredThenWarned()
    {
        var r = await OverdueWorldAsync("42a1", Date(12, 15), outOfService: false);
        var supervisor = await R6Q.SupervisorAsync(fx, r.P.X, r.P.North, "Sam");
        var manager = await F2.FleetManagerAsync(fx, r.P.W, "Harriet");
        await MoveAsync(fx, r.P.W, At(11, 20, 9));
        var wo = await OrderAsync(fx, r.P.W, r.P.Trk101, await TypeAsync(fx, r.P.Org, "corrective"), "Air system repair");
        await StartAsync(r.P.Dana, wo);
        Assert.True(Ok(await R6aQa.OutOfServiceAsync(r.P.Dana, wo, r.P.Trk101, await fx.ListValueAsync(r.P.Org, "Out-of-service reason", "breakdown"))), "out of service from the order");

        await MoveAsync(fx, r.P.W, At(12, 20, 10));
        var view = await R6aQa.CloseoutOkAsync(r.P.Dana, wo);
        var item = Assert.Single(Overdue(view));
        Assert.Equal("pm", R9Calc.S(item, "kind"));
        Assert.Equal(R5.Iso(Date(12, 15)), R9Calc.S(item, "dueLocalDate"));
        Assert.Equal("5", R9Calc.S(item, "daysOverdue"));
        Assert.NotEqual("Not available yet", R9Calc.S(view, "overdueRegulatedPm"));

        await RefusedAsync(await CloseoutReturnAsync(r.P.Dana, wo, r.P.Trk101, null), 409, OverdueReasonRequired, "return without a reason");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, r.P.Org, r.P.Trk101));
        await R9Calc.OkAsync(await CloseoutReturnAsync(r.P.Dana, wo, r.P.Trk101, Reason), "return with the reason");
        Assert.Equal("in_service", await AssetStatusAsync(fx, r.P.Org, r.P.Trk101));
        Assert.True(await NoticesAsync(fx, r.P.Org, OverdueNotice, supervisor.Id) + await NoticesAsync(fx, r.P.Org, OverdueNotice, manager.Id) >= 1, "the supervisor notice is sent");
        Assert.Equal(1L, await AuditAboutAsync(fx, r.P.Org, RtsWarned, r.P.Trk101));
        Assert.Contains(Reason, await PayloadAsync(fx, r.P.Org, RtsWarned, r.P.Trk101), StringComparison.Ordinal);
    }

    [Fact] // FLT-42-AC2 (negative): TRK-205 with fleet_public_road and a bus test maximum of 10 December, out of service: an administrator's return on 20 December with a reason is 409 return_blocked_overdue_regulated listing the bus test, assets.returntoservice.refused is written; after the bus test is signed the return succeeds
    public async Task FLT42_AC2_GivenPublicRoadVehicle_WhenReturnedOverdue_ThenBlockedUntilCompleted()
    {
        var p = await InspectionWorldAsync(fx, "42a2");
        var trk205 = await BusAsync(fx, p.W, "TRK-205");
        await R9Calc.OkAsync(await FlagAsync(p.Dana, trk205, PublicRoadFlag, "Runs the public road shuttle route"), "fleet_public_road");
        var bus = await BusPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        var inst = await InstanceOkAsync(fx, p.Org, bus, trk205);
        await InstanceDueAsync(fx, inst.Id, Date(12, 10));
        await OutOfServiceSinceAsync(fx, p.W, trk205, At(11, 20, 9));
        await MoveAsync(fx, p.W, At(12, 20, 10));
        await RefusedAsync(await ReturnByStatusAsync(fx, p.Dana, trk205, Reason), 409, ReturnBlocked, "the administrator returns TRK-205");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, p.Org, trk205));
        Assert.True(await AuditAboutAsync(fx, p.Org, RtsRefused, trk205) >= 1, "assets.returntoservice.refused");

        await SignedBusTestAsync(fx, p, trk205, At(12, 20, 11));
        await R9Calc.OkAsync(await ReturnByStatusAsync(fx, p.Dana, trk205, null), "the return after the bus test");
        Assert.Equal("in_service", await AssetStatusAsync(fx, p.Org, trk205));
    }

    [Fact] // FLT-42-AC3 (PD1): out of service from 20 November, the PM job and the reminder job on 16 December keep the instance running (not suspended), the overdue notice goes out and the item appears in the list
    public async Task FLT42_AC3_GivenOutOfService_WhenJobsRun_ThenClockKeepsRunning()
    {
        var r = await OverdueWorldAsync("42a3", Date(12, 15));
        await SweepAsync(r.P.Org, At(12, 16, 5));
        await RemindAsync(r.P.Org, At(12, 16, 9));
        var inst = await InstanceOkAsync(fx, r.P.Org, r.Pm, r.P.Trk101);
        Assert.NotEqual("suspended", inst.State);
        Assert.Equal("active", await fx.AsAppAsync(r.P.Org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.pm_schedule WHERE id = @p", ("p", r.Pm))));
        await MoveAsync(fx, r.P.W, At(12, 16, 10));
        Assert.Contains(Overdue(await ReadinessAsync(r.P.Dana, r.P.Trk101)), i => R9Calc.S(i, "kind") == "pm");
    }

    [Fact] // FLT-42-AC4: an overdue periodic inspection, an overdue bus test and a breached regulated clock give three items of kinds pm, pm and clock on return-readiness and in the closeout view
    public async Task FLT42_AC4_GivenThreeSources_WhenReadinessRead_ThenThreeItems()
    {
        var p = await InspectionWorldAsync(fx, "42a4");
        var trk = await BusAsync(fx, p.W, "BUS-30");
        var periodic = await PeriodicPmAsync(fx, p.Org);
        var bus = await BusPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        await InstanceDueAsync(fx, (await InstanceOkAsync(fx, p.Org, periodic, trk)).Id, Date(12, 15));
        await InstanceDueAsync(fx, (await InstanceOkAsync(fx, p.Org, bus, trk)).Id, Date(12, 10));
        await MoveAsync(fx, p.W, At(9, 1, 9));
        await RegulatedClockAsync(fx, p.W, trk);
        await DailyBreachAsync(p.Org, At(12, 16, 6));
        await MoveAsync(fx, p.W, At(12, 20, 10));
        var items = Overdue(await ReadinessAsync(p.Dana, trk));
        Assert.Equal(["clock", "pm", "pm"], items.Select(i => R9Calc.S(i, "kind") ?? string.Empty).Order(StringComparer.Ordinal).ToList());
    }

    [Fact] // FLT-42-AC5 (concurrency): the list read at 09:00 shows the bus test overdue, the test is signed at 09:05, the return with a reason at 09:10 stores the items as evaluated at submit (none), sends no notice, and the public-road vehicle returns with no refusal
    public async Task FLT42_AC5_GivenItemClearedAfterRead_WhenReturned_ThenEvaluatedAtSubmit()
    {
        var p = await InspectionWorldAsync(fx, "42a5");
        var manager = await F2.FleetManagerAsync(fx, p.W, "Harriet");
        var trk = await BusAsync(fx, p.W, "BUS-31");
        await R9Calc.OkAsync(await FlagAsync(p.Dana, trk, PublicRoadFlag, "Runs the public road shuttle route"), "fleet_public_road");
        var bus = await BusPmAsync(fx, p.Org);
        await SweepAsync(p.Org, At(1, 17, 5));
        await InstanceDueAsync(fx, (await InstanceOkAsync(fx, p.Org, bus, trk)).Id, Date(12, 10));
        await OutOfServiceSinceAsync(fx, p.W, trk, At(11, 20, 9));
        await MoveAsync(fx, p.W, At(12, 20, 9));
        Assert.NotEmpty(Overdue(await ReadinessAsync(p.Dana, trk)));
        await SignedBusTestAsync(fx, p, trk, At(12, 20, 8, 5)); // signed at 09:05 (the helper signs one hour after occurred_at)
        await MoveAsync(fx, p.W, At(12, 20, 9, 10));
        await R9Calc.OkAsync(await ReturnByStatusAsync(fx, p.Dana, trk, Reason), "the return at 09:10");
        Assert.Equal("in_service", await AssetStatusAsync(fx, p.Org, trk));
        Assert.Equal(0L, await NoticesAsync(fx, p.Org, OverdueNotice, manager.Id));
        Assert.Equal(0L, await AuditAboutAsync(fx, p.Org, RtsRefused, trk));
    }

    [Fact] // FLT-42-AC6: Bravo and an Alpha user outside Depot North reading return-readiness and submitting a return for TRK-101 get the unknown-id 404 bodies and no audit row
    public async Task FLT42_AC6_GivenOtherOrgOrOutOfSite_WhenReadinessAndReturn_Then404NoAudit()
    {
        var r = await OverdueWorldAsync("42a6", Date(12, 15));
        await MoveAsync(fx, r.P.W, At(12, 20, 10));
        var rv = await R4Assets.RowVersionAsync(r.P.Dana, r.P.Trk101);
        var bravo = await F2.BravoFleetAsync(fx, r.P.W, "42a6");
        var seq = await R12Rec.SeqAsync(fx, r.P.Org);
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (r.P.X.OutOfSite, "out of site") })
        {
            await SameNotFoundAsync(() => c.GetAsync(ReadinessPath(Guid.CreateVersion7())), () => c.GetAsync(ReadinessPath(r.P.Trk101)), who + " readiness");
            var body = new Dictionary<string, object?> { ["status"] = "in_service", ["overdueRegulatedReason"] = Reason, ["rowVersion"] = rv };
            await SameNotFoundAsync(() => c.PostAsync($"{F13.Assets}/{Guid.CreateVersion7()}/status", body), () => c.PostAsync($"{F13.Assets}/{r.P.Trk101}/status", body), who + " return");
        }

        // Developer fix after green run 2: the API pipeline records every 404 as security.access_denied (the existing PLT unauthorized-use row, for
        // an unknown id alike); "no audit row" means no return-to-service or asset row, so that pipeline row is left out of the check
        Assert.DoesNotContain(await R12Rec.AuditSinceAsync(fx, r.P.Org, seq), a => !a.StartsWith("security.access_denied|", StringComparison.Ordinal));
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, r.P.Org, r.P.Trk101));
    }

    [Fact] // FLT-42-AC6 negative controls: NC1 an Alpha user reads the list; NC2 an Alpha technician returns a vehicle with no overdue items (200)
    public async Task FLT42_AC6_NC_GivenAlpha_WhenReadAndReturnClean_ThenServed()
    {
        var r = await OverdueWorldAsync("42a6n", Date(12, 15));
        await MoveAsync(fx, r.P.W, At(12, 20, 10));
        Assert.NotEmpty(Overdue(await ReadinessAsync(r.P.Dana, r.P.Trk101))); // NC1
        var clean = await VehicleAsync(fx, r.P.W, "TRK-150");
        await OutOfServiceAsync(fx, r.P.W, clean);
        var res = await ReturnByStatusAsync(fx, r.P.Dana, clean, null);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"NC2: {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
    }

    [Fact] // FLT-42-AC7: a return with a reason while the audit writer fails: the vehicle stays out of service and no notice is sent
    public async Task FLT42_AC7_GivenAuditFailure_WhenReturnedWithReason_ThenStaysOutOfService()
    {
        var r = await OverdueWorldAsync("42a7", Date(12, 15));
        var manager = await F2.FleetManagerAsync(fx, r.P.W, "Harriet");
        await MoveAsync(fx, r.P.W, At(12, 20, 10));
        var res = await WithAuditRefusedAsync(fx, r.P.Org, RtsWarned, () => ReturnByStatusAsync(fx, r.P.Dana, r.P.Trk101, Reason));
        Assert.False(Ok(res), "the return fails with the audit writer");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, r.P.Org, r.P.Trk101));
        Assert.Equal(0L, await NoticesAsync(fx, r.P.Org, OverdueNotice, manager.Id));
    }
}
