using Wrenchwell.Modules.Assets.Contracts;

namespace Wrenchwell.Tests.Unit.Healthcare;

/// <summary>
/// Run 13b R1 review fix item FX3 (QA, red first; orchestrator review of 07d172fe): ClassPackConfigRules.ExpectedFlags documents "empty when
/// absent or malformed" and ClassPackConfig.Parse answers null for a pack_config that is not an object; neither may throw on a malformed or
/// non-object value (a stored class row read by a report or the asset save must not fail the read). Pins (green now) are marked.
/// </summary>
public sealed class ClassPackConfigMalformedTests
{
    [Fact] // red now: JsonDocument.Parse throws on malformed text
    public void ExpectedFlags_GivenMalformedJson_ThenEmpty() => Assert.Empty(ClassPackConfigRules.ExpectedFlags("{not json"));

    [Fact] // pin: a JSON array (not an object) is empty
    public void ExpectedFlags_GivenArray_ThenEmpty() => Assert.Empty(ClassPackConfigRules.ExpectedFlags("[1,2]"));

    [Fact] // red now (checklist whitespace-only): IsNullOrEmpty lets whitespace through and JsonDocument.Parse throws
    public void ExpectedFlags_GivenWhitespace_ThenEmpty() => Assert.Empty(ClassPackConfigRules.ExpectedFlags("   "));

    [Fact] // pin: a well-formed config still answers its flag codes (strings only)
    public void ExpectedFlags_GivenWellFormed_ThenCodes() =>
        Assert.Equal(new[] { "healthcare.life_safety" },ClassPackConfigRules.ExpectedFlags("""{"expected_flags": ["healthcare.life_safety", 3]}"""));

    [Fact] // red now: JsonNode.Parse throws on malformed text
    public void Parse_GivenMalformedJson_ThenNull() => Assert.Null(ClassPackConfig.Parse("{not json"));

    [Fact] // pin: a JSON array (not an object) is null
    public void Parse_GivenArray_ThenNull() => Assert.Null(ClassPackConfig.Parse("[1,2]"));
}
