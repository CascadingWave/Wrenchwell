using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run8;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Proc;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1d, point-of-work access and training records (SAF-22, SAF-34; Addendum S8, S9, S28; F519, F548), red first, on the SHIPPED energy
/// control pack. The scan lists the procedures of the asset with the revision in force; the print page and the PDF export of a revision are
/// audited and carry the newer-revision banner (approved revisions only); the mobile feed's loto items carry revisionNo, effectiveDate,
/// syncedAt and newerRevisionApproved (server half; the device behaviour is an owed human check, F548). A training record is a qualification
/// scoped to the document and revision with its trainer; the certificate page is audited and says "Training record". Contract:
/// R12ProcSupport.cs P7, P8.
/// </summary>
public sealed class R1AccessTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Feb15 = R5.Chi(2027, 2, 15, 9);

    private sealed record Point(Lib L, Guid Doc, Guid Wo);

    /// <summary>LOTO-PRESS-3 revisions 1 to 3 approved (revision 3 effective 2027-04-12), linked to Press 3; WO-1042 on Press 3 acknowledged by Luis 2027-04-13 (pinned to 3).</summary>
    private async Task<Point> SetupAsync(string key, bool acknowledge = true)
    {
        var l = await LibAsync(fx, key, Feb15);
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15, Mar1, Apr12);
        await R12Rec.CreatedAsync(await LinkAssetAsync(l.Marcus.Client, doc, l.Press3), "link LOTO-PRESS-3 to Press 3");
        Now = Apr13.AddMinutes(-30);
        var wo = await OrderOnAsync(fx, l.X, l.Press3, "WO-1042 replace platen seal");
        if (acknowledge)
        {
            Now = Apr13;
            await R9Calc.OkAsync(await AckAsync(l.Luis.Client, wo), "Luis acknowledges (pins revision 3)");
        }

        return new Point(l, doc, wo);
    }

    private async Task ApproveFourAsync(Point p)
    {
        Now = R5.Chi(2027, 4, 19, 9);
        await DraftAsync(p.L, p.Doc, "Revision 4 (QA)");
        Now = Apr20;
        await R9Calc.OkAsync(await ApproveAsync(fx, p.L.Dana.Client, p.Doc, 4), "revision 4 approved 2027-04-20");
    }

    // ============================================================================ SAF-22

    [Fact] // SAF-22-AC1 (source acceptance): Luis scans Press 3: "LOTO-PRESS-3, revision 3, effective 2027-04-12"; the print page of revision 3 (from WO-1042) shows Revision 3, Effective 2027-04-12 and the isolation points; assets.documentrevision.printed is written once naming the work order
    public async Task SAF22_AC1_GivenPinnedOrder_WhenScanAndPrint_ThenRevisionShownAndPrintAudited()
    {
        var p = await SetupAsync("p22-ac1");
        var proc = Assert.Single(await ScanProceduresAsync(p.L.Luis.Client, p.L.Press3));
        Assert.Equal(("LOTO-PRESS-3", 3, "2027-04-12"), (R9Calc.S(proc, "identifier"), (int?)proc["revisionNo"] ?? 0, R9Calc.S(proc, "effectiveDate")));
        Assert.Equal(p.Doc, R9Calc.G(proc, "documentId"));

        var page = await R9Calc.OkAsync(await PrintAsync(p.L.Luis.Client, p.Doc, 3, p.Wo), "print page of revision 3");
        Assert.Equal((3, "2027-04-12"), ((int?)page["revisionNo"] ?? 0, R9Calc.S(page, "effectiveDate")));
        var points = page["isolationPoints"] as JsonArray;
        Assert.True(points is not null && points.Count == 2, $"the print page lists the isolation points: {page.ToJsonString()}");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, p.L.X.Org, Printed));
        Assert.Contains(p.Wo.ToString(), await R4P.AuditTextAsync(fx, p.L.X.Org, Printed), StringComparison.Ordinal);
    }

    [Fact] // SAF-22-AC2 / F519: WO pinned to revision 3, revision 4 approved 2027-04-20: the panel and the print page of revision 3 both show "A newer revision (4, effective 2027-04-20) has been approved"; the pin is unchanged; a later draft 5 changes nothing
    public async Task SAF22_AC2_GivenNewerApproved_WhenPanelAndPrintRead_ThenBannerPinUnchanged()
    {
        var p = await SetupAsync("p22-ac2");
        var rev3 = await RevisionIdAsync(fx, p.L.X.Org, p.Doc, 3);
        await ApproveFourAsync(p);
        await DraftAsync(p.L, p.Doc, "Revision 5 draft (QA)");
        const string banner = "A newer revision (4, effective 2027-04-20) has been approved";
        var view = await ViewAsync(p.L.Luis.Client, p.Wo);
        Assert.Contains(banner, view["safety"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(banner, (await R9Calc.OkAsync(await PrintAsync(p.L.Luis.Client, p.Doc, 3, p.Wo), "print revision 3")).ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(rev3, await PinAsync(fx, p.L.X.Org, p.Wo));
        Assert.DoesNotContain("A newer revision (5", view.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // SAF-22-AC3 (server half, S28, F548): a mobile technician assigned WO-1042 (pinned to revision 3): after revision 4 is approved the change feed's loto item carries revisionNo 3, effectiveDate 2027-04-12, newerRevisionApproved true and syncedAt; the device warning itself is an owed human check
    public async Task SAF22_AC3_GivenNewerApproved_WhenMobileFeedRead_ThenProcedureFields()
    {
        var p = await SetupAsync("p22-ac3");
        var mobile = await R8.EnrolledUserAsync(fx, p.L.X.Org, p.L.X.O.Org.Code, "r12d-" + Hex(6), BaselineRoles.Technician, [p.L.X.South]);
        var session = await R8.MobileSignInAsync(fx, p.L.X.O.Org.Code, mobile);
        await R9Calc.OkAsync(await MoveAsync(p.L.X.AdminA, p.Wo, "approve"), "approve WO-1042");
        await R9Calc.OkAsync(await AssignAsync(p.L.X.AdminA, p.Wo, mobile.Id, ack: true, reason: "Mobile technician on shift (QA)"), "assign to the mobile technician");
        Now = Apr13.AddMinutes(25);
        // REG-R12-06 (Developer correction, R1d build): the order is assigned to the mobile technician, so Run 3 WO9 lets only an assignee or a
        // holder of work_orders.assign start it (Luis is neither: 403 wo_start_not_assignee); administrator A starts it (the scenario needs a
        // started order on revision 3; the feed assertions are unchanged)
        await R9Calc.OkAsync(await MoveAsync(p.L.X.AdminA, p.Wo, "start"), "start");
        await ApproveFourAsync(p);

        var res = await R8.BearerAsync(fx, session.AccessToken, HttpMethod.Get, "/api/v1/mobile/sync/changes?collection=work_order");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"change feed: {(int)res.StatusCode} {text}");
        var row = R9Calc.Items(JsonNode.Parse(text)).SingleOrDefault(r => R9Calc.S(r, "id") == p.Wo.ToString());
        Assert.True(row is not null, $"WO-1042 is in the mobile technician's feed: {text}");
        var loto = (row!["detail"]?["safety"]?["items"] as JsonArray)?.OfType<JsonObject>().SingleOrDefault(i => R9Calc.S(i, "kind") == "loto");
        Assert.True(loto is not null, $"the feed carries the loto item: {row.ToJsonString()}");
        Assert.Equal((3, "2027-04-12", true), ((int?)loto!["revisionNo"] ?? 0, R9Calc.S(loto, "effectiveDate"), (bool?)loto["newerRevisionApproved"] ?? false));
        Assert.False(string.IsNullOrEmpty(R9Calc.S(loto, "syncedAt")), $"syncedAt is carried: {loto.ToJsonString()}");
    }

    [Fact] // SAF-22-AC4: Press 9 with no linked procedure scans with an empty procedures[] (no error); a user without documents.view requesting the print page is 403; a print of a revision that does not exist is 404
    public async Task SAF22_AC4_GivenNoProcedureOrNoAccess_WhenScanAndPrint_ThenEmpty403And404()
    {
        var p = await SetupAsync("p22-ac4", acknowledge: false);
        var press9 = await R2Pack.AssetAsync(fx, p.L.X, p.L.X.South, "Press 9", "PR9");
        Assert.Empty(await ScanProceduresAsync(p.L.Luis.Client, press9));
        var noDocs = await R4P.PersonAsync(fx, p.L.X, "Nadia", [p.L.X.South], "assets.view", "work_orders.view");
        Assert.Equal(HttpStatusCode.Forbidden, (await PrintAsync(noDocs.Client, p.Doc, 3)).StatusCode);
        await R12Rec.NotFoundAsync(await PrintAsync(p.L.Luis.Client, p.Doc, 9), "a revision that does not exist");
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, p.L.X.Org, Printed));
    }

    [Fact] // SAF-22-AC5 / A10: an Alpha user outside Plant 1 and a Bravo user requesting the print page and the export get the unknown-id 404 body; NC1 Luis prints (200); NC2 Luis exports (200, application/pdf)
    public async Task SAF22_AC5_GivenAlphaProcedure_WhenOutOfSiteAndBravoPrintOrExport_Then404AndNc()
    {
        var b = await R12Pack.OrgAsync(fx, "rd-p22-ac5-b", Apr12);
        var p = await SetupAsync("p22-ac5", acknowledge: false);
        foreach (var (who, c) in new[] { ("out-of-site", p.L.X.OutOfSite), ("Bravo", b.AdminA) })
        {
            Assert.Equal(await R12Rec.NotFoundAsync(await PrintAsync(c, Guid.CreateVersion7(), 3), $"{who}: print of a random document"),
                await R12Rec.NotFoundAsync(await PrintAsync(c, p.Doc, 3), $"{who}: print of Alpha's revision"));
            Assert.Equal(await R12Rec.NotFoundAsync(await ExportAsync(c, Guid.CreateVersion7(), 3), $"{who}: export of a random document"),
                await R12Rec.NotFoundAsync(await ExportAsync(c, p.Doc, 3), $"{who}: export of Alpha's revision"));
        }

        await R9Calc.OkAsync(await PrintAsync(p.L.Luis.Client, p.Doc, 3), "NC1: Luis prints");
        var export = await ExportAsync(p.L.Luis.Client, p.Doc, 3);
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        Assert.Equal("application/pdf", export.Content.Headers.ContentType?.MediaType);
    }

    [Fact] // SAF-22-AC6 / A9: with assets.documentrevision.exported refused at the database no file is returned; on success one row names the user and the revision
    public async Task SAF22_AC6_GivenExportAuditFails_WhenExported_ThenNoFileThenOneRow()
    {
        var p = await SetupAsync("p22-ac6", acknowledge: false);
        var res = await R9Calc.WithAuditRefusedAsync(fx, p.L.X.Org, Exported, () => ExportAsync(p.L.Luis.Client, p.Doc, 3));
        Assert.False(res.IsSuccessStatusCode, $"export with its audit refused: {(int)res.StatusCode}");
        Assert.NotEqual("application/pdf", res.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.OK, (await ExportAsync(p.L.Luis.Client, p.Doc, 3)).StatusCode);
        var rows = await R9Calc.AuditPayloadsAsync(fx, p.L.X.Org, Exported, await RevisionIdAsync(fx, p.L.X.Org, p.Doc, 3));
        var all = await R4P.AuditTextAsync(fx, p.L.X.Org, Exported);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, p.L.X.Org, Exported));
        Assert.Contains(p.L.Luis.Id.ToString(), all, StringComparison.Ordinal);
        Assert.True(rows.Count == 1 || all.Contains("\"revision_no\": 3", StringComparison.Ordinal), $"the row names revision 3: {all}");
    }

    // ============================================================================ SAF-34

    private sealed record Records(Lib L, Guid Doc, R2Pack.Person Eva);

    private async Task<Records> RecordsAsync(string key)
    {
        var l = await LibAsync(fx, key, Feb15);
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15, Mar1, Apr12);
        var eva = await R4P.PersonAsync(fx, l.X, "Eva", [l.X.South], "qualifications.view", "qualifications.create", "qualifications.edit", "documents.view");
        return new Records(l, doc, eva);
    }

    private static Task<HttpResponseMessage> CertificateAsync(ApiClient c, Guid q) => c.GetAsync($"{ApiV1}/qualifications/{q}/certificate");

    [Fact] // SAF-34-AC1 (source acceptance): on 2027-04-20 Eva records Luis as authorized, trained on revision 3 by Eva: scope document, revision 3, role authorized, issued 2027-04-20, trainer Eva; the certificate shows employee, role, procedure, revision 3, date and trainer under "Training record" (never "certified"); identity.qualification.certificate_printed once; by-scope lists Luis for revision 3
    public async Task SAF34_AC1_GivenTrainingRecord_WhenCertificateOpened_ThenFieldsAuditAndByScope()
    {
        var r = await RecordsAsync("p34-ac1");
        Now = Apr20;
        var q = await ScopedAsync(fx, r.L, r.L.Luis.Id, r.Doc, 3, "authorized", "2027-04-20", r.Eva.Client, trainer: r.Eva.Id);
        var page = await R9Calc.OkAsync(await CertificateAsync(r.Eva.Client, q), "the certificate page");
        Assert.Equal(r.L.Luis.Name, R9Calc.S(page, "employeeName"));
        Assert.Equal(("authorized", "LOTO-PRESS-3", 3, "2027-04-20", r.Eva.Name), (R9Calc.S(page, "roleCode"), R9Calc.S(page, "procedureIdentifier"), (int?)page["revisionNo"] ?? 0,
            R9Calc.S(page, "issuedOn"), R9Calc.S(page, "trainerName")));
        Assert.Equal("Training record", R9Calc.S(page, "heading"));
        Assert.DoesNotContain("certif", page.ToJsonString().Replace("certificate", string.Empty, StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, r.L.X.Org, CertificatePrinted, q));
        Assert.Contains(r.L.Luis.Id, await R4P.ByScopeUsersAsync(r.Eva.Client, "document", r.Doc, 3, "2027-04-20"));
    }

    [Fact] // SAF-34-AC2: Ana authorized on revision 2; her role changed to affected on 2027-05-03 with the outside trainer "R. Morales, Safety Training Co." in basis: a NEW qualification (affected) exists, the authorized one has ended_on 2027-05-03 and is kept; both certificates print
    public async Task SAF34_AC2_GivenRoleChange_WhenChanged_ThenNewRecordOldEndedBothPrint()
    {
        var r = await RecordsAsync("p34-ac2");
        var ana = await R2Pack.BaselinePersonAsync(fx, r.L.X, BaselineRoles.Technician, "Ana", r.L.X.South);
        var old = await ScopedAsync(fx, r.L, ana.Id, r.Doc, 2, "authorized", "2027-03-02", r.Eva.Client);
        Now = May3;
        var seen = await R4P.QualAsync(r.Eva.Client, old);
        var body = R4P.QualBody(await TypeIdAsync(fx, r.L.X.Org), "2027-05-03", null, "document", r.Doc, 2, "affected",
            new Dictionary<string, object?> { ["trainer_name"] = "R. Morales, Safety Training Co." }, rowVersion: (int)seen["rowVersion"]!);
        var changed = await R9Calc.OkAsync(await r.Eva.Client.PutAsync($"{R4P.Quals}/{old}", body), "change the role to affected");
        var fresh = R9Calc.Id(changed);
        Assert.NotEqual(old, fresh);
        var rows = await fx.AsAppAsync(r.L.X.Org, c => Sql.RowsAsync(c, """
            SELECT role_code || '|' || coalesce(ended_on::text, '') || '|' || coalesce(basis->>'trainer_name', '') FROM app.qualification WHERE user_id = @u AND scope_ref_id = @d ORDER BY created_at
            """, ("u", ana.Id), ("d", r.Doc)));
        Assert.Equal(["authorized|2027-05-03|", "affected||R. Morales, Safety Training Co."], rows);
        await R9Calc.OkAsync(await CertificateAsync(r.Eva.Client, old), "the ended record prints");
        await R9Calc.OkAsync(await CertificateAsync(r.Eva.Client, fresh), "the new record prints");
    }

    [Fact] // SAF-34-AC3: role "supervisor" is 422 role_code_invalid; a document of organization Bravo is 404; nothing is written
    public async Task SAF34_AC3_GivenBadRoleOrForeignDocument_WhenRecorded_Then422Or404AndNothing()
    {
        var b = await R12Pack.OrgAsync(fx, "rd-p34-ac3-b", Mar1);
        var bravoAsset = await R2Pack.AssetAsync(fx, b, b.South, "Bravo press", "BP");
        var bravoDoc = await R5.DocumentAsync(fx, b, bravoAsset, "Bravo procedure");
        var r = await RecordsAsync("p34-ac3");
        var type = await TypeIdAsync(fx, r.L.X.Org);
        await R9Calc.RefusedAsync(await R4P.AddQualAsync(r.Eva.Client, r.L.Luis.Id, R4P.QualBody(type, "2027-04-20", null, "document", r.Doc, 3, "supervisor")), 422, RoleCodeInvalid, null,
            "role supervisor");
        await R12Rec.NotFoundAsync(await R4P.AddQualAsync(r.Eva.Client, r.L.Luis.Id, R4P.QualBody(type, "2027-04-20", null, "document", bravoDoc, 1, "authorized")), "Bravo's document");
        Assert.Equal(0L, await fx.CountAsync(r.L.X.Org, "SELECT count(*) FROM app.qualification WHERE user_id = @u", ("u", r.L.Luis.Id)));
    }

    [Fact] // SAF-34-AC4 / A10: Bravo's administrator asking for the certificate of Alpha's qualification gets the unknown-id 404 body and an empty by-scope list; NC1 Eva prints (200); NC2 Eva creates a record (201)
    public async Task SAF34_AC4_GivenAlphaRecord_WhenBravoPrintsAndLists_Then404EmptyAndNc()
    {
        var b = await R12Pack.OrgAsync(fx, "rd-p34-ac4-b", Apr12);
        var r = await RecordsAsync("p34-ac4");
        Now = Apr20;
        var q = await ScopedAsync(fx, r.L, r.L.Luis.Id, r.Doc, 3, "authorized", "2027-04-20", r.Eva.Client, trainer: r.Eva.Id);
        Assert.Equal(await R12Rec.NotFoundAsync(await CertificateAsync(b.AdminA, Guid.CreateVersion7()), "a random qualification"),
            await R12Rec.NotFoundAsync(await CertificateAsync(b.AdminA, q), "Bravo prints Alpha's record"));
        Assert.Empty(await R9Calc.ListAsync(b.AdminA, R4P.ByScopePath("document", r.Doc, 3, "2027-04-20")));
        await R9Calc.OkAsync(await CertificateAsync(r.Eva.Client, q), "NC1: Eva prints");
        await ScopedAsync(fx, r.L, r.L.Marcus.Id, r.Doc, 3, "affected", "2027-04-20", r.Eva.Client); // NC2
    }

    [Fact] // SAF-34-AC5 / A9: with identity.qualification.certificate_printed refused at the database no page is returned; on success one row names the user and the qualification
    public async Task SAF34_AC5_GivenPrintAuditFails_WhenOpened_ThenNoPageThenOneRow()
    {
        var r = await RecordsAsync("p34-ac5");
        Now = Apr20;
        var q = await ScopedAsync(fx, r.L, r.L.Luis.Id, r.Doc, 3, "authorized", "2027-04-20", r.Eva.Client, trainer: r.Eva.Id);
        var res = await R9Calc.WithAuditRefusedAsync(fx, r.L.X.Org, CertificatePrinted, () => CertificateAsync(r.Eva.Client, q));
        Assert.False(res.IsSuccessStatusCode, $"certificate with its audit refused: {(int)res.StatusCode}");
        Assert.DoesNotContain("Training record", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await R9Calc.OkAsync(await CertificateAsync(r.Eva.Client, q), "the certificate with the audit writable");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, r.L.X.Org, CertificatePrinted, q));
        Assert.Contains(r.Eva.Id.ToString(), await R4P.AuditTextAsync(fx, r.L.X.Org, CertificatePrinted, q), StringComparison.Ordinal);
    }
}
