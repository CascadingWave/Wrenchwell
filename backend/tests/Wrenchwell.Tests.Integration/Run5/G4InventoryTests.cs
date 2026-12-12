using System.Net;
using Npgsql;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Gate 4 fix loop, fixer F1 (cse_r5_report.md; g4_fix_brief.md K251, K252, K257, K258, K259): reversals only of movements without a document,
/// checked under the ledger lock (CSE-R5-01, -02, -06); a receipt into a negative bin (CSE-R5-07); the stock_reservation retention purge
/// (CSE-R5-08); calibration drafts edited only by the recorder, audited, and approval by nobody who took part (CSE-R5-03); blind recounts
/// (CSE-R5-13); count entries audited and every earlier counter kept from deciding (CSE-R5-14); review create-part on all sites (CSE-R5-15);
/// issue only from a storeroom of the order's site (CSE-R5-16); posted count lines frozen (CSE-R5-26); one 404 body on the label route
/// (CSE-R5-34); withdrawn settings drafts audited (CSE-R5-36); the consistency check on all sites (CSE-R5-37). Each test fails on the code
/// before the fix and passes after it. Every test owns its organization (key).
/// </summary>
public sealed class G4InventoryTests(TestDatabase fx)
{
    private const string Labels = Inv.Api + "/inventory/labels";

    private static Task<Guid> IssueRowAsync(TestDatabase fx, Guid org, Guid line) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c,
            "SELECT id FROM app.stock_transaction WHERE source_type = 'work_order_part_line' AND source_id = @l AND kind = 'issue'", ("l", line)));

    // ------------------------------------------------------------------------------------------- reversals (K258)

    [Fact] // CSE-R5-01 / K258: an issue row of a work order line answers 409 reverse_through_document on the reverse endpoint and nothing is posted; a manual receipt is still reversed (sibling)
    public async Task CSE01_GivenIssueRow_WhenReversedByEndpoint_Then409ReverseThroughDocument()
    {
        var w = await WoAsync(fx, "g4-rev-doc");
        var (part, room, main) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, room);
        await OkAsync(await IssueAsync(w.Admin, wo, line, main, 2m), "issue 2");
        var issue = await IssueRowAsync(fx, w.Org, line);
        var reason = await ReasonAsync(fx, w.Org);
        var rows = await LedgerRowsAsync(fx, w.Org, part);

        await RefusedAsync(await ReverseAsync(w.Admin, issue, reason), 409, "reverse_through_document", "reverse an issue row");

        Assert.Equal(rows, await LedgerRowsAsync(fx, w.Org, part));
        Assert.Equal(3m, await OnHandAsync(fx, w.Org, part, main));
        var receipt = await ReceiveOkAsync(w.Admin, part, main, 4m, w.I.Each, 2.5m);
        await StatusAsync(await ReverseAsync(w.Admin, receipt, reason), HttpStatusCode.Created, "a manual receipt is still reversed");
        Assert.Equal(3m, await OnHandAsync(fx, w.Org, part, main));
    }

    [Fact] // CSE-R5-06 / K258: two reversals of one receipt sent at the same moment: exactly one posts, the other answers 409 already_reversed (checked under the ledger lock)
    public async Task CSE06_GivenConcurrentReversals_WhenSent_ThenExactlyOnePosts()
    {
        var x = await CtxAsync(fx, "g4-rev-race");
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        var receipt = await ReceiveOkAsync(x.Admin, part, main, 6m, x.Each, 2m);
        var reason = await ReasonAsync(fx, x.Org);

        var answers = await Task.WhenAll(ReverseAsync(x.Admin, receipt, reason), ReverseAsync(x.Admin2, receipt, reason));

        Assert.Equal(1, answers.Count(a => a.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, answers.Count(a => a.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_transaction WHERE reverses_transaction_id = @t", ("t", receipt)));
        Assert.Equal(0m, await OnHandAsync(fx, x.Org, part, main));
    }

    [Fact] // CSE-R5-02 / -06 (database floor, M067): a second reversal row of an already reversed receipt, inserted by ww_app, is refused (ck_stock_transaction_reversal_remaining)
    public async Task CSE02_GivenReversedRow_WhenAnotherReversalInserted_ThenDatabaseRefuses()
    {
        var x = await CtxAsync(fx, "g4-rev-floor");
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 3m, x.Each, 2m);
        var receipt = await ReceiveOkAsync(x.Admin, part, main, 4m, x.Each, 2m);
        var reversal = TxId(await StatusAsync(await ReverseAsync(x.Admin, receipt, await ReasonAsync(fx, x.Org)), HttpStatusCode.Created, "reverse"));

        var ex = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, """
            INSERT INTO app.stock_transaction
            SELECT (jsonb_populate_record(t, jsonb_build_object('id', uuidv7(), 'idempotency_key', t.idempotency_key || ':dup'))).* FROM app.stock_transaction t WHERE t.id = @r
            """, ("r", reversal)));

        Assert.Equal("WW001", ex.SqlState);
        Assert.Equal("ck_stock_transaction_reversal_remaining", ex.ConstraintName);
        Assert.Equal(3m, await OnHandAsync(fx, x.Org, part, main));
    }

    [Fact] // CSE-R5-02 sibling: cancelling a shipped transfer compensates exactly the shipped quantity once (source back to its stock)
    public async Task CSE02_GivenShippedTransfer_WhenCancelled_ThenSourceRestoredOnce()
    {
        var x = await CtxAsync(fx, "g4-transfer-cancel");
        var part = await PartAsync(x);
        var (fromRoom, fromMain) = await StoreroomAsync(fx, x, x.SiteA);
        var (toRoom, toMain) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, fromMain, 8m, x.Each, 2m);
        var t = Id(await CreateTransferOkAsync(x.Admin, fromRoom, toRoom,
            new Dictionary<string, object?> { ["partId"] = part, ["fromBinId"] = fromMain, ["toBinId"] = toMain, ["quantity"] = 5m }));
        await OkAsync(await ShipAsync(x.Admin, t), "ship");

        await OkAsync(await CancelTransferAsync(x.Admin, t), "cancel in transit");

        Assert.Equal(8m, await OnHandAsync(fx, x.Org, part, fromMain));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.stock_transaction WHERE part_id = @p AND reverses_transaction_id IS NOT NULL", ("p", part)));
    }

    // ------------------------------------------------------------------------------------------- negative bins (K259)

    [Fact] // CSE-R5-07 / K259: a receipt into a bin that is already negative is accepted (it raises on hand, service and trigger); a scrap from it is still refused
    public async Task CSE07_GivenNegativeBin_WhenReceived_ThenAcceptedAndDecreaseStillRefused()
    {
        var x = await CtxAsync(fx, "g4-negative");
        var part = await PartAsync(x);
        var (_, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, 1m, x.Each, 2m);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.stock_balance SET on_hand = -5 WHERE part_id = @p AND bin_id = @b", ("p", part), ("b", main));

        await StatusAsync(await ReceiveAsync(x.Admin, ReceiveBody(part, main, 2m, x.Each, 2m)), HttpStatusCode.Created, "receive 2 into a bin at -5");

        Assert.Equal(-3m, await OnHandAsync(fx, x.Org, part, main));
        await RefusedAsync(await ScrapAsync(x.Admin, AdjustBody(part, main, 1m, x.Each, await ReasonAsync(fx, x.Org))), 409, "insufficient_stock", "scrap from a negative bin");
        Assert.Equal(-3m, await OnHandAsync(fx, x.Org, part, main));
    }

    // ------------------------------------------------------------------------------------------- reservation purge (K252)

    [Fact] // CSE-R5-08 / K252: a released reservation no part line names is stamped and removed by an approved retention purge; the one the line names is never stamped and stays
    public async Task CSE08_GivenReleasedReservation_WhenRetentionPurgeRuns_ThenUnreferencedOnePurged()
    {
        var w = await WoAsync(fx, "g4-res-purge");
        var (part, room, _) = await StockedAsync(fx, w.I, w.I.SiteA, 5m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, room, reserve: true);
        var unreserve = new Dictionary<string, object?> { ["reasonCode"] = null };
        await OkAsync(await LineActionAsync(w.Admin, wo, line, "unreserve", unreserve), "unreserve 1");
        await OkAsync(await ReserveAsync(w.Admin, wo, line), "reserve again");
        await OkAsync(await LineActionAsync(w.Admin, wo, line, "unreserve", unreserve), "unreserve 2");
        var named = Guid.Parse(S(await LineRowAsync(fx, w.Org, line), "reservation_id")!);
        var other = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<Guid>(c,
            "SELECT id FROM app.stock_reservation WHERE work_order_part_line_id = @l AND id <> @n", ("l", line), ("n", named)));
        Assert.Null(await fx.StampStatusAsync(w.Org, named));
        Assert.NotNull(await fx.StampStatusAsync(w.Org, other));
        await fx.BackdateStampAsync(w.Org, other, new DateOnly(2020, 1, 1));

        var typeId = await fx.RecordTypeIdAsync(w.Org, "stock_reservation");
        var admin = await fx.AdminAsync(w.X.O);
        var approver = await fx.Admin2Async(w.X.O);
        var policy = Guid.Parse((string)(await R2.OkJsonAsync(await admin.PostAsync("/api/v1/records/purge-policies", new { recordTypeId = typeId })))["id"]!);
        await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/records/purge-policies/{policy}/preview", null));
        var rv = (int)(await R2.OkJsonAsync(await admin.GetAsync($"/api/v1/records/purge-policies/{policy}")))["policy"]!["rowVersion"]!;
        await R2.AssertStatusAsync(HttpStatusCode.NoContent, await approver.PostAsync($"/api/v1/records/purge-policies/{policy}/approve", new { rowVersion = rv }));
        var record = await R2.OkJsonAsync(await admin.PostAsync($"/api/v1/records/purge-policies/{policy}/execute", null));

        Assert.True((long?)record["recordsPurged"] >= 1, $"the released reservation is purged: {record.ToJsonString()}");
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.stock_reservation WHERE id = @r", ("r", other)));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.stock_reservation WHERE id = @r", ("r", named)));
        var outside = await fx.AsAppAsync(w.Org, c => Sql.RaisesAsync(c, "DELETE FROM app.stock_reservation WHERE id = @r", ("r", named)));
        Assert.Equal("WW002", outside.SqlState);
    }

    // ------------------------------------------------------------------------------------------- calibration (K257)

    private sealed record Cal(R2Pm.Ctx C, Ctx I, Guid Asset, U Performer);

    private async Task<Cal> InstrumentAsync(string key)
    {
        var c = await R3Pm.CtxAsync(fx, key);
        var inv = await ForWoAsync(fx, c.X);
        var asset = await R3Pm.NewAssetAsync(c);
        await OkAsync(await SetInstrumentAsync(c.Admin, asset), "flag the instrument");
        var performer = await inv.RoleUserAsync(fx, "g4calp", "inventory.view", "inventory.create", "inventory.edit", "assets.view");
        return new Cal(c, inv, asset, performer);
    }

    [Fact] // CSE-R5-03 / K257: another inventory.edit holder editing the recorder's draft is 409 calibration_not_recorder and nothing changes; the recorder's edit is audited (calibration.recorded, edit)
    public async Task CSE03_GivenDraft_WhenEditedByNonRecorder_Then409AndRecorderEditAudited()
    {
        var k = await InstrumentAsync("g4-cal-edit");
        var body = CalBody(k.Asset, k.Performer.Id, noNextDue: true, points: CalPoint(10.08m, 10.07m)); // review fix C1: a fail sets no next due
        var rec = Id(await RecordCalOkAsync(k.C.Admin, body));
        var row = await RowAsync(fx, k.C.Org, "calibration_record", rec);
        var tampered = CalBody(k.Asset, k.Performer.Id, points: CalPoint(10.01m));
        tampered["rowVersion"] = (int?)row["row_version"];

        await RefusedAsync(await OpPutAsync(k.Performer.Client, $"{Calibration}/{rec}", tampered), 409, "calibration_not_recorder", "another person edits the draft");
        Assert.Equal("fail", S(await RowAsync(fx, k.C.Org, "calibration_record", rec), "result"));

        var seq = await MaxSeqAsync(fx, k.C.Org);
        body["note"] = "Recorder corrected the note (QA)";
        body["rowVersion"] = (int?)row["row_version"];
        await OkAsync(await OpPutAsync(k.C.Admin, $"{Calibration}/{rec}", body), "the recorder edits");
        Assert.Equal(1L, await AuditSinceAsync(fx, k.C.Org, CalibrationRecordedEv, seq));
        Assert.Contains("\"edit\":true", (await AuditTextSinceAsync(fx, k.C.Org, CalibrationRecordedEv, seq)).Replace(" ", string.Empty), StringComparison.Ordinal);
    }

    [Fact] // CSE-R5-03 / K257: a person named as performer in an earlier version of the draft cannot approve it after the recorder renamed the performer (409 approver_is_performer)
    public async Task CSE03_GivenEarlierPerformer_WhenApproving_Then409ApproverIsPerformer()
    {
        var k = await InstrumentAsync("g4-cal-perf");
        var second = await k.I.RoleUserAsync(fx, "g4calq", "inventory.view", "inventory.create", "assets.view");
        var body = CalBody(k.Asset, k.Performer.Id, points: CalPoint(10.01m));
        var rec = Id(await RecordCalOkAsync(k.C.Admin, body));
        var renamed = CalBody(k.Asset, second.Id, points: CalPoint(10.01m));
        renamed["rowVersion"] = (int?)(await RowAsync(fx, k.C.Org, "calibration_record", rec))["row_version"];
        await OkAsync(await OpPutAsync(k.C.Admin, $"{Calibration}/{rec}", renamed), "the recorder names another performer");

        await RefusedAsync(await ApproveCalAsync(k.Performer.Client, rec), 409, "approver_is_performer", "the earlier performer approves");

        Assert.Equal("draft", S(await RowAsync(fx, k.C.Org, "calibration_record", rec), "state"));
        await OkAsync(await ApproveCalAsync(k.I.Admin2, rec), "an uninvolved person approves");
    }

    // ------------------------------------------------------------------------------------------- counts

    private async Task<(Ctx X, Guid Part, Guid Room, Guid Main)> StockAsync(string key, decimal onHand = 10m)
    {
        var x = await CtxAsync(fx, key);
        var part = await PartAsync(x);
        var (room, main) = await StoreroomAsync(fx, x, x.SiteA);
        await ReceiveOkAsync(x.Admin, part, main, onHand, x.Each, 2.5m);
        return (x, part, room, main);
    }

    [Fact] // CSE-R5-13: while a sheet is Rejected (being recounted) its review GET carries no system quantity, even to the person who rejected it
    public async Task CSE13_GivenRejectedSheet_WhenReviewRead_ThenNoSystemQuantity()
    {
        var (x, part, room, _) = await StockAsync("g4-blind-recount");
        var (sheet, lines) = await SubmittedCountAsync(x.Admin, room, _ => 9m, part);
        Assert.NotEmpty(SystemQuantityKeys(await OkAsync(await CountReviewAsync(x.Admin2, sheet), "review while submitted (control)")));
        await OkAsync(await RejectCountAsync(x.Admin2, sheet, "Recount the shelf please (QA)", Id(lines[0])), "reject");

        var review = await OkAsync(await CountReviewAsync(x.Admin2, sheet), "review while rejected");

        Assert.Empty(SystemQuantityKeys(review));
    }

    [Fact] // CSE-R5-14: A counts a line, B re-enters it: each entry is audited (count.line_counted) and A still cannot approve (409 approver_is_counter)
    public async Task CSE14_GivenReEnteredLine_WhenFirstCounterApproves_Then409ApproverIsCounter()
    {
        var (x, part, room, _) = await StockAsync("g4-recounter");
        var other = await x.RoleUserAsync(fx, "g4cntb", "inventory.view", "inventory.count");
        var sheet = await PlannedCountAsync(x.Admin, room, part);
        await OkAsync(await CountActionAsync(x.Admin, sheet, "start"), "start");
        var line = Id(Assert.Single(await CountLinesAsync(x.Admin, sheet)));
        var seq = await MaxSeqAsync(fx, x.Org);
        await OkAsync(await CountLineAsync(x.Admin, sheet, line, 7m), "A counts 7");
        await OkAsync(await CountLineAsync(other.Client, sheet, line, 10m), "B re-enters 10");
        await OkAsync(await CountActionAsync(other.Client, sheet, "submit"), "submit");

        Assert.Equal(2L, await AuditSinceAsync(fx, x.Org, "inventory.count.line_counted", seq));
        await RefusedAsync(await ApproveCountAsync(x.Admin, sheet, "Waived (QA)"), 409, "approver_is_counter", "the first counter approves");
        Assert.Equal("submitted", await CountStateAsync(fx, x.Org, sheet));
    }

    [Fact] // CSE-R5-26 (M067): once a count is posted, ww_app cannot change any column of its lines (a zero-variance line included)
    public async Task CSE26_GivenPostedSheet_WhenLineUpdatedByApp_ThenRefused()
    {
        var (x, part, room, _) = await StockAsync("g4-posted-lines");
        var (sheet, _) = await SubmittedCountAsync(x.Admin, room, _ => 10m, part);
        await OkAsync(await ApproveCountAsync(x.Admin2, sheet, "Matches (QA)"), "approve");
        await OkAsync(await PostCountAsync(x.Admin2, sheet), "post");

        var ex = await fx.AsAppAsync(x.Org, c => Sql.RaisesAsync(c, "UPDATE app.count_line SET variance_value_usd = 1 WHERE sheet_id = @s", ("s", sheet)));

        Assert.Equal("WW001", ex.SqlState);
        Assert.Equal("ck_count_line_final", ex.ConstraintName);
    }

    // ------------------------------------------------------------------------------------------- scope

    [Fact] // CSE-R5-15: creating a catalogue part from the review queue with inventory.create at one site only is 403 and no part is made; the administrator (all sites) creates it
    public async Task CSE15_GivenSiteLimitedCreator_WhenReviewCreatesPart_Then403()
    {
        var w = await WoAsync(fx, "g4-review-create");
        var wo = await OrderAsync(fx, w);
        var line = await TextLineAsync(w.Admin, wo, "Gasket kit, DN50 (synthetic)");
        var limited = await SiteRoleUserAsync(fx, w.I, "g4revc", [w.I.SiteA], "inventory.view", "inventory.edit", "inventory.create", "work_orders.view");
        var number = Unique("GSK");

        await StatusAsync(await ReviewCreatePartAsync(limited.Client, line, PartBody(w.I.Each, number, "Gasket kit DN50")), HttpStatusCode.Forbidden, "site-limited create");

        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.part WHERE part_number = @n", ("n", number)));
        await OkAsync(await ReviewCreatePartAsync(w.Admin, line, PartBody(w.I.Each, number, "Gasket kit DN50")), "the administrator creates it");
    }

    [Fact] // CSE-R5-16 / K251: issuing to a site A order from a site B bin is 409 storeroom_other_site and nothing moves; a site A bin issues (sibling)
    public async Task CSE16_GivenOtherSiteBin_WhenIssued_Then409StoreroomOtherSite()
    {
        var w = await WoAsync(fx, "g4-other-site");
        var (part, _, mainB) = await StockedAsync(fx, w.I, w.I.SiteB, 5m);
        var (roomA, mainA) = await StoreroomAsync(fx, w.I, w.I.SiteA);
        await ReceiveOkAsync(w.Admin, part, mainA, 3m, w.I.Each, 2.5m);
        var wo = await OrderAsync(fx, w);
        var line = await CatalogueLineAsync(w.Admin, wo, part, 2m, roomA);

        await RefusedAsync(await IssueAsync(w.Admin, wo, line, mainB, 2m), 409, "storeroom_other_site", "issue from another site's bin");

        Assert.Equal(5m, await OnHandAsync(fx, w.Org, part, mainB));
        await OkAsync(await IssueAsync(w.Admin, wo, line, mainA, 2m), "issue from the order's site");
        Assert.Equal(1m, await OnHandAsync(fx, w.Org, part, mainA));
    }

    [Fact] // CSE-R5-34: the label route answers the same 404 body for a bin of a site the caller cannot see and for a missing bin
    public async Task CSE34_GivenOutOfSiteBin_WhenLabelled_ThenSameBodyAsMissing()
    {
        var x = await CtxAsync(fx, "g4-labels");
        var (_, mainB) = await StoreroomAsync(fx, x, x.SiteB);
        var siteA = await SiteRoleUserAsync(fx, x, "g4lbl", [x.SiteA], "inventory.view");
        var missing = await NotFoundBodyAsync(await siteA.Client.PostAsync(Labels, new { binIds = new[] { Guid.CreateVersion7() } }), "missing bin");

        Assert.Equal(missing, await NotFoundBodyAsync(await siteA.Client.PostAsync(Labels, new { binIds = new[] { mainB } }), "out-of-site bin"));
    }

    [Fact] // CSE-R5-37: GET /inventory/consistency needs inventory.administer on ALL sites: a holder at one site is 403; the administrator reads it (control)
    public async Task CSE37_GivenSiteLimitedAdministrator_WhenConsistencyRead_Then403()
    {
        var x = await CtxAsync(fx, "g4-consistency");
        var limited = await SiteRoleUserAsync(fx, x, "g4cons", [x.SiteA], "inventory.view", "inventory.administer");

        Assert.Equal(HttpStatusCode.Forbidden, (await limited.Client.GetAsync(Consistency)).StatusCode);
        await OkAsync(await x.Admin.GetAsync(Consistency), "the administrator (all sites)");
    }

    [Fact] // CSE-R5-36: a second settings draft withdraws the first on the record (inventory.settings.withdrawn audited once); the first is no longer pending and cannot be approved (409 draft_not_pending)
    public async Task CSE36_GivenPendingDraft_WhenNewDraftSaved_ThenWithdrawalAudited()
    {
        var x = await CtxAsync(fx, "g4-settings");
        var path = Inv.Api + "/inventory/settings";
        var first = Guid.Parse(S(await StatusAsync(await x.Admin.PutAsync(path, new { allowNegativeStock = true, reason = "Allow overrides during the stock take (QA)" }), HttpStatusCode.Accepted, "first draft"), "draftId")!);
        var seq = await MaxSeqAsync(fx, x.Org);

        var second = Guid.Parse(S(await StatusAsync(await x.Admin.PutAsync(path, new { allowNegativeStock = false, reason = "Changed my mind (QA)" }), HttpStatusCode.Accepted, "second draft"), "draftId")!);

        Assert.Equal(1L, await AuditSinceAsync(fx, x.Org, "inventory.settings.withdrawn", seq));
        var pending = (System.Text.Json.Nodes.JsonObject)(await OkAsync(await x.Admin.GetAsync(path), "GET settings"))["pendingDraft"]!;
        Assert.Equal(second.ToString(), S(pending, "draftId"));
        await RefusedAsync(await x.Admin2.PostAsync($"{path}/drafts/{first}/approve", null), 409, "draft_not_pending", "approve the withdrawn draft");
        await OkAsync(await x.Admin2.PostAsync($"{path}/drafts/{second}/approve", null), "approve the pending draft");
    }
}
