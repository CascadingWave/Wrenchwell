using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Automation.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using C = Wrenchwell.Modules.Automation.AutomationCatalogData;
using V = Wrenchwell.Data.Entities.Run4AutomationValues;

namespace Wrenchwell.Modules.Automation;

/// <summary>
/// Rule administration (Run 4 R7; Functional Spec Automation v1 sections 4.1, 4.2, 6.2, 6.9, 7.1, 8, 10; PLT-55, PLT-56, PLT-58 AC3, PLT-59; forks
/// K131, K134-K137, K139, K141, K144). Every rule is saved disabled (Draft; K132 has no Tested state); every edit stores a new immutable
/// version, and an edit of an enabled rule leaves the enabled version running until the rule is enabled again (K136, RS). Enable and
/// disable need automation.enable, retire and the kill switch automation.administer (the route's verb, PLT-59: author and enabler are
/// separate permissions, not separate persons). Site scope: a rule outside the caller's sites answers 404; an organization-wide rule needs
/// the all-sites grant. Each transition writes its K140 audit event in the request's transaction (actor kind user).
/// </summary>
public sealed partial class AutomationService(
    AppDbContext db, IAuditWriter audit, IActorContext actor, AutomationAccess access, INumberingService numbering, RuleLookup rules, IClock clock,
    AutomationEvaluator evaluator, AutomationActionExecutor executor, ILogger<AutomationService> log) : IAutomationService
{
    private const string Entity = "Automation rule";
    private const string FormerUser = "Former user";

    private AutomationRuleValidation Validation => new(db, evaluator);

    // ------------------------------------------------------------------------------------------------ reads

    public async Task<IReadOnlyList<RuleView>> ListRulesAsync(CancellationToken ct = default)
    {
        var sites = await access.SitesAsync(Actions.View, ct);
        var all = await db.Set<AutomationRule>().AsNoTracking().OrderBy(r => r.Priority).ThenBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(ct);
        var visible = all.Where(r => AutomationAccess.Covers(sites, r.SiteIds)).ToList();
        var result = new List<RuleView>();
        foreach (var r in visible) result.Add(await ViewAsync(r, ct));
        return result;
    }

    public async Task<RuleView> GetRuleAsync(Guid id, CancellationToken ct = default) => await ViewAsync(await VisibleAsync(id, Actions.View, ct), ct);

    /// <summary>The rule when the caller may see it (404 otherwise, never a hint it exists) and, for a change, holds the verb at all its sites (403).</summary>
    private async Task<AutomationRule> VisibleAsync(Guid id, string action, CancellationToken ct, bool track = false)
    {
        var q = db.Set<AutomationRule>().AsQueryable();
        if (!track) q = q.AsNoTracking();
        var r = await q.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        if (!await access.MayAsync(Actions.View, r.SiteIds, ct)) throw new NotFoundException(Entity);
        if (action != Actions.View && !await access.MayAsync(action, r.SiteIds, ct)) throw new ForbiddenException("You cannot do this to rules at these sites.");
        return r;
    }

    private async Task<AutomationRuleVersion> VersionAsync(Guid ruleId, int version, CancellationToken ct) =>
        await db.Set<AutomationRuleVersion>().AsNoTracking().SingleAsync(v => v.RuleId == ruleId && v.Version == version, ct);

    private async Task<string> NameOfAsync(Guid? userId, CancellationToken ct)
    {
        if (userId is not { } id) return string.Empty;
        if (id == SystemActor.Id) return SystemActor.Name;
        var u = await db.Set<AppUser>().AsNoTracking().Where(x => x.Id == id).Select(x => new { x.FullName, x.Status }).SingleOrDefaultAsync(ct);
        // E14 / PLT-59 AC3: a deactivated author or enabler reads "Former user"; the rule keeps running
        return u is null || u.Status == "deactivated" ? FormerUser : u.FullName;
    }

    private async Task<RuleView> ViewAsync(AutomationRule r, CancellationToken ct)
    {
        var v = await VersionAsync(r.Id, r.CurrentVersion, ct);
        var clauses = AutomationJson.Clauses(v.Conditions);
        var actions = AutomationJson.Actions(v.Actions);
        var problem = r.State == V.RuleRetired ? null : await evaluator.ReferenceProblemAsync(clauses, actions, ct);
        var attention = r.NeedsAttention || problem is not null;
        var last = await db.Set<AutomationRun>().AsNoTracking().Where(x => x.RuleId == r.Id).OrderByDescending(x => x.Id).Select(x => new { x.Outcome, x.StartedAt, x.CreatedAt })
            .FirstOrDefaultAsync(ct);
        var siteNames = r.SiteIds is { } ids
            ? await db.Set<LocationNode>().AsNoTracking().Where(n => ids.Contains(n.Id)).OrderBy(n => n.Name).Select(n => n.Name).ToListAsync(ct)
            : [];
        var owner = await NameOfAsync(r.CreatedBy, ct);
        return new RuleView(r.Id, r.Code, r.Name, r.Description, r.Priority, r.State, r.CurrentVersion, r.EnabledVersion, v.TriggerEvent, C.EventLabel(v.TriggerEvent),
            AutomationJson.Array(v.Conditions), AutomationJson.Array(v.Actions), v.CooldownMinutes, v.IncludeImports, r.SiteIds, siteNames, r.SiteIds is null, attention,
            r.NeedsAttentionReason ?? problem, await SummaryAsync(v, r.SiteIds, ct), r.TemplateCode, last?.Outcome, last is null ? null : last.StartedAt ?? last.CreatedAt,
            owner, owner, r.CreatedAt, r.EnabledAt, r.EnabledBy is null ? null : await NameOfAsync(r.EnabledBy, ct), r.RetiredAt, r.RowVersion);
    }

    public async Task<IReadOnlyList<RuleVersionView>> VersionsAsync(Guid id, CancellationToken ct = default)
    {
        var r = await VisibleAsync(id, Actions.View, ct);
        var versions = await db.Set<AutomationRuleVersion>().AsNoTracking().Where(v => v.RuleId == r.Id).OrderByDescending(v => v.Version).ToListAsync(ct);
        var result = new List<RuleVersionView>();
        foreach (var v in versions)
        {
            result.Add(new RuleVersionView(v.Version, v.TriggerEvent, C.EventLabel(v.TriggerEvent), AutomationJson.Array(v.Conditions), AutomationJson.Array(v.Actions),
                v.CooldownMinutes, v.IncludeImports, v.SiteIds, r.EnabledVersion == v.Version, r.CurrentVersion == v.Version, v.ChangeNote, v.CreatedAt,
                await NameOfAsync(v.CreatedBy, ct), await SummaryAsync(v, v.SiteIds, ct)));
        }

        return result;
    }

    // ------------------------------------------------------------------------------------------------ RU1 create (and from a template)

    public async Task<RuleView> CreateRuleAsync(JsonObject body, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        var cfg = await EngineConfig.LoadAsync(rules, ct);
        string? templateCode = null;
        if (AutomationJson.Str(body["templateCode"]) is { Length: > 0 } code)
        {
            templateCode = code;
            body = await FromTemplateAsync(code, body, cfg, ct);
        }

        var (input, errors) = await Validation.ParseAsync(body, cfg, ct);
        if (input is null) throw new ValidationException(errors);
        await EnsureScopeAsync(Actions.Create, input.SiteIds, ct);
        await EnsureNameFreeAsync(input.Name, null, ct);

        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var rule = new AutomationRule
        {
            OrgId = org, Id = Ids.New(), Code = await numbering.NextAsync(V.NumberingAppliesTo, null, ct), Name = input.Name, Description = input.Description,
            Priority = input.Priority, State = V.RuleDraft, CurrentVersion = 1, SiteIds = input.SiteIds, TemplateCode = templateCode,
        };
        var version = NewVersion(rule, 1, input);
        var problem = await evaluator.ReferenceProblemAsync(AutomationJson.Clauses(version.Conditions), AutomationJson.Actions(version.Actions), ct);
        rule.NeedsAttention = problem is not null;
        rule.NeedsAttentionReason = problem;
        db.Add(rule);
        db.Add(version);
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(AutomationEvents.RuleCreated, AutomationEntityTypes.Rule, rule.Id, null, Snapshot(rule, version), null), ct);
        log.LogInformation("Automation rule {RuleId} created ({Code})", rule.Id, rule.Code);
        return await ViewAsync(rule, ct);
    }

    private static AutomationRuleVersion NewVersion(AutomationRule rule, int number, RuleInput input) => new()
    {
        OrgId = rule.OrgId, Id = Ids.New(), RuleId = rule.Id, Version = number, TriggerEvent = input.TriggerEvent, Conditions = input.Conditions.ToJsonString(),
        Actions = input.Actions.ToJsonString(), CooldownMinutes = input.CooldownMinutes, IncludeImports = input.IncludeImports, SiteIds = input.SiteIds, ChangeNote = input.ChangeNote,
    };

    private static object Snapshot(AutomationRule r, AutomationRuleVersion v) => new
    {
        code = r.Code, name = r.Name, description = r.Description, priority = r.Priority, state = r.State, version = v.Version, trigger_event = v.TriggerEvent,
        conditions = JsonNode.Parse(v.Conditions), actions = JsonNode.Parse(v.Actions), cooldown_minutes = v.CooldownMinutes, include_imports = v.IncludeImports,
        site_ids = r.SiteIds, template_code = r.TemplateCode,
    };

    /// <summary>Spec 8, RU1: the scope's sites within the caller's verb sites (404 for a site outside them); organization-wide needs the all-sites grant (403).</summary>
    private async Task EnsureScopeAsync(string action, Guid[]? sites, CancellationToken ct)
    {
        var mine = await access.SitesAsync(action, ct);
        if (mine is null) return;
        if (sites is null) throw new CodedException(403, AutomationCodes.ScopeAllSites, "An organization-wide rule needs the permission on all sites; choose your sites instead.");
        if (!sites.All(mine.SiteIds.Contains)) throw new NotFoundException("Site");
    }

    private async Task EnsureNameFreeAsync(string name, Guid? except, CancellationToken ct)
    {
        var normalized = name.Trim().ToLower();
        var taken = await db.Set<AutomationRule>().AsNoTracking()
            .AnyAsync(r => r.State != V.RuleRetired && r.Name.Trim().ToLower() == normalized && (except == null || r.Id != except), ct);
        if (taken) throw new ValidationException("name", "A rule with this name already exists. Choose another name.");
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } pg)
        {
            if (pg.ConstraintName == V.RuleNameUnique) throw new ValidationException("name", "A rule with this name already exists. Choose another name.");
            if (pg.ConstraintName == V.RuleVersionUnique) throw new ConcurrencyException();
            throw;
        }
    }

    // ------------------------------------------------------------------------------------------------ RU2 / RU6 edit (a new version)

    public async Task<RuleView> EditRuleAsync(Guid id, JsonObject body, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        var rule = await VisibleAsync(id, Actions.Edit, ct, track: true);
        var rv = body["rowVersion"] is { } n && AutomationEvaluator.NumberOf(n) is { } x ? (int)x : (int?)null;
        if (rv is null) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != rule.RowVersion) throw new ConcurrencyException(await ViewAsync(rule, ct));
        if (rule.State == V.RuleRetired) throw new CodedException(409, AutomationCodes.InvalidTransition, "A retired rule cannot be changed.");
        var cfg = await EngineConfig.LoadAsync(rules, ct);
        var (input, errors) = await Validation.ParseAsync(body, cfg, ct);
        if (input is null) throw new ValidationException(errors);
        await EnsureScopeAsync(Actions.Edit, input.SiteIds, ct);
        await EnsureNameFreeAsync(input.Name, rule.Id, ct);

        var before = Snapshot(rule, await VersionAsync(rule.Id, rule.CurrentVersion, ct));
        var version = NewVersion(rule, rule.CurrentVersion + 1, input);
        rule.Name = input.Name;
        rule.Description = input.Description;
        rule.Priority = input.Priority;
        rule.SiteIds = input.SiteIds;
        rule.CurrentVersion = version.Version;
        var problem = await evaluator.ReferenceProblemAsync(AutomationJson.Clauses(version.Conditions), AutomationJson.Actions(version.Actions), ct);
        rule.NeedsAttention = problem is not null;
        rule.NeedsAttentionReason = problem;
        db.Add(version);
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(AutomationEvents.RuleEdited, AutomationEntityTypes.Rule, rule.Id, before, Snapshot(rule, version), input.ChangeNote), ct);
        return await ViewAsync(rule, ct);
    }

    // ------------------------------------------------------------------------------------------------ RU4 enable, RU5 disable, RU7 retire

    public async Task<RuleView> EnableAsync(Guid id, RuleTransitionRequest req, CancellationToken ct = default)
    {
        var rule = await TransitionTargetAsync(id, Actions.Enable, req, ct);
        if (rule.State == V.RuleRetired) throw new CodedException(409, AutomationCodes.InvalidTransition, "A retired rule cannot be enabled.");
        if (rule.State == V.RuleEnabled && rule.EnabledVersion == rule.CurrentVersion) throw new CodedException(409, AutomationCodes.AlreadyEnabled, "This version of the rule is already enabled.");
        var version = await VersionAsync(rule.Id, rule.CurrentVersion, ct);
        if (await evaluator.ReferenceProblemAsync(AutomationJson.Clauses(version.Conditions), AutomationJson.Actions(version.Actions), ct) is { } why)
        {
            throw new CodedException(409, AutomationCodes.NeedsAttention, $"This rule needs attention before it can be enabled: {why}");
        }

        var old = new { state = rule.State, enabled_version = rule.EnabledVersion };
        rule.State = V.RuleEnabled;
        rule.EnabledVersion = rule.CurrentVersion;
        rule.EnabledAt = clock.UtcNow;
        rule.EnabledBy = actor.ActorId;
        rule.EnabledSnapshot = (await EnableSnapshotAsync(ct)).ToJsonString();
        rule.NeedsAttention = false;
        rule.NeedsAttentionReason = null;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(AutomationEvents.RuleEnabled, AutomationEntityTypes.Rule, rule.Id, old,
            new { state = rule.State, enabled_version = rule.EnabledVersion, enabled_at = rule.EnabledAt, code = rule.Code }, Reason(req)), ct);
        return await ViewAsync(rule, ct);
    }

    /// <summary>K137 (RS): the enabler's work order verbs and sites at enable time; the engine never lets an action exceed them.</summary>
    private async Task<JsonObject> EnableSnapshotAsync(CancellationToken ct)
    {
        var grants = new JsonObject();
        var a = await access.AccessAsync(ct);
        foreach (var key in new[] { "work_orders.view", "work_orders.create", "work_orders.edit", "work_orders.assign", "automation.enable" })
        {
            if (a is null)
            {
                grants[key] = new JsonObject { ["all"] = true };
                continue;
            }

            if (!a.Grants.TryGetValue(key, out var set)) continue;
            grants[key] = set.AllSites ? new JsonObject { ["all"] = true } : new JsonObject { ["all"] = false, ["sites"] = new JsonArray([.. set.SiteIds.Select(s => (JsonNode?)JsonValue.Create(s.ToString()))]) };
        }

        return new JsonObject { ["grants"] = grants, ["taken_at"] = clock.UtcNow.ToString("O") };
    }

    public async Task<RuleView> DisableAsync(Guid id, RuleTransitionRequest req, CancellationToken ct = default)
    {
        var rule = await TransitionTargetAsync(id, Actions.Enable, req, ct);
        if (rule.State != V.RuleEnabled) throw new CodedException(409, AutomationCodes.InvalidTransition, "Only an enabled rule can be disabled.");
        var old = new { state = rule.State };
        rule.State = V.RuleDisabled;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(AutomationEvents.RuleDisabled, AutomationEntityTypes.Rule, rule.Id, old, new { state = rule.State, code = rule.Code }, Reason(req)), ct);
        return await ViewAsync(rule, ct);
    }

    public async Task<RuleView> RetireAsync(Guid id, RuleTransitionRequest req, CancellationToken ct = default)
    {
        var rule = await TransitionTargetAsync(id, Actions.Administer, req, ct);
        // spec 7.1 RU7: from Draft or Disabled (an enabled rule is disabled first); Retired is terminal
        if (rule.State is not (V.RuleDraft or V.RuleDisabled)) throw new CodedException(409, AutomationCodes.InvalidTransition, "Disable the rule before retiring it; a retired rule is final.");
        var old = new { state = rule.State };
        rule.State = V.RuleRetired;
        rule.RetiredAt = clock.UtcNow;
        rule.RetiredBy = actor.ActorId;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(AutomationEvents.RuleRetired, AutomationEntityTypes.Rule, rule.Id, old, new { state = rule.State, code = rule.Code }, Reason(req)), ct);
        return await ViewAsync(rule, ct);
    }

    private async Task<AutomationRule> TransitionTargetAsync(Guid id, string action, RuleTransitionRequest req, CancellationToken ct)
    {
        var rule = await VisibleAsync(id, action, ct, track: true);
        if (req.RowVersion is { } rv && rv != rule.RowVersion) throw new ConcurrencyException(await ViewAsync(rule, ct));
        if (req.Reason is { Length: > C.ReasonMax }) throw new ValidationException("reason", $"Keep the reason to {C.ReasonMax} characters.");
        return rule;
    }

    private static string? Reason(RuleTransitionRequest req) => string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim();

    // ------------------------------------------------------------------------------------------------ templates (spec 6.9)

    private sealed record Template(string Code, string Name, string Description, string Trigger, string[] Parameters);

    private static readonly Template[] Templates =
    [
        new("overdue_notify_supervisor", "Overdue N days, notify supervisor", "When an open work order is a number of days past its due date (site-local), notify the supervisors at its site.",
            AutomationTriggerEvents.SyntheticOverdue, ["days"]),
        new("emergency_created_notify_role", "Emergency work order created, notify a role", "When an Emergency work order is created, notify a role at its site.",
            AutomationTriggerEvents.WorkOrderCreated, ["roleId"]),
        new("on_hold_notify_planner", "On hold too long, notify planner", "When a work order has been on hold longer than the threshold, notify the planners at its site.",
            AutomationTriggerEvents.SyntheticOnHoldAge, ["roleId"]),
        new("repeat_failure_create_inspection", "Repeat failure, create an inspection work order", "When the same asset fails again within the window, create an inspection work order from a template.",
            AutomationTriggerEvents.SyntheticRepeatFailure, ["templateId"]),
        new("downtime_notify_role", "Downtime over the threshold, notify a role", "When an asset has been out of service longer than the threshold, notify a role at its site.",
            AutomationTriggerEvents.SyntheticDowntime, ["roleId"]),
        new("pm_missed_notify_planner", "PM cycle missed, notify planner", "When a PM cycle is missed, notify the planners at its site.",
            AutomationTriggerEvents.PmCycleMissed, ["roleId"]),
    ];

    public Task<IReadOnlyList<RuleTemplateView>> TemplatesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<RuleTemplateView>>([.. Templates.Select(t => new RuleTemplateView(t.Code, t.Name, t.Description, t.Trigger, t.Parameters))]);

    /// <summary>A template body (spec 6.9): readable parameters filled from the request or from rule data; the rule is created Draft like any other.</summary>
    private async Task<JsonObject> FromTemplateAsync(string code, JsonObject request, EngineConfig cfg, CancellationToken ct)
    {
        var t = Templates.FirstOrDefault(x => x.Code == code) ?? throw new ValidationException("templateCode", "Choose a template from the gallery.");
        var p = request["params"] as JsonObject ?? [];
        async Task<JsonObject> NotifyRole(string baseline, string message)
        {
            var role = AutomationJson.Str(p["roleId"]) is { } given ? given
                : (await db.Set<Role>().AsNoTracking().Where(r => r.Baseline && r.Name == baseline && r.Status == "active").Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct))?.ToString();
            return role is null
                ? new JsonObject { ["kind"] = V.ActionNotify, ["params"] = new JsonObject { ["recipients"] = C.RecipientSupervisors, ["message"] = message } }
                : new JsonObject { ["kind"] = V.ActionNotify, ["params"] = new JsonObject { ["recipients"] = C.RecipientRole, ["roleId"] = role, ["message"] = message } };
        }

        JsonArray conditions = [];
        JsonArray actions;
        switch (t.Code)
        {
            case "overdue_notify_supervisor":
                var days = AutomationEvaluator.NumberOf(p["days"]) ?? cfg.OverdueDays;
                conditions.Add(new JsonObject { ["field"] = "overdue_days", ["op"] = "gte", ["value"] = JsonValue.Create(days) });
                actions = [new JsonObject { ["kind"] = V.ActionNotify, ["params"] = new JsonObject { ["recipients"] = C.RecipientSupervisors, ["message"] = "Work order {{number}} ({{title}}) is overdue." } }];
                break;
            case "emergency_created_notify_role":
                conditions.Add(new JsonObject { ["field"] = "priority", ["op"] = "eq", ["value"] = "emergency" });
                actions = [await NotifyRole(BaselineRoles.Supervisor, "Emergency work order {{number}} was created: {{title}}.")];
                break;
            case "on_hold_notify_planner":
                actions = [await NotifyRole(BaselineRoles.Planner, "Work order {{number}} ({{title}}) has been on hold too long.")];
                break;
            case "repeat_failure_create_inspection":
                actions = [new JsonObject { ["kind"] = V.ActionCreateWorkOrder, ["params"] = new JsonObject { ["templateId"] = AutomationJson.Str(p["templateId"]) } }];
                break;
            case "downtime_notify_role":
                actions = [await NotifyRole(BaselineRoles.Supervisor, "Asset {{number}} has been out of service longer than the threshold.")];
                break;
            default:
                actions = [await NotifyRole(BaselineRoles.Planner, "A PM cycle was missed: {{number}}.")];
                break;
        }

        return new JsonObject
        {
            ["name"] = AutomationJson.Str(request["name"]) is { Length: > 0 } n ? n : t.Name, ["description"] = t.Description, ["priority"] = request["priority"]?.DeepClone(),
            ["triggerEvent"] = t.Trigger, ["conditions"] = conditions, ["actions"] = actions, ["siteIds"] = request["siteIds"]?.DeepClone(),
            ["includeImports"] = false, ["cooldownMinutes"] = 0,
        };
    }

    // ------------------------------------------------------------------------------------------------ readable summary (spec 9)

    private async Task<string> SummaryAsync(AutomationRuleVersion v, Guid[]? sites, CancellationToken ct)
    {
        var clauses = AutomationJson.Clauses(v.Conditions);
        var parts = new List<string> { $"When {C.EventLabel(v.TriggerEvent).ToLowerInvariant()}" };
        if (clauses.Count > 0) parts.Add("if " + string.Join(" and ", clauses.Select(AutomationEvaluator.Describe)));
        var actions = new List<string>();
        foreach (var a in AutomationJson.Actions(v.Actions)) actions.Add(await DescribeAsync(a, ct));
        var scope = sites is null ? "at every site" : $"at {sites.Length} site(s)";
        return $"{string.Join(", ", parts)}, {scope}: {string.Join("; then ", actions)}.";
    }

    internal async Task<string> DescribeAsync(RuleAction a, CancellationToken ct)
    {
        switch (a.Kind)
        {
            case V.ActionNotify:
                var who = a.Text("recipients") switch
                {
                    C.RecipientRole => "role " + (a.Id("roleId") is { } r ? await db.Set<Role>().AsNoTracking().Where(x => x.Id == r).Select(x => x.Name).SingleOrDefaultAsync(ct) : null),
                    C.RecipientTeam => "team " + (a.Id("teamId") is { } t ? await db.Set<Team>().AsNoTracking().Where(x => x.Id == t).Select(x => x.Name).SingleOrDefaultAsync(ct) : null),
                    C.RecipientAssignee => "the order's assignee",
                    _ => "the record's supervisors",
                };
                return $"notify {who}";
            case V.ActionAssign:
                return a.Id("teamId") is { } team
                    ? "assign to team " + await db.Set<Team>().AsNoTracking().Where(x => x.Id == team).Select(x => x.Name).SingleOrDefaultAsync(ct)
                    : "leave in the site queue";
            case V.ActionSetField:
                var label = a.Text("value") is { } code && (await evaluator.PrioritiesAsync(ct)).TryGetValue(code, out var p) ? p.Label : a.Text("value");
                return $"set {a.Text("field")} to {label}";
            case V.ActionCreateWorkOrder:
                var template = a.Id("templateId") is { } id ? await db.Set<WorkOrderTemplate>().AsNoTracking().Where(x => x.Id == id).Select(x => x.Name).SingleOrDefaultAsync(ct) : null;
                return $"create a work order from template {template}";
            default:
                return a.Kind;
        }
    }

    // ------------------------------------------------------------------------------------------------ catalog (K141, K144)

    public async Task<AutomationCatalog> CatalogAsync(CancellationToken ct = default)
    {
        var cfg = await EngineConfig.LoadAsync(rules, ct);
        var types = (await evaluator.TypesAsync(ct)).Where(t => t.Value.Active).Select(t => new CatalogValue(t.Key, t.Value.Label)).ToList();
        var priorities = (await evaluator.PrioritiesAsync(ct)).Where(p => p.Value.Active).OrderBy(p => p.Value.Rank).Select(p => new CatalogValue(p.Key, p.Value.Label)).ToList();
        var sites = await db.Set<LocationNode>().AsNoTracking().Where(n => n.IsRoot).OrderBy(n => n.Name).Select(n => new CatalogValue(n.Id.ToString(), n.Name)).ToListAsync(ct);
        IReadOnlyList<CatalogValue> yesNo = [new("true", "Yes"), new("false", "No")];
        var fields = C.Fields.Select(f => new CatalogField(f.Field, f.Label, f.Type, f.Ops, f.Field switch
        {
            "type" => types,
            "priority" => priorities,
            "status" => C.Statuses,
            "source" => C.Sources,
            "pm.kind" => C.PmKindValues,
            "inspection.result" => C.InspectionResultValues,
            "site" or "asset.site" => sites,
            _ when f.Type == C.TypeBool => yesNo,
            _ => [],
        })).ToList();
        return new AutomationCatalog(
            [.. AutomationTriggerEvents.All.Select(e => new CatalogEvent(e.Code, e.Label, e.Synthetic, e.SubjectType))], fields, C.Operators, C.Actions, C.NotifyRecipients,
            C.AssignTargets, [.. cfg.SettableFields.Select(f => new CatalogSettableField(f, C.SettableLabels.GetValueOrDefault(f, C.Words(f))))], C.Placeholders);
    }
}
