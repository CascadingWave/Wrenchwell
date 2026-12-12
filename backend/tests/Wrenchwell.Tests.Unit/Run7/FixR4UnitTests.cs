using System.Reflection;

namespace Wrenchwell.Tests.Unit.Run7;

/// <summary>
/// Run 7 fix round 3 (QA qa24, red first), unit layer. FR-R7-5 (runtime check, warn only): the Developer adds the pure function
/// Wrenchwell.Hosting.RuntimeCheck.Evaluate(Version running, Version minimum) returning a RuntimeStatus that is Ok or Warn (with a message);
/// the minimum is 10.0.15. These tests reach the type by REFLECTION so this file compiles today (red at run time: the type is missing);
/// RuntimeCheckTests.cs holds the same cases written directly against the type (red by not compiling until it exists).
/// Seam: the status is read as an enum name, or from a Status/Level/Kind/State property of the result, or from its ToString.
/// </summary>
public sealed class FixR4UnitTests
{
    private static readonly Version Minimum = new(10, 0, 15);

    private static MethodInfo Evaluate()
    {
        var type = typeof(Wrenchwell.Hosting.OrganizationJobs).Assembly.GetType("Wrenchwell.Hosting.RuntimeCheck");
        Assert.True(type is not null, "Wrenchwell.Hosting.RuntimeCheck exists");
        var m = type!.GetMethod("Evaluate", BindingFlags.Public | BindingFlags.Static, [typeof(Version), typeof(Version)]);
        Assert.True(m is not null, "RuntimeCheck.Evaluate(Version running, Version minimum) is public static");
        return m!;
    }

    private static (string Status, object Result) Run(Version running)
    {
        var r = Evaluate().Invoke(null, [running, Minimum]);
        Assert.NotNull(r);
        if (r is Enum e) return (e.ToString(), r);
        foreach (var name in new[] { "Status", "Level", "Kind", "State" })
        {
            var p = r!.GetType().GetProperty(name);
            if (p?.GetValue(r) is { } v) return (v.ToString()!, r);
        }

        var text = r!.ToString() ?? string.Empty;
        return (text.Contains("Warn", StringComparison.Ordinal) ? "Warn" : text.Contains("Ok", StringComparison.Ordinal) ? "Ok" : text, r);
    }

    private static string? Message(object result) => result.GetType().GetProperty("Message")?.GetValue(result) as string;

    [Fact] // FR-R7-5 (red): 10.0.14 is below the minimum 10.0.15: Warn, and a message (when the result carries one) names 10.0.15
    public void FR_R7_5_GivenRuntime10_0_14_WhenEvaluated_ThenWarn()
    {
        var (status, result) = Run(new Version(10, 0, 14));
        Assert.Equal("warn", status, ignoreCase: true);
        var message = Message(result);
        if (message is not null) Assert.Contains("10.0.15", message, StringComparison.Ordinal);
    }

    [Theory] // FR-R7-5 (red): at or above the minimum is Ok (10.0.15, 10.1.0, 11.0.0)
    [InlineData(10, 0, 15)]
    [InlineData(10, 1, 0)]
    [InlineData(11, 0, 0)]
    public void FR_R7_5_GivenRuntimeAtOrAboveMinimum_WhenEvaluated_ThenOk(int major, int minor, int build)
    {
        var (status, _) = Run(new Version(major, minor, build));
        Assert.Equal("ok", status, ignoreCase: true);
    }
}
