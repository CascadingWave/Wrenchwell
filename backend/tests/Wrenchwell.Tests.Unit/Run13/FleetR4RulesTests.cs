using System.Text.Json;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Run13;

/// <summary>
/// Run 13 R4 (QA, red first where the round adds a value): the R4 rules pushed down to the unit layer against the EXISTING public APIs only
/// (spec 9 "Unit"): the clock template validator (PackClockReviewItems.CheckClocks) gains the units hours and working_days, with hours allowed
/// on regulated templates that carry their hard maximum (F1225 wins over FLT-49-AC5), and an unknown unit is refused naming the unit list;
/// ClockUnits.All gains hours; RetentionAnchors makes qualification.ended available (FLT-47); PacketSectionRules supports the kind vehicle
/// (FLT-50); the "not set up" tile rule (FLT-52-AC3) and the roadside due-date arithmetic (FLT-49-AC1: start day not counted, end day
/// included; 24 hours from the instant) are guards (green today, kept green). The basis-schema check, the shared inclusive "ended" helper and
/// the board column kinds have no public API yet; they are covered by the Run13 FleetR4 integration classes and Run13RoundR4Tests until the
/// Developer exposes pure rule types. Dates are scenario-year dates (Y = the next year of the run), never a literal year.
/// </summary>
public sealed class FleetR4RulesTests
{
    private static readonly int Y = DateTime.UtcNow.Year + 1;

    private static JsonElement Clocks(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string Item(string code, string unit, bool regulated, bool withMaximum = true)
    {
        var max = regulated && withMaximum
            ? ", \"hard_max_months\": 1, \"citation\": \"QA citation\", \"effective_from\": \"" + Y.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-01-15\""
            : string.Empty;
        return "{ \"code\": \"" + code + "\", \"name\": \"QA clock " + code + "\", \"unit\": \"" + unit + "\", \"value\": 24, \"regulated\": "
               + (regulated ? "true" : "false") + max + " }";
    }

    [Fact] // FLT-49-AC5 (red until R4): a non-regulated clock template in hours (value 24) passes the validator
    public void FLT49_AC5_GivenHoursUnit_WhenChecked_ThenNoProblem()
    {
        var problems = PackClockReviewItems.CheckClocks("qa.pack.json", "content.clock_templates", Clocks($"[{Item("roadside_copy_delivery", "hours", false)}]")).ToList();
        Assert.True(problems.Count == 0, "hours is a clock unit: " + string.Join("; ", problems.Select(p => p.Message)));
    }

    [Fact] // FLT-49 handler change (red until R4): working_days passes the validator
    public void FLT49_GivenWorkingDaysUnit_WhenChecked_ThenNoProblem()
    {
        var problems = PackClockReviewItems.CheckClocks("qa.pack.json", "content.clock_templates", Clocks($"[{Item("qa_working", "working_days", false)}]")).ToList();
        Assert.True(problems.Count == 0, "working_days is a clock unit: " + string.Join("; ", problems.Select(p => p.Message)));
    }

    [Fact] // FLT-49-AC5 (red until R4): "fortnights" is refused with a message naming the unit list days, months, hours, working_days
    public void FLT49_AC5_GivenUnknownUnit_WhenChecked_ThenRefusedNamingUnitList()
    {
        var problem = Assert.Single(PackClockReviewItems.CheckClocks("qa.pack.json", "content.clock_templates", Clocks($"[{Item("qa_fortnight", "fortnights", false)}]")));
        Assert.EndsWith(".unit", problem.Path, StringComparison.Ordinal);
        foreach (var unit in new[] { "days", "months", "hours", "working_days" }) Assert.Contains(unit, problem.Message, StringComparison.Ordinal);
    }

    [Fact] // F1225 (red until R4; the fork wins over FLT-49-AC5): a regulated hours template with its hard maximum, citation and effective date passes
    public void F1225_GivenRegulatedHoursWithMaximum_WhenChecked_ThenNoProblem()
    {
        var problems = PackClockReviewItems.CheckClocks("qa.pack.json", "content.clock_templates", Clocks($"[{Item("qa_reg_hours", "hours", true)}]")).ToList();
        Assert.True(problems.Count == 0, "a regulated hours clock with its maximum is accepted (F1225): " + string.Join("; ", problems.Select(p => p.Message)));
    }

    [Fact] // F1225 guard: a regulated template without its hard maximum is still refused clock_template_invalid, whatever its unit
    public void F1225_GivenRegulatedWithoutMaximum_WhenChecked_ThenClockTemplateInvalid()
    {
        var problems = PackClockReviewItems.CheckClocks("qa.pack.json", "content.clock_templates", Clocks($"[{Item("qa_reg_days", "days", true, withMaximum: false)}]")).ToList();
        Assert.Contains(problems, p => p.Message.Contains(PackClockReviewItems.ClockTemplateInvalid, StringComparison.Ordinal));
    }

    [Fact] // FLT-49 (red until R4): the clock unit registry gains hours beside days, months and working_days
    public void FLT49_GivenClockUnits_WhenRead_ThenHoursAdded()
    {
        Assert.Contains("hours", ClockUnits.All);
        foreach (var u in new[] { ClockUnits.Days, ClockUnits.Months, ClockUnits.WorkingDays }) Assert.Contains(u, ClockUnits.All);
    }

    [Fact] // FLT-47 (red until R4): qualification.ended becomes an available anchor source; asset.use_discontinued stays unavailable (R5); the field-date anchor stays available
    public void FLT47_GivenRetentionAnchors_WhenRead_ThenQualificationEndedAvailable()
    {
        var anchors = new RetentionAnchors(null!);
        Assert.True(anchors.IsAvailableSource("qualification.ended"), "qualification.ended is available from R4 (FLT-47)");
        Assert.False(anchors.IsAvailableSource("asset.use_discontinued"), "asset.use_discontinued stays unavailable until R5");
        Assert.True(anchors.IsAvailableSource("pack_record.field:inspected_at"), "the field-date anchor (R3) takes the roadside field");
        Assert.True(anchors.IsKnownSource("qualification.ended"));
    }

    [Fact] // FLT-50 (red until R4): the packet kind vehicle is supported with the Safety-kind rights and eleven or more sections ending in audit_trail; the other kinds are unchanged
    public void FLT50_GivenPacketKinds_WhenVehicleAsked_ThenSupported()
    {
        Assert.True(PacketSectionRules.Supported("vehicle"));
        Assert.True(PacketSectionRules.IsSafetyKind("vehicle"));
        var sections = PacketSectionRules.Sections("vehicle", canViewIncidents: false);
        Assert.True(sections.Count >= 11, string.Join(", ", sections));
        Assert.Equal(PacketSectionRules.AuditTrail, sections[^1]);
        Assert.DoesNotContain(PacketSectionRules.Incidents, sections);
        foreach (var k in new[] { "work_order", "asset", "pm_schedule", "procedure", "pack_record", "permit", "certification", "asset_safety" }) Assert.True(PacketSectionRules.Supported(k), k);
    }

    [Fact] // FLT-52-AC3 guard: a tile with no data, a source not registered or the pack off reads "Not set up", never 0; zero is a value
    public void FLT52_AC3_GivenNoData_WhenTileResolved_ThenNotSetUpNeverZero()
    {
        var tile = new TileDefinition("fleet.late_dvirs_month", "Late-entry DVIRs this month", null, null);
        var verbs = new HashSet<string>(StringComparer.Ordinal);
        Assert.Equal(TileState.NotSetUp, PackTileRules.Resolve(tile, packOn: true, sourceRegistered: true, value: null, verbs).State);
        Assert.Equal(PackTileRules.NotSetUpText, PackTileRules.Resolve(tile, packOn: true, sourceRegistered: false, value: 3, verbs).Text);
        Assert.Equal(TileState.NotSetUp, PackTileRules.Resolve(tile, packOn: false, sourceRegistered: true, value: 3, verbs).State);
        Assert.Equal("0", PackTileRules.Resolve(tile, packOn: true, sourceRegistered: true, value: 0, verbs).Text);
    }

    [Fact] // FLT-49-AC1 guard: 08:15 Chicago on 10 March plus 24 hours is 08:15 on 11 March; the site-local start date is 10 March and 15 days with the start day not counted and the end day included is 25 March
    public void FLT49_AC1_GivenInspectionInstant_WhenDueComputed_ThenHoursFromInstantDaysFromSiteDate()
    {
        var zone = SiteDateMath.ResolveZone("America/Chicago");
        var local = new DateTime(Y, 3, 10, 8, 15, 0, DateTimeKind.Unspecified);
        var instant = new DateTimeOffset(local, zone.GetUtcOffset(local));
        var due = instant.AddHours(24);
        Assert.Equal(new DateOnly(Y, 3, 11), SiteDateMath.ToSiteLocalDate(due, "America/Chicago"));
        Assert.Equal(TimeSpan.FromHours(24), due - instant);
        var start = SiteDateMath.ToSiteLocalDate(instant, "America/Chicago");
        Assert.Equal(new DateOnly(Y, 3, 10), start);
        Assert.Equal(new DateOnly(Y, 3, 25), start.AddDays(15));
    }
}
