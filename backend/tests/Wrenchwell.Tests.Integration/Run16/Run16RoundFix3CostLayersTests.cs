using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run16.R16;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 Gate 4 Compliance/Security finding CSE16-1 (CostingReads.cs:30 CostingReadService.LayersAsync -> InventoryAccess.CanSeeCostsAsync,
/// InventoryAccess.cs:53 at db32fb75): GET /inventory/parts/{id}/cost-layers answers organization-wide layers and consumptions (transaction ids and
/// unit costs of every site). OR3 made the route need inventory.view on ALL sites (.OnAllSites()), but the cost gate CanSeeCostsAsync is
/// HasAsync(work_orders.view_costs) on ANY site, so a person with inventory.view everywhere and work_orders.view_costs at Site A only reads Site B's
/// unit costs. CONTRACT (Developer): work_orders.view_costs on all sites for this route; otherwise 403 (InventoryErrors.CostsNotVisible or the
/// OnAllSites 403, either) with no layer or transaction id in the body. Control: view_costs on all sites, 200 with the Site B consumption.
/// World: the OR3 world (Run16RoundFixORInventoryTests: Inv.CtxAsync, FIFO, receipts at Site A 5 at 2.00 and Site B 5 at 3.00, a Site B scrap).
/// The person holds TWO role assignments (created by Inv.SiteRoleUserAsync with inventory.view on all sites, then POST /users/{id}/role-assignments
/// of a view_costs role at Site A only, or on all sites for the control).
/// </summary>
public sealed class Run16RoundFix3CostLayersTests(TestDatabase fx)
{
    private static async Task<Guid> RoleAsync(Ctx x, string key, params string[] permissions) =>
        Id(await OkAsync(await x.Admin.PostAsync($"/api/v1/roles",
            new { name = $"QA CSE16-1 {key} {Guid.NewGuid():N}"[..28], description = "CSE16-1 QA role", sessionTimeoutOverrideMinutes = (int?)null, permissions, rowVersion = (int?)null }), "create role"));

    /// <summary>A person with inventory.view on all sites and work_orders.view_costs at <paramref name="costSites"/> (empty: all sites) through a second role.</summary>
    private async Task<U> CostViewerAsync(Ctx x, string key, Guid[] costSites)
    {
        var u = await SiteRoleUserAsync(fx, x, key, [], "inventory.view");
        var costs = await RoleAsync(x, key + "c", "work_orders.view_costs");
        var res = await x.Admin.PostAsync($"/api/v1/users/{u.Id}/role-assignments",
            new { roleId = costs, allSites = costSites.Length == 0, siteIds = costSites.Length == 0 ? null : costSites, reason = "QA CSE16-1 cost visibility" });
        await OkAsync(res, "assign the view_costs role");
        return u;
    }

    // Expected red (db32fb75): 200 with the organization's layers and the Site B consumption transaction id (inventory.view on all sites passes
    // OnAllSites; CanSeeCostsAsync passes on Site A's view_costs).
    [Fact] // CSE16-1 (security, isolation with a control): inventory.view on all sites + work_orders.view_costs at Site A only: 403 on cost-layers, no layer or Site B transaction id in the body; view_costs on all sites: 200 with the Site B consumption
    public async Task CSE16_1_GivenViewCostsAtOneSite_WhenCostLayersRead_Then403AndAllSitesControl200()
    {
        var x = await CtxAsync(fx, "r16-cse1");
        await SwitchAsync(x, "fifo");
        var part = await PartAsync(x);
        var (_, mainA) = await StoreroomAsync(fx, x, x.SiteA);
        var (_, mainB) = await StoreroomAsync(fx, x, x.SiteB);
        await ReceiveOkAsync(x.Admin, part, mainA, 5m, x.Each, 2.00m);
        await ReceiveOkAsync(x.Admin, part, mainB, 5m, x.Each, 3.00m);
        var scrapB = await ScrapOkAsync(fx, x, part, mainB, 1m);

        var siteACosts = await CostViewerAsync(x, "cse1a", [x.SiteA]);
        var allCosts = await CostViewerAsync(x, "cse1all", []);

        var refused = await siteACosts.Client.GetAsync(CostLayers(part));
        var body = await refused.Content.ReadAsStringAsync();
        Assert.True(refused.StatusCode == HttpStatusCode.Forbidden,
            $"work_orders.view_costs at Site A only is refused 403 on the organization-wide layers, got {(int)refused.StatusCode}: {body}");
        Assert.DoesNotContain(scrapB.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"layers\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("3.00", body, StringComparison.Ordinal);

        var view = await StatusAsync(await allCosts.Client.GetAsync(CostLayers(part)), HttpStatusCode.OK, "control: view_costs on all sites reads the layers");
        Assert.Equal(part.ToString(), S(view, "partId"));
        Assert.Contains(Items(view["consumptions"]), c => S(c, "transactionId") == scrapB.ToString());
    }
}
