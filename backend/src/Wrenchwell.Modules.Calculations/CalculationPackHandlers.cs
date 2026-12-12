using System.Text.Json;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Modules.Calculations;

/// <summary>
/// Run 14 R2 (RR7, spec R2 2.7): the calculation_parameter_sets handler. Content-held (the switch-on materializer reads the pinned content; nothing
/// is written at load). The manifest validator checks the item shapes; this handler adds the check the loader assembly cannot make: every
/// materialized item names a calculation and version of the registry. Descriptor conformance is checked again at materialization.
/// </summary>
public sealed class CalculationParameterSetsPackHandler(ICalculationRegistry registry) : IPackContentHandler
{
    public string Key => CalcPackContent.Key;

    public int Order => 96;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => KnownCalculations(registry, fileName, path, value, "calculation_version");

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;

    internal static List<PackProblem> KnownCalculations(ICalculationRegistry registry, string fileName, string path, JsonElement value, string versionProperty, string? fixedAt = null)
    {
        var problems = new List<PackProblem>();
        if (value.ValueKind != JsonValueKind.Array) return problems;
        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var at = fixedAt ?? $"{path}[{i}]";
            i++;
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("calculation", out var c) || c.ValueKind != JsonValueKind.String) continue;
            int? version = item.TryGetProperty(versionProperty, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
            if (registry.Find(c.GetString()!, version) is null)
                problems.Add(new PackProblem(fileName, at + ".calculation", $"names {c.GetString()} version {version?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "(any)"}, which is not a registered calculation"));
        }

        return problems;
    }
}

/// <summary>
/// Run 14 R2 (RR10, F1328): the calculation_test_vectors handler. Content-held: the vectors are read by the unit tests on every build and by the
/// self-test (REF-26); each vector names a registered calculation and version. Nothing is written at load.
/// </summary>
public sealed class CalculationTestVectorsPackHandler(ICalculationRegistry registry) : IPackContentHandler
{
    public string Key => "calculation_test_vectors";

    public int Order => 97;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value)
    {
        // Run 14 R3 (REF-26, U5): clock_due is the reserved clock-date family: checked for its keys against the clock rule keys, never the registry
        var problems = new List<PackProblem>();
        if (value.ValueKind != JsonValueKind.Array) return problems;
        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var at = $"{path}[{i++}]";
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("calculation", out var c) && c.ValueKind == JsonValueKind.String && c.GetString() == CalculationSelfTest.ClockDue)
                problems.AddRange(ClockVector(fileName, at, item));
            else problems.AddRange(CalculationParameterSetsPackHandler.KnownCalculations(registry, fileName, path, OneItem(item), "version", at));
        }

        return problems;
    }

    private static JsonElement OneItem(JsonElement item)
    {
        using var doc = JsonDocument.Parse("[" + item.GetRawText() + "]");
        return doc.RootElement.Clone();
    }

    private static IEnumerable<PackProblem> ClockVector(string fileName, string at, JsonElement item)
    {
        if (item.TryGetProperty("parameters", out var p) && p.ValueKind == JsonValueKind.Object)
        {
            foreach (var k in p.EnumerateObject())
            {
                if (!CalculationSelfTest.ClockRuleKeys.Contains(k.Name))
                    yield return new PackProblem(fileName, $"{at}.parameters.{k.Name}", $"{k.Name} is not a clock rule key ({string.Join(", ", CalculationSelfTest.ClockRuleKeys)})");
            }
        }

        foreach (var key in new[] { "template_code", "start_local_date" })
        {
            if (!(item.TryGetProperty("inputs", out var inputs) && inputs.ValueKind == JsonValueKind.Object && inputs.TryGetProperty(key, out var x) && x.ValueKind == JsonValueKind.String))
                yield return new PackProblem(fileName, $"{at}.inputs.{key}", "is required for a clock_due vector");
        }

        if (!(item.TryGetProperty("expected", out var e) && e.ValueKind == JsonValueKind.Object && e.TryGetProperty("due_local_date", out _)))
            yield return new PackProblem(fileName, at + ".expected.due_local_date", "is required for a clock_due vector");
    }

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}
