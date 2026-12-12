using System.Reflection;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Tests.Unit.Run15;

/// <summary>
/// Run 15 R8 (QA, red first): the R8 rules pushed down to the unit layer. (1) Packet kind instrument (PD29, spec 3.5): a supported Safety kind whose
/// sections are, in order, instrument, calibrations, points, certificates, readings_by_instrument, impact_lists, corrective_actions, review_tasks,
/// retention, audit_trail. (2) The five Food site-file sections are appended to PacketSectionRules.SiteFileSections in order after the existing
/// list (additive: the existing twelve keep their place). (3) The retention relation calibration_record.asset is registered (spec 3.2.1).
/// (4) PackBlockKinds.OpenReviewTask = "open_review_task" is in All (spec 4.9). (5) Derived initials (FDA-47, RC7; QA contract: a public static
/// method named Initials taking one string and answering a string, on a public type of Wrenchwell.Modules.Retention or its Contracts, found by
/// name so the project compiles today): first letter of the first and the last token of the printed name, upper case; one token = one letter;
/// blank = null. Fixed vectors; synthetic names only.
/// </summary>
public sealed class Run15R8RulesTests
{
    private static readonly string[] InstrumentSections =
        ["instrument", "calibrations", "points", "certificates", "readings_by_instrument", "impact_lists", "corrective_actions", "review_tasks", "retention", "audit_trail"];

    private static readonly string[] FoodSiteSections = ["food_calibration", "food_sanitation", "food_corrective_actions", "food_lubricants", "food_reviews"];

    private static readonly string[] ExistingSiteSections =
    [
        "plan", "plan_checklists", "agency_inspections", "agency_findings", "impairments", "life_safety_tests", "door_rounds", "door_exceptions", "editions_and_waivers",
        "outside_party_reports", "retention", "holds_and_flags",
    ];

    [Fact] // FDA-52 / PD29 / spec 3.5: instrument is a supported Safety-kind packet whose sections follow the spec order and end with audit_trail
    public void FDA52_Rules_GivenInstrumentKind_WhenSectionsRead_ThenSpecOrder()
    {
        Assert.Contains("instrument", PacketSectionRules.Kinds);
        Assert.Contains("instrument", PacketSectionRules.SafetyKinds);
        Assert.True(PacketSectionRules.Supported("instrument") && PacketSectionRules.IsSafetyKind("instrument"), "instrument is supported and a Safety kind");
        var sections = Record.Exception(() => PacketSectionRules.Sections("instrument", canViewIncidents: true));
        Assert.Null(sections);
        Assert.Equal(InstrumentSections, PacketSectionRules.Sections("instrument", canViewIncidents: true));
        Assert.Contains("instrument", PacketSectionRules.UnsupportedText(), StringComparison.Ordinal);
    }

    [Fact] // FDA-52-AC2 / spec 3.5: the five Food site-file sections are appended in order after the twelve existing sections (additive closed list)
    public void FDA52_Rules_GivenSiteFileSections_WhenRead_ThenFoodSectionsAppended()
    {
        Assert.Equal([.. ExistingSiteSections, .. FoodSiteSections], PacketSectionRules.SiteFileSections);
        Assert.Equal([.. ExistingSiteSections, .. FoodSiteSections, "audit_trail"], PacketSectionRules.Sections(PacketSectionRules.SiteFile, canViewIncidents: false));
    }

    [Fact] // FDA-50 / spec 3.2.1: calibration_record.asset is a registered retention relation beside the existing four; an unknown relation is not
    public void FDA50_Rules_GivenRelations_ThenCalibrationRecordAssetRegistered()
    {
        Assert.True(RetentionAnchors.IsRegisteredRelation("calibration_record.asset"), "calibration_record.asset is registered");
        foreach (var r in new[] { "pack_record.asset", "work_order.asset", "inspection_record.asset", "inspection_instance.asset" }) Assert.True(RetentionAnchors.IsRegisteredRelation(r), r);
        Assert.False(RetentionAnchors.IsRegisteredRelation("calibration_record.vendor"));
    }

    [Fact] // FDA-57 / spec 4.9: PackBlockKinds.OpenReviewTask = "open_review_task" is appended to All (the earlier five keep their place)
    public void FDA57_Rules_GivenBlockKinds_ThenOpenReviewTaskAppended()
    {
        var type = Type.GetType("Wrenchwell.Modules.Config.Contracts.PackBlockKinds, Wrenchwell.Modules.Config.Contracts");
        Assert.True(type is not null, "PackBlockKinds is found");
        var field = type!.GetField("OpenReviewTask", BindingFlags.Public | BindingFlags.Static);
        Assert.True(field is not null, "PackBlockKinds.OpenReviewTask exists (spec 4.9)");
        Assert.Equal("open_review_task", (string?)field!.GetValue(null));
        var all = (string[])type.GetField("All", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        Assert.Equal(["open_permit", "open_regulated_clock", "pending_signature", "open_hold", "open_regulated_record", "open_review_task"], all);
    }

    private static MethodInfo? InitialsMethod() =>
        new[] { typeof(RetentionAnchors).Assembly, typeof(PacketSectionRules).Assembly }
            .SelectMany(a => { try { return a.GetTypes(); } catch (ReflectionTypeLoadException e) { return e.Types.OfType<Type>(); } })
            .Where(t => t.IsPublic)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .FirstOrDefault(m => m.Name == "Initials" && m.ReturnType == typeof(string) && m.GetParameters() is [{ ParameterType: var p }] && p == typeof(string));

    [Theory] // FDA-47-AC4 / RC7: derived initials (first letter of the first and the last token, upper case; one token one letter; blank null)
    [InlineData("Tom Becker", "TB")]
    [InlineData("Aisha Khan", "AK")]
    [InlineData("  ravi   menon ", "RM")]
    [InlineData("Anne-Marie de la Cruz", "AC")]
    [InlineData("Cher", "C")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void FDA47_Rules_GivenPrintedName_WhenInitialsDerived_ThenFirstAndLastToken(string? name, string? expected)
    {
        var m = InitialsMethod();
        Assert.True(m is not null, "RC7: a public static string Initials(string) render function exists in Retention or Retention.Contracts");
        Assert.Equal(expected, (string?)m!.Invoke(null, [name]));
    }
}
