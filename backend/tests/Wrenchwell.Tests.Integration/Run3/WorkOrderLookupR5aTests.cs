using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R5a (frontend builder finding, Developer-added): GET /work-orders/lookups carries the assets "Out-of-service reason" list
/// (the downtime dialog, F69) and the "Other cost category" list (F70), so the execute screen never depends on assets.view or
/// configuration.view for them.
/// </summary>
public sealed class WorkOrderLookupR5aTests(TestDatabase fx)
{
    [Fact] // WOM-19 / F69 / F70: a technician reads both lists from the work order lookups; active values only, codes from the baseline
    public async Task GivenTechnician_WhenReadingWorkOrderLookups_ThenDowntimeReasonsAndOtherCostCategoriesPresent()
    {
        var x = await WoQa.SetupAsync(fx, "r5a-lookups");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "lku", x.O.Org.SiteId);
        var lookups = await R2.OkJsonAsync(await tec.Client.GetAsync("/api/v1/work-orders/lookups"));

        static List<string> Codes(JsonNode? n) => [.. ((JsonArray)n!).Select(v => (string)v!["code"]!)];
        var reasons = Codes(lookups["outOfServiceReasons"]);
        Assert.Contains("breakdown", reasons);
        Assert.Contains("other", reasons);
        var categories = Codes(lookups["otherCostCategories"]);
        Assert.Equal(["contractor", "rental", "consumable_not_in_parts", "travel", "other"], categories);
        Assert.All((JsonArray)lookups["outOfServiceReasons"]!, v => Assert.NotNull((string?)v!["valueId"]));
    }
}
