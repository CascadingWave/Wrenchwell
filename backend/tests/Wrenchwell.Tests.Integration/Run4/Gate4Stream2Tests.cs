using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R7;
using Csv = Wrenchwell.Tests.Integration.Run4.R4Pm.Csv;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 Gate 4, stream 2 (automation and CSV): red-first tests for the Developer's fix catalogue dev_scratch\briefs\g4_fixes.md G4-B1, B2, B3,
/// B5 and the cheap lows B4 (SQL check), B6, B7, B8, B9, from the CSE-B findings in dev_status.md (Gate 4). Every finding has a red test and a
/// sibling-path test (the neighbouring behaviour that must keep working, or a guard that is green today and must stay green). Helpers: R7 (the
/// automation job by reflection with the shifted clock, Q1-Q11), R4Pm (PM CSV import/export), R5Ins (regulatory inspections). Every test owns its
/// organization (Q8). Synthetic data only. QA assumptions where the brief leaves a choice (the Developer rules at Gate 4 if they differ):
/// G1. B1: the forged header is refused 400 (the brief's code; no problem code asserted) and nothing is written; an ordinary key still works.
/// G2. B3: a safeguard refusal found at execution time leaves the run NOT executed with denied_safeguard either as the run's reason_code or in
///     the refused action's error_text (the executor's existing refusal path ends the run failed with the code; a skipped run is accepted too).
///     A disabled rule's pending retry ends skipped with reason rule_disabled (Run4AutomationValues.ReasonRuleDisabled).
/// G3. B5: the site-limited round trip must never drop or rewrite the out-of-scope target; whether it previews "unchanged" or is refused by the
///     existing "cannot edit at one of its sites" check is the Developer's call (both accepted; an update or a proposal is not).
/// G4. B6: the limit is the platform value file.max_bytes (platform.operational_defaults is platform-only, R6g), read through RuleLookup; the
///     oversized file is otherwise valid (one good row and an ignored padding column), so today it previews 200.
/// G4-B10 (added after the stream 2 QA report; red tests written first by the stream 2 fix builder): inspection_failed reaches the evaluator as an
/// inspection_instance (regulated: notify only) and an unknown subject type fails closed.
/// G5. B8: the subject is reached through the real inspection_failed event (audit entity type "inspection"); see the report for the entity type
///     mapping (the evaluator's facts switch names "inspection_instance" and "pm_cycle", the audit rows carry "inspection" and "pmcycle").
/// </summary>
public sealed class Gate4Stream2Tests(TestDatabase fx)
{
    private const string OpHeader = "X-Client-Operation-Id";

    private async Task<(R2Pm.Ctx C, Guid SupRole, R3bQa.U Sup)> SetupAsync(string key)
    {
        var c = await CtxAsync(fx, "g4s2-" + key);
        var sup = await UserAsync(fx, c, "SUP", "g4sup", c.Site);
        return (c, await SupervisorRoleAsync(fx, c), sup);
    }

    /// <summary>A custom role holding exactly <paramref name="permissions"/> (all sites) and one user holding it; returns both (the role id is a notify target).</summary>
    private async Task<(Guid Role, R3bQa.U User)> RoleAndUserAsync(R2Pm.Ctx c, string who, params string[] permissions)
    {
        var role = R1b.Id(await Rb.CreatedAsync(await c.Admin.PostAsync("/api/v1/roles",
            new { name = $"QA G4 {who} {Guid.NewGuid():N}"[..28], description = "Gate 4 QA role (synthetic)", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null }),
            "create role"));
        var email = $"{who}.{Guid.NewGuid():N}"[..24].ToLowerInvariant() + $"@{c.X.O.Org.Code}.test";
        var name = $"{who} {Guid.NewGuid().ToString("N")[..4]}";
        var id = await fx.CreateUserWithRoleAsync(c.Org, name, email, role, null);
        return (role, new R3bQa.U(id, await fx.SessionAsync(c.X.O.Org.Code, email), name, email));
    }

    /// <summary>G2: not executed, and denied_safeguard is the run's reason or in an action's error text.</summary>
    private async Task AssertDeniedSafeguardAsync(Guid org, JsonObject run)
    {
        Assert.NotEqual(Executed, Outcome(run));
        var actions = await ActionRowsAsync(fx, org, Id(run));
        var found = Reason(run) == DeniedSafeguard || actions.Any(a => ((string?)a["error_text"] ?? string.Empty).Contains(DeniedSafeguard, StringComparison.Ordinal));
        Assert.True(found, $"denied_safeguard expected on the run or its refused action: {run.ToJsonString()} | {string.Join(" | ", actions.Select(a => a.ToJsonString()))}");
    }

    private static async Task<JsonObject> PatchPriorityAsync(R2Pm.Ctx c, Guid wo, Guid priority)
    {
        var view = await WoQa.ViewAsync(c.Admin, wo);
        return await WoQa.OkAsync(await WoQa.PatchAsync(c.Admin, wo, new Dictionary<string, object?> { ["rowVersion"] = WoQa.Rv(view), ["priorityId"] = priority }), "raise priority (a person)");
    }

    // ============================================================================ G4-B1 forged automation provenance

    [Fact] // G4-B1 (CSE-B1, Tier 1 candidate): a client X-Client-Operation-Id starting with the automation prefix "automation_run:" is refused 400 by ClientOperationMiddleware and nothing is written (no order, no idempotency record kept)
    public async Task G4B1_GivenForgedAutomationOperationHeader_WhenClientWrites_Then400AndNothingWritten()
    {
        var c = await CtxAsync(fx, "g4s2-b1-header");
        var before = await OrderCountAsync(fx, c.Org);
        var forged = "automation_run:" + Guid.NewGuid().ToString("D");

        using (ApiClient.FlowScope(ApiClient.Op(forged, OpHeader))) // FX13b-7: never the shared Headers
        {
            var res = await WoQa.CreateAsync(c.Admin, WoQa.NewWo(c.X, title: "Forged provenance probe (QA G4-B1)"));
            await R1b.StatusAsync(res, HttpStatusCode.BadRequest, "a client operation id with the automation prefix");
        }

        Assert.Equal(before, await OrderCountAsync(fx, c.Org));
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM audit.audit_event WHERE client_operation_key = @k", ("k", forged)));
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.idempotency_key WHERE idempotency_key = @k", ("k", forged)));
    }

    [Fact] // G4-B1 sibling: an ordinary client operation id (no automation prefix) still works: the order is created and its audit row carries the key
    public async Task G4B1_Sibling_GivenOrdinaryOperationHeader_WhenClientWrites_ThenCreatedWithKeyOnAudit()
    {
        var c = await CtxAsync(fx, "g4s2-b1-ordinary");
        var key = "qa-op-" + Guid.NewGuid().ToString("N");

        Guid wo;
        using (ApiClient.FlowScope(ApiClient.Op(key, OpHeader))) // FX13b-7: never the shared Headers
        {
            wo = WoQa.Id(await WoQa.CreateOkAsync(c.Admin, WoQa.NewWo(c.X, title: "Ordinary client operation (QA G4-B1)")));
        }

        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e AND client_operation_key = @k",
            ("a", WorkOrderEvents.Created), ("e", wo), ("k", key)));
    }

    [Fact] // G4-B1 (CSE-B1): a HUMAN event whose client_operation_key was forged in SQL to "automation_run:<id of this rule's earlier run>" is still evaluated normally (the engine reads rule provenance only from actor_kind rule + the system actor): executed, not loop_blocked self_chain; the supervisor is notified for both orders
    public async Task G4B1_GivenHumanEventWithForgedRunKey_WhenEngineRuns_ThenEvaluatedNormallyNotSelfChain()
    {
        var (c, supRole, sup) = await SetupAsync("b1-forged-sql");
        var rule = R1b.Id(await EnabledAsync(c, OnCreated(c, [NotifyRole(supRole)])));
        var first = await DraftAsync(c, title: "First order (QA G4-B1)");
        await CyclesAsync(c.Org, 2);
        var run1 = Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed, first));

        var second = await DraftAsync(c, title: "Second order, forged key (QA G4-B1)");
        var auditId = await AuditRowIdAsync(fx, c.Org, WorkOrderEvents.Created, second);
        var forged = await fx.SuperExecWithoutTriggersAsync("UPDATE audit.audit_event SET client_operation_key = @k WHERE id = @id",
            ("k", "automation_run:" + Id(run1).ToString("D")), ("id", auditId)); // set-up only: simulates a forged key reaching the audit row
        Assert.Equal(1, forged);
        Assert.Equal(1L, await HumanRowsOnAsync(fx, c.Org, second, WorkOrderEvents.Created)); // precondition: the event is a person's

        await CyclesAsync(c.Org, 2);

        var runs = await RunsOfAsync(fx, c.Org, rule, subject: second);
        var run = Assert.Single(runs);
        Assert.NotEqual(LoopBlocked, Outcome(run));
        Assert.NotEqual("self_chain", Reason(run));
        Assert.Equal(Executed, Outcome(run));
        Assert.Equal(0, (int?)run["depth"] ?? 0);
        Assert.Null(run["caused_by_run_id"]);
        Assert.Equal(2L, await NoticesAsync(fx, c.Org, sup.Id, NRuleNotify));
    }

    [Fact] // G4-B1 sibling: a GENUINE rule-caused event (the rule's own follow-up order, actor kind rule, system actor) is still loop_blocked self_chain; exactly one rule-made order
    public async Task G4B1_Sibling_GivenGenuineRuleCausedEvent_WhenEngineRuns_ThenStillLoopBlocked()
    {
        var c = await CtxAsync(fx, "g4s2-b1-genuine");
        var template = await WoTemplateAsync(c, type: c.X.TypeCorrective);
        var rule = R1b.Id(await EnabledAsync(c, OnCreated(c, [CreateWo(template)])));

        var origin = await DraftAsync(c);
        await CyclesAsync(c.Org, 4);

        var made = Assert.Single(await RuleMadeOrdersAsync(fx, c.Org));
        Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed, origin));
        var blocked = Assert.Single(await RunsOfAsync(fx, c.Org, rule, LoopBlocked));
        Assert.Equal(Id(made), SubjectId(blocked));
        Assert.Equal("self_chain", Reason(blocked));
    }

    // ============================================================================ G4-B2 the live scope is the ENABLED version's sites

    [Fact] // G4-B2 (CSE-B2): editing an ENABLED rule's sites (Site A -> Site B) stores version 2 but does not change the live scope until re-enable: a Site A order still executes on version 1, a Site B order is skipped denied_scope and unchanged
    public async Task G4B2_GivenEnabledRuleSitesEdited_WhenEventsBeforeReenable_ThenEnabledVersionScopeApplies()
    {
        var c = await CtxAsync(fx, "g4s2-b2-scope");
        var body = OnCreated(c, [SetPriority("urgent")], sites: [c.Site]);
        var rule = R1b.Id(await EnabledAsync(c, body));
        var edited = await PutRuleOkAsync(c.Admin, rule, new Dictionary<string, object?>(body) { ["siteIds"] = new[] { c.Site2 } });
        Assert.Equal(1, (int?)edited["enabledVersion"]); // precondition (K136): still enabled on version 1
        Assert.Equal("enabled", S(edited, "state"));

        var siteA = await DraftAsync(c);
        var siteB = await DraftAsync(c, site2: true);
        await CyclesAsync(c.Org, 2);

        var ran = Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed, siteA));
        Assert.Equal(1, VersionOf(ran));
        Assert.Equal("urgent", await PriorityCodeAsync(fx, c.Org, siteA));
        Assert.Empty(await RunsOfAsync(fx, c.Org, rule, Executed, siteB));
        Assert.All(await RunsOfAsync(fx, c.Org, rule, subject: siteB), r => Assert.Equal(DeniedScope, Reason(r)));
        Assert.Equal("routine", await PriorityCodeAsync(fx, c.Org, siteB));
    }

    [Fact] // G4-B2 sibling: after RE-ENABLING the edited rule (version 2, Site B) the new scope is live: a Site B order executes on version 2, a Site A order is skipped denied_scope
    public async Task G4B2_Sibling_GivenEditedRuleReenabled_WhenEvents_ThenNewVersionScopeApplies()
    {
        var c = await CtxAsync(fx, "g4s2-b2-reenable");
        var body = OnCreated(c, [SetPriority("urgent")], sites: [c.Site]);
        var rule = R1b.Id(await EnabledAsync(c, body));
        await PutRuleOkAsync(c.Admin, rule, new Dictionary<string, object?>(body) { ["siteIds"] = new[] { c.Site2 } });
        Assert.Equal(2, (int?)(await TransitionOkAsync(c.Admin, rule, "enable"))["enabledVersion"]);
        await JobAsync(c.Org);

        var siteA = await DraftAsync(c);
        var siteB = await DraftAsync(c, site2: true);
        await CyclesAsync(c.Org, 2);

        var ran = Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed, siteB));
        Assert.Equal(2, VersionOf(ran));
        Assert.Equal("urgent", await PriorityCodeAsync(fx, c.Org, siteB));
        Assert.Empty(await RunsOfAsync(fx, c.Org, rule, Executed, siteA));
        Assert.All(await RunsOfAsync(fx, c.Org, rule, subject: siteA), r => Assert.Equal(DeniedScope, Reason(r)));
        Assert.Equal("routine", await PriorityCodeAsync(fx, c.Org, siteA));
    }

    // ============================================================================ G4-B3 safeguards re-checked at execution time

    [Fact] // G4-B3 (CSE-B3, Tier 1 candidate): a two-action run (notify, then set priority urgent) on a SAFETY order is interrupted at action 1 (the notifier fails); a person then raises the order to emergency; the retry re-reads the facts and refuses the set_field (it would LOWER emergency to urgent): denied_safeguard, the priority stays emergency (whether the notify is re-sent first is not asserted)
    public async Task G4B3_GivenRetryAfterConcurrentRaise_WhenSetFieldWouldLowerSafetyPriority_ThenDeniedSafeguard()
    {
        var (c, supRole, _) = await SetupAsync("b3-retry-raise");
        var rule = R1b.Id(await EnabledAsync(c, Rule(Unique("Safety raise"), EvCreated, [Cond("safety", "eq", true)], [NotifyRole(supRole), SetPriority("urgent")], [c.Site])));

        var wo = await DraftAsync(c, safety: true);
        Assert.True((bool?)(await OrderRowAsync(fx, c.Org, wo))["safety_flag"] ?? false, "precondition: the order is safety-flagged");
        Assert.Equal("routine", await PriorityCodeAsync(fx, c.Org, wo));
        await JobAsync(c.Org, failing: true);
        var pending = Assert.Single(await RunsOfAsync(fx, c.Org, rule, subject: wo));
        Assert.NotEqual(Executed, Outcome(pending)); // precondition: the run waits for its retry
        Assert.Equal("routine", await PriorityCodeAsync(fx, c.Org, wo));

        await PatchPriorityAsync(c, wo, c.X.PrioEmergency);
        Assert.Equal("emergency", await PriorityCodeAsync(fx, c.Org, wo));

        await JobAsync(c.Org, DateTimeOffset.UtcNow.AddHours(2));
        await JobAsync(c.Org, DateTimeOffset.UtcNow.AddHours(4));

        Assert.Equal("emergency", await PriorityCodeAsync(fx, c.Org, wo));
        var run = Assert.Single(await RunsOfAsync(fx, c.Org, rule, subject: wo));
        await AssertDeniedSafeguardAsync(c.Org, run);
        var setField = (await ActionRowsAsync(fx, c.Org, Id(run))).Single(a => (string?)a["kind"] == "set_field");
        Assert.NotEqual("done", ActionState(setField));
    }

    [Fact] // G4-B3 sibling: the same interrupted run on a safety order with NO concurrent change: the retry raises routine to urgent (a raise is never refused) and the run ends executed with both actions done
    public async Task G4B3_Sibling_GivenRetryWithoutConcurrentChange_WhenSetFieldRaises_ThenExecuted()
    {
        var (c, supRole, sup) = await SetupAsync("b3-retry-plain");
        var rule = R1b.Id(await EnabledAsync(c, Rule(Unique("Safety raise plain"), EvCreated, [Cond("safety", "eq", true)], [NotifyRole(supRole), SetPriority("urgent")], [c.Site])));

        var wo = await DraftAsync(c, safety: true);
        await JobAsync(c.Org, failing: true);
        await JobAsync(c.Org, DateTimeOffset.UtcNow.AddHours(2));
        await JobAsync(c.Org, DateTimeOffset.UtcNow.AddHours(4));

        var run = Assert.Single(await RunsOfAsync(fx, c.Org, rule, subject: wo));
        Assert.Equal(Executed, Outcome(run));
        Assert.All(await ActionRowsAsync(fx, c.Org, Id(run)), a => Assert.Equal("done", ActionState(a)));
        Assert.Equal("urgent", await PriorityCodeAsync(fx, c.Org, wo));
        Assert.Equal(1L, await NoticesAsync(fx, c.Org, sup.Id, NRuleNotify));
    }

    [Fact] // G4-B3 (CSE-B3): two rules on the SAME event of a safety order (rule priority 1 raises to emergency, rule priority 2 sets urgent, both evaluated on the original routine facts): the second rule's set_field is re-checked before it runs against the CURRENT rank and refused denied_safeguard; the order stays emergency
    public async Task G4B3_GivenSecondRuleOnSameEvent_WhenItWouldLowerAfterFirstRaised_ThenDeniedSafeguard()
    {
        var c = await CtxAsync(fx, "g4s2-b3-second-rule");
        var raise = R1b.Id(await EnabledAsync(c, Rule(Unique("First raises"), EvCreated, [Cond("safety", "eq", true)], [SetPriority("emergency")], [c.Site], priority: 1)));
        var lower = R1b.Id(await EnabledAsync(c, Rule(Unique("Second sets urgent"), EvCreated, [Cond("safety", "eq", true)], [SetPriority("urgent")], [c.Site], priority: 2)));

        var wo = await DraftAsync(c, safety: true);
        await CyclesAsync(c.Org, 2);

        Assert.Single(await RunsOfAsync(fx, c.Org, raise, Executed, wo));
        Assert.Equal("emergency", await PriorityCodeAsync(fx, c.Org, wo));
        var second = Assert.Single(await RunsOfAsync(fx, c.Org, lower, subject: wo));
        await AssertDeniedSafeguardAsync(c.Org, second);
    }

    [Fact] // G4-B3 sibling: two rules on the same event of a NON-safety order (raise to emergency, then set urgent): the safeguard protects safety orders only, so both execute and the later rule's value stands (urgent)
    public async Task G4B3_Sibling_GivenSecondRuleOnNonSafetyOrder_WhenItSetsLower_ThenBothExecute()
    {
        var c = await CtxAsync(fx, "g4s2-b3-second-plain");
        var raise = R1b.Id(await EnabledAsync(c, Rule(Unique("First raises plain"), EvCreated, [Cond("safety", "eq", false)], [SetPriority("emergency")], [c.Site], priority: 1)));
        var lower = R1b.Id(await EnabledAsync(c, Rule(Unique("Second sets urgent plain"), EvCreated, [Cond("safety", "eq", false)], [SetPriority("urgent")], [c.Site], priority: 2)));

        var wo = await DraftAsync(c);
        await CyclesAsync(c.Org, 2);

        Assert.Single(await RunsOfAsync(fx, c.Org, raise, Executed, wo));
        Assert.Single(await RunsOfAsync(fx, c.Org, lower, Executed, wo));
        Assert.Equal("urgent", await PriorityCodeAsync(fx, c.Org, wo));
    }

    [Fact] // G4-B3 (CSE-B3): a rule DISABLED while its run waits for a retry: the retry re-checks the rule and ends the run skipped rule_disabled; the notify is never sent
    public async Task G4B3_GivenRuleDisabledWithPendingRetry_WhenRetryDue_ThenSkippedAndNothingSent()
    {
        var (c, supRole, sup) = await SetupAsync("b3-disabled");
        var rule = R1b.Id(await EnabledAsync(c, OnCreated(c, [NotifyRole(supRole)])));

        var wo = await DraftAsync(c);
        await JobAsync(c.Org, failing: true);
        Assert.NotEqual(Executed, Outcome(Assert.Single(await RunsOfAsync(fx, c.Org, rule, subject: wo)))); // precondition: pending
        await TransitionOkAsync(c.Admin, rule, "disable");

        await JobAsync(c.Org, DateTimeOffset.UtcNow.AddHours(2));
        await JobAsync(c.Org, DateTimeOffset.UtcNow.AddHours(4));

        var run = Assert.Single(await RunsOfAsync(fx, c.Org, rule, subject: wo));
        Assert.Equal(Skipped, Outcome(run));
        Assert.Equal("rule_disabled", Reason(run));
        Assert.Equal(0L, await NoticesAsync(fx, c.Org, sup.Id, NRuleNotify));
    }

    [Fact] // G4-B3 sibling: the same pending retry of a rule that stays ENABLED completes: executed, one notice
    public async Task G4B3_Sibling_GivenRuleStillEnabledWithPendingRetry_WhenRetryDue_ThenExecuted()
    {
        var (c, supRole, sup) = await SetupAsync("b3-enabled");
        var rule = R1b.Id(await EnabledAsync(c, OnCreated(c, [NotifyRole(supRole)])));

        var wo = await DraftAsync(c);
        await JobAsync(c.Org, failing: true);
        await JobAsync(c.Org, DateTimeOffset.UtcNow.AddHours(2));

        Assert.Equal(Executed, Outcome(Assert.Single(await RunsOfAsync(fx, c.Org, rule, subject: wo))));
        Assert.Equal(1L, await NoticesAsync(fx, c.Org, sup.Id, NRuleNotify));
    }

    // ============================================================================ G4-B4 SQL backstop for the set_field allow-list (M057)

    [Theory] // G4-B4 (CSE-B4): the database refuses a version whose set_field names a field outside the allow-list (status, due date), even for the superuser with triggers off (a CHECK, 23514); the stored version is unchanged
    [InlineData("status", "closed")]
    [InlineData("due_date", "2031-01-01")]
    public async Task G4B4_GivenSetFieldOnForbiddenField_WhenVersionWritten_ThenCheck23514(string field, string value)
    {
        var c = await CtxAsync(fx, "g4s2-b4-" + field.Replace("_", string.Empty, StringComparison.Ordinal));
        var rule = R1b.Id(await CreateRuleOkAsync(c.Admin, OnCreated(c, [SetPriority("urgent")])));
        var actions = "[{\"kind\":\"set_field\",\"params\":{\"field\":\"" + field + "\",\"value\":\"" + value + "\"}}]";

        var ex = await Assert.ThrowsAnyAsync<PostgresException>(() =>
            fx.SuperExecWithoutTriggersAsync("UPDATE app.automation_rule_version SET actions = @a::jsonb WHERE rule_id = @r", ("a", actions), ("r", rule)));

        Assert.Equal("23514", ex.SqlState);
        var version = Assert.Single(await VersionRowsAsync(fx, c.Org, rule));
        Assert.Contains("priority", Text(version["actions"]), StringComparison.Ordinal);
        Assert.DoesNotContain(field, Text(version["actions"]), StringComparison.Ordinal);
    }

    [Fact] // G4-B4 sibling: a set_field on the allow-listed field priority passes the same CHECK (written the same way: superuser, triggers off)
    public async Task G4B4_Sibling_GivenSetFieldOnPriority_WhenVersionWritten_ThenAccepted()
    {
        var c = await CtxAsync(fx, "g4s2-b4-priority");
        var rule = R1b.Id(await CreateRuleOkAsync(c.Admin, OnCreated(c, [SetPriority("urgent")])));
        const string actions = """[{"kind":"set_field","params":{"field":"priority","value":"emergency"}}]""";

        var n = await fx.SuperExecWithoutTriggersAsync("UPDATE app.automation_rule_version SET actions = @a::jsonb WHERE rule_id = @r", ("a", actions), ("r", rule));

        Assert.Equal(1, n);
        Assert.Contains("emergency", Text(Assert.Single(await VersionRowsAsync(fx, c.Org, rule))["actions"]), StringComparison.Ordinal);
    }

    // ============================================================================ G4-B5 PM CSV export and round trip at the caller's view sites

    private async Task<(R2Pm.Ctx C, Guid Pm, string Name, string TagA, string TagB, Guid AssetB)> TwoSitePmAsync(string key)
    {
        var c = await CtxAsync(fx, "g4s2-b5-" + key);
        var assetA = await R3Pm.NewAssetAsync(c);
        var assetB = c.X.Site2Asset;
        var name = "QAX" + Guid.NewGuid().ToString("N")[..8] + " two sites";
        var pm = R1b.Id(await R2Pm.CreateOkAsync(c.Admin, R2Pm.Input(c, name: name, targets: [R2Pm.AssetTarget(assetA, c.Site), R2Pm.AssetTarget(assetB, c.Site2)])));
        var tagA = await fx.AsAppAsync(c.Org, x => Sql.ScalarAsync<string>(x, "SELECT tag FROM app.asset WHERE id = @a", ("a", assetA)));
        var tagB = await fx.AsAppAsync(c.Org, x => Sql.ScalarAsync<string>(x, "SELECT tag FROM app.asset WHERE id = @a", ("a", assetB)));
        return (c, pm, name, tagA, tagB, assetB);
    }

    private static async Task<(string[] Header, string[] Row, string Text)> ExportOneAsync(ApiClient c, string name)
    {
        var text = await R4Pm.ExportOkAsync(c, q: name);
        var rows = Csv.Parse(text);
        return (rows[0], Assert.Single(rows.Skip(1), r => r.Length > 1), text);
    }

    private Task<long> LiveTargetAsync(Guid org, Guid pm, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pm_target WHERE pm_schedule_id = @p AND asset_id = @a AND removed_at IS NULL", ("p", pm), ("a", asset));

    [Fact] // G4-B5 (CSE-B5): a Site-A-only exporter (scheduling.view + export at Site A) of a PM with targets at Site A and Site B gets the row with ONLY the Site A target: the Site B asset tag (and id) never appear in the file
    public async Task G4B5_GivenTwoSitePm_WhenSiteAOnlyUserExports_ThenOnlySiteATargetsWritten()
    {
        var (c, _, name, tagA, tagB, assetB) = await TwoSitePmAsync("export");
        var limited = await RoleUserAsync(fx, c, "pmexpa", [c.Site], "scheduling.view", "scheduling.export");

        var (header, row, text) = await ExportOneAsync(limited.Client, name);

        var tags = row[Csv.Col(header, R4Pm.ColAssetTag)];
        Assert.Contains(tagA, tags, StringComparison.Ordinal);
        Assert.DoesNotContain(tagB, tags, StringComparison.Ordinal);
        Assert.DoesNotContain(tagB, text, StringComparison.Ordinal);
        Assert.DoesNotContain(assetB.ToString(), text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // G4-B5 sibling: an all-sites exporter (the administrator) of the same two-site PM still gets both targets
    public async Task G4B5_Sibling_GivenTwoSitePm_WhenAllSitesUserExports_ThenBothTargetsWritten()
    {
        var (c, _, name, tagA, tagB, _) = await TwoSitePmAsync("export-all");

        var (header, row, _) = await ExportOneAsync(c.Admin, name);

        var tags = row[Csv.Col(header, R4Pm.ColAssetTag)];
        Assert.Contains(tagA, tags, StringComparison.Ordinal);
        Assert.Contains(tagB, tags, StringComparison.Ordinal);
    }

    [Fact] // G4-B5 (CSE-B5) round trip, guard (G3): the Site-A-only user's import of its own export, and of a file whose tag cell holds only the Site A tag (what the fixed export writes), is never an update or a proposal and never removes the Site B target; committed when clean, the Site B target stays live
    public async Task G4B5_GivenSiteAOnlyRoundTrip_WhenImported_ThenOutOfScopeTargetKept()
    {
        var (c, pm, name, tagA, _, assetB) = await TwoSitePmAsync("roundtrip");
        var limited = await RoleUserAsync(fx, c, "pmrta", [c.Site], "scheduling.view", "scheduling.export", "scheduling.create", "scheduling.edit");
        var (header, row, text) = await ExportOneAsync(limited.Client, name);
        var onlyA = (string[])row.Clone();
        onlyA[Csv.Col(header, R4Pm.ColAssetTag)] = tagA;

        foreach (var (what, csv) in new[] { ("own export", text), ("site A tag only", Csv.Write([header, onlyA])) })
        {
            var report = await R4Pm.PreviewOkAsync(limited.Client, csv, "roundtrip-site-a.csv");
            Assert.True(R4Pm.N(report, "updates") == 0 && R4Pm.N(report, "proposals") == 0 && R4Pm.N(report, "creates") == 0,
                $"{what}: a site-limited round trip is never an update, proposal or create: {report.ToJsonString()}");
            if (R4Pm.Errors(report).Length == 0) await R4Pm.CommitOkAsync(limited.Client, R4Pm.BatchId(report));
            Assert.Equal(1L, await LiveTargetAsync(c.Org, pm, assetB));
        }
    }

    // ============================================================================ G4-B6 PM import upload size limit (file.max_bytes)

    private static string[] NewRow(string[] header, string[] row, string name)
    {
        var copy = (string[])row.Clone();
        copy[Csv.Col(header, R4Pm.ColNumber)] = string.Empty;
        copy[Csv.Col(header, R4Pm.ColName)] = name;
        return copy;
    }

    private async Task<(R2Pm.Ctx C, string[] Header, string[] Row, string Source)> SourcePmAsync(string key)
    {
        var c = await CtxAsync(fx, "g4s2-" + key);
        var source = "QAS" + Guid.NewGuid().ToString("N")[..8];
        await R2Pm.CreateOkAsync(c.Admin, R2Pm.Input(c, name: source, targets: [R2Pm.AssetTarget(await R3Pm.NewAssetAsync(c), c.Site)]));
        var (header, row, _) = await ExportOneAsync(c.Admin, source);
        return (c, header, row, source);
    }

    private Task<long> BatchCountAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.pm_import_batch");

    [Fact] // G4-B6 (CSE-B6): a PM import file larger than the rule data limit file.max_bytes (otherwise valid: one good row and an ignored padding column) is refused 422 on file before it is read; no batch row, no PM
    public async Task G4B6_GivenFileOverMaxBytes_WhenPreviewed_Then422AndNothingWritten()
    {
        var (c, header, row, source) = await SourcePmAsync("b6-size");
        var max = await fx.RunAsync(c.Org, sp => sp.GetRequiredService<RuleLookup>().IntAsync(RuleSets.Operational, "file.max_bytes"));
        Assert.True(max is > 1024 and <= 200 * 1024 * 1024, $"file.max_bytes {max} (platform.operational_defaults)");
        var csv = Csv.Write([[.. header, "qa_padding"], [.. NewRow(header, row, source + " oversized"), new string('x', max + 1)]]);
        var batches = await BatchCountAsync(c.Org);

        var text = await R1b.StatusAsync(await R4Pm.PreviewAsync(c.Admin, csv, "too-large.csv"), HttpStatusCode.UnprocessableEntity, "PM import over file.max_bytes");

        Assert.Contains("file", text, StringComparison.Ordinal);
        Assert.Equal(batches, await BatchCountAsync(c.Org));
        Assert.Equal(0L, await R4Pm.SchedulesByNamePrefixAsync(fx, c.Org, source + " oversized"));
    }

    [Fact] // G4-B6 sibling: the same row without the padding (well under the limit) previews 200 with one create
    public async Task G4B6_Sibling_GivenFileUnderMaxBytes_WhenPreviewed_ThenOk()
    {
        var (c, header, row, source) = await SourcePmAsync("b6-small");
        var csv = Csv.Write([[.. header, "qa_padding"], [.. NewRow(header, row, source + " small"), "x"]]);

        var report = await R4Pm.PreviewOkAsync(c.Admin, csv, "small.csv");

        Assert.Empty(R4Pm.Errors(report));
        Assert.Equal(1, R4Pm.N(report, "creates"));
    }

    // ============================================================================ G4-B7 only the previewer commits a batch

    [Fact] // G4-B7 (CSE-B7): a batch previewed by the administrator and committed by ANOTHER person of the same organization (the second administrator) answers 404; the batch stays previewed and nothing is created
    public async Task G4B7_GivenBatchPreviewedByAnother_WhenCommitted_Then404AndNothingCreated()
    {
        var (c, header, row, source) = await SourcePmAsync("b7-other");
        var preview = await R4Pm.PreviewOkAsync(c.Admin, Csv.Write([header, NewRow(header, row, source + " by previewer")]));
        Assert.Empty(R4Pm.Errors(preview));
        var batch = R4Pm.BatchId(preview);
        var admin2 = await R2Pm.Admin2Async(fx, c);

        await R2Pm.NotFoundAsync(await R4Pm.CommitAsync(admin2, batch), "a person other than the previewer commits the batch");

        Assert.Equal("previewed", S(Assert.Single(await R4Pm.ImportBatchAsync(fx, c.Org, batch)), "state"));
        Assert.Empty(await R4Pm.SchedulesByNameAsync(fx, c.Org, source + " by previewer"));
    }

    [Fact] // G4-B7 sibling: the previewer commits the same kind of batch: 200 committed, committed_by the previewer, the PM exists
    public async Task G4B7_Sibling_GivenBatchPreviewedBySelf_WhenCommitted_ThenCommitted()
    {
        var (c, header, row, source) = await SourcePmAsync("b7-self");
        var preview = await R4Pm.PreviewOkAsync(c.Admin, Csv.Write([header, NewRow(header, row, source + " self")]));
        var batch = R4Pm.BatchId(preview);

        var committed = await R4Pm.CommitOkAsync(c.Admin, batch);

        Assert.Equal("committed", (string?)committed["state"]);
        Assert.Equal(c.X.O.Org.AdminId.ToString(), S(Assert.Single(await R4Pm.ImportBatchAsync(fx, c.Org, batch)), "committed_by"));
        Assert.Single(await R4Pm.SchedulesByNameAsync(fx, c.Org, source + " self"));
    }

    // ============================================================================ G4-B8 notify recipients of inspection subjects need scheduling.view

    private async Task<(R2Pm.Ctx C, R3bQa.U WoOnly, R3bQa.U SchedOnly, Guid WoRule, Guid SchedRule, Guid Instance)> InspectionNotifyAsync(string key)
    {
        var c = await CtxAsync(fx, "g4s2-b8-" + key);
        var (woRole, woOnly) = await RoleAndUserAsync(c, "woonly", "work_orders.view");
        var (schedRole, schedOnly) = await RoleAndUserAsync(c, "schedonly", "scheduling.view");
        // two organization-wide rules (one notify each, so the notifier's per-run dedupe key cannot merge them)
        var woRule = R1b.Id(await EnabledAsync(c, Rule(Unique("Inspection failed WO role"), SchedulingEvents.InspectionFailed, [], [NotifyRole(woRole, "Inspection {{number}} failed (synthetic)")])));
        var schedRule = R1b.Id(await EnabledAsync(c, Rule(Unique("Inspection failed sched role"), SchedulingEvents.InspectionFailed, [], [NotifyRole(schedRole, "Inspection {{number}} failed (synthetic)")])));
        var pm = await R5Ins.RegulatoryAsync(fx, c, [await R3Pm.NewAssetAsync(c)]);
        var instance = R5Ins.Gid(Assert.Single(await R5Ins.InstancesOfPmAsync(fx, c.Org, pm)), "id");
        return (c, woOnly, schedOnly, woRule, schedRule, instance);
    }

    [Fact] // G4-B8 (CSE-B8): a rule notifying on inspection_failed (subject: the inspection instance) reaches only people who may VIEW SCHEDULING: a work_orders.view-only member of the named role gets nothing; a scheduling.view-only member gets the notice
    public async Task G4B8_GivenInspectionFailedNotify_WhenRecipientsChecked_ThenSchedulingViewDecides()
    {
        var (c, woOnly, schedOnly, woRule, schedRule, instance) = await InspectionNotifyAsync("insp");

        await R5Ins.RecordOkAsync(c.Admin, instance, R5Ins.FailBody());
        await CyclesAsync(c.Org, 2);

        Assert.Equal(1L, await AuditAsync(fx, c.Org, RunExecuted, Id(Assert.Single(await RunsOfAsync(fx, c.Org, schedRule, Executed, instance)))));
        Assert.Single(await RunsOfAsync(fx, c.Org, woRule, subject: instance));
        Assert.Equal(1L, await NoticesAsync(fx, c.Org, schedOnly.Id, NRuleNotify));
        Assert.Equal(0L, await NoticesAsync(fx, c.Org, woOnly.Id, NRuleNotify));
    }

    [Fact] // G4-B8 sibling: work order subjects keep the work_orders.view check: an order-created notify to the same two roles reaches the work_orders.view-only member and not the scheduling.view-only member
    public async Task G4B8_Sibling_GivenWorkOrderNotify_WhenRecipientsChecked_ThenWorkOrdersViewDecides()
    {
        var c = await CtxAsync(fx, "g4s2-b8-wo");
        var (woRole, woOnly) = await RoleAndUserAsync(c, "woonly", "work_orders.view");
        var (schedRole, schedOnly) = await RoleAndUserAsync(c, "schedonly", "scheduling.view");
        var woRule = R1b.Id(await EnabledAsync(c, OnCreated(c, [NotifyRole(woRole)], name: Unique("Created WO role"))));
        var schedRule = R1b.Id(await EnabledAsync(c, OnCreated(c, [NotifyRole(schedRole)], name: Unique("Created sched role"))));

        var wo = await DraftAsync(c);
        await CyclesAsync(c.Org, 2);

        Assert.Single(await RunsOfAsync(fx, c.Org, woRule, Executed, wo));
        Assert.Single(await RunsOfAsync(fx, c.Org, schedRule, Executed, wo));
        Assert.Equal(1L, await NoticesAsync(fx, c.Org, woOnly.Id, NRuleNotify));
        Assert.Equal(0L, await NoticesAsync(fx, c.Org, schedOnly.Id, NRuleNotify));
    }

    // ============================================================================ G4-B9 / C7 the kill switch needs automation.administer on ALL sites

    [Fact] // G4-B9 / C7 (CSE-B9): a user holding automation.administer at Site A only gets 403 pausing the organization's engine, and 403 resuming it after the administrator paused it; the state does not move and nothing is audited for them
    public async Task G4B9_GivenSiteLimitedAdminister_WhenPauseOrResume_Then403()
    {
        var c = await CtxAsync(fx, "g4s2-b9-limited");
        var limited = await RoleUserAsync(fx, c, "admsitea", [c.Site], "automation.view", "automation.administer");

        await R1b.StatusAsync(await SetEngineAsync(limited.Client, true), HttpStatusCode.Forbidden, "pause with administer at one site");
        Assert.False((bool?)(await R1b.OkAsync(await EngineAsync(c.Admin), "GET engine"))["paused"] ?? false, "the engine is still running");
        Assert.Equal(0L, await OrgAuditAsync(fx, c.Org, EnginePaused));

        await SetEngineOkAsync(c.Admin, true);
        await R1b.StatusAsync(await SetEngineAsync(limited.Client, false), HttpStatusCode.Forbidden, "resume with administer at one site");
        Assert.True((bool?)(await R1b.OkAsync(await EngineAsync(c.Admin), "GET engine"))["paused"] ?? false, "the engine is still paused");
        Assert.Equal(0L, await OrgAuditAsync(fx, c.Org, EngineResumed));
    }

    [Fact] // G4-B9 sibling: a custom role holding automation.administer on ALL sites pauses and resumes (2xx, both audited)
    public async Task G4B9_Sibling_GivenAllSitesAdminister_WhenPauseAndResume_ThenOk()
    {
        var c = await CtxAsync(fx, "g4s2-b9-all");
        var all = await RoleUserAsync(fx, c, "admall", [], "automation.view", "automation.administer");

        await SetEngineOkAsync(all.Client, true);
        Assert.Equal(1L, await OrgAuditAsync(fx, c.Org, EnginePaused));
        await SetEngineOkAsync(all.Client, false);
        Assert.Equal(1L, await OrgAuditAsync(fx, c.Org, EngineResumed));
    }

    // ============================================================================ G4-B10 audit entity types reach the evaluator's subject types (regulated inspections)

    private async Task<(R2Pm.Ctx C, Guid Instance)> FailedInspectionAsync(R2Pm.Ctx c)
    {
        var pm = await R5Ins.RegulatoryAsync(fx, c, [await R3Pm.NewAssetAsync(c)]);
        var instance = R5Ins.Gid(Assert.Single(await R5Ins.InstancesOfPmAsync(fx, c.Org, pm)), "id");
        await R5Ins.RecordOkAsync(c.Admin, instance, R5Ins.FailBody());
        return (c, instance);
    }

    [Fact] // G4-B10 (QA stream 2 report, Tier 1 candidate): an enabled create_work_order rule on inspection_failed (audit entity type "inspection") reaches the evaluator as an inspection_instance, a regulated record: skipped denied_regulated, no rule-made order
    public async Task G4B10_GivenCreateWorkOrderRuleOnInspectionFailed_WhenEngineRuns_ThenDeniedRegulatedAndNoOrder()
    {
        var c = await CtxAsync(fx, "g4s2-b10-create");
        var template = await WoTemplateAsync(c, type: c.X.TypeCorrective);
        var rule = R1b.Id(await EnabledAsync(c, Rule(Unique("Inspection failed follow-up"), SchedulingEvents.InspectionFailed, [], [CreateWo(template)])));
        var (_, instance) = await FailedInspectionAsync(c);

        await CyclesAsync(c.Org, 2);

        var run = Assert.Single(await RunsOfAsync(fx, c.Org, rule, subject: instance));
        Assert.Equal(Skipped, Outcome(run));
        Assert.Equal(DeniedRegulated, Reason(run));
        Assert.Equal("inspection_instance", S(run, "subject_type"));
        Assert.Empty(await RuleMadeOrdersAsync(fx, c.Org));
    }

    [Fact] // G4-B10 sibling: a notify rule on the same inspection_failed event still executes (notify is the one action a regulated record allows) and the scheduling.view holder is told
    public async Task G4B10_Sibling_GivenNotifyRuleOnInspectionFailed_WhenEngineRuns_ThenExecuted()
    {
        var c = await CtxAsync(fx, "g4s2-b10-notify");
        var (schedRole, schedOnly) = await RoleAndUserAsync(c, "schedonly", "scheduling.view");
        var rule = R1b.Id(await EnabledAsync(c, Rule(Unique("Inspection failed notify"), SchedulingEvents.InspectionFailed, [], [NotifyRole(schedRole, "Inspection {{number}} failed (synthetic)")])));
        var (_, instance) = await FailedInspectionAsync(c);

        await CyclesAsync(c.Org, 2);

        var run = Assert.Single(await RunsOfAsync(fx, c.Org, rule, Executed, instance));
        Assert.Equal("inspection_instance", S(run, "subject_type"));
        Assert.Equal(1L, await NoticesAsync(fx, c.Org, schedOnly.Id, NRuleNotify));
    }

    [Fact] // G4-B10: the one mapping (inspection > inspection_instance, pmcycle > pm_cycle, others unchanged) and fail closed: a subject type the evaluator does not know is regulated, so create_work_order is refused denied_regulated and notify passes
    public async Task G4B10_GivenUnknownSubjectType_WhenEvaluated_ThenRegulatedFailClosed()
    {
        Assert.Equal("inspection_instance", Wrenchwell.Modules.Automation.Contracts.AutomationTriggerEvents.SubjectTypeOf("inspection"));
        Assert.Equal("pm_cycle", Wrenchwell.Modules.Automation.Contracts.AutomationTriggerEvents.SubjectTypeOf("pmcycle"));
        Assert.Equal("work_order", Wrenchwell.Modules.Automation.Contracts.AutomationTriggerEvents.SubjectTypeOf("work_order"));
        var c = await CtxAsync(fx, "g4s2-b10-unknown");

        var (regulated, create, notify) = await fx.RunAsync(c.Org, async sp =>
        {
            var evaluator = sp.GetRequiredService<Wrenchwell.Modules.Automation.AutomationEvaluator>();
            var cfg = await Wrenchwell.Modules.Automation.EngineConfig.LoadAsync(sp.GetRequiredService<RuleLookup>(), CancellationToken.None);
            var facts = await evaluator.FactsAsync("schedulefreeze", Guid.NewGuid(), c.Site, CancellationToken.None);
            var made = await evaluator.ActionRefusalAsync([new Wrenchwell.Modules.Automation.RuleAction(0, "create_work_order", new JsonObject { ["templateId"] = Guid.NewGuid().ToString() })],
                facts, cfg, CancellationToken.None);
            var told = await evaluator.ActionRefusalAsync([new Wrenchwell.Modules.Automation.RuleAction(0, "notify", new JsonObject())], facts, cfg, CancellationToken.None);
            return (facts.Regulated, made, told);
        });

        Assert.True(regulated, "an unknown subject type is treated as regulated (fail closed)");
        Assert.Equal(DeniedRegulated, create);
        Assert.Null(notify);
    }
}
