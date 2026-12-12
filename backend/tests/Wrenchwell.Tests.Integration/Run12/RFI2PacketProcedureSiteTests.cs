using System.Net;
using System.Text;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster I item 2 (QA29, red first; head 0f57d467): work\fixitems_r6b.txt item 2 (MEDIUM Confirmed, RS roles, privacy).
/// PacketSafetyKinds' asset_safety procedures section selects every non-archived document linked to the asset with raw SQL and no documents.view
/// or site filter (titles, kinds, revision numbers), and the section's ids feed the packet audit trail. QA contract:
/// I2a. A requester with the packet rights and assets.view at Plant 1 but NO documents.view gets an asset_safety packet of Stamping Press 4 in
///      which LOTO-PRESS-04 (its document id) appears in NO file: no procedures row, no audit-trail event of the document (red).
/// I2b. Sibling path: documents.view only at ANOTHER site (Main Plant) is the same as none for the Plant 1 procedure (red); with documents.view at
///      Plant 1 the procedure is listed (guard, the AC3 path). The procedure kind keeps its own rule (documents.view at the procedure's site,
///      else the unknown-id 404; guard) - its training and revisions sections are of that one document, so they need no extra filter
///      (assumption A-I2, see the report).
/// I2c. Cross-organization: Bravo's administrator asking for the asset_safety packet of Alpha's Press 4 gets the unknown-id 404 body, no job (guard).
/// R12Lock world (Plant 1 = x.South, America/Chicago); synthetic people only.
/// </summary>
public sealed class RFI2PacketProcedureSiteTests(TestDatabase fx)
{
    private static readonly string[] NoDocuments = [.. R6Rpt.ExportVerbs.Where(v => v != "documents.view")];

    private static string AllText(Dictionary<string, byte[]> zip) =>
        string.Join("\n", zip.Where(e => !e.Key.StartsWith("files/", StringComparison.Ordinal)).Select(e => $"[{e.Key}]\n" + Encoding.UTF8.GetString(e.Value)));

    private static async Task<Dictionary<string, byte[]>> ReadyAsync(R12Lock.W w, ApiClient c, string kind, Guid id, string what)
    {
        Now = R12Lock.Mar8(10);
        var (_, _, job, zip) = await R7.PacketAsync(w.X, c, kind, id);
        Assert.True(zip is not null, $"{what}: the packet is ready: {job.ToJsonString()}");
        return zip!;
    }

    /// <summary>The offending files: those naming the procedure's document id.</summary>
    private static List<string> Naming(Dictionary<string, byte[]> zip, Guid doc) =>
        [.. zip.Where(e => !e.Key.StartsWith("files/", StringComparison.Ordinal) && Encoding.UTF8.GetString(e.Value).Contains(doc.ToString(), StringComparison.OrdinalIgnoreCase)).Select(e => e.Key)];

    // ================================================================================= I2a (red)

    [Fact] // I2a (red, RS roles): Nod (packet rights, assets.view, no documents.view) asks for Press 4's asset_safety packet: no file names LOTO-PRESS-04 (procedures part and audit trail)
    public async Task I2_GivenNoDocumentsView_WhenAssetSafetyPacket_ThenProcedureAbsent()
    {
        var w = await R12Lock.WorldAsync(fx, "rfi2a");
        var nod = await R4P.PersonAsync(fx, w.X, "Nod", [], NoDocuments);
        var zip = await ReadyAsync(w, nod.Client, "asset_safety", w.Press4, "Nod's asset_safety packet");
        var naming = Naming(zip, w.Doc);
        Assert.True(naming.Count == 0, "I2a: files naming the procedure the requester cannot view: " + string.Join(", ", naming));
    }

    // ================================================================================= I2b sibling (red + guards)

    [Fact] // I2b (red): Mia holds documents.view only at Main Plant (the rest of the packet rights at all sites): the Plant 1 procedure is absent from Press 4's asset_safety packet
    public async Task I2_Sibling_GivenDocumentsViewAtAnotherSite_WhenAssetSafetyPacket_ThenProcedureAbsent()
    {
        var w = await R12Lock.WorldAsync(fx, "rfi2b");
        var mia = await R4P.PersonAsync(fx, w.X, "Mia", [], NoDocuments);
        var docRole = await R4P.RoleAsync(w.X, "documents.view");
        await R9Calc.OkAsync(await w.X.AdminA.PostAsync($"{R12Lock.V1}/users/{mia.Id}/role-assignments",
            new { roleId = docRole, allSites = false, siteIds = new[] { w.X.Main }, reason = "Reads documents at Main Plant (QA29 set-up)" }), "Mia gets documents.view at Main Plant");
        var zip = await ReadyAsync(w, mia.Client, "asset_safety", w.Press4, "Mia's asset_safety packet");
        var naming = Naming(zip, w.Doc);
        Assert.True(naming.Count == 0, "I2b: files naming the Plant 1 procedure for a Main Plant document reader: " + string.Join(", ", naming));
    }

    [Fact] // I2b (guard): Rae (documents.view at all sites) gets the procedure in Press 4's procedures part; the procedure kind for Nod (no documents.view) stays the unknown-id 404
    public async Task I2_Sibling_GivenDocumentsView_WhenAssetSafetyPacket_ThenProcedureListedAndProcedureKindRuleKept()
    {
        var w = await R12Lock.WorldAsync(fx, "rfi2g");
        var rae = await R4P.PersonAsync(fx, w.X, "Rae", [], R6Rpt.ExportVerbs);
        var zip = await ReadyAsync(w, rae.Client, "asset_safety", w.Press4, "Rae's asset_safety packet");
        Assert.Contains(w.Doc.ToString(), R6Rpt.Part(zip, "procedures").ToJsonString(), StringComparison.Ordinal);
        var nod = await R4P.PersonAsync(fx, w.X, "Nod", [], NoDocuments);
        Assert.Equal(await R6Rpt.UnknownRequestBodyAsync(nod.Client, "procedure"),
            await R12Rec.NotFoundAsync(await R6Rpt.RequestAsync(nod.Client, "procedure", w.Doc), "Nod asks for the procedure packet"));
    }

    // ================================================================================= I2c cross-organization (guard)

    [Fact] // I2c cross-org: Bravo's administrator asks for the asset_safety packet of Alpha's Press 4 -> the unknown-id 404 body, no job; Bravo's own asset packet never names Alpha's procedure
    public async Task I2_CrossOrg_GivenBravo_WhenAssetSafetyOfAlphaAsset_Then404AndNothingOfAlpha()
    {
        var w = await R12Lock.WorldAsync(fx, "rfi2x");
        var bravo = await R12Lock.BravoAsync(fx, "rfi2x");
        Assert.Equal(await R6Rpt.UnknownRequestBodyAsync(bravo.AdminA, "asset_safety"),
            await R12Rec.NotFoundAsync(await R6Rpt.RequestAsync(bravo.AdminA, "asset_safety", w.Press4), "Bravo asks for Alpha's Press 4"));
        Assert.Equal(0L, await R6Rpt.JobsForAsync(fx, w.Org, w.Press4));
        var own = await R2Pack.AssetAsync(fx, bravo, bravo.South, "Bravo Press 1", "BP1" + Hex(3));
        Now = R12Lock.Mar8(10);
        var (_, _, job, zip) = await R7.PacketAsync(bravo, bravo.AdminA, "asset_safety", own);
        Assert.True(zip is not null, $"Bravo's own asset packet is ready: {job.ToJsonString()}");
        Assert.DoesNotContain(w.Doc.ToString(), AllText(zip!), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.NotFound, (await R6Rpt.RequestAsync(bravo.AdminA, "procedure", w.Doc)).StatusCode);
    }
}
