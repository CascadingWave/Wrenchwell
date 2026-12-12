using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run14;

/// <summary>
/// Run 14 R5 (QA H23, red first): the pure pieces of Pack C round R5 (REF-48, 49, 53, 54, 55; Functional Spec Refrigerant R5 sections 2.3,
/// 3.1, 3.6, 4, 9 unit row; RR18, RR12). Types that do not exist yet are found BY NAME in Wrenchwell.Modules.Refrigerant, .Retention,
/// .Calculations, .Scheduling or .Work, so the file compiles against e7b1c92c. Fixed calendar dates; decimal and DateOnly only. QA seams (each
/// lives here once; the Developer builds to them or raises them at Gate 4):
/// W1. Release window (spec 3.1 window rule): a public static Periods(DateOnly start, int periods, int periodMonths) on a type whose name contains
///     ReleaseWindow answering an IEnumerable whose items expose From and To (DateOnly; To exclusive) with the site-local month-end clamp
///     (SiteDateMath.AddMonths from the START, never chained), and a public static IsComplete(DateOnly start, int periods, int periodMonths,
///     DateOnly releaseOn) answering bool (complete on or after AddMonths(start, n*m)).
/// W2. Release decision (spec 3.1 rows 6 to 8): a public static Decide(DateOnly start, int periods, int periodMonths, DateOnly releaseOn,
///     string[] results, bool openExceedanceInWindow) on the same ReleaseWindow type; each result is "yyyy-MM-dd|state" (occurred-on and R2
///     state); the answer is null (release allowed) or the refusal code release_window_not_met, release_has_exceedance, release_results_unknown
///     (checked in that order). needs_review counts as unknown; results outside [start, AddMonths(start, n*m)) are ignored.
/// W3. Band suggestion (spec 2.4 suggested_band): a public static Suggest(JsonArray rows, string? category, decimal? fullChargeLb) on a type whose
///     name contains InspectionBand answering the band string or null (unknown category or unknown charge gives null, never a zero); rows are the
///     shipped inspection_bands rows {category, min_lb, max_lb, band, interval_months, basis} (min inclusive, max exclusive, max null open).
/// W4. Chronic leaker (spec 4 ChronicLeakerAnnual): a public static Decide(decimal addedLb, decimal? fullChargeLb, decimal minFullChargeLb,
///     decimal thresholdPercent) on a type whose name starts with ChronicLeaker answering the state (not_required, unknown, not_flagged, flagged;
///     compared ignoring case and underscores) by cross-multiplication added*100 &gt;= threshold*fullCharge (no division before the decision).
/// W5. Warning rule (spec 2.4 leak_inspection, G3): a public static EntriesAllIn(IReadOnlyCollection&lt;string&gt; values,
///     IReadOnlyCollection&lt;string&gt; matching) on a type whose name contains PackWarningRules answering true only when there is at least one value
///     and every value is in matching.
/// W6. Clocks reuse ClockComputation.ComputeDue over the SHIPPED templates (never a typed source number): ref82.plan_completion (new in R5:
///     capped, 12 months from the plan date, cap 13 months from the required date as the second input, lesser wins), and R3's
///     ref84.schedule_extension_request (7 months), ref84.second_industrial_request (9 months, end_inclusive false), ref84.relief_request
///     (180 days) and ref84.chronic_report (fixed 1 March). The R3 ones are regressions R5 relies on (green before R5).
/// </summary>
public sealed class RefrigerantR5Tests
{
    // ================================================================================================ content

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
        Assert.True(item is not null, $"the shipped content carries clock template {code}");
        return item!;
    }

    private static int? Int(JsonNode? o, string key) => o?[key] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    private static ClockRule Rule(JsonObject i) =>
        // H25 disclosed fix: a fixed_date item carries no value (the pack validator refuses one), and ComputeDue refuses a length of 0 for every kind,
        // so a fixed_date rule takes the engine's placeholder length 1 (unused by the fixed-date arithmetic) as the materialized template does
        new((string?)i["kind"] ?? ClockKinds.Duration, (string?)i["unit"] ?? ClockUnits.Days, Int(i, "value") ?? ((string?)i["kind"] == ClockKinds.FixedDate ? 1 : 0), Int(i, "cap_days"),
            (string?)i["cap_anchor"] ?? ClockCapAnchors.Start, Int(i, "fixed_month"), Int(i, "fixed_day"), Int(i, "fixed_year_offset") ?? 0,
            i["start_day_counts"] is JsonValue s && s.GetValue<bool>(), i["end_inclusive"] is not JsonValue e || e.GetValue<bool>(), (string?)i["roll"] ?? ClockRolls.None,
            Int(i, "cap_months"), (string?)i["length_anchor"]);

    private static DateOnly Due(string code, string start, string? second = null) =>
        ClockComputation.ComputeDue(Rule(Clock(code)), D(start), null, second is null ? null : D(second)).Due;

    private static DateOnly D(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static JsonArray BandRows(string set)
    {
        var name = $"refrigerant.rule.{set}.inspection_bands";
        var rs = (Content()["ruleSets"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(s => (string?)s["name"] == name);
        Assert.True(rs is not null, $"spec 2.3: the shipped ruleSets carry {name}");
        var rows = rs!["rows"] as JsonArray ?? rs["values"] as JsonArray;
        Assert.True(rows is { Count: > 0 }, $"{name} carries rows {{category, min_lb, max_lb, band, interval_months, basis}}: {rs.ToJsonString()}");
        return rows!;
    }

    // ================================================================================================ reflection helpers

    private static readonly string[] Assemblies =
        ["Wrenchwell.Modules.Refrigerant", "Wrenchwell.Modules.Retention", "Wrenchwell.Modules.Calculations", "Wrenchwell.Modules.Scheduling", "Wrenchwell.Modules.Work", "Wrenchwell.Hosting"];

    private static IEnumerable<Type> AllTypes() => Assemblies.SelectMany(n =>
    {
        try
        {
            return Assembly.Load(n).GetTypes();
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.OfType<Type>().ToArray();
        }
    });

    private static MethodInfo Static(Func<Type, bool> type, string method, int arity, string what)
    {
        var m = AllTypes().Where(type).SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static)).FirstOrDefault(x => x.Name == method && x.GetParameters().Length == arity);
        Assert.True(m is not null, what);
        return m!;
    }

    private static string Norm(object? v) => (v?.ToString() ?? "null").Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    private static DateOnly Prop(object o, string name) => (DateOnly)o.GetType().GetProperty(name)!.GetValue(o)!;

    // ================================================================================================ W1, W2 release window (REF-48)

    private static MethodInfo Periods() => Static(t => t.Name.Contains("ReleaseWindow", StringComparison.Ordinal), "Periods", 3, "W1: ReleaseWindow.Periods(start, periods, periodMonths) exists");

    private static MethodInfo Complete() => Static(t => t.Name.Contains("ReleaseWindow", StringComparison.Ordinal), "IsComplete", 4, "W1: ReleaseWindow.IsComplete(start, periods, periodMonths, releaseOn) exists");

    private static MethodInfo ReleaseDecide() => Static(t => t.Name.Contains("ReleaseWindow", StringComparison.Ordinal), "Decide", 6, "W2: ReleaseWindow.Decide(start, periods, periodMonths, releaseOn, results, openExceedance) exists");

    private static List<(DateOnly From, DateOnly To)> Window(string start, int n, int m) =>
        [.. ((System.Collections.IEnumerable)Periods().Invoke(null, [D(start), n, m])!).Cast<object>().Select(p => (Prop(p, "From"), Prop(p, "To")))];

    [Fact] // REF-48 / spec 3.1: four quarters from 2027-01-10 are [01-10, 04-10), [04-10, 07-10), [07-10, 10-10), [10-10, 2028-01-10); the annual band is one period to 2028-01-10
    public void REF48_GivenQuarterlyAndAnnual_WhenWindowed_ThenPeriodsFromTheTestDate()
    {
        Assert.Equal([(D("2027-01-10"), D("2027-04-10")), (D("2027-04-10"), D("2027-07-10")), (D("2027-07-10"), D("2027-10-10")), (D("2027-10-10"), D("2028-01-10"))], Window("2027-01-10", 4, 3));
        Assert.Equal([(D("2027-01-10"), D("2028-01-10"))], Window("2027-01-10", 1, 12));
    }

    [Fact] // spec 3.1 window rule: month-end clamp counted from the START (2027-11-30 + 3 = 2028-02-29 leap, + 6 = 2028-05-30, never the chained 05-29); a leap-day start 2028-02-29 + 12 = 2029-02-28
    public void REF48_GivenMonthEndAndLeapDay_WhenWindowed_ThenClampFromStart()
    {
        var w = Window("2027-11-30", 4, 3);
        Assert.Equal([D("2027-11-30"), D("2028-02-29"), D("2028-05-30"), D("2028-08-30")], w.Select(p => p.From));
        Assert.Equal(D("2028-11-30"), w[^1].To);
        Assert.Equal([(D("2028-02-29"), D("2029-02-28"))], Window("2028-02-29", 1, 12));
    }

    [Theory] // REF-48-AC3: complete on or after AddMonths(start, n*m): quarterly from 2027-01-10 is not complete on 2027-09-30 or 2028-01-09, complete on 2028-01-10; annual the same
    [InlineData("2027-01-10", 4, 3, "2027-09-30", false)]
    [InlineData("2027-01-10", 4, 3, "2028-01-09", false)]
    [InlineData("2027-01-10", 4, 3, "2028-01-10", true)]
    [InlineData("2027-01-10", 1, 12, "2028-01-09", false)]
    [InlineData("2027-01-10", 1, 12, "2028-01-10", true)]
    [InlineData("2028-02-29", 1, 12, "2029-02-28", true)]
    public void REF48_AC3_GivenReleaseDate_WhenChecked_ThenCompleteOnTheWindowEnd(string start, int n, int m, string on, bool expected) =>
        Assert.Equal(expected, (bool)Complete().Invoke(null, [D(start), n, m, D(on)])!);

    [Theory] // REF-48-AC3/AC4/AC5 / spec 3.1: order window, exceedance, unknown; needs_review is unknown; results outside the window are ignored; no results at all is allowed (the attestation carries it)
    [InlineData("2027-09-30", "", false, "release_window_not_met")]
    [InlineData("2027-09-30", "2027-06-02|exceeds", false, "release_window_not_met")]
    [InlineData("2028-01-11", "2027-06-02|exceeds", false, "release_has_exceedance")]
    [InlineData("2028-01-11", "2027-06-02|does_not_exceed;2027-08-02|unknown", false, "release_results_unknown")]
    [InlineData("2028-01-11", "2027-06-02|needs_review", false, "release_results_unknown")]
    [InlineData("2028-01-11", "2027-06-02|unknown;2027-07-02|exceeds", false, "release_has_exceedance")]
    [InlineData("2028-01-11", "2027-06-02|does_not_exceed", true, "release_has_exceedance")]
    [InlineData("2028-01-11", "2026-12-20|exceeds;2028-01-10|exceeds", false, null)]
    [InlineData("2028-01-11", "2027-06-02|does_not_exceed;2027-11-02|not_required", false, null)]
    [InlineData("2028-01-11", "", false, null)]
    public void REF48_GivenResults_WhenReleaseDecided_ThenRefusalCodeInOrder(string on, string results, bool openExceedance, string? expected)
    {
        var rows = results.Length == 0 ? Array.Empty<string>() : results.Split(';');
        var code = ReleaseDecide().Invoke(null, [D("2027-01-10"), 4, 3, D(on), rows, openExceedance]);
        Assert.Equal(expected, code?.ToString());
    }

    // ================================================================================================ W3 band suggestion (REF-48)

    private static MethodInfo Suggest() => Static(t => t.Name.Contains("InspectionBand", StringComparison.Ordinal), "Suggest", 3, "W3: InspectionBand*.Suggest(rows, category, fullChargeLb) exists");

    private static string? Band(string set, string? category, decimal? charge) => Suggest().Invoke(null, [BandRows(set), category, charge])?.ToString();

    [Theory] // REF-48 requirement / spec 2.3: commercial and industrial at or above 500 lb quarterly; 15 to under 500 annual; comfort cooling annual (shipped rows, not literals)
    [InlineData("commercial_refrigeration", "620", "quarterly")]
    [InlineData("commercial_refrigeration", "500", "quarterly")]
    [InlineData("commercial_refrigeration", "499.999", "annual")]
    [InlineData("industrial_process_refrigeration", "500", "quarterly")]
    [InlineData("industrial_process_refrigeration", "15", "annual")]
    [InlineData("comfort_cooling", "80", "annual")]
    [InlineData("other", "80", "annual")]
    public void REF48_GivenCategoryAndCharge_WhenSuggested_ThenBandFromContent(string category, string charge, string expected) =>
        Assert.Equal(expected, Band("84_106", category, decimal.Parse(charge, CultureInfo.InvariantCulture)));

    [Fact] // REF-48 design: an unknown full charge or category gives no suggestion (never evaluated as zero); every shipped row carries a band of quarterly or annual and interval 3 or 12
    public void REF48_GivenUnknownCharge_WhenSuggested_ThenNoSuggestion()
    {
        Assert.Null(Band("84_106", "commercial_refrigeration", null));
        Assert.Null(Band("84_106", null, 620m));
        foreach (var set in new[] { "84_106", "82_157" })
        {
            foreach (var row in BandRows(set).OfType<JsonObject>())
            {
                var band = (string?)row["band"];
                Assert.True(band is "quarterly" or "annual", $"{set}: band {band}");
                Assert.Equal(band == "quarterly" ? 3 : 12, Int(row, "interval_months"));
            }
        }
    }

    // ================================================================================================ W4 chronic leaker (REF-55)

    private static MethodInfo Chronic() =>
        Static(t => t.Name.StartsWith("ChronicLeaker", StringComparison.Ordinal), "Decide", 4, "W4: ChronicLeaker*.Decide(addedLb, fullChargeLb, minFullChargeLb, thresholdPercent) exists");

    private static string Ch(string added, string? charge, string min, string threshold = "125") =>
        Norm(Chronic().Invoke(null, [Dec(added), charge is null ? null : Dec(charge), Dec(min), Dec(threshold)]));

    private static decimal Dec(string s) => decimal.Parse(s, CultureInfo.InvariantCulture);

    [Theory] // REF-55-AC1/AC2/AC3: 130 on 100 flags; exactly 125 percent flags (gte); 124.9999 does not; thresholds 15 and 50 lb are inclusive minimums (below is not_required); unknown charge is unknown
    [InlineData("130", "100", "50", "flagged")]
    [InlineData("125", "100", "50", "flagged")]
    [InlineData("124.9999", "100", "50", "notflagged")]
    [InlineData("62.5", "50", "50", "flagged")]
    [InlineData("100", "49.999", "50", "notrequired")]
    [InlineData("18.75", "15", "15", "flagged")]
    [InlineData("18.7499", "15", "15", "notflagged")]
    [InlineData("30", "14.999", "15", "notrequired")]
    [InlineData("130", null, "50", "unknown")]
    [InlineData("0", "100", "50", "notflagged")]
    public void REF55_GivenAddedAndCharge_WhenDecided_ThenStateByCrossMultiplication(string added, string? charge, string min, string expected) =>
        Assert.Equal(expected, Ch(added, charge, min));

    [Fact] // REF-55 / spec 4: a non-terminating quotient is decided exactly (1/3 of a charge times 375 percent is exactly 125 percent): 41.6667 lb on 33.3334 is compared by cross-multiplication
    public void REF55_GivenNonTerminatingRatio_WhenDecided_ThenExact()
    {
        Assert.Equal("flagged", Ch("125", "100.000", "50"));
        Assert.Equal("notflagged", Ch("41.6667", "33.3334", "15")); // 4166.67 < 4166.675
        Assert.Equal("flagged", Ch("41.6668", "33.3334", "15"));
    }

    // ================================================================================================ W5 warning rule (REF-49)

    private static MethodInfo AllIn() =>
        Static(t => t.Name.Contains("PackWarningRules", StringComparison.Ordinal), "EntriesAllIn", 2, "W5: PackWarningRules.EntriesAllIn(values, matching) exists");

    [Theory] // REF-49-AC2: sight glass alone warns; sight glass plus electronic detector does not; no method at all does not warn (the at-least-one rule refuses it elsewhere)
    [InlineData("sight_glass", true)]
    [InlineData("sight_glass;standing_pressure", true)]
    [InlineData("sight_glass;electronic_detector", false)]
    [InlineData("electronic_detector", false)]
    [InlineData("", false)]
    public void REF49_AC2_GivenMethods_WhenEntriesAllIn_ThenWarnOnlyWhenNoneLocates(string methods, bool warn)
    {
        IReadOnlyCollection<string> values = methods.Length == 0 ? [] : methods.Split(';');
        IReadOnlyCollection<string> nonLocating = ["sight_glass", "standing_pressure", "vacuum_decay", "receiver_level", "pressure_check", "charging_chart"];
        Assert.Equal(warn, (bool)AllIn().Invoke(null, [values, nonLocating])!);
    }

    [Fact] // REF-49 / spec 2.3: every ref_inspection_methods item carries locates_leak (bool) and a citation; sight glass does not locate, an electronic detector does
    public void REF49_GivenMethodList_WhenRead_ThenLocatesLeakPerItem()
    {
        var list = (Content()["config_lists"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(l => (string?)l["code"] == "ref_inspection_methods");
        Assert.True(list is not null, "spec 2.3: config list ref_inspection_methods ships");
        var items = (list!["items"] as JsonArray ?? list["values"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        Assert.NotEmpty(items);
        Assert.All(items, i => Assert.True(i["locates_leak"] is JsonValue v && v.TryGetValue<bool>(out _), $"locates_leak on {i.ToJsonString()}"));
        Assert.Contains(items, i => ((string?)i["code"] ?? string.Empty).Contains("sight", StringComparison.Ordinal) && !(bool)i["locates_leak"]!);
        Assert.Contains(items, i => ((string?)i["code"] ?? string.Empty).Contains("electronic", StringComparison.Ordinal) && (bool)i["locates_leak"]!);
    }

    // ================================================================================================ W6 clocks (REF-53, 54, 55)

    [Theory] // REF-53-AC3 / spec 2.3 / Q-R5-6: ref82.plan_completion is 12 months from the plan date, capped at 13 months from the required date, lesser wins
    [InlineData("2027-06-15", "2027-03-01", "2028-04-01")] // cap wins
    [InlineData("2027-03-20", "2027-03-01", "2028-03-20")] // length wins
    [InlineData("2027-04-01", "2027-03-01", "2028-04-01")] // equal
    [InlineData("2027-01-31", "2027-01-31", "2028-01-31")]
    public void REF53_AC3_GivenPlanAndRequiredDates_WhenComputed_ThenLesserWins(string planDate, string required, string expected)
    {
        var item = Clock("ref82.plan_completion");
        Assert.Equal("capped", (string?)item["kind"]);
        Assert.Equal(13, Int(item, "cap_months"));
        Assert.Equal(D(expected), Due("ref82.plan_completion", planDate, required));
    }

    [Fact] // REF-53 / spec 2.3: ref84.plan_completion is 12 months from the plan date with the month-end clamp (2027-02-28 -> 2028-02-28; 2028-02-29 -> 2029-02-28)
    public void REF53_GivenPlanDate_WhenCompletionComputed_ThenTwelveMonths()
    {
        Assert.Equal(D("2028-02-28"), Due("ref84.plan_completion", "2027-02-28"));
        Assert.Equal(D("2029-02-28"), Due("ref84.plan_completion", "2028-02-29"));
    }

    [Fact] // REF-54-AC1/AC2/AC3: schedule extension 7 months from the exceedance (2027-07-31 -> 2028-02-29); relief 180 days from the plan date; the second industrial request before the end of the ninth month (end_inclusive false: due the day before)
    public void REF54_GivenRequestClocks_WhenComputed_ThenSevenMonths180DaysAndNineMonths()
    {
        Assert.Equal(D("2028-02-29"), Due("ref84.schedule_extension_request", "2027-07-31"));
        Assert.Equal(D("2027-03-01").AddDays(180), Due("ref84.relief_request", "2027-03-01"));
        Assert.False((bool)Clock("ref84.second_industrial_request")["end_inclusive"]!);
        Assert.Equal(D("2027-12-09"), Due("ref84.second_industrial_request", "2027-03-10"));
    }

    [Fact] // REF-55-AC1 / spec 2.3: ref84.chronic_report started on 31 December is due 1 March of the next year; ref82.chronic_report has the same shape with its own citation
    public void REF55_AC1_GivenYearEnd_WhenChronicClockComputed_ThenFirstOfMarch()
    {
        Assert.Equal(D("2028-03-01"), Due("ref84.chronic_report", "2027-12-31"));
        var c82 = Clock("ref82.chronic_report");
        Assert.Equal("fixed_date", (string?)c82["kind"]);
        Assert.Equal(D("2028-03-01"), Due("ref82.chronic_report", "2027-12-31"));
        Assert.Contains("82.157", (string?)c82["citation"] ?? string.Empty, StringComparison.Ordinal);
    }
}
