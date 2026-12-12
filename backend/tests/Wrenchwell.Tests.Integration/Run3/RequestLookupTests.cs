using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.RqQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R2a add-form lookups for request creators (PEN-31 AC1; frontend builder finding: an Operator holding only
/// requests.create could not read /work-orders/lookups). GET /requests/lookups and GET /requests/asset-search answer only
/// the sites where the caller holds requests.create. Written by the backend builder (disclosed: not QA-authored, not red first).
/// </summary>
public sealed class RequestLookupTests(TestDatabase fx)
{
    [Fact] // PEN-31-AC1: an Operator at site 1 gets site 1 and its locations only; site 2 and its rooms are absent; no work_orders permission is needed
    public async Task PEN31_AC1_GivenOperatorAtSite1_WhenLookupsRead_ThenOwnSiteOnly()
    {
        var x = await SetupAsync(fx, "r2a-lookup-site");
        var opr = await fx.WoUserAsync(x.O, BaselineRoles.OperatorDriver, "oprlook", x.Site);
        Assert.Equal(HttpStatusCode.Forbidden, (await opr.Client.GetAsync("/api/v1/work-orders/lookups")).StatusCode); // control: the old route is not theirs

        var json = await WoQa.OkAsync(await opr.Client.GetAsync($"{Requests}/lookups"), "request lookups");
        var sites = json["sites"]!.AsArray().Select(s => Guid.Parse((string)s!["id"]!)).ToList();
        var locations = json["locations"]!.AsArray().Select(l => (Id: Guid.Parse((string)l!["id"]!), Site: Guid.Parse((string)l["siteId"]!), Label: (string)l["label"]!)).ToList();
        Assert.Equal([x.Site], sites);
        Assert.Contains(locations, l => l.Id == x.S.Room1 && l.Label.Contains("Room 1", StringComparison.Ordinal));
        Assert.All(locations, l => Assert.Equal(x.Site, l.Site));
        Assert.DoesNotContain(locations, l => l.Id == x.S.Site2Room || l.Id == x.S.Site2);
    }

    [Fact] // PEN-31-AC1: asset search for an Operator at site 1 finds the site 1 asset, never the site 2 asset nor another organization's
    public async Task PEN31_AC1_GivenOperatorAtSite1_WhenAssetsSearched_ThenSite1AssetsOnlyAndNoOtherOrganization()
    {
        var x = await SetupAsync(fx, "r2a-lookup-asset");
        var b = await SetupAsync(fx, "r2a-lookup-asset-b");
        var opr = await fx.WoUserAsync(x.O, BaselineRoles.OperatorDriver, "oprasset", x.Site);

        var res = await opr.Client.GetAsync($"{Requests}/asset-search");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var ids = System.Text.Json.Nodes.JsonNode.Parse(await res.Content.ReadAsStringAsync())!.AsArray().Select(a => Guid.Parse((string)a!["id"]!)).ToList();
        Assert.Contains(x.W.PlainAsset, ids);
        Assert.DoesNotContain(x.W.Site2Asset, ids);
        Assert.DoesNotContain(b.W.PlainAsset, ids);
        Assert.DoesNotContain(b.W.Site2Asset, ids);

        // an Auditor (no requests.create) is refused
        var aud = await fx.WoUserAsync(x.O, BaselineRoles.Auditor, "audlook");
        Assert.Equal(HttpStatusCode.Forbidden, (await aud.Client.GetAsync($"{Requests}/asset-search")).StatusCode);
    }
}
