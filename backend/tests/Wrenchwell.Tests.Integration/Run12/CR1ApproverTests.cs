using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 self-close review round 1 (QA31, red first; head 280d968f): code_review_r1_280d968f.json finding 8 under the Developer
/// disposition CR1-8, narrowed per F1097 ("only header created/updated and entry actor/creator count - StatusChangedBy alone no longer counts";
/// F1062 otherwise kept). Re-read on disk at the head: Documents.WroteDraftAsync (:445-454) also counts PackRecordEntry.StatusChangedBy == me
/// (:453). QA contract (each lives here once; the Developer honours it or raises it):
/// A8a. (red, F1097) Marcus uploads draft revision 2 of LOTO-PRESS-3 and adds isolation point IP-3 to its header; Bea (author verbs +
///      documents.approve) only withdraws IP-3 (PATCH .../entries/{id}/status, reason) - premise: the header's created_by and updated_by are not
///      Bea and Bea recorded no entry; Bea approves revision 2: 200 and the revision is approved - today 409 document_approver_must_differ.
/// A8b. (guard, sibling: the entry creator still counts) Bea adds IP-4 herself and withdraws it: 409 document_approver_must_differ, the revision
///      stays draft (as D19b; F1097 keeps the entry actor/creator).
/// A8c. (guard, sibling: the header editor still counts) Bea edits the header and also withdraws Marcus's IP-3: 409 document_approver_must_differ
///      (as D19a; F1062 kept for updated_by).
/// A8d. (guard, cross-org) Bravo's administrator moving the status of Alpha's IP-3 gets the unknown-id 404 body; IP-3 stays active.
/// Synthetic data; fixed instants (R12Proc Apr10/Apr12, Feb15) through R9Clk.Now.
/// </summary>
public sealed class CR1ApproverTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Feb15 = R5.Chi(2027, 2, 15, 9);
    private static readonly DateTimeOffset Apr11 = R5.Chi(2027, 4, 11, 9);

    private sealed record Draft(R12Proc.Lib L, Guid Doc, Guid Header2, Guid Ip3, R2Pack.Person Bea);

    /// <summary>LOTO-PRESS-3 revision 1 approved 2027-02-15; Marcus drafts revision 2 on 2027-04-10 and adds IP-3 to its header; Bea (author verbs + approve).</summary>
    private async Task<Draft> DraftAsync(string key)
    {
        var l = await R12Proc.LibAsync(fx, key, Feb15);
        var bea = await R4P.PersonAsync(fx, l.X, "Bea", [l.X.South], [.. R12Proc.AuthorVerbs, "documents.approve"]);
        var (doc, _) = await R12Proc.ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15);
        Now = R12Proc.Apr10;
        var (no, header2) = await R12Proc.DraftAsync(l, doc, "Revision 2: added IP-3 air drop (QA31)");
        Assert.Equal(2, no);
        var ip3 = R9Calc.Id(await R12Rec.CreatedAsync(await R12Proc.PointAsync(l.Marcus.Client, header2, "IP-3", "pneumatic", "Press 3 air drop, north wall", "Air isolation valve"),
            "Marcus adds IP-3"));
        return new Draft(l, doc, header2, ip3, bea);
    }

    private static Task<HttpResponseMessage> WithdrawAsync(ApiClient c, Guid header, Guid entry) =>
        R12Rec.EntryStatusAsync(c, header, entry, new { status = "withdrawn", reason = "Air drop is upstream of IP-2; not a separate point (QA31)" });

    /// <summary>"created_by|updated_by" of the header and the count of its entries recorded by <paramref name="who"/>.</summary>
    private async Task<(string Header, long Entries)> TouchesAsync(Draft d, Guid who) =>
        (Assert.Single(await fx.AsAppAsync(d.L.X.Org, c => Sql.RowsAsync(c, "SELECT created_by::text || '|' || updated_by::text FROM app.pack_record WHERE id = @r", ("r", d.Header2)))),
         await fx.CountAsync(d.L.X.Org, "SELECT count(*) FROM app.pack_record_entry WHERE pack_record_id = @r AND (actor_user_id = @u OR created_by = @u)", ("r", d.Header2), ("u", who)));

    private async Task DraftUnchangedAsync(Draft d, long signatures, string what)
    {
        Assert.True((await R12Proc.RevRowAsync(fx, d.L.X.Org, d.Doc, 2)).StartsWith("draft|", StringComparison.Ordinal), $"{what}: revision 2 stays draft");
        Assert.Equal(signatures, await R12Proc.SignaturesOfAsync(fx, d.L.X.Org, d.Doc));
    }

    [Fact] // A8a (red, F1097): Bea's only touch is withdrawing Marcus's IP-3 -> she may approve revision 2 (200, approved); today 409 document_approver_must_differ
    public async Task CR1_8_GivenApproverOnlyMovedEntryStatus_WhenApproves_ThenApproved()
    {
        var d = await DraftAsync("cr18a");
        Now = Apr11;
        await R9Calc.OkAsync(await WithdrawAsync(d.Bea.Client, d.Header2, d.Ip3), "Bea withdraws IP-3");
        var (header, entries) = await TouchesAsync(d, d.Bea.Id);
        Assert.DoesNotContain(d.Bea.Id.ToString(), header, StringComparison.OrdinalIgnoreCase); // premise: Bea neither created nor edited the header
        Assert.Equal(0L, entries); // premise: Bea recorded no entry
        Now = R12Proc.Apr12;
        await R9Calc.OkAsync(await R12Proc.ApproveAsync(fx, d.Bea.Client, d.Doc, 2), "A8a: Bea (status move only) approves revision 2");
        Assert.StartsWith("approved|", await R12Proc.RevRowAsync(fx, d.L.X.Org, d.Doc, 2), StringComparison.Ordinal);
    }

    [Fact] // A8b (guard, sibling): Bea records IP-4 herself and withdraws it -> 409 document_approver_must_differ; revision 2 stays draft
    public async Task CR1_8_Sibling_GivenApproverCreatedEntry_WhenApproves_Then409()
    {
        var d = await DraftAsync("cr18b");
        Now = Apr11;
        var ip4 = R9Calc.Id(await R12Rec.CreatedAsync(await R12Proc.PointAsync(d.Bea.Client, d.Header2, "IP-4", "electrical", "Press 3 control panel", "Panel disconnect"), "Bea adds IP-4"));
        await R9Calc.OkAsync(await WithdrawAsync(d.Bea.Client, d.Header2, ip4), "Bea withdraws IP-4");
        var signatures = await R12Proc.SignaturesOfAsync(fx, d.L.X.Org, d.Doc);
        Now = R12Proc.Apr12;
        await R9Calc.RefusedAsync(await R12Proc.ApproveAsync(fx, d.Bea.Client, d.Doc, 2), 409, R12Proc.ApproverMustDiffer, null, "A8b: Bea (entry creator) approves");
        await DraftUnchangedAsync(d, signatures, "A8b");
    }

    [Fact] // A8c (guard, sibling): Bea edits the header and withdraws IP-3 -> 409 document_approver_must_differ; revision 2 stays draft
    public async Task CR1_8_Sibling_GivenApproverEditedHeader_WhenApproves_Then409()
    {
        var d = await DraftAsync("cr18c");
        Now = Apr11;
        await R9Calc.OkAsync(await R12Proc.PatchHeaderAsync(d.Bea.Client, d.Header2,
            R12Proc.HeaderFields("LOTO-PRESS-3", d.L.Dana.Id, f => f["release_steps"] = "Release steps rewritten by Bea (QA31 synthetic)")), "Bea edits the header");
        await R9Calc.OkAsync(await WithdrawAsync(d.Bea.Client, d.Header2, d.Ip3), "Bea withdraws IP-3");
        var signatures = await R12Proc.SignaturesOfAsync(fx, d.L.X.Org, d.Doc);
        Now = R12Proc.Apr12;
        await R9Calc.RefusedAsync(await R12Proc.ApproveAsync(fx, d.Bea.Client, d.Doc, 2), 409, R12Proc.ApproverMustDiffer, null, "A8c: Bea (header editor) approves");
        await DraftUnchangedAsync(d, signatures, "A8c");
    }

    [Fact] // A8d (guard, cross-org): Bravo's administrator withdrawing Alpha's IP-3 gets the unknown-id 404 body; IP-3 stays active
    public async Task CR1_8_CrossOrg_GivenBravo_WhenMovesAlphaEntryStatus_Then404Unchanged()
    {
        var d = await DraftAsync("cr18x");
        var bravo = await R12Pack.OrgAsync(fx, "cr18x-bravo", Now);
        var unknown = await R12Rec.NotFoundAsync(await WithdrawAsync(bravo.AdminA, Guid.CreateVersion7(), Guid.CreateVersion7()), "Bravo withdraws on a random record");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await WithdrawAsync(bravo.AdminA, d.Header2, d.Ip3), "Bravo withdraws Alpha's IP-3"));
        var ip3 = (await R12Rec.EntriesAsync(d.L.Marcus.Client, d.Header2)).Single(e => R9Calc.Id(e) == d.Ip3);
        Assert.Equal("active", (string?)ip3["status"]);
    }
}
