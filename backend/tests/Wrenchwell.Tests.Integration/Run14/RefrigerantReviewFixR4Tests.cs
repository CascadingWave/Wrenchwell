using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run14.R14;
using static Wrenchwell.Tests.Integration.Run14.R14R2;
using static Wrenchwell.Tests.Integration.Run14.R14R3;
using static Wrenchwell.Tests.Integration.Run14.R14R4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run14;

/// <summary>
/// Run 14 R4 review fixes (QA H18, red first against 855cd3eb), integration layer. Synthetic data only, fixed scenario dates (R14.Date of the
/// scenario year Y). Reuses R14R4 (chain worlds, routes, clock and link reads, jobs). QA seams (the Developer builds to them or raises them):
/// J1. R4-1: a body-supplied work order id that names an EXISTING order not of this record's appliance and site is answered 404 (an id the
///     caller may not use is not found), nothing is linked and the detail does not list it; the same id already linked to this record replays.
/// J2. R4-2: the restatement sweep never starves: 501 no-action rows (set-up: copies of the real row naming runs that do not exist, older than
///     it, inserted in replica mode, never asserted) ahead of one actionable row do not stop the actionable row being flagged.
/// J3. R4-3: a submission with no request-window clock to judge it (set-up: the window's review task points elsewhere) never moves the repair
///     due date; it is refused 409 with a code, or recorded without a move (the REF-46 wording "flagged ... and does not move the date").
/// J4. R4-4: start_record_move moves only the chain clocks that start on the exceedance date being restated; a clock of the chain that starts
///     later (the follow-up window from a held initial test) is untouched and the decision succeeds.
/// J5. R4-5: an outcome entry reason over 500 characters is 422 naming the field reason (spec 2.2: reason 10 to 500).
/// </summary>
public sealed class RefrigerantReviewFixR4Tests(TestDatabase fx)
{
    private Task<long> LinksToAsync(Guid org, Guid record, Guid target) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r AND target_id = @t", ("r", record), ("t", target));

    private async Task<Guid> RepairOrderOfAsync(Guid org, Guid record) => Guid.Parse(await FieldAsync(fx, org, record, "repair_work_order_id"));

    // ================================================================================================ R4-1 body-supplied work order id

    [Fact] // R4-1: the repair order of an exceedance at Plant 2 supplied as id on a Plant 1 record by Elena (Plant 1): 404, no link row, the detail does not list it. Red now: CreateFromTemplateAsync returns the existing order before any template, asset, site or work_orders.create check, and the link is written
    public async Task FIX_R4_1_GivenOrderOfAnotherSite_WhenSuppliedAsId_Then404NoLink()
    {
        var c = await ChainWorldAsync(fx, "fx41a", alsoPlant2: true);
        // set-up (never asserted; QA H18 revision): any existing order at Plant 2. The Plant 2 world has no approved method, so an order made at
        // Plant 1 (another appliance's repair order) is moved to a Plant 2 room in replica mode
        var other = await OtherApplianceAsync(fx, c.L, "RK-9 Harbor");
        await PostExceedingAsync(c.L, Date(3, 2), appliance: other);
        var foreign = await RepairOrderOfAsync(c.L.Org, await OneExAsync(fx, c.L.Org, other));
        var room = await RoomAsync(fx, c.L.W, c.L.W.Plant2, "Depot South cooler");
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET location_id = @l WHERE id = @w", ("l", room), ("w", foreign));
        var elena = await ElenaAsync(fx, c.L);
        var res = await ExWorkOrderAsync(elena.Client, c.Record, LeakInspectionTpl, id: foreign);
        var text = await BodyAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"an order of another site supplied as id is not found: {(int)res.StatusCode} {text}");
        Assert.DoesNotContain(foreign.ToString(), text, StringComparison.Ordinal);
        Assert.Equal(0L, await LinksToAsync(c.L.Org, c.Record, foreign));
        Assert.DoesNotContain(Arr(await DetailAsync(c.L.Dana, c.Record), "workOrders"), w => R9Calc.G(w, "id") == foreign);
    }

    [Fact] // R4-1: the repair order of ANOTHER APPLIANCE at the same site supplied as id by the administrator: 404, no link row, the detail does not list it. Red now: the existing order is returned and linked to this record
    public async Task FIX_R4_1_GivenOrderOfAnotherAppliance_WhenSuppliedAsId_Then404NoLink()
    {
        var c = await ChainWorldAsync(fx, "fx41b");
        var other = await OtherApplianceAsync(fx, c.L, "RK-8 Harbor");
        await PostExceedingAsync(c.L, Date(3, 2), appliance: other);
        var foreign = await RepairOrderOfAsync(c.L.Org, await OneExAsync(fx, c.L.Org, other));
        var res = await ExWorkOrderAsync(c.L.Dana, c.Record, LeakInspectionTpl, id: foreign);
        var text = await BodyAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"an order of another appliance supplied as id is not found: {(int)res.StatusCode} {text}");
        Assert.Equal(0L, await LinksToAsync(c.L.Org, c.Record, foreign));
        Assert.DoesNotContain(Arr(await DetailAsync(c.L.Dana, c.Record), "workOrders"), w => R9Calc.G(w, "id") == foreign);
    }

    [Fact] // R4-1 control (allowed replay): the same id already linked to this record (same appliance and site, work_orders.create) answers 200 or 201 and there is still one link
    public async Task FIX_R4_1_GivenOwnLinkedOrder_WhenReplayedWithId_ThenOkOneLink()
    {
        var c = await ChainWorldAsync(fx, "fx41c");
        var id = Guid.CreateVersion7();
        await R12Rec.CreatedAsync(await ExWorkOrderAsync(c.L.Dana, c.Record, LeakInspectionTpl, id: id), "the inspection order");
        var again = await ExWorkOrderAsync(c.L.Dana, c.Record, LeakInspectionTpl, id: id);
        Assert.True(again.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"the replay of the own order: {(int)again.StatusCode} {await BodyAsync(again)}");
        Assert.Equal(1L, await LinksToAsync(c.L.Org, c.Record, id));
    }

    // ================================================================================================ R4-2 sweep starvation

    [Fact] // R4-2: 501 no-action restatement rows (set-up, replica mode, older) ahead of the real case (a) row: the job still flags the chain and writes start_record_changed once. Red now: the sweep reads the oldest 500 rows and skips no-action rows without marking them, so the real row is never reached
    public async Task FIX_R4_2_GivenFiveHundredOneNoActionRowsAhead_WhenJobRuns_ThenActionableRowFlagged()
    {
        var c = await ChainWorldAsync(fx, "fx42");
        Now = T(Date(3, 5), 9);
        await R9Calc.OkAsync(await CorrectAsync(c.L.Dana, c.Tx, "Quantity corrected after weigh-in", NewEntry(c.L.A, c.L.Type, "12.0000", T(Date(2, 25)))), "correct the date");
        await RecomputeAndNoticeAsync(c.L.Org);
        // set-up (never asserted): 501 copies of the real row, older than it, naming runs that do not exist (no action for the sweep)
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.refrigerant_restatement (org_id, id, recompute_request_id, appliance_asset_id, site_id, old_run_id, new_run_id, old_state, new_state, old_rate_exact,
              new_rate_exact, status_changed, trigger_kind, trigger_ref, created_at, created_by, updated_at, updated_by, row_version)
            SELECT r.org_id, uuidv7(), r.recompute_request_id, r.appliance_asset_id, r.site_id, uuidv7(), uuidv7(), r.old_state, r.new_state, r.old_rate_exact, r.new_rate_exact,
                   r.status_changed, r.trigger_kind, r.trigger_ref, r.created_at - interval '1 day' - make_interval(secs => g), r.created_by, r.updated_at, r.updated_by, 1
            FROM (SELECT * FROM app.refrigerant_restatement WHERE org_id = @o ORDER BY created_at DESC, id DESC LIMIT 1) r, generate_series(1, 501) g
            """, ("o", c.L.Org));
        await RestatementJobAsync(c.L.Org, T(Date(3, 5), 10));
        Assert.NotEqual(string.Empty, (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).ReviewSince);
        Assert.Equal(1L, await AuditAsync(fx, c.L.Org, StartRecordChanged));
    }

    // ================================================================================================ R4-3 submission with no judging window

    [Fact] // R4-3: an on-time-looking submission when the request window clock cannot be found (set-up: its review task points elsewhere): the repair due stays 31 Mar, and the call is refused 409 with a code or recorded with moved false (REF-46 wording: flagged and the date not moved). Red now: with no judge the submission counts as on time and moves the due to 30 May
    public async Task FIX_R4_3_GivenNoJudgingWindow_WhenSubmitted_ThenDueNotMoved()
    {
        var c = await ChainWorldAsync(fx, "fx43");
        Now = T(Date(3, 10), 9);
        var made = await R12Rec.CreatedAsync(await RequestAsync(c.L.Dana, c.Record, OtherLaw), "the request");
        var req = R9Calc.G(made, "id")!.Value;
        var window = R9Calc.G(made, "windowClockId");
        Assert.True(window is not null, "set-up: the request started its window clock");
        // set-up (never asserted): the window's review task no longer names the request record, so no clock judges the submission
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.review_task SET subject_id = uuidv7() WHERE org_id = @o AND clock_id = @k", ("o", c.L.Org), ("k", window!.Value));
        var res = await SubmitAsync(c.L.Dana, req, "request", Date(3, 10), Date(5, 30));
        var text = await BodyAsync(res);
        Assert.Equal(c.Repair.Due, (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Due);
        Assert.Empty(await ExtensionsAsync(fx, c.L.Org, c.Repair.Id));
        Assert.True((res.StatusCode == HttpStatusCode.Conflict && (await CodeAsync(res)).Length is > 0 and < 80) || (res.IsSuccessStatusCode && text.Contains("\"movedDue\":false", StringComparison.Ordinal)),
            $"refused 409 with a code, or recorded without a move: {(int)res.StatusCode} {text}");
    }

    // ================================================================================================ R4-4 move only the clocks on the restated date

    [Fact] // R4-4: the chain holds the repair clock (from 1 Mar) and the follow-up clock (from the held initial test of 21 Mar); the addition date is restated to 25 Feb and Elena decides start_record_move: 201, the repair clock starts 25 Feb, the follow-up clock still starts 21 Mar with no correction row. Red now: MoveStartAsync applies the new date to every open clock
    public async Task FIX_R4_4_GivenLaterClockInChain_WhenStartMoved_ThenOnlyExceedanceDateClocksMove()
    {
        var c = await ChainWorldAsync(fx, "fx44");
        var leak = await LeakOkAsync(c.L.Dana, c.Record, Date(3, 2));
        Now = T(Date(3, 5), 11);
        await RepairedOkAsync(c.L.Dana, fx, c.L.Org, c.Record, leak, Date(3, 5));
        Now = T(Date(3, 21), 10);
        await TestOkAsync(c.L.Dana, c.Record, "initial_test", "held", Date(3, 21), leak);
        await Starter4Async(c.L.Org, T(Date(3, 21), 11));
        var follow = await ChainClockAsync(fx, c.L.Org, c.Record, Followup);
        Assert.Equal(Ds(Date(3, 21)), follow.Start);
        Now = T(Date(3, 22), 9);
        await R9Calc.OkAsync(await CorrectAsync(c.L.Dana, c.Tx, "Quantity corrected after weigh-in", NewEntry(c.L.A, c.L.Type, "12.0000", T(Date(2, 25)))), "correct the date");
        await RecomputeAndNoticeAsync(c.L.Org);
        await RestatementJobAsync(c.L.Org, T(Date(3, 22), 10));
        var elena = await ElenaAsync(fx, c.L);
        var res = await DecideExAsync(elena.Client, c.Record, "start_record_move", "approved", "Weigh ticket shows the addition on 25 Feb; apply the restated start");
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"the decision succeeds: {(int)res.StatusCode} {await BodyAsync(res)}");
        Assert.Equal(Ds(Date(2, 25)), (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Start);
        var after = await ChainClockAsync(fx, c.L.Org, c.Record, Followup);
        Assert.Equal([follow.Start, follow.Due], [after.Start, after.Due]);
        Assert.Empty(await CorrectionsAsync(fx, c.L.Org, follow.Id));
    }

    // ================================================================================================ R4-5 outcome reason length

    [Fact] // R4-5 (guard, green at 855cd3eb): an outcome entry whose reason is 501 characters is 422 naming reason and no outcome entry is written. The shipped layout already refuses it (outcome field reason max_length 500, the layout check before the hook); the hook itself checks only the minimum
    public async Task FIX_R4_5_GivenOutcomeReasonOver500_WhenSaved_Then422Reason()
    {
        var c = await ChainWorldAsync(fx, "fx45");
        Now = T(Date(3, 2), 10);
        var body = R12Rec.EntryBody("outcome", new() { ["outcome_kind"] = "failed", ["reason"] = ("Leak at the same coil continued after repair. " + new string('x', 501)).Substring(0, 501) }, T(Date(3, 2), 9));
        body["status"] = "confirmed_by_person";
        Assert.Equal(501, ((string)((Dictionary<string, object?>)body["fields"]!)["reason"]!).Length);
        var res = await R12Rec.EntryAsync(c.L.Dana, c.Record, body);
        var text = await BodyAsync(res);
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity && text.Contains("reason", StringComparison.Ordinal), $"422 naming reason: {(int)res.StatusCode} {text}");
        Assert.Empty(await EntryRowsAsync(fx, c.L.Org, c.Record, "outcome"));
    }

    // ================================================================================================ fix delta (orchestrator review of e7b1c92c)

    /// <summary>Restates the chain's addition <paramref name="tx"/> to <paramref name="to"/> on <paramref name="on"/>, runs the recompute and the job, and Elena applies the move; the corrected transaction id.</summary>
    private async Task<Guid> RestateAndMoveAsync(Chain c, R2Pack.Person elena, Guid tx, DateOnly to, DateOnly on, string why)
    {
        Now = T(on, 9);
        await R9Calc.OkAsync(await CorrectAsync(c.L.Dana, tx, "Quantity corrected after weigh-in", NewEntry(c.L.A, c.L.Type, "12.0000", T(to))), $"correct the date to {Ds(to)}");
        await RecomputeAndNoticeAsync(c.L.Org);
        await RestatementJobAsync(c.L.Org, T(on, 10));
        var flagged = (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).ReviewSince;
        if (flagged == string.Empty)
        {
            var rows = await fx.AsAppAsync(c.L.Org, q => Sql.RowsAsync(q, """
                SELECT r.old_state, r.new_state, r.trigger_kind, coalesce(o.root_run_id::text, ''), coalesce(n.root_run_id::text, ''), r.created_at::text
                FROM app.refrigerant_restatement r LEFT JOIN app.calc_run o ON o.id = r.old_run_id LEFT JOIN app.calc_run n ON n.id = r.new_run_id ORDER BY r.created_at
                """));
            Assert.Fail($"the restatement job flags the chain for the move to {Ds(to)}: restatement rows [{string.Join(" || ", rows)}]; start_record_changed [{await AuditTextAsync(fx, c.L.Org, StartRecordChanged)}]; record source_ref {await SourceRefOfAsync(fx, c.L.Org, c.Record)}");
        }

        Now = T(on, 11);
        var res = await DecideExAsync(elena.Client, c.Record, "start_record_move", "approved", why);
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"start_record_move to {Ds(to)}: {(int)res.StatusCode} {await BodyAsync(res)}");
        return await CorrectionOfAsync(fx, c.L.Org, tx);
    }

    [Fact] // FX2-1: two successive restatements of one chain (1 Mar -> 25 Feb, then 25 Feb -> 20 Feb), each applied by start_record_move: after the second the repair clock starts 20 Feb (due 20 Feb + the content length) with a second start_record correction. Red now: MoveStartAsync moves only clocks whose start equals the record field exceedance_date (written once, 1 Mar), so the second move matches no clock, yet the flag is cleared and the decision reported applied
    public async Task FIX_FX2_1_GivenSecondRestatement_WhenStartMovedAgain_ThenRepairClockMovesToSecondDate()
    {
        var c = await ChainWorldAsync(fx, "fx2a");
        var elena = await ElenaAsync(fx, c.L);
        var tx2 = await RestateAndMoveAsync(c, elena, c.Tx, Date(2, 25), Date(3, 5), "Weigh ticket shows the addition on 25 Feb; apply the restated start");
        Assert.Equal(Ds(Date(2, 25)), (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Start);
        await RestateAndMoveAsync(c, elena, tx2, Date(2, 20), Date(3, 8), "Site log shows the addition on 20 Feb; apply the second restated start");
        var k = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal([Ds(Date(2, 20)), Ds(Date(2, 20).AddDays(ContentInt(Repair, "value")))], [k.Start, k.Due]);
        Assert.Equal(2, (await CorrectionsAsync(fx, c.L.Org, k.Id)).Count(r => r.StartsWith("start_record|", StringComparison.Ordinal)));
    }

    [Fact] // FX2-2: a submission with no judging window clock (set-up as R4-3) is recorded flagged_for_review without a move; then someone is told: an open review task on the request or the exceedance record, OR a notice about either to an approver (Elena, refrigerant.approve, or Dana, administrator). Red now: the flag is written to the audit row only and nobody is told
    public async Task FIX_FX2_2_GivenUnjudgedSubmission_WhenRecorded_ThenApproverTaskOrNotice()
    {
        var c = await ChainWorldAsync(fx, "fx2b");
        var elena = await ElenaAsync(fx, c.L);
        Now = T(Date(3, 10), 9);
        var made = await R12Rec.CreatedAsync(await RequestAsync(c.L.Dana, c.Record, OtherLaw), "the request");
        var req = R9Calc.G(made, "id")!.Value;
        var window = R9Calc.G(made, "windowClockId");
        Assert.True(window is not null, "set-up: the request started its window clock");
        // set-up (never asserted): the window's review task no longer names the request record, so no clock judges the submission
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.review_task SET subject_id = uuidv7() WHERE org_id = @o AND clock_id = @k", ("o", c.L.Org), ("k", window!.Value));
        const string Tasks = "SELECT count(*) FROM app.review_task WHERE state = 'open' AND subject_id IN (@q, @r)";
        const string Notices = "SELECT count(*) FROM app.notification WHERE subject_record_id IN (@q, @r) AND recipient_user_id IN (@e, @d)";
        var tasksBefore = await fx.CountAsync(c.L.Org, Tasks, ("q", req), ("r", c.Record));
        var noticesBefore = await fx.CountAsync(c.L.Org, Notices, ("q", req), ("r", c.Record), ("e", elena.Id), ("d", c.L.W.DanaId));
        var res = await SubmitAsync(c.L.Dana, req, "request", Date(3, 10), Date(5, 30));
        Assert.True(res.IsSuccessStatusCode, $"set-up: the unjudged submission is recorded (R4-3 fix): {(int)res.StatusCode} {await BodyAsync(res)}");
        Assert.Equal(c.Repair.Due, (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Due);
        var tasks = await fx.CountAsync(c.L.Org, Tasks, ("q", req), ("r", c.Record)) - tasksBefore;
        var notices = await fx.CountAsync(c.L.Org, Notices, ("q", req), ("r", c.Record), ("e", elena.Id), ("d", c.L.W.DanaId)) - noticesBefore;
        Assert.True(tasks >= 1 || notices >= 1, $"the flagged submission reaches an approver: new open tasks {tasks}, new notices to Elena or Dana {notices}");
    }

    [Fact] // FX2 nit: an id already used on this record for ref_leak_inspection, supplied with another template (ref_initial_test): 404 (the id is not usable for that template), still one link and no second order. Red if the existing order is replayed under the other template
    public async Task FIX_FX2_Nit_GivenOwnOrderOfOtherTemplate_WhenSuppliedAsId_Then404()
    {
        var c = await ChainWorldAsync(fx, "fx2c");
        var id = Guid.CreateVersion7();
        await R12Rec.CreatedAsync(await ExWorkOrderAsync(c.L.Dana, c.Record, LeakInspectionTpl, id: id), "the inspection order");
        var orders = await OrderCountAsync(fx, c.L.Org);
        var res = await ExWorkOrderAsync(c.L.Dana, c.Record, InitialTestTpl, id: id);
        Assert.True(res.StatusCode == HttpStatusCode.NotFound, $"an id of another template is not found: {(int)res.StatusCode} {await BodyAsync(res)}");
        Assert.Equal(1L, await LinksToAsync(c.L.Org, c.Record, id));
        Assert.Equal(orders, await OrderCountAsync(fx, c.L.Org));
    }
}
