using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R4, PEN-29 (qualification scope kind document): the document pick list GET /api/v1/documents?q= (documents.view; DocumentPicker)
/// answering { items: [{ id, title, currentRevisionNo, ownerKind, assetId, assetClassId }] }, at most 500, ordered by title. Rules: current
/// documents only (archived excluded); asset documents only of assets at sites where the caller holds documents.view; asset class documents
/// when documents.view is held anywhere; q is a case-insensitive title substring with % and _ taken literally. Fixed calendar: the mutable
/// clock at 2027-01-18 (R9Clk). Synthetic data; an asset class document has no API route today, so it is set-up SQL (never asserted on).
/// </summary>
public sealed class R4DocumentPickerTests(TestDatabase fx)
{
    private const string Docs = "/api/v1/documents";

    private sealed record Setup(R9Calc.Ctx X, Guid SouthAsset, Guid MainAsset, Guid Category);

    private async Task<Setup> SetupAsync(string key)
    {
        var x = await CtxAsync(fx, "r4dp-" + key, Utc(2027, 1, 18));
        var south = await R2Pack.AssetAsync(fx, x, x.South, "Press 4", "PR4");
        var main = await R2Pack.AssetAsync(fx, x, x.Main, "Press 9", "PR9");
        return new Setup(x, south, main, await fx.CategoryAsync(x.Org));
    }

    private static async Task<Guid> DocAsync(Setup s, Guid asset, string title) =>
        Guid.Parse((string)(await R5Records.AddDocumentAsync(s.X.AdminA, asset, s.Category, title))["id"]!);

    private async Task<ApiClient> ViewerAsync(Setup s, string who, params Guid[] sites) =>
        (await RoleUserAsync(fx, s.X, await CustodyQa.CustomRoleAsync(s.X.AdminA, "Document reader", "documents.view", "assets.view"), who, sites)).Client;

    private static async Task<JsonObject[]> PickAsync(ApiClient c, string? q = null) =>
        await R9Calc.ListAsync(c, q is null ? Docs : $"{Docs}?q={Uri.EscapeDataString(q)}");

    private static string[] Titles(JsonObject[] items) => [.. items.Select(i => R9Calc.S(i, "title") ?? string.Empty)];

    [Fact] // PEN-29 pick list: a viewer limited to South lists the South asset's document (title, revision 1, owner kind asset, asset id) and never the Main Plant asset's; NC: a Main-only viewer lists the Main document and not the South one
    public async Task PEN29_Docs_GivenSiteScopedViewer_WhenListed_ThenOnlyOwnSiteAssetDocuments()
    {
        var s = await SetupAsync("site");
        var southDoc = await DocAsync(s, s.SouthAsset, "Press 4 manual");
        var mainDoc = await DocAsync(s, s.MainAsset, "Press 9 manual");
        var southViewer = await ViewerAsync(s, "Sid", s.X.South);
        var mainViewer = await ViewerAsync(s, "Mae", s.X.Main);

        var listed = await PickAsync(southViewer);
        var row = Assert.Single(listed, i => R9Calc.G(i, "id") == southDoc);
        Assert.Equal(("Press 4 manual", "1", "asset", s.SouthAsset), (R9Calc.S(row, "title"), R9Calc.S(row, "currentRevisionNo"), R9Calc.S(row, "ownerKind"), R9Calc.G(row, "assetId") ?? Guid.Empty));
        Assert.DoesNotContain(listed, i => R9Calc.G(i, "id") == mainDoc);

        var other = await PickAsync(mainViewer);
        Assert.Contains(other, i => R9Calc.G(i, "id") == mainDoc);
        Assert.DoesNotContain(other, i => R9Calc.G(i, "id") == southDoc);
    }

    [Fact] // PEN-29 pick list: an archived document is not listed; the current one beside it is; the list is ordered by title
    public async Task PEN29_Docs_GivenArchivedDocument_WhenListed_ThenExcluded()
    {
        var s = await SetupAsync("arch");
        var old = await DocAsync(s, s.SouthAsset, "Boiler manual 2019");
        var current = await DocAsync(s, s.SouthAsset, "Air dryer manual");
        var rv = await fx.AsAppAsync(s.X.Org, c => Sql.ScalarAsync<int>(c, "SELECT row_version FROM app.document WHERE id = @d", ("d", old)));
        await R9Calc.OkAsync(await s.X.AdminA.PostAsync($"{Docs}/{old}/archive", new { reason = "Replaced by the 2027 manual (QA)", rowVersion = rv }), "archive");

        var listed = await PickAsync(s.X.AdminA);
        Assert.DoesNotContain(listed, i => R9Calc.G(i, "id") == old);
        Assert.Contains(listed, i => R9Calc.G(i, "id") == current);
        var titles = Titles(listed);
        Assert.Equal(titles.Order(StringComparer.OrdinalIgnoreCase), titles); // ordered by title
    }

    [Fact] // PEN-29 pick list: an asset class document (organization reference) is listed for a viewer holding documents.view at one site only (owner kind asset_class, asset class id)
    public async Task PEN29_Docs_GivenClassDocument_WhenSiteScopedViewerLists_ThenListed()
    {
        var s = await SetupAsync("class");
        var cls = await fx.ClassAsync(s.X.Org, "Walk-in cooler " + Hex(4));
        var id = Guid.CreateVersion7();
        await fx.AsAppAsync(s.X.Org, c => Sql.ExecAsync(c, """
            INSERT INTO app.document (org_id, id, owner_kind, asset_class_id, title, category_value_id, current_revision_no, created_by, updated_by)
            VALUES (@o, @id, 'asset_class', @cls, 'Cooler class guide', @cat, NULL, @a, @a)
            """, ("o", s.X.Org), ("id", id), ("cls", cls), ("cat", s.Category), ("a", s.X.AdminAId)), commit: true);
        var listed = await PickAsync(await ViewerAsync(s, "Sid", s.X.South));
        var row = Assert.Single(listed, i => R9Calc.G(i, "id") == id);
        Assert.Equal(("Cooler class guide", "asset_class", cls), (R9Calc.S(row, "title"), R9Calc.S(row, "ownerKind"), R9Calc.G(row, "assetClassId") ?? Guid.Empty));
    }

    [Fact] // PEN-29 pick list: q is a case-insensitive title substring; '%' and '_' are literal (q "100%" lists "Boiler 100% check" and not "Boiler 1000 check"; q "p_s" lists "Pump_seal guide" and not "Pumpxseal guide")
    public async Task PEN29_Docs_GivenQuery_WhenFiltered_ThenSubstringWithLiteralWildcards()
    {
        var s = await SetupAsync("q");
        foreach (var t in new[] { "Press 4 manual", "Boiler 100% check", "Boiler 1000 check", "Pump_seal guide", "Pumpxseal guide" }) await DocAsync(s, s.SouthAsset, t);
        Assert.Equal(["Press 4 manual"], Titles(await PickAsync(s.X.AdminA, "PRESS 4")));
        Assert.Equal(["Boiler 100% check"], Titles(await PickAsync(s.X.AdminA, "100%")));
        Assert.Equal(["Pump_seal guide"], Titles(await PickAsync(s.X.AdminA, "p_s")));
        Assert.Equal(new[] { "Boiler 1000 check", "Boiler 100% check" }.Order(StringComparer.Ordinal).ToArray(), Titles(await PickAsync(s.X.AdminA, "boiler")).Order(StringComparer.Ordinal).ToArray());
        Assert.Empty(await PickAsync(s.X.AdminA, "no such title"));
    }

    [Fact] // PEN-29 pick list: a user without documents.view gets 403 and no title; an anonymous call gets 401
    public async Task PEN29_Docs_GivenNoDocumentsView_WhenListed_Then403()
    {
        var s = await SetupAsync("deny");
        await DocAsync(s, s.SouthAsset, "Press 4 manual");
        var (_, noView) = await RoleUserAsync(fx, s.X, await CustodyQa.CustomRoleAsync(s.X.AdminA, "Asset reader", "assets.view"), "Nia", s.X.South);
        var res = await noView.GetAsync(Docs);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.DoesNotContain("Press 4 manual", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await new ApiClient(Host(fx)).GetAsync(Docs)).StatusCode);
    }

    [Fact] // PEN-29 pick list (RS isolation): organization B's administrator never lists A's asset or class documents, by list or by query; NC: A's administrator does
    public async Task PEN29_Docs_GivenOtherOrganization_WhenListed_ThenNeverListed()
    {
        var a = await SetupAsync("iso-a");
        var title = "Secret press manual " + Hex(4);
        var doc = await DocAsync(a, a.SouthAsset, title);
        var b = await SetupAsync("iso-b");
        Assert.DoesNotContain(await PickAsync(b.X.AdminA), i => R9Calc.G(i, "id") == doc);
        Assert.Empty(await PickAsync(b.X.AdminA, title));
        Assert.Contains(await PickAsync(a.X.AdminA, title), i => R9Calc.G(i, "id") == doc);
    }
}
