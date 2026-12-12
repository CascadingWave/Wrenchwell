using System.Globalization;
using System.Text.Json;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run4;

/// <summary>
/// Run 4 R1a, PEN-01 (AC1-AC8, AC10) and PMS-21 (AC1, AC6): <see cref="ClockComputation.ComputeDue"/> and
/// <see cref="ClockComputation.Validate"/> (Clocks spec 5; Addendum D20, A8; finding F27: the cap always counts from the start,
/// cap_anchor second_input means the BASE counts from the second input).
/// The table lives in a DATA FILE (Run4/Data/clock_due_cases.json, copied to the output): one Theory reads every row (AC1), so
/// changing a row changes the expected result with no code change. Rows with a startInstant derive the site-local start date
/// through <see cref="SiteDateMath.ToSiteLocalDate"/> in the row zone (AC8). Red until ComputeDue and SiteDateMath are built.
/// Reading of the contract (stated, Gate 3 forks resolved by QA): CompleteBefore is null when end_inclusive is true; Cap is null
/// and CapWon false when the kind is not capped; CalendarAssumed is true exactly when no calendar is passed.
/// </summary>
public sealed class ClockComputeDueTests
{
    private const int MaxLength = 3660; // the rule-data value clocks.engine max_length the service reads (Clocks spec 11); passed in, never read here

    private static readonly Lazy<Dictionary<string, JsonElement>> Cases = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Run4", "Data", "clock_due_cases.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.GetProperty("cases").EnumerateArray().ToDictionary(c => c.GetProperty("id").GetString()!, c => c.Clone(), StringComparer.Ordinal);
    });

    public static TheoryData<string> CaseIds
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var id in Cases.Value.Keys) data.Add(id);
            return data;
        }
    }

    private static DateOnly? Date(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? DateOnly.ParseExact(v.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;

    private static int? Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    public static ClockRule RuleOf(JsonElement r) => new(
        r.GetProperty("kind").GetString()!, r.GetProperty("unit").GetString()!, r.GetProperty("length").GetInt32(), Int(r, "capDays"),
        r.GetProperty("capAnchor").GetString()!, Int(r, "fixedMonth"), Int(r, "fixedDay"), Int(r, "fixedYearOffset") ?? 0,
        r.GetProperty("startDayCounts").GetBoolean(), r.GetProperty("endInclusive").GetBoolean(), r.GetProperty("roll").GetString()!);

    private static CalendarView? CalendarOf(JsonElement c, string zone)
    {
        if (!c.TryGetProperty("calendar", out var cal) || cal.ValueKind == JsonValueKind.Null) return null;
        var pattern = cal.GetProperty("weekdays").EnumerateArray().Select(d => new WorkingPeriod(d.GetInt32(), "08:00", "17:00")).ToList();
        var exceptions = cal.GetProperty("exceptions").EnumerateArray().Select(x => new CalendarExceptionView(
            Guid.CreateVersion7(), Date(x, "date")!.Value, x.GetProperty("kind").GetString()!,
            x.TryGetProperty("start", out var s) ? s.GetString() : null, x.TryGetProperty("end", out var en) ? en.GetString() : null,
            x.TryGetProperty("repeatsYearly", out var y) && y.GetBoolean(), "QA table", x.TryGetProperty("state", out var st) ? st.GetString()! : "current",
            null, DateTimeOffset.UnixEpoch, Affects: x.TryGetProperty("affects", out var a) ? a.GetString() : null)).ToList();
        return new CalendarView(Guid.CreateVersion7(), zone, Guid.CreateVersion7(), new DateOnly(2020, 1, 1), pattern, exceptions);
    }

    private static DateOnly StartOf(JsonElement c)
    {
        var zone = c.GetProperty("zone").GetString()!;
        if (c.TryGetProperty("startInstant", out var inst))
        {
            var local = SiteDateMath.ToSiteLocalDate(DateTimeOffset.Parse(inst.GetString()!, CultureInfo.InvariantCulture), zone);
            Assert.True(Date(c, "startLocal") == local, $"{c.GetProperty("id").GetString()}: site-local start date in {zone} (not the UTC date)");
            return local;
        }

        return Date(c, "start")!.Value;
    }

    private static ClockDue Compute(JsonElement c, ClockRule? overrideRule = null) =>
        ClockComputation.ComputeDue(overrideRule ?? RuleOf(c.GetProperty("rule")), StartOf(c), CalendarOf(c, c.GetProperty("zone").GetString()!), Date(c, "secondInput"));

    // ============================================================================ AC1 (with AC2-AC8 rows, PMS-21 AC1 and AC6, spec 5 rows)

    [Theory] // PEN-01-AC1..AC8, PMS-21-AC1, PMS-21-AC6, Clocks spec 5 table: every row from template data equals its expected due, cap, cap-won, complete-before and explanation
    [MemberData(nameof(CaseIds))]
    public void PEN01_AC1_GivenTableRowAsTemplateData_WhenComputeDue_ThenExpectedDueCapAndExplanation(string id)
    {
        var c = Cases.Value[id];
        var e = c.GetProperty("expected");
        var result = Compute(c);

        Assert.True(Date(e, "due") == result.Due, $"{id} ({c.GetProperty("source").GetString()}): due expected {Date(e, "due")}, got {result.Due}");
        Assert.True(Date(e, "cap") == result.Cap, $"{id}: cap expected {Date(e, "cap")?.ToString() ?? "none"}, got {result.Cap?.ToString() ?? "none"}");
        Assert.True(e.GetProperty("capWon").GetBoolean() == result.CapWon, $"{id}: capWon expected {e.GetProperty("capWon").GetBoolean()}");
        Assert.True(Date(e, "completeBefore") == result.CompleteBefore, $"{id}: completeBefore expected {Date(e, "completeBefore")?.ToString() ?? "none"}, got {result.CompleteBefore?.ToString() ?? "none"}");
        Assert.True(e.GetProperty("calendarAssumed").GetBoolean() == result.CalendarAssumed, $"{id}: calendarAssumed expected {e.GetProperty("calendarAssumed").GetBoolean()}");

        // the explanation lists each step (spec 5) and carries the expected wording
        Assert.True(result.Explanation.Count >= 1, $"{id}: the explanation lists the steps");
        Assert.All(result.Explanation, line => Assert.False(string.IsNullOrWhiteSpace(line), $"{id}: blank explanation line"));
        var text = string.Join(" | ", result.Explanation);
        foreach (var expected in e.GetProperty("explanation").EnumerateArray().Select(x => x.GetString()!))
        {
            Assert.True(text.Contains(expected, StringComparison.OrdinalIgnoreCase), $"{id}: explanation should contain \"{expected}\"; was: {text}");
        }
    }

    [Fact] // control: the data file is present and complete (every AC row id is in it)
    public void PEN01_AC1_GivenDataFile_WhenLoaded_ThenEveryAcceptanceRowPresent()
    {
        string[] required =
        [
            "D1", "D2", "D3", "D4", "M1", "M2", "M3", "M4", "F1", "F2", "F3", "F4", "F5", "F6", "W1", "W2", "W3", "W4", "W5", "W6", "W7",
            "R1", "R2", "R3", "R4", "R5", "R6", "C1", "C2", "C3", "C4", "Z1", "Z2", "Z3", "PMS21-AC1-NOT-COUNTED", "PMS21-AC1-COUNTED", "PMS21-AC6",
            "S5-CHATHAM", "S5-LONDON", "S5-DST-START", "S5-ROLL-PAST-CAP",
        ];
        var missing = required.Where(r => !Cases.Value.ContainsKey(r)).ToList();
        Assert.True(missing.Count == 0, "missing table rows: " + string.Join(", ", missing));
    }

    [Fact] // PEN-01-AC1: editing a data row (length 30 -> 45) changes the result with no code change
    public void PEN01_AC1_GivenRowLengthChangedInMemory_WhenComputeDue_ThenDifferentDueWithoutCodeChange()
    {
        var c = Cases.Value["D1"];
        var original = RuleOf(c.GetProperty("rule"));
        Assert.Equal(30, original.Length);
        var edited = original with { Length = 45 };

        var before = Compute(c);
        var after = Compute(c, edited);

        Assert.Equal(new DateOnly(2027, 3, 31), before.Due);
        Assert.Equal(new DateOnly(2027, 4, 15), after.Due);
        Assert.NotEqual(before.Due, after.Due);
    }

    [Fact] // PMS-21-AC1: switching start_day_counts is data only (same start, two templates, one day apart) and the explanation differs
    public void PMS21_AC1_GivenStartDayCountedOrNot_WhenComputeDue_ThenOneDayApartAndExplanationNamesRule()
    {
        var notCounted = Compute(Cases.Value["PMS21-AC1-NOT-COUNTED"]);
        var counted = Compute(Cases.Value["PMS21-AC1-COUNTED"]);
        Assert.Equal(notCounted.Due.AddDays(-1), counted.Due);
        Assert.NotEqual(string.Join("|", notCounted.Explanation), string.Join("|", counted.Explanation));
    }

    [Fact] // Clocks spec 5 "Pure": the same input gives the same output (no clock, no database)
    public void PEN01_GivenSameInputTwice_WhenComputeDue_ThenSameOutput()
    {
        var c = Cases.Value["C2"];
        var a = Compute(c);
        var b = Compute(c);
        Assert.Equal(a.Due, b.Due);
        Assert.Equal(a.Cap, b.Cap);
        Assert.Equal(a.CapWon, b.CapWon);
        Assert.Equal(a.Explanation, b.Explanation);
    }

    // ============================================================================ AC7 / AC10: second-input anchor without a second date

    [Fact] // PEN-01-AC7 / AC10: a second-input anchor with no second date is refused at compute time naming the field
    public void PEN01_AC10_GivenSecondInputAnchorWithoutSecondDate_WhenComputeDue_ThenClockRuleExceptionOnSecondInput()
    {
        var rule = RuleOf(Cases.Value["C1"].GetProperty("rule"));
        var ex = Assert.Throws<ClockRuleException>(() => ClockComputation.ComputeDue(rule, new DateOnly(2027, 1, 4), null, null));
        Assert.Equal("secondInputLocalDate", ex.Field);
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
    }

    // ============================================================================ AC10: Validate

    private static readonly ClockRule Valid = new(ClockKinds.Duration, ClockUnits.Days, 30, null, ClockCapAnchors.Start, null, null, 0, false, true, ClockRolls.None);

    private static string Norm(string key) => key.Replace("_", string.Empty, StringComparison.Ordinal).Replace(".", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    private static void AssertFieldError(IReadOnlyDictionary<string, string> errors, string label, params string[] acceptedFields)
    {
        var keys = errors.Keys.Select(Norm).ToList();
        Assert.True(acceptedFields.Any(f => keys.Contains(Norm(f))),
            $"{label}: expected a field error on {string.Join(" or ", acceptedFields)}; got [{string.Join(", ", errors.Select(kv => kv.Key + ": " + kv.Value))}]");
        Assert.All(errors.Values, m => Assert.False(string.IsNullOrWhiteSpace(m), $"{label}: an inline message for each field"));
    }

    [Fact] // PEN-01-AC10 control: a valid rule (and each valid kind) has no field errors; length at the rule-data maximum is valid
    public void PEN01_AC10_GivenValidRules_WhenValidated_ThenNoErrors()
    {
        Assert.Empty(ClockComputation.Validate(Valid, MaxLength, regulated: false, citation: null));
        Assert.Empty(ClockComputation.Validate(Valid with { Length = MaxLength }, MaxLength, false, null));
        Assert.Empty(ClockComputation.Validate(Valid with { Length = 1 }, MaxLength, false, null));
        Assert.Empty(ClockComputation.Validate(Valid with { Unit = ClockUnits.Months, Length = 12 }, MaxLength, false, null));
        Assert.Empty(ClockComputation.Validate(Valid with { Kind = ClockKinds.WorkingDays, Unit = ClockUnits.WorkingDays, Length = 5 }, MaxLength, false, null));
        Assert.Empty(ClockComputation.Validate(Valid with { Kind = ClockKinds.FixedDate, Length = 1, FixedMonth = 3, FixedDay = 1 }, MaxLength, false, null));
        Assert.Empty(ClockComputation.Validate(Valid with { Kind = ClockKinds.FixedDate, Length = 1, FixedMonth = 2, FixedDay = 29 }, MaxLength, false, null)); // 29 Feb allowed
        Assert.Empty(ClockComputation.Validate(Valid with { Kind = ClockKinds.Capped, CapDays = 180, CapAnchor = ClockCapAnchors.SecondInput }, MaxLength, false, null));
        Assert.Empty(ClockComputation.Validate(Valid with { Roll = ClockRolls.Forward }, MaxLength, regulated: true, citation: "Customer rule 4.2"));
    }

    [Fact] // PEN-01-AC10 / E10: length 0, negative and above the rule-data maximum are each refused naming length
    public void PEN01_AC10_GivenLengthOutOfRange_WhenValidated_ThenLengthFieldError()
    {
        AssertFieldError(ClockComputation.Validate(Valid with { Length = 0 }, MaxLength, false, null), "length 0", "length");
        AssertFieldError(ClockComputation.Validate(Valid with { Length = -5 }, MaxLength, false, null), "negative length", "length");
        AssertFieldError(ClockComputation.Validate(Valid with { Length = MaxLength + 1 }, MaxLength, false, null), "length above max", "length");
        // the maximum is the value passed in (rule data), not a literal in the validator
        AssertFieldError(ClockComputation.Validate(Valid with { Length = 100 }, 99, false, null), "length above a lower rule-data max", "length");
        Assert.Empty(ClockComputation.Validate(Valid with { Length = 99 }, 99, false, null));
    }

    [Fact] // PEN-01-AC10: unknown kind, unit, roll or cap anchor each refused naming the field
    public void PEN01_AC10_GivenUnknownListValues_WhenValidated_ThenFieldErrors()
    {
        AssertFieldError(ClockComputation.Validate(Valid with { Kind = "hours" }, MaxLength, false, null), "unknown kind", "kind");
        AssertFieldError(ClockComputation.Validate(Valid with { Unit = "weeks" }, MaxLength, false, null), "unknown unit", "unit");
        AssertFieldError(ClockComputation.Validate(Valid with { Roll = "sideways" }, MaxLength, false, null), "unknown roll", "roll");
        AssertFieldError(ClockComputation.Validate(Valid with { CapAnchor = "delivery" }, MaxLength, false, null), "unknown cap anchor", "capAnchor");
        // unit must match kind: a working_days kind with unit days, a duration with unit working_days
        AssertFieldError(ClockComputation.Validate(Valid with { Kind = ClockKinds.WorkingDays, Unit = ClockUnits.Days }, MaxLength, false, null), "working_days kind with days unit", "unit");
        AssertFieldError(ClockComputation.Validate(Valid with { Unit = ClockUnits.WorkingDays }, MaxLength, false, null), "duration with working_days unit", "unit");
    }

    [Fact] // PEN-01-AC10: fixed month 13 and fixed day 31 with month 2 are refused naming the fixed date field
    public void PEN01_AC10_GivenImpossibleFixedDate_WhenValidated_ThenFixedDateFieldError()
    {
        var fixedRule = Valid with { Kind = ClockKinds.FixedDate, Length = 1, FixedMonth = 3, FixedDay = 1 };
        AssertFieldError(ClockComputation.Validate(fixedRule with { FixedMonth = 13 }, MaxLength, false, null), "fixed month 13", "fixedMonth");
        AssertFieldError(ClockComputation.Validate(fixedRule with { FixedMonth = 2, FixedDay = 31 }, MaxLength, false, null), "31 February", "fixedDay", "fixedMonth");
        AssertFieldError(ClockComputation.Validate(fixedRule with { FixedMonth = null, FixedDay = null }, MaxLength, false, null), "fixed date missing", "fixedMonth", "fixedDay");
    }

    [Fact] // PEN-01-AC10: a capped template without cap_days (or with zero) is refused naming cap days
    public void PEN01_AC10_GivenCappedWithoutCapDays_WhenValidated_ThenCapDaysFieldError()
    {
        var capped = Valid with { Kind = ClockKinds.Capped };
        AssertFieldError(ClockComputation.Validate(capped with { CapDays = null }, MaxLength, false, null), "capped without cap_days", "capDays");
        AssertFieldError(ClockComputation.Validate(capped with { CapDays = 0 }, MaxLength, false, null), "capped with cap_days 0", "capDays");
    }

    [Theory] // PEN-01-AC10: a regulated template without a citation is refused naming citation
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void PEN01_AC10_GivenRegulatedWithoutCitation_WhenValidated_ThenCitationFieldError(string? citation)
    {
        AssertFieldError(ClockComputation.Validate(Valid, MaxLength, regulated: true, citation: citation), "regulated without citation", "citation");
        Assert.Empty(ClockComputation.Validate(Valid, MaxLength, regulated: false, citation: citation)); // control: not regulated
    }
}
