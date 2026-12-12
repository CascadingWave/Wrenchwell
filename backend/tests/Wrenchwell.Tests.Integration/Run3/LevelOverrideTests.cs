using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R6aQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R6a, lowering the closeout level (WOM-03 AC3; Closeout spec 5; contract F102): a type change on an open order that lowers the
/// closeout level needs work_orders.override (403 without) and a reason (422 inline without); with both it saves and
/// workorders.workorder.level_overridden carries who and why (the entry's type_overridden is the same event, spec name wins, F94);
/// raising needs no override. Shapes: <see cref="R6aQa"/> H13.
/// </summary>
public sealed class LevelOverrideTests(TestDatabase fx)
{
    private static async Task<HttpResponseMessage> ChangeTypeAsync(ApiClient c, Guid wo, Guid type, string? reason, ApiClient rvFrom) =>
        await WoQa.PatchAsync(c, wo, new { typeId = type, overrideReason = reason, rowVersion = await R3bQa.RvAsync(rvFrom, wo) });

    private async Task<string> LevelAsync(WoQa.Ctx x, Guid wo) => (string?)(await OrderRowAsync(fx, x.Org, wo))["closeout_level"] ?? string.Empty;

    [Fact] // WOM-03-AC3: an In progress safety-critical order: a planner (no override) changing it to routine PM gets 403; a supervisor without a reason gets 422 on the reason; the level stays safety_critical; with a reason it saves, the level is routine and level_overridden carries the actor and the reason
    public async Task WOM03_AC3_GivenSafetyCriticalOrder_WhenLowered_ThenOverridePermissionAndReasonRequiredAndAudited()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-lvl-lower");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "lv", x.O.Org.SiteId);
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "lv");
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "lv");
        var wo = await InProgressAsync(fx, x, tec, x.TypeSafety, [x.PlainAsset], plannedWork: true);
        Assert.Equal("safety_critical", await LevelAsync(x, wo));

        await WoQa.RefusedAsync(await ChangeTypeAsync(pln.Client, wo, x.TypeRoutinePm, "Wrong type chosen", x.Admin), HttpStatusCode.Forbidden, null, "planner lowers the level");
        Assert.Equal("safety_critical", await LevelAsync(x, wo));

        var noReason = await ChangeTypeAsync(sup.Client, wo, x.TypeRoutinePm, "  ", x.Admin);
        var json = await WoQa.RefusedAsync(noReason, (HttpStatusCode)422, null, "supervisor lowers without a reason");
        Assert.True(json?["errors"]?["overrideReason"] is not null || json?["errors"]?["reason"] is not null, $"inline reason error: {json?.ToJsonString()}");
        Assert.Equal("safety_critical", await LevelAsync(x, wo));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, WoLevelOverridden, wo));

        await WoQa.OkAsync(await ChangeTypeAsync(sup.Client, wo, x.TypeRoutinePm, "Booked as safety-critical by mistake; routine guard check", x.Admin), "supervisor lowers with a reason");

        Assert.Equal("routine", await LevelAsync(x, wo));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, WoLevelOverridden, wo));
        Assert.Contains("Booked as safety-critical by mistake", await AuditTextAsync(fx, x.Org, WoLevelOverridden, wo), StringComparison.Ordinal);
        Assert.Equal(sup.Id, await AuditActorAsync(fx, x.Org, WoLevelOverridden, wo));
    }

    [Fact] // spec 5: raising the level is allowed without override (planner, no reason) and writes no level_overridden
    public async Task WOM03_AC3_GivenRoutineOrder_WhenRaised_ThenAllowedWithoutOverride()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-lvl-raise");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "rs", x.O.Org.SiteId);
        var pln = await R3bQa.UserAsync(fx, x, "PLN", "rs");
        var wo = await InProgressAsync(fx, x, tec, x.TypeRoutinePm, [x.PlainAsset]);

        await WoQa.OkAsync(await ChangeTypeAsync(pln.Client, wo, x.TypeCorrective, null, x.Admin), "planner raises to breakdown");

        Assert.Equal("breakdown", await LevelAsync(x, wo));
        Assert.Equal(0L, await AuditAsync(fx, x.Org, WoLevelOverridden, wo));
    }

    [Fact] // WOM-03-AC3 isolation: organization B gets 404 on the type change; the order is unchanged
    public async Task WOM03_AC3_GivenOrgB_WhenChangingType_Then404()
    {
        var x = await WoQa.SetupAsync(fx, "r6a-lvl-iso");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "is", x.O.Org.SiteId);
        var wo = await InProgressAsync(fx, x, tec, x.TypeSafety, [x.PlainAsset], plannedWork: true);
        var b = await WoQa.SetupAsync(fx, "r6a-lvl-iso-b");

        await WoQa.RefusedAsync(await ChangeTypeAsync(b.Admin, wo, b.TypeRoutinePm, "Org B tries", x.Admin), HttpStatusCode.NotFound, null, "org B changes the type");
        Assert.Equal("safety_critical", await LevelAsync(x, wo));
    }
}
