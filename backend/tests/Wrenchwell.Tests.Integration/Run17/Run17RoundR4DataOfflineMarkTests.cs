using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run6;

namespace Wrenchwell.Tests.Integration.Run17;

/// <summary>
/// Run 17 R4, S17-11 (security review, Low, Confirmed; QA red first, tests only, grounded at 89d6c1fd). OfflineDocumentMarkService.MarkAsync and
/// UnmarkAsync (OfflineDocumentMarkService.cs:28-56; routes MobileSyncEndpoints.cs:76 POST /documents/{id}/offline-mark and :79 POST
/// /documents/{id}/offline-mark/retire, both Requires(documents.edit) which passes on a grant at ANY site) never test the document's asset site.
/// CONTRACT: marking or unmarking a document whose asset is at a site where the caller does not hold documents.edit answers 404 (the same as an
/// unknown id) and writes nothing (no mark row, the existing mark stays live, no audit event); at the caller's own site both work (control); a
/// document of another organization is 404 (control, RLS).
/// World: Rpt.Ctx (Run 6; sites A and B; the plain asset at Site A, the site-2 asset at Site B). Actor: documents.view/create/edit, assets.view and
/// locations.view at Site A only. Synthetic data only.
/// </summary>
public sealed class Run17RoundR4DataOfflineMarkTests(TestDatabase fx)
{
    private static readonly string[] DocVerbs = ["documents.view", "documents.create", "documents.edit", "assets.view", "locations.view"];

    private async Task<Guid> DocumentAsync(ApiClient admin, Guid org, Guid asset, string title)
    {
        var category = await fx.CategoryAsync(org);
        var created = await R3.CreatedJsonAsync(await R5Records.PostDocumentAsync(admin, asset, category, title + " " + Guid.NewGuid().ToString("N")[..6], "manual.pdf",
            "application/pdf", R5Records.Pdf(title)));
        return Inv.Id(created);
    }

    private Task<long> LiveMarksAsync(Guid org, Guid doc) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.offline_document_mark WHERE document_id = @d AND retired_at IS NULL", ("d", doc));

    private Task<long> MarkRowsAsync(Guid org, Guid doc) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.offline_document_mark WHERE document_id = @d", ("d", doc));

    private Task<long> AuditAsync(Guid org, string action, Guid doc) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @d", ("a", action), ("d", doc));

    private static Task<HttpResponseMessage> MarkAsync(ApiClient c, Guid doc) => c.PostAsync($"/api/v1/documents/{doc}/offline-mark", new { });

    private static Task<HttpResponseMessage> RetireAsync(ApiClient c, Guid doc) => c.PostAsync($"/api/v1/documents/{doc}/offline-mark/retire", new { });

    // Expected red (89d6c1fd): MarkAsync reads the document under RLS only; documents.edit at Site A satisfies the route: 200 and a live mark.
    [Fact] // S17-11 (red first): Ada (documents.edit at Site A only) marks the Site B manual: 404 with the unknown-id body; no mark row, no mobile.document.marked event
    public async Task S17_11_GivenDocumentAtOtherSite_WhenMarked_Then404AndNothingWritten()
    {
        var c = await Rpt.CtxAsync(fx, "r17r4-om");
        var ada = await c.PermsAsync(fx, "r17r4omada", [c.SiteA], DocVerbs);
        var siteB = await DocumentAsync(c.Admin, c.Org, c.X.Site2Asset, "Site B compressor manual R17R4");

        var unknown = await Inv.NotFoundBodyAsync(await MarkAsync(ada.Client, Guid.CreateVersion7()), "an unknown document");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await MarkAsync(ada.Client, siteB), "Ada marks the Site B manual"));

        Assert.Equal(0L, await MarkRowsAsync(c.Org, siteB));
        Assert.Equal(0L, await AuditAsync(c.Org, "mobile.document.marked", siteB));
    }

    // Expected red (89d6c1fd): UnmarkAsync retires any live mark the caller can read (only the restricted-type test applies): 200 and retired.
    [Fact] // S17-11 (red first): the administrator marked the Site B manual; Ada (documents.edit at Site A only) retires it: 404 with the unknown-id body; the mark stays live, no mobile.document.unmarked event
    public async Task S17_11_GivenMarkAtOtherSite_WhenRetired_Then404AndMarkStaysLive()
    {
        var c = await Rpt.CtxAsync(fx, "r17r4-om");
        var ada = await c.PermsAsync(fx, "r17r4omada", [c.SiteA], DocVerbs);
        var siteB = await DocumentAsync(c.Admin, c.Org, c.X.Site2Asset, "Site B gearbox manual R17R4");
        Assert.Equal(HttpStatusCode.OK, (await MarkAsync(c.Admin, siteB)).StatusCode);

        var unknown = await Inv.NotFoundBodyAsync(await RetireAsync(ada.Client, Guid.CreateVersion7()), "an unknown document");
        Assert.Equal(unknown, await Inv.NotFoundBodyAsync(await RetireAsync(ada.Client, siteB), "Ada retires the Site B mark"));

        Assert.Equal(1L, await LiveMarksAsync(c.Org, siteB));
        Assert.Equal(0L, await AuditAsync(c.Org, "mobile.document.unmarked", siteB));
    }

    [Fact] // S17-11 (control, green today and after): Ada marks and then retires the Site A manual: 200 both; one mark row, retired; one marked and one unmarked event
    public async Task S17_11_Control_GivenDocumentAtOwnSite_WhenMarkedAndRetired_ThenBothWork()
    {
        var c = await Rpt.CtxAsync(fx, "r17r4-om");
        var ada = await c.PermsAsync(fx, "r17r4omada", [c.SiteA], DocVerbs);
        var siteA = await DocumentAsync(c.Admin, c.Org, c.X.PlainAsset, "Site A pump manual R17R4");

        var marked = await MarkAsync(ada.Client, siteA);
        Assert.True(marked.StatusCode == HttpStatusCode.OK, $"Ada marks the Site A manual: {(int)marked.StatusCode} {await marked.Content.ReadAsStringAsync()}");
        Assert.Equal(1L, await LiveMarksAsync(c.Org, siteA));
        var retired = await RetireAsync(ada.Client, siteA);
        Assert.True(retired.StatusCode == HttpStatusCode.OK, $"Ada retires the Site A mark: {(int)retired.StatusCode} {await retired.Content.ReadAsStringAsync()}");

        Assert.Equal(0L, await LiveMarksAsync(c.Org, siteA));
        Assert.Equal(1L, await MarkRowsAsync(c.Org, siteA));
        Assert.Equal(1L, await AuditAsync(c.Org, "mobile.document.marked", siteA));
        Assert.Equal(1L, await AuditAsync(c.Org, "mobile.document.unmarked", siteA));
    }

    [Fact] // S17-11 (control, cross-org, green today and after): the administrator of organization A marks and retires organization B's manual: 404 both; B's mark stays live
    public async Task S17_11_Control_GivenOtherOrganizationDocument_WhenMarkedOrRetired_Then404()
    {
        var a = await Rpt.CtxAsync(fx, "r17r4-om");
        var b = await Rpt.CtxAsync(fx, "r17r4-om-b");
        var docB = await DocumentAsync(b.Admin, b.Org, b.X.PlainAsset, "Org B pump manual R17R4");
        Assert.Equal(HttpStatusCode.OK, (await MarkAsync(b.Admin, docB)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await MarkAsync(a.Admin, docB)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RetireAsync(a.Admin, docB)).StatusCode);
        Assert.Equal(1L, await LiveMarksAsync(b.Org, docB));
    }
}
