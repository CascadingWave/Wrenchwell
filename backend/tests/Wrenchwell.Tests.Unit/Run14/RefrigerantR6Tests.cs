using System.Globalization;
using System.Reflection;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Tests.Unit.Run14;

/// <summary>
/// Run 14 R6 (QA H27, red first): the pure pieces of Pack C round R6 (REF-59, 60, 64, 66; Functional Spec Refrigerant R6 sections 2.5, 2.6,
/// 3.1, 4.5, 10 unit row). Types that do not exist yet are found BY NAME, so the file compiles against 3b3475a2. Fixed calendar dates. QA
/// seams (each lives here once):
/// U1. Holding rule (spec 2.5): a public static bool Holds(string status, DateOnly? endedOn, DateOnly? expiresOn, DateOnly onDate) on
///     Wrenchwell.Modules.Identity.QualificationStatus (the existing constants class): true only for valid (or expiring) with endedOn null or
///     after onDate and expiresOn null or on or after onDate.
/// U2. Closed lists (spec 1.1 item 6, F1350): PackManifestValidation.FieldKinds contains "stamp"; PackManifestValidation.PrefillSources
///     admits the pattern performer.qualification:all (a pattern entry "performer.qualification:" or the full code).
/// U3. Anchor (spec 3.1): RetentionAnchors (Wrenchwell.Modules.Retention) carries a public const string AttributePrefix = "asset.attribute:".
/// U4. Packet (spec 4.5, 8.1): PacketSectionRules.Kinds contains "appliance"; Sections("appliance", true) is the 15 spec sections then
///     audit_trail, in order; every kind's list ends with audit_trail; SafetyKinds contains appliance (visibility as the safety kinds).
/// U5. Month arithmetic (spec 3.2): SiteDateMath.AddMonths keeps calendar months with the month-end clamp (29 Feb 2028 + 36 = 28 Feb 2031).
/// </summary>
public sealed class RefrigerantR6Tests
{
    private static readonly string[] ApplianceSections =
    [
        "appliance", "revisions", "transactions", "rate_results", "restatements", "clocks", "extensions_submissions", "leaks_tests", "inspections", "plans", "ald_records",
        "certification_stamps", "retirement_disposal", "retention", "holds_and_flags", "audit_trail",
    ];

    private static DateOnly D(string s) => DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static MethodInfo Holds()
    {
        var t = typeof(Wrenchwell.Modules.Identity.QualificationService).Assembly.GetType("Wrenchwell.Modules.Identity.QualificationStatus");
        var m = t?.GetMethod("Holds", BindingFlags.Public | BindingFlags.Static, [typeof(string), typeof(DateOnly?), typeof(DateOnly?), typeof(DateOnly)]);
        Assert.True(m is not null, "U1: QualificationStatus.Holds(string, DateOnly?, DateOnly?, DateOnly) exists");
        return m!;
    }

    // ================================================================================================ U1 holding rule

    [Theory] // REF-59 / spec 2.5: the one holding rule every reader uses
    [InlineData("valid", null, null, "2027-06-10", true)]
    [InlineData("expiring", null, "2027-07-01", "2027-06-10", true)]
    [InlineData("suspended", null, null, "2027-06-10", false)]
    [InlineData("revoked", null, null, "2027-06-10", false)]
    [InlineData("expired", null, null, "2027-06-10", false)]
    [InlineData("valid", "2027-06-10", null, "2027-06-10", false)]   // ended on the day: not held
    [InlineData("valid", "2027-06-11", null, "2027-06-10", true)]    // ended after the day
    [InlineData("valid", null, "2027-06-10", "2027-06-10", true)]    // expires on the day: still held that day
    [InlineData("valid", null, "2027-06-09", "2027-06-10", false)]   // expired the day before
    public void REF59_Holds_GivenStatusAndDates_WhenEvaluated_ThenRuleTable(string status, string? ended, string? expires, string on, bool held)
    {
        var r = Holds().Invoke(null, [status, ended is null ? null : D(ended), expires is null ? null : D(expires), D(on)]);
        Assert.Equal(held, (bool)r!);
    }

    // ================================================================================================ U2 closed lists

    [Fact] // REF-60 / spec 1.1 item 6 / F1350: the layout field kind stamp is in the closed list
    public void REF60_FieldKinds_GivenClosedList_WhenRead_ThenStampKind() => Assert.Contains("stamp", List("FieldKinds"));

    [Fact] // REF-60 / spec 2.6: the prefill source performer.qualification:all (pattern entry) is in the closed list
    public void REF60_PrefillSources_GivenClosedList_WhenRead_ThenPerformerQualification() =>
        Assert.Contains(List("PrefillSources"), s => s.StartsWith("performer.qualification:", StringComparison.Ordinal));

    /// <summary>A static string[] list of the internal PackManifestValidation (read by name).</summary>
    private static string[] List(string name)
    {
        var t = typeof(PackFileOutcome).Assembly.GetTypes().FirstOrDefault(x => x.Name == "PackManifestValidation");
        var f = t?.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        Assert.True(f?.GetValue(null) is string[], $"U2: PackManifestValidation.{name} is a string[]");
        return (string[])f!.GetValue(null)!;
    }

    // ================================================================================================ U3 anchor

    [Fact] // REF-64 / spec 3.1: the anchor prefix asset.attribute: exists beside the existing anchors
    public void REF64_Anchors_GivenRetentionAnchors_WhenRead_ThenAttributePrefix()
    {
        var t = typeof(Wrenchwell.Modules.Retention.RetentionAnchors);
        var f = t.GetField("AttributePrefix", BindingFlags.Public | BindingFlags.Static);
        Assert.True(f is not null, "U3: RetentionAnchors.AttributePrefix exists");
        Assert.Equal("asset.attribute:", (string?)f!.GetValue(null));
        Assert.Equal("asset.retired", Wrenchwell.Modules.Retention.RetentionAnchors.AssetRetired); // the new anchor never replaces RetiredAt's own (F5-REF-64-1)
    }

    // ================================================================================================ U4 packet

    [Fact] // REF-66 / spec 4.5: kind appliance, its sections in the spec order ending with audit_trail, and visibility as the safety kinds
    public void REF66_Sections_GivenApplianceKind_WhenRead_ThenSpecOrder()
    {
        Assert.Contains("appliance", PacketSectionRules.Kinds);
        Assert.Contains("appliance", PacketSectionRules.SafetyKinds);
        Assert.Equal(ApplianceSections, PacketSectionRules.Sections("appliance", true).ToArray());
        Assert.Equal(ApplianceSections, PacketSectionRules.Sections("appliance", false).ToArray());
    }

    [Fact] // REF-66 / spec 4.5 (R5 data_package and R6 appliance share the Kinds list): every supported kind's section list ends with audit_trail (regression)
    public void REF66_Sections_GivenEveryKind_WhenRead_ThenAuditTrailLast()
    {
        foreach (var k in PacketSectionRules.Kinds) Assert.Equal("audit_trail", PacketSectionRules.Sections(k, true)[^1]);
    }

    // ================================================================================================ U5 months

    [Theory] // REF-64 / spec 3.2: 36 calendar months on the site-local anchor date, month-end clamp (regression, green expected)
    [InlineData("2027-05-10", "2030-05-10")]
    [InlineData("2027-03-01", "2030-03-01")]
    [InlineData("2028-02-29", "2031-02-28")]
    [InlineData("2027-01-31", "2030-01-31")]
    public void REF64_AddMonths_GivenAnchor_WhenPlus36_ThenCalendarMonths(string anchor, string end) =>
        Assert.Equal(D(end), SiteDateMath.AddMonths(D(anchor), 36));
}
