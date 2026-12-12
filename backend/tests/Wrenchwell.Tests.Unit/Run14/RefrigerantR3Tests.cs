using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Calculations;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run14;

/// <summary>
/// Run 14 R3 (QA H10, red first): the pure pieces of Pack C round R3 (REF-23, 25, 26, 29, 31, 33, 35; Functional Spec Refrigerant R3 sections
/// 2.2, 2.3, 2.5, 3.1, 10; RR9, RR10, RR13, RC6; F1326, F1328, F1329, F1332). Types that do not exist yet are found BY NAME, so the file
/// compiles against the R2 head. Synthetic values; decimal only. QA seams (each lives here once; the Developer builds to them or raises them):
/// U1. Day counting is ClockComputation.ComputeDue (REUSE) over a ClockRule built from the SHIPPED content item: kind (default duration), unit,
///     value (or variant_length for the shutdown variant), cap_days, cap_anchor, fixed_month, fixed_day, fixed_year_offset, start_day_counts,
///     end_inclusive, roll.
/// U2. The shadow classes are Wrenchwell.Modules.Calculations.LeakRateAnnualizedShadowV1 and LeakRateRollingShadowV1, names
///     leak_rate_annualized_shadow and leak_rate_rolling_shadow, version 1, series scope, NO events, the same inputs and parameters as the
///     official class (no window_days) and the same arithmetic (RR9).
/// U3. The self-test runner (spec 4 SelfTestService) has a pure static entry: a public static method of a Calculations type whose name contains
///     "SelfTest", taking the calculations (IEnumerable of ICalculation) and the vector list (JsonArray or its JSON text), answering one result per
///     case with a case id (CaseId or Code) and a Passed flag. Vectors are content.calculation_test_vectors (F1328).
/// U4. The provisional decision (RC6, F1326) is a public static method of a Wrenchwell.Modules.Refrigerant type whose name contains
///     "Provisional", named like "*State*" or "Decide*", taking (presumed run state, advisory likely covered) and answering the stored state:
///     provisional_exceeds only when the presumed-set run exceeds and the advisory says likely covered.
/// U5. Clock date vectors (spec 2.5 clock_dates_v1, F1328) are calculation_test_vectors items with calculation "clock_due", inputs
///     {template_code, start_local_date, variant ("true" for the shutdown length)} and expected {due_local_date}.
/// </summary>
public sealed class RefrigerantR3Tests
{
    // ================================================================================================ content (U1, U5)

    private static string PackFile()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var p = Path.Combine(dir.FullName, "backend", "src", "Wrenchwell.Packs.Content", "hvac_refrigerant", "hvac_refrigerant.pack.json");
            if (File.Exists(p)) return p;
        }

        Assert.Fail("the shipped hvac_refrigerant.pack.json is found above the test output folder");
        return string.Empty;
    }

    private static JsonObject Content() => (JsonNode.Parse(File.ReadAllText(PackFile()))!["content"] as JsonObject)!;

    private static JsonObject Clock(string code)
    {
        var item = (Content()["clock_templates"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(i => (string?)i["code"] == code);
        Assert.True(item is not null, $"spec 2.2: the shipped content carries clock template {code}");
        return item!;
    }

    private static int? Int(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    private static bool Flag(JsonObject o, string key, bool absent) => o[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : absent;

    /// <summary>U1: the ClockRule of a shipped item (the shutdown variant uses variant_length).</summary>
    private static ClockRule Rule(JsonObject i, bool variant = false)
    {
        var kind = (string?)i["kind"] ?? ClockKinds.Duration;
        var length = variant ? Int(i, "variant_length") : Int(i, "value");
        if (variant) Assert.True(length is > 0, $"{i["code"]}: variant_length is shipped (F1332)");
        return new ClockRule(kind, (string?)i["unit"] ?? ClockUnits.Days, kind == ClockKinds.FixedDate ? 1 : length ?? 0, Int(i, "cap_days"),
            (string?)i["cap_anchor"] ?? ClockCapAnchors.Start, Int(i, "fixed_month"), Int(i, "fixed_day"), Int(i, "fixed_year_offset") ?? 0,
            Flag(i, "start_day_counts", false), Flag(i, "end_inclusive", true), (string?)i["roll"] ?? ClockRolls.None);
    }

    private static DateOnly D(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Theory] // REF-31-AC1 / spec 10 ClockDateTests: the four source date cases over the shipped content (start day 0, last day inclusive, no roll; no weekend move) and the chronic-report fixed date
    [InlineData("ref84.repair", false, "2026-01-31", "2026-03-02")]
    [InlineData("ref84.repair", true, "2026-11-01", "2027-03-01")]
    [InlineData("ref84.followup", false, "2026-03-07", "2026-03-17")]
    [InlineData("ref84.schedule_extension_request", false, "2026-07-31", "2027-02-28")]
    [InlineData("ref84.chronic_report", false, "2026-12-31", "2027-03-01")]
    [InlineData("ref84.ald_install_legacy", false, "2027-03-15", "2028-01-01")]
    public void REF31_AC1_GivenShippedTemplate_WhenDueComputed_ThenSourceDate(string code, bool variant, string start, string due)
    {
        var rule = Rule(Clock(code), variant);
        var result = ClockComputation.ComputeDue(rule, D(start), null);
        Assert.Equal(D(due), result.Due);
        Assert.Null(result.CompleteBefore);
        Assert.Equal(ClockRolls.None, rule.Roll);
    }

    [Fact] // spec 2.2: ref84.second_industrial_request is 9 months with end_inclusive false ("before the end of"): from 1 Mar the last day is 30 Nov, complete before 1 Dec
    public void REF31_GivenNotInclusiveTemplate_WhenDueComputed_ThenDayBefore()
    {
        var rule = Rule(Clock("ref84.second_industrial_request"));
        Assert.False(rule.EndInclusive);
        var r = ClockComputation.ComputeDue(rule, new DateOnly(2027, 3, 1), null);
        Assert.Equal([new DateOnly(2027, 11, 30), new DateOnly(2027, 12, 1)], new[] { r.Due, r.CompleteBefore!.Value });
    }

    [Theory] // REF-33-AC1/AC2/AC3: the follow-up clock (10 days) from the earlier of the test date and the normal-operation date: 21 Mar -> 31 Mar, 18 Mar -> 28 Mar, 29 Mar -> 8 Apr
    [InlineData("2027-03-21", "2027-03-31")]
    [InlineData("2027-03-18", "2027-03-28")]
    [InlineData("2027-03-29", "2027-04-08")]
    public void REF33_GivenFollowupStart_WhenDueComputed_ThenTenDays(string start, string due) =>
        Assert.Equal(D(due), ClockComputation.ComputeDue(Rule(Clock("ref84.followup")), D(start), null).Due);

    [Theory] // REF-35-AC1/AC2: 30 days from 15 Jun is 15 Jul; 25 days (test content v2) from 2 Jul is 27 Jul and from 15 Jun is 10 Jul (the impact "after" date)
    [InlineData(30, "2027-06-15", "2027-07-15")]
    [InlineData(25, "2027-07-02", "2027-07-27")]
    [InlineData(25, "2027-06-15", "2027-07-10")]
    public void REF35_GivenVersionLength_WhenDueComputed_ThenVersionDue(int length, string start, string due)
    {
        var r = Rule(Clock("ref84.repair")) with { Length = length };
        Assert.Equal(D(due), ClockComputation.ComputeDue(r, D(start), null).Due);
    }

    [Fact] // REF-31-AC6: the computation is pure: the same start computed twice gives equal results and lines
    public void REF31_AC6_GivenSameInput_WhenComputedTwice_ThenEqual()
    {
        var rule = Rule(Clock("ref84.repair"));
        var a = ClockComputation.ComputeDue(rule, new DateOnly(2027, 3, 1), null);
        var b = ClockComputation.ComputeDue(rule, new DateOnly(2027, 3, 1), null);
        Assert.Equal(a.Due, b.Due);
        Assert.Equal(a.Explanation, b.Explanation);
        Assert.Equal(new DateOnly(2027, 3, 31), a.Due);
    }

    // ================================================================================================ manifest keys (REF-29, spec 2.3)

    private static JsonArray ShippedClocks() => (JsonNode.Parse((Content()["clock_templates"] as JsonArray ?? []).ToJsonString()) as JsonArray)!;

    private static List<string> Check(JsonArray clocks) =>
        [.. PackClockReviewItems.CheckClocks("hvac_refrigerant.pack.json", "clock_templates", JsonDocument.Parse(clocks.ToJsonString()).RootElement).Select(p => $"{p.Path}: {p.Message}")];

    private static JsonArray WithRepair(Action<JsonObject> change)
    {
        var all = ShippedClocks();
        var repair = all.OfType<JsonObject>().FirstOrDefault(i => (string?)i["code"] == "ref84.repair");
        Assert.True(repair is not null, "spec 2.2: ref84.repair is shipped");
        change(repair!);
        return all;
    }

    [Fact] // REF-29 / spec 2.3: the shipped clock_templates (with every R3 key: kind, cap, fixed date, start event and filter, policy, successor, pause and resume filters, variant) check clean
    public void REF29_GivenShippedClocks_WhenChecked_ThenClean()
    {
        var clocks = ShippedClocks();
        Assert.Contains(clocks.OfType<JsonObject>(), i => (string?)i["code"] == "ref84.repair");
        var problems = Check(clocks);
        Assert.True(problems.Count == 0, "the shipped clock templates check clean: " + string.Join(" | ", problems));
    }

    public static TheoryData<string, string> BadItems() => new()
    {
        { "lenght", "unknown key" }, { "next_template_code", "unresolved successor" }, { "start_event_code", "start event outside the allow-list" },
        { "citation", "regulated without citation" }, { "effective_from", "regulated without effective date" }, { "fixed_value", "fixed_date with value" },
        { "capped_no_cap", "capped without cap_days" }, { "filter_key", "filter key not a string path" }, { "variant_unregulated", "variant on an unregulated item" },
    };

    [Theory] // REF-29-AC1 / AC2 / AC4 / spec 2.3: each refused item is named with the file and the path of the key (every problem at once)
    [MemberData(nameof(BadItems))]
    public void REF29_AC4_GivenBadItem_WhenChecked_ThenRefusedWithPath(string bad, string what)
    {
        var clocks = bad switch
        {
            "lenght" => WithRepair(i => i["lenght"] = 30),
            "next_template_code" => WithRepair(i => i["next_template_code"] = "ref84.does_not_exist"),
            "start_event_code" => WithRepair(i => i["start_event_code"] = "qa_not_registered"),
            "citation" => WithRepair(i => i.Remove("citation")),
            "effective_from" => WithRepair(i => i.Remove("effective_from")),
            "fixed_value" => WithRepair(i => { i["kind"] = "fixed_date"; i["fixed_month"] = 3; i["fixed_day"] = 1; }),
            "capped_no_cap" => WithRepair(i => { i["kind"] = "capped"; i.Remove("cap_days"); }),
            "filter_key" => WithRepair(i => i["start_event_filter"] = new JsonArray(1, 2)),
            _ => WithRepair(i => i["regulated"] = false),
        };
        var problems = Check(clocks);
        Assert.True(problems.Count > 0, $"{what}: refused");
        Assert.Contains(problems, p => p.StartsWith("clock_templates[", StringComparison.Ordinal));
    }

    // ================================================================================================ shadow classes (U2, RR9)

    private static ICalculation Calc(string typeName)
    {
        var t = typeof(RatioAnnualizedV1).Assembly.GetType("Wrenchwell.Modules.Calculations." + typeName);
        Assert.True(t is not null, $"spec 4 / RR9: the class Wrenchwell.Modules.Calculations.{typeName} exists");
        Assert.True(typeof(ICalculation).IsAssignableFrom(t), $"{typeName} implements ICalculation");
        return (ICalculation)Activator.CreateInstance(t!)!;
    }

    private static IReadOnlyDictionary<string, string> Eval(ICalculation c, Dictionary<string, string> inputs, Dictionary<string, string> parameters, params CalcPriorRun[] priors) =>
        c.Calculate(new CalcArgs(inputs, c.Descriptor.Inputs), new CalcArgs(parameters, c.Descriptor.Parameters), priors);

    private const string Exempt = "new_installation,post_retrofit,seasonal_variance";

    private static Dictionary<string, string> AnnParams(string limit = "10") => new()
    {
        ["rule_set"] = "84_106", ["limit"] = limit, ["days_per_year"] = "365", ["first_use_date"] = "2026-01-01", ["exempt_reasons"] = Exempt, ["exempt_resets_day_count"] = "true",
        ["exceeds_floor"] = "0", ["rounding_mode"] = CalcRoundingModes.HalfAwayFromZero, ["rounding_scale"] = "2",
    };

    private static Dictionary<string, string> RolParams(string limit = "10") => new()
    {
        ["rule_set"] = "84_106", ["limit"] = limit, ["period_days"] = "365", ["first_use_date"] = "2026-01-01", ["window_includes_boundary_day"] = "false",
        ["follow_up_day_included"] = "false", ["exempt_reasons"] = Exempt, ["exempt_counts_in_sum"] = "true", ["exceeds_floor"] = "0",
        ["rounding_mode"] = CalcRoundingModes.HalfAwayFromZero, ["rounding_scale"] = "2",
    };

    private static Dictionary<string, string> Add(string tx, string lb, string date, string charge = "100.000") => new()
    {
        ["added_pounds"] = lb, ["addition_date"] = date, ["full_charge_pounds"] = charge, ["rule_set"] = "rule_84_106", ["category"] = "comfort_cooling", ["reason_code"] = "leak_service",
        ["voided"] = "false", ["transaction_id"] = tx,
    };

    private static CalcPriorRun Prior(Dictionary<string, string> inputs) =>
        new(Guid.CreateVersion7(), DateTimeOffset.Parse(inputs["addition_date"] + "T15:00:00Z", CultureInfo.InvariantCulture), inputs,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["state"] = "does_not_exceed" });

    public static TheoryData<string, string, string> Shadows() => new()
    {
        { "LeakRateAnnualizedShadowV1", "leak_rate_annualized_shadow", "LeakRateAnnualizedV1" }, { "LeakRateRollingShadowV1", "leak_rate_rolling_shadow", "LeakRateRollingV1" },
    };

    [Theory] // REF-25-AC3 / U2: the shadow descriptor: its own name, version 1, series scope, NO events, no window_days, the official inputs and parameters
    [MemberData(nameof(Shadows))]
    public void REF25_AC3_GivenShadowClass_WhenDescriptorRead_ThenNoEventsSameFields(string type, string name, string official)
    {
        var s = Calc(type);
        var o = Calc(official);
        Assert.Equal(name, s.Name);
        Assert.Equal(1, s.Version);
        Assert.Equal(CalcSeriesScopes.Series, s.Descriptor.SeriesScope);
        Assert.True(NoEvents(s), "RR9: a shadow declares no events, so it can never start a clock");
        Assert.DoesNotContain(s.Descriptor.Parameters, p => p.Name == "window_days");
        Assert.Equal(o.Descriptor.Inputs.Select(f => f.Name).OrderBy(x => x, StringComparer.Ordinal), s.Descriptor.Inputs.Select(f => f.Name).OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(o.Descriptor.Parameters.Select(f => f.Name).OrderBy(x => x, StringComparer.Ordinal), s.Descriptor.Parameters.Select(f => f.Name).OrderBy(x => x, StringComparer.Ordinal));
    }

    private static bool NoEvents(ICalculation c) => c.Descriptor.Events.Count == 0;

    [Fact] // REF-25-AC3 control: a planted calculation declaring an event fails the no-events check
    public void REF25_AC3_Control_GivenPlantedShadowWithEvent_WhenChecked_ThenFails()
    {
        var planted = new PlantedShadow();
        Assert.False(NoEvents(planted));
    }

    [Theory] // REF-25 / RR9 / U2: the shadow computes the same state and exact rate as the official class (6 lb on day 10 and day 310: annualized 7.30 does not exceed, rolling 12.00 exceeds); an exceeding shadow result carries no event key
    [MemberData(nameof(Shadows))]
    public void REF25_GivenSameInputs_WhenShadowCalculated_ThenEqualsOfficial(string type, string name, string official)
    {
        var s = Calc(type);
        var o = Calc(official);
        var p = type.Contains("Annualized", StringComparison.Ordinal) ? AnnParams() : RolParams();
        var prior = Prior(Add("t1", "6.0000", "2027-01-12"));
        var inputs = Add("t2", "6.0000", "2027-11-08");
        var rs = Eval(s, inputs, p, prior);
        var ro = Eval(o, inputs, p, prior);
        foreach (var key in new[] { "state", "rate_percent", "rate_percent_exact", "exceeds_flag" }) Assert.Equal(ro.GetValueOrDefault(key), rs.GetValueOrDefault(key));
        Assert.Equal(type.Contains("Annualized", StringComparison.Ordinal) ? "does_not_exceed" : "exceeds", rs["state"]);
        _ = name;
    }

    [Fact] // spec 10 registry: the registry accepts the officials and both shadows (names unique); a planted duplicate (name, version) stops it naming it (control)
    public void REF25_AC3_GivenRegistry_WhenShadowsRegistered_ThenUniqueAndDuplicateRefused()
    {
        var all = new[] { Calc("LeakRateAnnualizedV1"), Calc("LeakRateRollingV1"), Calc("LeakRateAnnualizedShadowV1"), Calc("LeakRateRollingShadowV1"), new RatioAnnualizedV1() };
        var registry = new CalculationRegistry(all);
        Assert.Equal(all.Length, registry.All.Select(c => c.Name).Distinct().Count());
        Assert.NotNull(registry.Find("leak_rate_rolling_shadow", 1));
        var ex = Assert.Throws<InvalidOperationException>(() => new CalculationRegistry([.. all, Calc("LeakRateRollingShadowV1")]));
        Assert.Contains("leak_rate_rolling_shadow", ex.Message, StringComparison.Ordinal);
    }

    // ================================================================================================ strict compare (REF-23-AC1, pins)

    [Theory] // REF-23-AC1 / spec 3.1 (REUSE pin of R2): charge 1000, limit 10, a full year: 100.0000 -> 10.00 does not exceed; 100.1000 -> 10.01 exceeds; 100.0400 -> 10.00 shown, exact 10.004, exceeds; 100.0001 (one step over) exceeds
    [InlineData("100.0000", "does_not_exceed", "10.00", "10.000000000000", "0")]
    [InlineData("100.1000", "exceeds", "10.01", "10.010000000000", "1")]
    [InlineData("100.0400", "exceeds", "10.00", "10.004000000000", "1")]
    [InlineData("100.0001", "exceeds", "10.00", "10.000010000000", "1")]
    public void REF23_AC1_GivenThresholdCase_WhenCalculated_ThenStrictlyGreaterOnExact(string lb, string state, string display, string exact, string flag)
    {
        var r = Eval(Calc("LeakRateAnnualizedV1"), Add("t1", lb, "2027-03-01", "1000.000"), AnnParams());
        Assert.Equal([state, display, exact, flag], [r["state"], r["rate_percent"], r["rate_percent_exact"], r["exceeds_flag"]]);
    }

    // ================================================================================================ provisional decision (U4, RC6, F1326)

    private static MethodInfo ProvisionalDecision()
    {
        var asm = typeof(Wrenchwell.Modules.Refrigerant.ApplianceReads).Assembly;
        var m = asm.GetTypes().Where(t => t.Name.Contains("Provisional", StringComparison.Ordinal))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .FirstOrDefault(x => x.ReturnType == typeof(string) && (x.Name.Contains("State", StringComparison.Ordinal) || x.Name.StartsWith("Decide", StringComparison.Ordinal))
                && x.GetParameters().Select(p => p.ParameterType).SequenceEqual([typeof(string), typeof(bool)]));
        Assert.True(m is not null, "RC6 / F1326 / U4: a public static provisional decision (presumed state, likely covered) -> stored state exists in the Refrigerant module");
        return m!;
    }

    [Theory] // RC6 / F1326: provisional_exceeds only for an exceeding presumed-set run with the advisory likely covered; otherwise never provisional_exceeds and never exceeds (not the record)
    [InlineData("exceeds", true, true)]
    [InlineData("exceeds", false, false)]
    [InlineData("does_not_exceed", true, false)]
    [InlineData("unknown", true, false)]
    public void F1326_GivenPresumedResult_WhenDecided_ThenProvisionalExceedsOnlyWhenBoth(string presumed, bool likely, bool provisional)
    {
        var state = (string)ProvisionalDecision().Invoke(null, [presumed, likely])!;
        Assert.Equal(provisional, state == "provisional_exceeds");
        Assert.NotEqual("exceeds", state);
    }

    // ================================================================================================ self-test runner (U3, REF-26)

    private static JsonArray Vectors() => (JsonNode.Parse((Content()["calculation_test_vectors"] as JsonArray ?? []).ToJsonString()) as JsonArray)!;

    private static IEnumerable<ICalculation> Registered()
    {
        var asm = typeof(RatioAnnualizedV1).Assembly;
        return asm.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && typeof(ICalculation).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null)
            .Select(t => (ICalculation)Activator.CreateInstance(t)!).ToList();
    }

    private static List<(string Case, bool Passed)> RunSelfTest(JsonArray vectors)
    {
        var m = typeof(RatioAnnualizedV1).Assembly.GetTypes().Where(t => t.Name.Contains("SelfTest", StringComparison.Ordinal))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .FirstOrDefault(x => x.GetParameters().Length == 2 && x.GetParameters()[0].ParameterType.IsAssignableFrom(typeof(List<ICalculation>))
                && (x.GetParameters()[1].ParameterType == typeof(JsonArray) || x.GetParameters()[1].ParameterType == typeof(string)));
        Assert.True(m is not null, "spec 4 / U3: the pure self-test runner (a static method of a *SelfTest* type in Calculations) exists");
        object arg = m!.GetParameters()[1].ParameterType == typeof(string) ? vectors.ToJsonString() : vectors;
        var result = m.Invoke(null, [Registered().ToList(), arg]);
        if (result is Task t)
        {
            t.GetAwaiter().GetResult();
            result = t.GetType().GetProperty("Result")?.GetValue(t);
        }

        var list = new List<(string, bool)>();
        foreach (var r in (IEnumerable)result!)
        {
            var type = r.GetType();
            var id = (type.GetProperty("CaseId") ?? type.GetProperty("Code") ?? type.GetProperty("Id"))?.GetValue(r)?.ToString() ?? "(no id)";
            var passed = (bool)(type.GetProperty("Passed")?.GetValue(r) ?? false);
            list.Add((id, passed));
        }

        return list;
    }

    [Fact] // REF-26-AC2 / U3: every shipped vector (leak-rate, shadow, clock dates) passes through the pure runner, one result per case
    public void REF26_AC2_GivenShippedVectors_WhenSelfTestRuns_ThenAllPass()
    {
        var vectors = Vectors();
        var results = RunSelfTest(vectors);
        Assert.Equal(vectors.Count, results.Count);
        Assert.True(results.All(r => r.Passed), "failing cases: " + string.Join(", ", results.Where(r => !r.Passed).Select(r => r.Case)));
    }

    [Fact] // REF-26-AC1: a case edited to expect 10.01 where the code returns another value fails and is named; restoring it passes (planted-failure control)
    public void REF26_AC1_GivenPlantedFailingCase_WhenSelfTestRuns_ThenNamedFailure()
    {
        var vectors = Vectors();
        var target = vectors.OfType<JsonObject>().First(v => v["expected"]?["rate_percent"] is not null && (string?)v["expected"]!["rate_percent"] != "10.01");
        var code = (string)target["code"]!;
        var keep = (string)target["expected"]!["rate_percent"]!;
        target["expected"]!["rate_percent"] = "10.01";
        var failed = RunSelfTest(vectors).Where(r => !r.Passed).Select(r => r.Case).ToList();
        Assert.Equal([code], failed);
        target["expected"]!["rate_percent"] = keep;
        Assert.DoesNotContain(RunSelfTest(vectors), r => !r.Passed);
    }

    public static TheoryData<string> ShadowAndClockVectors()
    {
        var data = new TheoryData<string>();
        foreach (var v in Vectors().OfType<JsonObject>().Where(v => ((string?)v["calculation"] ?? string.Empty).EndsWith("_shadow", StringComparison.Ordinal) || (string?)v["calculation"] == "clock_due"))
            data.Add((string?)v["code"] ?? "(no code)");
        if (data.Count == 0) data.Add("(none shipped)");
        return data;
    }

    [Theory] // REF-26-AC1 / F1328 / U2 / U5: each shipped shadow vector gives its expected strings through the shadow class; each clock-date vector gives its due date through ComputeDue over the shipped template
    [MemberData(nameof(ShadowAndClockVectors))]
    public void REF26_AC1_GivenShadowOrClockVector_WhenRun_ThenExpected(string code)
    {
        var v = Vectors().OfType<JsonObject>().FirstOrDefault(x => (string?)x["code"] == code);
        Assert.True(v is not null, $"spec 2.5 / F1328: vector {code} is shipped (shadow vectors and clock date cases)");
        static Dictionary<string, string> S(JsonNode? n) => n is JsonObject o ? o.ToDictionary(p => p.Key, p => (string)p.Value!, StringComparer.Ordinal) : [];
        if ((string?)v!["calculation"] == "clock_due")
        {
            var i = S(v["inputs"]);
            var due = ClockComputation.ComputeDue(Rule(Clock(i["template_code"]), i.GetValueOrDefault("variant") == "true"), D(i["start_local_date"]), null).Due;
            Assert.Equal((string)v["expected"]!["due_local_date"]!, due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            return;
        }

        // Run 14 R5 (disclosed amendment, F1440): the chronic leaker shadow vectors run through their own class
        var type = (string)v["calculation"]! switch
        {
            "leak_rate_annualized_shadow" => "LeakRateAnnualizedShadowV1",
            "chronic_leaker_annual_shadow" => "ChronicLeakerAnnualShadow",
            _ => "LeakRateRollingShadowV1",
        };
        var priors = (v["priors"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(p => new CalcPriorRun(Guid.CreateVersion7(), DateTimeOffset.Parse((string)p["occurredAt"]!, CultureInfo.InvariantCulture), S(p["inputs"]), S(p["results"]))).ToArray();
        var r = Eval(Calc(type), S(v["inputs"]), S(v["parameters"]), priors);
        foreach (var (key, value) in (JsonObject)v["expected"]!)
        {
            if (value is null) Assert.False(r.ContainsKey(key), $"{code}: {key} absent");
            else Assert.True(r.TryGetValue(key, out var got) && got == (string)value!, $"{code}: {key} = {(string)value!}, got {got}");
        }
    }

    private sealed class PlantedShadow : ICalculation
    {
        public string Name => "qa_planted_shadow";

        public int Version => 1;

        public CalcDescriptor Descriptor { get; } = new("Planted", "QA", [], [new CalcField("state", CalcValueTypes.Text)], [new CalcField("limit", CalcValueTypes.Decimal)],
            [new CalcEventSpec("limit_exceeded", "state", CalcComparisons.Gt, "limit")], CalcSeriesScopes.Series);

        public IReadOnlyDictionary<string, string> Calculate(CalcArgs inputs, CalcArgs parameters, IReadOnlyList<CalcPriorRun> priors) =>
            new Dictionary<string, string>(StringComparer.Ordinal);
    }
}
