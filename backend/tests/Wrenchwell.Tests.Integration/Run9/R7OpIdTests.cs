using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R6Q;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R7 FIRST ITEM (orchestrator ruling at the R6 STOP IDLE: the R6 POST routes that create records RequireOperationId, idempotency as R2 to R5),
/// red first. Contract: R7Support.cs T2. For each of the six R6 create routes (coupling, limit set, part check, timed-entry plan start, slot entry,
/// slot addendum): a POST WITHOUT X-Client-Operation-Id is refused 400 operation_id_required as the other RequiresOperationId routes refuse it
/// (Pipeline OperationIdFilter) and stores nothing; a POST WITH a key replayed with the same key answers the first body (the same id; 200 by
/// ReplayCreatedAsOk or the stored 201) and leaves exactly one row. Bodies and fixtures are the R6Support ones (R6Q T2 to T8). Synthetic data only.
/// </summary>
public sealed class R7OpIdTests(TestDatabase fx)
{
    private const string Code = "operation_id_required";

    /// <summary>The R6 refusal shape without the header, then the same body twice with one key: one row, the first id.</summary>
    private async Task AssertRequiredAndReplayAsync(R9Calc.Ctx x, ApiClient c, string path, Dictionary<string, object?> body, Func<Task<long>> rows, string what)
    {
        var before = await rows();
        await R9Calc.RefusedAsync(await c.PostAsync(path, body), 400, Code, null, what + " without X-Client-Operation-Id");
        Assert.Equal(before, await rows());

        var op = Guid.CreateVersion7().ToString();
        var first = await R9Calc.OpPostAsync(c, path, body, op);
        var firstBody = await R9Calc.OkAsync(first, what + " (first)");
        var replay = await R9Calc.OpPostAsync(c, path, body, op);
        Assert.True(replay.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"{what} replay: 200 (ReplayCreatedAsOk) or the stored 201, got {(int)replay.StatusCode}: {await replay.Content.ReadAsStringAsync()}");
        var replayBody = await R9Calc.OkAsync(replay, what + " (replay)");
        Assert.Equal(R9Calc.Id(firstBody), R9Calc.Id(replayBody));
        Assert.Equal(before + 1, await rows());
        _ = x;
    }

    [Fact] // R7 OPID (PEN-41 route): POST /assets/{id}/couplings without the header is 400 operation_id_required and stores nothing; a replay with the same key answers the first coupling, one row
    public async Task R7OPID_Coupling_GivenNoHeaderOrReplay_WhenPosted_Then400OrFirstBodyOneRow()
    {
        var x = await R2Pack.OrgAsync(fx, "r7op-cpl");
        Now = Mar(12, 9);
        var t = await AssetAsync(fx, x, x.South, "Tractor T-114", "T-114");
        var tr = await AssetAsync(fx, x, x.South, "Trailer TR-208", "TR-208");
        await AssertRequiredAndReplayAsync(x, x.AdminA, $"{AssetsApi}/{t.Id}/couplings", CouplingBody(tr.Id, "2027-03-10"),
            () => CouplingRowsAsync(fx, x.Org, t.Id, tr.Id), "coupling");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CouplingStarted));
    }

    [Fact] // R7 OPID (PEN-44 route): POST /checklists/limit-sets without the header is 400 and stores nothing; a replay answers the first limit set, one row
    public async Task R7OPID_LimitSet_GivenNoHeaderOrReplay_WhenPosted_Then400OrFirstBodyOneRow()
    {
        var x = await R2Pack.OrgAsync(fx, "r7op-lim");
        Now = Mar(12, 9);
        var (degc, _) = await UnitsAsync(fx, x);
        var cls = await fx.ClassAsync(x.Org, "Walk-in cooler " + Hex(4));
        await AssertRequiredAndReplayAsync(x, x.AdminA, LimitSets, LimitBody(cls, "cooler_temp_c", 2.0m, 8.0m, degc),
            () => fx.CountAsync(x.Org, "SELECT count(*) FROM app.checklist_limit_set WHERE asset_class_id = @c", ("c", cls)), "limit set");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, LimitSetCreated));
    }

    [Fact] // R7 OPID (PEN-46 route): POST /inventory/part-checks without the header is 400 and stores nothing; a replay answers the first check, one row
    public async Task R7OPID_PartCheck_GivenNoHeaderOrReplay_WhenPosted_Then400OrFirstBodyOneRow()
    {
        await EnsureFoodContactAsync(fx);
        var x = await R2Pack.OrgAsync(fx, "r7op-chk");
        Now = Mar(12, 9);
        await AssertRequiredAndReplayAsync(x, x.AdminA, PartChecks, CheckBody("asset", ["issue"]), () => fx.CountAsync(x.Org, "SELECT count(*) FROM app.part_flag_check"), "part check");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, PartCheckCreated));
    }

    [Fact] // R7 OPID (PEN-47 route): POST /records/work_order/{id}/timed-plans without the header is 400 and stores nothing; a replay answers the first plan, one row
    public async Task R7OPID_TimedPlan_GivenNoHeaderOrReplay_WhenPosted_Then400OrFirstBodyOneRow()
    {
        var x = await R2Pack.OrgAsync(fx, "r7op-pln");
        Now = Mar(10, 12, 50);
        var crane = await AssetAsync(fx, x, x.South, "Dock crane HW", "HW");
        var wo = await OrderOnAsync(fx, x, [crane], title: "HW-2231 hot work at the west dock");
        await AssertRequiredAndReplayAsync(x, x.AdminA, PlanPath("work_order", wo), PlanBody(Mar(10, 13), 30, 4),
            () => fx.CountAsync(x.Org, "SELECT count(*) FROM app.timed_entry_plan WHERE parent_id = @w", ("w", wo)), "timed plan");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, PlanStarted));
    }

    [Fact] // R7 OPID (PEN-47 route): POST .../timed-plans/{planId}/entries without the header is 400 and stores nothing; a replay answers the first entry, one row (the slot is not taken twice)
    public async Task R7OPID_TimedEntry_GivenNoHeaderOrReplay_WhenPosted_Then400OrFirstBodyOneRow()
    {
        var x = await R2Pack.OrgAsync(fx, "r7op-ent");
        Now = Mar(10, 12, 50);
        var crane = await AssetAsync(fx, x, x.South, "Dock crane HW", "HW");
        var wo = await OrderOnAsync(fx, x, [crane], title: "HW-2231 hot work at the west dock");
        var plan = R9Calc.Id(await PlanOkAsync(x.AdminA, "work_order", wo, PlanBody(Mar(10, 13), 30, 4)));
        Now = Mar(10, 13, 31);
        var body = new Dictionary<string, object?> { ["slotNo"] = 1, ["occurredAt"] = null, ["note"] = "no smoldering, checked west dock" };
        await AssertRequiredAndReplayAsync(x, x.AdminA, $"{PlanPath("work_order", wo)}/{plan}/entries", body,
            () => fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_timed_entry WHERE plan_id = @p", ("p", plan)), "timed entry");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, EntryRecorded));
    }

    [Fact] // R7 OPID (PEN-47 route): POST .../timed-plans/{planId}/entries/addendum without the header is 400 and stores nothing; a replay answers the first addendum, one row
    public async Task R7OPID_TimedAddendum_GivenNoHeaderOrReplay_WhenPosted_Then400OrFirstBodyOneRow()
    {
        var x = await R2Pack.OrgAsync(fx, "r7op-add");
        Now = Mar(10, 12, 50);
        var crane = await AssetAsync(fx, x, x.South, "Dock crane HW", "HW");
        var wo = await OrderOnAsync(fx, x, [crane], title: "HW-2231 hot work at the west dock");
        var plan = R9Calc.Id(await PlanOkAsync(x.AdminA, "work_order", wo, PlanBody(Mar(10, 13), 30, 4)));
        Now = Mar(10, 13, 31);
        await R9Calc.OkAsync(await EntryAsync(x.AdminA, "work_order", wo, plan, 1), "slot 1 on time");
        await CloseBySqlAsync(fx, wo);
        Now = Mar(10, 15, 10);
        var body = new Dictionary<string, object?> { ["slotNo"] = 2, ["occurredAt"] = null, ["note"] = "fire watch log sheet entry", ["reason"] = "fire watch log sheet found, entry omitted from the system" };
        await AssertRequiredAndReplayAsync(x, x.AdminA, $"{PlanPath("work_order", wo)}/{plan}/entries/addendum", body,
            () => fx.CountAsync(x.Org, "SELECT count(*) FROM app.record_timed_entry WHERE plan_id = @p", ("p", plan)), "timed addendum");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, EntryAddended));
    }

    [Fact] // R7 OPID green guard (control): an R5 create already on the pattern (POST /holds) refuses the missing header the same way, so the six R6 routes are measured against the built refusal
    public async Task R7OPID_Control_GivenR5HoldsRoute_WhenPostedWithoutHeader_Then400OperationIdRequired()
    {
        var x = await R2Pack.OrgAsync(fx, "r7op-ctl");
        var asset = await AssetAsync(fx, x, x.South, "Truck 12", "TRK-12");
        var reason = await R5.ListValueAsync(fx, x, "Hold reason", R5.Sprinkler, "Sprinkler impairment");
        await R9Calc.RefusedAsync(await x.AdminA.PostAsync(R5.Holds, R5.HoldBody("asset", asset.Id, reason, "Riser valve closed")), 400, Code, null, "hold without the header");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.hold"));
    }
}
