using System.Net;
using System.Net.Http.Json;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15g;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R7, FDA-35 (equipment that supports a preventive control: a person-only protected flag; a failure on a flagged asset (a newly failed
/// step, a failure order, a failed inspection) sends ONE food_control_equipment_failure notice per source to the food safety role with the fixed
/// text and audits food.control.failure_noticed once; nothing for an unflagged asset or with the pack off; the failure itself is never blocked
/// (D4); isolation). Red first. Contract: R15g G1. RC8 (IWorkOrderFailureObserver), R7-6 (fixed text). The observer-throws case of AC2 needs
/// fault injection and is out of scope for the deterministic suite (QA role rule); it is covered by the structural savepoint check
/// (Run15RoundR7Tests). Synthetic data only; fixed dates (2027).
/// </summary>
public sealed class Run15R7ControlEquipmentTests(TestDatabase fx)
{
    private const string Seal = "Seal intact";
    private const string Gasket = "Gasket seated";
    private const string ParentType = "routine_pm"; // Run 15 R7 (disclosed amendment, F1700): a non-breakdown parent type

    private async Task<(E.W W, (Guid Id, ApiClient Client) Amara, R6Q.AssetRef Ps01)> FlaggedWorldAsync(string key, bool alsoPlant2 = false)
    {
        var w = await E.WorldAsync(fx, key, alsoPlant2: alsoPlant2);
        var amara = await E.FoodSafetyAsync(fx, w);
        var ps01 = await E.AssetAsync(fx, w, "Pasteurizer", "PS-01");
        await E.FlagOkAsync(w.Priya, ps01.Id, E.C(w, ControlFlag), "Holds the pasteurization step of the plan");
        return (w, amara, ps01);
    }

    private static async Task<(Guid Wo, Guid Step)> OrderWithStepAsync(TestDatabase fx, E.W w, R6Q.AssetRef asset, string label = Seal, string onFail = "none")
    {
        var t = await ChecklistAsync(w, "Pasteurizer check", R4aQa.Step("check", label, onFail: onFail), R4aQa.Step("check", Gasket));
        // Run 15 R7 (disclosed amendment, F1700): the parent order is made with a NON-breakdown type (routine_pm, closeout level routine) so it is
        // not itself a failure order under F1701 (the default type corrective is seeded at closeout level breakdown); only the step failure and
        // what is made from it are the failure event under test
        Assert.Equal(1L, await fx.CountAsync(w.Org, """
            SELECT count(*) FROM app.work_order_type_setting s JOIN app.config_list_value v ON v.org_id = s.org_id AND v.id = s.type_value_id
            WHERE s.type_value_id = @t AND s.closeout_level <> 'breakdown'
            """, ("t", await fx.ListValueAsync(w.Org, "Work order type", ParentType))));
        var body = R4aQa.With(await R6Q.OrderBodyAsync(fx, w.X, [asset], type: ParentType, title: "Pasteurizer check (R15 R7 QA)"), t);
        var wo = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.OpPostAsync(w.Priya, E.WorkOrders, body), "create the routine order with the check attached"));
        await R6Q.StartAsync(w.Priya, wo);
        return (wo, await R4aQa.StepIdAsync(w.Priya, wo, label));
    }

    [Fact] // FDA-35-AC1: a checklist step on PS-01 fails: Amara receives ONE notice with the fixed text, food.control.failure_noticed is audited once with the step id, and the step is saved as normal
    public async Task FDA35_AC1_GivenFlaggedAsset_WhenStepFails_ThenOneNoticeOneAuditAndSaved()
    {
        var (w, amara, ps01) = await FlaggedWorldAsync("35a1");
        var (wo, step) = await OrderWithStepAsync(fx, w, ps01);
        await R9Calc.OkAsync(await FailAsync(w.Priya, wo, step), "the step fails");
        Assert.Equal("failed", R9Calc.S(await StepViewAsync(w.Priya, wo, step), "result"));
        Assert.Equal(1L, await E.NoticesAsync(fx, w.Org, FailureNotice, amara.Id));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, FailureNoticed, step));
        var text = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, """
            SELECT to_jsonb(n)::text FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id WHERE t.code = @t
            """, ("t", FailureNotice)));
        Assert.Contains(text, n => n.Contains(FailureText, StringComparison.Ordinal) || n.Contains(FailureNotice, StringComparison.Ordinal));
        Assert.DoesNotContain(text, n => n.Contains("control failed", StringComparison.OrdinalIgnoreCase) || n.Contains("unsafe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // FDA-35-AC1: a step that offers a follow-up order on PS-01 fails and the order is created through the offered action: the order is created as normal and the food safety role is told exactly once for the one failure event (F1700/F1701)
    public async Task FDA35_AC1_GivenFollowUpStep_WhenFailed_ThenOrderCreatedAndNoticed()
    {
        var (w, amara, ps01) = await FlaggedWorldAsync("35a1f");
        var orders = await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order");
        var (wo, step) = await OrderWithStepAsync(fx, w, ps01, onFail: "follow_up");
        await R9Calc.OkAsync(await FailAsync(w.Priya, wo, step), "the step fails with a follow-up");
        // Run 15 R7 (disclosed amendment, F1700): onFail follow_up OFFERS the follow-up order (only out_of_service auto-creates), so the order is
        // created the way a user does, through the offered action; with F1701 (hand-made failure orders also notify, deduped per asset and source
        // event) the step failure and its follow-up order are ONE failure event: exactly one notice, never a duplicate
        Assert.Equal(orders + 1, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order"));
        var followUp = await R4aQa.FollowUpOkAsync(w.Priya, wo, step);
        Assert.Equal(orders + 2, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order"));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order WHERE id = @f AND source = 'failed_step'", ("f", followUp)));
        Assert.Equal(1L, await E.NoticesAsync(fx, w.Org, FailureNotice, amara.Id));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, FailureNoticed, step));
        Assert.Equal(1L, await AuditAsync(fx, w.Org, FailureNoticed));
    }

    [Fact] // FDA-35-AC2 (negative): no notice for an unflagged conveyor CV-4, and none for a flagged asset at a site where the food pack was switched off; the steps are saved
    public async Task FDA35_AC2_GivenUnflaggedOrPackOff_WhenStepFails_ThenNoNotice()
    {
        var (w, amara, _) = await FlaggedWorldAsync("35a2", alsoPlant2: true);
        var cv4 = await E.AssetAsync(fx, w, "Conveyor", "CV-4");
        var (wo, step) = await OrderWithStepAsync(fx, w, cv4);
        await R9Calc.OkAsync(await FailAsync(w.Priya, wo, step), "CV-4's step fails");

        var ps02 = await E.AssetAsync(fx, w, "Pasteurizer 2", "PS-02", w.Plant2);
        await E.FlagOkAsync(w.Priya, ps02.Id, E.C(w, ControlFlag), "Holds the pasteurization step of the plan");
        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Priya, w.PackId, "off", w.Plant2, "Plant 2 food lines closed"), "the food pack off at Plant 2");
        var (wo2, step2) = await OrderWithStepAsync(fx, w, ps02);
        await R9Calc.OkAsync(await FailAsync(w.Priya, wo2, step2), "PS-02's step fails with the pack off");

        Assert.Equal(0L, await E.NoticesOfTypeAsync(fx, w.Org, FailureNotice));
        Assert.Equal(0L, await AuditAsync(fx, w.Org, FailureNoticed));
        _ = amara;
    }

    [Fact] // FDA-35-AC3 (replay): the failed step re-recorded five times (two at once) sends nothing more; a second failed step of the same order sends its own notice: two notices in total, two audit rows, each naming its source
    public async Task FDA35_AC3_GivenReplayAndSecondSource_WhenRecorded_ThenOneNoticePerSource()
    {
        var (w, amara, ps01) = await FlaggedWorldAsync("35a3");
        var (wo, step) = await OrderWithStepAsync(fx, w, ps01);
        await R9Calc.OkAsync(await FailAsync(w.Priya, wo, step), "the step fails");
        var raced = await Task.WhenAll(FailAsync(w.Priya, wo, step), FailAsync(w.Priya.Clone(Host(fx)), wo, step));
        Assert.All(raced, r => Assert.True(E.Is2xx(r) || r.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed, $"a re-record answers 2xx, 409 or 412, never 500: {(int)r.StatusCode}"));
        for (var i = 0; i < 3; i++) await FailAsync(w.Priya, wo, step);
        Assert.Equal(1L, await E.NoticesAsync(fx, w.Org, FailureNotice, amara.Id));

        var gasket = await R4aQa.StepIdAsync(w.Priya, wo, Gasket);
        await R9Calc.OkAsync(await FailAsync(w.Priya, wo, gasket), "a second source fails");
        Assert.Equal(2L, await E.NoticesAsync(fx, w.Org, FailureNotice, amara.Id));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, FailureNoticed, step));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, FailureNoticed, gasket));
    }

    [Theory] // FDA-35-AC4 (negative): an automation rule, an import batch, an API key, a sync caller, a job and an AI setting the flag on CV-4 are each refused person-only with assets.packflag.refused; the flag is not set
    [MemberData(nameof(R4PackFlagTests.NonPersonKinds), MemberType = typeof(R4PackFlagTests))]
    public async Task FDA35_AC4_GivenNonPersonActor_WhenSettingFlag_ThenRefusedNotSet(ActorKind kind)
    {
        var w = await E.WorldAsync(fx, "35n" + (int)kind);
        var cv4 = await E.AssetAsync(fx, w, "Conveyor", "CV-4");
        var before = await E.AuditAsync(fx, w.Org, E.FlagRefused);
        var source = kind == ActorKind.SystemJob ? "import_batch" : "qa_" + kind.ToString().ToLowerInvariant();
        var ex = await R4P.AsActorAsync(w.Org, kind, source, "AssetService", "SetPackFlagAsync", cv4.Id, new { code = E.C(w, ControlFlag), note = "Set by the feed" });
        Assert.True(ex is CodedException { Status: 403 } c && (c.Code == E.ProtectedPersonOnly || c.Code == E.RegulatedPersonOnly), $"{kind}: person only: {ex?.GetType().Name} {ex?.Message}");
        Assert.Equal(before + 1, await E.AuditAsync(fx, w.Org, E.FlagRefused));
        Assert.Equal(0L, await E.LiveAsync(fx, w, cv4.Id, ControlFlag));
    }

    [Fact] // FDA-35-AC4: an API key (HTTP) setting the flag is 403 with one assets.packflag.refused row; Priya setting it with a reason succeeds; without a reason it is 422
    public async Task FDA35_AC4_GivenApiKeyThenPerson_WhenSettingFlag_ThenKeyRefusedPersonSets()
    {
        var w = await E.WorldAsync(fx, "35a4");
        var cv4 = await E.AssetAsync(fx, w, "Conveyor", "CV-4");
        var key = await R4P.MachineKeyAsync(w.X, "assets.view", "assets.edit");
        Assert.True(key is not null, "assets.edit is a machine scope");
        using var http = R4P.Machine(fx, key!);
        var res = await http.PostAsJsonAsync($"{AssetsApi}/{cv4.Id}/flags", new { code = E.C(w, ControlFlag), note = "Feed" });
        await E.PersonOnlyAsync(res, "an API key sets the control flag");
        Assert.Equal(0L, await E.LiveAsync(fx, w, cv4.Id, ControlFlag));
        await R9Calc.RefusedAsync(await E.SetFlagAsync(w.Priya, cv4.Id, E.C(w, ControlFlag), note: null), 422, null, null, "a person without a reason");
        await E.FlagOkAsync(w.Priya, cv4.Id, E.C(w, ControlFlag), "Carries the allergen changeover clean");
        Assert.Equal(1L, await E.LiveAsync(fx, w, cv4.Id, ControlFlag));
    }

    [Fact] // FDA-35-AC5 (isolation): a failure on Bravo's flagged asset tells only Bravo's food safety holder; Alpha's Amara gets nothing; Nadia cannot set the flag on Alpha's asset (unknown-id 404 body)
    public async Task FDA35_AC5_GivenBravoFailure_WhenNoticed_ThenOnlyBravoIsTold()
    {
        var (w, amara, ps01) = await FlaggedWorldAsync("35a5");
        var keep = Now;
        var b = await E.BravoAsync(fx, "35a5");
        Now = keep;
        var bsafety = await E.FoodSafetyAsync(fx, b, "Bea");
        var bps = await E.AssetAsync(fx, b, "Bravo pasteurizer", "BPS-1");
        await E.FlagOkAsync(b.Priya, bps.Id, E.C(b, ControlFlag), "Holds the pasteurization step of the plan");
        var (bwo, bstep) = await OrderWithStepAsync(fx, b, bps);
        await R9Calc.OkAsync(await FailAsync(b.Priya, bwo, bstep), "Bravo's step fails");
        Assert.Equal(1L, await E.NoticesAsync(fx, b.Org, FailureNotice, bsafety.Id));
        Assert.Equal(0L, await E.NoticesAsync(fx, w.Org, FailureNotice, amara.Id));
        Assert.Equal(0L, await E.NoticesOfTypeAsync(fx, w.Org, FailureNotice));
        await E.SameNotFoundAsync(() => E.SetFlagAsync(b.Priya, Guid.CreateVersion7(), E.C(b, ControlFlag)), () => E.SetFlagAsync(b.Priya, ps01.Id, E.C(b, ControlFlag)), "Nadia flags PS-01");
    }

    [Fact] // F1701 (spec 4.5 (a), WorkOrderFailures.IsFailureOrder): a person creates a work order by hand whose type's closeout level is breakdown on the flagged PS-01: the order is a failure order, so the food safety role gets exactly ONE notice and food.control.failure_noticed is audited once, naming the order
    public async Task F1701_GivenHandMadeBreakdownOrder_WhenCreatedOnControlEquipment_ThenOneFailureNotice()
    {
        var (w, amara, ps01) = await FlaggedWorldAsync("f1701");
        var wo = await E.OrderAsync(fx, w, ps01, title: "Pasteurizer holding tube leaking (F1701)");
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order WHERE id = @id AND source = 'manual' AND closeout_level = 'breakdown'", ("id", wo)));
        Assert.Equal(1L, await E.NoticesAsync(fx, w.Org, FailureNotice, amara.Id));
        Assert.Equal(1L, await AuditAsync(fx, w.Org, FailureNoticed));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, FailureNoticed, wo));
    }
}
