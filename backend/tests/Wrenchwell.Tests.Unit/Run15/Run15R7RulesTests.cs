using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run15;

/// <summary>
/// Run 15 R7 (QA, red first): the R7 rules pushed down to the unit layer. (1) The review due date is a pure function of the SHIPPED clock data
/// (food.review_7wd: working_days, value 7, start day not counted, end day included, no roll; PD27 data labelled unverified) and the site
/// calendar (ClockComputation.ComputeDue; FDA-36-AC1: Monday to Saturday with 2027-07-05 closed, found Monday 2027-06-28 = due Wednesday
/// 2027-07-07). (2) The review loader accepts the calibration subject kind and the calibration_approved event (PackClockReviewItems.CheckReviews;
/// P7, P19, O4) and the boolean key complete_by_record (O5; a non-boolean is a problem at its path). (3) The failure-order classification
/// (spec 4.5 (a); QA contract: a public static IsFailureOrder(string? source, string? closeoutLevel) on a class of Wrenchwell.Modules.Work or
/// Work.Contracts; found by name so the project compiles today). Fixed dates; synthetic data only.
/// </summary>
public sealed class Run15R7RulesTests
{
    private static string FoodFile()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Wrenchwell.sln"))) return Path.Combine(dir.FullName, "src", "Wrenchwell.Packs.Content", "food", "food.pack.json");
        throw new InvalidOperationException("Wrenchwell.sln not found above the test binaries");
    }

    private static JsonObject ClockItem(string code)
    {
        var root = (JsonNode.Parse(File.ReadAllText(FoodFile())) as JsonObject)!;
        var items = root["content"]?["clock_templates"] as JsonArray ?? [];
        var hit = items.OfType<JsonObject>().FirstOrDefault(i => (string?)i["code"] == code);
        Assert.True(hit is not null, $"FDA-36 / PD27 (spec 3.1): the food file ships clock_templates item {code}: {string.Join(", ", items.OfType<JsonObject>().Select(i => (string?)i["code"]))}");
        return hit!;
    }

    /// <summary>The rule a clock item describes (the loader's reading: working_days kind for a working_days unit; start_day_counts default false, end_inclusive default true, roll default none).</summary>
    private static ClockRule RuleOf(JsonObject item)
    {
        var unit = (string?)item["unit"] ?? ClockUnits.Days;
        return new ClockRule(unit == ClockUnits.WorkingDays ? ClockKinds.WorkingDays : ClockKinds.Duration, unit, (int)item["value"]!, null, ClockCapAnchors.Start, null, null, 0,
            (bool?)item["start_day_counts"] ?? false, (bool?)item["end_inclusive"] ?? true, (string?)item["roll"] ?? ClockRolls.None);
    }

    private static readonly Guid Site = Guid.Parse("0195f000-0000-7000-8000-000000000071");

    private static CalendarView MondayToSaturday(params DateOnly[] closed) => new(Site, "America/Chicago", Guid.Empty, null,
        [.. new[] { 1, 2, 3, 4, 5, 6 }.Select(d => new WorkingPeriod(d, "06:00", "18:00"))],
        [.. closed.Select(c => new CalendarExceptionView(Guid.CreateVersion7(), c, "closed", null, null, false, "QA closed day", "current", null, DateTimeOffset.UnixEpoch))]);

    [Fact] // FDA-36-AC1 / PD27: the shipped food.review_7wd clock is working_days 7, start day not counted, end day included, no roll; found Monday 2027-06-28 at a Monday-Saturday site with 2027-07-05 closed is due Wednesday 2027-07-07
    public void FDA36_AC1_GivenShippedClockAndSiteCalendar_WhenComputed_ThenSevenWorkingDays()
    {
        var item = ClockItem("food.review_7wd");
        Assert.Equal("working_days", (string?)item["unit"]);
        Assert.Equal(7, (int?)item["value"]);
        var due = ClockComputation.ComputeDue(RuleOf(item), new DateOnly(2027, 6, 28), MondayToSaturday(new DateOnly(2027, 7, 5)));
        Assert.Equal(new DateOnly(2027, 7, 7), due.Due);
        Assert.False(due.CalendarAssumed);
    }

    public static TheoryData<string, string, string?> WorkingDayCases() => new()
    {
        { "2027-06-28", "2027-07-06", null },          // Monday start, no closed day: Tue 29 .. Sat 3 (5), Mon 5 (6), Tue 6 (7)
        { "2027-07-03", "2027-07-13", "2027-07-05" },  // Saturday start (not counted), Sunday and the closed Monday skipped: Tue 6 .. Sat 10 (5), Mon 12 (6), Tue 13 (7)
        { "2027-07-04", "2027-07-13", "2027-07-05" },  // Sunday start: the same count as the Saturday start
    };

    [Theory] // FDA-36-AC1 (boundary table, PEN-01 style): the shipped clock over the Monday-Saturday calendar; the start day never counts, a closed Monday is skipped
    [MemberData(nameof(WorkingDayCases))]
    public void FDA36_AC1_GivenStartDays_WhenComputed_ThenWorkingDaysCounted(string start, string expected, string? closed)
    {
        var item = ClockItem("food.review_7wd");
        var cal = closed is null ? MondayToSaturday() : MondayToSaturday(DateOnly.Parse(closed, System.Globalization.CultureInfo.InvariantCulture));
        var startDay = DateOnly.Parse(start, System.Globalization.CultureInfo.InvariantCulture);
        var due = ClockComputation.ComputeDue(RuleOf(item), startDay, cal).Due;
        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), due);
    }

    [Fact] // FDA-36 / PD27 / RC5: both review clocks ship as data labelled unverified; the 7-working-day clock cites the rule in its citation property only
    public void PD27_GivenReviewClocks_ThenUnverifiedAndCited()
    {
        var seven = ClockItem("food.review_7wd");
        Assert.Equal("unverified", (string?)seven["counting_status"]);
        Assert.Contains("117.165", (string?)seven["citation"] ?? string.Empty, StringComparison.Ordinal);
        Assert.True((bool?)seven["regulated"] == true, "the review clock is regulated");
        var cal = ClockItem("food.review_calibration");
        Assert.Equal("unverified", (string?)cal["counting_status"]);
    }

    [Fact] // FDA-36 / PD27: the shipped review clock items pass the clock validator (regulated with their hard maximum, citation and effective date)
    public void PD27_GivenReviewClocks_WhenValidated_ThenNoProblem()
    {
        var json = new JsonArray(ClockItem("food.review_7wd").DeepClone(), ClockItem("food.review_calibration").DeepClone()).ToJsonString();
        var problems = PackClockReviewItems.CheckClocks("food.pack.json", "content.clock_templates", JsonDocument.Parse(json).RootElement.Clone()).ToList();
        Assert.True(problems.Count == 0, "the review clocks validate: " + string.Join("; ", problems.Select(p => $"{p.Path}: {p.Message}")));
    }

    private static JsonElement Reviews(string extra) => JsonDocument.Parse($$"""
        [ { "code": "qa.review_calibration", "name": "QA calibration review", "clock_template_code": "qa.review_calibration", "subject_kinds": ["calibration_record"],
            "create_on_event_code": "calibration_approved", "assignee_role_template": "food_record_reviewer"{{extra}} } ]
        """).RootElement.Clone();

    [Fact] // FDA-36 / P7 / P19 / O4: a review template naming the calibration_record subject kind and the calibration_approved event validates
    public void FDA36_GivenCalibrationSubjectAndEvent_WhenReviewValidated_ThenNoProblem()
    {
        var problems = PackClockReviewItems.CheckReviews("qa.pack.json", "content.review_task_templates", Reviews(string.Empty)).ToList();
        Assert.True(problems.Count == 0, "calibration_record and calibration_approved are accepted: " + string.Join("; ", problems.Select(p => $"{p.Path}: {p.Message}")));
        Assert.Contains("calibration_record", ReviewSubjectKinds.All);
        Assert.True(ClockEventCodes.AuditEventOf.TryGetValue("calibration_approved", out var action) && action == "inventory.calibration.approved", "calibration_approved maps to inventory.calibration.approved");
    }

    [Fact] // FDA-36 / O5: complete_by_record true is accepted; a non-boolean complete_by_record is a problem at its path
    public void FDA36_O5_GivenCompleteByRecord_WhenValidated_ThenBooleanOnly()
    {
        var ok = PackClockReviewItems.CheckReviews("qa.pack.json", "content.review_task_templates", Reviews(", \"complete_by_record\": true")).ToList();
        Assert.DoesNotContain(ok, p => p.Path.EndsWith(".complete_by_record", StringComparison.Ordinal));
        var bad = PackClockReviewItems.CheckReviews("qa.pack.json", "content.review_task_templates", Reviews(", \"complete_by_record\": \"yes\"")).ToList();
        Assert.Contains(bad, p => p.Path.EndsWith(".complete_by_record", StringComparison.Ordinal));
    }

    private static MethodInfo? FailureRule()
    {
        foreach (var asm in new[] { typeof(ClockComputation).Assembly, typeof(PackClockReviewItems).Assembly })
        {
            foreach (var t in asm.GetTypes())
            {
                var m = t.GetMethod("IsFailureOrder", BindingFlags.Public | BindingFlags.Static, [typeof(string), typeof(string)]);
                if (m is not null && m.ReturnType == typeof(bool)) return m;
            }
        }

        return null;
    }

    public static TheoryData<string?, string?, bool> FailureCases() => new()
    {
        { "failed_step", "routine", true },
        { "follow_up", "routine", true },
        { "calibration", "routine", true },
        { "manual", "breakdown", true },
        { "manual", "routine", false },
        { "pm", "routine", false },
        { "request", "safety_critical", false },
        { null, null, false },
    };

    [Theory] // FDA-35 / spec 4.5 (a) / O3: a FAILURE order is one whose source is failed_step, follow_up or calibration, or whose closeout level is breakdown; nothing else
    [MemberData(nameof(FailureCases))]
    public void FDA35_GivenOrderSourceAndLevel_WhenClassified_ThenFailureOnlyForFailureSources(string? source, string? level, bool expected)
    {
        var m = FailureRule();
        Assert.True(m is not null, "spec 4.5 (a): a public static bool IsFailureOrder(string? source, string? closeoutLevel) exists in Modules.Work or Work.Contracts");
        Assert.Equal(expected, (bool)m!.Invoke(null, [source, level])!);
    }
}
