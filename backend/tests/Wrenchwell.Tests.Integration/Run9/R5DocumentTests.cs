using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run9.R5;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R5 PEN-35 (document revisions: approver, freeze, links, pins), AM-08-AC2 and PEN-36 (controlled register), red first. Contract:
/// R5Support.cs T4, T6, T7. The entries' instants run on the mutable clock. Synthetic data only.
/// </summary>
public sealed class R5DocumentTests(TestDatabase fx)
{
    private static readonly string[] DocVerbs = ["documents.view", "documents.create", "documents.edit", "assets.view", "locations.view"];

    /// <summary>A document on a South asset with approved revisions 1 to 3 (effective dates 2026-11-03, 11-17, 12-01).</summary>
    private async Task<(Guid Doc, Guid Asset)> ThreeRevisionsAsync(R9Calc.Ctx x, string title, string name = "Pump P-12")
    {
        var asset = await R2Pack.AssetAsync(fx, x, x.South, name, "P12");
        var doc = await DocumentAsync(fx, x, asset, title);
        await ReviseOkAsync(fx, x, x.AdminA, doc, "rev 2 " + Hex(6), DY(11, 17));
        await ReviseOkAsync(fx, x, x.AdminA, doc, "rev 3 " + Hex(6), DY(12, 1));
        return (doc, asset);
    }

    // ============================================================================ PEN-35-AC1 and AC8

    [Fact] // PEN-35-AC1: WO-0508 pinned to revision 3 on 2026-12-01; revision 4 approved 2026-12-08 (effective 2026-12-08); on 2026-12-09 the order shows revision 3 (file, approver, effective date), latestApprovedRevisionNo 4, newerRevisionExists true; revision 3 is superseded and otherwise unchanged
    public async Task PEN35_AC1_GivenPinnedRevision3_WhenRevision4Approved_ThenOrderStillShowsRevision3()
    {
        var x = await CtxAsync(fx, "p35-ac1", ChiY(12, 1, 8));
        var (doc, _) = await ThreeRevisionsAsync(x, "Pump P-12 lockout procedure");
        var wo = await OrderAsync(fx, x);
        var pin = await R9Calc.OkAsync(await PinAsync(x.AdminA, wo, doc), "pin the procedure");
        Assert.Equal(3, (int)pin["revisionNo"]!);
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, PinCreated, R9Calc.Id(pin)));
        var before = (await RevRowsAsync(fx, x.Org, doc))[2];

        Now = ChiY(12, 8, 10);
        await ReviseOkAsync(fx, x, x.AdminA, doc, "rev 4 " + Hex(6), DY(12, 8));
        Now = ChiY(12, 9, 9);
        var view = await PinViewAsync(x.AdminA, wo, doc);
        Assert.Equal(3, (int)view["revisionNo"]!);
        Assert.Equal(4, (int)view["latestApprovedRevisionNo"]!);
        Assert.True((bool)view["newerRevisionExists"]!);
        Assert.Equal(DY(12, 1), R9Calc.S(view, "effectiveDate"));
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(view, "approverName")), "the pinned revision's approver is shown");
        var after = (await RevRowsAsync(fx, x.Org, doc))[2];
        var b = before.Split('|');
        var a = after.Split('|');
        Assert.Equal((b[0], b[2], b[3], b[4]), (a[0], a[2], a[3], a[4])); // number, approver, file and effective date unchanged
        Assert.Equal(("approved", "superseded"), (b[1], a[1]));
        Assert.Equal("true", a[5]);
    }

    [Fact] // PEN-35-AC8: revisions read through GET /documents/{id}: the current one approved, replaced ones superseded, each with an approver or the legacy null (no approver invented)
    public async Task PEN35_AC8_GivenDocumentWithHistory_WhenRead_ThenStatesApprovedAndSuperseded()
    {
        var x = await CtxAsync(fx, "p35-ac8", ChiY(12, 1, 8));
        var (doc, _) = await ThreeRevisionsAsync(x, "Boiler manual");
        var view = await DocAsync(x.AdminA, doc);
        Assert.Equal(3, (int)view["currentRevisionNo"]!);
        Assert.Equal("approved", R9Calc.S(Rev(view, 3), "state"));
        Assert.Equal("superseded", R9Calc.S(Rev(view, 1), "state"));
        Assert.Equal("superseded", R9Calc.S(Rev(view, 2), "state"));
        Assert.False((bool)view["approvalRequired"]!); // D16 conservative default per document: off, AST-19 behaviour unchanged
    }

    // ============================================================================ PEN-35-AC2

    public static TheoryData<string, string> FrozenChanges() => new()
    {
        { "file", "file_object_id = (SELECT file_object_id FROM app.document_revision WHERE document_id = @d AND revision_no = 1)" },
        { "number", "revision_no = 99" },
        { "effective date", "effective_date = DATE '2020-01-01'" },
        { "approver", "approved_by = @u" },
    };

    [Theory] // PEN-35-AC2: a script as ww_app changing approved revision 3's file, number, effective date or approver is refused WW001 by tg_document_revision_frozen and no row changes
    [MemberData(nameof(FrozenChanges))]
    public async Task PEN35_AC2_GivenApprovedRevision_WhenScriptChangesContent_ThenWW001(string what, string set)
    {
        var x = await CtxAsync(fx, "p35-ac2-" + what[..3], ChiY(12, 1, 8));
        var (doc, _) = await ThreeRevisionsAsync(x, "Frozen manual " + what);
        var before = await RevRowsAsync(fx, x.Org, doc);
        var ex = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, $"UPDATE app.document_revision SET {set}, row_version = row_version + 1 WHERE document_id = @d AND revision_no = 3", ("d", doc), ("u", x.O.Admin2Id)));
        Assert.True(ex?.SqlState == "WW001", $"{what}: expected WW001 from tg_document_revision_frozen, got {ex?.SqlState} {ex?.MessageText}");
        Assert.Equal(before, await RevRowsAsync(fx, x.Org, doc));
    }

    [Fact] // PEN-35-AC2: moving superseded revision 2 back to approved is refused WW001; a correction is a new revision (4, approved) and revision 3 becomes superseded
    public async Task PEN35_AC2_GivenSupersededRevision_WhenMovedBack_ThenWW001AndCorrectionIsNewRevision()
    {
        var x = await CtxAsync(fx, "p35-ac2b", ChiY(12, 1, 8));
        var (doc, _) = await ThreeRevisionsAsync(x, "Back-move manual");
        var ex = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, "UPDATE app.document_revision SET state = 'approved', superseded_at = NULL, row_version = row_version + 1 WHERE document_id = @d AND revision_no = 2", ("d", doc)));
        Assert.True(ex?.SqlState == "WW001", $"superseded -> approved: expected WW001, got {ex?.SqlState} {ex?.MessageText}");
        Now = ChiY(12, 2, 8);
        await ReviseOkAsync(fx, x, x.AdminA, doc, "correction " + Hex(6));
        var view = await DocAsync(x.AdminA, doc);
        Assert.Equal("approved", R9Calc.S(Rev(view, 4), "state"));
        Assert.Equal("superseded", R9Calc.S(Rev(view, 3), "state"));
    }

    // ============================================================================ PEN-35-AC3, AC5, AC6

    private async Task<(R9Calc.Ctx X, Guid Doc, R2Pack.Person Hannah)> ApprovalDocAsync(string key)
    {
        var x = await CtxAsync(fx, key, ChiY(12, 1, 8));
        var hannah = await R4P.PersonAsync(fx, x, "Hannah", [x.South], DocVerbs);
        var asset = await R2Pack.AssetAsync(fx, x, x.South, "Compressor C-31", "C31");
        var doc = await DocumentAsync(fx, x, asset, "D-31 compressor procedure", by: hannah.Client);
        await R9Calc.OkAsync(await SetApprovalAsync(fx, x, doc, true), "approval required on D-31");
        Now = ChiY(12, 2, 9);
        await ReviseOkAsync(fx, x, hannah.Client, doc, "draft 2 " + Hex(6));
        return (x, doc, hannah);
    }

    [Fact] // PEN-35-AC3: approval required on D-31 (audited assets.document.approval_setting_changed); Hannah's revision 2 is a draft; Hannah approving it is refused document_approver_must_differ; Luis (documents.approve) approves: approver and time recorded, revision 1 superseded in the same transaction
    public async Task PEN35_AC3_GivenApprovalRequired_WhenUploaderThenOtherApproves_ThenSeparationEnforced()
    {
        var (x, doc, hannah) = await ApprovalDocAsync("p35-ac3");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, ApprovalSettingChanged, doc));
        Assert.Equal("draft", R9Calc.S(Rev(await DocAsync(x.AdminA, doc), 2), "state"));
        Assert.Equal(1, (int)(await DocAsync(x.AdminA, doc))["currentRevisionNo"]!); // a draft is not current
        var refused = await hannah.Client.PostAsync($"{Documents}/{doc}/revisions/2/approve", new { });
        var body = await TextAsync(refused);
        Assert.True((int)refused.StatusCode is 403 or 409 && body.Contains(ApproverMustDiffer, StringComparison.Ordinal), $"uploader approves: {(int)refused.StatusCode} {body}");
        Assert.Equal("draft", R9Calc.S(Rev(await DocAsync(x.AdminA, doc), 2), "state"));

        var luis = await R4P.PersonAsync(fx, x, "Luis", [x.South], "documents.view", "documents.approve", "assets.view");
        Now = ChiY(12, 2, 10);
        await R9Calc.OkAsync(await ApproveAsync(luis.Client, doc, 2), "Luis approves");
        var view = await DocAsync(x.AdminA, doc);
        Assert.Equal(("approved", luis.Id, Now), (R9Calc.S(Rev(view, 2), "state"), R9Calc.G(Rev(view, 2), "approvedByUserId") ?? Guid.Empty, At(Rev(view, 2)["approvedAt"])));
        Assert.Equal("superseded", R9Calc.S(Rev(view, 1), "state"));
        Assert.Equal(2, (int)view["currentRevisionNo"]!);
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, RevApproved, doc));
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, RevDrafted, doc));
    }

    [Fact] // PEN-35-AC5: an approval whose audit row cannot be written rolls back (no approved revision, no audit row); a later approval writes both
    public async Task PEN35_AC5_GivenAuditFailure_WhenApproving_ThenRolledBack()
    {
        var (x, doc, _) = await ApprovalDocAsync("p35-ac5");
        var luis = await R4P.PersonAsync(fx, x, "Luis", [x.South], "documents.view", "documents.approve", "assets.view");
        var res = await R9Calc.WithAuditRefusedAsync(fx, x.Org, RevApproved, () => ApproveAsync(luis.Client, doc, 2));
        Assert.False(res.IsSuccessStatusCode, "the approval fails with its audit row");
        Assert.Equal("draft", R9Calc.S(Rev(await DocAsync(x.AdminA, doc), 2), "state"));
        Assert.Equal(0L, await AuditNamingAsync(fx, x.Org, RevApproved, doc));
        await R9Calc.OkAsync(await ApproveAsync(luis.Client, doc, 2), "approve again");
        Assert.Equal("approved", R9Calc.S(Rev(await DocAsync(x.AdminA, doc), 2), "state"));
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, RevApproved, doc));
    }

    [Fact] // PEN-35-AC6: two approvers approve draft 2 at the same moment: one succeeds, the other 409 document_revision_already_approved; one approved row and one audit row
    public async Task PEN35_AC6_GivenTwoApprovers_WhenConcurrent_ThenOneWins()
    {
        var (x, doc, _) = await ApprovalDocAsync("p35-ac6");
        var luis = await R4P.PersonAsync(fx, x, "Luis", [x.South], "documents.view", "documents.approve", "assets.view");
        var mia = await R4P.PersonAsync(fx, x, "Mia", [x.South], "documents.view", "documents.approve", "assets.view");
        var both = await Task.WhenAll(ApproveAsync(luis.Client, doc, 2), ApproveAsync(mia.Client, doc, 2));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        await R9Calc.RefusedAsync(both.Single(r => !r.IsSuccessStatusCode), 409, AlreadyApproved, null, "the second approver");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.document_revision WHERE document_id = @d AND revision_no = 2 AND to_jsonb(document_revision)->>'state' = 'approved'", ("d", doc)));
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, RevApproved, doc));
    }

    // ============================================================================ PEN-35-AC4

    [Fact] // PEN-35-AC4: a manual linked to PUMP-12 (owner), PUMP-14 and the location Boiler room shows on all three; after the PUMP-14 link ends it shows on two; the ended link row stays with who and when; documentlink.added twice and .ended once
    public async Task PEN35_AC4_GivenManualOnTwoAssetsAndLocation_WhenOneLinkEnded_ThenShownOnTwo()
    {
        var x = await CtxAsync(fx, "p35-ac4", ChiY(12, 1, 8));
        var p12 = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-12", "P12");
        var p14 = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-14", "P14");
        var boiler = await fx.LocationAsync(x.Org, x.South, "Boiler room " + Hex(4));
        var doc = await DocumentAsync(fx, x, p12, "Pump family manual");
        var l14 = R9Calc.Id(await R9Calc.OkAsync(await LinkAsync(x.AdminA, doc, "asset", p14), "link PUMP-14"));
        await R9Calc.OkAsync(await LinkAsync(x.AdminA, doc, "location_node", boiler), "link the boiler room");
        Assert.True(await ListsDocAsync(x.AdminA, $"{ApiV1}/assets/{p12}/documents", doc));
        Assert.True(await ListsDocAsync(x.AdminA, $"{ApiV1}/assets/{p14}/documents", doc));
        Assert.True(await ListsDocAsync(x.AdminA, $"{ApiV1}/locations/{boiler}/documents", doc));

        Now = ChiY(12, 3, 8);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{Documents}/{doc}/links/{l14}/end", new { }), "end the PUMP-14 link");
        Assert.True(await ListsDocAsync(x.AdminA, $"{ApiV1}/assets/{p12}/documents", doc));
        Assert.False(await ListsDocAsync(x.AdminA, $"{ApiV1}/assets/{p14}/documents", doc));
        Assert.True(await ListsDocAsync(x.AdminA, $"{ApiV1}/locations/{boiler}/documents", doc));
        Assert.Equal([$"{x.AdminAId}|{DY(12, 3)}T14:00"], await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT ended_by::text, to_char(ended_at AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI') FROM app.document_link WHERE id = @l", ("l", l14))));
        Assert.Equal(2L, await AuditNamingAsync(fx, x.Org, LinkAdded, doc));
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, DocLinkEnded, doc));
    }

    [Fact] // PEN-35 negatives: a link with an unknown target kind or a target of nothing is 422 or 404 and stores nothing; a pin release keeps the row with who and why (no delete)
    public async Task PEN35_Negative_GivenBadLinkAndPinRelease_WhenPosted_ThenRefusedAndReleaseKeepsRow()
    {
        var x = await CtxAsync(fx, "p35-neg", ChiY(12, 1, 8));
        var asset = await R2Pack.AssetAsync(fx, x, x.South, "PUMP-12", "P12");
        var doc = await DocumentAsync(fx, x, asset, "Negative manual");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await LinkAsync(x.AdminA, doc, "truck", asset)).StatusCode);
        var none = await LinkAsync(x.AdminA, doc, "asset", Guid.CreateVersion7());
        Assert.True(none.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity, $"unknown target: {(int)none.StatusCode}");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.document_link WHERE document_id = @d", ("d", doc)));
        var wo = await OrderAsync(fx, x);
        var pin = R9Calc.Id(await R9Calc.OkAsync(await PinAsync(x.AdminA, wo, doc), "pin"));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{Pins}/{pin}/release", new { reason = "Wrong procedure pinned (QA)" }), "release");
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.document_pin WHERE id = @p AND released_at IS NOT NULL AND released_reason IS NOT NULL", ("p", pin)));
        Assert.Equal(1L, await AuditNamingAsync(fx, x.Org, PinReleased, pin));
    }

    // ============================================================================ AM-08-AC2

    [Fact] // AM-08-AC2: manual M-12 (approved 1 to 3) pinned by WO-0508 to 3, revision 4 approved 2026-12-08: a script change of revision 3's file is refused by the trigger, WO-0508 shows 3 with newer 4 flagged, and a link to a second asset shows the manual on both
    public async Task AM08_AC2_GivenPen35Built_WhenScriptPinAndLink_ThenSentenceTrue()
    {
        var x = await CtxAsync(fx, "am08-ac2", ChiY(12, 1, 8));
        var (doc, asset) = await ThreeRevisionsAsync(x, "M-12 asset manual");
        var wo = await OrderAsync(fx, x);
        await R9Calc.OkAsync(await PinAsync(x.AdminA, wo, doc), "pin 3");
        Now = ChiY(12, 8, 10);
        await ReviseOkAsync(fx, x, x.AdminA, doc, "rev 4 " + Hex(6), DY(12, 8));
        var ex = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c,
            "UPDATE app.document_revision SET file_object_id = (SELECT file_object_id FROM app.document_revision WHERE document_id = @d AND revision_no = 1), row_version = row_version + 1 WHERE document_id = @d AND revision_no = 3", ("d", doc)));
        Assert.True(ex?.SqlState == "WW001", $"script change: {ex?.SqlState} {ex?.MessageText}");
        var view = await PinViewAsync(x.AdminA, wo, doc);
        Assert.Equal((3, true), ((int)view["revisionNo"]!, (bool)view["newerRevisionExists"]!));
        var second = await R2Pack.AssetAsync(fx, x, x.South, "Pump P-14", "P14");
        await R9Calc.OkAsync(await LinkAsync(x.AdminA, doc, "asset", second), "link a second asset");
        Assert.True(await ListsDocAsync(x.AdminA, $"{ApiV1}/assets/{asset}/documents", doc));
        Assert.True(await ListsDocAsync(x.AdminA, $"{ApiV1}/assets/{second}/documents", doc));
    }

    // ============================================================================ PEN-36

    private async Task<(R9Calc.Ctx X, R2Pack.Person Imani, R2Pack.Person Luis, Guid Plan)> RegisterSetupAsync(string key, DateTimeOffset at)
    {
        var x = await CtxAsync(fx, key, at);
        var imani = await R4P.PersonAsync(fx, x, "Imani", [x.South], DocVerbs);
        var luis = await R4P.PersonAsync(fx, x, "Luis", [x.South], DocVerbs);
        var plan = await ListValueAsync(fx, x, "Controlled document type", "plan", "Plan");
        return (x, imani, luis, plan);
    }

    [Fact] // PEN-36-AC1: Imani registers "Emergency evacuation plan" (Plan, owner Luis, 12 months, due 2027-06-30) at South: listed with owner and due date, revision 1 approved, revision 2 supersedes 1, the approved revision is frozen; registered audited
    public async Task PEN36_AC1_GivenNonAssetDocument_WhenRegistered_ThenOwnerDueDateAndRevisionRules()
    {
        var (x, imani, luis, plan) = await RegisterSetupAsync("p36-ac1", ChiY(12, 1, 9));
        var made = await R9Calc.OkAsync(await RegisterAsync(imani.Client, RegisterForm("Emergency evacuation plan", plan, x.South, luis.Id, 12, DY(6, 30, yearOffset: 1))), "register the plan");
        var id = R9Calc.Id(made);
        var docId = R9Calc.G(made, "documentId") ?? throw new InvalidOperationException("documentId (T7)");
        var row = R9Calc.Items(System.Text.Json.Nodes.JsonNode.Parse(await (await imani.Client.GetAsync(Controlled)).Content.ReadAsStringAsync())).Single(r => R9Calc.Id(r) == id);
        Assert.Equal((luis.Id, DY(6, 30, yearOffset: 1), "active"), (R9Calc.G(row, "ownerUserId") ?? Guid.Empty, R9Calc.S(row, "reviewDueOn"), R9Calc.S(row, "status")));
        Assert.Equal("register", R9Calc.S(await DocAsync(imani.Client, docId), "ownerKind"));
        Assert.Equal("approved", R9Calc.S(Rev(await DocAsync(imani.Client, docId), 1), "state"));
        Now = ChiY(12, 2, 9);
        await ReviseOkAsync(fx, x, imani.Client, docId, "plan rev 2 " + Hex(6));
        var view = await DocAsync(imani.Client, docId);
        Assert.Equal(("superseded", "approved"), (R9Calc.S(Rev(view, 1), "state"), R9Calc.S(Rev(view, 2), "state")));
        var ex = await fx.AsAppAsync(x.Org, c => R9Calc.TryAsync(c, "UPDATE app.document_revision SET effective_date = DATE '2020-01-01', row_version = row_version + 1 WHERE document_id = @d AND revision_no = 2", ("d", docId)));
        Assert.True(ex?.SqlState == "WW001", $"register revisions are frozen too: {ex?.SqlState}");
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CdRegistered, id));
    }

    [Fact] // PEN-36-AC2 / K536: an organization-wide plan due 2027-06-30 with leads 30 and 7: the job on 2027-05-31 twice and on 2027-06-23 with two workers gives owner Luis one notice each day, no duplicate claim, one review_reminder_sent per lead
    public async Task PEN36_AC2_GivenReviewDue_WhenJobRunsRepeatedly_ThenOneNoticePerLead()
    {
        var (x, imani, luis, plan) = await RegisterSetupAsync("p36-ac2", ChiY(5, 1, 9, yearOffset: 1));
        var id = R9Calc.Id(await R9Calc.OkAsync(await RegisterAsync(imani.Client, RegisterForm("Organization fire plan", plan, null, luis.Id, 12, DY(6, 30, yearOffset: 1))), "org-wide plan"));
        await ControlledReminderAsync(x.Org, ChiY(5, 30, 8, yearOffset: 1));
        Assert.Empty(await ClaimsAsync(fx, x.Org, "controlled_document", id));
        await ControlledReminderAsync(x.Org, ChiY(5, 31, 8, yearOffset: 1));
        await ControlledReminderAsync(x.Org, ChiY(5, 31, 9, yearOffset: 1));
        Assert.Equal(["30"], await ClaimsAsync(fx, x.Org, "controlled_document", id));
        Assert.Equal(1L, await NoticesAsync(fx, x.Org, ReviewNotice, luis.Id));
        await ControlledReminderAsync(x.Org, ChiY(6, 23, 8, yearOffset: 1), times: 2);
        Assert.Equal(["30", "7"], await ClaimsAsync(fx, x.Org, "controlled_document", id));
        Assert.Equal(2L, await NoticesAsync(fx, x.Org, ReviewNotice, luis.Id));
        Assert.Equal(2L, await AuditAsync(fx, x.Org, CdReminderSent, id));
        Assert.Equal(2L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.reminder_log WHERE item_id = @i AND site_id IS NOT NULL", ("i", id))); // K536: a site was filled
    }

    [Fact] // PEN-36-AC3: Luis records a review on 2027-06-20: next due 2028-06-20, reviewed audited; a create without an owner is 422 controlled_document_owner_required and stores no register row and no document
    public async Task PEN36_AC3_GivenReview_WhenRecorded_ThenDueResetAndOwnerRequired()
    {
        var (x, imani, luis, plan) = await RegisterSetupAsync("p36-ac3", ChiY(6, 1, 9, yearOffset: 1));
        var id = R9Calc.Id(await R9Calc.OkAsync(await RegisterAsync(imani.Client, RegisterForm("Evacuation plan B", plan, x.South, luis.Id, 12, DY(6, 30, yearOffset: 1))), "register"));
        Now = ChiY(6, 20, 10, yearOffset: 1);
        var reviewed = await R9Calc.OkAsync(await R9Calc.OpPostAsync(luis.Client, $"{Controlled}/{id}/review", new { reviewedOn = DY(6, 20, yearOffset: 1), rowVersion = (int)(await R9Calc.OkAsync(await luis.Client.GetAsync($"{Controlled}/{id}"), "GET register row"))["rowVersion"]! }), "record the review"); // R5-FIX F8: rowVersion required (disclosed amendment, register K699: the review now sends the row version read first; AC3 assertions unchanged)
        Assert.Equal(DY(6, 20, yearOffset: 2), R9Calc.S(reviewed, "reviewDueOn"));
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CdReviewed, id));

        var docs = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.document");
        var rows = await fx.CountAsync(x.Org, "SELECT count(*) FROM app.controlled_document");
        await R9Calc.RefusedAsync(await RegisterAsync(imani.Client, RegisterForm("No owner plan", plan, x.South, null, 12, DY(12, 31, yearOffset: 1))), 422, OwnerRequired, null, "create without an owner");
        Assert.Equal(docs, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.document"));
        Assert.Equal(rows, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.controlled_document"));
    }

    [Fact] // PEN-36-AC5: retiring an active plan with three revisions: status retired, reminders stop, all revisions stay readable and frozen, no row deleted, retired audited
    public async Task PEN36_AC5_GivenActivePlan_WhenRetired_ThenHistoryKeptRemindersStop()
    {
        var (x, imani, luis, plan) = await RegisterSetupAsync("p36-ac5", ChiY(5, 1, 9, yearOffset: 1));
        var made = await R9Calc.OkAsync(await RegisterAsync(imani.Client, RegisterForm("Spill plan", plan, x.South, luis.Id, 12, DY(6, 30, yearOffset: 1))), "register");
        var id = R9Calc.Id(made);
        var docId = R9Calc.G(made, "documentId")!.Value;
        await ReviseOkAsync(fx, x, imani.Client, docId, "spill 2 " + Hex(6));
        await ReviseOkAsync(fx, x, imani.Client, docId, "spill 3 " + Hex(6));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(x.AdminA, $"{Controlled}/{id}/retire", new { reason = "Replaced by the site emergency plan (QA)" }), "retire");
        Assert.Equal("retired", await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.controlled_document WHERE id = @i", ("i", id))));
        await ControlledReminderAsync(x.Org, ChiY(5, 31, 8, yearOffset: 1));
        Assert.Empty(await ClaimsAsync(fx, x.Org, "controlled_document", id));
        Assert.Equal(3, (await RevRowsAsync(fx, x.Org, docId)).Count);
        Assert.Equal(HttpStatusCode.OK, (await x.AdminA.GetAsync($"{Documents}/{docId}/revisions/1/file")).StatusCode);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, CdRetired, id));
    }

    [Fact] // PEN-36-AC6: an asset manual is not in the register and still reads as an asset document
    public async Task PEN36_AC6_GivenAssetManual_WhenRegisterListed_ThenAbsentAndUnchanged()
    {
        var (x, imani, luis, plan) = await RegisterSetupAsync("p36-ac6", ChiY(5, 1, 9, yearOffset: 1));
        var asset = await R2Pack.AssetAsync(fx, x, x.South, "Chiller 2", "CH2");
        var manual = await DocumentAsync(fx, x, asset, "Chiller 2 manual");
        await R9Calc.OkAsync(await RegisterAsync(imani.Client, RegisterForm("Register control plan", plan, x.South, luis.Id, 12, DY(6, 30, yearOffset: 1))), "a register row (control)");
        var register = await (await x.AdminA.GetAsync(Controlled)).Content.ReadAsStringAsync();
        Assert.Contains("Register control plan", register, StringComparison.Ordinal); // control
        Assert.DoesNotContain(manual.ToString(), register, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("asset", R9Calc.S(await DocAsync(x.AdminA, manual), "ownerKind"));
        Assert.True(await ListsDocAsync(x.AdminA, $"{ApiV1}/assets/{asset}/documents", manual));
    }
}
