using System.Globalization;
using System.Text.Json;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Tests.Unit.Run4;

/// <summary>
/// Run 4 R2, the PM due-date rules <see cref="PmCalendar"/> (PMS-02 AC1/AC2/AC3/AC5, PMS-03 AC1/AC6, PMS-07 AC1/AC2/AC6, PMS-15 AC1-AC5;
/// Functional Spec PM v1 5.1, 5.4, 14 E1-E4, E14). Pure: no clock, no database.
/// The due table lives in a DATA FILE (Run4/Data/pm_due_cases.json, copied to the output): one Theory reads every row, so changing a row
/// changes the expectation with no code change. Every row is ALSO re-checked by <see cref="Oracle"/>, a second calculation written here
/// with plain System.DateOnly arithmetic (not SiteDateMath), so a wrong table row fails on its own and never certifies a wrong engine.
/// Readings of the contract doc comments (QA, stated; the Developer rules at Gate 4 if they differ):
/// R1. For a season-deferred row the table does not assert <see cref="PmDue.TargetDue"/> (raw or season-adjusted is not fixed by the
///     contract); it asserts EffectiveDue and SeasonDeferred.
/// R2. When the hard maximum wins, FiredBy is not asserted (which triggers "fired" on a hard-max day is not fixed by the contract; the cycle
///     row's trigger_kind hard_max is R3).
/// R3. Preview feeds each due back as the next state with LastDue = LastCompletion = the effective due (the doc: "assuming each cycle
///     completes on its effective due date"); preview rows avoid hard-max-won and deferred cycles, where that feed-back is ambiguous.
/// R4. Field keys of Validate* are matched loosely (normalised, contains) because the contract fixes only "seasonMonths".
/// R3-deferred (generation worker): PMS-02 AC6 missed cycles, PMS-07 AC1-AC3 as real cycles and orders, PMS-15 AC1 "no cycle generated"
/// and the deferral record - tested here as the pure rule; the order/cycle parts are R3 (see TODO notes at each test).
/// Red until PmCalendar is built (its members throw NotImplementedException).
/// </summary>
public sealed class PmCalendarTests
{
    private const int MaxIntervalCount = 3650; // the rule-data value scheduling.pm max_interval_count (spec 11); passed in, never read here

    private static readonly Lazy<Dictionary<string, JsonElement>> Cases = new(() =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Run4", "Data", "pm_due_cases.json");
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

    private static DateOnly D(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly? Date(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? D(v.GetString()!) : null;

    private static int? Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    private static List<int>? Ints(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => x.GetInt32()).ToList() : null;

    private static CalendarTrigger TriggerOf(JsonElement t) => new(
        t.GetProperty("intervalN").GetInt32(), t.GetProperty("intervalUnit").GetString()!, t.GetProperty("mode").GetString()!, Date(t, "anchorDate"),
        Int(t, "anchorDayOfMonth"), Ints(t, "weekdays"), Int(t, "nthWeekday"), Int(t, "nthWeekdayDay"), Int(t, "windowMinDays"), Int(t, "windowMaxDays"));

    private static PmDueRule RuleOf(JsonElement c)
    {
        var triggers = c.GetProperty("triggers").EnumerateArray().Select(TriggerOf).ToList();
        HardMaximum? max = c.TryGetProperty("hardMax", out var h) && h.ValueKind == JsonValueKind.Object
            ? new HardMaximum(h.GetProperty("value").GetInt32(), h.GetProperty("unit").GetString()!)
            : null;
        return new PmDueRule(triggers, max, Ints(c, "season"));
    }

    private static PmAnchorState StateOf(JsonElement c)
    {
        var s = c.GetProperty("state");
        return new PmAnchorState(Date(s, "activation")!.Value, Date(s, "lastDue"), Date(s, "lastCompletion"));
    }

    private static void AssertDue(string label, JsonElement expected, PmDue actual)
    {
        Assert.True(Date(expected, "effectiveDue") == actual.EffectiveDue, $"{label}: effective due {Date(expected, "effectiveDue")} expected, got {actual.EffectiveDue}");
        Assert.True(Date(expected, "latestAllowed") == actual.LatestAllowed, $"{label}: latest allowed {Date(expected, "latestAllowed")} expected, got {actual.LatestAllowed}");
        Assert.True(expected.GetProperty("hardMaxWon").GetBoolean() == actual.HardMaxWon, $"{label}: HardMaxWon");
        if (expected.TryGetProperty("targetDue", out _))
            Assert.True(Date(expected, "targetDue") == actual.TargetDue, $"{label}: target due {Date(expected, "targetDue")} expected, got {actual.TargetDue}");
        if (Ints(expected, "firedBy") is { } fired)
            Assert.True(fired.SequenceEqual(actual.FiredBy.OrderBy(i => i)), $"{label}: FiredBy [{string.Join(",", fired)}] expected, got [{string.Join(",", actual.FiredBy)}]");
        if (expected.TryGetProperty("seasonDeferred", out var sd))
            Assert.True(sd.GetBoolean() == actual.SeasonDeferred, $"{label}: SeasonDeferred");
    }

    // ============================================================================ the table (PMS-02, PMS-03, PMS-07, PMS-15)

    [Theory] // PMS-02-AC1/AC2/AC3, PMS-03-AC1, PMS-07-AC1/AC2/AC6, PMS-15-AC1/AC2, E1-E3/E14: every row's computed due equals the table (Next for count null, Preview for count n)
    [MemberData(nameof(CaseIds))]
    public void PMS02_Table_GivenRuleAndState_WhenComputed_ThenEqualsTheTableRow(string id)
    {
        var c = Cases.Value[id];
        var rule = RuleOf(c);
        var state = StateOf(c);
        var expected = c.GetProperty("expected").EnumerateArray().ToList();
        var count = Int(c, "count");

        if (count is null)
        {
            Assert.Single(expected);
            AssertDue(id, expected[0], PmCalendar.Next(rule, state));
            return;
        }

        var preview = PmCalendar.Preview(rule, state, count.Value);
        Assert.Equal(count.Value, preview.Count);
        for (var i = 0; i < count.Value; i++) AssertDue($"{id}[{i}]", expected[i], preview[i]);
    }

    [Theory] // second calculation: an independent oracle (System.DateOnly, no SiteDateMath) agrees with every table row, so the table itself is right
    [MemberData(nameof(CaseIds))]
    public void PMS02_Table_GivenTableRow_WhenRecomputedBySecondCalculation_ThenOracleAgrees(string id)
    {
        var c = Cases.Value[id];
        var rule = RuleOf(c);
        var state = StateOf(c);
        var expected = c.GetProperty("expected").EnumerateArray().ToList();
        var n = Int(c, "count") ?? 1;

        Assert.Equal(n, expected.Count);
        for (var i = 0; i < n; i++)
        {
            var due = Oracle.Next(rule, state);
            AssertDue($"{id}[{i}] (oracle)", expected[i], due);
            state = state with { LastDue = due.EffectiveDue, LastCompletion = due.EffectiveDue };
        }
    }

    // ============================================================================ PMS-02 AC1 preview count, AC3 DST wall time

    [Fact] // PMS-02-AC1 ("Next 6 due dates"): Preview returns exactly the requested count, strictly increasing effective dues
    public void PMS02_AC1_GivenMonthlyFixed_WhenPreviewSix_ThenSixStrictlyIncreasingDues()
    {
        var rule = new PmDueRule([new CalendarTrigger(1, PmIntervalUnits.Months, PmCalendarModes.Fixed, D("2027-01-31"))], null, null);

        var dues = PmCalendar.Preview(rule, new PmAnchorState(D("2027-02-01"), null, null), 6);

        Assert.Equal(6, dues.Count);
        Assert.Equal(new[] { D("2027-02-28"), D("2027-03-31"), D("2027-04-30"), D("2027-05-31"), D("2027-06-30"), D("2027-07-31") }, dues.Select(d => d.EffectiveDue).ToArray());
        for (var i = 1; i < dues.Count; i++) Assert.True(dues[i].EffectiveDue > dues[i - 1].EffectiveDue);
    }

    [Fact] // PMS-02-AC3 / E1: the weekly due on the spring-forward Sunday stays that date, and a start scheduled 08:00 local stays 08:00 local (offset -05:00 after the change, -06:00 the week before)
    public void PMS02_AC3_GivenWeeklyFixedOnDstDay_WhenComputed_ThenDateUnshiftedAndWallTimeKept()
    {
        var rule = new PmDueRule([new CalendarTrigger(1, PmIntervalUnits.Weeks, PmCalendarModes.Fixed, D("2027-03-07"))], null, null);

        var due = PmCalendar.Next(rule, new PmAnchorState(D("2027-03-01"), D("2027-03-07"), null));

        Assert.Equal(D("2027-03-14"), due.EffectiveDue);
        var start = SiteDateMath.ResolveLocalTime(due.EffectiveDue, new TimeOnly(8, 0), "America/Chicago");
        var weekBefore = SiteDateMath.ResolveLocalTime(D("2027-03-07"), new TimeOnly(8, 0), "America/Chicago");
        // Developer fix: ResolveLocalTime returns a UTC instant (R1a contract); the zone's offset at that instant is what changes across DST
        var chicago = SiteDateMath.ResolveZone("America/Chicago");
        Assert.Equal(TimeSpan.FromHours(-5), chicago.GetUtcOffset(start));
        Assert.Equal(TimeSpan.FromHours(-6), chicago.GetUtcOffset(weekBefore));
        Assert.Equal(new DateTimeOffset(2027, 3, 14, 13, 0, 0, TimeSpan.Zero), start.ToUniversalTime());
        Assert.Equal(D("2027-03-14"), SiteDateMath.ToSiteLocalDate(start, "America/Chicago"));
        // R3 TODO (PMS-02-AC3 order part): the generated order's scheduled start reads 08:00 local on 14 Mar.
    }

    // ============================================================================ PMS-15 AC3 boundary is the site-local date

    [Fact] // PMS-15-AC3: Pacific/Auckland, 00:30 on 1 Oct 2027 local is 30 Sep 11:30 UTC; the in-window test uses the LOCAL date: a daily due that day is out of April-September and deferred to 1 Apr 2028
    public void PMS15_AC3_GivenAucklandDueJustAfterLocalMidnight_WhenSeasonApplied_ThenLocalDateDecides()
    {
        var instant = new DateTimeOffset(2027, 9, 30, 11, 30, 0, TimeSpan.Zero);
        var local = SiteDateMath.ToSiteLocalDate(instant, "Pacific/Auckland");
        Assert.Equal(D("2027-10-01"), local);
        Assert.Equal(D("2027-09-30"), DateOnly.FromDateTime(instant.UtcDateTime)); // control: the UTC date would be in window

        var rule = new PmDueRule([new CalendarTrigger(1, PmIntervalUnits.Days, PmCalendarModes.Fixed, local)], null, [4, 5, 6, 7, 8, 9]);
        var due = PmCalendar.Next(rule, new PmAnchorState(local, null, null));

        Assert.True(due.SeasonDeferred);
        Assert.Equal(D("2028-04-01"), due.EffectiveDue);
        // R3 TODO (PMS-15-AC1/AC3 generation part): no cycle row is generated for the out-of-window date and the deferral is recorded.
    }

    // ============================================================================ PMS-03 latest allowed

    [Fact] // PMS-03-AC1: latest allowed = last completion + maximum (10 Mar 2026 + 12 months = 10 Mar 2027); without a completion it counts from activation; without a maximum it is null
    public void PMS03_AC1_GivenHardMaximum_WhenLatestAllowed_ThenFromCompletionElseActivation()
    {
        var max = new HardMaximum(12, PmIntervalUnits.Months);

        Assert.Equal(D("2027-03-10"), PmCalendar.LatestAllowed(max, new PmAnchorState(D("2025-01-01"), D("2026-03-01"), D("2026-03-10"))));
        Assert.Equal(D("2028-01-01"), PmCalendar.LatestAllowed(max, new PmAnchorState(D("2027-01-01"), null, null)));
        Assert.Equal(D("2027-03-01"), PmCalendar.LatestAllowed(new HardMaximum(2, PmIntervalUnits.Weeks), new PmAnchorState(D("2027-01-01"), null, D("2027-02-15"))));
        Assert.Equal(D("2029-02-28"), PmCalendar.LatestAllowed(new HardMaximum(1, PmIntervalUnits.Years), new PmAnchorState(D("2027-01-01"), null, D("2028-02-29"))));
        Assert.Null(PmCalendar.LatestAllowed(null, new PmAnchorState(D("2027-01-01"), null, D("2027-02-15"))));
    }

    [Fact] // PMS-03-AC1: across 24 successive monthly cycles of a regulated PM the effective due is never later than the latest allowed (rules-as-data suite: cannot drift past the maximum)
    public void PMS03_AC1_GivenRegulatedPreview_WhenManyCycles_ThenEffectiveNeverAfterLatestAllowed()
    {
        var rule = new PmDueRule([new CalendarTrigger(1, PmIntervalUnits.Months, PmCalendarModes.Fixed, D("2027-01-31"))], new HardMaximum(1, PmIntervalUnits.Months), null);

        var dues = PmCalendar.Preview(rule, new PmAnchorState(D("2027-02-15"), null, null), 24);

        Assert.Equal(24, dues.Count);
        Assert.All(dues, d => Assert.True(d.LatestAllowed is { } l && d.EffectiveDue <= l, $"effective {d.EffectiveDue} after latest allowed {d.LatestAllowed}"));
        Assert.All(dues, d => Assert.Equal(d.HardMaxWon ? d.LatestAllowed!.Value : d.TargetDue, d.EffectiveDue)); // effective = the earlier of target and latest allowed
    }

    // ============================================================================ impossible rule

    [Fact] // 5.1: a fixed trigger without an anchor cannot be computed: PmRuleException naming the anchor field
    public void PMS02_AC5_GivenFixedWithoutAnchor_WhenNext_ThenPmRuleExceptionOnAnchor()
    {
        var rule = new PmDueRule([new CalendarTrigger(1, PmIntervalUnits.Months, PmCalendarModes.Fixed, null)], null, null);

        var ex = Assert.Throws<PmRuleException>(() => PmCalendar.Next(rule, new PmAnchorState(D("2027-01-01"), null, null)));

        Assert.Contains("anchor", ex.Field, StringComparison.OrdinalIgnoreCase);
    }

    // ============================================================================ PMS-02 AC5 trigger validation

    private static string Norm(string key) => key.Replace("_", string.Empty, StringComparison.Ordinal).Replace(".", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    private static void AssertFieldError(IReadOnlyDictionary<string, string> errors, string label, params string[] fragments)
    {
        Assert.True(errors.Count > 0, $"{label}: expected a field error");
        Assert.True(errors.Keys.Any(k => fragments.Any(f => Norm(k).Contains(Norm(f), StringComparison.Ordinal))),
            $"{label}: expected a field error on {string.Join(" or ", fragments)}, got {string.Join(", ", errors.Keys)}");
        Assert.All(errors.Values, v => Assert.False(string.IsNullOrWhiteSpace(v)));
    }

    public static TheoryData<string, CalendarTrigger, string[]> InvalidTriggers => new()
    {
        { "interval zero", new CalendarTrigger(0, PmIntervalUnits.Months, PmCalendarModes.Fixed, new DateOnly(2027, 1, 31)), ["interval"] },
        { "interval negative", new CalendarTrigger(-1, PmIntervalUnits.Days, PmCalendarModes.Floating, null), ["interval"] },
        { "interval above the maximum count", new CalendarTrigger(MaxIntervalCount + 1, PmIntervalUnits.Days, PmCalendarModes.Floating, null), ["interval"] },
        { "unknown unit", new CalendarTrigger(2, "fortnights", PmCalendarModes.Floating, null), ["unit"] },
        { "unknown mode", new CalendarTrigger(1, PmIntervalUnits.Months, "sometimes", new DateOnly(2027, 1, 31)), ["mode"] },
        { "fixed without anchor", new CalendarTrigger(1, PmIntervalUnits.Months, PmCalendarModes.Fixed, null), ["anchor"] },
        { "weekday pattern with no weekday", new CalendarTrigger(1, PmIntervalUnits.Weeks, PmCalendarModes.Fixed, new DateOnly(2027, 3, 1), Weekdays: []), ["weekday"] },
        { "weekday 7", new CalendarTrigger(1, PmIntervalUnits.Weeks, PmCalendarModes.Fixed, new DateOnly(2027, 3, 1), Weekdays: [7]), ["weekday"] },
        { "weekday negative", new CalendarTrigger(1, PmIntervalUnits.Weeks, PmCalendarModes.Fixed, new DateOnly(2027, 3, 1), Weekdays: [-1]), ["weekday"] },
        { "nth 5", new CalendarTrigger(1, PmIntervalUnits.Months, PmCalendarModes.Fixed, new DateOnly(2027, 1, 1), NthWeekday: 5, NthWeekdayDay: 2), ["nth"] },
        { "nth 0", new CalendarTrigger(1, PmIntervalUnits.Months, PmCalendarModes.Fixed, new DateOnly(2027, 1, 1), NthWeekday: 0, NthWeekdayDay: 2), ["nth"] },
        { "nth without a weekday", new CalendarTrigger(1, PmIntervalUnits.Months, PmCalendarModes.Fixed, new DateOnly(2027, 1, 1), NthWeekday: 2), ["nth", "weekday"] },
        { "nth weekday day 7", new CalendarTrigger(1, PmIntervalUnits.Months, PmCalendarModes.Fixed, new DateOnly(2027, 1, 1), NthWeekday: 2, NthWeekdayDay: 7), ["nth", "weekday"] },
        { "window min above max", new CalendarTrigger(30, PmIntervalUnits.Days, PmCalendarModes.Floating, null, WindowMinDays: 40, WindowMaxDays: 35), ["window"] },
        { "window min negative", new CalendarTrigger(30, PmIntervalUnits.Days, PmCalendarModes.Floating, null, WindowMinDays: -1, WindowMaxDays: 35), ["window"] },
        { "window max negative", new CalendarTrigger(30, PmIntervalUnits.Days, PmCalendarModes.Floating, null, WindowMaxDays: -5), ["window"] },
    };

    [Theory] // PMS-02-AC5: interval zero, negative, above max_interval_count, unknown unit or mode, fixed without anchor, weekday pattern with no or a bad weekday, nth out of range or without its weekday, window min > max or negative: each a field error
    [MemberData(nameof(InvalidTriggers))]
    public void PMS02_AC5_GivenInvalidTrigger_WhenValidated_ThenFieldError(string label, CalendarTrigger trigger, string[] fields)
    {
        AssertFieldError(PmCalendar.Validate(trigger, MaxIntervalCount), label, fields);
    }

    public static TheoryData<string, CalendarTrigger> ValidTriggers => new()
    {
        { "monthly fixed 31 Jan", new CalendarTrigger(1, PmIntervalUnits.Months, PmCalendarModes.Fixed, new DateOnly(2027, 1, 31), AnchorDayOfMonth: 31) },
        { "floating 30 days with window", new CalendarTrigger(30, PmIntervalUnits.Days, PmCalendarModes.Floating, null, WindowMinDays: 25, WindowMaxDays: 35) },
        { "interval at the maximum count", new CalendarTrigger(MaxIntervalCount, PmIntervalUnits.Days, PmCalendarModes.Floating, null) },
        { "weekly Tuesday and Thursday", new CalendarTrigger(1, PmIntervalUnits.Weeks, PmCalendarModes.Fixed, new DateOnly(2027, 3, 1), Weekdays: [2, 4]) },
        { "weekdays 0 and 6", new CalendarTrigger(1, PmIntervalUnits.Weeks, PmCalendarModes.Fixed, new DateOnly(2027, 3, 1), Weekdays: [0, 6]) },
        { "2nd Tuesday", new CalendarTrigger(1, PmIntervalUnits.Months, PmCalendarModes.Fixed, new DateOnly(2027, 1, 1), NthWeekday: 2, NthWeekdayDay: 2) },
        { "last Friday", new CalendarTrigger(1, PmIntervalUnits.Months, PmCalendarModes.Fixed, new DateOnly(2027, 1, 1), NthWeekday: -1, NthWeekdayDay: 5) },
        { "4th Sunday", new CalendarTrigger(3, PmIntervalUnits.Months, PmCalendarModes.Fixed, new DateOnly(2027, 1, 1), NthWeekday: 4, NthWeekdayDay: 0) },
        { "annual", new CalendarTrigger(1, PmIntervalUnits.Years, PmCalendarModes.Fixed, new DateOnly(2028, 2, 29)) },
        { "window min equals max, both zero", new CalendarTrigger(1, PmIntervalUnits.Days, PmCalendarModes.Floating, null, WindowMinDays: 0, WindowMaxDays: 0) },
    };

    [Theory] // PMS-02-AC5 control: valid triggers (boundaries included: interval = max count, weekdays 0 and 6, nth -1 and 4, window 0..0) have no field error
    [MemberData(nameof(ValidTriggers))]
    public void PMS02_AC5_GivenValidTrigger_WhenValidated_ThenNoError(string label, CalendarTrigger trigger)
    {
        var errors = PmCalendar.Validate(trigger, MaxIntervalCount);

        Assert.True(errors.Count == 0, $"{label}: unexpected errors {string.Join("; ", errors.Select(e => e.Key + "=" + e.Value))}");
    }

    // ============================================================================ PMS-03 AC6 hard maximum validation

    public static TheoryData<string, int?, string?> InvalidHardMax => new()
    {
        { "zero", 0, PmIntervalUnits.Months },
        { "negative", -12, PmIntervalUnits.Months },
        { "above the maximum count", MaxIntervalCount + 1, PmIntervalUnits.Days },
        { "unknown unit", 12, "fortnights" },
        { "value without unit", 12, null },
        { "unit without value", null, PmIntervalUnits.Months },
    };

    [Theory] // PMS-03-AC6: a maximum of zero or negative, above max_interval_count, an unknown unit, or one half missing is a field error
    [MemberData(nameof(InvalidHardMax))]
    public void PMS03_AC6_GivenInvalidHardMax_WhenValidated_ThenFieldError(string label, int? value, string? unit)
    {
        AssertFieldError(PmCalendar.ValidateHardMax(value, unit, MaxIntervalCount), label, "hardMax", "value", "unit");
    }

    [Theory] // PMS-03-AC6 control: 12 months, 1 year, 365 days, 52 weeks and max_interval_count days are valid
    [InlineData(12, PmIntervalUnits.Months)]
    [InlineData(1, PmIntervalUnits.Years)]
    [InlineData(365, PmIntervalUnits.Days)]
    [InlineData(52, PmIntervalUnits.Weeks)]
    [InlineData(MaxIntervalCount, PmIntervalUnits.Days)]
    public void PMS03_AC6_GivenValidHardMax_WhenValidated_ThenNoError(int value, string unit)
    {
        Assert.Empty(PmCalendar.ValidateHardMax(value, unit, MaxIntervalCount));
    }

    // ============================================================================ PMS-15 AC5 season validation, AC4 season conflict

    public static TheoryData<string, int[]> InvalidSeasons => new()
    {
        { "no month selected", [] },
        { "month 0", [0, 4, 5] },
        { "month 13", [11, 12, 13] },
        { "duplicate month", [4, 4, 5] },
        { "negative month", [-1] },
    };

    [Theory] // PMS-15-AC5: an empty month list, a month outside 1..12, or a duplicate is refused with an error on "seasonMonths"
    [MemberData(nameof(InvalidSeasons))]
    public void PMS15_AC5_GivenInvalidSeason_WhenValidated_ThenSeasonMonthsError(string label, int[] months)
    {
        var errors = PmCalendar.ValidateSeason(months);

        Assert.True(errors.Count > 0, $"{label}: expected an error");
        Assert.Contains("seasonMonths", errors.Keys);
    }

    [Fact] // PMS-15-AC5 control: no season (null), April-September, the November-February wrap, and all twelve months are valid
    public void PMS15_AC5_GivenValidSeasons_WhenValidated_ThenNoError()
    {
        Assert.Empty(PmCalendar.ValidateSeason(null));
        Assert.Empty(PmCalendar.ValidateSeason([4, 5, 6, 7, 8, 9]));
        Assert.Empty(PmCalendar.ValidateSeason([11, 12, 1, 2]));
        Assert.Empty(PmCalendar.ValidateSeason([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]));
    }

    [Fact] // PMS-15-AC5 "a window with all twelve months is treated as no window": no due is deferred and the result equals the no-season result
    public void PMS15_AC5_GivenAllTwelveMonths_WhenComputed_ThenSameAsNoWindow()
    {
        var trigger = new CalendarTrigger(1, PmIntervalUnits.Months, PmCalendarModes.Fixed, D("2027-01-15"));
        var state = new PmAnchorState(D("2027-01-15"), D("2027-09-15"), null);

        var all = PmCalendar.Next(new PmDueRule([trigger], null, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]), state);
        var none = PmCalendar.Next(new PmDueRule([trigger], null, null), state);

        Assert.False(all.SeasonDeferred);
        Assert.Equal(none.EffectiveDue, all.EffectiveDue);
        Assert.Equal(D("2027-10-15"), all.EffectiveDue);
    }

    public static TheoryData<string, int[], int, string> SeasonConflicts => new()
    {
        // label, season, max value, max unit
        { "June-August, 6 months: last 31 Aug, next allowed 1 Jun", [6, 7, 8], 6, PmIntervalUnits.Months },
        { "March-December, 2 months: 31 Dec + 2 months = 28 Feb (shortest February) < 1 Mar", [3, 4, 5, 6, 7, 8, 9, 10, 11, 12], 2, PmIntervalUnits.Months },
        { "March-December, 59 days: 31 Dec + 59 days = 28 Feb < 1 Mar", [3, 4, 5, 6, 7, 8, 9, 10, 11, 12], 59, PmIntervalUnits.Days },
        { "November-February wrap, 6 months: 28 Feb + 6 months < 1 Nov", [11, 12, 1, 2], 6, PmIntervalUnits.Months },
        { "January only, 11 months: 31 Jan + 11 months = 31 Dec < 1 Jan", [1], 11, PmIntervalUnits.Months },
        { "April-September, 26 weeks: 30 Sep + 182 days < 1 Apr", [4, 5, 6, 7, 8, 9], 26, PmIntervalUnits.Weeks },
    };

    [Theory] // PMS-15-AC4 / PMS-03-AC6: a regulated season window that can never satisfy the hard maximum gives a non-empty message naming the conflict
    [MemberData(nameof(SeasonConflicts))]
    public void PMS15_AC4_GivenSeasonThatCannotSatisfyMaximum_WhenChecked_ThenConflictMessage(string label, int[] season, int value, string unit)
    {
        var message = PmCalendar.SeasonConflict(season, new HardMaximum(value, unit));

        Assert.False(string.IsNullOrWhiteSpace(message), $"{label}: a conflict message was expected");
    }

    public static TheoryData<string, int[]?, int?, string?> NoSeasonConflicts => new()
    {
        { "11-month season (no December), 3 months: 30 Nov + 3 months reaches 1 Jan", [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11], 3, PmIntervalUnits.Months },
        { "March-December, 3 months: 31 Dec + 3 months reaches 1 Mar", [3, 4, 5, 6, 7, 8, 9, 10, 11, 12], 3, PmIntervalUnits.Months },
        { "March-December, 61 days", [3, 4, 5, 6, 7, 8, 9, 10, 11, 12], 61, PmIntervalUnits.Days },
        { "November-February wrap, 9 months: 28 Feb + 9 months = 28 Nov", [11, 12, 1, 2], 9, PmIntervalUnits.Months },
        { "January only, 12 months", [1], 12, PmIntervalUnits.Months },
        { "April-May, 12 months: 31 May + 12 months reaches next April (PMS-15-AC4 example window; see report)", [4, 5], 12, PmIntervalUnits.Months },
        { "all twelve months, 1 month", [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12], 1, PmIntervalUnits.Months },
        { "no season", null, 1, PmIntervalUnits.Months },
        { "no maximum", [6, 7, 8], null, null },
    };

    [Theory] // PMS-15-AC4 control: a season the maximum can always bridge, no season, or no maximum has no conflict (null)
    [MemberData(nameof(NoSeasonConflicts))]
    public void PMS15_AC4_GivenSatisfiableSeason_WhenChecked_ThenNoConflict(string label, int[]? season, int? value, string? unit)
    {
        var max = value is { } v ? new HardMaximum(v, unit!) : null;

        Assert.True(PmCalendar.SeasonConflict(season, max) is null, $"{label}: no conflict expected");
    }

    // ============================================================================ the second calculation

    /// <summary>
    /// An independent reading of the PmCalendar doc comment, with System.DateOnly AddDays/AddMonths/AddYears (month-end clamp; AddYears on
    /// 29 Feb gives 28 Feb) and no SiteDateMath. Used only to re-check the table.
    /// </summary>
    private static class Oracle
    {
        private static DateOnly Add(DateOnly d, int n, string unit) => unit switch
        {
            PmIntervalUnits.Days => d.AddDays(n),
            PmIntervalUnits.Weeks => d.AddDays(7 * n),
            PmIntervalUnits.Months => d.AddMonths(n),
            PmIntervalUnits.Years => d.AddMonths(12 * n),
            _ => throw new ArgumentOutOfRangeException(nameof(unit)),
        };

        private static DateOnly Pattern(CalendarTrigger t, DateOnly occ)
        {
            if (t.Weekdays is { Count: > 0 } days)
            {
                var d = occ;
                while (!days.Contains((int)d.DayOfWeek)) d = d.AddDays(1);
                return d;
            }

            if (t.NthWeekday is { } n && t.NthWeekdayDay is { } wd)
            {
                if (n > 0)
                {
                    var first = new DateOnly(occ.Year, occ.Month, 1);
                    while ((int)first.DayOfWeek != wd) first = first.AddDays(1);
                    return first.AddDays(7 * (n - 1));
                }

                var last = new DateOnly(occ.Year, occ.Month, DateTime.DaysInMonth(occ.Year, occ.Month));
                while ((int)last.DayOfWeek != wd) last = last.AddDays(-1);
                return last;
            }

            return occ;
        }

        private static DateOnly Target(CalendarTrigger t, PmAnchorState s)
        {
            if (t.Mode == PmCalendarModes.Fixed)
            {
                for (var k = 0; ; k++)
                {
                    var p = Pattern(t, Add(t.AnchorDate!.Value, k * t.IntervalN, t.IntervalUnit));
                    if (s.LastDue is { } last ? p > last : p >= s.ActivationDate) return p;
                }
            }

            if (s.LastCompletion is { } c)
            {
                var d = Add(c, t.IntervalN, t.IntervalUnit);
                if (t.WindowMinDays is { } min && d < c.AddDays(min)) d = c.AddDays(min);
                if (t.WindowMaxDays is { } max && d > c.AddDays(max)) d = c.AddDays(max);
                return d;
            }

            return t.AnchorDate ?? Add(s.ActivationDate, t.IntervalN, t.IntervalUnit);
        }

        public static PmDue Next(PmDueRule rule, PmAnchorState s)
        {
            var targets = rule.Triggers.Select(t => Target(t, s)).ToList();
            var target = targets.Min();
            var fired = targets.Select((d, i) => (d, i)).Where(x => x.d == target).Select(x => x.i).ToList();
            var adjusted = target;
            var deferred = false;
            if (rule.SeasonMonths is { Count: > 0 } season && !season.Contains(target.Month))
            {
                var m = new DateOnly(target.Year, target.Month, 1);
                do m = m.AddMonths(1); while (!season.Contains(m.Month));
                adjusted = m;
                deferred = true;
            }

            DateOnly? latest = rule.HardMax is { } h ? Add(s.LastCompletion ?? s.ActivationDate, h.Value, h.Unit) : null;
            var won = latest is { } l && l < adjusted;
            return new PmDue(target, latest, won ? latest!.Value : adjusted, fired, won, deferred);
        }
    }
}
