using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Automation.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using C = Wrenchwell.Modules.Automation.AutomationCatalogData;
using V = Wrenchwell.Data.Entities.Run4AutomationValues;

namespace Wrenchwell.Modules.Automation;

/// <summary>
/// The facts a rule sees about the record an event is about (spec 6.1 step 2: the ORIGINAL event state, read once per event before any rule
/// acts): the K134 allow-list of the subject plus one hop, and what the safeguards need (regulated, safety-flagged, priority rank, site).
/// </summary>
public sealed class SubjectFacts
{
    public required string SubjectType { get; init; }

    public required Guid SubjectId { get; init; }

    public bool Exists { get; init; }

    public Guid? SiteId { get; init; }

    public string Zone { get; init; } = "UTC";

    public string? Label { get; init; }

    public bool IsWorkOrder => SubjectType == AutomationTriggerEvents.SubjectWorkOrder && Exists;

    /// <summary>K138: a regulated record (regulated type, closeout level regulated_inspection, sealed, an inspection instance, a regulated PM): notify only.</summary>
    public bool Regulated { get; init; }

    public bool Safety { get; init; }

    public short? PriorityRank { get; init; }

    public string? Status { get; init; }

    public string? Title { get; init; }

    public string? TypeLabel { get; init; }

    public string? PriorityLabel { get; init; }

    public Guid? AssetId { get; init; }

    public Dictionary<string, object?> Values { get; init; } = new(StringComparer.Ordinal);
}

/// <summary>The decision of the guards for one rule on one event (null outcome = every guard passed: the run may execute).</summary>
public sealed record GuardDecision(string? Outcome, string? Reason, IReadOnlyList<DryRunCondition> Conditions, bool ConditionsMatched);

/// <summary>
/// Facts, conditions and the safeguards of the engine (Automation spec 6.1-6.7; K134, K136-K138), shared by the engine and the dry run so a
/// rehearsal decides exactly as a run would. Every check is in code, before any action; nothing here writes.
/// </summary>
public sealed class AutomationEvaluator(AppDbContext db, IClock clock)
{
    private Dictionary<string, (Guid Id, string Label, bool Active)>? _types;
    private Dictionary<string, (Guid Id, string Label, bool Active, short Rank)>? _priorities;

    public async Task<IReadOnlyDictionary<string, (Guid Id, string Label, bool Active)>> TypesAsync(CancellationToken ct) =>
        _types ??= (await ListAsync(WorkOrderLists.Type, ct)).ToDictionary(v => v.Code, v => (v.Id, v.Label, v.Active), StringComparer.OrdinalIgnoreCase);

    public async Task<IReadOnlyDictionary<string, (Guid Id, string Label, bool Active, short Rank)>> PrioritiesAsync(CancellationToken ct)
    {
        if (_priorities is not null) return _priorities;
        var values = await ListAsync(WorkOrderLists.Priority, ct);
        var ranks = await db.Set<WorkOrderPrioritySetting>().AsNoTracking().ToDictionaryAsync(s => s.PriorityValueId, s => s.Rank, ct);
        _priorities = values.ToDictionary(v => v.Code, v => (v.Id, v.Label, v.Active, ranks.TryGetValue(v.Id, out var r) ? r : short.MaxValue), StringComparer.OrdinalIgnoreCase);
        return _priorities;
    }

    private async Task<List<ConfigListValue>> ListAsync(string listName, CancellationToken ct)
    {
        var normalized = listName.ToLowerInvariant();
        return await (from v in db.Set<ConfigListValue>().AsNoTracking()
                      join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                      where l.OwningArea == WorkOrderLists.Area && l.NameNormalized == normalized
                      orderby v.SortOrder, v.Code
                      select v).ToListAsync(ct);
    }

    // ------------------------------------------------------------------------------------------------ facts

    public async Task<SubjectFacts> FactsAsync(string subjectType, Guid subjectId, Guid? eventSiteId, CancellationToken ct)
    {
        return subjectType switch
        {
            AutomationTriggerEvents.SubjectWorkOrder => await WorkOrderFactsAsync(subjectId, eventSiteId, ct),
            AutomationTriggerEvents.SubjectAsset => await AssetFactsAsync(subjectId, eventSiteId, ct),
            AutomationTriggerEvents.SubjectInspection => await InspectionFactsAsync(subjectId, eventSiteId, ct),
            AutomationTriggerEvents.SubjectPmCycle => await PmCycleFactsAsync(subjectId, eventSiteId, ct),
            // Run 13 R5 FLT-55 (FL23): a pack record (a regulated Fleet or Safety record) is never a rule subject; a sample of one (the dry run)
            // still reads its own site, so the answer is the regulated denial rather than the site-scope one. Regulated stays true (notify only).
            RegulatedSubjects.PackRecord => await PackRecordFactsAsync(subjectId, eventSiteId, ct),
            // G4-B10 (fail closed): a subject type the evaluator does not know is treated as a regulated record, so only notify may run on it (K138)
            _ => new SubjectFacts { SubjectType = subjectType, SubjectId = subjectId, Exists = true, SiteId = eventSiteId, Zone = await ZoneAsync(eventSiteId, ct), Regulated = true },
        };
    }

    private async Task<SubjectFacts> PackRecordFactsAsync(Guid id, Guid? eventSite, CancellationToken ct)
    {
        var site = await db.Set<PackRecord>().AsNoTracking().Where(r => r.Id == id).Select(r => (Guid?)r.SiteId).SingleOrDefaultAsync(ct) ?? eventSite;
        return new SubjectFacts { SubjectType = RegulatedSubjects.PackRecord, SubjectId = id, Exists = true, SiteId = site, Zone = await ZoneAsync(site, ct), Regulated = true };
    }

    private async Task<string> ZoneAsync(Guid? siteId, CancellationToken ct) =>
        siteId is { } s ? await db.Set<Site>().AsNoTracking().Where(x => x.Id == s).Select(x => x.TimeZone).SingleOrDefaultAsync(ct) ?? "UTC" : "UTC";

    private async Task<SubjectFacts> WorkOrderFactsAsync(Guid id, Guid? eventSite, CancellationToken ct)
    {
        var w = await db.Set<WorkOrder>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (w is null) return new SubjectFacts { SubjectType = AutomationTriggerEvents.SubjectWorkOrder, SubjectId = id, SiteId = eventSite };
        var zone = await ZoneAsync(w.SiteId, ct);
        var types = await TypesAsync(ct);
        var priorities = await PrioritiesAsync(ct);
        var type = types.FirstOrDefault(t => t.Value.Id == w.TypeId);
        var priority = priorities.FirstOrDefault(p => p.Value.Id == w.PriorityId);
        var setting = await db.Set<WorkOrderTypeSetting>().AsNoTracking().Where(s => s.TypeValueId == w.TypeId).Select(s => new { s.Regulated }).SingleOrDefaultAsync(ct);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = type.Key, ["priority"] = priority.Key, ["status"] = w.Status, ["safety"] = w.SafetyFlag, ["planned"] = w.PlannedWork, ["source"] = w.Source,
            ["site"] = w.SiteId.ToString(), ["estimated_cost"] = w.EstimatedCost,
            ["overdue_days"] = w.DueDate is { } due ? (decimal?)(SiteDateMath.ToSiteLocalDate(clock.UtcNow, zone).DayNumber - due.DayNumber) : null,
        };
        var assetId = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.WorkOrderId == w.Id && l.RemovedAt == null).OrderBy(l => l.Sequence)
            .Select(l => (Guid?)l.AssetId).FirstOrDefaultAsync(ct);
        await AssetValuesAsync(assetId, values, ct);
        var pm = w.PmScheduleId is { } pmId ? await db.Set<PmSchedule>().AsNoTracking().Where(p => p.Id == pmId).Select(p => new { p.Regulated, p.Kind }).SingleOrDefaultAsync(ct) : null;
        values["pm.regulated"] = pm?.Regulated;
        values["pm.kind"] = pm?.Kind;
        var inspection = await db.Set<InspectionInstance>().AsNoTracking().Where(i => i.WorkOrderId == w.Id).Select(i => new { i.Authority, i.Result }).FirstOrDefaultAsync(ct);
        values["inspection.authority"] = inspection?.Authority;
        values["inspection.result"] = inspection?.Result;
        var regulated = (setting?.Regulated ?? false) || w.CloseoutLevel == CloseoutLevels.RegulatedInspection || w.SealedRegulated == true
                        || WorkOrderStatuses.IsSealed(w.Status) || (pm?.Regulated ?? false);
        return new SubjectFacts
        {
            SubjectType = AutomationTriggerEvents.SubjectWorkOrder, SubjectId = w.Id, Exists = true, SiteId = w.SiteId, Zone = zone, Label = w.Number, Regulated = regulated,
            Safety = w.SafetyFlag, PriorityRank = priority.Key is null ? null : priority.Value.Rank, Status = w.Status, Title = w.Title,
            TypeLabel = type.Key is null ? null : type.Value.Label, PriorityLabel = priority.Key is null ? null : priority.Value.Label, AssetId = assetId, Values = values,
        };
    }

    private async Task AssetValuesAsync(Guid? assetId, Dictionary<string, object?> values, CancellationToken ct)
    {
        var a = assetId is { } id ? await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) : null;
        values["asset.class"] = a is null ? null : await db.Set<AssetClass>().AsNoTracking().Where(c => c.Id == a.AssetClassId).Select(c => c.Name).SingleOrDefaultAsync(ct);
        values["asset.criticality"] = a?.CriticalityLevelId is { } cl ? await db.Set<CriticalityLevel>().AsNoTracking().Where(c => c.Id == cl).Select(c => c.Label).SingleOrDefaultAsync(ct) : null;
        values["asset.safety_critical"] = a?.SafetyCritical;
        values["asset.site"] = a is null ? null : (await SiteOfLocationAsync(a.LocationId, ct))?.ToString();
    }

    public async Task<Guid?> SiteOfLocationAsync(Guid locationId, CancellationToken ct) =>
        await (from c in db.Set<LocationClosure>().AsNoTracking()
               join n in db.Set<LocationNode>().AsNoTracking() on c.AncestorId equals n.Id
               where c.DescendantId == locationId && n.IsRoot
               select (Guid?)n.Id).FirstOrDefaultAsync(ct);

    private async Task<SubjectFacts> AssetFactsAsync(Guid id, Guid? eventSite, CancellationToken ct)
    {
        var a = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return new SubjectFacts { SubjectType = AutomationTriggerEvents.SubjectAsset, SubjectId = id, SiteId = eventSite };
        var site = await SiteOfLocationAsync(a.LocationId, ct) ?? eventSite;
        var values = new Dictionary<string, object?>(StringComparer.Ordinal) { ["site"] = site?.ToString(), ["safety"] = a.SafetyCritical };
        await AssetValuesAsync(a.Id, values, ct);
        return new SubjectFacts
        {
            SubjectType = AutomationTriggerEvents.SubjectAsset, SubjectId = a.Id, Exists = true, SiteId = site, Zone = await ZoneAsync(site, ct), Label = a.Tag, Safety = a.SafetyCritical,
            AssetId = a.Id, Title = a.Name, Values = values,
        };
    }

    private async Task<SubjectFacts> InspectionFactsAsync(Guid id, Guid? eventSite, CancellationToken ct)
    {
        var i = await db.Set<InspectionInstance>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        var site = i?.SiteId ?? eventSite;
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["site"] = site?.ToString(), ["inspection.authority"] = i?.Authority, ["inspection.result"] = i?.Result, ["pm.regulated"] = true,
        };
        await AssetValuesAsync(i?.AssetId, values, ct);
        // K138: an inspection instance is a regulated record (notify only)
        return new SubjectFacts
        {
            SubjectType = AutomationTriggerEvents.SubjectInspection, SubjectId = id, Exists = i is not null, SiteId = site, Zone = await ZoneAsync(site, ct), Label = i?.Number, Regulated = true,
            AssetId = i?.AssetId, Values = values,
        };
    }

    private async Task<SubjectFacts> PmCycleFactsAsync(Guid id, Guid? eventSite, CancellationToken ct)
    {
        var pm = await (from c in db.Set<PmCycle>().AsNoTracking()
                        join p in db.Set<PmSchedule>().AsNoTracking() on c.PmScheduleId equals p.Id
                        where c.Id == id
                        select new { p.Regulated, p.Kind, p.Number }).SingleOrDefaultAsync(ct);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal) { ["site"] = eventSite?.ToString(), ["pm.regulated"] = pm?.Regulated, ["pm.kind"] = pm?.Kind };
        return new SubjectFacts
        {
            SubjectType = AutomationTriggerEvents.SubjectPmCycle, SubjectId = id, Exists = pm is not null, SiteId = eventSite, Zone = await ZoneAsync(eventSite, ct), Label = pm?.Number,
            Regulated = pm?.Regulated ?? false, Values = values,
        };
    }

    // ------------------------------------------------------------------------------------------------ conditions (K134: AND only)

    public static bool Matches(Clause c, IReadOnlyDictionary<string, object?> values)
    {
        values.TryGetValue(c.Field, out var actual);
        return c.Op switch
        {
            "is_null" => actual is null,
            "is_not_null" => actual is not null,
            "eq" => actual is not null && EqualTo(actual, c.Value),
            "ne" => actual is null || !EqualTo(actual, c.Value),
            "in" => actual is not null && c.Value is JsonArray a && a.Any(v => EqualTo(actual, v)),
            "not_in" => actual is null || !(c.Value is JsonArray b && b.Any(v => EqualTo(actual, v))),
            "gt" => Compare(actual, c.Value) is > 0,
            "gte" => Compare(actual, c.Value) is >= 0,
            "lt" => Compare(actual, c.Value) is < 0,
            "lte" => Compare(actual, c.Value) is <= 0,
            _ => false,
        };
    }

    private static bool EqualTo(object actual, JsonNode? expected)
    {
        if (expected is null) return false;
        switch (actual)
        {
            case bool b:
                return BoolOf(expected) is { } e && e == b;
            case decimal or int or long or double:
                return NumberOf(expected) is { } n && Convert.ToDecimal(actual, CultureInfo.InvariantCulture) == n;
            default:
                return string.Equals(Convert.ToString(actual, CultureInfo.InvariantCulture), AutomationJson.Str(expected), StringComparison.OrdinalIgnoreCase);
        }
    }

    private static int? Compare(object? actual, JsonNode? expected)
    {
        if (actual is null || NumberOf(expected) is not { } n) return null;
        try
        {
            return Convert.ToDecimal(actual, CultureInfo.InvariantCulture).CompareTo(n);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException)
        {
            return null;
        }
    }

    public static decimal? NumberOf(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<decimal>(out var d)) return d;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<double>(out var f)) return (decimal)f;
        return v.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var p) ? p : null;
    }

    public static bool? BoolOf(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<bool>(out var b)) return b;
        return v.TryGetValue<string>(out var s) && bool.TryParse(s, out var p) ? p : null;
    }

    // ------------------------------------------------------------------------------------------------ references (E15: needs attention)

    /// <summary>The first retired reference of a version (a team, a role, a work order template, a priority or type value), or null.</summary>
    public async Task<string?> ReferenceProblemAsync(IReadOnlyList<Clause> clauses, IReadOnlyList<RuleAction> actions, CancellationToken ct)
    {
        foreach (var a in actions)
        {
            if (a.Id("teamId") is { } team && !await db.Set<Team>().AsNoTracking().AnyAsync(t => t.Id == team && t.Status == "active", ct))
            {
                return $"Action {a.Index + 1} names a team that is retired or no longer exists.";
            }

            if (a.Kind == V.ActionNotify && a.Id("roleId") is { } role && !await db.Set<Role>().AsNoTracking().AnyAsync(r => r.Id == role && r.Status == "active", ct))
            {
                return $"Action {a.Index + 1} names a role that is retired or no longer exists.";
            }

            if (a.Kind == V.ActionCreateWorkOrder && a.Id("templateId") is { } template
                && !await db.Set<WorkOrderTemplate>().AsNoTracking().AnyAsync(t => t.Id == template && t.Status == ChecklistValues.Active, ct))
            {
                return $"Action {a.Index + 1} names a work order template that is retired or no longer exists.";
            }

            if (a.Kind == V.ActionSetField && a.Text("field") == "priority" && a.Text("value") is { } code
                && !((await PrioritiesAsync(ct)).TryGetValue(code, out var p) && p.Active))
            {
                return $"Action {a.Index + 1} sets a priority that is retired.";
            }
        }

        foreach (var c in clauses.Where(c => c.Field is "type" or "priority"))
        {
            var codes = c.Value is JsonArray arr ? arr.Select(AutomationJson.Str) : [AutomationJson.Str(c.Value)];
            foreach (var code in codes.Where(x => x is not null))
            {
                var active = c.Field == "type"
                    ? (await TypesAsync(ct)).TryGetValue(code!, out var t) && t.Active
                    : (await PrioritiesAsync(ct)).TryGetValue(code!, out var p) && p.Active;
                if (!active) return $"A condition names the {(c.Field == "type" ? "work order type" : "priority")} {code}, which is retired.";
            }
        }

        return null;
    }

    // ------------------------------------------------------------------------------------------------ the guards (spec 6.1 step 3, 6.7)

    /// <summary>
    /// The pre-action guards in their order: needs attention, the rule's site scope (the system actor sees every site, so the engine checks,
    /// E7), imports (opt-in), loops (own rule in the chain, depth cap), the AND-ed conditions, then the hard deny list per action (K138) and the
    /// enabler's verbs and sites (K137). Caps, cooldown and duplicates are the engine's (they read the run log).
    /// </summary>
    public async Task<GuardDecision> GuardsAsync(AutomationRule rule, AutomationRuleVersion version, SubjectFacts facts, bool imported, IReadOnlyCollection<Guid> chain, int depth,
        EngineConfig cfg, bool checkPermission, CancellationToken ct)
    {
        var clauses = AutomationJson.Clauses(version.Conditions);
        var actions = AutomationJson.Actions(version.Actions);
        var conditions = clauses.Select(c => new DryRunCondition(c.Field, Describe(c), Matches(c, facts.Values))).ToList();
        var matched = conditions.All(c => c.Matched);

        if (rule.NeedsAttention || await ReferenceProblemAsync(clauses, actions, ct) is not null) return new(V.OutcomeSkipped, V.ReasonNeedsAttention, conditions, matched);
        var site = facts.SiteId;
        // G4-B2 (CSE-B2): the scope is the EVALUATED version's snapshot (the engine passes the enabled version), never the rule's current copy
        if (version.SiteIds is { } sites && (site is not { } s || !sites.Contains(s))) return new(V.OutcomeSkipped, V.ReasonDeniedScope, conditions, matched);
        if (imported && !version.IncludeImports) return new(V.OutcomeSkipped, V.ReasonImportExcluded, conditions, matched);
        if (chain.Contains(rule.Id)) return new(V.OutcomeLoopBlocked, V.ReasonSelfChain, conditions, matched);
        if (depth > 0 && depth >= cfg.DepthCap) return new(V.OutcomeLoopBlocked, V.ReasonDepthCap, conditions, matched);
        if (!matched) return new(V.OutcomeSkipped, V.ReasonConditionsFalse, conditions, matched);
        if (await ActionRefusalAsync(actions, facts, cfg, ct) is { } refusal) return new(V.OutcomeSkipped, refusal, conditions, matched);
        if (checkPermission && PermissionRefusal(actions, rule.EnabledSnapshot, site) is { } denied) return new(V.OutcomeSkipped, denied, conditions, matched);
        return new(null, null, conditions, matched);
    }

    /// <summary>K138: a rule never signs, approves, certifies, closes or changes a status, a clock or a due date; never touches a regulated record except to notify; never lowers a safety-flagged order's priority.</summary>
    public async Task<string?> ActionRefusalAsync(IReadOnlyList<RuleAction> actions, SubjectFacts facts, EngineConfig cfg, CancellationToken ct)
    {
        if (actions.Any(a => !V.ActionKinds.Contains(a.Kind))) return V.ReasonDeniedSafeguard;
        // Run 13 R5 FLT-55-AC1: on a regulated record every non-notify action is denied_regulated, whatever it would set (the field guards below
        // answer for work orders)
        if (facts.Regulated && actions.Any(a => a.Kind != V.ActionNotify)) return V.ReasonDeniedRegulated;
        foreach (var a in actions)
        {
            if (a.Kind == V.ActionSetField)
            {
                var field = a.Text("field");
                if (field is null || C.NeverSettable.Contains(field) || !cfg.SettableFields.Contains(field, StringComparer.Ordinal)) return V.ReasonDeniedSafeguard;
            }

            if (a.Kind == V.ActionAssign && (a.Params.ContainsKey("userId") || a.Params.ContainsKey("userIds"))) return V.ReasonDeniedSafeguard;
        }

        foreach (var a in actions.Where(a => a.Kind != V.ActionNotify))
        {
            if (facts.Regulated) return V.ReasonDeniedRegulated;
            if (a.Kind is V.ActionAssign or V.ActionSetField && !facts.IsWorkOrder) return V.ReasonTargetInvalid;
            if (a.Kind == V.ActionSetField && a.Text("field") == "priority")
            {
                var target = a.Text("value") is { } code && (await PrioritiesAsync(ct)).TryGetValue(code, out var p) ? p.Rank : (short?)null;
                if (target is null) return V.ReasonTargetInvalid;
                // spec 6.7.4: a safety-flagged order's priority is never lowered (rank 1 is the most urgent)
                if (facts.Safety && facts.PriorityRank is { } current && target > current) return V.ReasonDeniedSafeguard;
            }
        }

        return null;
    }

    /// <summary>The work order verb each action needs (notify only reads and needs none beyond the rule itself).</summary>
    public static string? VerbOf(string kind) => kind switch
    {
        V.ActionAssign => "work_orders.assign",
        V.ActionSetField => "work_orders.edit",
        V.ActionCreateWorkOrder => "work_orders.create",
        _ => null,
    };

    /// <summary>
    /// K137 (RS, conservative): an action never exceeds what the person who last enabled the rule could do at enable time (the enable snapshot
    /// holds their verbs and sites): no verb = denied_permission, the record's site outside it = denied_scope. A deactivated enabler does not
    /// stop the rule (spec 6.6).
    /// </summary>
    public static string? PermissionRefusal(IReadOnlyList<RuleAction> actions, string? snapshot, Guid? site)
    {
        var grants = (snapshot is null ? null : JsonNode.Parse(snapshot) as JsonObject)?["grants"] as JsonObject;
        foreach (var a in actions)
        {
            if (VerbOf(a.Kind) is not { } verb) continue;
            if (grants?[verb] is not JsonObject g) return V.ReasonDeniedPermission;
            if (BoolOf(g["all"]) == true) continue;
            var ids = (g["sites"] as JsonArray)?.Select(AutomationJson.Str).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
            if (site is not { } s || !ids.Contains(s.ToString())) return V.ReasonDeniedScope;
        }

        return null;
    }

    public static string Describe(Clause c)
    {
        var label = C.Field(c.Field)?.Label ?? c.Field;
        if (c.Op is "is_null" or "is_not_null") return $"{label} {C.OpLabel(c.Op)}";
        var value = c.Value is JsonArray a ? string.Join(", ", a.Select(AutomationJson.Str)) : AutomationJson.Str(c.Value);
        return $"{label} {C.OpLabel(c.Op)} {value}";
    }
}
