using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R7 QA helpers (automation engine PLT-55..PLT-61; Functional Spec Automation v1 sections 4-8, 10, 11, 13; forks K131-K143 in
/// dev_scratch\briefs\r7_forks.md). The Automation module did NOT exist when these tests were written and M055 was not on disk: routes are JSON
/// over HTTP (dictionaries in, JsonNode out), tables are SQL text with the K132 column names read through to_jsonb (so a renamed column is a
/// one-line change in <see cref="Outcome"/>, <see cref="EventRef"/> and friends), the job and the audit names are strings or reflection.
/// Assumptions encoded once here (QA; the Developer rules at Gate 4 if they differ), on top of G1-G6 (R3Support), B1-B5 (R2Support):
/// Q1. Routes (K141) under /api/v1/automation, JSON camelCase. Rule body (create and edit): name, description, priority (int or null), triggerEvent
///     (an AutomationTriggerEvents code), conditions [{field, op, value}], actions [{kind, params}], siteIds (uuid[]; null = organization-wide),
///     includeImports, cooldownMinutes, rowVersion (PUT only). From a template: {templateCode, params, name, siteIds} on POST /rules. Create
///     answers 201 (200 accepted) with the rule view {id, code (R-0001), name, state, currentVersion, enabledVersion, rowVersion, needsAttention,
///     summary, siteIds, ...}. Enable, disable, retire: POST {rowVersion, reason}, 200 with the view (204 accepted; the view is re-read).
///     Validation answers 422 with "errors" by field (400 accepted), refusals carry a top-level "code" (R1b A1).
/// Q2. Rule states per K132: draft | enabled | disabled | retired (the spec's "tested" state is not in K132: a draft that reports "tested" is
///     accepted where a draft is expected). K136: an edit of an enabled rule stores a new version that is NOT enabled; the rule stays enabled
///     on its old version until enabled again.
/// Q3. Action params: notify {recipients: role | team | assignee | supervisors, roleId?, teamId?, message}; assign {teamId} (queue = teamId
///     null and queue true); set_field {field, value} (priority by its list code); create_work_order {templateId} (the Run 3 work order template
///     id: templates and teams carry no code on disk - contract gap reported). Condition fields (K134): type, priority, status, safety, planned,
///     source, site, overdue_days, estimated_cost, asset.class, asset.criticality, asset.safety_critical, asset.site, pm.regulated, pm.kind,
///     inspection.authority, inspection.result; values are list codes (priority "emergency", type "corrective").
/// Q4. Tables per M055_Automation.sql (on disk once the DBE landed it; aligned): app.automation_rule (code, state, current_version,
///     enabled_version, site_ids, enabled_by, needs_attention), app.automation_rule_version (rule_id, version, trigger_event, conditions,
///     actions), app.automation_run (rule_id - null for the one engine note per pause period -, rule_version, rule_code, trigger_event,
///     event_audit_id | synthetic_event_id, subject_type, subject_id, site_id, outcome pending | executed | skipped | throttled | loop_blocked |
///     failed | dry_run, reason_code, caused_by_run_id, chain_rule_ids, depth, attempts, error_text, result), app.automation_run_action (run_id,
///     action_index, kind, state pending | done | failed | skipped; never written for a dry run), app.automation_cursor, app.automation_engine_state;
///     app.work_order.source 'rule' and created_by_rule_run_id. Rows are read through to_jsonb, so <see cref="Outcome"/> and friends are the
///     only places that name columns.
/// Q5. Audit (K140): run events carry entity_id = the run id and actor_kind 'rule'; rule events entity_id = the rule id and actor_kind 'user'
///     (B5); engine events are counted per organization. The audit table has no provenance column (M005): the run id must appear somewhere in
///     the audit row a rule action writes (client_operation_key, new_value, reason or actor_name; <see cref="ProvenanceAsync"/> searches the
///     whole row) - contract gap reported.
/// Q6. The job (K131) is <c>AutomationJobs.RunForOrganizationAsync(Guid, CancellationToken)</c> (a bool force overload is accepted) in
///     Wrenchwell.Hosting or Wrenchwell.Modules.Automation, found by name and run in a service provider of its own whose IClock is the shared
///     shifted clock (<see cref="R1bQa.Shifted"/>); <c>failing: true</c> swaps INotifier for <see cref="R3Pm.ThrowingNotifier"/>.
/// Q7. Rule data (K132) is the set automation.engine; an organization override (<see cref="EngineRulesAsync"/>) writes EVERY K132 key (the
///     defaults plus the overrides) so a per-key or per-set lookup both read a complete set.
/// Q8. Every test owns its organization (its own key): the engine, its cursor, its caps and its kill switch are per organization.
/// Q9. After enabling, a test runs one cycle before producing events (<see cref="EnabledAsync"/>), so a cursor that starts at "now" on its
///     first cycle cannot miss them; events made before the enable are not evaluated (no version was enabled at event time, K136).
/// Q10. An import event is a registry event whose audit row has source 'import_batch' (the audit source of every import; no Run 4 import path
///     writes a registry event today, so <see cref="ImportSourcedOrderAsync"/> creates an order through IInspectionOrderPort inside an import
///     actor context, the R6a P5 seam pattern).
/// Q11. Overdue (synthetic.workorder.overdue) is "site-local today - due_date &gt;= N days" with N = 3 (rule data overdue_days and the rule's
///     condition overdue_days gte 3 agree, so either reading fires at the same moment); open orders only (the subject is Approved).
/// </summary>
public static class R7
{
    public const string Aut = "/api/v1/automation";
    public const string Rules = Aut + "/rules";
    public const string Runs = Aut + "/runs";
    public const string Engine = Aut + "/engine";
    public const string Catalog = Aut + "/catalog";
    public const string Templates = Aut + "/templates";
    public const string Chicago = R1b.Chicago;
    public const string Auckland = R1b.Auckland;

    // ------------------------------------------------------------------------------------------- K140 audit names (strings: the class does not exist yet)

    public const string RuleCreated = "automation.rule.created";
    public const string RuleEdited = "automation.rule.edited";
    public const string RuleEnabled = "automation.rule.enabled";
    public const string RuleDisabled = "automation.rule.disabled";
    public const string RuleRetired = "automation.rule.retired";
    public const string RuleTested = "automation.rule.tested";
    public const string RunExecuted = "automation.run.executed";
    public const string RunSkipped = "automation.run.skipped";
    public const string RunThrottled = "automation.run.throttled";
    public const string RunLoopBlocked = "automation.run.loopblocked";
    public const string RunFailed = "automation.run.failed";
    public const string RunDryRun = "automation.run.dryrun";
    public const string EnginePaused = "automation.engine.paused";
    public const string EngineResumed = "automation.engine.resumed";
    public const string RunLogExported = "automation.runlog.exported";

    public static readonly string[] K140 =
    [
        RuleCreated, RuleEdited, RuleEnabled, RuleDisabled, RuleRetired, RuleTested, RunExecuted, RunSkipped, RunThrottled, RunLoopBlocked, RunFailed, RunDryRun,
        EnginePaused, EngineResumed, RunLogExported,
    ];

    // ------------------------------------------------------------------------------------------- K133 trigger events

    public const string EvCreated = WorkOrderEvents.Created;
    public const string EvApproved = WorkOrderEvents.Approved;
    public const string EvCompleted = WorkOrderEvents.Completed;
    public const string EvHeld = WorkOrderEvents.Held;
    public const string EvAssetStatus = "asset.status_changed";
    public const string EvOverdue = "synthetic.workorder.overdue";

    // ------------------------------------------------------------------------------------------- outcomes, reasons, notification types (K132)

    public const string Executed = "executed";
    public const string Skipped = "skipped";
    public const string Throttled = "throttled";
    public const string LoopBlocked = "loop_blocked";
    public const string Failed = "failed";
    public const string DryRun = "dry_run";

    public const string DeniedRegulated = "denied_regulated";
    public const string DeniedSafeguard = "denied_safeguard";
    public const string DeniedScope = "denied_scope";
    public const string EnginePausedReason = "engine_paused";
    public const string ImportExcluded = "import_excluded";

    public const string NRuleNotify = "automation_rule_notify";
    public const string NThrottle = "automation_throttle_alert";
    public const string NRunFailed = "automation_run_failed";
    public const string NEnginePaused = "automation_engine_paused";

    public const string RuleSet = "automation.engine";

    /// <summary>K132 automation.engine v1 defaults (orchestrator default 2026-11-06, to confirm).</summary>
    public static readonly (string Key, object Value)[] Defaults =
    [
        ("depth_cap", 3), ("tenant_rate_per_minute", 20), ("rule_rate_per_minute", 10), ("retry_limit", 3), ("retry_backoff_seconds", 60),
        ("runlog_retention_days", 400), ("settable_fields", new[] { "priority" }), ("overdue_days", 3), ("on_hold_age_days", 7), ("repeat_failure_days", 30),
        ("downtime_threshold_hours", 8),
    ];

    // ------------------------------------------------------------------------------------------- context and users

    /// <summary>The R2 PM context (WoQa context: org with two sites in America/Chicago, rooms, plain and safety assets, type and priority ids, two admins).</summary>
    public static Task<R2Pm.Ctx> CtxAsync(TestDatabase fx, string key) => R2Pm.SetupAsync(fx, "r7-" + key);

    public static Task<R3bQa.U> UserAsync(TestDatabase fx, R2Pm.Ctx c, string role, string who, params Guid[] sites) => R2Pm.UserAsync(fx, c, role, who, sites);

    /// <summary>A user with a custom role holding exactly <paramref name="permissions"/>, limited to <paramref name="sites"/> (empty = all sites).</summary>
    public static async Task<R3bQa.U> RoleUserAsync(TestDatabase fx, R2Pm.Ctx c, string who, Guid[] sites, params string[] permissions)
    {
        var role = await Rb.CreatedAsync(await c.Admin.PostAsync("/api/v1/roles",
            new { name = $"QA R7 {who} {Guid.NewGuid():N}"[..28], description = "R7 QA role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null }), "create role");
        var email = $"{who}.{Guid.NewGuid():N}"[..24].ToLowerInvariant() + $"@{c.X.O.Org.Code}.test";
        var name = $"{who} {Guid.NewGuid().ToString("N")[..4]}";
        var id = await fx.CreateUserWithRoleAsync(c.Org, name, email, R1b.Id(role), sites.Length == 0 ? null : sites);
        return new R3bQa.U(id, await fx.SessionAsync(c.X.O.Org.Code, email), name, email);
    }

    public static readonly string[] AllVerbs = ["automation.view", "automation.create", "automation.edit", "automation.enable", "automation.administer"];

    public static Task<Guid> RoleIdAsync(TestDatabase fx, R2Pm.Ctx c, string baselineRole) => fx.RoleIdAsync(c.Org, baselineRole);

    public static Task<Guid> SupervisorRoleAsync(TestDatabase fx, R2Pm.Ctx c) => RoleIdAsync(fx, c, BaselineRoles.Supervisor);

    public static string Unique(string prefix = "QA rule") => $"{prefix} {Guid.NewGuid().ToString("N")[..8]}";

    // ------------------------------------------------------------------------------------------- bodies (Q1, Q3)

    public static Dictionary<string, object?> Cond(string field, string op, object? value) => new() { ["field"] = field, ["op"] = op, ["value"] = value };

    public static Dictionary<string, object?> Act(string kind, Dictionary<string, object?> p) => new() { ["kind"] = kind, ["params"] = p };

    public static Dictionary<string, object?> NotifyRole(Guid roleId, string message = "Order {{number}} needs attention (synthetic)") =>
        Act("notify", new() { ["recipients"] = "role", ["roleId"] = roleId, ["message"] = message });

    public static Dictionary<string, object?> NotifyTeam(Guid teamId, string message = "Order {{number}} for your team (synthetic)") =>
        Act("notify", new() { ["recipients"] = "team", ["teamId"] = teamId, ["message"] = message });

    public static Dictionary<string, object?> AssignTeam(Guid teamId) => Act("assign", new() { ["teamId"] = teamId });

    public static Dictionary<string, object?> SetPriority(string code) => Act("set_field", new() { ["field"] = "priority", ["value"] = code });

    public static Dictionary<string, object?> CreateWo(Guid templateId) => Act("create_work_order", new() { ["templateId"] = templateId });

    public static Dictionary<string, object?> Rule(string? name, string? trigger, IEnumerable<Dictionary<string, object?>>? conditions, IEnumerable<Dictionary<string, object?>>? actions,
        Guid[]? siteIds = null, bool includeImports = false, int? cooldownMinutes = null, int? priority = null, string? description = "Synthetic QA rule (R7)") => new()
    {
        ["name"] = name, ["description"] = description, ["priority"] = priority, ["triggerEvent"] = trigger,
        ["conditions"] = conditions is null ? Array.Empty<Dictionary<string, object?>>() : conditions.ToArray(), ["actions"] = actions?.ToArray(), ["siteIds"] = siteIds, ["includeImports"] = includeImports,
        ["cooldownMinutes"] = cooldownMinutes,
    };

    /// <summary>"work order created at <paramref name="sites"/> (default: the main site) -&gt; <paramref name="actions"/>", optionally only for one type code.</summary>
    public static Dictionary<string, object?> OnCreated(R2Pm.Ctx c, IEnumerable<Dictionary<string, object?>> actions, string? typeCode = null, Guid[]? sites = null, string? name = null,
        bool includeImports = false) =>
        Rule(name ?? Unique("On created"), EvCreated, typeCode is null ? Array.Empty<Dictionary<string, object?>>() : new[] { Cond("type", "eq", typeCode) }, actions,
            sites ?? new[] { c.Site }, includeImports);

    // ------------------------------------------------------------------------------------------- rule calls (K141)

    public static Task<HttpResponseMessage> CreateRuleAsync(ApiClient c, Dictionary<string, object?> body) => c.PostAsync(Rules, body);

    public static async Task<JsonObject> CreateRuleOkAsync(ApiClient c, Dictionary<string, object?> body) => await R6a.OkAsync(await CreateRuleAsync(c, body), "create rule");

    public static Task<HttpResponseMessage> GetRuleAsync(ApiClient c, Guid id) => c.GetAsync($"{Rules}/{id}");

    public static async Task<JsonObject> RuleViewAsync(ApiClient c, Guid id) => await R1b.OkAsync(await GetRuleAsync(c, id), "GET rule");

    public static int Rv(JsonObject view) => (int?)view["rowVersion"] ?? 0;

    public static Task<HttpResponseMessage> PutRuleAsync(ApiClient c, Guid id, Dictionary<string, object?> body, int rowVersion) =>
        c.PutAsync($"{Rules}/{id}", new Dictionary<string, object?>(body) { ["rowVersion"] = rowVersion });

    public static async Task<JsonObject> PutRuleOkAsync(ApiClient c, Guid id, Dictionary<string, object?> body) =>
        await R6a.OkAsync(await PutRuleAsync(c, id, body, Rv(await RuleViewAsync(c, id))), "edit rule");

    public static async Task<HttpResponseMessage> TransitionAsync(ApiClient c, Guid id, string verb, string? reason = "QA rule change (synthetic)", ApiClient? reader = null)
    {
        var rv = Rv(await RuleViewAsync(reader ?? c, id));
        return await c.PostAsync($"{Rules}/{id}/{verb}", new Dictionary<string, object?> { ["rowVersion"] = rv, ["reason"] = reason });
    }

    /// <summary>A 2xx transition; answers the rule view (re-read when the route answered 204).</summary>
    public static async Task<JsonObject> TransitionOkAsync(ApiClient c, Guid id, string verb, string? reason = "QA rule change (synthetic)")
    {
        var res = await TransitionAsync(c, id, verb, reason);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{verb} rule: expected 2xx, got {(int)res.StatusCode}: {text}");
        return await RuleViewAsync(c, id);
    }

    public static Task<HttpResponseMessage> DryRunAsync(ApiClient c, Guid id, Guid? eventAuditId = null, string? subjectType = null, Guid? subjectId = null) =>
        c.PostAsync($"{Rules}/{id}/test", new Dictionary<string, object?>
        {
            ["eventAuditId"] = eventAuditId,
            ["sample"] = subjectId is null ? null : new Dictionary<string, object?> { ["subjectType"] = subjectType ?? "work_order", ["subjectId"] = subjectId },
        });

    public static Task<HttpResponseMessage> VersionsAsync(ApiClient c, Guid id) => c.GetAsync($"{Rules}/{id}/versions");

    public static async Task<JsonObject[]> TemplatesOkAsync(ApiClient c)
    {
        var res = await c.GetAsync(Templates);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET templates: expected 200, got {(int)res.StatusCode}: {text}");
        return R5Ins.ItemsOf(JsonNode.Parse(text));
    }

    public static Task<HttpResponseMessage> FromTemplateAsync(ApiClient c, string templateCode, Dictionary<string, object?>? p = null, string? name = null, Guid[]? siteIds = null) =>
        c.PostAsync(Rules, new Dictionary<string, object?> { ["templateCode"] = templateCode, ["params"] = p ?? new Dictionary<string, object?>(), ["name"] = name, ["siteIds"] = siteIds });

    /// <summary>Q9: creates the rule, enables it as <paramref name="c"/> (default the administrator) and runs one cycle; returns the enabled view.</summary>
    public static async Task<JsonObject> EnabledAsync(R2Pm.Ctx c, Dictionary<string, object?> body, ApiClient? as_ = null)
    {
        var client = as_ ?? c.Admin;
        var view = await CreateRuleOkAsync(client, body);
        var enabled = await TransitionOkAsync(client, R1b.Id(view), "enable");
        Assert.Equal("enabled", S(enabled, "state"));
        await JobAsync(c.Org);
        return enabled;
    }

    // ------------------------------------------------------------------------------------------- runs, engine, catalog (K141)

    public static Task<HttpResponseMessage> RunListAsync(ApiClient c, string? query = null) => c.GetAsync(Runs + (string.IsNullOrEmpty(query) ? string.Empty : "?" + query));

    public static async Task<JsonObject> RunListOkAsync(ApiClient c, string? query = null) => await R1b.OkAsync(await RunListAsync(c, query), $"GET runs {query}");

    public static JsonObject[] Items(JsonObject page) => R5Ins.ItemsOf(page);

    /// <summary>GET <paramref name="path"/> answered 200 with {items} or a bare array; returns the items.</summary>
    public static async Task<JsonObject[]> ListOkAsync(ApiClient c, string path)
    {
        var res = await c.GetAsync(path);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET {path}: expected 200, got {(int)res.StatusCode}: {text}");
        return R5Ins.ItemsOf(JsonNode.Parse(text));
    }

    public static Task<HttpResponseMessage> RunViewAsync(ApiClient c, Guid run) => c.GetAsync($"{Runs}/{run}");

    public static Task<HttpResponseMessage> ExportAsync(ApiClient c, string? query = null) => c.GetAsync($"{Runs}/export.csv" + (string.IsNullOrEmpty(query) ? string.Empty : "?" + query));

    public static Task<HttpResponseMessage> EngineAsync(ApiClient c) => c.GetAsync(Engine);

    /// <summary>Pause (true) or resume (false) with a reason; both spellings (paused flag and action word) are sent so either body binds.</summary>
    public static Task<HttpResponseMessage> SetEngineAsync(ApiClient c, bool pause, string? reason = "Investigating a runaway rule (synthetic)") =>
        c.PostAsync(Engine, new Dictionary<string, object?> { ["paused"] = pause, ["action"] = pause ? "pause" : "resume", ["reason"] = reason });

    public static async Task SetEngineOkAsync(ApiClient c, bool pause)
    {
        var res = await SetEngineAsync(c, pause);
        Assert.True(res.IsSuccessStatusCode, $"{(pause ? "pause" : "resume")} engine: expected 2xx, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
    }

    public static Task<HttpResponseMessage> CatalogAsync(ApiClient c) => c.GetAsync(Catalog);

    // ------------------------------------------------------------------------------------------- event producers (existing routes)

    /// <summary>A Draft order (corrective, routine priority, the plain asset in Room 1 unless given) created by <paramref name="as_"/> (default the administrator).</summary>
    public static async Task<Guid> DraftAsync(R2Pm.Ctx c, Guid? type = null, Guid? priority = null, bool site2 = false, bool safety = false, string? title = null, ApiClient? as_ = null)
    {
        Guid[]? assets = null;
        if (site2) assets = new[] { c.X.Site2Asset };
        else if (safety) assets = new[] { c.X.SafetyAsset };
        var body = WoQa.NewWo(c.X, title: title ?? "Replace seal on transfer pump 2 (QA R7)", type: type ?? c.X.TypeCorrective, priority: priority,
            location: site2 ? c.X.S.Site2Room : null, assets: assets);
        return WoQa.Id(await WoQa.CreateOkAsync(as_ ?? c.Admin, body));
    }

    /// <summary>An Approved order (it sits in the backlog, open).</summary>
    public static async Task<Guid> ApprovedAsync(R2Pm.Ctx c, Guid? type = null, Guid? priority = null, bool site2 = false)
    {
        var wo = await DraftAsync(c, type, priority, site2);
        await R6a.ApprovedAsync(c.Admin, wo);
        return wo;
    }

    /// <summary>An order driven to In progress then On hold (reason parts) as the administrator.</summary>
    public static async Task<Guid> OnHoldAsync(TestDatabase fx, R2Pm.Ctx c) => (await WoQa.OrderInAsync(fx, c.X, "on_hold", WoQa.NewWo(c.X, type: c.X.TypeCorrective))).Id;

    public static async Task ReleaseAndHoldAgainAsync(TestDatabase fx, R2Pm.Ctx c, Guid wo)
    {
        await WoQa.StepAsync(c.Admin, wo, "release");
        await WoQa.StepAsync(c.Admin, wo, "hold", reasonId: await fx.ListValueAsync(c.Org, WoQa.ListHold, "parts"));
    }

    public static async Task<Guid> CompletedAsync(TestDatabase fx, R2Pm.Ctx c) => (await WoQa.OrderInAsync(fx, c.X, "completed", WoQa.NewWo(c.X, type: c.X.TypeCorrective))).Id;

    /// <summary>asset.status_changed: the asset goes to standby (no reason needed) through the Run 1 route.</summary>
    public static async Task AssetStandbyAsync(R2Pm.Ctx c, Guid asset) =>
        await R2.OkJsonAsync(await c.Admin.PostAsync($"/api/v1/assets/{asset}/status", new { status = "standby", rowVersion = await R4Assets.RowVersionAsync(c.Admin, asset) }));

    /// <summary>Q10: an order created through IInspectionOrderPort in an import actor context (audit source import_batch).</summary>
    public static Task<Guid> ImportSourcedOrderAsync(TestDatabase fx, R2Pm.Ctx c) =>
        fx.RunAsync(c.Org, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorId = c.X.O.Org.AdminId;
            actor.ActorKind = ActorKind.User;
            actor.ActorName = "Ada Admin";
            actor.Source = "import_batch";
            var made = await sp.GetRequiredService<IInspectionOrderPort>().CreateCorrectiveAsync(new InspectionOrderRequest(Guid.CreateVersion7(), "Imported historic order (QA R7)", null,
                c.X.S.Room1, [c.X.PlainAsset], c.X.PrioRoutine, WorkOrderSources.FollowUp, null));
            return made.Id;
        });

    /// <summary>A Run 3 work order template (type inspection unless given, priority routine, no checklist).</summary>
    public static Task<Guid> WoTemplateAsync(R2Pm.Ctx c, Guid? type = null, string? name = null) =>
        R4aQa.WoTemplateAsync(c.Admin, R4aQa.NewWoTemplate(c.X, name ?? Unique("R7 follow-up template"), type: type ?? c.X.TypeInspection, title: "Inspect after the rule fired (QA R7)"));

    public static Task<Guid> TeamAsync(R2Pm.Ctx c, params Guid[] members) => Rb.TeamAsync(c.Admin, "R7 crew", c.Site, members);

    /// <summary>Set-up only (A4): the order's due date.</summary>
    public static Task<int> DueAsync(TestDatabase fx, Guid wo, DateOnly due) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET due_date = @d WHERE id = @w", ("d", due), ("w", wo));

    // ------------------------------------------------------------------------------------------- the job (Q6)

    public static readonly R3Pm.CaptureLoggerProvider Logs = R3Pm.Logs;

    private static readonly object Gate = new();
    private static ServiceProvider? _jobs;
    private static ServiceProvider? _failing;

    private static ServiceProvider Build(bool failing)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddFilter("Microsoft", LogLevel.Warning).AddFilter("Npgsql", LogLevel.Warning).AddProvider(Logs));
        var problems = services.AddWrenchwell(TestEnvironment.Configuration(), failing ? "wrenchwell-tests-r7-failing" : "wrenchwell-tests-r7-automation");
        if (problems.Count > 0) throw new InvalidOperationException("Missing settings: " + string.Join(", ", problems));
        services.AddSingleton<IClock>(R1bQa.Shifted);
        if (failing) services.AddScoped<INotifier, R3Pm.ThrowingNotifier>();
        return services.BuildServiceProvider();
    }

    private static ServiceProvider Provider(bool failing)
    {
        lock (Gate) return failing ? (_failing ??= Build(true)) : (_jobs ??= Build(false));
    }

    public static Type? JobType()
    {
        foreach (var asm in new[] { "Wrenchwell.Hosting", "Wrenchwell.Modules.Automation" })
        {
            try
            {
                var t = Assembly.Load(asm).GetTypes().FirstOrDefault(x => x.Name == "AutomationJobs" && x is { IsClass: true, IsAbstract: false });
                if (t is not null) return t;
            }
            catch (FileNotFoundException)
            {
            }
            catch (ReflectionTypeLoadException)
            {
            }
        }

        return null;
    }

    /// <summary>One automation cycle of one organization with the clock at <paramref name="at"/> (null = now).</summary>
    public static async Task JobAsync(Guid org, DateTimeOffset? at = null, bool failing = false)
    {
        var type = JobType();
        Assert.True(type is not null, "AutomationJobs does not exist yet (K131: Hosting AutomationJobs registered in the per-org loop)");
        var m = type!.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(CancellationToken)]);
        object[] args = [org, CancellationToken.None];
        if (m is null)
        {
            m = type.GetMethod("RunForOrganizationAsync", BindingFlags.Public | BindingFlags.Instance, [typeof(Guid), typeof(bool), typeof(CancellationToken)]);
            args = [org, true, CancellationToken.None];
        }

        Assert.True(m is not null, "AutomationJobs has no RunForOrganizationAsync(Guid[, bool], CancellationToken)");
        R1bQa.Shifted.Shift = at is { } a ? a - DateTimeOffset.UtcNow : TimeSpan.Zero;
        try
        {
            await using var scope = Provider(failing).CreateAsyncScope();
            var job = scope.ServiceProvider.GetService(type) ?? ActivatorUtilities.CreateInstance(scope.ServiceProvider, type);
            await (Task)m!.Invoke(job, args)!;
        }
        finally
        {
            R1bQa.Shifted.Shift = TimeSpan.Zero;
        }
    }

    /// <summary><paramref name="n"/> cycles (an action's own event is picked up by a later cycle: loops, chains).</summary>
    public static async Task CyclesAsync(Guid org, int n = 3, DateTimeOffset? at = null, bool failing = false)
    {
        for (var i = 0; i < n; i++) await JobAsync(org, at, failing);
    }

    // ------------------------------------------------------------------------------------------- rule data (Q7)

    /// <summary>The organization's own automation.engine version: every K132 default with <paramref name="overrides"/> applied (set-up, R6b Q8 pattern).</summary>
    public static Task EngineRulesAsync(TestDatabase fx, R2Pm.Ctx c, params (string Key, object Value)[] overrides)
    {
        var values = new List<(string Key, object Value)>();
        foreach (var d in Defaults)
        {
            var hit = overrides.Where(o => o.Key == d.Key).ToList();
            values.Add(hit.Count > 0 ? hit[0] : d);
        }

        return R6b.OrgRulesAsync(fx, c, RuleSet, [.. values]);
    }

    // ------------------------------------------------------------------------------------------- database reads (Q4, as ww_app in the org's scope)

    private static async Task<JsonObject[]> RowsAsync(TestDatabase fx, Guid org, string sql, params (string Name, object? Value)[] p) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, sql, p))).Select(t => (JsonNode.Parse(t) as JsonObject)!)];

    public static async Task<JsonObject> RuleRowAsync(TestDatabase fx, Guid org, Guid rule) =>
        (await RowsAsync(fx, org, "SELECT to_jsonb(r)::text FROM app.automation_rule r WHERE id = @id", ("id", rule))).Single();

    public static Task<long> RuleCountByNameAsync(TestDatabase fx, Guid org, string name) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.automation_rule WHERE name = @n", ("n", name));

    public static Task<JsonObject[]> VersionRowsAsync(TestDatabase fx, Guid org, Guid rule) =>
        RowsAsync(fx, org, "SELECT to_jsonb(v)::text FROM app.automation_rule_version v WHERE rule_id = @r ORDER BY v.created_at, v.id", ("r", rule));

    public static Task<JsonObject[]> RunRowsAsync(TestDatabase fx, Guid org, Guid rule) =>
        RowsAsync(fx, org, "SELECT to_jsonb(x)::text FROM app.automation_run x WHERE rule_id = @r ORDER BY x.id", ("r", rule));

    public static Task<JsonObject[]> OrgRunRowsAsync(TestDatabase fx, Guid org) => RowsAsync(fx, org, "SELECT to_jsonb(x)::text FROM app.automation_run x ORDER BY x.id");

    public static async Task<JsonObject[]> RunsOfAsync(TestDatabase fx, Guid org, Guid rule, string? outcome = null, Guid? subject = null) =>
        [.. (await RunRowsAsync(fx, org, rule)).Where(r => (outcome is null || Outcome(r) == outcome) && (subject is null || SubjectId(r) == subject))];

    public static Task<JsonObject[]> ActionRowsAsync(TestDatabase fx, Guid org, Guid run) =>
        RowsAsync(fx, org, "SELECT to_jsonb(a)::text FROM app.automation_run_action a WHERE run_id = @r ORDER BY a.id", ("r", run));

    public static string? Outcome(JsonObject run) => (string?)(run["outcome"] ?? run["state"]);

    public static string? Reason(JsonObject run) => (string?)run["reason_code"];

    public static Guid? SubjectId(JsonObject run) => run["subject_id"] is { } n ? Guid.Parse((string)n!) : null;

    public static Guid Id(JsonObject row) => Guid.Parse((string)row["id"]!);

    /// <summary>The event identity of a run: the audit row id or the deterministic synthetic id (K132), or the spec's event_ref.</summary>
    public static string? EventRef(JsonObject run) => (string?)(run["event_audit_id"] ?? run["synthetic_event_id"] ?? run["event_ref"]);

    public static int VersionOf(JsonObject run) =>
        run["rule_version"] is JsonValue v && v.TryGetValue<int>(out var i) ? i : (int?)run["version"] ?? (int?)run["rule_version_no"] ?? -1;

    public static int Attempts(JsonObject run) => (int?)(run["attempts"] ?? run["attempt"]) ?? -1;

    public static string? ActionState(JsonObject action) => (string?)action["state"];

    public static int ActionIndex(JsonObject action) => (int?)(action["index"] ?? action["action_index"]) ?? -1;

    public static Task<JsonObject> OrderRowAsync(TestDatabase fx, Guid org, Guid wo) => R6aQa.OrderRowAsync(fx, org, wo);

    public static Task<string> PriorityCodeAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT v.code FROM app.work_order w JOIN app.config_list_value v ON v.org_id = w.org_id AND v.id = w.priority_id WHERE w.id = @w", ("w", wo)));

    public static Task<JsonObject[]> RuleMadeOrdersAsync(TestDatabase fx, Guid org) =>
        RowsAsync(fx, org, "SELECT to_jsonb(w)::text FROM app.work_order w WHERE source = 'rule' ORDER BY w.created_at, w.id");

    public static Task<long> OrderCountAsync(TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.work_order");

    public static Task<long> NotificationCountAsync(TestDatabase fx, Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.notification");

    public static async Task<long> NoticesAsync(TestDatabase fx, Guid org, Guid user, string type) => (await R3Pm.NotificationsAsync(fx, org, user, type)).Length;

    public static Task<long> TeamAssignmentsAsync(TestDatabase fx, Guid org, Guid wo, Guid team) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_assignment WHERE work_order_id = @w AND assignee_team_id = @t", ("w", wo), ("t", team));

    // ------------------------------------------------------------------------------------------- audit (Q5)

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid entity) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", action), ("e", entity));

    public static Task<long> AuditByKindAsync(TestDatabase fx, Guid org, string action, Guid entity, string kind) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e AND actor_kind = @k", ("a", action), ("e", entity), ("k", kind));

    public static Task<long> OrgAuditAsync(TestDatabase fx, Guid org, string action) => R5Ins.OrgAuditAsync(fx, org, action);

    /// <summary>old_value, new_value, reason, actor kind and name of every audit row of an action on an entity, as one text.</summary>
    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid entity) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, '') || ' ' || actor_kind || ' ' || actor_name, ' | ' ORDER BY seq), '')
            FROM audit.audit_event WHERE action = @a AND entity_id = @e
            """, ("a", action), ("e", entity)));

    public static Task<string> OrgAuditTextAsync(TestDatabase fx, Guid org, string action) => R6b.OrgAuditTextAsync(fx, org, action);

    /// <summary>Every audit row on <paramref name="entity"/> written with actor_kind rule, each whole row as text (provenance search, Q5).</summary>
    public static Task<string> RuleRowsOnAsync(TestDatabase fx, Guid org, Guid entity) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(string_agg(to_jsonb(a)::text, ' | ' ORDER BY seq), '') FROM audit.audit_event a WHERE entity_id = @e AND actor_kind = 'rule'", ("e", entity)));

    public static Task<long> HumanRowsOnAsync(TestDatabase fx, Guid org, Guid entity, string action) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE entity_id = @e AND action = @a AND actor_kind = 'user'", ("e", entity), ("a", action));

    public static async Task<bool> ProvenanceAsync(TestDatabase fx, Guid org, Guid entity, Guid run) =>
        (await RuleRowsOnAsync(fx, org, entity)).Contains(run.ToString(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The id of the latest audit row of an action on an entity (a real past event for the dry run, K139).</summary>
    public static Task<Guid> AuditRowIdAsync(TestDatabase fx, Guid org, string action, Guid entity) => R4Pm.AuditRowIdAsync(fx, org, action, entity);

    // ------------------------------------------------------------------------------------------- json

    public static string? S(JsonObject o, string key) => (string?)o[key];

    public static string Text(JsonNode? n) => n?.ToJsonString() ?? string.Empty;

    public static string Day(DateOnly d) => R1b.Day(d);

    public static DateTimeOffset At(string zone, DateOnly date, int hour, int minute = 0) => R3Pm.At(zone, date, hour, minute);

    public static DateOnly Today(string zone = Chicago) => R1b.LocalToday(zone);

    public static string Iso(DateTimeOffset t) => t.ToString("O", CultureInfo.InvariantCulture);
}
