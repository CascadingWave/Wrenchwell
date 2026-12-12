using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Eq;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R5 (QA22, red first): F836 (ruling on F820, RS assets, conservative): the person-only guard (S27, F502, F783) also covers a MANUAL
/// return to service from an out-of-service episode that began idle. A crane in standby since 2026-09-01 is put out of service by hand
/// (2027-05-03) and an AI, rule, service account, system job, import or sync actor then sets it in_service through AssetService.ChangeStatusAsync:
/// refused 403 regulated_action_person_only with exactly ONE records.regulatedaction.refused row (the guard runs before the return gate, so no
/// assets.returntoservice.refused row), the crane stays out of service. Control: a person's return reaches the gate (409
/// return_to_service_inspection_required, RF_E RE1), never the person-only refusal. Synthetic data; R12EquipSupport world; fixed dates.
/// </summary>
public sealed class R5F836Tests(TestDatabase fx)
{
    public static TheoryData<ActorKind, string, string> NonPersons()
    {
        var d = new TheoryData<ActorKind, string, string>();
        foreach (var (k, s, db) in R12Rec.NonPersons()) d.Add(k, s, db);
        return d;
    }

    private async Task<(Eq E, Guid Crane)> IdleThenOutAsync(string key)
    {
        var e = await WorldAsync(fx, "f836" + key, Chi(2027, 5, 3, 8));
        var crane = await AssetAsync(fx, e, e.Crane, "Crane CR-83", "CR83");
        await R9Calc.OkAsync(await StatusAsync(e.X.AdminA, crane, "standby", "2026-09-01"), "set-up: standby since 2026-09-01");
        Now = Chi(2027, 5, 3, 9);
        await R9Calc.OkAsync(await R5.StatusAsync(e.X.AdminA, crane, new Dictionary<string, object?> { ["status"] = "out_of_service", ["reasonValueId"] = await R5aQa.ReasonAsync(fx, e.Org) }),
            "set-up: out of service by hand (an episode that began idle)");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, e.Org, crane));
        Now = Chi(2027, 5, 4, 9);
        return (e, crane);
    }

    [Theory] // F836: a non-person return to service from an out-of-service episode that began idle is 403 regulated_action_person_only with one refusal row; the crane stays out of service
    [MemberData(nameof(NonPersons))]
    public async Task F836_GivenIdleBegunOutOfService_WhenNonPersonReturns_ThenPersonOnly(ActorKind kind, string source, string dbKind)
    {
        var (e, crane) = await IdleThenOutAsync(dbKind[..2] + source[..2]);
        var rv = await R4Assets.RowVersionAsync(e.X.AdminA, crane);
        var seq = await R12Rec.SeqAsync(fx, e.Org);
        var actor = kind == ActorKind.User ? e.X.AdminAId : Guid.CreateVersion7();
        if (kind == ActorKind.ServiceAccount)
        {
            // Run 12 cluster G (disclosed amendment, F905): under F880 the asset is loaded under site visibility first and a service account is
            // site-evaluated; this random service account sees no site, so it gets exactly the unknown-id answer and no audit row (no oracle).
            var unknown = await R12Rec.InvokeAsync(e.Org, kind, actor, source, "AssetService", "ChangeStatusAsync", new { status = "in_service", rowVersion = rv }, [Guid.CreateVersion7()]);
            seq = await R12Rec.SeqAsync(fx, e.Org);
            var hidden = await R12Rec.InvokeAsync(e.Org, kind, actor, source, "AssetService", "ChangeStatusAsync", new { status = "in_service", rowVersion = rv }, [crane]);
            Assert.True(hidden is not null && unknown is not null, $"both refused: {R12Rec.Show(hidden)} / {R12Rec.Show(unknown)}");
            Assert.Equal(R12Rec.Show(unknown), R12Rec.Show(hidden));
            Assert.Empty(await R12Rec.AuditSinceAsync(fx, e.Org, seq));
            Assert.Equal("out_of_service", await AssetStatusAsync(fx, e.Org, crane));
            return;
        }
        var ex = await R12Rec.InvokeAsync(e.Org, kind, actor, source, "AssetService", "ChangeStatusAsync",
            new { status = "in_service", rowVersion = rv }, [crane]);
        Assert.True(R12Rec.IsPersonOnly(ex), $"{source} returns the crane: {R12Rec.Show(ex)}");
        await R12Rec.OneRefusalAsync(fx, e.Org, seq, dbKind, source + " returns an idle-begun out-of-service crane");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, e.Org, crane));
        Assert.DoesNotContain(await StatusEventsAsync(fx, e.Org, crane), x => x.StartsWith("in_service|", StringComparison.Ordinal));
    }

    [Fact] // F836 control: a person's manual return of the same crane reaches the return gate (409 return_to_service_inspection_required), not the person-only refusal
    public async Task F836_GivenIdleBegunOutOfService_WhenPersonReturns_ThenGateNotPersonOnly()
    {
        var (e, crane) = await IdleThenOutAsync("person");
        var body = await R9Calc.RefusedAsync(await StatusAsync(e.X.AdminA, crane, "in_service"), 409, InspectionRequired, null, "a person's return without the idle tiers");
        Assert.DoesNotContain(R12Rec.PersonOnly, body, StringComparison.Ordinal);
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, e.Org, crane));
    }
}
