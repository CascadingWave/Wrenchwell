using System.Collections;
using System.Reflection;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Tests.Unit.Healthcare;

/// <summary>
/// Run 13b R3 (QA, red first; Functional Spec Healthcare R3 sections 2.3, 4.1, 4.3; HCF-30, HCF-44; F1517): the two pure rules of the round,
/// reached by reflection so the test compiles before they exist (a missing member fails with a message, never a build error).
/// CONTRACT U1: public static ClassPackConfigRules.EvaluateValueChecks(string? packConfigJson, IReadOnlyDictionary&lt;string, string?&gt;
/// attributes, IReadOnlyCollection&lt;string&gt; liveFlagCodes, IReadOnlyDictionary&lt;string, IReadOnlyCollection&lt;string&gt;&gt; ruleSets)
/// returns a list of findings with properties Code, Label, Attribute, Value, FlagCodes (the live flags of when_flags_any that matched) and
/// Offer. A finding is derived when the attribute's value is in the named rule set (case-insensitive on the value code) and at least one of
/// when_flags_any is live; nothing otherwise; a malformed, empty or missing config, a missing rule set or a blank value gives no finding and
/// never throws. Pure: no database, no clock.
/// CONTRACT U2: public static ChecklistReadingRules.NoteMissing(bool noteRequiredOnRange, bool outOfRange, string? note) in
/// Wrenchwell.Modules.Work.Contracts is true exactly when the step requires a note on range, the reading is outside its limit, and the note is
/// null, empty or whitespace (the recorder then answers 422 note_required_on_range).
/// </summary>
public sealed class ValueCheckRulesTests
{
    private const string Config = """
        {"protected_fields": ["flag:hcf_door_corridor", "flag:hcf_door_flammable_room"],
         "value_checks": [{"code": "prohibited_hardware", "attribute": "door_hardware_type", "rule_set": "hcf.door.prohibited_hardware",
                           "when_flags_any": ["hcf_door_corridor", "hcf_door_flammable_room"], "finding_label": "Prohibited hardware recorded",
                           "offer": "create_work_order"}]}
        """;

    private static readonly IReadOnlyDictionary<string, IReadOnlyCollection<string>> Sets =
        new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal) { ["hcf.door.prohibited_hardware"] = ["roller_latch"] };

    private static IReadOnlyDictionary<string, string?> Attrs(string? hardware) => new Dictionary<string, string?>(StringComparer.Ordinal) { ["door_hardware_type"] = hardware };

    private static MethodInfo Method(Type type, string name, int parameters)
    {
        var m = type.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(x => x.Name == name && x.GetParameters().Length == parameters);
        Assert.True(m is not null, $"{type.Name}.{name} with {parameters} parameters exists (CONTRACT)");
        return m!;
    }

    private static List<object> Evaluate(string? config, string? hardware, string[] flags, IReadOnlyDictionary<string, IReadOnlyCollection<string>>? sets = null)
    {
        var m = Method(typeof(ClassPackConfigRules), "EvaluateValueChecks", 4);
        var result = m.Invoke(null, [config, Attrs(hardware), (IReadOnlyCollection<string>)flags, sets ?? Sets]);
        Assert.True(result is IEnumerable, "EvaluateValueChecks returns a list");
        return [.. ((IEnumerable)result!).Cast<object>()];
    }

    private static string? P(object finding, string name) => finding.GetType().GetProperty(name)?.GetValue(finding) switch
    {
        null => null,
        string s => s,
        IEnumerable e => string.Join(",", e.Cast<object>()),
        var o => o.ToString(),
    };

    [Fact] // HCF-30-AC1: a corridor door with roller_latch gives one finding: code, label, attribute, value, the matched flag and the work order offer
    public void CorridorRollerLatch_GivesTheFinding()
    {
        var f = Assert.Single(Evaluate(Config, "roller_latch", ["hcf_door_corridor"]));
        Assert.Equal("prohibited_hardware", P(f, "Code"));
        Assert.Equal("Prohibited hardware recorded", P(f, "Label"));
        Assert.Equal("door_hardware_type", P(f, "Attribute"));
        Assert.Equal("roller_latch", P(f, "Value"));
        Assert.Equal("hcf_door_corridor", P(f, "FlagCodes"));
        Assert.Equal("create_work_order", P(f, "Offer"));
    }

    [Fact] // spec 4.1: the comparison is case-insensitive on the value code; both flags live are both named
    public void UpperCaseValueAndBothFlags_GivesOneFindingNamingBoth()
    {
        var f = Assert.Single(Evaluate(Config, "ROLLER_LATCH", ["hcf_door_flammable_room", "hcf_door_corridor"]));
        Assert.Contains("hcf_door_corridor", P(f, "FlagCodes"), StringComparison.Ordinal);
        Assert.Contains("hcf_door_flammable_room", P(f, "FlagCodes"), StringComparison.Ordinal);
    }

    [Fact] // HCF-30-AC2: an unflagged door with roller_latch gives none
    public void NoFlag_GivesNone() => Assert.Empty(Evaluate(Config, "roller_latch", []));

    [Fact] // HCF-30-AC2: a flagged door with a value outside the set gives none; another flag (not in when_flags_any) gives none
    public void OtherValueOrOtherFlag_GivesNone()
    {
        Assert.Empty(Evaluate(Config, "lever_handle", ["hcf_door_corridor"]));
        Assert.Empty(Evaluate(Config, "roller_latch", ["healthcare.life_safety"]));
    }

    [Fact] // HCF-30-AC2: the licensee's widened set (lever_handle added) is read as given
    public void WidenedSet_GivesTheFinding()
    {
        var sets = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal) { ["hcf.door.prohibited_hardware"] = ["roller_latch", "lever_handle"] };
        Assert.Equal("lever_handle", P(Assert.Single(Evaluate(Config, "lever_handle", ["hcf_door_corridor"], sets)), "Value"));
    }

    [Theory] // boundaries: a blank, whitespace or missing value gives none (never throws)
    [InlineData((string?)null)]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankValue_GivesNone(string? value) => Assert.Empty(Evaluate(Config, value, ["hcf_door_corridor"]));

    [Theory] // malformed, empty, array or value_checks-free config gives none and never throws (the R1 FX3 rule for stored class rows)
    [InlineData((string?)null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{not json")]
    [InlineData("[1,2]")]
    [InlineData("""{"protected_fields": ["class"]}""")]
    [InlineData("""{"value_checks": "not a list"}""")]
    public void MalformedConfig_GivesNone(string? config) => Assert.Empty(Evaluate(config, "roller_latch", ["hcf_door_corridor"]));

    [Fact] // a rule set the organization does not hold gives none (no default set in code)
    public void MissingRuleSet_GivesNone() => Assert.Empty(Evaluate(Config, "roller_latch", ["hcf_door_corridor"], new Dictionary<string, IReadOnlyCollection<string>>()));

    private static bool NoteMissing(bool required, bool outOfRange, string? note)
    {
        var type = typeof(ChecklistOnFail).Assembly.GetType("Wrenchwell.Modules.Work.Contracts.ChecklistReadingRules");
        Assert.True(type is not null, "Wrenchwell.Modules.Work.Contracts.ChecklistReadingRules exists (CONTRACT U2)");
        return (bool)Method(type!, "NoteMissing", 3).Invoke(null, [required, outOfRange, note])!;
    }

    [Theory] // HCF-44-AC1, AC3: the note is required only when the step asks for it AND the reading is outside its limit; empty and whitespace count as missing
    [InlineData(true, true, null, true)]
    [InlineData(true, true, "", true)]
    [InlineData(true, true, "   ", true)]
    [InlineData(true, true, "door left open during delivery", false)]
    [InlineData(true, false, null, false)]
    [InlineData(false, true, null, false)]
    [InlineData(false, false, "", false)]
    public void NoteMissing_Table(bool required, bool outOfRange, string? note, bool missing) => Assert.Equal(missing, NoteMissing(required, outOfRange, note));
}
