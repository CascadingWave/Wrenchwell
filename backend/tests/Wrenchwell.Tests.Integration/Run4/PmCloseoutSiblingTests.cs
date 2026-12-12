using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R3Pm;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R3 (Developer, sibling path of the PMS-16 change in CloseoutService): a major PM finding completed together with "Needs more work"
/// (the R6b follow-up in the same request) makes exactly ONE follow-up, never one for the finding plus one for the request.
/// </summary>
public sealed class PmCloseoutSiblingTests(TestDatabase fx)
{
    [Fact] // PMS-16 AC3 + R6b F116: major finding with the "Needs more work" follow-up in the same closeout: one linked follow-up
    public async Task PMS16_AC3_GivenMajorFindingAndNeedsMoreWork_WhenCompleted_ThenExactlyOneFollowUp()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-major-needsmore");
        var view = await ActivateAsync(fx, c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(TodayIn(Chicago).AddDays(5)), lead: 14));
        var pm = R1b.Id(view);
        await SweepAsync(c.Org);
        var wo = Gid(Assert.Single(await OrdersAsync(fx, c.Org, pm)), "id");
        await ReadyAsync(c.Admin, wo);
        var body = await PmCloseoutAsync(c.Admin, wo, PmFindings.Major, "Shaft scored");
        body["followUp"] = new Dictionary<string, object?> { ["clientId"] = null, ["title"] = "Replace the shaft", ["description"] = null, ["priorityId"] = null };

        await R6aQa.OkOrCreatedAsync(await R6aQa.CompleteAsync(c.Admin, wo, body), "complete with major and needs more work");

        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.work_order WHERE parent_work_order_id = @w", ("w", wo)));
        Assert.Equal(PmFindings.Major, S(Assert.Single(await CyclesAsync(fx, c.Org, pm)), "finding_level"));
    }
}
