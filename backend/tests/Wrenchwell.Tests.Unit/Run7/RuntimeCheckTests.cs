using Wrenchwell.Hosting;

namespace Wrenchwell.Tests.Unit.Run7;

/// <summary>
/// Run 7 fix round 3 FR-R7-5 (QA qa24, red first: this file does NOT compile until the Developer adds Wrenchwell.Hosting.RuntimeCheck with
/// static RuntimeStatus Evaluate(Version running, Version minimum)). Minimum 10.0.15. Seam: the status is read from the result's text
/// (an enum's name "Ok"/"Warn", or a record whose ToString names its status), so either shape passes; FixR4UnitTests holds the reflection
/// twin that runs today.
/// </summary>
public sealed class RuntimeCheckTests
{
    private static readonly Version Minimum = new(10, 0, 15);

    private static string Text(Version running)
    {
        RuntimeStatus s = RuntimeCheck.Evaluate(running, Minimum);
        return s.ToString() ?? string.Empty;
    }

    [Fact] // FR-R7-5: 10.0.14 -> Warn
    public void FR_R7_5_RuntimeCheck_Given10_0_14_ThenWarn() => Assert.Contains("Warn", Text(new Version(10, 0, 14)), StringComparison.Ordinal);

    [Theory] // FR-R7-5: 10.0.15, 10.1.0, 11.0.0 -> Ok (and not Warn)
    [InlineData(10, 0, 15)]
    [InlineData(10, 1, 0)]
    [InlineData(11, 0, 0)]
    public void FR_R7_5_RuntimeCheck_GivenAtOrAboveMinimum_ThenOk(int major, int minor, int build)
    {
        var t = Text(new Version(major, minor, build));
        Assert.Contains("Ok", t, StringComparison.Ordinal);
        Assert.DoesNotContain("Warn", t, StringComparison.Ordinal);
    }
}
