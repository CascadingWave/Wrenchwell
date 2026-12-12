using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Data;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>The kinds of a KPI version parameter (the typed schema of kpi_definition_version.parameters, per KPI code).</summary>
public enum KpiParamKind
{
    Int,
    Decimal,
    Bool,
    Choice,
    IntList,
    TextList,
}

/// <summary>
/// One declared parameter of a KPI: its name (snake_case, the JSON key), kind, bounds and choices. <see cref="Min"/> is 0 or 1 (a structural
/// floor); every other bound is the name of a value of rule set reporting.kpi_parameters (<see cref="MinRule"/>, <see cref="MaxRule"/>), so no
/// threshold lives in code. A list's length is bounded by rule list_max.
/// </summary>
public sealed record KpiParam(string Name, KpiParamKind Kind, int Min = 0, string? MinRule = null, string? MaxRule = null, bool Nullable = false,
    IReadOnlyList<string>? Choices = null, bool Cost = false)
{
    /// <summary>The wire name of the kind (parameterSchema.kind).</summary>
    public string KindName => Kind switch
    {
        KpiParamKind.Int => "int",
        KpiParamKind.Decimal => "decimal",
        KpiParamKind.Bool => "bool",
        KpiParamKind.Choice => "choice",
        KpiParamKind.IntList => "int_list",
        KpiParamKind.TextList => "text_list",
        _ => "unknown",
    };

    /// <summary>The form schema of this parameter with the rule-data bounds resolved; <paramref name="current"/> is the value in force.</summary>
    public KpiParamSchemaView Schema(KpiBounds bounds, JsonNode? current)
    {
        decimal? min = Kind switch
        {
            KpiParamKind.Int or KpiParamKind.IntList => MinRule is not null ? bounds.Get(MinRule) : Min,
            KpiParamKind.Decimal => Min,
            _ => null,
        };
        decimal? max = (Kind is KpiParamKind.Int or KpiParamKind.IntList or KpiParamKind.Decimal) && MaxRule is not null ? bounds.Get(MaxRule) : null;
        decimal? maxItems = Kind is KpiParamKind.IntList or KpiParamKind.TextList ? bounds.Get(KpiBounds.ListMax) : null;
        return new KpiParamSchemaView(Name, KindName, min, max, Choices, current?.DeepClone(), Cost, Nullable, maxItems);
    }
}

/// <summary>The bounds of rule set reporting.kpi_parameters (orchestrator defaults, to confirm), read through RuleLookup.</summary>
public sealed class KpiBounds(IReadOnlyDictionary<string, decimal> values)
{
    public const string GraceDaysMax = "grace_days_max";
    public const string SlowMoverDaysMin = "slow_mover_days_min";
    public const string SlowMoverDaysMax = "slow_mover_days_max";
    public const string WindowDaysMax = "window_days_max";
    public const string WeeksMax = "weeks_max";
    public const string MonthsMax = "months_max";
    public const string TopNMax = "top_n_max";
    public const string CountMax = "count_max";
    public const string ListMax = "list_max";
    public const string UsdPerHourMax = "usd_per_hour_max";

    private static readonly string[] Keys = [GraceDaysMax, SlowMoverDaysMin, SlowMoverDaysMax, WindowDaysMax, WeeksMax, MonthsMax, TopNMax, CountMax, ListMax, UsdPerHourMax];

    public decimal Get(string key) => values.TryGetValue(key, out var v) ? v : throw new InvalidOperationException($"Rule {ReportingRules.ParameterSet}/{key} has no value.");

    public static async Task<KpiBounds> LoadAsync(RuleLookup rules, CancellationToken ct)
    {
        var map = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var key in Keys)
        {
            var v = await rules.GetAsync(ReportingRules.ParameterSet, key, null, ct);
            map[key] = v.Number ?? throw new InvalidOperationException($"Rule {ReportingRules.ParameterSet}/{key} is not a number.");
        }

        return new KpiBounds(map);
    }
}

/// <summary>
/// A validated, canonical parameter set: exactly the declared keys, in declared order, with typed values. <see cref="Canonical"/> is the
/// stored JSON text (so "the same parameters as in force" is a string comparison, kpi_no_change).
/// </summary>
public sealed class KpiParameters
{
    private readonly JsonObject _values;

    internal KpiParameters(JsonObject values)
    {
        Canonical = values.ToJsonString();
        _values = (JsonNode.Parse(Canonical) as JsonObject)!; // element-backed values: typed reads behave the same for parsed and built sets
    }

    public string Canonical { get; }

    public JsonObject ToJson() => (JsonNode.Parse(Canonical) as JsonObject)!;

    public int Int(string name) => _values[name]!.GetValue<int>();

    public decimal? Decimal(string name) => _values[name] is JsonValue v ? v.GetValue<decimal>() : null;

    public bool Bool(string name) => _values[name]!.GetValue<bool>();

    public string Text(string name) => _values[name]!.GetValue<string>();

    public IReadOnlyList<int> Ints(string name) => [.. _values[name]!.AsArray().Select(n => n!.GetValue<int>())];

    public IReadOnlyList<string> Texts(string name) => [.. _values[name]!.AsArray().Select(n => n!.GetValue<string>())];

    public bool Has(string name) => _values.ContainsKey(name);

    /// <summary>Run 12 R3b: a nullable text list parameter (null when absent or null).</summary>
    public IReadOnlyList<string>? TextsOrNull(string name) => _values.TryGetPropertyValue(name, out var n) && n is JsonArray a ? [.. a.Select(x => x!.GetValue<string>())] : null;

    /// <summary>A nullable text parameter (null when absent or null).</summary>
    public string? TextOrNull(string name) => _values.TryGetPropertyValue(name, out var n) && n is JsonValue v ? v.GetValue<string>() : null;

    /// <summary>Parses stored parameters (already validated at write time) against the schema; a stored set that no longer parses throws.</summary>
    public static KpiParameters FromStored(KpiFormula formula, string json, KpiBounds? bounds = null)
    {
        var obj = JsonNode.Parse(json) as JsonObject ?? [];
        var (p, errors) = KpiParameterValidator.Validate(formula, obj, bounds);
        if (p is null) throw new InvalidOperationException($"Stored parameters of {formula.Code} do not match the schema: {string.Join("; ", errors.Keys)}");
        return p;
    }
}

/// <summary>
/// Validation of a KPI parameter set against its declared schema (RPT-08: "a parameter set that has no text builder cannot be saved"):
/// unknown keys, missing keys, wrong types, values outside the rule-data bounds and choices not in the list are field errors keyed
/// parameters.&lt;name&gt; (422 kpi_parameter_invalid). Bounds are skipped only when reading a stored set (<paramref name="bounds"/> null).
/// </summary>
[RuleGoverned]
public static class KpiParameterValidator
{
    public static (KpiParameters? Parameters, Dictionary<string, string[]> Errors) Validate(KpiFormula formula, JsonObject? raw, KpiBounds? bounds)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var input = raw ?? [];
        var known = formula.Params.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var key in input.Select(kv => kv.Key).Where(k => !known.Contains(k)))
            errors[Field(key)] = [$"{key} is not a parameter of {formula.Code}."];

        var result = new JsonObject();
        foreach (var p in formula.Params)
        {
            if (!input.TryGetPropertyValue(p.Name, out var node) || node is null)
            {
                if (p.Nullable)
                {
                    result[p.Name] = null;
                    continue;
                }

                errors[Field(p.Name)] = [$"Enter {p.Name}."];
                continue;
            }

            var problem = Check(p, node, bounds, out var value);
            if (problem is not null) errors[Field(p.Name)] = [problem];
            else result[p.Name] = value;
        }

        if (errors.Count == 0 && formula.CrossCheck?.Invoke(result) is { } cross) errors[Field(cross.Field)] = [cross.Message];
        return errors.Count > 0 ? (null, errors) : (new KpiParameters(result), errors);
    }

    public static string Field(string name) => "parameters." + name;

    private static string? Check(KpiParam p, JsonNode node, KpiBounds? bounds, out JsonNode? value)
    {
        value = null;
        switch (p.Kind)
        {
            case KpiParamKind.Bool:
                if (node is not JsonValue b || b.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)) return $"{p.Name} is true or false.";
                value = JsonValue.Create(b.GetValue<bool>());
                return null;
            case KpiParamKind.Choice:
                if (node is not JsonValue c || c.GetValueKind() != JsonValueKind.String) return $"{p.Name} is one of: {string.Join(", ", p.Choices ?? [])}.";
                var text = c.GetValue<string>();
                if (p.Choices is { } choices && !choices.Contains(text, StringComparer.Ordinal)) return $"{p.Name} is one of: {string.Join(", ", choices)}.";
                value = JsonValue.Create(text);
                return null;
            case KpiParamKind.Int:
                if (!TryInt(node, out var i)) return $"{p.Name} is a whole number.";
                if (Bounds(p, i, bounds) is { } bad) return bad;
                value = JsonValue.Create(i);
                return null;
            case KpiParamKind.Decimal:
                if (node is not JsonValue d || d.GetValueKind() != JsonValueKind.Number) return $"{p.Name} is a number.";
                var dec = d.GetValue<decimal>();
                if (dec < p.Min || (bounds is not null && p.MaxRule is not null && dec > bounds.Get(p.MaxRule)))
                    return $"{p.Name} is {Fmt(p.Min)} to {(bounds is not null && p.MaxRule is not null ? Fmt(bounds.Get(p.MaxRule)) : "any")}.";
                value = JsonValue.Create(dec);
                return null;
            case KpiParamKind.IntList:
            {
                if (node is not JsonArray arr || arr.Count == 0) return $"{p.Name} is a list of whole numbers.";
                if (bounds is not null && arr.Count > bounds.Get(KpiBounds.ListMax)) return $"{p.Name} holds at most {Fmt(bounds.Get(KpiBounds.ListMax))} values.";
                var list = new List<int>();
                foreach (var item in arr)
                {
                    if (item is null || !TryInt(item, out var n)) return $"{p.Name} is a list of whole numbers.";
                    if (Bounds(p, n, bounds) is { } outOfRange) return outOfRange;
                    list.Add(n);
                }

                if (list.Distinct().Count() != list.Count) return $"{p.Name} lists each value once.";
                value = new JsonArray([.. list.Order().Select(n => (JsonNode?)JsonValue.Create(n))]);
                return null;
            }
            case KpiParamKind.TextList:
            {
                if (node is not JsonArray arr) return $"{p.Name} is a list of texts.";
                if (bounds is not null && arr.Count > bounds.Get(KpiBounds.ListMax)) return $"{p.Name} holds at most {Fmt(bounds.Get(KpiBounds.ListMax))} values.";
                var list = new List<string>();
                foreach (var item in arr)
                {
                    if (item is not JsonValue v || v.GetValueKind() != JsonValueKind.String || string.IsNullOrWhiteSpace(v.GetValue<string>())) return $"{p.Name} is a list of texts.";
                    var s = v.GetValue<string>().Trim();
                    if (p.Choices is { } allowed && !allowed.Contains(s, StringComparer.Ordinal)) return $"{p.Name} values are among: {string.Join(", ", allowed)}.";
                    list.Add(s);
                }

                if (list.Distinct(StringComparer.Ordinal).Count() != list.Count) return $"{p.Name} lists each value once.";
                value = new JsonArray([.. list.Select(s => (JsonNode?)JsonValue.Create(s))]);
                return null;
            }
            default:
                return $"{p.Name} has an unknown kind.";
        }
    }

    private static string? Bounds(KpiParam p, int n, KpiBounds? bounds)
    {
        var min = bounds is not null && p.MinRule is not null ? bounds.Get(p.MinRule) : p.Min;
        if (n < min) return $"{p.Name} is at least {Fmt(min)}.";
        if (bounds is not null && p.MaxRule is not null && n > bounds.Get(p.MaxRule)) return $"{p.Name} is {Fmt(min)} to {Fmt(bounds.Get(p.MaxRule))}.";
        return null;
    }

    private static bool TryInt(JsonNode node, out int value)
    {
        value = 0;
        if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.Number) return false;
        var d = v.GetValue<decimal>();
        if (d != decimal.Truncate(d) || d < int.MinValue || d > int.MaxValue) return false;
        value = (int)d;
        return true;
    }

    private static string Fmt(decimal d) => d.ToString("0.##", CultureInfo.InvariantCulture);
}
