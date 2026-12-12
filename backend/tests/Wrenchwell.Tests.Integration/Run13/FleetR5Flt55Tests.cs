using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Automation;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run13.F13;
using static Wrenchwell.Tests.Integration.Run13.F5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using R7Rules = Wrenchwell.Tests.Integration.Run4.R7;

namespace Wrenchwell.Tests.Integration.Run13;

/// <summary>
/// Run 13 R5, FLT-55 (rules cannot act on regulated Fleet records; REUSE, ruling FL23: no pack-record trigger). The evaluator fails closed on
/// the unknown subject pack_record (AutomationEvaluator.cs:99) and denies every non-notify action on a regulated subject (:357), so most tests
/// are GUARDS that may be green on arrival. The dry-run route is POST /automation/rules/{id}/test (SA-59; the spec says "dry run"); an unknown
/// trigger is the existing 422 on triggerEvent (no dedicated code). Rule-sourced writes on a Fleet record go through the person-only guard
/// (source rule). Contract r5_contract.md item 8.
/// </summary>
public sealed class FleetR5Flt55Tests(TestDatabase fx)
{
    private const string DeniedRegulated = "denied_regulated";

    /// <summary>The evaluator's refusal of <paramref name="actionsJson"/> on the subject as a rule actor (the R6NoAutomationTests pattern; null = allowed).</summary>
    private static Task<string?> RefusalAsync(Guid org, string subjectType, Guid subject, Guid site, string actionsJson) =>
        JobServices.GetRequiredService<IUnitOfWork>().RunAsync(org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorKind = ActorKind.Rule;
            actor.ActorId = Guid.CreateVersion7();
            actor.ActorName = "QA rule";
            actor.Source = "rule";
            var ev = ActivatorUtilities.CreateInstance<AutomationEvaluator>(sp);
            var facts = await ev.FactsAsync(subjectType, subject, site, CancellationToken.None);
            var cfg = await EngineConfig.LoadAsync(ActivatorUtilities.CreateInstance<RuleLookup>(sp), CancellationToken.None);
            return await ev.ActionRefusalAsync(AutomationJson.Actions(actionsJson), facts, cfg, CancellationToken.None);
        });

    private static string One(string kind, string paramsJson = "{}") => $"[{{\"kind\":\"{kind}\",\"params\":{paramsJson}}}]";

    private async Task<(F2.Dv D, Guid Report)> DvirAsync(string key)
    {
        var d = await F2.DvirWorldAsync(fx, "r5-55" + key);
        await F2.MoveAsync(fx, d.W, At(3, 2, 18, 12));
        return (d, F2.IdOf(await F2.DefectReportAsync(d.Jamal, d.T114, F2.BrakeLeak)));
    }

    [Theory] // FLT-55-AC1 / AC2 matrix (guard): on the Fleet DVIR (subject pack_record) every non-notify action kind is denied_regulated; notify is allowed
    [InlineData("set_field", "{\"field\":\"outcome\",\"value\":\"repaired\"}")]
    [InlineData("assign", "{\"teamId\":\"00000000-0000-7000-8000-000000000001\"}")]
    [InlineData("create_work_order", "{\"templateId\":\"00000000-0000-7000-8000-000000000002\"}")]
    public async Task FLT55_AC1_GivenFleetDvirSubject_WhenNonNotifyAction_ThenDeniedRegulated(string kind, string p)
    {
        var (d, report) = await DvirAsync("m" + kind[..3]);
        Assert.Equal(DeniedRegulated, await RefusalAsync(d.Org, "pack_record", report, d.North, One(kind, p)));
    }

    [Fact] // FLT-55-AC3 allowed path (guard): notify on the Fleet DVIR subject is allowed (null refusal)
    public async Task FLT55_AC3_GivenFleetDvirSubject_WhenNotify_ThenAllowed()
    {
        var (d, report) = await DvirAsync("n");
        Assert.Null(await RefusalAsync(d.Org, "pack_record", report, d.North, "[{\"kind\":\"notify\",\"params\":{\"recipients\":\"supervisors\",\"message\":\"Brake defect (QA)\"}}]"));
    }

    [Fact] // FLT-55-AC1 (source acceptance, dry run; guard): a rule with set_field tested against the DVIR sample answers a refusal with reason denied_regulated (not a would-fire dry run), the DVIR is unchanged and the run log row carries denied_regulated
    public async Task FLT55_AC1_GivenDryRunOnDvir_WhenTested_ThenDeniedRegulatedLogged()
    {
        var (d, report) = await DvirAsync("dr");
        var rule = R9Calc.Id(await R9Calc.OkAsync(await R7Rules.CreateRuleAsync(d.Dana, R7Rules.Rule(R7Rules.Unique("Auto-certify brake defects"), R7Rules.EvCreated, null,
            [R7Rules.SetPriority("urgent")], [d.North])), "create the rule"));
        var res = await R7Rules.DryRunAsync(d.Dana, rule, subjectType: "pack_record", subjectId: report);
        var body = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode && body.Contains(DeniedRegulated, StringComparison.Ordinal), $"dry run on the DVIR: denied_regulated, got {(int)res.StatusCode} {body}");
        Assert.DoesNotContain("\"wouldFire\":true", body, StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(d.Org, "SELECT count(*) FROM app.automation_run WHERE rule_id = @r AND reason_code = 'denied_regulated'", ("r", rule)));
        Assert.Equal(1L, await F2.DvirCountAsync(fx, d.Org, d.T114));
    }

    [Fact] // FLT-55-AC2 (guard / red where a rule actor reaches a write that refuses with another code): rule-sourced sign of the DVIR slot answers 403 regulated_action_person_only with one refusal row of kind rule; a rule clearing the DVIR hold is refused person-only and the hold stays active
    public async Task FLT55_AC2_GivenRuleActor_WhenSigningOrLiftingHold_ThenRefused()
    {
        var (d, report) = await DvirAsync("a2");
        var seq = await R12Rec.SeqAsync(fx, d.Org);
        var sign = await R12Rec.InvokeAsync(d.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "RecordSignatureService", "SignAsync",
            new { slotNo = 1, recordVersion = 1, password = fx.Password }, [report]);
        Assert.True(R12Rec.IsPersonOnly(sign), "rule signs the DVIR: " + R12Rec.Show(sign));
        await R12Rec.OneRefusalAsync(fx, d.Org, seq, "rule", "rule signs the DVIR");
        var hold = Guid.Parse((await F2.HoldRowsAsync(fx, d.Org, d.T114))[0].Split('|')[0]);
        foreach (var method in new[] { "ClearAsync", "RestoreAsync" })
        {
            var ex = await R12Rec.InvokeAsync(d.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "HoldService", method, new { reason = "Rule lifts the hold (QA)", rowVersion = 1 }, [hold]);
            Assert.True(ex is CodedException { Status: 403 }, $"rule {method} on the DVIR hold: 403 person only, got {R12Rec.Show(ex)}");
        }

        Assert.True(await F2.ActiveHoldsAsync(fx, d.Org, d.T114) >= 1, "the hold stays active");
    }

    [Fact] // FLT-55-AC4 (guard): an administrator saves a rule on trigger "pack_record.created" -> 422 naming triggerEvent and no rule stored
    public async Task FLT55_AC4_GivenPackRecordTrigger_WhenRuleSaved_ThenUnknownTrigger()
    {
        var d = await F2.DvirWorldAsync(fx, "r5-55a4");
        var before = await fx.CountAsync(d.Org, "SELECT count(*) FROM app.automation_rule");
        var role = await fx.RoleIdAsync(d.Org, BaselineRoles.Supervisor);
        var res = await R7Rules.CreateRuleAsync(d.Dana, R7Rules.Rule(R7Rules.Unique("On DVIR created"), "pack_record.created", null, [R7Rules.NotifyRole(role)], [d.North]));
        var errors = await ErrorsAsync(res, "a pack-record trigger");
        Assert.True(errors.ContainsKey("triggerEvent"), "the refusal names triggerEvent: " + string.Join(", ", errors.Keys));
        Assert.Equal(before, await fx.CountAsync(d.Org, "SELECT count(*) FROM app.automation_rule"));
    }

    [Fact] // FLT-55-AC5 (guard): Bravo's administrator reads Alpha's rule and tests it -> unknown-id 404; NC1 Alpha's administrator reads it (200)
    public async Task FLT55_AC5_GivenBravo_WhenReadingAlphaRule_ThenUnknownId()
    {
        var d = await F2.DvirWorldAsync(fx, "r5-55a5");
        var role = await fx.RoleIdAsync(d.Org, BaselineRoles.Supervisor);
        var rule = R9Calc.Id(await R9Calc.OkAsync(await R7Rules.CreateRuleAsync(d.Dana, R7Rules.Rule(R7Rules.Unique("Notify shop lead on brakes"), R7Rules.EvCreated, null,
            [R7Rules.NotifyRole(role)], [d.North])), "Alpha rule"));
        var b = await BravoAsync(fx, "r5-55a5");
        await F2.SameNotFoundAsync(() => R7Rules.GetRuleAsync(b.AdminA, Guid.CreateVersion7()), () => R7Rules.GetRuleAsync(b.AdminA, rule), "Bravo reads Alpha's rule");
        Assert.True(Is404(await R7Rules.DryRunAsync(b.AdminA, rule, subjectId: Guid.CreateVersion7())), "Bravo tests Alpha's rule: 404");
        Assert.Equal(HttpStatusCode.OK, (await R7Rules.GetRuleAsync(d.Dana, rule)).StatusCode);
    }

    [Fact] // FLT-55-AC6 (guard): with app.automation_run inserts refused for the organization, the dry run of AC1 fails (no 2xx) and no run row exists
    public async Task FLT55_AC6_GivenRunLogInsertFails_WhenDryRun_ThenCallFails()
    {
        var (d, report) = await DvirAsync("a6");
        var rule = R9Calc.Id(await R9Calc.OkAsync(await R7Rules.CreateRuleAsync(d.Dana, R7Rules.Rule(R7Rules.Unique("Auto-certify"), R7Rules.EvCreated, null,
            [R7Rules.SetPriority("urgent")], [d.North])), "create the rule"));
        var res = await F2.WithInsertRefusedAsync(fx, "automation_run", d.Org, () => R7Rules.DryRunAsync(d.Dana, rule, subjectType: "pack_record", subjectId: report));
        Assert.False(res.IsSuccessStatusCode, "the dry run without its run row fails: " + (int)res.StatusCode);
        Assert.Equal(0L, await fx.CountAsync(d.Org, "SELECT count(*) FROM app.automation_run WHERE rule_id = @r", ("r", rule)));
    }
}
