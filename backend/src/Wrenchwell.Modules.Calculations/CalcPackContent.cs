using System.Text.Json.Nodes;
using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Modules.Calculations;

/// <summary>
/// Run 14 R2 (RR7, spec R2 2.7; F1327, F1329): reads the manifest key calculation_parameter_sets of a pack's content. An item with extends
/// inherits the parameters (and the approver verb) of the named item of the same file and overrides its own; base_only items hold the shared
/// facts once and are never materialized. Pack-neutral: no pack id here.
/// </summary>
internal static class CalcPackContent
{
    public const string Key = "calculation_parameter_sets";

    /// <summary>One resolved item: its code, calculation and version, the merged parameters (text values), citation, dates and approver verb.</summary>
    public sealed record Item(
        string Code, string? Calculation, int? CalculationVersion, IReadOnlyDictionary<string, string> Parameters, string? Citation, DateOnly? EffectiveFrom, DateOnly? EffectiveTo,
        bool BaseOnly, string? ApproverVerb, string? Problem);

    public static IReadOnlyList<Item> Items(JsonObject? content)
    {
        var raw = (content?[Key] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var byCode = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var r in raw)
        {
            if ((string?)Text(r["code"]) is { } c) byCode.TryAdd(c, r);
        }

        var items = new List<Item>();
        foreach (var r in raw)
        {
            var code = Text(r["code"]);
            if (code is null) continue;
            var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
            string? verb = null;
            string? problem = null;
            var chain = new List<JsonObject>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var at = r; at is not null;)
            {
                if (!seen.Add(Text(at["code"]) ?? string.Empty))
                {
                    problem = "extends makes a cycle";
                    break;
                }

                chain.Add(at);
                var parent = Text(at["extends"]);
                if (parent is null) break;
                if (!byCode.TryGetValue(parent, out var next))
                {
                    problem = $"extends names {parent}, which is not an item of this file";
                    break;
                }

                at = next;
            }

            // the farthest ancestor first, so each item overrides what it inherits
            for (var i = chain.Count - 1; i >= 0; i--)
            {
                foreach (var (k, v) in chain[i]["parameters"] as JsonObject ?? [])
                {
                    if (v is JsonValue jv && jv.TryGetValue<string>(out var s)) parameters[k] = s;
                    else problem ??= $"parameter {k} is not text";
                }

                verb = Text(chain[i]["approver_verb"]) ?? verb;
            }

            items.Add(new Item(code, Text(r["calculation"]), Int(r["calculation_version"]), parameters, Text(r["citation"]), Date(r["effective_from"]), Date(r["effective_to"]),
                r["base_only"] is JsonValue b && b.TryGetValue<bool>(out var bo) && bo, verb, problem));
        }

        return items;
    }

    /// <summary>
    /// F1327: the verb a person approving the pack's set <paramref name="code"/> must also hold: the item's (inherited) approver_verb, else the
    /// first approver_verb any item of the file declares (a hand-drafted version of a pack code is never easier to approve), else none.
    /// </summary>
    public static string? ApproverVerb(JsonObject? content, string code)
    {
        var items = Items(content);
        return items.FirstOrDefault(i => i.Code == code)?.ApproverVerb ?? items.Select(i => i.ApproverVerb).FirstOrDefault(v => v is not null);
    }

    /// <summary>The descriptor conformance of a materializable item (null when it conforms): known calculation and version, declared names, typed values.</summary>
    public static string? Problem(Item item, ICalculationRegistry registry, out ICalculation? calc)
    {
        calc = null;
        if (item.Problem is not null) return item.Problem;
        if (item.Calculation is null || item.CalculationVersion is null) return "names no calculation and version";
        calc = registry.Find(item.Calculation, item.CalculationVersion);
        if (calc is null) return $"names the unknown calculation {item.Calculation} version {item.CalculationVersion}";
        if (string.IsNullOrWhiteSpace(item.Citation)) return "carries no citation";
        if (item.EffectiveFrom is null) return "states no effective_from";
        if (item.EffectiveTo is { } to && to <= item.EffectiveFrom) return "ends before it starts";
        var declared = calc.Descriptor.Parameters.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        if (item.Parameters.Keys.FirstOrDefault(k => !declared.Contains(k)) is { } unknown) return $"parameter {unknown} is not a parameter of {calc.Name}";
        try
        {
            CalcSupport.Check(item.Parameters, calc.Descriptor.Parameters);
        }
        catch (Wrenchwell.SharedKernel.ValidationException ex)
        {
            return "a parameter does not fit its declared type: " + ex.Message;
        }

        if (item.Parameters.TryGetValue("rounding_mode", out var mode) && !CalcRoundingModes.All.Contains(mode)) return "rounding_mode is not half_away_from_zero or half_even";
        return null;
    }

    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    private static int? Int(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    private static DateOnly? Date(JsonNode? n) => Text(n) is { } s && DateOnly.TryParseExact(s, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
        System.Globalization.DateTimeStyles.None, out var d) ? d : null;
}
