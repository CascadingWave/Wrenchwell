using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Wrenchwell.Data;
using Wrenchwell.Modules.Automation.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using V = Wrenchwell.Data.Entities.Run4AutomationValues;

namespace Wrenchwell.Modules.Automation;

/// <summary>
/// The engine's rule data (K132: set automation.engine, read through the as-of lookup each cycle; every number comes from rule data, never a
/// literal, RuleGovernedLiteralTests family). An organization's own approved version wins over the platform version 1.
/// </summary>
public sealed record EngineConfig(
    int DepthCap, int TenantRatePerMinute, int RuleRatePerMinute, int RetryLimit, int RetryBackoffSeconds, IReadOnlyList<string> SettableFields,
    int OverdueDays, int OnHoldAgeDays, int RepeatFailureDays, int DowntimeThresholdHours)
{
    public static async Task<EngineConfig> LoadAsync(RuleLookup rules, CancellationToken ct)
    {
        const string set = AutomationRuleKeys.RuleSet;
        var settable = await rules.TryGetAsync(set, AutomationRuleKeys.SettableFields, null, ct);
        var fields = settable?.Json is { } json ? JsonSerializer.Deserialize<string[]>(json) ?? [] : [];
        return new EngineConfig(
            await rules.IntAsync(set, AutomationRuleKeys.DepthCap, ct), await rules.IntAsync(set, AutomationRuleKeys.TenantRatePerMinute, ct),
            await rules.IntAsync(set, AutomationRuleKeys.RuleRatePerMinute, ct), await rules.IntAsync(set, AutomationRuleKeys.RetryLimit, ct),
            await rules.IntAsync(set, AutomationRuleKeys.RetryBackoffSeconds, ct), fields,
            await rules.IntAsync(set, AutomationRuleKeys.OverdueDays, ct), await rules.IntAsync(set, AutomationRuleKeys.OnHoldAgeDays, ct),
            await rules.IntAsync(set, AutomationRuleKeys.RepeatFailureDays, ct), await rules.IntAsync(set, AutomationRuleKeys.DowntimeThresholdHours, ct));
    }
}

/// <summary>One AND-ed clause of a version (K134): field, operator and the value as stored (a code, a number, a boolean, a site id or a list of them).</summary>
public sealed record Clause(string Field, string Op, JsonNode? Value);

/// <summary>One action of a version (K135): its kind and its normalised parameters.</summary>
public sealed record RuleAction(int Index, string Kind, JsonObject Params)
{
    public string? Text(string key) => Params[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public Guid? Id(string key) => Text(key) is { } s && Guid.TryParse(s, out var g) ? g : null;
}

/// <summary>A field of the condition allow-list (K134): the subject record plus one hop (asset, PM, inspection).</summary>
public sealed record FieldDef(string Field, string Label, string Type, string[] Ops);

/// <summary>The fixed catalog of the rule form (spec 6.2, 6.3; K133-K135): fields, operators, actions, recipients, placeholders and words.</summary>
public static class AutomationCatalogData
{
    public const string TypeCode = "code";
    public const string TypeBool = "bool";
    public const string TypeNumber = "number";
    public const string TypeSite = "site";
    public const string TypeText = "text";

    /// <summary>Clauses per rule (spec 4.2: at most 8 AND-ed clauses).</summary>
    public const int MaxClauses = 8;

    /// <summary>Actions per rule (spec 4.2, D14: one to three, ordered).</summary>
    public const int MaxActionsPerRule = 3;

    public const int NameMin = 3;
    public const int NameMax = 120;
    public const int DescriptionMax = 1000;
    public const int MessageMax = 500;
    public const int ReasonMax = 500;
    public const int PriorityMax = 9999;
    public const int DefaultPriority = 100;

    private static readonly string[] CodeOps = ["eq", "ne", "in", "not_in", "is_null", "is_not_null"];
    private static readonly string[] BoolOps = ["eq", "ne", "is_null", "is_not_null"];
    private static readonly string[] NumberOps = ["eq", "ne", "gt", "gte", "lt", "lte", "is_null", "is_not_null"];

    public static readonly IReadOnlyList<FieldDef> Fields =
    [
        new("type", "Work order type", TypeCode, CodeOps),
        new("priority", "Priority", TypeCode, CodeOps),
        new("status", "Status", TypeCode, CodeOps),
        new("safety", "Safety flag", TypeBool, BoolOps),
        new("planned", "Planned work", TypeBool, BoolOps),
        new("source", "Source", TypeCode, CodeOps),
        new("site", "Site", TypeSite, CodeOps),
        new("overdue_days", "Days overdue", TypeNumber, NumberOps),
        new("estimated_cost", "Estimated cost", TypeNumber, NumberOps),
        new("asset.class", "Asset class", TypeText, CodeOps),
        new("asset.criticality", "Asset criticality", TypeText, CodeOps),
        new("asset.safety_critical", "Asset is safety-critical", TypeBool, BoolOps),
        new("asset.site", "Asset site", TypeSite, CodeOps),
        new("pm.regulated", "PM is regulated", TypeBool, BoolOps),
        new("pm.kind", "PM kind", TypeCode, CodeOps),
        new("inspection.authority", "Inspection authority", TypeText, CodeOps),
        new("inspection.result", "Inspection result", TypeCode, CodeOps),
    ];

    public static FieldDef? Field(string? field) => field is null ? null : Fields.FirstOrDefault(f => f.Field == field);

    public static readonly IReadOnlyList<CatalogOperator> Operators =
    [
        new("eq", "is"), new("ne", "is not"), new("in", "is one of"), new("not_in", "is none of"), new("gt", "more than"), new("gte", "at least"),
        new("lt", "less than"), new("lte", "at most"), new("is_null", "is empty"), new("is_not_null", "is not empty"),
    ];

    public static string OpLabel(string op) => Operators.FirstOrDefault(o => o.Op == op)?.Label ?? op;

    public static readonly IReadOnlyList<CatalogAction> Actions =
    [
        new(V.ActionNotify, "Notify"), new(V.ActionAssign, "Assign to a team or queue"), new(V.ActionSetField, "Set a field"),
        new(V.ActionCreateWorkOrder, "Create a work order from a template"),
    ];

    public const string RecipientRole = "role";
    public const string RecipientTeam = "team";
    public const string RecipientAssignee = "assignee";
    public const string RecipientSupervisors = "supervisors";

    public static readonly IReadOnlyList<CatalogKind> NotifyRecipients =
    [
        new(RecipientRole, "A role at the record's site"), new(RecipientTeam, "A team"), new(RecipientAssignee, "The order's assignee"),
        new(RecipientSupervisors, "The record's supervisors"),
    ];

    public static readonly IReadOnlyList<CatalogKind> AssignTargets = [new("team", "A team"), new("queue", "Leave in the site queue")];

    /// <summary>Fields a rule may never set, whatever rule data says (K138: no status, clock or due date).</summary>
    public static readonly IReadOnlySet<string> NeverSettable = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "status", "due_date", "dueDate", "due", "clock", "deadline", "closed_at", "completed_at", "safety", "safety_flag", "approved", "signed",
        // Run 14 R7 (REF-70 design 4, F1466): the refrigerant clock dates and the protected appliance values, whatever rule data ever lists
        "repair_due_date", "verification_due_date", "retrofit_due_date", "request_clock_due", "exceedance_date", "follow_up_test_date", "required_date",
        "completion_target_date", "circuit_unusable_date", "start_local_date", "due_local_date", "ref_full_charge", "ref_category", "ref_rule_set", "ref_gwp",
        "ref_charge_method", "ref_refrigerant_type", "ref_substance_class", "ref_charge_range_low", "ref_charge_range_high",
        // Run 13b R3 (HCF-48 design 3, spec 4.8): the life-safety and door flags and the impairment instants, derived values and limits
        "healthcare.life_safety", "hcf_door_corridor", "hcf_door_flammable_room", "start_at", "restored_at", "elapsed_seconds", "over_limit", "limit_hours_applied",
        "internal_limit_hours", "response_value",
    };

    public static readonly IReadOnlyDictionary<string, string> SettableLabels = new Dictionary<string, string>(StringComparer.Ordinal) { ["priority"] = "Priority" };

    /// <summary>The placeholders a notify message may use (spec 6.2: allow-listed only; no cost or internal comment text).</summary>
    public static readonly IReadOnlyList<string> Placeholders = ["number", "title", "site", "priority", "status", "type", "rule", "event"];

    public static readonly Regex Placeholder = new(@"\{\{\s*([A-Za-z_]+)\s*\}\}|\{([A-Za-z_]+)\}", RegexOptions.Compiled);

    public static string EventLabel(string code) => AutomationTriggerEvents.Find(code)?.Label ?? code;

    public static IReadOnlyList<CatalogValue> Statuses => [.. WorkOrderStatuses.All.Select(s => new CatalogValue(s, Words(s)))];

    public static IReadOnlyList<CatalogValue> Sources => [.. WorkOrderSources.All.Select(s => new CatalogValue(s, Words(s)))];

    public static IReadOnlyList<CatalogValue> PmKindValues => [.. PmKinds.All.Select(s => new CatalogValue(s, Words(s)))];

    public static IReadOnlyList<CatalogValue> InspectionResultValues =>
        [new(InspectionResults.Pass, "Pass"), new(InspectionResults.Fail, "Fail"), new(InspectionResults.Flagged, "Flagged"), new(InspectionResults.Recorded, "Recorded")];

    public static string Words(string code)
    {
        var s = code.Replace('_', ' ');
        return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    }
}

/// <summary>Small JSON and text helpers of the module.</summary>
public static class AutomationJson
{
    public static JsonArray Array(string? json) => (json is null ? null : JsonNode.Parse(json) as JsonArray) ?? [];

    public static IReadOnlyList<Clause> Clauses(string? json) =>
        [.. Array(json).OfType<JsonObject>().Select(o => new Clause((string?)o["field"] ?? string.Empty, (string?)o["op"] ?? string.Empty, o["value"]?.DeepClone()))];

    public static IReadOnlyList<RuleAction> Actions(string? json) =>
        [.. Array(json).OfType<JsonObject>().Select((o, i) => new RuleAction(i, (string?)o["kind"] ?? string.Empty, o["params"] as JsonObject is { } p ? (JsonObject)p.DeepClone() : []))];

    public static string? Str(JsonNode? n) => n is JsonValue v ? v.TryGetValue<string>(out var s) ? s : v.ToJsonString().Trim('"') : null;

    public static string Bounded(string text, int max) => text.Length <= max ? text : text[..max];

    public static string Invariant(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

    public static string Serialize(object value) => JsonSerializer.Serialize(value);
}
