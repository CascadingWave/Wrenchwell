using System.Reflection;
using Wrenchwell.Modules.Imports;

namespace Wrenchwell.Tests.Unit.Run7;

/// <summary>
/// Run 7 R3, ONB-R7-5 unit tests of the ONE mapping function (Gate 3: applied in one function before redaction by upload, dry run, commit,
/// redaction and the error file). Reached by reflection so this compiles before it exists: assumed a public static ImportPlan.ApplyMap with two
/// parameters, the file header (a list of strings) and the map (a string-to-string dictionary, or null), answering the effective header (a
/// sequence of strings, or an object exposing one as Header) in which each mapped source header is replaced by its template column and every
/// other header keeps its position. Red today: ApplyMap does not exist.
/// </summary>
public sealed class R3ColumnMapUnitTests
{
    private static MethodInfo ApplyMap() =>
        typeof(ImportPlan).GetMethods(BindingFlags.Public | BindingFlags.Static).SingleOrDefault(m => m.Name == "ApplyMap" && m.GetParameters().Length == 2)
        ?? throw new Xunit.Sdk.XunitException("ImportPlan.ApplyMap(header, map) does not exist yet");

    private static object? Arg(Type t, object? value)
    {
        if (value is null) return null;
        if (value is string[] list)
        {
            if (t.IsAssignableFrom(typeof(string[]))) return list;
            if (t.IsAssignableFrom(typeof(List<string>))) return list.ToList();
        }

        if (value is Dictionary<string, string> map)
        {
            if (t.IsAssignableFrom(typeof(Dictionary<string, string>))) return map;
        }

        throw new Xunit.Sdk.XunitException($"ApplyMap parameter type {t} is not a list of strings or a string dictionary");
    }

    private static string[] Invoke(string[] header, Dictionary<string, string>? map)
    {
        var m = ApplyMap();
        var p = m.GetParameters();
        var result = m.Invoke(null, [Arg(p[0].ParameterType, header), Arg(p[1].ParameterType, map)]);
        var seq = result as IEnumerable<string> ?? result?.GetType().GetProperty("Header")?.GetValue(result) as IEnumerable<string>;
        Assert.True(seq is not null, $"ApplyMap answers the effective header, got {result?.GetType().Name ?? "null"}");
        return [.. seq!];
    }

    [Fact] // ONB-R7-5 unit (red): no map (null or empty) leaves the header unchanged, position for position
    public void ONB_R7_5_Unit_GivenNoMap_WhenApplied_ThenHeaderUnchanged()
    {
        string[] header = ["external_key", "name", "parent_path"];
        Assert.Equal(header, Invoke(header, null));
        Assert.Equal(header, Invoke(header, new()));
    }

    [Fact] // ONB-R7-5 unit (red): mapped source headers become their template columns in the same positions; an unmapped header keeps its position
    public void ONB_R7_5_Unit_GivenMap_WhenApplied_ThenSourceHeadersRenamedInPlace()
    {
        string[] header = ["Site Name", "Code", "Parent", "Notes"];
        var mapped = Invoke(header, new() { ["Site Name"] = "name", ["Code"] = "external_key", ["Parent"] = "parent_path" });
        Assert.Equal(4, mapped.Length);
        Assert.Equal("name", mapped[0]);
        Assert.Equal("external_key", mapped[1]);
        Assert.Equal("parent_path", mapped[2]);
    }

    [Fact] // ONB-R7-5 unit (red): the header is trimmed before the map lookup (spec 3.1: "source header as written, trimmed")
    public void ONB_R7_5_Unit_GivenPaddedHeader_WhenApplied_ThenTrimmedBeforeLookup()
    {
        var mapped = Invoke([" Site Name ", "Code"], new() { ["Site Name"] = "name", ["Code"] = "external_key" });
        Assert.Equal("name", mapped[0].Trim());
        Assert.Equal("external_key", mapped[1].Trim());
    }

    [Fact] // control: the reflection reader itself fails on a method that is not there (proves the red above is the missing seam)
    public void Control_GivenUnknownMethod_WhenLooked_ThenNull() =>
        Assert.Null(typeof(ImportPlan).GetMethod("NoSuchMethodQaR3", BindingFlags.Public | BindingFlags.Static));
}
