using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Proc;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1d, revision pinning at safety-panel acknowledgment (SAF-20; Addendum S8; F519), red first, on the SHIPPED energy control pack. A work
/// order on an asset linked to a procedure carries one loto item "will be pinned when you acknowledge"; the acknowledgment pins the newest
/// APPROVED revision (a draft is never newer) and records it in the snapshot; a superseded revision is never saved on a new item (422
/// revision_superseded); after the start the pin stays and the Worker sweep ProcedureRevisionNoticeJob tells the site's supervisors once per work
/// order and revision. Contract: R12ProcSupport.cs P5. Fixed dates: revision 2 approved 2027-03-01, revision 3 2027-04-12, acknowledgment
/// 2027-04-13 08:05 Chicago.
/// </summary>
public sealed class R1PinTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Feb15 = R5.Chi(2027, 2, 15, 9);

    private sealed record Pinned(Lib L, Guid Doc, Guid Wo);

    /// <summary>LOTO-PRESS-3 revisions 1 (2027-02-15) and 2 (2027-03-01) approved, linked to Press 3; WO-1042 on Press 3 created 2027-04-01; revision 3 approved 2027-04-12.</summary>
    private async Task<Pinned> SetupAsync(string key, bool approveThree = true)
    {
        var l = await LibAsync(fx, key, Feb15);
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15, Mar1);
        await R12Rec.CreatedAsync(await LinkAssetAsync(l.Marcus.Client, doc, l.Press3), "link LOTO-PRESS-3 to Press 3");
        Now = Apr1;
        var wo = await OrderOnAsync(fx, l.X, l.Press3, "WO-1042 replace platen seal");
        if (approveThree)
        {
            Now = Apr10;
            await DraftAsync(l, doc, "Added IP-3 air drop");
            Now = Apr12;
            await R9Calc.OkAsync(await ApproveAsync(fx, l.Dana.Client, doc, 3), "revision 3 approved 2027-04-12");
        }

        return new Pinned(l, doc, wo);
    }

    private static JsonObject LotoItem(JsonObject view)
    {
        var items = view["safety"]?["items"] as JsonArray;
        var loto = items?.OfType<JsonObject>().Where(i => R9Calc.S(i, "kind") == "loto").ToList() ?? [];
        Assert.True(loto.Count == 1, $"the order's safety panel has one loto item for the procedure: {view["safety"]?.ToJsonString()}");
        return loto[0];
    }

    /// <summary>The loto item of an acknowledgment snapshot (jsonb array text).</summary>
    private static JsonObject SnapshotLoto(string snapshot)
    {
        var loto = (JsonNode.Parse(snapshot) as JsonArray)?.OfType<JsonObject>().Where(i => R9Calc.S(i, "kind") == "loto").ToList() ?? [];
        Assert.True(loto.Count == 1, $"the snapshot has one loto item: {snapshot}");
        return loto[0];
    }

    // ============================================================================ AC1

    [Fact] // SAF-20-AC1 (source acceptance) / S8: WO-1042 (created 2027-04-01) shows the loto item unpinned; Luis acknowledges on 2027-04-13 08:05: pinned to revision 3, the snapshot stores revision 3 effective 2027-04-12, the answer carries "Revision 3 was approved on 2027-04-12; you acknowledged revision 3.", and assets.documentpin.moved records the move from unpinned
    public async Task SAF20_AC1_GivenNewerApprovedBeforeAck_WhenAcknowledged_ThenPinnedToThreeWithBanner()
    {
        var s = await SetupAsync("p20-ac1");
        Assert.Null(await PinAsync(fx, s.L.X.Org, s.Wo)); // will be pinned when you acknowledge
        Now = Apr13;
        var res = await AckAsync(s.L.Luis.Client, s.Wo);
        var text = await BodyAsync(res);
        Assert.True(Ok(res), $"acknowledge: {(int)res.StatusCode} {text}");
        Assert.Contains("Revision 3 was approved on 2027-04-12; you acknowledged revision 3.", text, StringComparison.Ordinal);
        Assert.Equal(await RevisionIdAsync(fx, s.L.X.Org, s.Doc, 3), await PinAsync(fx, s.L.X.Org, s.Wo));
        var item = SnapshotLoto(await LastSnapshotAsync(fx, s.L.X.Org, s.Wo));
        Assert.Equal(3, (int?)item["revisionNo"]);
        Assert.Equal("2027-04-12", R9Calc.S(item, "effectiveDate"));
        var moved = await R4P.AuditTextAsync(fx, s.L.X.Org, PinMoved);
        Assert.Contains("\"new_revision_no\": 3", moved, StringComparison.Ordinal);
        Assert.Contains(s.Wo.ToString(), moved, StringComparison.Ordinal);
        Assert.Equal(1L, await R4P.AuditNamingAsync(fx, s.L.X.Org, PinMoved, s.Wo));
    }

    [Fact] // SAF-20 design: the view shows the current approved revision on the unpinned item (revision 2 before revision 3 exists) and no newer revision
    public async Task SAF20_GivenUnpinnedItem_WhenViewed_ThenCurrentApprovedShown()
    {
        var s = await SetupAsync("p20-view", approveThree: false);
        var item = LotoItem(await ViewAsync(s.L.Luis.Client, s.Wo));
        Assert.Equal(s.Doc, R9Calc.G(item, "documentId"));
        Assert.Equal(2, (int?)item["revisionNo"]);
        Assert.Equal(false, (bool?)item["newerRevisionExists"]);
    }

    // ============================================================================ AC2

    [Fact] // SAF-20-AC2 / F519: WO-1043 acknowledged 2027-04-13 (revision 3) and started 08:30; revision 4 approved 2027-04-20: the pin and the snapshot stay revision 3; the next sweep notifies the Plant 1 supervisor once (procedure_newer_revision) with one assets.documentpin.supervisor_notified; a second sweep sends nothing
    public async Task SAF20_AC2_GivenStartedOrder_WhenNewerApproved_ThenPinStaysAndSupervisorToldOnce()
    {
        var s = await SetupAsync("p20-ac2");
        var sam = await R2Pack.BaselinePersonAsync(fx, s.L.X, BaselineRoles.Supervisor, "Sam", s.L.X.South);
        Now = Apr13;
        await R9Calc.OkAsync(await MoveAsync(s.L.X.AdminA, s.Wo, "approve"), "approve WO-1043");
        await R9Calc.OkAsync(await AckAsync(s.L.Luis.Client, s.Wo), "acknowledge");
        Now = Apr13.AddMinutes(25);
        await R9Calc.OkAsync(await MoveAsync(s.L.Luis.Client, s.Wo, "start"), "start 08:30");
        var rev3 = await RevisionIdAsync(fx, s.L.X.Org, s.Doc, 3);
        var snapshot = await LastSnapshotAsync(fx, s.L.X.Org, s.Wo);

        Now = R5.Chi(2027, 4, 19, 9);
        await DraftAsync(s.L, s.Doc, "Revision 4 (QA)");
        Now = Apr20;
        await R9Calc.OkAsync(await ApproveAsync(fx, s.L.Dana.Client, s.Doc, 4), "revision 4 approved 2027-04-20");
        Assert.Equal(rev3, await PinAsync(fx, s.L.X.Org, s.Wo));
        Assert.Equal(snapshot, await LastSnapshotAsync(fx, s.L.X.Org, s.Wo));
        Assert.Equal(3, (int?)LotoItem(await ViewAsync(s.L.Luis.Client, s.Wo))["revisionNo"]);

        await JobAsync("ProcedureRevisionNoticeJob", s.L.X.Org, Apr20.AddMinutes(5));
        Assert.Equal(1L, await R4P.NoticesAsync(fx, s.L.X.Org, NewerNotice, sam.Id));
        Assert.Equal(1L, await R4P.AuditNamingAsync(fx, s.L.X.Org, SupervisorNotified, s.Wo));
        await JobAsync("ProcedureRevisionNoticeJob", s.L.X.Org, Apr20.AddMinutes(10));
        Assert.Equal(1L, await R4P.NoticesAsync(fx, s.L.X.Org, NewerNotice, sam.Id));
        Assert.Equal(1L, await R4P.AuditNamingAsync(fx, s.L.X.Org, SupervisorNotified, s.Wo));
        Assert.Equal(rev3, await PinAsync(fx, s.L.X.Org, s.Wo));
    }

    [Fact] // SAF-20-AC2 (replay, A1): two sweeps at the same moment send one notice and one audit row (claim-then-send with the work order and revision dedupe key); an order not yet started gets no notice
    public async Task SAF20_AC2_GivenConcurrentSweeps_WhenRun_ThenOneNoticeAndNoneForUnstarted()
    {
        var s = await SetupAsync("p20-ac2c");
        var sam = await R2Pack.BaselinePersonAsync(fx, s.L.X, BaselineRoles.Supervisor, "Sam", s.L.X.South);
        Now = Apr13;
        await StartedAsync(s.L, s.Wo, s.L.Luis);
        var waiting = await OrderOnAsync(fx, s.L.X, s.L.Press3, "WO-1044 not started");
        await R9Calc.OkAsync(await AckAsync(s.L.Luis.Client, waiting), "acknowledged but not started");
        Now = R5.Chi(2027, 4, 19, 9);
        await DraftAsync(s.L, s.Doc, "Revision 4 (QA)");
        Now = Apr20;
        await R9Calc.OkAsync(await ApproveAsync(fx, s.L.Dana.Client, s.Doc, 4), "revision 4");
        await JobAsync("ProcedureRevisionNoticeJob", s.L.X.Org, Apr20.AddMinutes(5), times: 2);
        Assert.Equal(1L, await R4P.NoticesAsync(fx, s.L.X.Org, NewerNotice, sam.Id));
        Assert.Equal(1L, await R4P.AuditNamingAsync(fx, s.L.X.Org, SupervisorNotified, s.Wo));
        Assert.Equal(0L, await R4P.AuditNamingAsync(fx, s.L.X.Org, SupervisorNotified, waiting));
    }

    // ============================================================================ AC3

    [Fact] // SAF-20-AC3 / F519: revisions 3 (approved) and 4 (draft): a planner saving a loto item on revision 2 on a new work order is 422 revision_superseded "Revision 2 is no longer in force. Use revision 3."; nothing saved
    public async Task SAF20_AC3_GivenSupersededTwo_WhenPlannerPins_Then422AndNothing()
    {
        var s = await SetupAsync("p20-ac3");
        Now = R5.Chi(2027, 4, 12, 15);
        await DraftAsync(s.L, s.Doc, "Revision 4 draft (QA)");
        var other = await R2Pack.AssetAsync(fx, s.L.X, s.L.X.South, "Press 7", "PR7");
        var wo = await OrderOnAsync(fx, s.L.X, other, "WO-1050 planner pins by hand");
        var rev2 = await RevisionIdAsync(fx, s.L.X.Org, s.Doc, 2);
        var rv = (int)(await ViewAsync(s.L.X.AdminA, wo))["rowVersion"]!;
        var res = await s.L.X.AdminA.PutAsync($"{WorkOrders}/{wo}/safety-items", new
        {
            items = new object[] { new { kind = "loto", text = "LOTO-PRESS-3", documentRevisionId = rev2, required = true } }, rowVersion = rv,
        });
        await R9Calc.RefusedAsync(res, 422, Superseded, "Revision 2 is no longer in force. Use revision 3.", "pin a superseded revision");
        Assert.Empty(await LotoRowsAsync(fx, s.L.X.Org, wo));
    }

    [Fact] // SAF-20-AC3 / F519: an order pinned to revision 3 with revision 4 only a draft shows no newer revision (a draft is never newer)
    public async Task SAF20_AC3_GivenDraftFour_WhenPinnedThreeViewed_ThenNoNewer()
    {
        var s = await SetupAsync("p20-ac3b");
        Now = Apr13;
        await R9Calc.OkAsync(await AckAsync(s.L.Luis.Client, s.Wo), "acknowledge (pins revision 3)");
        Now = Apr13.AddHours(2);
        await DraftAsync(s.L, s.Doc, "Revision 4 draft (QA)");
        var item = LotoItem(await ViewAsync(s.L.Luis.Client, s.Wo));
        Assert.Equal((3, false), ((int?)item["revisionNo"] ?? 0, (bool?)item["newerRevisionExists"] ?? true));
    }

    // ============================================================================ AC4

    [Fact] // SAF-20-AC4 / A9: with assets.documentpin.moved refused at the database the acknowledgment fails: no acknowledgment, the item stays unpinned; on success one row carries the old (null) and new revision numbers
    public async Task SAF20_AC4_GivenPinAuditFails_WhenAcknowledged_ThenNothingThenOneRow()
    {
        var s = await SetupAsync("p20-ac4");
        Now = Apr13;
        var res = await R9Calc.WithAuditRefusedAsync(fx, s.L.X.Org, PinMoved, () => AckAsync(s.L.Luis.Client, s.Wo));
        Assert.False(res.IsSuccessStatusCode, $"acknowledgment with its pin audit refused: {(int)res.StatusCode}");
        Assert.Equal(0L, await AcksAsync(fx, s.L.X.Org, s.Wo));
        Assert.Null(await PinAsync(fx, s.L.X.Org, s.Wo));
        await R9Calc.OkAsync(await AckAsync(s.L.Luis.Client, s.Wo), "acknowledge with the audit writable");
        var payload = Assert.Single(await R12Rec.AuditSinceAsync(fx, s.L.X.Org, 0), r => r.StartsWith(PinMoved + "|", StringComparison.Ordinal));
        Assert.Contains("old_revision_no", payload, StringComparison.Ordinal);
        Assert.Contains("new_revision_no", payload, StringComparison.Ordinal);
    }

    // ============================================================================ AC5

    [Fact] // SAF-20-AC5 / A10: Bravo's technician reading GET /work-orders/{id}/documents and acknowledging Alpha's panel gets the unknown-id 404 body; NC1 Luis reads (200); NC2 Luis acknowledges (200)
    public async Task SAF20_AC5_GivenAlphaOrder_WhenBravoReadsAndAcks_Then404AndNc()
    {
        var b = await R12Pack.OrgAsync(fx, "rd-p20-ac5-b", Apr12);
        var bravoTech = await R2Pack.BaselinePersonAsync(fx, b, BaselineRoles.Technician, "Bo", b.South);
        var s = await SetupAsync("p20-ac5");
        Now = Apr13;
        Assert.Equal(await R12Rec.NotFoundAsync(await bravoTech.Client.GetAsync($"{WorkOrders}/{Guid.CreateVersion7()}/documents"), "random order documents"),
            await R12Rec.NotFoundAsync(await bravoTech.Client.GetAsync($"{WorkOrders}/{s.Wo}/documents"), "Bravo reads Alpha's order documents"));
        Assert.Equal(await R12Rec.NotFoundAsync(await AckAsync(bravoTech.Client, Guid.CreateVersion7()), "ack a random order"),
            await R12Rec.NotFoundAsync(await AckAsync(bravoTech.Client, s.Wo), "Bravo acknowledges Alpha's panel"));
        Assert.Null(await PinAsync(fx, s.L.X.Org, s.Wo));
        Assert.Equal(HttpStatusCode.OK, (await s.L.Luis.Client.GetAsync($"{WorkOrders}/{s.Wo}/documents")).StatusCode); // NC1
        await R9Calc.OkAsync(await AckAsync(s.L.Luis.Client, s.Wo), "NC2: Luis acknowledges");
        Assert.NotNull(await PinAsync(fx, s.L.X.Org, s.Wo));
    }

    // ============================================================================ AC6

    [Fact] // SAF-20-AC6 / A1: the same acknowledgment twice with one X-Client-Operation-Id: the repeat answers the first result, one snapshot row and one pin move
    public async Task SAF20_AC6_GivenSameOperationId_WhenAcknowledgedTwice_ThenOneSnapshotOneMove()
    {
        var s = await SetupAsync("p20-ac6");
        Now = Apr13;
        var op = Guid.CreateVersion7().ToString();
        await R9Calc.OkAsync(await AckAsync(s.L.Luis.Client, s.Wo, op), "first acknowledgment");
        await R9Calc.OkAsync(await AckAsync(s.L.Luis.Client, s.Wo, op), "the replay");
        Assert.Equal(1L, await AcksAsync(fx, s.L.X.Org, s.Wo));
        Assert.Equal(1L, await R4P.AuditNamingAsync(fx, s.L.X.Org, PinMoved, s.Wo));
    }

    [Fact] // SAF-20-AC6 / A1: an approval of revision 4 landing in the same second as the acknowledgment: the pin is exactly one approved revision (3 or 4, never the draft, never empty) and the snapshot names the same revision
    public async Task SAF20_AC6_GivenApprovalRacingAck_WhenBothRun_ThenOneConsistentPin()
    {
        var s = await SetupAsync("p20-ac6r");
        Now = R5.Chi(2027, 4, 12, 15);
        await DraftAsync(s.L, s.Doc, "Revision 4 (QA)");
        Now = Apr13;
        var results = await Task.WhenAll(AckAsync(s.L.Luis.Client, s.Wo), ApproveAsync(fx, s.L.Dana.Client, s.Doc, 4));
        Assert.All(results, r => Assert.True(Ok(r), $"both succeed: {(int)r.StatusCode}"));
        var pin = await PinAsync(fx, s.L.X.Org, s.Wo);
        Assert.NotNull(pin);
        var no = await fx.AsAppAsync(s.L.X.Org, c => Sql.ScalarAsync<int>(c, "SELECT revision_no FROM app.document_revision WHERE id = @r", ("r", pin!.Value)));
        Assert.True(no is 3 or 4, $"pinned to an approved revision: {no}");
        Assert.Equal(no, (int?)SnapshotLoto(await LastSnapshotAsync(fx, s.L.X.Org, s.Wo))["revisionNo"]);
        Assert.Equal(1L, await AcksAsync(fx, s.L.X.Org, s.Wo));
    }
}
