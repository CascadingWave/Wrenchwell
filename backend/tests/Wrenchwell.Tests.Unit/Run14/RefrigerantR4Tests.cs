using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run14;

/// <summary>
/// Run 14 R4 (QA H17, red first): the pure pieces of Pack C round R4 (REF-36, 37, 38, 40, 45, 46; Functional Spec Refrigerant R4 sections
/// 2.1, 3.6, 4.2, 4.7, 4.8, 11; RR16, RR17). Types that do not exist yet are found BY NAME in Wrenchwell.Modules.Refrigerant, .Work or
/// .Scheduling, so the file compiles against the R3 head. Fixed calendar dates; decimal and DateOnly only. QA seams (each lives here once; the
/// Developer builds to them or raises them at Gate 4):
/// V1. Outcome: a public static method Decide on a type named ExceedanceOutcome with parameters (DateOnly? anchor, string? nextRunState,
///     bool additionAfterAnchor, string? personOutcome, int presumedMonths, DateOnly asOf) answering the state (string or enum: open, verified,
///     confirmed, presumed_repaired, failed; compared ignoring case and underscores); and a public static Anchor(string anchorKind, DateOnly?
///     earliestFollowupPass, DateOnly? latestRepair) answering DateOnly?.
/// V2. Restatement table (spec 4.2): a public static Decide on a type whose name contains ExceedanceRestatement with (string oldState, string
///     newState, bool sameDate, bool recordExists, bool recordedExtensionOrPause) answering AddendumOnly, ProposeMove, FlagForReview,
///     FlagNotApplicable, Candidate or None (string or enum, compared ignoring case and underscores). F1398 (QA H18): the job never moves a
///     clock itself (corrected_by stays NOT NULL, a correction is always a person's act): case (a) answers ProposeMove (flag, task, the
///     proposed start kept for the person's start_record_move decision), not the earlier MoveClocks.
/// V3. Source ref (H3): a public static SourceRef(Guid applianceId, Guid rootRunId) on a Refrigerant type whose name starts with Exceedance.
/// V4. Overdue slot (spec 4.7): a public static Slot(DateOnly dueLocalDate, string siteTzId, DateTimeOffset now, int repeatHours) on a type whose
///     name contains OverdueClock: n = floor(hours since the end of the due day in the zone / repeat hours); null or negative before then.
/// V5. Cap and variant arithmetic are ClockComputation.ComputeDue (REUSE) over the SHIPPED content: ref84.extension_cap_components (capped,
///     length from the second input, cap from the start) and the new variants key [{code industrial_process_shutdown, value, cap_days?}].
/// </summary>
public sealed class RefrigerantR4Tests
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

    private static JsonObject Variant(string code)
    {
        var v = (Clock(code)["variants"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(x => (string?)x["code"] == "industrial_process_shutdown");
        Assert.True(v is not null, $"spec 2.1 / REF-40: {code} ships variants [{{code: industrial_process_shutdown, ...}}]");
        return v!;
    }

    private static ClockRule Rule(JsonObject i, int? length = null, int? capDays = null) =>
        new((string?)i["kind"] ?? ClockKinds.Duration, (string?)i["unit"] ?? ClockUnits.Days, length ?? Int(i, "value") ?? 0, capDays ?? Int(i, "cap_days"),
            (string?)i["cap_anchor"] ?? ClockCapAnchors.Start, Int(i, "fixed_month"), Int(i, "fixed_day"), Int(i, "fixed_year_offset") ?? 0,
            i["start_day_counts"] is JsonValue s && s.GetValue<bool>(), i["end_inclusive"] is not JsonValue e || e.GetValue<bool>(), (string?)i["roll"] ?? ClockRolls.None,
            Int(i, "cap_months"), (string?)i["length_anchor"]);

    private static DateOnly D(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ================================================================================================ reflection helpers

    private static readonly string[] Assemblies = ["Wrenchwell.Modules.Refrigerant", "Wrenchwell.Modules.Work", "Wrenchwell.Modules.Scheduling", "Wrenchwell.Hosting"];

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
    });

    private static MethodInfo Static(Func<Type, bool> type, string method, int arity, string what)
    {
        var m = AllTypes().Where(type).SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static)).FirstOrDefault(x => x.Name == method && x.GetParameters().Length == arity);
        Assert.True(m is not null, what);
        return m!;
    }

    private static string Norm(object? v) => (v?.ToString() ?? "null").Replace("_", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

    // ================================================================================================ V1 outcome (REF-45)

    private static MethodInfo OutcomeDecide() => Static(t => t.Name == "ExceedanceOutcome", "Decide", 6, "V1: ExceedanceOutcome.Decide(anchor, nextRunState, additionAfterAnchor, personOutcome, presumedMonths, asOf) exists");

    private static int PresumedMonths(string rule)
    {
        var text = Content()["ruleSets"]?.ToJsonString() ?? string.Empty;
        var set = (Content()["ruleSets"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(s => ((string?)s["name"] ?? string.Empty).Contains(rule, StringComparison.Ordinal) && ((string?)s["name"] ?? string.Empty).EndsWith(".outcome", StringComparison.Ordinal));
        Assert.True(set is not null, $"spec 2.1: ruleSets carry refrigerant.rule.{rule}.outcome (content): {text.Length} chars of ruleSets");
        var v = (set!["values"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(x => (string?)x["key"] == "presumed_months");
        Assert.True(v is not null, $"the outcome set of {rule} names presumed_months");
        return (int)v!["value"]!;
    }

    private static string Outcome(DateOnly? anchor, string? next, bool addition, string? person, DateOnly asOf, int? months = null) =>
        Norm(OutcomeDecide().Invoke(null, [anchor, next, addition, person, months ?? PresumedMonths("84_106"), asOf]));

    [Theory] // REF-45-AC1 / AC3 / AC5 / spec 3.6: the five states and the precedence failed > confirmed > presumed_repaired > verified > open (presumed months from content)
    [InlineData(null, null, false, null, "2028-01-10", "open")]
    [InlineData("2027-01-10", null, false, null, "2028-01-09", "verified")]
    [InlineData("2027-01-10", null, false, null, "2028-01-10", "presumedrepaired")]
    [InlineData("2027-01-10", null, true, null, "2028-01-10", "verified")]
    [InlineData("2027-01-10", "does_not_exceed", false, null, "2027-02-16", "confirmed")]
    [InlineData("2027-01-10", "exceeds", false, null, "2027-02-16", "failed")]
    [InlineData("2027-01-10", "does_not_exceed", false, "failed", "2027-04-03", "failed")]
    [InlineData("2027-01-10", null, true, "presumed_by_inspection", "2027-04-03", "presumedrepaired")]
    [InlineData("2027-01-10", "does_not_exceed", false, "presumed_by_inspection", "2027-04-03", "confirmed")]
    public void REF45_GivenInputs_WhenDecided_ThenStateByPrecedence(string? anchor, string? next, bool addition, string? person, string asOf, string expected) =>
        Assert.Equal(expected, Outcome(anchor is null ? null : D(anchor), next, addition, person, D(asOf)));

    [Fact] // REF-45-AC6: the leap-day anchor 29 Feb 2028 plus 12 calendar months clamps to 28 Feb 2029 (AddMonths): verified on 27 Feb, presumed_repaired on 28 Feb
    public void REF45_AC6_GivenLeapDayAnchor_WhenTwelveMonths_ThenMonthEndClamp()
    {
        Assert.Equal("verified", Outcome(D("2028-02-29"), null, false, null, D("2029-02-27")));
        Assert.Equal("presumedrepaired", Outcome(D("2028-02-29"), null, false, null, D("2029-02-28")));
    }

    [Fact] // REF-45-AC4 / spec 2.1: the 84 set anchors at the earliest follow-up pass, the 82 set at the latest repair date (content anchor), and presumed_months is content for both sets
    public void REF45_AC4_GivenAnchorKinds_WhenAnchored_ThenContentAnchor()
    {
        var anchor = Static(t => t.Name == "ExceedanceOutcome", "Anchor", 3, "V1: ExceedanceOutcome.Anchor(anchorKind, earliestFollowupPass, latestRepair) exists");
        Assert.Equal(D("2027-01-10"), anchor.Invoke(null, ["followup_pass", D("2027-01-10"), D("2027-01-05")]));
        Assert.Equal(D("2027-01-05"), anchor.Invoke(null, ["repair_date", D("2027-01-10"), D("2027-01-05")]));
        Assert.Null(anchor.Invoke(null, ["followup_pass", null, D("2027-01-05")]));
        Assert.True(PresumedMonths("84_106") > 0 && PresumedMonths("82_157") > 0, "presumed months shipped for both sets");
        Assert.Contains("repair_date", Content()["ruleSets"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("followup_pass", Content()["ruleSets"]!.ToJsonString(), StringComparison.Ordinal);
    }

    // ================================================================================================ V2 restatement table (REF-36)

    [Theory] // REF-36 / spec 4.2: every row of the restatement decision table
    [InlineData("exceeds", "exceeds", true, true, false, "addendumonly")]
    [InlineData("exceeds", "exceeds", false, true, false, "proposemove")] // F1398: a task for a person, never an automatic move
    [InlineData("exceeds", "exceeds", false, true, true, "flagforreview")]
    [InlineData("exceeds", "does_not_exceed", false, true, false, "flagnotapplicable")]
    [InlineData("exceeds", "unknown", true, true, false, "flagnotapplicable")]
    [InlineData("exceeds", "needs_review", true, true, true, "flagnotapplicable")]
    [InlineData("exceeds", "not_required", true, true, false, "flagnotapplicable")]
    [InlineData("does_not_exceed", "exceeds", false, false, false, "candidate")]
    [InlineData("none", "exceeds", false, false, false, "candidate")]
    [InlineData("does_not_exceed", "exceeds", false, true, false, "none")]
    public void REF36_GivenRestatementRow_WhenDecided_ThenAction(string oldState, string newState, bool sameDate, bool exists, bool held, string expected)
    {
        var m = Static(t => t.Name.Contains("ExceedanceRestatement", StringComparison.Ordinal), "Decide", 5,
            "V2: a static Decide(oldState, newState, sameDate, recordExists, recordedExtensionOrPause) on the ExceedanceRestatement type exists");
        Assert.Equal(expected, Norm(m.Invoke(null, [oldState, newState, sameDate, exists, held])));
    }

    // ================================================================================================ V3 source ref (REF-38)

    [Fact] // REF-38 / H3: the key is exceedance:<appliance id>:<root run id> (lowercase D format), deterministic
    public void REF38_GivenApplianceAndRoot_WhenKeyed_ThenSourceRefFormat()
    {
        var m = Static(t => t.Name.StartsWith("Exceedance", StringComparison.Ordinal), "SourceRef", 2, "V3: a static SourceRef(applianceId, rootRunId) on an Exceedance* type exists");
        var a = Guid.Parse("0190a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b");
        var r = Guid.Parse("0190a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a6c");
        Assert.Equal($"exceedance:{a:D}:{r:D}", m.Invoke(null, [a, r]));
        Assert.Equal(m.Invoke(null, [a, r]), m.Invoke(null, [a, r]));
        Assert.True(((string)m.Invoke(null, [a, r])!).Length <= 200, "fits a text key");
    }

    // ================================================================================================ V4 overdue slot (REF-37)

    [Theory] // REF-37-AC3: due 31 Mar (America/Chicago), repeat 24 h: 1 Apr 00:30 -> 0, 1 Apr 12:00 -> 0, 2 Apr 01:00 -> 1; repeat 12 h: 2 Apr 13:00 -> 3; 31 Mar 23:00 -> not yet
    [InlineData("2027-04-01T00:30:00-05:00", 24, 0L)]
    [InlineData("2027-04-01T12:00:00-05:00", 24, 0L)]
    [InlineData("2027-04-02T01:00:00-05:00", 24, 1L)]
    [InlineData("2027-04-02T13:00:00-05:00", 12, 3L)]
    [InlineData("2027-03-31T23:00:00-05:00", 24, -1L)]
    public void REF37_AC3_GivenNow_WhenSlotComputed_ThenFloorOfRepeat(string now, int hours, long expected)
    {
        var m = Static(t => t.Name.Contains("OverdueClock", StringComparison.Ordinal), "Slot", 4, "V4: a static Slot(dueLocalDate, siteTzId, now, repeatHours) on the OverdueClock type exists");
        var v = m.Invoke(null, [D("2027-03-31"), "America/Chicago", DateTimeOffset.Parse(now, CultureInfo.InvariantCulture), hours]);
        var n = v is null ? -1L : Convert.ToInt64(v, CultureInfo.InvariantCulture);
        Assert.Equal(expected, n < 0 ? -1L : n);
    }

    // ================================================================================================ V5 cap and variant arithmetic (REF-40, REF-46)

    [Theory] // REF-46-AC1 / AC4 / spec 4.8: the cap clock over the shipped content: length from the second input, cap from the start, the lesser wins; the shutdown variant cap_days from content
    [InlineData(false, "2027-05-20", "2027-06-19", false)]
    [InlineData(false, "2027-05-18", "2027-06-17", false)]
    [InlineData(true, "2027-11-10", "2027-11-26", true)]
    public void REF46_GivenSecondInput_WhenCapComputed_ThenLesserWins(bool shutdown, string second, string due, bool capWon)
    {
        var item = Clock("ref84.extension_cap_components");
        var cap = shutdown ? Int(Variant("ref84.extension_cap_components"), "cap_days") : Int(item, "cap_days");
        Assert.True(cap is > 0, "the cap days are shipped content");
        var r = ClockComputation.ComputeDue(Rule(item, capDays: cap), D("2027-03-01"), null, D(second));
        Assert.Equal([D(due), shutdown ? D("2027-11-26") : D("2027-08-28")], new[] { r.Due, r.Cap!.Value });
        Assert.Equal(capWon, r.CapWon);
    }

    [Fact] // REF-46-AC5: another condition carries no cap: the cap clock is only the components condition's (the content names it on the cap item only)
    public void REF46_AC5_GivenContent_WhenRead_ThenOnlyComponentsCapped()
    {
        Assert.Equal("capped", (string?)Clock("ref84.extension_cap_components")["kind"]);
        Assert.NotEqual("capped", (string?)Clock("ref84.repair")["kind"]);
        Assert.Contains("components_unavailable", (Content()["config_lists"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(l => (string?)l["code"] == "refrigerant_extension_conditions")?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
    }

    [Theory] // REF-40-AC1 / AC2 / AC4: the repair clock from 1 Mar: no variant 31 Mar; the shutdown variant (content value equal to variant_length) 29 Jun; with 92 kept pause days 29 Sep
    [InlineData(false, 0, "2027-03-31")]
    [InlineData(true, 0, "2027-06-29")]
    [InlineData(true, 92, "2027-09-29")]
    public void REF40_GivenVariantAndPauses_WhenDueComputed_ThenVariantLengthPlusPauses(bool shutdown, int paused, string due)
    {
        var item = Clock("ref84.repair");
        var length = shutdown ? Int(Variant("ref84.repair"), "value") : Int(item, "value");
        Assert.Equal(Int(item, "variant_length"), Int(Variant("ref84.repair"), "value"));
        var r = ClockComputation.ComputeDue(Rule(item, length), D("2027-03-01"), null);
        Assert.Equal(D(due), r.Due.AddDays(paused));
    }

    [Fact] // REF-46-AC6 / spec 2.1: the estimate notice is a 30-day content clock from the change date (1 Jun -> 1 Jul) and the informational windows are named in the content optional list
    public void REF46_AC6_GivenEstimateNotice_WhenComputed_ThenFromChangeDate()
    {
        var r = ClockComputation.ComputeDue(Rule(Clock("ref84.estimate_notice")), D("2027-06-01"), null);
        Assert.Equal(D("2027-07-01"), r.Due);
        Assert.Matches("\"optional\"\\s*:\\s*\\[[^\\]]*ref84\\.extension_request", Content().ToJsonString());
    }
}
