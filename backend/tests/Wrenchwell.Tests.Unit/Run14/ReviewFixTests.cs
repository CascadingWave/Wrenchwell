using System.Globalization;
using Wrenchwell.Modules.Calculations;
using Wrenchwell.Modules.Calculations.Contracts;

namespace Wrenchwell.Tests.Unit.Run14;

/// <summary>
/// Run 14 review fixes (QA H14, red first), unit layer. R2-6: leak_rate_rolling v1 stores window_start as the lower bound of the window (the
/// latest of the period start, the first-use date and the override; REF-20-AC4 "the window start is stored as 2026-01-01", spec 2.6 "the lower
/// bound is the latest of the three"), and the earliest counted addition under a key of its own; the arithmetic is unchanged. The cases are
/// chosen so the bound is unambiguous: a first-use bound (inclusive), and the period bound with window_includes_boundary_day true (the period
/// start itself is the first counted day). Conflict to raise: RefrigerantR2CalculationTests.REF20_AC4 (U5) asserts the first counted date
/// "2026-01-05" and turns red with this fix; QA does not edit it (Orchestrator ruling).
/// </summary>
public sealed class ReviewFixTests
{
    private const string Exempt = "new_installation,post_retrofit,seasonal_variance";

    private static IReadOnlyDictionary<string, string> Eval(Dictionary<string, string> inputs, Dictionary<string, string> parameters, params CalcPriorRun[] priors)
    {
        var calc = new LeakRateRollingV1();
        return calc.Calculate(new CalcArgs(inputs, calc.Descriptor.Inputs), new CalcArgs(parameters, calc.Descriptor.Parameters), priors);
    }

    private static Dictionary<string, string> Params(string includesBoundary = "false") => new()
    {
        ["rule_set"] = "84_106", ["limit"] = "20", ["period_days"] = "365", ["first_use_date"] = "2026-01-01", ["window_includes_boundary_day"] = includesBoundary,
        ["follow_up_day_included"] = "false", ["exempt_reasons"] = Exempt, ["exempt_counts_in_sum"] = "true", ["exceeds_floor"] = "0",
        ["rounding_mode"] = CalcRoundingModes.HalfAwayFromZero, ["rounding_scale"] = "2",
    };

    private static Dictionary<string, string> Add(string tx, string lb, string date) => new()
    {
        ["added_pounds"] = lb, ["addition_date"] = date, ["full_charge_pounds"] = "100.000", ["rule_set"] = "rule_84_106", ["category"] = "comfort_cooling",
        ["reason_code"] = "leak_service", ["voided"] = "false", ["transaction_id"] = tx,
    };

    private static CalcPriorRun Prior(Dictionary<string, string> inputs) =>
        new(Guid.CreateVersion7(), DateTimeOffset.Parse(inputs["addition_date"] + "T15:00:00Z", CultureInfo.InvariantCulture), inputs,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["state"] = "does_not_exceed" });

    private static string Show(IReadOnlyDictionary<string, string> r) => string.Join(", ", r.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key}={k.Value}"));

    private static string R(IReadOnlyDictionary<string, string> r, string key)
    {
        Assert.True(r.TryGetValue(key, out var v), $"result key {key}: {Show(r)}");
        return v!;
    }

    /// <summary>The earliest counted addition is stored under a declared result key of its own (not window_start, not window_end).</summary>
    private static void EarliestUnderOwnKey(IReadOnlyDictionary<string, string> r, string earliest)
    {
        var declared = new LeakRateRollingV1().Descriptor.Results.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        var keys = r.Where(kv => kv.Key is not ("window_start" or "window_end") && kv.Value == earliest && declared.Contains(kv.Key)).Select(kv => kv.Key).ToList();
        Assert.True(keys.Count >= 1, $"the earliest counted addition {earliest} is stored under a declared key of its own: {Show(r)}");
    }

    [Fact] // R2-6 (REF-20-AC4): first_use_date 2026-01-01, a 2025-12-20 prior (not summed), 4 lb on 2026-01-05: window_start is the first-use date 2026-01-01, the arithmetic is 4.0000 / 4.00 / 1 included. Red now: window_start is the first counted date 2026-01-05
    public void FIX_R2_6_GivenFirstUseBound_WhenRolled_ThenWindowStartIsFirstUseDate()
    {
        var r = Eval(Add("t2", "4.0000", "2026-01-05"), Params(), Prior(Add("t1", "5.0000", "2025-12-20")));
        Assert.Equal("2026-01-01", R(r, "window_start"));
        Assert.Equal("2026-01-05", R(r, "window_end"));
        Assert.Equal("4.0000", R(r, "added_total_pounds"));
        Assert.Equal("4.00", R(r, "rate_percent"));
        Assert.Equal("1", R(r, "included_count"));
    }

    [Fact] // R2-6 (spec 2.6): 365 days, boundary day included, priors 3 lb on 2027-03-01 and 2 lb on 2027-04-10, 1 lb on 2027-06-01: window_start is the period start 2026-06-01, the earliest counted 2027-03-01 is under its own key, 6.0000 / 6.00 / 3 included. Red now: window_start is 2027-03-01 and no other key names it
    public void FIX_R2_6_GivenPeriodBound_WhenRolled_ThenWindowStartIsPeriodStartAndEarliestUnderOwnKey()
    {
        var r = Eval(Add("t3", "1.0000", "2027-06-01"), Params("true"), Prior(Add("t1", "3.0000", "2027-03-01")), Prior(Add("t2", "2.0000", "2027-04-10")));
        Assert.Equal("2026-06-01", R(r, "window_start"));
        EarliestUnderOwnKey(r, "2027-03-01");
        Assert.Equal("2027-06-01", R(r, "window_end"));
        Assert.Equal("6.0000", R(r, "added_total_pounds"));
        Assert.Equal("6.00", R(r, "rate_percent"));
        Assert.Equal("3", R(r, "included_count"));
        Assert.Equal("does_not_exceed", R(r, "state"));
    }

    // ================================================================================================ R3 (QA H14, second batch, red first against b9ca1702)

    private static string HvacFile()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Wrenchwell.sln"))) return Path.Combine(dir.FullName, "src", "Wrenchwell.Packs.Content", "hvac_refrigerant", "hvac_refrigerant.pack.json");
        throw new InvalidOperationException("Could not find backend/Wrenchwell.sln above the test output directory.");
    }

    private static System.Text.Json.Nodes.JsonObject Rule(string calc, string ruleSet) => new()
    {
        ["start_event_code"] = "calc.limit_exceeded",
        ["start_event_filter"] = new System.Text.Json.Nodes.JsonObject { ["calculation_name"] = calc, ["rule_set"] = ruleSet },
    };

    [Fact] // R3-5: two start rules differing in two keys ({leak_rate_annualized, 84_106} and {leak_rate_rolling, 82_157}): either the validator refuses the content at start_rules, or the stored start filter matches both rules and NOT the mixed event {leak_rate_annualized, 82_157}. Red now: StartOf merges into the cross product {calculation_name: [a, b], rule_set: [x, y]}, which matches the mixed event, and the validator accepts it
    public void FIX_R3_5_GivenStartRulesDifferingInTwoKeys_WhenMerged_ThenMixedEventDoesNotMatchOrContentRefused()
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(HvacFile()))!;
        var item = (root["content"]!["clock_templates"] as System.Text.Json.Nodes.JsonArray)!.OfType<System.Text.Json.Nodes.JsonObject>().First(c => (string?)c["code"] == "ref84.repair").DeepClone().AsObject();
        item.Remove("start_event_filter");
        item["start_rules"] = new System.Text.Json.Nodes.JsonArray { Rule("leak_rate_annualized", "84_106"), Rule("leak_rate_rolling", "82_157") };
        using var doc = System.Text.Json.JsonDocument.Parse(new System.Text.Json.Nodes.JsonArray { item.DeepClone() }.ToJsonString());
        var problems = Wrenchwell.Modules.Work.PackClockReviewItems.CheckClocks("qa_r3_5.pack.json", "content.clock_templates", doc.RootElement).ToList();
        if (problems.Any(p => p.Path.Contains("start_rules", StringComparison.Ordinal))) return; // the validator option: such content is refused at load

        var startOf = typeof(Wrenchwell.Modules.Work.PackClockReviewItems).GetMethod("StartOf", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        var matches = typeof(Wrenchwell.Modules.Work.ClockEventStarter).GetMethod("Matches", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        Assert.True(startOf is not null && matches is not null, "seam: PackClockReviewItems.StartOf(JsonElement) and ClockEventStarter.Matches(filter, payload, row) (reflection)");
        var (code, filterText) = ((string?, string?))startOf!.Invoke(null, [doc.RootElement[0]])!;
        Assert.Equal("calc.limit_exceeded", code);
        var filter = filterText is null ? null : System.Text.Json.Nodes.JsonNode.Parse(filterText) as System.Text.Json.Nodes.JsonObject;
        bool Hit(string calc, string rs) => (bool)matches!.Invoke(null, [filter, new System.Text.Json.Nodes.JsonObject { ["calculation_name"] = calc, ["rule_set"] = rs }, null])!;
        Assert.True(Hit("leak_rate_annualized", "84_106"), "the first rule's event starts: " + filterText);
        Assert.True(Hit("leak_rate_rolling", "82_157"), "the second rule's event starts: " + filterText);
        Assert.False(Hit("leak_rate_annualized", "82_157"), "the mixed event {annualized, 82_157} matches no rule and starts nothing: " + filterText);
    }

    private static System.Text.Json.Nodes.JsonObject VectorFile(bool withHash)
    {
        const string From = "2027-01-15";
        var vectors = new System.Text.Json.Nodes.JsonArray
        {
            new System.Text.Json.Nodes.JsonObject
            {
                ["code"] = "qa_vec_1", ["calculation"] = "leak_rate_annualized", ["version"] = 1, ["status"] = "draft", ["citation"] = "QA synthetic vector",
                ["inputs"] = new System.Text.Json.Nodes.JsonObject { ["added_pounds"] = "1.0000" }, ["parameters"] = new System.Text.Json.Nodes.JsonObject(), ["priors"] = new System.Text.Json.Nodes.JsonArray(),
                ["expected"] = new System.Text.Json.Nodes.JsonObject { ["state"] = "unknown" },
            },
        };
        var content = new System.Text.Json.Nodes.JsonObject
        {
            ["version"] = "1.0.0", ["citation"] = "QA synthetic content citation", ["effectiveFrom"] = From, ["releasedOn"] = From, ["summary"] = "QA vector-set hash fixture",
            [Wrenchwell.Packs.Contracts.PackVectorSets.Key] = vectors,
        };
        if (withHash)
        {
            using var d = System.Text.Json.JsonDocument.Parse(vectors.ToJsonString());
            content[Wrenchwell.Packs.Contracts.PackVectorSets.HashKey] = Wrenchwell.Packs.Contracts.PackVectorSets.Hash(d.RootElement);
        }

        return new System.Text.Json.Nodes.JsonObject
        {
            ["pack"] = new System.Text.Json.Nodes.JsonObject { ["code"] = "qa_vec_unit", ["name"] = "QA vector unit fixture", ["version"] = "1.0.0" }, ["content"] = content,
        };
    }

    private static List<Wrenchwell.Packs.Contracts.PackProblem> HashProblems(System.Text.Json.Nodes.JsonObject f)
    {
        var schema = new Wrenchwell.Packs.Contracts.PackManifestSchema(new HashSet<string>(Wrenchwell.Packs.Contracts.PackManifestKeys.Declared, StringComparer.Ordinal),
            new HashSet<string>(Wrenchwell.Packs.Contracts.PackManifestKeys.Declared, StringComparer.Ordinal));
        var r = Wrenchwell.Packs.Contracts.PackManifestValidator.Validate("qa_vec_unit.pack.json", System.Text.Encoding.UTF8.GetBytes(f.ToJsonString()), schema, Wrenchwell.Packs.Contracts.PackSource.Folder);
        return [.. r.Problems.Where(p => p.Path.Contains(Wrenchwell.Packs.Contracts.PackVectorSets.HashKey, StringComparison.Ordinal))];
    }

    [Fact] // R3 (cheap): a file carrying calculation_test_vectors without content.vectorSetSha256 is refused at load with a problem at vectorSetSha256; control: with the computed hash there is none. Red now: the validator checks the hash only when one is stated
    public void FIX_R3_VectorHash_GivenVectorsWithoutStatedHash_WhenValidated_ThenRefused()
    {
        Assert.Empty(HashProblems(VectorFile(withHash: true)));
        Assert.NotEmpty(HashProblems(VectorFile(withHash: false)));
    }
}
