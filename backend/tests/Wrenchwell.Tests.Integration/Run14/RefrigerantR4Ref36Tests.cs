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
/// Run 14 R4, REF-36 (red first, PARTIAL; RR11, RR12, RC6, RC14, H5; spec 3.1, 3.3, 4.2, 4.3): correction of the start record. Case (a) the
/// date moved: the restatement job flags the chain and opens a task (F1398, QA H18: it never moves a clock; corrected_by stays NOT NULL), and
/// a person's start_record_move decision (seam S1) moves every open clock of the chain (kind start_record, cause restatement:&lt;row&gt;,
/// corrected_by the person); the record field stays and a calc_recompute addendum is written. With a recorded extension or an open pause the
/// job flags and opens a task with moved false. Case (b) a recompute makes an
/// earlier result exceed: a confirm task first, then a late-discovered chain at the person's confirm. Case (c) the exceedance is removed: flag,
/// task and notice; only a person with refrigerant.approve closes as not applicable; work orders stay. Person-only, replay and isolation.
/// </summary>
public sealed class RefrigerantR4Ref36Tests(TestDatabase fx)
{
    private Task<long> AddendaAsync(Guid org, Guid record, string kind = "calc_recompute") =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @r AND kind = @k", ("r", record), ("k", kind));

    private Task<long> OpenTaskCountAsync(Guid org) => fx.CountAsync(org, "SELECT count(*) FROM app.review_task WHERE state = 'open'");

    /// <summary>The latest refrigerant_restatement row of the organization (R3 M234; the cause of a case (a) apply is restatement:&lt;row id&gt;).</summary>
    private async Task<Guid> RestatementRowAsync(Guid org)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.refrigerant_restatement ORDER BY created_at, id"));
        Assert.True(rows.Count >= 1, "R3: the correction wrote a refrigerant_restatement row");
        return Guid.Parse(rows[^1]);
    }

    private Task<Guid> RootOfRunAsync(Guid org, Guid run) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT root_run_id FROM app.calc_run WHERE id = @r", ("r", run)));

    /// <summary>The correction of <paramref name="tx"/> to a new entry (R2 reversal plus new entry) by Dana on <paramref name="on"/>.</summary>
    private static async Task CorrectTxAsync(LW l, Guid tx, string lb, DateOnly occurred, DateOnly on, string reason = "Quantity corrected after weigh-in")
    {
        Now = T(on, 9);
        await R9Calc.OkAsync(await CorrectAsync(l.Dana, tx, reason, NewEntry(l.A, l.Type, lb, T(occurred))), $"correct the addition to {lb} lb on {Ds(occurred)}");
    }

    [Fact] // REF-36-AC1 (F1398, QA H18): case (a): the addition of 1 Mar corrected to 25 Feb; the restatement job moves NOTHING (corrected_by stays NOT NULL: a correction is a person's act): it flags the chain, opens one task and notifies ref_clock_under_review, start_record_changed names case a; Elena's start_record_move decision then moves the repair clock to 25 Feb -> 27 Mar, a start_record correction row by Elena with cause restatement:<row> keeps 1 Mar -> 31 Mar with shortens, the record field stays 1 Mar with one calc_recompute addendum, start_corrected names Elena and the cause, the flag clears, ref_clock_start_corrected notified
    public async Task REF36_AC1_GivenDateMoved_WhenRestatementJobRunsAndPersonApplies_ThenClockMovedOldKept()
    {
        var c = await ChainWorldAsync(fx, "36a1");
        await CorrectTxAsync(c.L, c.Tx, "12.0000", Date(2, 25), Date(3, 5));
        await RecomputeAndNoticeAsync(c.L.Org);
        var tasksBefore = await OpenTaskCountAsync(c.L.Org);
        await RestatementJobAsync(c.L.Org, T(Date(3, 5), 10));
        Assert.Equal(1L, await ExCountAsync(fx, c.L.Org, c.L.A)); // case (a) never makes a second chain
        var flagged = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal([Ds(Date(3, 1)), Ds(Date(3, 31))], [flagged.Start, flagged.Due]); // F1398: the job never moves a clock
        Assert.NotEqual(string.Empty, flagged.ReviewSince);
        Assert.Empty(await CorrectionsAsync(fx, c.L.Org, flagged.Id));
        Assert.Equal(0L, await AuditAsync(fx, c.L.Org, StartCorrected));
        Assert.Equal(tasksBefore + 1, await OpenTaskCountAsync(c.L.Org)); // one task for the roles
        await OneNoticePerRecipientAsync(fx, c.L.Org, UnderReviewNotice);
        Assert.Contains("\"a\"", (await AuditTextAsync(fx, c.L.Org, StartRecordChanged)).Replace("\":\"a\"", "\": \"a\"", StringComparison.Ordinal), StringComparison.Ordinal);

        var tom = await TomAsync(fx, c.L);
        Now = T(Date(3, 6), 9);
        Is(await DecideExAsync(tom.Client, c.Record, "start_record_move", "approved", "Weigh ticket shows the addition on 25 Feb; apply the restated start"),
            HttpStatusCode.Forbidden, "Tom has no refrigerant.approve (F1398: only an approver applies the move)");
        Assert.Empty(await CorrectionsAsync(fx, c.L.Org, flagged.Id));
        var elena = await ElenaAsync(fx, c.L);
        await R12Rec.CreatedAsync(await DecideExAsync(elena.Client, c.Record, "start_record_move", "approved", "Weigh ticket shows the addition on 25 Feb; apply the restated start"),
            "Elena applies the restated start");
        var k = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal([Ds(Date(2, 25)), Ds(Date(3, 27)), string.Empty], [k.Start, k.Due, k.ReviewSince]);
        var row = (await CorrectionsAsync(fx, c.L.Org, k.Id)).Single().Split('|');
        Assert.Equal(["start_record", Ds(Date(3, 1)), Ds(Date(3, 31)), Ds(Date(2, 25)), Ds(Date(3, 27))], row[..5]);
        Assert.Equal("restatement:" + await RestatementRowAsync(c.L.Org), row[5]);
        Assert.Equal(elena.Id.ToString(), row[7]); // corrected_by is the person (F1398)
        Assert.Equal(Ds(Date(3, 1)), await FieldAsync(fx, c.L.Org, c.Record, "exceedance_date"));
        Assert.Equal(1L, await AddendaAsync(c.L.Org, c.Record));
        var audit = await AuditTextAsync(fx, c.L.Org, StartCorrected);
        Assert.Contains(elena.Id.ToString(), audit, StringComparison.Ordinal);
        Assert.Contains("restatement:", audit, StringComparison.Ordinal);
        var view = ClockOf(await DetailAsync(c.L.Dana, c.Record), Repair);
        Assert.True(view is not null && view.ToJsonString().Contains("\"shortens\":true", StringComparison.Ordinal), "the view shows the old and new dates with shortens true: " + view?.ToJsonString());
        await OneNoticePerRecipientAsync(fx, c.L.Org, StartCorrectedNotice);
    }

    [Fact] // REF-36-AC2: case (b): 3 lb on 20 Feb corrected to 23 lb exceeds on recompute: before the confirm no record, work order or clock and one confirm task and notice; Marcus confirms on 5 Apr: one record late_discovered from 20 Feb, repair due 22 Mar, breached at the next job (open), one unassigned order, created audit late_discovered true
    public async Task REF36_AC2_GivenRecomputeExceeds_WhenConfirmed_ThenLateDiscoveredChainOverdue()
    {
        var l = await WorldR4Async(fx, "36a2");
        var marcus = await MarcusAsync(fx, l);
        var tx = TxId(await R12Rec.CreatedAsync(await PostAtAsync(l.Dana, AddBody(l.A, l.Type, "3.0000", T(Date(2, 20)))), "3 lb on 20 Feb"));
        await CorrectTxAsync(l, tx, "23.0000", Date(2, 20), Date(4, 1));
        await RecomputeAndNoticeAsync(l.Org);
        await CandidateJobAsync(l.Org, T(Date(4, 1), 10));
        Assert.Equal(0L, await ExCountAsync(fx, l.Org));
        Assert.Equal(0L, await OrderCountAsync(fx, l.Org));
        Assert.Empty(await ChainAsync(fx, l.Org));
        var tasks = await TasksOfAsync(fx, l.Org, ConfirmTemplate);
        Assert.Single(tasks);
        await OneNoticePerRecipientAsync(fx, l.Org, ConfirmNotice);
        var p = tasks[0].Split('|');
        var root = await RootOfRunAsync(l.Org, Guid.Parse(p[2]));
        Now = T(Date(4, 5), 9);
        var j = await R12Rec.CreatedAsync(await CreateExAsync(marcus.Client, l.A, root, Guid.Parse(p[0])), "Marcus confirms the task");
        var record = await OneExAsync(fx, l.Org, l.A);
        Assert.Equal(record, R9Calc.G(j, "exceedanceId"));
        Assert.Equal("true", await FieldAsync(fx, l.Org, record, "late_discovered"));
        var k = await ChainClockAsync(fx, l.Org, record, Repair);
        Assert.Equal([Ds(Date(2, 20)), Ds(Date(3, 22))], [k.Start, k.Due]);
        Assert.True(k.LateDiscovered, "the clock is flagged late_discovered (M251)");
        await BreachAsync(l.Org, T(Date(4, 6), 1));
        Assert.Equal("breached", (await ChainClockAsync(fx, l.Org, record, Repair)).Status);
        var o = (await OrdersAsync(fx, l.Org, record)).Single().Split('|');
        Assert.Equal("0", o[5]);
        Assert.Contains("\"late_discovered\": true", (await AuditTextAsync(fx, l.Org, ExCreated)).Replace("\":true", "\": true", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Single(await TasksOfAsync(fx, l.Org, ConfirmTemplate, "done")); // the confirm completes the task
    }

    [Fact] // REF-36-AC3: case (c): 18 lb corrected to 8 lb no longer exceeds: the clock still runs, flagged start_record_review_since, a task and ref_clock_under_review; Tom's decision is 403; Elena's decision closes not_applicable_start_corrected with clocks.clock.not_applicable naming her and the reason; the repair order is still open; no clock row deleted
    public async Task REF36_AC3_GivenExceedanceRemoved_WhenApproverDecides_ThenClosedNotApplicableOrdersStay()
    {
        var l = await WorldR4Async(fx, "36a3");
        var tx = await PostExceedingAsync(l, Date(3, 1), lb: "18.0000");
        var record = await OneExAsync(fx, l.Org, l.A);
        var rows = await ClockRowCountAsync(fx, l.Org);
        await CorrectTxAsync(l, tx, "8.0000", Date(3, 1), Date(3, 6));
        await RecomputeAndNoticeAsync(l.Org);
        await RestatementJobAsync(l.Org, T(Date(3, 6), 10));
        var k = await ChainClockAsync(fx, l.Org, record, Repair);
        Assert.Equal("running", k.Status);
        Assert.NotEqual(string.Empty, k.ReviewSince);
        await OneNoticePerRecipientAsync(fx, l.Org, UnderReviewNotice);
        Assert.True(await AuditAsync(fx, l.Org, StartUnderReview) >= 1, "clocks.clock.start_under_review");
        var tom = await TomAsync(fx, l);
        Is(await DecideExAsync(tom.Client, record, "start_record_not_applicable", "approved", "Quantity corrected after weigh-in; addition was 8 lb, see ticket 4471"),
            HttpStatusCode.Forbidden, "Tom has no refrigerant.approve");
        var elena = await ElenaAsync(fx, l);
        const string Reason = "Quantity corrected after weigh-in; addition was 8 lb, see ticket 4471";
        await R12Rec.CreatedAsync(await DecideExAsync(elena.Client, record, "start_record_not_applicable", "approved", Reason), "Elena decides");
        var after = await ChainClockAsync(fx, l.Org, record, Repair);
        Assert.Equal("not_applicable_start_corrected", after.ClosedReasonKind);
        var audit = await AuditTextAsync(fx, l.Org, NotApplicable);
        Assert.Contains(elena.Id.ToString(), audit, StringComparison.Ordinal);
        Assert.Contains("ticket 4471", audit, StringComparison.Ordinal);
        var o = (await OrdersAsync(fx, l.Org, record)).Single(r => r.Split('|')[6] == "repair").Split('|');
        Assert.DoesNotContain(o[3], new[] { "closed", "cancelled", "completed" });
        Assert.Equal(rows, await ClockRowCountAsync(fx, l.Org));
        Assert.Contains("not_applicable", await TaskStateAsync(fx, l.Org, after.Id), StringComparison.Ordinal);
    }

    [Fact] // REF-36-AC4: an API key, a rule, an import batch, AI and sync posting the decision and the correction are refused 403 regulated_action_person_only; action_refused is written (own transaction) with the actor kind; the clock and flag are unchanged; no approval queue
    public async Task REF36_AC4_GivenNonPersons_WhenDecidingOrCorrecting_ThenRefused()
    {
        var c = await ChainWorldAsync(fx, "36a4");
        await NonPersonsRefusedAsync(c.L.Org, "ExceedanceService", "DecideAsync", new { decisionKind = "start_record_not_applicable", decision = "approved", reason = "Imported decision from the CMMS" },
            [c.Record], "decide not applicable");
        await NonPersonsRefusedAsync(c.L.Org, "ClockCorrectionService", "CorrectSubjectClockAsync", new { newStartLocalDate = Ds(Date(2, 25)), reason = "Imported start correction" },
            [c.Repair.Id], "correct the clock start");
        await KeyRefusedAsync(fx, c.L, DecisionsPath(c.Record), new { decisionKind = "start_record_not_applicable", decision = "approved", reason = "Gateway decision" }, "the decision route");
        await KeyRefusedAsync(fx, c.L, CorrectionsPath(c.Repair.Id), new { newStartLocalDate = Ds(Date(2, 25)), reason = "Gateway correction" }, "the correction route");
        Assert.True(await AuditAsync(fx, c.L.Org, ActionRefused) >= 10, "one refusal row per call survives");
        Assert.Contains("rule", await AuditTextAsync(fx, c.L.Org, ActionRefused), StringComparison.Ordinal);
        var k = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal([c.Repair.Start, c.Repair.Due, c.Repair.Status, string.Empty], [k.Start, k.Due, k.Status, k.ClosedReasonKind]);
        Assert.Empty(await CorrectionsAsync(fx, c.L.Org, k.Id));
    }

    [Fact] // REF-36-AC5 (pause): an open mothball pause and a correction that moves the date: the restatement job moves nothing, flags the clocks, opens one task, start_record_changed names case a with moved false
    public async Task REF36_AC5_GivenOpenPause_WhenDateMoved_ThenFlaggedNotMoved()
    {
        var c = await ChainWorldAsync(fx, "36a5");
        Now = T(Date(3, 3), 9);
        await MothballOkAsync(c.L.Dana, c.L.A);
        await Starter4Async(c.L.Org, T(Date(3, 3), 10));
        Assert.Equal("paused", (await ChainClockAsync(fx, c.L.Org, c.Record, Repair)).Status);
        await CorrectTxAsync(c.L, c.Tx, "12.0000", Date(2, 25), Date(3, 5));
        await RecomputeAndNoticeAsync(c.L.Org);
        await RestatementJobAsync(c.L.Org, T(Date(3, 5), 10));
        var k = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal(c.Repair.Start, k.Start);
        Assert.Empty(await CorrectionsAsync(fx, c.L.Org, k.Id));
        Assert.NotEqual(string.Empty, k.ReviewSince);
        var text = await AuditTextAsync(fx, c.L.Org, StartRecordChanged);
        Assert.Contains("\"moved\": false", text.Replace("\":false", "\": false", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("\"a\"", text.Replace("\":\"a\"", "\": \"a\"", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact] // REF-36-AC5 (recorded extension): the repair due moved by a recorded submission (REF-46) and a correction that moves the date: no move, flag, one task, start_record_changed case a moved false
    public async Task REF36_AC5_GivenRecordedExtension_WhenDateMoved_ThenFlaggedNotMoved()
    {
        var c = await ChainWorldAsync(fx, "36a5b");
        Now = T(Date(3, 10), 9);
        var req = await RequestOkAsync(c.L.Dana, c.Record, OtherLaw);
        await R9Calc.OkAsync(await SubmitAsync(c.L.Dana, req, "request", Date(3, 10), Date(5, 30)), "an on-time recorded submission");
        var moved = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal(Ds(Date(5, 30)), moved.Due);
        await CorrectTxAsync(c.L, c.Tx, "12.0000", Date(2, 25), Date(3, 12));
        await RecomputeAndNoticeAsync(c.L.Org);
        await RestatementJobAsync(c.L.Org, T(Date(3, 12), 10));
        var k = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal([c.Repair.Start, Ds(Date(5, 30))], [k.Start, k.Due]);
        Assert.NotEqual(string.Empty, k.ReviewSince);
        Assert.Contains("false", await AuditTextAsync(fx, c.L.Org, StartRecordChanged), StringComparison.Ordinal);
    }

    [Fact] // REF-36-AC6: undetermined rule set and likely covered: the posting starts only the R1 provisional clock (no record); Elena sets the rule set from 1 Mar and converts it; the R3 catch-up yields one candidate task; the confirm makes one late-discovered record from 1 Mar with its own chain; the provisional rows stay readable
    public async Task REF36_AC6_GivenProvisional_WhenConvertedCaughtUpConfirmed_ThenOneLateChain()
    {
        var l = await LeakWorldAsync(fx, "436a6", charge: null, ruleSet: "undetermined", approve: [SetCode("84_106", Comfort, "annualizing"), "refrigerant.undetermined.annualizing", SeasonalSet]);
        await LikelyCoveredAsync(l.W, l.A, Ds(B.AddDays(-1)), "100.000");
        var marcus = await MarcusAsync(fx, l);
        await PostExceedingAsync(l, Date(3, 1), marcus.Client, lb: "20.0000");
        var provisional = await ProvisionalClocksAsync(fx, l.Org);
        Assert.True(provisional.Count == 1, $"spec 4.1 / RC6: the observer starts one R1 provisional clock, found {provisional.Count}");
        Assert.Equal(0L, await ExCountAsync(fx, l.Org));
        // QA H18 (disclosed set-up fix): the AC has Elena run the R3 catch-up, which requires calculations.create at the site (403 otherwise), so
        // she holds ElenaAsync's verbs plus calculations.view and calculations.create
        var elena = await WithVerbsAsync(fx, l.W, "Elena", [l.W.Plant1],
            [.. CoordinatorVerbs, "clocks.view", "clocks.administer", "work_orders.view", "work_orders.create", "pack_records.sign", "calculations.view", "calculations.create"]);
        Now = T(Date(3, 4), 9);
        // QA H18 (disclosed set-up fix): the AC sets the rule set effective 1 Mar through the R1 attribute path. A correction must target a value
        // that starts on its date (R1 REF-05: the undetermined value starts 1 Jan) and a changed value may not be dated in the past, so the new
        // value from 1 Mar is entered on 1 Mar (after the 10:00 posting, edit kind changed); the convert stays on 4 Mar
        Now = T(Date(3, 1), 11);
        await SetAttrOkAsync(l.Dana, l.A, RuleSet, "rule_84_106", Ds(Date(3, 1)), "changed", "Rule set confirmed by the compliance lead");
        Now = T(Date(3, 4), 9);
        await R9Calc.OkAsync(await DecideAsync(elena.Client, Guid.Parse(provisional[0].Split('|')[0]), "convert", "Rule set 84 chosen on 2027-03-04 after the survey"), "convert");
        await R9Calc.OkAsync(await RefreshAsync(elena.Client, l.A), "the R3 catch-up");
        await CandidateJobAsync(l.Org, T(Date(3, 4), 10));
        var tasks = await TasksOfAsync(fx, l.Org, ConfirmTemplate);
        Assert.Single(tasks);
        var p = tasks[0].Split('|');
        await R12Rec.CreatedAsync(await CreateExAsync(elena.Client, l.A, await RootOfRunAsync(l.Org, Guid.Parse(p[2])), Guid.Parse(p[0])), "Elena confirms");
        var record = await OneExAsync(fx, l.Org, l.A);
        Assert.Equal("true", await FieldAsync(fx, l.Org, record, "late_discovered"));
        Assert.Equal(Ds(Date(3, 1)), (await ChainClockAsync(fx, l.Org, record, Repair)).Start);
        var kept = await ProvisionalClocksAsync(fx, l.Org);
        Assert.Single(kept);
        Assert.Contains("Rule set 84 chosen", kept[0], StringComparison.Ordinal);
    }

    [Fact] // REF-36-AC7 (F1398, QA H18): the restatement read by two workers at once and run again: one flag, one task, one start_record_changed; Elena's start_record_move replayed with the same operation id answers 200, a second decision is 409 already_decided, the job run after it changes nothing: one correction row for the restatement row (unique cause); two supervisors confirming one candidate together: one record, work order and clock, the loser gets the winner's ids replayed
    public async Task REF36_AC7_GivenTwoWorkersAndTwoConfirms_WhenRun_ThenOnce()
    {
        var c = await ChainWorldAsync(fx, "36a7");
        await CorrectTxAsync(c.L, c.Tx, "12.0000", Date(2, 25), Date(3, 5));
        await RecomputeAndNoticeAsync(c.L.Org);
        var tasksBefore = await OpenTaskCountAsync(c.L.Org);
        await RestatementJobAsync(c.L.Org, T(Date(3, 5), 10), times: 2);
        await RestatementJobAsync(c.L.Org, T(Date(3, 6), 10));
        Assert.Equal(tasksBefore + 1, await OpenTaskCountAsync(c.L.Org));
        Assert.Equal(1L, await AuditAsync(fx, c.L.Org, StartRecordChanged));
        Assert.Empty(await CorrectionsAsync(fx, c.L.Org, c.Repair.Id));
        var elena = await ElenaAsync(fx, c.L);
        const string Why = "Weigh ticket shows the addition on 25 Feb; apply the restated start";
        var op = Guid.CreateVersion7().ToString();
        Assert.Equal(HttpStatusCode.Created, (await DecideExAsync(elena.Client, c.Record, "start_record_move", "approved", Why, op: op)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await DecideExAsync(elena.Client, c.Record, "start_record_move", "approved", Why, op: op)).StatusCode);
        await IsCodeAsync(await DecideExAsync(elena.Client, c.Record, "start_record_move", "approved", Why), 409, AlreadyDecidedCode, "a second start_record_move");
        await RestatementJobAsync(c.L.Org, T(Date(3, 7), 10));
        Assert.Single(await CorrectionsAsync(fx, c.L.Org, c.Repair.Id));
        Assert.Equal(1L, await AuditAsync(fx, c.L.Org, StartCorrected));
        Assert.Equal(1L, await AuditAsync(fx, c.L.Org, StartRecordChanged));

        var k = await CandidateWorldAsync(fx, "36a7b");
        var elenaK = await ElenaAsync(fx, k.L);
        var both = await Task.WhenAll(CreateExAsync(k.L.Dana, k.L.A, k.Root, k.Task), CreateExAsync(elenaK.Client, k.L.A, k.Root, k.Task));
        var bodies = await Task.WhenAll(both.Select(r => R12Rec.CreatedAsync(r, "a confirm")));
        Assert.Equal(R9Calc.G(bodies[0], "exceedanceId"), R9Calc.G(bodies[1], "exceedanceId"));
        Assert.Single(bodies, b => R9Calc.S(b, "replayed") == "true");
        var record = await OneExAsync(fx, k.L.Org, k.L.A);
        Assert.Single(await OrdersAsync(fx, k.L.Org, record));
        Assert.Single(await ChainAsync(fx, k.L.Org, record), x => x.Code == Repair);
    }

    [Fact] // REF-36-AC8: Nadia (Bravo administrator) and Ravi (refrigerant.approve only at Depot South) post a decision and a correction on Alpha's Harbor clock: the same 404 body, nothing changes; NC1 Elena at Harbor decides 200; NC2 Elena reads the clock 200
    public async Task REF36_AC8_GivenOtherOrgAndSite_WhenDecidingCorrecting_ThenSame404()
    {
        var c = await ChainWorldAsync(fx, "36a8", alsoPlant2: true);
        var ravi = await RaviAsync(fx, c.L);
        var bravo = await BravoWorldAsync(fx, "36a8");
        foreach (var (who, client) in new[] { ("Ravi", ravi.Client), ("Nadia", bravo.Dana) })
        {
            await SameNotFoundAsync(() => DecideExAsync(client, Guid.CreateVersion7(), "shutdown_required", "approved", "Rack feeds the blast freezer"),
                () => DecideExAsync(client, c.Record, "shutdown_required", "approved", "Rack feeds the blast freezer"), $"{who} decides");
            await SameNotFoundAsync(() => CorrectClockAsync(client, Guid.CreateVersion7(), Date(2, 25), "Start moved after the weigh-in"),
                () => CorrectClockAsync(client, c.Repair.Id, Date(2, 25), "Start moved after the weigh-in"), $"{who} corrects");
        }

        var k = await ChainClockAsync(fx, c.L.Org, c.Record, Repair);
        Assert.Equal([c.Repair.Start, c.Repair.Due, string.Empty], [k.Start, k.Due, k.Variant]);
        var elena = await ElenaAsync(fx, c.L);
        await R12Rec.CreatedAsync(await DecideExAsync(elena.Client, c.Record, "shutdown_not_required", "approved", "Plant manager confirmed no shutdown is needed"), "NC1: Elena decides");
        await InstanceAsync(elena.Client, c.Repair.Id); // NC2
    }
}
