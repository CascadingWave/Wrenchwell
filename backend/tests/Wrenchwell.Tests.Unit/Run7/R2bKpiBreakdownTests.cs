using System.Text.Json.Nodes;
using Wrenchwell.Modules.Reporting;

namespace Wrenchwell.Tests.Unit.Run7;

/// <summary>
/// Run 7 R2b, CO-R7-17 L-A2 (unit, red first): a pm.compliance KpiResult's stored breakdown keeps the version list
/// (pm_kpi_definition_versions, unchanged) AND gains the additive key pm_kpi_definition_version_counts: one {version, counted, excluded}
/// object per version, so a trend point can name the cycle counts. Key and field names are the entry's (QA assumption: camel-free snake keys
/// inside the breakdown object, as the existing key).
/// </summary>
public sealed class R2bKpiBreakdownTests
{
    private const string CountsKey = "pm_kpi_definition_version_counts";

    private static KpiResult Result() => new(5m, 5m, 100m, null, new Dictionary<string, int>(), 0,
        PmVersions: new Dictionary<int, int> { [1] = 3, [2] = 2 }, PmExcluded: new Dictionary<int, int> { [2] = 1 });

    [Fact] // CO-R7-17-AC6 (L-A2): the breakdown stores counted and excluded cycles per version (RED today: versions only)
    public void CO_R7_17_AC6_GivenPmVersionsWithCounts_WhenBreakdownWritten_ThenCountsKeyPerVersion()
    {
        var b = Result().BreakdownJson()!;

        Assert.Equal("[1,2]", b[KpiResult.PmVersionsKey]!.ToJsonString()); // unchanged key
        var counts = b[CountsKey] as JsonArray;
        Assert.True(counts is not null, "the breakdown carries " + CountsKey + ": " + b.ToJsonString());
        var rows = counts!.Select(n => n!.AsObject()).ToDictionary(o => (int)o["version"]!);
        Assert.Equal(3, (int)rows[1]["counted"]!);
        Assert.Equal(0, (int)rows[1]["excluded"]!);
        Assert.Equal(2, (int)rows[2]["counted"]!);
        Assert.Equal(1, (int)rows[2]["excluded"]!);
    }

    [Fact] // CO-R7-17-AC6 sibling: the stored-period text of a row WITHOUT counts (versions only) is unchanged: "v1, v2" (pinned)
    public void CO_R7_17_AC6_GivenVersionsOnly_WhenTextBuilt_ThenVersionOnlyTextPinned()
    {
        var text = KpiComputeRegistry.PmAppliedText(null, null, [1, 2]);
        Assert.NotNull(text);
        Assert.EndsWith("v1, v2.", text, StringComparison.Ordinal);
    }
}
