using System.Reflection;

namespace Wrenchwell.Tests.Unit.Run16;

/// <summary>
/// Run 16 R4, FX16-13 (C6 remainder, fix-diff N1; spec R4 4 FX16-13), the two pure decisions as unit cases. Both are found BY NAME so the project
/// compiles before the round exists (a missing type or method fails the case, red):
///  - <c>Wrenchwell.Modules.Identity.CredentialCheckThrottle.IsThrottled(int limit, int wrongAttempts) : bool</c>, the throttle decision
///    CredentialCheckService.CompleteAsync uses (Run15R3Identity.cs:186 today inline): a stored limit of 0 or less means OFF (legacy data, the
///    fb5b5696 fix, pin); otherwise throttled from the limit-th wrong attempt on.
///  - <c>Wrenchwell.Modules.Rules.RuleValueFloors.ErrorFor(string setName, string key, decimal? number) : string?</c>, the rule editor floor
///    RulesService.DraftAsync applies per value: workorders.signature / signature.failure_throttle_count below 1 answers the field text
///    "Use 1 or more; to switch the lock off use the disable-count rule"; 1 and above, another key or another set answer null.
/// </summary>
public sealed class Run16R4CredentialCheckFactorTests
{
    public const string FloorText = "Use 1 or more; to switch the lock off use the disable-count rule";

    private static MethodInfo Method(string assembly, string type, string name)
    {
        var t = Assembly.Load(assembly).GetType(type);
        Assert.True(t is not null, $"{type} exists (FX16-13)");
        var m = t!.GetMethod(name, BindingFlags.Public | BindingFlags.Static);
        Assert.True(m is not null, $"{type}.{name} exists (FX16-13)");
        return m!;
    }

    private static bool IsThrottled(int limit, int wrong) =>
        (bool)Method("Wrenchwell.Modules.Identity", "Wrenchwell.Modules.Identity.CredentialCheckThrottle", "IsThrottled").Invoke(null, [limit, wrong])!;

    private static string? ErrorFor(string set, string key, decimal? number) =>
        (string?)Method("Wrenchwell.Modules.Rules", "Wrenchwell.Modules.Rules.RuleValueFloors", "ErrorFor").Invoke(null, [set, key, number]);

    [Theory] // FX16-13-AC3 (unit pin): a stored throttle count of 0 or less is OFF whatever the wrong-attempt count; 3 throttles from the third wrong attempt
    [InlineData(0, 0, false)]
    [InlineData(0, 50, false)]
    [InlineData(-1, 50, false)]
    [InlineData(3, 2, false)]
    [InlineData(3, 3, true)]
    [InlineData(1, 1, true)]
    public void FX16_13_AC3_GivenStoredLimit_WhenDecided_ThenZeroMeansOff(int limit, int wrong, bool throttled) =>
        Assert.Equal(throttled, IsThrottled(limit, wrong));

    [Theory] // FX16-13-AC3 (rule editor floor): 0 and -1 are refused with the floor text; 1 and 3 pass; another key or set is not floored here
    [InlineData("workorders.signature", "signature.failure_throttle_count", "0", true)]
    [InlineData("workorders.signature", "signature.failure_throttle_count", "-1", true)]
    [InlineData("workorders.signature", "signature.failure_throttle_count", "0.5", true)]
    [InlineData("workorders.signature", "signature.failure_throttle_count", "1", false)]
    [InlineData("workorders.signature", "signature.failure_throttle_count", "3", false)]
    [InlineData("workorders.signature", "signature.failure_disable_count", "0", false)]
    [InlineData("requests.contact", "signature.failure_throttle_count", "0", false)]
    public void FX16_13_AC3_GivenThrottleValue_WhenDrafted_ThenFlooredAtOne(string set, string key, string value, bool refused)
    {
        var error = ErrorFor(set, key, decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture));
        if (refused) Assert.Equal(FloorText, error);
        else Assert.Null(error);
    }

    [Fact] // FX16-13-AC3: a value of another kind (no number) is not this floor's business
    public void FX16_13_AC3_GivenNoNumber_WhenDrafted_ThenNoFloorError() =>
        Assert.Null(ErrorFor("workorders.signature", "signature.failure_throttle_count", null));
}
