using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster J item 1 (QA29, red first; head 0f57d467): work\fixitems_r6a.txt item 1 (MEDIUM Confirmed, RS roles and site
/// scope) and ruling F1033 (binding): PUT /parts/{id}/sds-use-areas and PATCH /parts/{id}/attachments/{attId}/sds-details take .OnAllSites()
/// like the attachment add and remove routes. Today both are Requires(Inventory, Edit) on an organization-wide part and SdsService checks edit
/// only for the NEW area set, so a one-site inventory.edit holder can wipe another site's areas (PUT []) and change a sheet's revision label.
/// QA contract (each lives here once; the Developer honours it or raises it):
/// J1a. Gwen (inventory.view/edit at Plant 1 only) is refused 403 on BOTH routes: PUT [] , PUT [her own site's node only] and PATCH
///      sds-details; the part keeps BOTH areas (Plant 1 and Main Plant) and the sheet keeps 2026-C / 2027-01-15; no inventory.sds.updated row.
/// J1b. (sibling, guard) an all-sites inventory.edit holder (Ivy, a custom role with no site list) reaches both writes (200).
/// J1c. Cross-organization: Bravo's administrator PUT [] and PATCH on Alpha's part answer the unknown-id 404 body; Alpha's areas unchanged.
/// Set-up: R6Sds world (Plant 1 = x.South); a second node under Main Plant (x.Main) set by administrator A (all sites). Synthetic data only.
/// </summary>
public sealed class RFJ1SdsSiteScopeTests(TestDatabase fx)
{
    private sealed record J(R6Sds.S S, Guid South, Guid Main);

    private async Task<J> WorldAsync(string key)
    {
        var s = await R6Sds.WorldAsync(fx, "rfj1" + key);
        var south = await R6Sds.NodeAsync(fx, s.X, s.X.South, "Paint Booth");
        var main = await R6Sds.NodeAsync(fx, s.X, s.X.Main, "Main Plant Mixing Room");
        await R9Calc.OkAsync(await R6Sds.SetAreasAsync(s.X.AdminA, s.Part, south, main), "administrator A records both use areas");
        return new J(s, south, main);
    }

    private async Task AreasKeptAsync(J j, string what)
    {
        var col = (await R6Sds.UseAreaColumnAsync(fx, j.S.Org, j.S.Part)).Split(',', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(col.Length == 2 && col.Contains(j.South.ToString()) && col.Contains(j.Main.ToString()), $"{what}: both use areas kept, found [{string.Join(",", col)}]");
    }

    [Fact] // J1a (red): one-site editor Gwen PUT [] on the part -> 403; Main Plant's area (and hers) kept; no inventory.sds.updated row (today 200 and every area wiped)
    public async Task RFJ1_GivenOneSiteEditor_WhenPutEmptyUseAreas_Then403AndOtherSiteKept()
    {
        var j = await WorldAsync("a");
        var before = await R9Calc.AuditAsync(fx, j.S.Org, R12R6.SdsUpdated);
        await R9Calc.RefusedAsync(await R6Sds.SetAreasAsync(j.S.Gwen.Client, j.S.Part), 403, null, null, "Gwen (Plant 1 only) clears every use area");
        await AreasKeptAsync(j, "after Gwen's PUT []");
        Assert.Equal(before, await R9Calc.AuditAsync(fx, j.S.Org, R12R6.SdsUpdated));
    }

    [Fact] // J1a (red): one-site editor Gwen PUT [her own Plant 1 node] (removing Main Plant's) -> 403; both kept (today 200 and Main Plant's area removed)
    public async Task RFJ1_GivenOneSiteEditor_WhenPutOwnSiteOnly_Then403AndOtherSiteKept()
    {
        var j = await WorldAsync("b");
        await R9Calc.RefusedAsync(await R6Sds.SetAreasAsync(j.S.Gwen.Client, j.S.Part, j.South), 403, null, null, "Gwen keeps only her own site's area");
        await AreasKeptAsync(j, "after Gwen's PUT [Plant 1]");
    }

    [Fact] // J1a (red): one-site editor Gwen PATCH sds-details on the org-wide part -> 403; the sheet keeps 2026-C / 2027-01-15 (today 200 and changed)
    public async Task RFJ1_GivenOneSiteEditor_WhenPatchSdsDetails_Then403AndUnchanged()
    {
        var j = await WorldAsync("c");
        await R9Calc.RefusedAsync(await R6Sds.DetailsAsync(j.S.Gwen.Client, j.S.Part, j.S.Sheet, "GWEN-1", "2027-03-01"), 403, null, null, "Gwen changes the revision label");
        Assert.Equal("2026-C|2027-01-15", await R6Sds.LabelColumnAsync(fx, j.S.Org, j.S.Sheet));
    }

    [Fact] // J1b sibling (guard): an all-sites inventory.edit holder (Ivy) sets the areas to Main Plant only and records 2026-D -> 200 both; the columns show the change
    public async Task RFJ1_Sibling_GivenAllSitesEditor_WhenBothWrites_ThenServed()
    {
        var j = await WorldAsync("d");
        var ivy = await R4P.PersonAsync(fx, j.S.X, "Ivy", [], "inventory.view", "inventory.edit", "locations.view");
        await R9Calc.OkAsync(await R6Sds.SetAreasAsync(ivy.Client, j.S.Part, j.Main), "Ivy (all sites) sets the use areas");
        Assert.Equal(j.Main.ToString(), await R6Sds.UseAreaColumnAsync(fx, j.S.Org, j.S.Part));
        await R9Calc.OkAsync(await R6Sds.DetailsAsync(ivy.Client, j.S.Part, j.S.Sheet, "2026-D", "2027-03-01"), "Ivy (all sites) records 2026-D");
        Assert.Equal("2026-D|2027-03-01", await R6Sds.LabelColumnAsync(fx, j.S.Org, j.S.Sheet));
    }

    [Fact] // J1c cross-org (guard): Bravo's administrator PUT [] and PATCH on Alpha's part -> the unknown-id 404 body (same as a random id); Alpha's areas and sheet unchanged
    public async Task RFJ1_CrossOrg_GivenBravoAdministrator_WhenBothWritesOnAlphaPart_Then404AndUnchanged()
    {
        var j = await WorldAsync("x");
        var bravo = await R12R6.BravoAsync(fx, "rfj1x");
        Assert.Equal(await Inv.NotFoundBodyAsync(await R6Sds.SetAreasAsync(bravo.AdminA, Guid.CreateVersion7()), "unknown part"),
            await Inv.NotFoundBodyAsync(await R6Sds.SetAreasAsync(bravo.AdminA, j.S.Part), "Bravo clears Alpha's use areas"));
        Assert.Equal(await Inv.NotFoundBodyAsync(await R6Sds.DetailsAsync(bravo.AdminA, Guid.CreateVersion7(), Guid.CreateVersion7(), "X", null), "unknown sheet"),
            await Inv.NotFoundBodyAsync(await R6Sds.DetailsAsync(bravo.AdminA, j.S.Part, j.S.Sheet, "BRAVO", null), "Bravo changes Alpha's sheet"));
        await AreasKeptAsync(j, "after Bravo's writes");
        Assert.Equal("2026-C|2027-01-15", await R6Sds.LabelColumnAsync(fx, j.S.Org, j.S.Sheet));
        Assert.Equal(HttpStatusCode.OK, (await j.S.X.AdminA.GetAsync(R6Sds.Area(j.Main))).StatusCode);
    }
}
