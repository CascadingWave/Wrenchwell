using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster J item 4 (QA29, red first; head 0f57d467): work\fixitems_r6a.txt item 4 (LOW). (1) InventoryCatalogEndpoints.cs 68-74:
/// the caller's ?surface= is recorded as the surface of the inventory.sds.opened access row, so a parts-route read can claim to be a work
/// order safety panel read (safety_panel, the surface of the work order route only). (2) SdsService area checks have no active-node filter: a
/// closed location node is accepted as a use area. (3) PacksOnAsync serial queries and one SiteOfNodeAsync per id are cost only: behaviour is
/// pinned by the existing SAF-68 / SAF-64 tests (pack on at a site only; one site per area) - no new test (assumption J4-1).
/// QA contract:
/// J4a. GET /parts/{id}/attachments/{attId}/content?surface=safety_panel writes one inventory.sds.opened whose surface is NOT safety_panel
///      (the parts route's own surface: parts_panel, or area_list when the Developer keeps the area-list hint) and carries no work order.
/// J4b. (sibling, guard) the work order route records safety_panel with the order; the parts route without ?surface= records parts_panel.
/// J4c. PUT sds-use-areas naming a CLOSED location node answers 422 fields_invalid with the same body as an unknown node; nothing written.
/// J4d. Cross-organization: Bravo naming its own closed node, Alpha's closed node or an unknown id on its own part: the same 422 body;
///      Bravo's read of Alpha's sheet with ?surface=safety_panel is the unknown-id 404 and writes no Alpha access row.
/// Set-up (disclosed): the node is closed by set-up SQL (status 'closed', superuser, triggers off for that statement only). Synthetic data only.
/// </summary>
public sealed class RFJ4SdsSurfaceAndActiveNodeTests(TestDatabase fx)
{
    private static string Content(Guid part, Guid att, string? surface) =>
        $"{Inv.Parts}/{part}/attachments/{att}/content" + (surface is null ? string.Empty : "?surface=" + surface);

    private Task CloseAsync(Guid org, Guid node) =>
        fx.SuperExecWithoutTriggersAsync("UPDATE app.location_node SET status = 'closed' WHERE org_id = @o AND id = @n", ("o", org), ("n", node));

    private static string Surface(string row) => row.Split('|')[^1];

    private static string WorkOrder(string row) => row.Split('|')[^2];

    [Fact] // J4a (red): Sam reads the sheet on the parts route with ?surface=safety_panel -> 200 and one access row whose surface is not safety_panel and has no work order (today: safety_panel recorded as given)
    public async Task RFJ4_GivenPartsRoute_WhenCallerClaimsSafetyPanel_ThenSurfaceFixedByRoute()
    {
        var s = await R6Sds.WorldAsync(fx, "rfj4a");
        var res = await s.X.AdminA.GetAsync(Content(s.Part, s.Sheet, R6Sds.SafetyPanel));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var row = Assert.Single(await R6Sds.OpenedRowsAsync(fx, s.Org));
        Assert.NotEqual(R6Sds.SafetyPanel, Surface(row));
        Assert.True(Surface(row) is "parts_panel" or "area_list", $"the parts route records its own surface: {row}");
        Assert.Equal(string.Empty, WorkOrder(row));
    }

    [Fact] // J4b sibling (guard): the work order route records safety_panel with WO-2210; the parts route without ?surface= records parts_panel
    public async Task RFJ4_Sibling_GivenEachRoute_WhenRead_ThenItsSurface()
    {
        var s = await R6Sds.WorldAsync(fx, "rfj4b");
        Assert.Equal(HttpStatusCode.OK, (await s.Sam.Client.GetAsync(R6Sds.WoSdsContent(s.Wo, s.Sheet))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.X.AdminA.GetAsync(Content(s.Part, s.Sheet, null))).StatusCode);
        var rows = await R6Sds.OpenedRowsAsync(fx, s.Org);
        Assert.Equal(2, rows.Count);
        Assert.Equal((R6Sds.SafetyPanel, s.Wo.ToString()), (Surface(rows[0]), WorkOrder(rows[0])));
        Assert.Equal(("parts_panel", string.Empty), (Surface(rows[1]), WorkOrder(rows[1])));
    }

    [Fact] // J4c (red): administrator A names a closed node (Old Paint Booth) -> 422 fields_invalid, the same body as an unknown node; nothing written (today 200 and stored)
    public async Task RFJ4_GivenClosedNode_WhenUseAreasSet_Then422LikeUnknown()
    {
        var s = await R6Sds.WorldAsync(fx, "rfj4c");
        var closed = await R6Sds.NodeAsync(fx, s.X, s.X.South, "Old Paint Booth");
        await CloseAsync(s.Org, closed);
        var before = await R9Calc.AuditAsync(fx, s.Org, R12R6.SdsUpdated);
        var refused = await R9Calc.RefusedAsync(await R6Sds.SetAreasAsync(s.X.AdminA, s.Part, closed), 422, R12R6.FieldsInvalid, null, "a closed node");
        var unknown = await R9Calc.RefusedAsync(await R6Sds.SetAreasAsync(s.X.AdminA, s.Part, Guid.CreateVersion7()), 422, R12R6.FieldsInvalid, null, "an unknown node");
        Assert.Equal(RFJBodies.WithoutTrace(unknown), RFJBodies.WithoutTrace(refused));
        Assert.Equal(string.Empty, await R6Sds.UseAreaColumnAsync(fx, s.Org, s.Part));
        Assert.Equal(before, await R9Calc.AuditAsync(fx, s.Org, R12R6.SdsUpdated));
    }

    [Fact] // J4c sibling (guard): an active node next to the closed one is accepted (200, stored)
    public async Task RFJ4_Sibling_GivenActiveNode_WhenUseAreasSet_ThenStored()
    {
        var s = await R6Sds.WorldAsync(fx, "rfj4s");
        var active = await R6Sds.NodeAsync(fx, s.X, s.X.South, "Paint Booth");
        var closed = await R6Sds.NodeAsync(fx, s.X, s.X.South, "Old Paint Booth");
        await CloseAsync(s.Org, closed);
        await R9Calc.OkAsync(await R6Sds.SetAreasAsync(s.X.AdminA, s.Part, active), "an active node");
        Assert.Equal(active.ToString(), await R6Sds.UseAreaColumnAsync(fx, s.Org, s.Part));
    }

    [Fact] // J4d cross-org: Bravo's closed node, Alpha's closed node and an unknown id on Bravo's own part -> one 422 body (red: Bravo's own closed node is accepted today); Bravo's ?surface=safety_panel read of Alpha's sheet -> 404 unknown-id body, no Alpha access row
    public async Task RFJ4_CrossOrg_GivenBravo_WhenClosedOrForeignNodes_ThenSame422AndNoAlphaRow()
    {
        var s = await R6Sds.WorldAsync(fx, "rfj4x");
        var alphaClosed = await R6Sds.NodeAsync(fx, s.X, s.X.South, "Old Paint Booth");
        await CloseAsync(s.Org, alphaClosed);
        var bravo = await R12R6.BravoAsync(fx, "rfj4x");
        var bInv = await R6Sds.InvAsync(bravo);
        var bPart = await R6Sds.PartAsync(bravo, bInv, "Bravo solvent (QA29)", hazardous: true);
        var bClosed = await R6Sds.NodeAsync(fx, bravo, bravo.South, "Bravo Old Booth");
        await CloseAsync(bravo.Org, bClosed);

        var unknown = RFJBodies.WithoutTrace(await R9Calc.RefusedAsync(await R6Sds.SetAreasAsync(bravo.AdminA, bPart, Guid.CreateVersion7()), 422, R12R6.FieldsInvalid, null, "Bravo: unknown"));
        Assert.Equal(unknown, RFJBodies.WithoutTrace(await R9Calc.RefusedAsync(await R6Sds.SetAreasAsync(bravo.AdminA, bPart, alphaClosed), 422, R12R6.FieldsInvalid, null, "Bravo: Alpha's closed node")));
        Assert.Equal(unknown, RFJBodies.WithoutTrace(await R9Calc.RefusedAsync(await R6Sds.SetAreasAsync(bravo.AdminA, bPart, bClosed), 422, R12R6.FieldsInvalid, null, "Bravo: its own closed node")));

        Assert.Equal(await Inv.NotFoundBodyAsync(await bravo.AdminA.GetAsync(Content(Guid.CreateVersion7(), Guid.CreateVersion7(), R6Sds.SafetyPanel)), "unknown sheet"),
            await Inv.NotFoundBodyAsync(await bravo.AdminA.GetAsync(Content(s.Part, s.Sheet, R6Sds.SafetyPanel)), "Bravo reads Alpha's sheet"));
        Assert.Empty(await R6Sds.OpenedRowsAsync(fx, s.Org));
    }
}

/// <summary>QA29 helper: a problem body with its traceId removed (bodies compared for the no-oracle rule).</summary>
internal static class RFJBodies
{
    public static string WithoutTrace(string body) =>
        System.Text.RegularExpressions.Regex.Replace(body, @"""traceId""\s*:\s*""[^""]*""", @"""traceId"":""""");
}
