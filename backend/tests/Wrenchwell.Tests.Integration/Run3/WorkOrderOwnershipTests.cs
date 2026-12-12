using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R1b, MOB-09 field ownership (partial by dependency, R1b contract section 3): AC2 only - an office-owned field (priority)
/// changed by two users from the same row version: the second save is refused with 412 and the response carries the server's
/// current record under "current" (contract 3), so no silent last-write-wins. AC1, AC3, AC4, AC5 need time entries and
/// corrections (R5) and are written in that round. The field ownership map is a document (structural test).
/// Assumption encoded: the 412 body names the current record as a top-level "current" object with the work order view's fields.
/// </summary>
public sealed class WorkOrderOwnershipTests(TestDatabase fx)
{
    [Fact] // MOB-09-AC2: two planners change priority from the same row version: the first wins (200), the second gets 412 with the server value in "current"; one field_changed event; the server value is unchanged by the refused save
    public async Task MOB09_AC2_GivenTwoPlannersSameRowVersion_WhenBothChangePriority_ThenSecond412WithServerValue()
    {
        var x = await SetupAsync(fx, "r3b-own-ac2");
        var p1 = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "ownpln1");
        var p2 = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "ownpln2");
        var view = await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioRoutine));
        var id = Id(view);
        var rv = Rv(view);

        var first = await OkAsync(await PatchAsync(p1.Client, id, new { rowVersion = rv, priorityId = x.PrioUrgent }), "first planner");
        Assert.Equal(x.PrioUrgent, Guid.Parse((string)first["priorityId"]!));

        var refused = await RefusedAsync(await PatchAsync(p2.Client, id, new { rowVersion = rv, priorityId = x.PrioLow }), HttpStatusCode.PreconditionFailed, null, "second planner");

        Assert.True(refused?["current"] is JsonObject, $"the 412 carries the current record: {refused?.ToJsonString()}");
        var current = refused!["current"]!.AsObject();
        Assert.Equal(x.PrioUrgent, Guid.Parse((string)current["priorityId"]!));
        Assert.Equal(Rv(first), (int)current["rowVersion"]!);
        Assert.Equal(id, Guid.Parse((string)current["id"]!));

        var now = await ViewAsync(x.Admin, id);
        Assert.Equal(x.PrioUrgent, Guid.Parse((string)now["priorityId"]!));
        Assert.Equal(Rv(first), Rv(now));
        Assert.Equal(1L, await fx.CountAsync(x.Org,
            "SELECT count(*) FROM audit.audit_event WHERE action = 'workorders.workorder.field_changed' AND entity_id = @e AND coalesce(field_name, '') ILIKE '%priority%'", ("e", id)));
    }

    [Fact] // MOB-09-AC2: the second user, after reading the current record, saves from the new row version and wins (the conflict is resolvable, not a dead end)
    public async Task MOB09_AC2_GivenConflictRefused_WhenRetriedFromCurrentRowVersion_ThenSaved()
    {
        var x = await SetupAsync(fx, "r3b-own-retry");
        var view = await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioRoutine));
        var id = Id(view);
        var p2 = await fx.WoUserAsync(x.O, BaselineRoles.Planner, "ownretry");
        await OkAsync(await PatchAsync(x.Admin, id, new { rowVersion = Rv(view), priorityId = x.PrioUrgent }), "first");
        var refused = await RefusedAsync(await PatchAsync(p2.Client, id, new { rowVersion = Rv(view), priorityId = x.PrioEmergency }), HttpStatusCode.PreconditionFailed, null, "stale");

        var fresh = (int)refused!["current"]!["rowVersion"]!;
        var saved = await OkAsync(await PatchAsync(p2.Client, id, new { rowVersion = fresh, priorityId = x.PrioEmergency }), "retry from current");

        Assert.Equal(x.PrioEmergency, Guid.Parse((string)saved["priorityId"]!));
    }

    [Fact] // MOB-09-AC2 negatives: a missing rowVersion is refused (422 field error); organization B's PATCH of A's order is 404 and nothing changes
    public async Task MOB09_AC2_GivenNoRowVersionOrOtherOrganization_WhenPatchingPriority_Then422Or404()
    {
        var a = await SetupAsync(fx, "r3b-own-nega");
        var b = await SetupAsync(fx, "r3b-own-negb");
        var view = await CreateOkAsync(a.Admin, NewWo(a, priority: a.PrioRoutine));
        var id = Id(view);

        await FieldErrorAsync(await PatchAsync(a.Admin, id, new { priorityId = a.PrioUrgent }), "rowVersion", "no rowVersion");
        await RefusedAsync(await PatchAsync(b.Admin, id, new { rowVersion = Rv(view), priorityId = b.PrioUrgent }), HttpStatusCode.NotFound, null, "org B patch");

        var now = await ViewAsync(a.Admin, id);
        Assert.Equal(a.PrioRoutine, Guid.Parse((string)now["priorityId"]!));
        Assert.Equal(Rv(view), Rv(now));
    }
}
