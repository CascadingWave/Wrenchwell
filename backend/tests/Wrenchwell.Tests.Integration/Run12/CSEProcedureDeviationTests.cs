using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 Compliance/Security fix loop (QA30 writer D, red first; head 3b26a0b9): gate4\cse_report.md CSE-10, CSE-19 and the procedure
/// print item of CSE-33, under the Developer rulings F1062 (CSE-19). QA contract (each lives here once; the Developer honours it or raises it):
/// D10a. (red) Bao (pack_records.edit, no pack_records.approve) PATCHes an open deviation entry to accepted through the GENERIC route
///       PATCH /pack-records/{insp}/entries/{dev}/status: refused (403, 409 or 422 - not 2xx), the entry stays open (today 200 accepted,
///       bypassing ResolveAsync's approve check, DeviationService.cs:113-124; the kind has no dedicated_route, safety_energy_control.pack.json:260-270).
/// D10b. (red, sibling: after the lock) the same generic PATCH after certification (the kind is post_lock) is refused the same way.
/// D10c. (red, sibling: the generic POST) POST /pack-records/{insp}/entries {entryKind: deviation} on a record whose deviations_found is no is
///       refused (403, 409 or 422) and stores no deviation (today 201: the SAF-31 check of DeviationService.RecordAsync is skipped).
/// D10d. (guard) the dedicated routes keep working after the fix: Priti (approve) accepts and Bao closes through POST .../deviations/{id}/resolve.
/// D10x. (guard, cross-org) Bravo's administrator gets the unknown-id 404 body on the generic PATCH and POST; the entry stays open.
/// D19a. (red, F1062) Marcus uploads draft revision 2; Bea (documents.approve plus the author verbs) edits the draft header (she is its last
///       editor) and approves: 409 document_approver_must_differ, the revision stays draft, no signature (today 200, Documents.cs:318 compares
///       the uploader only).
/// D19b. (red, F1062 assumption A2: "last editor" covers the header's entries) Bea adds an isolation point to the draft header only, then
///       approves: 409 document_approver_must_differ.
/// D19c. (red, sibling: the pre-permission check EnsureNotUploaderAsync, Documents.cs:433-446, the route filter) Eli (the author verbs, NO
///       documents.approve) edits the draft header and approves: 409 document_approver_must_differ by name, as the uploader is told today
///       (today 403) - assumption A3.
/// D19d. (guard) Dana, who never wrote the draft, approves it (200); Marcus (the uploader) still gets 409.
/// D19x. (guard, cross-org) Bravo's administrator approving Alpha's draft gets the unknown-document 404 body; the revision stays draft.
/// P33a. (red, CSE-33 procedure print) Luis (technician at South, documents.view) prints revision 1 with ?workOrderId= of a Main Plant work
///       order he cannot view: the same answer as an unknown work order id (404), and no assets.documentrevision.printed row naming that order
///       (today 200 and the id is echoed in the audit row, Procedures.cs:249).
/// P33b. (guard, sibling) with a South work order the print answers 200 and the audit row names it.
/// P33x. (guard, cross-org) a Bravo work order id answers as an unknown id; Bravo's administrator printing Alpha's procedure gets the 404 body.
/// Synthetic data; fixed instants (R12Proc Feb15/Apr10/Apr12, R12Insp Feb10) through R9Clk.Now.
/// </summary>
public sealed class CSEProcedureDeviationTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Feb10 = R12Insp.Chi(2027, 2, 10, 13, 30);
    private static readonly DateTimeOffset Feb15 = R5.Chi(2027, 2, 15, 9);

    private static bool Refused(HttpResponseMessage r) => (int)r.StatusCode is 403 or 409 or 422;

    private static async Task RefusedAsync(HttpResponseMessage r, string what)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(Refused(r), $"{what}: refused with 403, 409 or 422 (not {(int)r.StatusCode}): {body}");
    }

    private static void Yes(Dictionary<string, object?> f)
    {
        f["deviations_found"] = "yes";
        f["result"] = "deviations_found";
    }

    private static async Task<Guid> DeviationOkAsync(R12Insp.World w, Guid rec) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await R12Insp.DeviationAsync(w.Bao.Client, rec, "Step 6 lockout point missing from procedure"), "Bao records D1"));

    private static Task<HttpResponseMessage> GenericStatusAsync(ApiClient c, Guid rec, Guid entry, string to) =>
        R12Rec.EntryStatusAsync(c, rec, entry, new { status = to, reason = "Interim signage fitted (QA30 generic route)" });

    private static Dictionary<string, object?> DeviationEntry() =>
        R12Rec.EntryBody("deviation", new() { ["description"] = "Generic-route deviation (QA30)", ["category"] = "other" });

    // ================================================================================= CSE-10

    [Fact] // D10a (red): Bao (edit, no approve) accepts an open deviation through the generic entry status route -> refused, the entry stays open (today 200 accepted)
    public async Task CSE10_GivenEditorWithoutApprove_WhenGenericPatchAccepted_ThenRefusedAndOpen()
    {
        var w = await R12Insp.WorldAsync(fx, "c10a");
        var rec = await R12Insp.RecordAsync(w, Feb10, Yes);
        var d1 = await DeviationOkAsync(w, rec);
        await RefusedAsync(await GenericStatusAsync(w.Bao.Client, rec, d1, "accepted"), "D10a: Bao accepts D1 through the generic route");
        Assert.Equal($"{d1}|open", (await R12Insp.DeviationRowsAsync(fx, w.Org, rec)).Single());
    }

    [Fact] // D10b (red, sibling: after the lock): the generic PATCH accepted on a certified inspection (post_lock kind) is refused the same way; the entry stays open
    public async Task CSE10_GivenCertifiedInspection_WhenGenericPatchAccepted_ThenRefusedAndOpen()
    {
        var w = await R12Insp.WorldAsync(fx, "c10b");
        var rec = await R12Insp.CertifiedAsync(fx, w, Feb10);
        var d1 = await DeviationOkAsync(w, rec);
        Assert.Equal("locked", (await R12Rec.LockRowAsync(fx, w.Org, rec)).Status); // set-up premise
        await RefusedAsync(await GenericStatusAsync(w.Bao.Client, rec, d1, "accepted"), "D10b: Bao accepts D1 after certification through the generic route");
        Assert.Equal($"{d1}|open", (await R12Insp.DeviationRowsAsync(fx, w.Org, rec)).Single());
    }

    [Fact] // D10c (red, sibling: the generic POST): a deviation entry posted through POST .../entries while deviations_found is no is refused; no deviation stored (today 201)
    public async Task CSE10_GivenDeviationsFoundNo_WhenGenericEntryPosted_ThenRefusedNothingStored()
    {
        var w = await R12Insp.WorldAsync(fx, "c10c");
        var rec = await R12Insp.RecordAsync(w, Feb10);
        Assert.NotEqual("yes", R2Pack.Field(await R2Pack.GetAsync(w.Bao.Client, rec), "deviations_found")); // set-up premise
        await RefusedAsync(await R12Rec.EntryAsync(w.Bao.Client, rec, DeviationEntry()), "D10c: Bao posts a deviation through the generic entries route");
        Assert.Empty(await R12Insp.DeviationRowsAsync(fx, w.Org, rec));
    }

    [Fact] // D10d (guard): the dedicated routes keep working - Bao closes D1 and Priti (approve) accepts D2 through POST .../deviations/{id}/resolve
    public async Task CSE10_GivenDedicatedRoute_WhenResolved_ThenClosedAndAccepted()
    {
        var w = await R12Insp.WorldAsync(fx, "c10d");
        var rec = await R12Insp.RecordAsync(w, Feb10, Yes);
        var d1 = await DeviationOkAsync(w, rec);
        var d2 = R9Calc.Id(await R12Rec.CreatedAsync(await R12Insp.DeviationAsync(w.Bao.Client, rec, "Step 9 verification missing"), "Bao records D2"));
        await R9Calc.OkAsync(await R12Insp.ResolveAsync(w.Bao.Client, rec, d1, "closed", "Procedure step 6 added in revision 2 draft"), "Bao closes D1");
        await R9Calc.OkAsync(await R12Insp.ResolveAsync(w.Priti.Client, rec, d2, "accepted", "Interim signage fitted, revision 2 due"), "Priti accepts D2");
        Assert.Equal([$"{d1}|closed", $"{d2}|accepted"], await R12Insp.DeviationRowsAsync(fx, w.Org, rec));
    }

    [Fact] // D10x (guard, cross-org): Bravo's administrator on the generic PATCH and POST of Alpha's inspection gets the unknown-id 404 body; the entry stays open
    public async Task CSE10_CrossOrg_GivenBravo_WhenGenericPatchOrPost_Then404AndUnchanged()
    {
        var w = await R12Insp.WorldAsync(fx, "c10x");
        var rec = await R12Insp.RecordAsync(w, Feb10, Yes);
        var d1 = await DeviationOkAsync(w, rec);
        var bravo = await R12Pack.OrgAsync(fx, "c10x-bravo", Now);
        var unknownPatch = await R12Rec.NotFoundAsync(await GenericStatusAsync(bravo.AdminA, Guid.CreateVersion7(), Guid.CreateVersion7(), "accepted"), "Bravo PATCH a random record");
        Assert.Equal(unknownPatch, await R12Rec.NotFoundAsync(await GenericStatusAsync(bravo.AdminA, rec, d1, "accepted"), "Bravo PATCH Alpha's deviation"));
        var unknownPost = await R12Rec.NotFoundAsync(await R12Rec.EntryAsync(bravo.AdminA, Guid.CreateVersion7(), DeviationEntry()), "Bravo POST on a random record");
        Assert.Equal(unknownPost, await R12Rec.NotFoundAsync(await R12Rec.EntryAsync(bravo.AdminA, rec, DeviationEntry()), "Bravo POST on Alpha's inspection"));
        Assert.Equal($"{d1}|open", (await R12Insp.DeviationRowsAsync(fx, w.Org, rec)).Single());
    }

    // ================================================================================= CSE-19 (F1062)

    private sealed record Draft(R12Proc.Lib L, Guid Doc, Guid Header2, R2Pack.Person Bea, R2Pack.Person Eli);

    /// <summary>LOTO-PRESS-3 revision 1 approved 2027-02-15; Marcus drafts revision 2 on 2027-04-10; Bea (author verbs + documents.approve) and Eli (author verbs only).</summary>
    private async Task<Draft> DraftAsync(string key)
    {
        var l = await R12Proc.LibAsync(fx, key, Feb15);
        var bea = await R4P.PersonAsync(fx, l.X, "Bea", [l.X.South], [.. R12Proc.AuthorVerbs, "documents.approve"]);
        var eli = await R4P.PersonAsync(fx, l.X, "Eli", [l.X.South], R12Proc.AuthorVerbs);
        var (doc, _) = await R12Proc.ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15);
        Now = R12Proc.Apr10;
        var (no, header2) = await R12Proc.DraftAsync(l, doc, "Revision 2: added IP-3 air drop (QA30)");
        Assert.Equal(2, no);
        return new Draft(l, doc, header2, bea, eli);
    }

    private static Task<HttpResponseMessage> EditHeaderAsync(Draft d, R2Pack.Person by) =>
        R12Proc.PatchHeaderAsync(by.Client, d.Header2, R12Proc.HeaderFields("LOTO-PRESS-3", d.L.Dana.Id, f => f["release_steps"] = $"Release steps rewritten by {by.Name} (QA30 synthetic)"));

    private async Task DraftUnchangedAsync(Draft d, long signatures, string what)
    {
        Assert.True((await R12Proc.RevRowAsync(fx, d.L.X.Org, d.Doc, 2)).StartsWith("draft|", StringComparison.Ordinal), $"{what}: revision 2 stays draft");
        Assert.Equal(signatures, await R12Proc.SignaturesOfAsync(fx, d.L.X.Org, d.Doc));
    }

    [Fact] // D19a (red, F1062): Bea edits the draft header (its last editor) and approves revision 2 -> 409 document_approver_must_differ; the revision stays draft, no signature (today 200)
    public async Task CSE19_GivenLastHeaderEditor_WhenApproves_Then409ApproverMustDiffer()
    {
        var d = await DraftAsync("c19a");
        await R9Calc.OkAsync(await EditHeaderAsync(d, d.Bea), "Bea edits the draft header");
        var signatures = await R12Proc.SignaturesOfAsync(fx, d.L.X.Org, d.Doc);
        Now = R12Proc.Apr12;
        await R9Calc.RefusedAsync(await R12Proc.ApproveAsync(fx, d.Bea.Client, d.Doc, 2), 409, R12Proc.ApproverMustDiffer, null, "D19a: Bea (last editor) approves revision 2");
        await DraftUnchangedAsync(d, signatures, "D19a");
    }

    [Fact] // D19b (red, F1062, assumption A2): Bea adds an isolation point to the draft header only, then approves -> 409 document_approver_must_differ (today 200)
    public async Task CSE19_GivenEntryWriterOfDraftHeader_WhenApproves_Then409ApproverMustDiffer()
    {
        var d = await DraftAsync("c19b");
        await R12Rec.CreatedAsync(await R12Proc.PointAsync(d.Bea.Client, d.Header2, "IP-3", "pneumatic", "Press 3 air drop, north wall", "Air isolation valve"), "Bea adds IP-3");
        var signatures = await R12Proc.SignaturesOfAsync(fx, d.L.X.Org, d.Doc);
        Now = R12Proc.Apr12;
        await R9Calc.RefusedAsync(await R12Proc.ApproveAsync(fx, d.Bea.Client, d.Doc, 2), 409, R12Proc.ApproverMustDiffer, null, "D19b: Bea (wrote the header's entries) approves revision 2");
        await DraftUnchangedAsync(d, signatures, "D19b");
    }

    [Fact] // D19c (red, sibling: the pre-permission check, assumption A3): Eli (no documents.approve) edits the draft header and approves -> 409 document_approver_must_differ by name (today 403)
    public async Task CSE19_GivenEditorWithoutApprove_WhenApproves_ThenToldByNameBeforePermission()
    {
        var d = await DraftAsync("c19c");
        await R9Calc.OkAsync(await EditHeaderAsync(d, d.Eli), "Eli edits the draft header");
        var signatures = await R12Proc.SignaturesOfAsync(fx, d.L.X.Org, d.Doc);
        Now = R12Proc.Apr12;
        await R9Calc.RefusedAsync(await R12Proc.ApproveAsync(fx, d.Eli.Client, d.Doc, 2), 409, R12Proc.ApproverMustDiffer, null, "D19c: Eli (editor, no approve) approves revision 2");
        await DraftUnchangedAsync(d, signatures, "D19c");
    }

    [Fact] // D19d (guard): Marcus (uploader) still 409; Dana, who never wrote the draft, approves revision 2 (200, approved)
    public async Task CSE19_GivenNonWriter_WhenApproves_ThenApprovedAndUploaderStillRefused()
    {
        var d = await DraftAsync("c19d");
        await R9Calc.OkAsync(await EditHeaderAsync(d, d.L.Marcus), "Marcus edits his own draft header");
        Now = R12Proc.Apr12;
        await R9Calc.RefusedAsync(await R12Proc.ApproveAsync(fx, d.L.Marcus.Client, d.Doc, 2), 409, R12Proc.ApproverMustDiffer, null, "D19d: the uploader approves");
        await R9Calc.OkAsync(await R12Proc.ApproveAsync(fx, d.L.Dana.Client, d.Doc, 2), "D19d: Dana approves revision 2");
        Assert.StartsWith("approved|", await R12Proc.RevRowAsync(fx, d.L.X.Org, d.Doc, 2), StringComparison.Ordinal);
    }

    [Fact] // D19x (guard, cross-org): Bravo's administrator approving Alpha's draft gets the unknown-document 404 body; revision 2 stays draft
    public async Task CSE19_CrossOrg_GivenBravo_WhenApproves_Then404AndDraft()
    {
        var d = await DraftAsync("c19x");
        var bravo = await R12Pack.OrgAsync(fx, "c19x-bravo", Now);
        var signatures = await R12Proc.SignaturesOfAsync(fx, d.L.X.Org, d.Doc);
        Now = R12Proc.Apr12;
        var unknown = await R12Rec.NotFoundAsync(await R12Proc.ApproveAsync(fx, bravo.AdminA, Guid.CreateVersion7(), 2), "Bravo approves a random document");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await R12Proc.ApproveAsync(fx, bravo.AdminA, d.Doc, 2), "Bravo approves Alpha's draft"));
        await DraftUnchangedAsync(d, signatures, "D19x");
    }

    // ================================================================================= CSE-33 procedure print

    private sealed record Print(R12Proc.Lib L, Guid Doc, Guid SouthWo, Guid MainWo);

    private async Task<Print> PrintWorldAsync(string key)
    {
        var l = await R12Proc.LibAsync(fx, key, Feb15);
        var (doc, _) = await R12Proc.ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15);
        var press7 = await R2Pack.AssetAsync(fx, l.X, l.X.Main, "Press 7", "PR7");
        var south = await R12Proc.OrderOnAsync(fx, l.X, l.Press3, "WO-2001 platen seal (South)");
        var main = await R12Proc.OrderOnAsync(fx, l.X, press7, "WO-2002 ram guide (Main Plant)");
        Now = Feb15.AddDays(1);
        return new Print(l, doc, south, main);
    }

    private Task<long> PrintedNamingAsync(Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND new_value::text LIKE '%' || @w || '%'", ("a", R12Proc.Printed), ("w", wo.ToString()));

    [Fact] // P33a (red): Luis prints revision 1 with a Main Plant work order he cannot view -> the unknown-work-order 404 body, no printed row naming it (today 200 and echoed)
    public async Task CSE33_GivenWorkOrderAtUnviewableSite_WhenPrinted_ThenSameAsUnknownAndNotEchoed()
    {
        var p = await PrintWorldAsync("c33p");
        Assert.Equal(HttpStatusCode.NotFound, (await p.L.Luis.Client.GetAsync($"{R12Proc.WorkOrders}/{p.MainWo}")).StatusCode); // set-up premise: Luis cannot view it
        var unknown = await R12Rec.NotFoundAsync(await R12Proc.PrintAsync(p.L.Luis.Client, p.Doc, 1, Guid.CreateVersion7()), "print with a random work order id");
        var res = await R12Proc.PrintAsync(p.L.Luis.Client, p.Doc, 1, p.MainWo);
        Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"P33a: print with the Main Plant order answers as an unknown id, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(res, "print with the Main Plant order"));
        Assert.Equal(0L, await PrintedNamingAsync(p.L.X.Org, p.MainWo));
    }

    [Fact] // P33b (guard, sibling): with the South work order the print answers 200 and the printed row names it
    public async Task CSE33_GivenWorkOrderAtOwnSite_WhenPrinted_Then200AndAudited()
    {
        var p = await PrintWorldAsync("c33s");
        var page = await R9Calc.OkAsync(await R12Proc.PrintAsync(p.L.Luis.Client, p.Doc, 1, p.SouthWo), "print with the South order");
        Assert.Equal(1, (int?)page["revisionNo"]);
        Assert.Equal(1L, await PrintedNamingAsync(p.L.X.Org, p.SouthWo));
    }

    [Fact] // P33x (guard, cross-org): a Bravo work order id answers as an unknown id, not echoed; Bravo's administrator printing Alpha's procedure gets the unknown-document 404 body
    public async Task CSE33_CrossOrg_GivenBravoOrderOrBravoCaller_WhenPrinted_Then404()
    {
        var p = await PrintWorldAsync("c33x");
        var bravo = await R12Pack.OrgAsync(fx, "c33x-bravo", Now);
        var bravoPress = await R2Pack.AssetAsync(fx, bravo, bravo.Main, "Bravo press", "BP1");
        var bravoWo = await R12Proc.OrderOnAsync(fx, bravo, bravoPress, "Bravo order (QA30)");
        var unknownWo = await R12Rec.NotFoundAsync(await R12Proc.PrintAsync(p.L.Luis.Client, p.Doc, 1, Guid.CreateVersion7()), "print with a random work order id");
        Assert.Equal(unknownWo, await R12Rec.NotFoundAsync(await R12Proc.PrintAsync(p.L.Luis.Client, p.Doc, 1, bravoWo), "print with Bravo's work order"));
        Assert.Equal(0L, await PrintedNamingAsync(p.L.X.Org, bravoWo));
        var unknownDoc = await R12Rec.NotFoundAsync(await R12Proc.PrintAsync(bravo.AdminA, Guid.CreateVersion7(), 1), "Bravo prints a random document");
        Assert.Equal(unknownDoc, await R12Rec.NotFoundAsync(await R12Proc.PrintAsync(bravo.AdminA, p.Doc, 1), "Bravo prints Alpha's procedure"));
    }
}
