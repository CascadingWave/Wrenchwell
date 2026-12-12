using System.Globalization;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Modules.Calculations;

/// <summary>One case of a self-test: its id, the calculation and version it ran, whether every expected key matched, the actual strings and a problem.</summary>
public sealed record SelfTestCaseResult(string CaseId, string Calculation, int Version, bool Passed, IReadOnlyDictionary<string, string> Actual, string? Problem);

/// <summary>
/// Run 14 R3 (REF-26, RR10, F1328; spec R3 2.5, 4): the pure self-test runner. Every vector of a pack's content.calculation_test_vectors runs
/// through the registered calculation of its name and version (Calculate is pure: no database, the same answer twice), and each expected key is
/// compared (an expected null means the key is absent; keys not named are not compared). A vector whose calculation is clock_due is a date case of
/// the deadline-clock day counting (ClockComputation.ComputeDue): its rule is the shipped clock template of inputs.template_code when the caller
/// hands the templates over, else the rule fields stated in the vector's parameters (the clock_templates key names, as text).
/// </summary>
public static class CalculationSelfTest
{
    public const string ClockDue = "clock_due";

    /// <summary>The rule keys a clock_due vector may state in its parameters (the clock_templates item key names).</summary>
    public static readonly IReadOnlyList<string> ClockRuleKeys =
        ["kind", "unit", "value", "variant_length", "cap_days", "cap_anchor", "fixed_month", "fixed_day", "fixed_year_offset", "start_day_counts", "end_inclusive", "roll"];

    public static IReadOnlyList<SelfTestCaseResult> Run(IEnumerable<ICalculation> calculations, JsonArray vectors) => Run(calculations, vectors, null);

    public static IReadOnlyList<SelfTestCaseResult> Run(IEnumerable<ICalculation> calculations, JsonArray vectors, JsonArray? clockTemplates)
    {
        ArgumentNullException.ThrowIfNull(calculations);
        ArgumentNullException.ThrowIfNull(vectors);
        var all = calculations.ToList();
        var results = new List<SelfTestCaseResult>();
        foreach (var node in vectors)
        {
            var v = node as JsonObject;
            var code = Text(v?["code"]) ?? "(no code)";
            var name = Text(v?["calculation"]) ?? string.Empty;
            var version = v?["version"] is JsonValue jv && jv.TryGetValue<int>(out var n) ? n : 0;
            if (v is null)
            {
                results.Add(new SelfTestCaseResult(code, name, version, false, Empty, "the vector is not an object"));
                continue;
            }

            try
            {
                results.Add(name == ClockDue ? Clock(v, code, version, clockTemplates) : Calculation(v, code, name, version, all));
            }
            catch (Exception ex) when (ex is CalcInputException or ClockRuleException or FormatException or InvalidOperationException or KeyNotFoundException)
            {
                // Run 15 R6 (FDA-27, spec Pack D R6 3.5 vector 10): a refusal vector (expected.error names the refused field) passes when the input is refused there
                var refusal = v["expected"] is JsonObject e && Text(e["error"]) is { } field && ex is CalcInputException c && c.Field == field;
                results.Add(new SelfTestCaseResult(code, name, version, refusal, Empty, refusal ? null : ex.Message));
            }
        }

        return results;
    }

    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>(StringComparer.Ordinal);

    private static SelfTestCaseResult Calculation(JsonObject v, string code, string name, int version, List<ICalculation> all)
    {
        var calc = all.FirstOrDefault(c => c.Name == name && c.Version == version);
        if (calc is null) return new SelfTestCaseResult(code, name, version, false, Empty, $"no registered calculation {name} version {version}");
        var inputs = Strings(v["inputs"]);
        var parameters = Strings(v["parameters"]);
        var priors = (v["priors"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(p => new CalcPriorRun(Guid.Empty, DateTimeOffset.Parse(Text(p["occurredAt"]) ?? string.Empty, CultureInfo.InvariantCulture), Strings(p["inputs"]), Strings(p["results"])))
            .ToList();
        var actual = calc.Calculate(new CalcArgs(inputs, calc.Descriptor.Inputs), new CalcArgs(parameters, calc.Descriptor.Parameters), priors);
        var again = calc.Calculate(new CalcArgs(inputs, calc.Descriptor.Inputs), new CalcArgs(parameters, calc.Descriptor.Parameters), priors);
        var pure = actual.Count == again.Count && actual.All(kv => again.TryGetValue(kv.Key, out var x) && x == kv.Value);
        var problem = pure ? Compare(v["expected"] as JsonObject, actual) : "the calculation gave two different answers for the same inputs";
        return new SelfTestCaseResult(code, name, version, problem is null, actual, problem);
    }

    private static SelfTestCaseResult Clock(JsonObject v, string code, int version, JsonArray? templates)
    {
        var inputs = Strings(v["inputs"]);
        var template = inputs.GetValueOrDefault("template_code");
        var shipped = templates?.OfType<JsonObject>().FirstOrDefault(t => Text(t["code"]) == template);
        var stated = Strings(v["parameters"]);
        string? Field(string key) => shipped is not null ? (shipped[key] is JsonValue sv ? sv.ToString() : null) : stated.GetValueOrDefault(key);
        int? Number(string key) => Field(key) is { Length: > 0 } s ? int.Parse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) : null;
        bool Flag(string key, bool absent) => Field(key) is { Length: > 0 } s ? bool.Parse(s) : absent;
        if (shipped is null && stated.Count == 0) return new SelfTestCaseResult(code, ClockDue, version, false, Empty, $"no clock rule for template {template}");

        var kind = Field("kind") ?? ClockKinds.Duration;
        var variant = inputs.GetValueOrDefault("variant") == "true";
        var length = variant ? Number("variant_length") : Number("value");
        var rule = new ClockRule(kind, Field("unit") ?? ClockUnits.Days, kind == ClockKinds.FixedDate ? 1 : length ?? 0, Number("cap_days"), Field("cap_anchor") ?? ClockCapAnchors.Start,
            Number("fixed_month"), Number("fixed_day"), Number("fixed_year_offset") ?? 0, Flag("start_day_counts", false), Flag("end_inclusive", true), Field("roll") ?? ClockRolls.None);
        var start = DateOnly.ParseExact(inputs.GetValueOrDefault("start_local_date") ?? string.Empty, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var due = ClockComputation.ComputeDue(rule, start, null).Due;
        var actual = new Dictionary<string, string>(StringComparer.Ordinal) { ["due_local_date"] = due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
        var problem = Compare(v["expected"] as JsonObject, actual);
        return new SelfTestCaseResult(code, ClockDue, version, problem is null, actual, problem);
    }

    /// <summary>Null when every expected key matches (an expected null: the key is absent); else the first difference.</summary>
    private static string? Compare(JsonObject? expected, IReadOnlyDictionary<string, string> actual)
    {
        if (expected is null || expected.Count == 0) return "the vector names no expected result";
        foreach (var (key, value) in expected)
        {
            var want = Text(value);
            var has = actual.TryGetValue(key, out var got);
            if (value is null && has) return $"{key} should be absent, got {got}";
            if (value is not null && (!has || got != want)) return $"{key} should be {want}, got {(has ? got : "(absent)")}";
        }

        return null;
    }

    private static Dictionary<string, string> Strings(JsonNode? n)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in n as JsonObject ?? []) d[k] = Text(v) ?? throw new FormatException($"{k} is not text");
        return d;
    }

    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
