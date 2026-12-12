using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run15;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;

namespace Wrenchwell.Tests.Integration.Run16;

/// <summary>
/// Run 16 R5, FX16-44 (R6 frontend not built; ruling RS-R5-5, conservative: visible AND approved; spec R5 4.13): the calibration record's
/// extension.procedureDocumentRevisionId must name an APPROVED revision of a document the CALLER may see (documents.view at the document's site and
/// the restricted-type mask of RestrictedDocuments, the predicate DocumentService.VisibleAt applies to the picker); else 422
/// procedure_revision_invalid with ONE message whether the revision is hidden, absent, unapproved or of another organization (no existence leak).
/// Records already saved with a revision are not re-checked on read. Tested over HTTP only, so the tests do not depend on the port the Developer
/// adds for Inventory (SA-R16-25: VisibleAt is internal to Modules.Assets; QA's assumption: an IDocumentRevisionVisibility port in
/// Assets.Contracts, e.g. Task&lt;bool&gt; IsVisibleApprovedAsync(Guid revisionId, CancellationToken), implemented in Modules.Assets).
/// View contract (additive, the frontend's "{title}, revision {n}" line needs it, there is no route by revision id): the calibration view's
/// extension gains procedureDocumentId, procedureDocumentTitle and procedureDocumentRevisionNo (null when no revision is stored).
/// World: R15f.CalWorldAsync (food on at Plant 1, tolerance set approved, REF-01), TH-12 an instrument at Plant 1. "SOP-12 Gauge calibration" is an
/// asset document at Plant 1 with revisions 1 to 3 (approved on upload, 1 and 2 superseded) and, after approval is made required, revision 4 (draft).
/// Rae holds assets.view, inventory.view, inventory.create and documents.view at Plant 1 only (an own role). Red first: AC1 view fields, AC2 (draft
/// and hidden accepted today), AC3 (today a 422 validation without the code). AC4 is a pin.
/// </summary>
public sealed class Run16RoundR5ProcedureRevisionTests(TestDatabase fx)
{
    private const string Sop = "SOP-12 Gauge calibration";
    private static readonly string[] RecorderVerbs = ["assets.view", "inventory.view", "inventory.create", "documents.view", "calculations.view", "calculations.create"]; // F1868: a profile calibration stores its tolerance run as the caller (Run 15 R6, F1688)

    private sealed record World(E.W W, Guid Ref01, R6Q.AssetRef Th12, Guid Sop, Guid Rev3, Guid Rev4);

    private async Task<World> WorldAsync(string key)
    {
        var (w, ref01) = await F6.CalWorldAsync(fx, key);
        var th12 = await F6.InstrumentAsync(fx, w, "TH-12");
        var holder = await E.AssetAsync(fx, w, "Gauge bench", "GB-01");
        var sop = await R5.DocumentAsync(fx, w.X, holder.Id, Sop + " " + Hex(4), revisions: 3);
        await R9Calc.OkAsync(await R5.SetApprovalAsync(fx, w.X, sop, true), "revisions of SOP-12 need approval");
        await R5.ReviseOkAsync(fx, w.X, w.Priya, sop, "rev 4 " + Hex(6));
        var rev3 = await R12Proc.RevisionIdAsync(fx, w.Org, sop, 3);
        var rev4 = await R12Proc.RevisionIdAsync(fx, w.Org, sop, 4);
        Assert.Equal("draft", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.document_revision WHERE id = @r", ("r", rev4)))); // set-up control
        return new World(w, ref01.Id, th12, sop, rev3, rev4);
    }

    private static Dictionary<string, object?> Body(World x, Guid? revision)
    {
        var body = F6.PassBody(x.Th12.Id, x.W.PriyaId, x.Ref01);
        ((Dictionary<string, object?>)body["extension"]!)["procedureDocumentRevisionId"] = revision;
        return body;
    }

    private Task<string?> StoredAsync(Guid org, Guid record) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string?>(c, "SELECT procedure_document_revision_id::text FROM app.calibration_record WHERE id = @r", ("r", record)));

    private Task<long> RecordsAsync(Guid org, Guid asset) => F6.RecordsAsync(fx, org, asset);

    /// <summary>The 422 procedure_revision_invalid answer; its message (detail or title) for the same-text comparison.</summary>
    private static async Task<string> InvalidAsync(HttpResponseMessage res, string what)
    {
        var body = await R9Calc.RefusedAsync(res, 422, R5Cal.RevisionInvalid, null, what);
        var json = JsonNode.Parse(body);
        return R9Calc.S(json, "detail") ?? R9Calc.S(json, "message") ?? R9Calc.S(json, "title") ?? body;
    }

    [Fact] // FX16-44-AC1 (red first: the view carries no title or number): Priya picks the approved revision 3 and saves: 201, the draft stores it, the view shows SOP-12's title and revision 3
    public async Task FX16_44_AC1_GivenApprovedRevision_WhenSaved_ThenStoredAndViewNamesIt()
    {
        var x = await WorldAsync("r16-r5-pr1");
        var id = await F6.RecordOkAsync(x.W.Priya, Body(x, x.Rev3), "record with revision 3 as the method");
        Assert.Equal(x.Rev3.ToString(), await StoredAsync(x.W.Org, id));
        var ext = (await F6.ViewOkAsync(x.W.Priya, id))["extension"];
        Assert.Equal(x.Rev3.ToString(), R9Calc.S(ext, "procedureDocumentRevisionId"));
        Assert.Equal(x.Sop.ToString(), R9Calc.S(ext, "procedureDocumentId"));
        Assert.StartsWith(Sop, R9Calc.S(ext, "procedureDocumentTitle") ?? "(none)", StringComparison.Ordinal);
        Assert.Equal("3", R9Calc.S(ext, "procedureDocumentRevisionNo"));
    }

    [Fact] // FX16-44-AC1 (pin): no revision picked: the free text method stays, the new view fields are null
    public async Task FX16_44_AC1_GivenNoRevision_WhenSaved_ThenTextOnly()
    {
        var x = await WorldAsync("r16-r5-pr1n");
        var id = await F6.RecordOkAsync(x.W.Priya, Body(x, null), "record with the free text method only");
        var ext = (await F6.ViewOkAsync(x.W.Priya, id))["extension"];
        Assert.Equal("CAL-01 rev 3", R9Calc.S(ext, "procedureText"));
        Assert.Null(ext?["procedureDocumentRevisionId"]?.GetValue<string?>());
        Assert.True(ext?["procedureDocumentTitle"] is null, "no title without a revision");
    }

    [Fact] // FX16-44-AC2 (red first: accepted today): the draft revision 4 posted directly: 422 procedure_revision_invalid, nothing stored; a random id answers the SAME message
    public async Task FX16_44_AC2_GivenDraftRevision_WhenPosted_Then422SameTextAsAbsent()
    {
        var x = await WorldAsync("r16-r5-pr2");
        var draft = await InvalidAsync(await F6.RecordAsync(x.W.Priya, Body(x, x.Rev4)), "the draft revision 4");
        var absent = await InvalidAsync(await F6.RecordAsync(x.W.Priya, Body(x, Guid.CreateVersion7())), "an absent revision id");
        Assert.Equal(absent, draft);
        Assert.Equal(0L, await RecordsAsync(x.W.Org, x.Th12.Id));
    }

    [Fact] // FX16-44-AC2 (red first: accepted today): Rae (documents.view at Plant 1 only) posts a revision of a document on a Plant 2 asset: 422 with the same message; control: Rae with SOP-12 revision 3 (Plant 1) saves
    public async Task FX16_44_AC2_GivenDocumentAtUnseenSite_WhenPosted_Then422AndControl()
    {
        var x = await WorldAsync("r16-r5-pr2s");
        var rae = await R4P.PersonAsync(fx, x.W.X, "Rae", [x.W.Plant1], RecorderVerbs);
        var far = await E.AssetAsync(fx, x.W, "Plant 2 bench", "GB-21", x.W.Plant2);
        var farDoc = await R5.DocumentAsync(fx, x.W.X, far.Id, "Plant 2 gauge method " + Hex(4));
        var farRev = await R12Proc.RevisionIdAsync(fx, x.W.Org, farDoc, 1);
        var hidden = await InvalidAsync(await F6.RecordAsync(rae.Client, Body(x, farRev)), "Rae posts a Plant 2 document's revision");
        var absent = await InvalidAsync(await F6.RecordAsync(rae.Client, Body(x, Guid.CreateVersion7())), "Rae posts an absent revision id");
        Assert.Equal(absent, hidden);
        Assert.Equal(0L, await RecordsAsync(x.W.Org, x.Th12.Id));
        var id = await F6.RecordOkAsync(rae.Client, Body(x, x.Rev3), "control: Rae records with SOP-12 revision 3");
        Assert.Equal(x.Rev3.ToString(), await StoredAsync(x.W.Org, id));
    }

    [Fact] // FX16-44-AC2 (red first: accepted today): a register document of a type made restricted (regulated_records.restricted_document_types) is hidden from Rae (not in a restricted role): 422 with the same message; control: Priya (Administrator, a restricted role by default) saves with it
    public async Task FX16_44_AC2_GivenRestrictedType_WhenRecorderPosts_Then422AndAdministratorSaves()
    {
        var x = await WorldAsync("r16-r5-pr2r");
        var rae = await R4P.PersonAsync(fx, x.W.X, "Rae", [x.W.Plant1], RecorderVerbs);
        await R15.RrOnAsync(fx, x.W.X);
        var type = await R5.ListValueAsync(fx, x.W.X, "Controlled document type", "calibration_method", "Calibration method");
        var registered = await R9Calc.OkAsync(await R5.RegisterAsync(x.W.Priya, R5.RegisterForm("Restricted gauge method " + Hex(4), type, null, x.W.PriyaId, 12, "2028-01-31")), "register the method");
        var regDoc = R9Calc.G(registered, "documentId") ?? R9Calc.Id(registered);
        var regRev = await R12Proc.RevisionIdAsync(fx, x.W.Org, regDoc, 1);
        await R15b.SettingAsync(x.W.X, "regulated_records.restricted_document_types", null, new[] { "calibration_method" }, "2027-03-02");

        var hidden = await InvalidAsync(await F6.RecordAsync(rae.Client, Body(x, regRev)), "Rae posts a restricted document's revision");
        var absent = await InvalidAsync(await F6.RecordAsync(rae.Client, Body(x, Guid.CreateVersion7())), "Rae posts an absent revision id");
        Assert.Equal(absent, hidden);
        Assert.Equal(0L, await RecordsAsync(x.W.Org, x.Th12.Id));
        var id = await F6.RecordOkAsync(x.W.Priya, Body(x, regRev), "control: Priya (restricted role) records with it");
        Assert.Equal(regRev.ToString(), await StoredAsync(x.W.Org, id));
    }

    [Fact] // FX16-44-AC2 (edit path, red first): the PUT of a draft with the draft revision 4 is refused the same way; the stored revision stays revision 3
    public async Task FX16_44_AC2_GivenEdit_WhenDraftRevision_Then422AndUnchanged()
    {
        var x = await WorldAsync("r16-r5-pr2e");
        var id = await F6.RecordOkAsync(x.W.Priya, Body(x, x.Rev3), "record with revision 3");
        await InvalidAsync(await F6.EditAsync(x.W.Priya, id, Body(x, x.Rev4)), "edit to the draft revision 4");
        Assert.Equal(x.Rev3.ToString(), await StoredAsync(x.W.Org, id));
    }

    [Fact] // FX16-44-AC3 (isolation, red first: today a 422 without the code): Bravo's approved revision id posted by Alpha's Priya: the same 422 procedure_revision_invalid and the same message as an absent id, nothing stored; control: Alpha's revision 3 saves
    public async Task FX16_44_AC3_GivenBravoRevision_WhenAlphaPosts_ThenSame422()
    {
        var x = await WorldAsync("r16-r5-pr3");
        var nadia = await E.BravoAsync(fx, "r16-r5-pr3");
        var bAsset = await E.AssetAsync(fx, nadia, "Bravo bench", "GB-B1");
        var bDoc = await R5.DocumentAsync(fx, nadia.X, bAsset.Id, "Bravo gauge method " + Hex(4));
        var bRev = await R12Proc.RevisionIdAsync(fx, nadia.Org, bDoc, 1);
        var foreign = await InvalidAsync(await F6.RecordAsync(x.W.Priya, Body(x, bRev)), "Alpha posts Bravo's revision");
        var absent = await InvalidAsync(await F6.RecordAsync(x.W.Priya, Body(x, Guid.CreateVersion7())), "Alpha posts an absent revision id");
        Assert.Equal(absent, foreign);
        Assert.Equal(0L, await RecordsAsync(x.W.Org, x.Th12.Id));
        Assert.DoesNotContain(bDoc.ToString(), foreign, StringComparison.OrdinalIgnoreCase);
        await F6.RecordOkAsync(x.W.Priya, Body(x, x.Rev3), "control: Alpha's own revision 3");
    }

    [Fact] // FX16-44-AC4 (replay, pin): the save sent twice with the same operation id: one record, the stored revision 3
    public async Task FX16_44_AC4_GivenReplay_WhenSavedTwice_ThenOneRecord()
    {
        var x = await WorldAsync("r16-r5-pr4");
        var op = Guid.NewGuid().ToString();
        var first = await F6.RecordAsync(x.W.Priya, Body(x, x.Rev3), op);
        var second = await F6.RecordAsync(x.W.Priya, Body(x, x.Rev3), op);
        await R9Calc.OkAsync(first, "first save");
        Assert.True(second.IsSuccessStatusCode, $"the replay answers the first result: {await R5Cal.ShowAsync(second)}");
        Assert.Equal(1L, await RecordsAsync(x.W.Org, x.Th12.Id));
    }

    [Fact] // FX16-44-AC4 (pin, RS-R5-5 "old records stay readable"): a record saved with a register document's revision, whose type is restricted afterwards, still reads for Rae (inventory.view) with its stored revision id; no re-check on read
    public async Task FX16_44_AC4_GivenRevisionHiddenLater_WhenRead_ThenStillReads()
    {
        var x = await WorldAsync("r16-r5-pr4h");
        var rae = await R4P.PersonAsync(fx, x.W.X, "Rae", [x.W.Plant1], RecorderVerbs);
        await R15.RrOnAsync(fx, x.W.X);
        var type = await R5.ListValueAsync(fx, x.W.X, "Controlled document type", "calibration_method", "Calibration method");
        var registered = await R9Calc.OkAsync(await R5.RegisterAsync(x.W.Priya, R5.RegisterForm("Later restricted method " + Hex(4), type, null, x.W.PriyaId, 12, "2028-01-31")), "register the method");
        var regRev = await R12Proc.RevisionIdAsync(fx, x.W.Org, R9Calc.G(registered, "documentId") ?? R9Calc.Id(registered), 1);
        var id = await F6.RecordOkAsync(rae.Client, Body(x, regRev), "Rae records while the type is not restricted");
        await R15b.SettingAsync(x.W.X, "regulated_records.restricted_document_types", null, new[] { "calibration_method" }, "2027-03-02");
        var view = await F6.ViewOkAsync(rae.Client, id);
        Assert.Equal(regRev.ToString(), R9Calc.S(view["extension"], "procedureDocumentRevisionId"));
    }
}
