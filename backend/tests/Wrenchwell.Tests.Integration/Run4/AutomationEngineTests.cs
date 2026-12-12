using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R7;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R7: the automation engine (PLT-56 actions and synthetic events, PLT-58 safeguards, loops, caps, imports and dry run, PLT-60 system
/// actor and provenance, PLT-61 kill switch, restart and retries, tenant isolation and site scope; Functional Spec Automation v1 sections 6.1-6.8,
/// 7.2, 11, 13; forks K133-K139). The job is driven by reflection with the shared shifted clock (Q6); every test owns its organization (Q8) and
/// runs one cycle after enabling (Q9). Contract and assumptions: <see cref="R7"/> Q1-Q11. Red until the round exists.
/// </summary>
public sealed class AutomationEngineTests(TestDatabase fx)
{
    private async Task<(R2Pm.Ctx C, Guid SupRole, R3bQa.U Sup)> SetupAsync(string key)
    {
        var c = await CtxAsync(fx, key);
        var sup = await UserAsync(fx, c, "SUP", "r7sup", c.Site);
        return (c, await SupervisorRoleAsync(fx, c), sup);
    }

    private static Dictionary<string, object?> WithConditions(Dictionary<string, object?> body, params Dictionary<string, object?>[] conditions) =>
        new(body) { ["conditions"] = conditions };

    // ============================================================================ PLT-56 actions

    [Fact] // PLT-56-AC1 / K135 / spec 6.2 / E13: "emergency created -> notify Supervisor": one notice per recipient who can view the record (a Site B-only supervisor is dropped), one executed run, automation.run.executed with actor kind rule; a routine order does not match
    public async Task PLT56_AC1_GivenNotifyRule_WhenEmergencyCreated_ThenOneNoticePerViewerAndOneRun()
    {
        var (c, supRole, sup) = await SetupAsync("notify");
        var supAll = await UserAsync(fx, c, "SUP", "r7supall");
        var supB = await UserAsync(fx, c, "SUP", "r7supb", c.Site2);
        var rule = R1b.Id(await EnabledAsync(c, WithConditions(OnCreated(c, [NotifyRole(supRole)]), Cond("priority", "eq", "emergency"))));

        var wo = await DraftAsync(c, priority: c.X.PrioEmergency);
        var routine = await DraftAsync(c);
        await CyclesAsync(c.Org, 2);

        var run = Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed));
        Assert.Equal(wo, SubjectId(run));
        Assert.Empty(await RunsOfAsync(fx, c.Org, rule, Executed, routine));
        Assert.Equal(1L, await NoticesAsync(fx, c.Org, sup.Id, NRuleNotify));
        Assert.Equal(1L, await NoticesAsync(fx, c.Org, supAll.Id, NRuleNotify));
        Assert.Equal(0L, await NoticesAsync(fx, c.Org, supB.Id, NRuleNotify));
        Assert.Equal(1L, await AuditByKindAsync(fx, c.Org, RunExecuted, Id(run), "rule"));

        await CyclesAsync(c.Org, 2); // a later cycle re-reads nothing: still one run and one notice each
        Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed));
        Assert.Equal(1L, await NoticesAsync(fx, c.Org, sup.Id, NRuleNotify));
    }

    [Fact] // PLT-56-AC4 / K133 / E19 / Q11: synthetic overdue at an Auckland site fires by the SITE-LOCAL date (at 06:00 local the UTC date is still the day before), once per (record, threshold, local date) - a repeat cycle the same local day and a restart add nothing - and re-arms on the next local date with a new deterministic event id
    public async Task PLT56_AC4_GivenOverdueOrderInAnotherZone_WhenSynthesised_ThenSiteLocalDateOncePerDayAndReArms()
    {
        var c = await CtxAsync(fx, "overdue");
        await R1b.SetSiteZoneSqlAsync(fx, c.Site2, Auckland);
        var sup = await UserAsync(fx, c, "SUP", "r7supnz", c.Site2);
        var supRole = await SupervisorRoleAsync(fx, c);
        var x = Today(Auckland).AddDays(2);
        var wo = await ApprovedAsync(c, site2: true);
        await DueAsync(fx, wo, x.AddDays(-3));
        var rule = R1b.Id(await EnabledAsync(c, Rule(Unique("Overdue 3 days"), EvOverdue, [Cond("overdue_days", "gte", 3)], [NotifyRole(supRole)], [c.Site2])));

        await JobAsync(c.Org, At(Auckland, x.AddDays(-1), 23)); // local overdue 2
        Assert.Empty(await RunsOfAsync(fx, c.Org, rule, Executed));

        await JobAsync(c.Org, At(Auckland, x, 6)); // local overdue 3 (UTC overdue 2)
        var first = Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed, wo));
        await JobAsync(c.Org, At(Auckland, x, 20));
        await JobAsync(c.Org, At(Auckland, x, 6)); // a restart replays the same moment
        Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed, wo));
        Assert.Equal(1L, await NoticesAsync(fx, c.Org, sup.Id, NRuleNotify));

        await JobAsync(c.Org, At(Auckland, x.AddDays(1), 6));
        var runs = await RunsOfAsync(fx, c.Org, rule, Executed, wo);
        Assert.Equal(2, runs.Length);
        Assert.False(string.IsNullOrEmpty(EventRef(first)), $"the synthetic event carries a deterministic id: {first.ToJsonString()}");
        Assert.NotEqual(EventRef(runs[0]), EventRef(runs[1]));
    }

    [Fact] // PLT-56 / K135 / PLT-60-AC1 / E17: "order held -> create work order from template": the new order is Draft, source rule, linked to the origin (parent), created_by_rule_run_id = the run, type from the template; its created audit row is actor kind rule named "Rule R-nnnn <name>" carrying the run id; the header shows the rule code and name; a second hold of the same origin is deduped (no second order)
    public async Task PLT56_GivenCreateWorkOrderRule_WhenOriginHeldTwice_ThenOneDraftOrderWithProvenanceAndDedupe()
    {
        var c = await CtxAsync(fx, "createwo");
        var template = await WoTemplateAsync(c);
        var name = Unique("Held follow-up");
        var view = await EnabledAsync(c, Rule(name, EvHeld, [], [CreateWo(template)], [c.Site]));
        var rule = R1b.Id(view);
        var code = S(view, "code")!;

        var origin = await OnHoldAsync(fx, c);
        await CyclesAsync(c.Org, 3);

        var run = Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed, origin));
        var made = Assert.Single(await RuleMadeOrdersAsync(fx, c.Org));
        var madeId = Id(made);
        Assert.Equal("draft", S(made, "status"));
        Assert.Equal("rule", S(made, "source"));
        Assert.Equal(origin.ToString(), S(made, "parent_work_order_id"));
        Assert.Equal(Id(run).ToString(), S(made, "created_by_rule_run_id"));
        Assert.Equal(c.X.TypeInspection.ToString(), S(made, "type_id"));

        Assert.Equal(1L, await AuditByKindAsync(fx, c.Org, WorkOrderEvents.Created, madeId, "rule"));
        Assert.Equal(0L, await HumanRowsOnAsync(fx, c.Org, madeId, WorkOrderEvents.Created));
        var rows = await RuleRowsOnAsync(fx, c.Org, madeId);
        Assert.Contains($"Rule {code}", rows, StringComparison.Ordinal);
        Assert.Contains(name, rows, StringComparison.Ordinal);
        Assert.True(await ProvenanceAsync(fx, c.Org, madeId, Id(run)), $"the rule's audit row carries the run id as provenance: {rows}");
        var header = (await WoQa.ViewAsync(c.Admin, madeId)).ToJsonString();
        Assert.Contains(code, header, StringComparison.Ordinal);
        Assert.Contains(name, header, StringComparison.Ordinal);
        Assert.DoesNotContain("Ada Admin", header, StringComparison.Ordinal);

        await ReleaseAndHoldAgainAsync(fx, c, origin);
        await CyclesAsync(c.Org, 3);
        Assert.Single(await RuleMadeOrdersAsync(fx, c.Org));
        Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed, origin));
    }

    [Fact] // K135 / spec 6.2: assign to a TEAM: the order gets the team assignment, assigned by the system actor (never a person), audited with actor kind rule
    public async Task K135_GivenAssignRule_WhenOrderCreated_ThenTeamAssignedBySystemActor()
    {
        var c = await CtxAsync(fx, "assign");
        var team = await TeamAsync(c);
        var rule = R1b.Id(await EnabledAsync(c, OnCreated(c, [AssignTeam(team)])));

        var wo = await DraftAsync(c);
        await CyclesAsync(c.Org, 2);

        Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed, wo));
        Assert.Equal(1L, await TeamAssignmentsAsync(fx, c.Org, wo, team));
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.work_order_assignment WHERE work_order_id = @w AND assigned_by = @s", ("w", wo), ("s", SystemActor.Id)));
        // Developer fix (R7 build): the Run 3 assignment event is written on the assignment row (entity work_order_assignment, spec 6.2 AS1) and names the
        // order in its payload, so the rule's assignment audit row is found by the order id there (actor kind rule), not by entity_id
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND actor_kind = 'rule' AND new_value->>'work_order_id' = @w",
            ("a", WorkOrderEvents.AssignmentAssigned), ("w", wo.ToString())));
    }

    [Fact] // K135 / spec 6.2 (R-A3): set_field priority RAISES routine to urgent on a non-safety order; the change is audited with actor kind rule
    public async Task K135_GivenSetPriorityRule_WhenOrderCreated_ThenPriorityRaisedByRule()
    {
        var c = await CtxAsync(fx, "raise");
        var rule = R1b.Id(await EnabledAsync(c, OnCreated(c, [SetPriority("urgent")], "corrective")));

        var wo = await DraftAsync(c);
        await CyclesAsync(c.Org, 2);

        Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed, wo));
        Assert.Equal("urgent", await PriorityCodeAsync(fx, c.Org, wo));
        Assert.False(string.IsNullOrEmpty(await RuleRowsOnAsync(fx, c.Org, wo)), "the field change is audited with actor kind rule");
    }

    [Fact] // PLT-56-AC5 / PLT-58-AC6 / K136 (RS tenant isolation): a rule in A never evaluates B's events (B's cycle and A's cycle after a B event write nothing in A); control: an A event runs
    public async Task PLT56_AC5_GivenRuleInA_WhenEventInB_ThenNothingInA_AndAEventRuns()
    {
        var (a, supRole, _) = await SetupAsync("tenant-a");
        var b = await CtxAsync(fx, "tenant-b");
        var rule = R1b.Id(await EnabledAsync(a, OnCreated(a, [NotifyRole(supRole)])));

        var bOrder = await DraftAsync(b);
        await CyclesAsync(b.Org, 2);
        await CyclesAsync(a.Org, 2);

        Assert.Empty(await RunRowsAsync(fx, a.Org, rule));
        Assert.Empty(await OrgRunRowsAsync(fx, b.Org));
        Assert.DoesNotContain(await OrgRunRowsAsync(fx, a.Org), r => SubjectId(r) == bOrder);

        var aOrder = await DraftAsync(a);
        await CyclesAsync(a.Org, 2);
        Assert.Single(await RunsOfAsync(fx, a.Org, rule, Executed, aOrder));
    }

    [Fact] // PLT-60-AC5 / K136 / E7 (RS): a Site A rule never acts on a Site B record (the system actor sees every site, the engine checks): no executed run and no change; a logged row is skipped denied_scope
    public async Task PLT60_AC5_GivenSiteARule_WhenSiteBOrderCreated_ThenSkippedOutOfScopeAndUnchanged()
    {
        var c = await CtxAsync(fx, "scope");
        var rule = R1b.Id(await EnabledAsync(c, OnCreated(c, [SetPriority("urgent")], sites: [c.Site])));

        var siteB = await DraftAsync(c, site2: true);
        await CyclesAsync(c.Org, 2);

        Assert.Empty(await RunsOfAsync(fx, c.Org, rule, Executed));
        Assert.All(await RunsOfAsync(fx, c.Org, rule, subject: siteB), r => Assert.Equal(DeniedScope, Reason(r)));
        Assert.Equal("routine", await PriorityCodeAsync(fx, c.Org, siteB));
    }

    // ============================================================================ PLT-58 loops, depth, caps, imports, dry run, deny list

    [Fact] // PLT-58-AC1 / spec 6.4 / E1: "order created -> create work order": the rule's own follow-up does not trigger it again; the second evaluation is loop_blocked and audited automation.run.loopblocked; exactly one rule-made order
    public async Task PLT58_AC1_GivenSelfTriggeringRule_WhenItCreatesFollowUp_ThenLoopBlockedAndOneOrder()
    {
        var c = await CtxAsync(fx, "loop");
        var template = await WoTemplateAsync(c, type: c.X.TypeCorrective);
        var rule = R1b.Id(await EnabledAsync(c, OnCreated(c, [CreateWo(template)])));

        var origin = await DraftAsync(c);
        await CyclesAsync(c.Org, 4);

        var made = Assert.Single(await RuleMadeOrdersAsync(fx, c.Org));
        Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed, origin));
        var blocked = Assert.Single(await RunsOfAsync(fx, c.Org, rule, LoopBlocked));
        Assert.Equal(Id(made), SubjectId(blocked));
        Assert.Equal(1L, await AuditByKindAsync(fx, c.Org, RunLoopBlocked, Id(blocked), "rule"));
        Assert.Contains(rule.ToString(), Text(blocked["chain_rule_ids"]), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // PLT-58 decision / K132 / K136: depth from rule data: with depth_cap 1 a second rule fired by the first rule's order is loop_blocked; control (another organization, default depth_cap 3): the same chain executes
    public async Task PLT58_GivenDepthCapFromRuleData_WhenChainReachesCap_ThenLoopBlocked_AndDefaultCapExecutes()
    {
        async Task<(Guid Second, Guid Made, R2Pm.Ctx C)> ChainAsync(string key, int? cap)
        {
            var (c, supRole, _) = await SetupAsync(key);
            if (cap is { } v) await EngineRulesAsync(fx, c, ("depth_cap", v));
            var template = await WoTemplateAsync(c, type: c.X.TypeInspection);
            await EnabledAsync(c, OnCreated(c, [CreateWo(template)], "corrective"));
            var second = R1b.Id(await EnabledAsync(c, OnCreated(c, [NotifyRole(supRole)], "inspection")));
            await DraftAsync(c);
            await CyclesAsync(c.Org, 4);
            return (second, Id(Assert.Single(await RuleMadeOrdersAsync(fx, c.Org))), c);
        }

        var capped = await ChainAsync("depth-1", 1);
        Assert.Empty(await RunsOfAsync(fx, capped.C.Org, capped.Second, Executed));
        Assert.Single(await RunsOfAsync(fx, capped.C.Org, capped.Second, LoopBlocked, capped.Made));

        var control = await ChainAsync("depth-3", null);
        Assert.Single(await RunsOfAsync(fx, control.C.Org, control.Second, Executed, control.Made));
    }

    [Fact] // PLT-58-AC4 / spec 6.5 / E2 / K132: with tenant_rate_per_minute 5, eight events in one minute give 5 executed and 3 throttled (tenant_cap) rows, each throttled run audited, ONE automation_throttle_alert to the administrators, and the throttled events are not replayed
    public async Task PLT58_AC4_GivenTenantCap_WhenEventsExceedIt_ThenThrottledRowsOneAlertNoReplay()
    {
        var (c, supRole, _) = await SetupAsync("tenantcap");
        await EngineRulesAsync(fx, c, ("tenant_rate_per_minute", 5), ("rule_rate_per_minute", 100));
        var rule = R1b.Id(await EnabledAsync(c, OnCreated(c, [NotifyRole(supRole)])));

        for (var i = 0; i < 8; i++) await DraftAsync(c, title: $"Burst order {i} (QA R7)");
        await JobAsync(c.Org);

        Assert.Equal(5, (await RunsOfAsync(fx, c.Org, rule, Executed)).Length);
        var throttled = await RunsOfAsync(fx, c.Org, rule, Throttled);
        Assert.Equal(3, throttled.Length);
        Assert.All(throttled, r => Assert.Equal("tenant_cap", Reason(r)));
        foreach (var t in throttled) Assert.Equal(1L, await AuditByKindAsync(fx, c.Org, RunThrottled, Id(t), "rule"));
        Assert.Equal(1L, await NoticesAsync(fx, c.Org, c.X.O.Org.AdminId, NThrottle));

        await CyclesAsync(c.Org, 2);
        Assert.Equal(5, (await RunsOfAsync(fx, c.Org, rule, Executed)).Length);
        Assert.Equal(3, (await RunsOfAsync(fx, c.Org, rule, Throttled)).Length);
        Assert.Equal(1L, await NoticesAsync(fx, c.Org, c.X.O.Org.AdminId, NThrottle));
    }

    [Fact] // spec 6.5 / K132: the per-rule cap (rule_rate_per_minute 2) throttles the third and fourth events of one rule with reason rule_cap
    public async Task K132_GivenRuleCap_WhenOneRuleExceedsIt_ThenRuleCapThrottled()
    {
        var (c, supRole, _) = await SetupAsync("rulecap");
        await EngineRulesAsync(fx, c, ("tenant_rate_per_minute", 100), ("rule_rate_per_minute", 2));
        var rule = R1b.Id(await EnabledAsync(c, OnCreated(c, [NotifyRole(supRole)])));

        for (var i = 0; i < 4; i++) await DraftAsync(c, title: $"Rule cap order {i} (QA R7)");
        await JobAsync(c.Org);

        Assert.Equal(2, (await RunsOfAsync(fx, c.Org, rule, Executed)).Length);
        var throttled = await RunsOfAsync(fx, c.Org, rule, Throttled);
        Assert.Equal(2, throttled.Length);
        Assert.All(throttled, r => Assert.Equal("rule_cap", Reason(r)));
    }

    [Fact] // PLT-58-AC5 / spec 6.3 / E16 / Q10: an import-sourced created event does not trigger a rule without the opt-in (no executed run; a logged row is skipped import_excluded); a rule WITH include_imports executes on it
    public async Task PLT58_AC5_GivenImportEvent_WhenRuleHasNoOptIn_ThenNotFired_AndOptInFires()
    {
        var (c, supRole, _) = await SetupAsync("imports");
        var plain = R1b.Id(await EnabledAsync(c, OnCreated(c, [NotifyRole(supRole)], name: Unique("No imports"))));
        var optIn = R1b.Id(await EnabledAsync(c, OnCreated(c, [NotifyRole(supRole)], name: Unique("With imports"), includeImports: true)));

        var imported = await ImportSourcedOrderAsync(fx, c);
        await CyclesAsync(c.Org, 2);

        Assert.Empty(await RunsOfAsync(fx, c.Org, plain, Executed, imported));
        Assert.All(await RunsOfAsync(fx, c.Org, plain, subject: imported), r => Assert.Equal(ImportExcluded, Reason(r)));
        Assert.Single(await RunsOfAsync(fx, c.Org, optIn, Executed, imported));
    }

    [Fact] // PLT-58-AC3 / K139 / RN7 / E26: a dry run of a DRAFT rule (create order, raise priority, notify) on a chosen record writes ONLY a dry_run run row and the audits automation.rule.tested + automation.run.dryrun; no order, no notice, no field change; the answer lists the would-do actions
    public async Task PLT58_AC3_GivenDraftRule_WhenDryRunOnRecord_ThenOnlyDryRunRowWritten()
    {
        var (c, supRole, _) = await SetupAsync("dryrun");
        var template = await WoTemplateAsync(c);
        var rule = R1b.Id(await CreateRuleOkAsync(c.Admin, OnCreated(c, [CreateWo(template), SetPriority("urgent"), NotifyRole(supRole)])));
        var wo = await DraftAsync(c);
        var orders = await OrderCountAsync(fx, c.Org);
        var notices = await NotificationCountAsync(fx, c.Org);

        var res = await DryRunAsync(c.Admin, rule, subjectId: wo);
        var text = await R1b.StatusAsync(res, HttpStatusCode.OK, "dry run on a record");

        foreach (var kind in new[] { "create_work_order", "set_field", "notify" }) Assert.Contains(kind, text, StringComparison.Ordinal);
        var run = Assert.Single(await RunRowsAsync(fx, c.Org, rule));
        Assert.Equal(DryRun, Outcome(run));
        Assert.Equal(orders, await OrderCountAsync(fx, c.Org));
        Assert.Equal(notices, await NotificationCountAsync(fx, c.Org));
        Assert.Equal("routine", await PriorityCodeAsync(fx, c.Org, wo));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, RuleTested, rule));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, RunDryRun, Id(run)));
        Assert.Equal("draft", S(await RuleRowAsync(fx, c.Org, rule), "state"));
    }

    [Fact] // K139: a dry run against a real past event (its audit row id) evaluates the current version and writes only a dry_run row; the event is not consumed as a real run later (the rule is not enabled)
    public async Task K139_GivenPastEvent_WhenDryRunByAuditId_ThenOnlyDryRunRow()
    {
        var (c, supRole, _) = await SetupAsync("dryrun-event");
        var rule = R1b.Id(await CreateRuleOkAsync(c.Admin, OnCreated(c, [SetPriority("urgent")])));
        var wo = await DraftAsync(c);
        var auditId = await AuditRowIdAsync(fx, c.Org, WorkOrderEvents.Created, wo);

        await R1b.StatusAsync(await DryRunAsync(c.Admin, rule, eventAuditId: auditId), HttpStatusCode.OK, "dry run on a past event");
        await CyclesAsync(c.Org, 2);

        var run = Assert.Single(await RunRowsAsync(fx, c.Org, rule));
        Assert.Equal(DryRun, Outcome(run));
        Assert.Equal("routine", await PriorityCodeAsync(fx, c.Org, wo));
    }

    [Fact] // PLT-58-AC2 / K138 / spec 6.7.2 / E3 (RS): on a REGULATED order (type closeout level regulated_inspection) a set_field rule is skipped denied_regulated and the order is unchanged; a notify rule on the same event executes (notify only reads)
    public async Task PLT58_AC2_GivenRegulatedOrder_WhenRulesFire_ThenChangeDeniedRegulated_AndNotifyAllowed()
    {
        var (c, supRole, sup) = await SetupAsync("regulated");
        await WoQa.SetTypeAsync(c.Admin, c.X.TypeInspection, closeoutLevel: "regulated_inspection");
        var change = R1b.Id(await EnabledAsync(c, OnCreated(c, [SetPriority("urgent")], "inspection", name: Unique("Raise regulated"))));
        var notify = R1b.Id(await EnabledAsync(c, OnCreated(c, [NotifyRole(supRole)], "inspection", name: Unique("Notify regulated"))));

        var wo = await DraftAsync(c, type: c.X.TypeInspection);
        Assert.Equal("regulated_inspection", S(await OrderRowAsync(fx, c.Org, wo), "closeout_level")); // precondition
        await CyclesAsync(c.Org, 2);

        Assert.Empty(await RunsOfAsync(fx, c.Org, change, Executed));
        var denied = Assert.Single(await RunsOfAsync(fx, c.Org, change, Skipped, wo));
        Assert.Equal(DeniedRegulated, Reason(denied));
        Assert.Equal(1L, await AuditByKindAsync(fx, c.Org, RunSkipped, Id(denied), "rule"));
        Assert.Equal("routine", await PriorityCodeAsync(fx, c.Org, wo));
        Assert.Single(await RunsOfAsync(fx, c.Org, notify, Executed, wo));
        Assert.Equal(1L, await NoticesAsync(fx, c.Org, sup.Id, NRuleNotify));
    }

    [Fact] // PLT-58-AC2 / spec 6.7.4 / E5: "set priority Low" on a SAFETY-flagged order is skipped denied_safeguard and the priority stays urgent
    public async Task PLT58_AC2_GivenSafetyOrder_WhenRuleLowersPriority_ThenDeniedSafeguardAndUnchanged()
    {
        var c = await CtxAsync(fx, "safety");
        var rule = R1b.Id(await EnabledAsync(c, WithConditions(OnCreated(c, [SetPriority("low")]), Cond("safety", "eq", true))));

        var wo = await DraftAsync(c, priority: c.X.PrioUrgent, safety: true);
        Assert.True((bool?)(await OrderRowAsync(fx, c.Org, wo))["safety_flag"] ?? false, "precondition: the order on the safety-critical asset is safety-flagged");
        await CyclesAsync(c.Org, 2);

        Assert.Empty(await RunsOfAsync(fx, c.Org, rule, Executed));
        Assert.Equal(DeniedSafeguard, Reason(Assert.Single(await RunsOfAsync(fx, c.Org, rule, Skipped, wo))));
        Assert.Equal("urgent", await PriorityCodeAsync(fx, c.Org, wo));
    }

    public static TheoryData<string> ForbiddenAtRun =>
    [
        """[{"kind":"set_field","params":{"field":"status","value":"closed"}}]""",
        """[{"kind":"set_field","params":{"field":"due_date","value":"2031-01-01"}}]""",
    ];

    // Gate 4 G4-B4 (disclosed edit by the stream 2 fix builder): M057 ck_automation_rule_version_set_field now refuses a status or due-date set_field
    // in the version itself, so the set-up write this test used (SQL, triggers off) is refused 23514 and the version keeps its notify action. The
    // engine's run-time refusal of such a field (the code safeguard behind the CHECK) stays covered below by calling the evaluator's refusal check
    // with the forbidden action directly (the only path left by which one could reach it).
    [Theory] // K138 / spec 6.7.1 / 6.7.3 / G4-B4: a set_field the catalog would refuse at save (status, due date) cannot reach a version even by SQL with triggers off (M057 ck_automation_rule_version_set_field, 23514; an approve, close or sign kind is M055 ck_automation_rule_version_actions); the engine's own refusal check still answers denied_safeguard for it; the order is unchanged and the rule's notify still runs
    [MemberData(nameof(ForbiddenAtRun))]
    public async Task K138_GivenForbiddenActionInVersion_WhenEngineRuns_ThenDeniedAndOrderUnchanged(string actions)
    {
        var (c, supRole, _) = await SetupAsync("denyrun");
        var rule = R1b.Id(await EnabledAsync(c, OnCreated(c, [NotifyRole(supRole)])));
        var ex = await Assert.ThrowsAnyAsync<Npgsql.PostgresException>(() =>
            fx.SuperExecWithoutTriggersAsync("UPDATE app.automation_rule_version SET actions = @a::jsonb WHERE rule_id = @r", ("a", actions), ("r", rule)));
        Assert.Equal("23514", ex.SqlState);

        var wo = await DraftAsync(c);
        await CyclesAsync(c.Org, 2);

        var action = Assert.Single(Wrenchwell.Modules.Automation.AutomationJson.Actions(actions));
        var refusal = await fx.RunAsync(c.Org, async sp =>
        {
            var evaluator = sp.GetRequiredService<Wrenchwell.Modules.Automation.AutomationEvaluator>();
            var cfg = await Wrenchwell.Modules.Automation.EngineConfig.LoadAsync(sp.GetRequiredService<Wrenchwell.Data.RuleLookup>(), CancellationToken.None);
            var facts = await evaluator.FactsAsync("work_order", wo, null, CancellationToken.None);
            return await evaluator.ActionRefusalAsync([action], facts, cfg, CancellationToken.None);
        });
        Assert.Equal(DeniedSafeguard, refusal);
        Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed, wo)); // the stored version is still the notify one
        var row = await OrderRowAsync(fx, c.Org, wo);
        Assert.Equal("draft", S(row, "status"));
        Assert.Null(row["due_date"]);
    }

    // ============================================================================ PLT-60 system actor

    [Fact] // PLT-60-AC2 / AC4 / spec 6.6: the Administrator who saved and enabled the rule is deactivated; the rule still runs, as the system actor: the assignment is by the system actor, the audit rows on the order are actor kind rule, none carries the saving administrator's id
    public async Task PLT60_AC2_GivenSavingAdminDeactivated_WhenRuleFires_ThenRunsAsSystemActor()
    {
        var c = await CtxAsync(fx, "saver");
        var saver = await UserAsync(fx, c, "ADM", "r7saver");
        var team = await TeamAsync(c);
        var rule = R1b.Id(await EnabledAsync(c, OnCreated(c, [AssignTeam(team)]), saver.Client));
        await R3Pm.DeactivateAsync(c.Admin, saver.Id);

        var wo = await DraftAsync(c);
        await CyclesAsync(c.Org, 2);

        Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed, wo));
        Assert.Equal(1L, await TeamAssignmentsAsync(fx, c.Org, wo, team));
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.work_order_assignment WHERE work_order_id = @w AND assigned_by = @u", ("w", wo), ("u", saver.Id)));
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @w AND actor_id = @u", ("w", wo), ("u", saver.Id)));
        Assert.DoesNotContain(saver.Name, await RuleRowsOnAsync(fx, c.Org, wo), StringComparison.Ordinal);
    }

    [Fact] // PLT-60-AC3: a rule renamed after it made a record keeps its code; the old record still resolves to it by code (the header shows the code; the run keeps the code)
    public async Task PLT60_AC3_GivenRenamedRule_WhenOldRecordOpened_ThenResolvesByCode()
    {
        var c = await CtxAsync(fx, "rename");
        var template = await WoTemplateAsync(c);
        var body = Rule(Unique("Before rename"), EvHeld, [], [CreateWo(template)], [c.Site]);
        var view = await EnabledAsync(c, body);
        var rule = R1b.Id(view);
        var code = S(view, "code")!;
        await OnHoldAsync(fx, c);
        await CyclesAsync(c.Org, 3);
        var made = Id(Assert.Single(await RuleMadeOrdersAsync(fx, c.Org)));

        var renamed = await PutRuleOkAsync(c.Admin, rule, new Dictionary<string, object?>(body) { ["name"] = Unique("After rename") });

        Assert.Equal(code, S(renamed, "code"));
        Assert.Contains(code, (await WoQa.ViewAsync(c.Admin, made)).ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(code, S(await RuleRowAsync(fx, c.Org, rule), "code"));
    }

    // ============================================================================ PLT-61 kill switch, restart, retries

    [Fact] // PLT-61-AC1 / spec 6.8 / E9 / K136: pause -> the next cycles run nothing, the log notes the pause ONCE (skipped engine_paused), automation.engine.paused is audited and the administrators are notified; resume is audited, the dropped events are not replayed, a new event runs
    public async Task PLT61_AC1_GivenKillSwitch_WhenPausedThenResumed_ThenNothingRunsOneNoteNoReplay()
    {
        var (c, supRole, _) = await SetupAsync("kill");
        var first = R1b.Id(await EnabledAsync(c, OnCreated(c, [NotifyRole(supRole)], name: Unique("Kill one"))));
        var second = R1b.Id(await EnabledAsync(c, OnCreated(c, [SetPriority("urgent")], name: Unique("Kill two"))));

        await SetEngineOkAsync(c.Admin, true);
        var state = await R1b.OkAsync(await EngineAsync(c.Admin), "GET engine");
        Assert.True((bool?)state["paused"] ?? false, $"the engine reports paused: {state.ToJsonString()}");
        Assert.Equal(1L, await OrgAuditAsync(fx, c.Org, EnginePaused));
        Assert.True(await NoticesAsync(fx, c.Org, c.X.O.Org.AdminId, NEnginePaused) >= 1, "Ada is notified of the pause");
        Assert.True(await NoticesAsync(fx, c.Org, c.X.O.Admin2Id, NEnginePaused) >= 1, "Bea is notified of the pause");

        var dropped1 = await DraftAsync(c);
        var dropped2 = await DraftAsync(c);
        await CyclesAsync(c.Org, 3);

        Assert.Empty(await RunsOfAsync(fx, c.Org, first, Executed));
        Assert.Empty(await RunsOfAsync(fx, c.Org, second, Executed));
        var notes = (await OrgRunRowsAsync(fx, c.Org)).Where(r => Reason(r) == EnginePausedReason).ToList();
        Assert.Single(notes);
        Assert.Equal(Skipped, Outcome(notes[0]));
        Assert.Equal("routine", await PriorityCodeAsync(fx, c.Org, dropped1));

        await SetEngineOkAsync(c.Admin, false);
        Assert.Equal(1L, await OrgAuditAsync(fx, c.Org, EngineResumed));
        await CyclesAsync(c.Org, 2);
        Assert.Empty(await RunsOfAsync(fx, c.Org, second, Executed, dropped1));
        Assert.Empty(await RunsOfAsync(fx, c.Org, second, Executed, dropped2));
        Assert.Equal("routine", await PriorityCodeAsync(fx, c.Org, dropped2));

        var fresh = await DraftAsync(c);
        await CyclesAsync(c.Org, 2);
        Assert.Single(await RunsOfAsync(fx, c.Org, second, Executed, fresh));
        Assert.Equal("urgent", await PriorityCodeAsync(fx, c.Org, fresh));
    }

    [Fact] // PLT-61-AC6 / AC5: A's kill switch does not stop B (B's rule runs, B's engine state reads running); a user with automation.enable but not administer gets 403 on the switch
    public async Task PLT61_AC6_GivenAPaused_WhenBEventOccurs_ThenBRuns_AndEnableOnlyUserGets403()
    {
        var (a, _, _) = await SetupAsync("kill-a");
        var b = await CtxAsync(fx, "kill-b");
        var bRule = R1b.Id(await EnabledAsync(b, OnCreated(b, [SetPriority("urgent")])));
        await SetEngineOkAsync(a.Admin, true);

        var bOrder = await DraftAsync(b);
        await CyclesAsync(b.Org, 2);

        Assert.Single(await RunsOfAsync(fx, b.Org, bRule, Executed, bOrder));
        Assert.False((bool?)(await R1b.OkAsync(await EngineAsync(b.Admin), "B GET engine"))["paused"] ?? false, "B's engine is running");

        var enabler = await RoleUserAsync(fx, a, "enableonly", [], "automation.view", "automation.enable");
        await R1b.StatusAsync(await SetEngineAsync(enabler.Client, false), HttpStatusCode.Forbidden, "resume without automation.administer");
        Assert.Equal(0L, await OrgAuditAsync(fx, a.Org, EngineResumed));
    }

    [Fact] // PLT-61-AC2 / spec 2.6 / E10: a two-action run (assign team, then notify) interrupted after action 1 (the notifier fails) resumes at action 2 on a later cycle: the assignment is not repeated, exactly one notice is sent, the run ends executed with both actions done
    public async Task PLT61_AC2_GivenRunInterruptedAfterFirstAction_WhenWorkerRestarts_ThenSecondCompletesFirstNotRepeated()
    {
        var (c, supRole, sup) = await SetupAsync("restart");
        var team = await TeamAsync(c);
        var rule = R1b.Id(await EnabledAsync(c, OnCreated(c, [AssignTeam(team), NotifyRole(supRole)])));

        var wo = await DraftAsync(c);
        await JobAsync(c.Org, failing: true);

        var pending = Assert.Single(await RunsOfAsync(fx, c.Org, rule, subject: wo));
        Assert.NotEqual(Executed, Outcome(pending));
        Assert.Equal(1L, await TeamAssignmentsAsync(fx, c.Org, wo, team));
        Assert.Equal(0L, await NoticesAsync(fx, c.Org, sup.Id, NRuleNotify));

        await JobAsync(c.Org, DateTimeOffset.UtcNow.AddHours(2));
        await JobAsync(c.Org, DateTimeOffset.UtcNow.AddHours(4));

        var done = Assert.Single(await RunsOfAsync(fx, c.Org, rule, subject: wo));
        Assert.Equal(Executed, Outcome(done));
        Assert.Equal(1L, await TeamAssignmentsAsync(fx, c.Org, wo, team));
        Assert.Equal(1L, await NoticesAsync(fx, c.Org, sup.Id, NRuleNotify));
        var actions = await ActionRowsAsync(fx, c.Org, Id(done));
        Assert.Equal(2, actions.Length);
        Assert.All(actions, a => Assert.Equal("done", ActionState(a)));
    }

    [Fact] // PLT-61-AC3 / RN3 / E11 / K132: with retry_limit 3 an action that keeps failing ends Failed after the third attempt (never a fourth), automation.run.failed is audited once, the bounded reason never carries the transport's recipient address (CSE-17)
    public async Task PLT61_AC3_GivenKeepsFailing_WhenRetryLimitReached_ThenFailedAfterThreeAttempts()
    {
        var (c, supRole, _) = await SetupAsync("retry");
        var rule = R1b.Id(await EnabledAsync(c, OnCreated(c, [NotifyRole(supRole)])));

        var wo = await DraftAsync(c);
        for (var h = 0; h <= 10; h += 2) await JobAsync(c.Org, DateTimeOffset.UtcNow.AddHours(h), failing: true);

        var run = Assert.Single(await RunsOfAsync(fx, c.Org, rule, subject: wo));
        Assert.Equal(Failed, Outcome(run));
        Assert.Equal(3, Attempts(run));
        Assert.Equal(1L, await AuditByKindAsync(fx, c.Org, RunFailed, Id(run), "rule"));
        Assert.DoesNotContain(R3Pm.VictimAddress, run.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(R3Pm.VictimAddress, await AuditTextAsync(fx, c.Org, RunFailed, Id(run)), StringComparison.OrdinalIgnoreCase);
        Assert.True((Reason(run) ?? string.Empty).Length <= 500, "the reason is bounded");
    }
}
