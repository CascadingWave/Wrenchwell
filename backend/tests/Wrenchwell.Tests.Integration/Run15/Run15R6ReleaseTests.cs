using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run15.R15f;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 R6, the clean-and-release gate (FDA-13 attach by the food-contact flag, FDA-14 skip with a reason plus a notice and the skipped-steps report,
/// FDA-15 the second-person setting default off, FDA-16 hold and return with the flag's return confirmation), red first. Contract: R15f F1, F2, F8,
/// F9 and R15e E1-E8; PD23 (no automatic hold, default off), RC4 (the food safety audience), F1612 (pack_food_* sources), F1625 (the notice type is
/// pack data). Synthetic data only; fixed dates (2027).
/// </summary>
public sealed class Run15R6ReleaseTests(TestDatabase fx)
{
    private const string SkipReason = "Sanitizer not on site, redo at next shift";

    // ============================================================================ FDA-13

    [Fact] // FDA-13-AC1: a corrective order and a PM-generated order on FILL-04 (food-contact surface) each carry exactly one copy of the clean-and-release shell, four steps pending, with one attached_by_flag row per order
    public async Task FDA13_AC1_GivenFlaggedFiller_WhenCorrectiveAndPmOrdersCreated_ThenOneReleaseCopyEach()
    {
        var w = await E.WorldAsync(fx, "r6-13a1");
        var fill = await FlaggedAsync(fx, w);
        var corrective = await E.OrderAsync(fx, w, fill);
        Assert.Equal(1L, await ReleaseCopiesAsync(fx, w, corrective));
        foreach (var label in ReleaseLabels()) Assert.Equal(1L, await E.StepsLabelledAsync(fx, w, corrective, label));
        Assert.True(await E.AuditNamingAsync(fx, w.Org, AttachedByFlag, corrective) >= 1, "workorders.checklist.attached_by_flag on the corrective order");

        var pm = await ActivePmAsync(w, await PmInputAsync(fx, w, await JobPlanAsync(w, "Filler PM"), [fill.Id], null, "FILL-04 lubrication"));
        var inst = await InstanceAsync(fx, w, pm, fill.Id, new DateOnly(2027, 3, 3));
        await R4Pm.SweepAsync(w.Org, Now);
        var generated = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT work_order_id::text FROM app.pm_cycle WHERE instance_id = @i AND work_order_id IS NOT NULL", ("i", inst)));
        Assert.True(generated.Count == 1, $"the sweep generated the PM order inside its lead time, found {generated.Count}");
        Assert.Equal(1L, await ReleaseCopiesAsync(fx, w, Guid.Parse(generated[0])));
    }

    [Fact] // FDA-13-AC2 (negative): MIX-02 (no flag) gets no copy; an order made after the flag is cleared gets none; an order made before the flag was set stays without one; set again, the next order gets one; after the pack is switched off at Plant 1 an existing order keeps its copy and stays readable
    public async Task FDA13_AC2_GivenNoFlagClearedFlagOrPackOff_WhenOrdersCreated_ThenNoCopyAndExistingKept()
    {
        var w = await E.WorldAsync(fx, "r6-13a2");
        var mix = await E.AssetAsync(fx, w, "Mixer", "MIX-02");
        Assert.Equal(0L, await ReleaseCopiesAsync(fx, w, await E.OrderAsync(fx, w, mix)));

        var fill = await E.AssetAsync(fx, w, "Filler pump", "FILL-04");
        var before = await E.OrderAsync(fx, w, fill);
        await E.FlagOkAsync(w.Priya, fill.Id, E.FlagContact);
        Assert.Equal(0L, await ReleaseCopiesAsync(fx, w, before));
        var withFlag = await E.OrderAsync(fx, w, fill, title: "Seal change (R15 R6 QA)");
        Assert.Equal(1L, await ReleaseCopiesAsync(fx, w, withFlag));
        await R9Calc.OkAsync(await E.ClearFlagAsync(w.Priya, fill.Id, E.FlagContact), "clear the flag");
        Assert.Equal(0L, await ReleaseCopiesAsync(fx, w, await E.OrderAsync(fx, w, fill, title: "After clear (R15 R6 QA)")));

        await R9Calc.OkAsync(await R12Pack.SwitchAsync(w.Priya, w.PackId, "off", w.Plant1, "Food lines moved to Plant 3", []), "switch the food pack off");
        Assert.Equal(1L, await ReleaseCopiesAsync(fx, w, withFlag));
        await R9Calc.OkAsync(await w.Dana.GetAsync($"{WorkOrders}/{withFlag}/steps"), "the order read after switch-off");
    }

    [Fact] // FDA-13-AC3 (replay and concurrency): the create of a corrective order on FILL-04 sent five times with operation id OP-31 (two at once): one work order, one release copy, one attached_by_flag row for it
    public async Task FDA13_AC3_GivenSameOperationId_WhenCreateSentFiveTimes_ThenOneOrderOneCopy()
    {
        var w = await E.WorldAsync(fx, "r6-13a3");
        var fill = await FlaggedAsync(fx, w);
        const string op = "0b6a4f7e-0131-4f00-9a00-000000000031";
        var body = await R6Q.OrderBodyAsync(fx, w.X, [fill], title: "OP-31 seal change (R15 R6 QA)");
        var (a, b) = await TogetherAsync(() => R9Calc.OpPostAsync(w.Priya, WorkOrders, body, op), () => R9Calc.OpPostAsync(w.Priya, WorkOrders, body, op)); // one person, two devices (the operation id is per caller)
        var rest = new List<HttpResponseMessage>();
        for (var i = 0; i < 3; i++) rest.Add(await R9Calc.OpPostAsync(w.Priya, WorkOrders, body, op));
        var orders = await fx.AsAppAsync(w.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.work_order WHERE title = 'OP-31 seal change (R15 R6 QA)'"));
        Assert.True(orders.Count == 1, $"one work order for OP-31, found {orders.Count} ({(int)a.StatusCode}, {(int)b.StatusCode})");
        var wo = Guid.Parse(orders[0]);
        Assert.Equal(1L, await ReleaseCopiesAsync(fx, w, wo));
        var template = await E.TemplateIdAsync(fx, w, ReleaseTemplate);
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @w AND new_value::text LIKE '%' || @t || '%'",
            ("a", AttachedByFlag), ("w", wo), ("t", template.ToString())));
        Assert.All(rest, r => Assert.True(r.IsSuccessStatusCode, $"a replay answers the same order: {(int)r.StatusCode}"));
    }

    [Fact] // FDA-13-AC4 (isolation with a control): Nadia (Bravo) and Ravi (Plant 2 only) get the unknown-id 404 body on the Alpha order's steps; a Bravo order on its own flagged asset carries Bravo's copy, never Alpha's template; a content file whose release template names another pack's flag is refused at load naming attach_flags; control: Dana reads the steps (200)
    public async Task FDA13_AC4_GivenOtherOrgAndOtherSite_WhenReading_Then404AndForeignFlagRefused()
    {
        var w = await E.WorldAsync(fx, "r6-13a4");
        var fill = await FlaggedAsync(fx, w);
        var wo = await E.OrderAsync(fx, w, fill);
        var nadia = await E.BravoAsync(fx, "r6-13a4");
        await E.SameNotFoundAsync(() => nadia.Priya.GetAsync($"{WorkOrders}/{Guid.CreateVersion7()}/steps"), () => nadia.Priya.GetAsync($"{WorkOrders}/{wo}/steps"), "Nadia reads the Alpha steps");
        await E.SameNotFoundAsync(() => w.Ravi.GetAsync($"{WorkOrders}/{Guid.CreateVersion7()}/steps"), () => w.Ravi.GetAsync($"{WorkOrders}/{wo}/steps"), "Ravi reads the Plant 1 steps");

        var bravoFill = await FlaggedAsync(fx, nadia);
        var bwo = await E.OrderAsync(fx, nadia, bravoFill);
        Assert.Equal(1L, await ReleaseCopiesAsync(fx, nadia, bwo));
        var alphaTemplate = await E.TemplateIdAsync(fx, w, ReleaseTemplate);
        Assert.Equal(0L, await fx.CountAsync(nadia.Org, "SELECT count(*) FROM app.work_order_step WHERE source_template_id = @t", ("t", alphaTemplate)));

        var code = E.NewCode();
        var outcome = await E.LoadCopyAsync(code, "1.0.0", r =>
        {
            var t = E.Items(r, "checklist_templates").First(i => ((string?)i["code"])!.EndsWith(".clean_release", StringComparison.Ordinal));
            t["attach_flags"] = new System.Text.Json.Nodes.JsonArray("fleet_public_road");
        });
        R12Pack.Refused(outcome, null, "attach_flags");
        await R9Calc.OkAsync(await w.Dana.GetAsync($"{WorkOrders}/{wo}/steps"), "control: Dana reads the steps");
    }

    // ============================================================================ FDA-14

    [Fact] // FDA-14-AC1: WO-2041 on FILL-04 with steps 1, 2 and 4 passed, step 3 skipped with a reason: the order completes, the step stores reason and person, ONE food_step_skipped notice reaches Amara for that skip, and the row is in food.skipped_release_steps with the reason and notice count 1
    public async Task FDA14_AC1_GivenOneReleaseStepSkipped_WhenCompleted_ThenCompletesNoticedAndReported()
    {
        var w = await E.WorldAsync(fx, "r6-14a1");
        var amara = await E.FoodSafetyAsync(fx, w);
        var fill = await FlaggedAsync(fx, w);
        var wo = await E.OpenOrderAsync(fx, w, fill);
        await AnswerLubeAsync(w, wo);
        await PassReleaseAsync(w, wo, 2);
        var before = await E.NoticesAsync(fx, w.Org, E.StepSkippedNotice, amara.Id);
        var step3 = await R4aQa.StepIdAsync(w.Dana, wo, ReleaseLabels()[2]);

        await R9Calc.OkAsync(await E.SkipAsync(w.Dana, wo, step3, SkipReason), "skip release step 3 with a reason");
        await R9Calc.OkAsync(await E.CompleteAsync(w.Dana, wo), "complete WO-2041");

        var row = await R6Q.StepDbRowAsync(fx, w.Org, step3);
        Assert.Equal("skipped|" + SkipReason, R9Calc.S(row, "result") + "|" + R9Calc.S(row, "skip_reason"));
        Assert.Equal(before + 1, await E.NoticesAsync(fx, w.Org, E.StepSkippedNotice, amara.Id));
        Assert.Equal(1L, await E.AuditAsync(fx, w.Org, SkipNoticed, step3));
        var (_, rows) = await E.ReportAsync(w.Priya, RepSkips, w.Plant1);
        var hit = rows.Where(r => r.ToJsonString().Contains(SkipReason, StringComparison.Ordinal)).ToList();
        Assert.True(hit.Count == 1, $"FDA-14-AC1: one row of {RepSkips} for the skipped release step, found {hit.Count}");
        Assert.Contains(ReleaseLabels()[2], hit[0].ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(ValuesUnder(hit[0], "count"), v => v == "1");
        Assert.Equal(0, E.RowsNaming(rows, E.AccountedStep)); // the R5 lubricant shell is not a release_gate template: its skip is not a release row
    }

    [Fact] // FDA-14-AC2 (negative): WO-2042 completed with step 2 pending is 409 closeout_missing naming step 2; a skip with no reason is 422 and stores and notices nothing; a skip of a skippable-false release step (licensee data) is 422 step_not_skippable
    public async Task FDA14_AC2_GivenPendingNoReasonOrNotSkippable_WhenActing_ThenRefusedAndNothingStored()
    {
        var w = await E.WorldAsync(fx, "r6-14a2");
        var fill = await FlaggedAsync(fx, w);
        var wo = await E.OpenOrderAsync(fx, w, fill);
        await AnswerLubeAsync(w, wo);
        await PassReleaseAsync(w, wo, 1);
        var refused = await R9Calc.RefusedAsync(await E.CompleteAsync(w.Dana, wo), 409, E.CloseoutMissing, null, "complete WO-2042 with release step 2 pending");
        Assert.Contains(ReleaseLabels()[1], refused, StringComparison.Ordinal);

        var notices = await E.NoticesOfTypeAsync(fx, w.Org, E.StepSkippedNotice);
        var step2 = await R4aQa.StepIdAsync(w.Dana, wo, ReleaseLabels()[1]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await E.SkipAsync(w.Dana, wo, step2, null)).StatusCode);
        Assert.NotEqual("skipped", R9Calc.S(await R6Q.StepDbRowAsync(fx, w.Org, step2), "result"));
        Assert.Equal(notices, await E.NoticesOfTypeAsync(fx, w.Org, E.StepSkippedNotice));

        var c = await E.CopyWorldAsync(fx, "r6-14a2c", change: r =>
        {
            var t = E.Items(r, "checklist_templates").First(i => ((string?)i["code"])!.EndsWith(".clean_release", StringComparison.Ordinal));
            Steps(t)[2]["skippable"] = false;
        });
        var cfill = await FlaggedAsync(fx, c);
        var cwo = await E.OpenOrderAsync(fx, c, cfill);
        var locked = await R4aQa.StepIdAsync(c.Dana, cwo, ReleaseLabels()[2]);
        await R9Calc.RefusedAsync(await E.SkipAsync(c.Dana, cwo, locked, "Line needed back"), 422, StepNotSkippable, null, "skip the not-skippable release step");
        Assert.NotEqual("skipped", R9Calc.S(await R6Q.StepDbRowAsync(fx, c.Org, locked), "result"));
    }

    [Fact] // FDA-14-AC3: WO-2044 with all four release steps pending can be approved and started with no checklist refusal (the rule is at Completed only), and only completion asks for the steps
    public async Task FDA14_AC3_GivenAllStepsPending_WhenStarted_ThenNoRefusalUntilCompleted()
    {
        var w = await E.WorldAsync(fx, "r6-14a3");
        var fill = await FlaggedAsync(fx, w);
        var wo = await E.OrderAsync(fx, w, fill);
        await R6Q.StartAsync(w.Priya, wo);
        Assert.Equal("in_progress", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_order WHERE id = @w", ("w", wo))));
        // Run 15 R6 (Developer F1688): a pending step's result column stores 'pending' (existing core), not NULL
        Assert.Equal(4L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order_step WHERE work_order_id = @w AND label = ANY(@l) AND result = 'pending'",
            ("w", wo), ("l", ReleaseLabels())));
        Assert.Equal("in_service", await AssetStatusAsync(fx, w.Org, fill.Id)); // PD23: no automatic hold at start
        await R9Calc.RefusedAsync(await E.CompleteAsync(w.Dana, wo), 409, E.CloseoutMissing, ReleaseLabels()[0], "only completion asks for the release steps");
    }

    [Fact] // FDA-14-AC4 (replay and concurrency): the skip of step 3 sent twice at once with the same row version and then replayed: one wins, the others answer 409, ONE food_step_skipped notice and ONE skip_noticed row; a later revision of the skipped step sends no second notice
    public async Task FDA14_AC4_GivenConcurrentAndReplayedSkip_WhenSent_ThenOneNotice()
    {
        var w = await E.WorldAsync(fx, "r6-14a4");
        var amara = await E.FoodSafetyAsync(fx, w);
        var fill = await FlaggedAsync(fx, w);
        var wo = await E.OpenOrderAsync(fx, w, fill);
        var step3 = await R4aQa.StepIdAsync(w.Dana, wo, ReleaseLabels()[2]);
        var rv = await R4aQa.StepRvAsync(w.Dana, wo, step3);

        var (a, b) = await TogetherAsync(() => R4aQa.RecordAsync(w.Dana, wo, step3, "skipped", skipReason: SkipReason, rowVersion: rv),
            () => R4aQa.RecordAsync(w.Priya, wo, step3, "skipped", skipReason: SkipReason, rowVersion: rv));
        var replay = await R4aQa.RecordAsync(w.Dana, wo, step3, "skipped", skipReason: SkipReason, rowVersion: rv);
        Assert.Equal(1, Ok(a, b, replay));
        // Run 15 R6 (Developer F1688): a stale row version on the step route answers 412 (existing core), not 409
        Assert.All(new[] { a, b, replay }.Where(r => !r.IsSuccessStatusCode), r => Assert.Equal(HttpStatusCode.PreconditionFailed, r.StatusCode));
        Assert.Equal(1L, await E.NoticesAsync(fx, w.Org, E.StepSkippedNotice, amara.Id));
        Assert.Equal(1L, await E.AuditAsync(fx, w.Org, SkipNoticed, step3));

        await R9Calc.OkAsync(await E.SkipAsync(w.Dana, wo, step3, "Sanitizer delivered late; redo at 22:00"), "a later revision of the skipped step");
        Assert.Equal(1L, await E.NoticesAsync(fx, w.Org, E.StepSkippedNotice, amara.Id));
    }

    [Fact] // FDA-14-AC5 (isolation with a control): Nadia's report has no Alpha row and Alpha's site is the 404 body to her; Ravi's report has no Plant 1 row and Plant 1 is 404 to him; no notice reached Bravo; control: Priya at Plant 1 sees the row
    public async Task FDA14_AC5_GivenOtherOrgAndSite_WhenReportRun_ThenNoForeignRowAndControlSees()
    {
        // Run 15 R6 (Developer F1688): Ravi's report runs at Plant 2, so the food pack is switched on there too (pack off answers 404 by the pack-off rule)
        var w = await E.WorldAsync(fx, "r6-14a5", alsoPlant2: true);
        var fill = await FlaggedAsync(fx, w);
        var wo = await E.OpenOrderAsync(fx, w, fill);
        await R9Calc.OkAsync(await E.SkipAsync(w.Dana, wo, await R4aQa.StepIdAsync(w.Dana, wo, ReleaseLabels()[2]), SkipReason), "skip step 3");
        var nadia = await E.BravoAsync(fx, "r6-14a5");

        var (_, bravoRows) = await E.ReportAsync(nadia.Priya, RepSkips, nadia.Plant1);
        Assert.Equal(0, E.RowsNaming(bravoRows, SkipReason));
        Assert.Equal(HttpStatusCode.NotFound, (await nadia.Priya.GetAsync(E.ReportPath(RepSkips, w.Plant1))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.Ravi.GetAsync(E.ReportPath(RepSkips, w.Plant1))).StatusCode);
        var (_, raviRows) = await E.ReportAsync(w.Ravi, RepSkips, w.Plant2);
        Assert.Equal(0, E.RowsNaming(raviRows, SkipReason));
        Assert.Equal(0L, await E.NoticesOfTypeAsync(fx, nadia.Org, E.StepSkippedNotice));
        var (_, rows) = await E.ReportAsync(w.Priya, RepSkips, w.Plant1);
        Assert.Equal(1, E.RowsNaming(rows, SkipReason));
    }

    // ============================================================================ FDA-15

    [Fact] // FDA-15-AC1: with food.release_verification_required true at Plant 1 (drafted by Priya, approved by Dana), WO-2051 on FILL-04 completed by Dana has mode separate_verifier with the reason; Dana's verify is 409 wo_separation_of_duties; Tomas (a Plant 1 supervisor who did not work on it) verifies and the order closes
    public async Task FDA15_AC1_GivenSettingOn_WhenPerformerThenOtherVerifies_ThenRefusedThenClosed()
    {
        var w = await E.WorldAsync(fx, "r6-15a1");
        await SettingOkAsync(w, VerificationSetting, true, w.Plant1);
        var tomas = await R6Q.SupervisorAsync(fx, w.X, w.Plant1, "Tomas");
        var fill = await FlaggedAsync(fx, w);
        var wo = await E.OpenOrderAsync(fx, w, fill);
        await AnswerLubeAsync(w, wo);
        await PassReleaseAsync(w, wo);
        await R9Calc.OkAsync(await E.CompleteAsync(w.Dana, wo), "Dana completes WO-2051");

        Assert.Equal("separate_verifier", (string?)(await R6aQa.CloseoutRowAsync(fx, w.Org, wo))["verification_mode"]);
        Assert.Contains("second person", (await R9Calc.OkAsync(await R6aQa.CloseoutViewAsync(w.Dana, wo), "closeout view")).ToJsonString(), StringComparison.OrdinalIgnoreCase);
        // Run 15 R6 (Developer F1688): the performer verifying answers 403 wo_separation_of_duties (existing core), not 409
        await R9Calc.RefusedAsync(await R6aQa.VerifyAsync(w.Dana, wo), 403, SeparationOfDuties, null, "the performer verifies");
        await R9Calc.OkAsync(await R6aQa.VerifyAsync(tomas.Client, wo), "Tomas verifies");
        Assert.Equal("closed", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.work_order WHERE id = @w", ("w", wo))));
    }

    [Fact] // FDA-15-AC2 (default off): at Plant 2 (pack on, setting never changed) WO-2061 on a flagged asset completes with no second-person mode; the same order shape at Plant 1 with the setting on asks for one (detector)
    public async Task FDA15_AC2_GivenSettingNeverChanged_WhenCompleted_ThenNoSeparateVerifier()
    {
        var w = await E.WorldAsync(fx, "r6-15a2", alsoPlant2: true);
        var fill2 = await FlaggedAsync(fx, w, tag: "FILL-21", site: w.Plant2);
        var wo = await E.OpenOrderAsync(fx, w, fill2);
        await AnswerLubeAsync(w, wo);
        await PassReleaseAsync(w, wo);
        await R9Calc.OkAsync(await E.CompleteAsync(w.Dana, wo), "complete WO-2061 at Plant 2");
        Assert.NotEqual("separate_verifier", (string?)(await R6aQa.CloseoutRowAsync(fx, w.Org, wo))["verification_mode"]);

        await SettingOkAsync(w, VerificationSetting, true, w.Plant1);
        var fill1 = await FlaggedAsync(fx, w);
        var wo1 = await E.OpenOrderAsync(fx, w, fill1);
        await AnswerLubeAsync(w, wo1);
        await PassReleaseAsync(w, wo1);
        await R9Calc.OkAsync(await E.CompleteAsync(w.Dana, wo1), "complete at Plant 1 with the setting on");
        Assert.Equal("separate_verifier", (string?)(await R6aQa.CloseoutRowAsync(fx, w.Org, wo1))["verification_mode"]);
    }

    [Fact] // FDA-15-AC3 (isolation with a control): Alpha's setting true does not reach Bravo (a Bravo order on its own flagged asset is not separate_verifier); Ravi gets the unknown-id 404 body on the Plant 1 order's closeout; control: Priya reads it (200)
    public async Task FDA15_AC3_GivenAlphaSettingOn_WhenBravoCompletesAndRaviReads_ThenNotAffectedAnd404()
    {
        var w = await E.WorldAsync(fx, "r6-15a3");
        await SettingOkAsync(w, VerificationSetting, true, w.Plant1);
        var fill = await FlaggedAsync(fx, w);
        var wo = await E.OpenOrderAsync(fx, w, fill);
        var nadia = await E.BravoAsync(fx, "r6-15a3");
        var bfill = await FlaggedAsync(fx, nadia);
        var bwo = await E.OpenOrderAsync(fx, nadia, bfill);
        await AnswerLubeAsync(nadia, bwo);
        await PassReleaseAsync(nadia, bwo);
        await R9Calc.OkAsync(await E.CompleteAsync(nadia.Dana, bwo), "Bravo completes its order");
        Assert.NotEqual("separate_verifier", (string?)(await R6aQa.CloseoutRowAsync(fx, nadia.Org, bwo))["verification_mode"]);
        await E.SameNotFoundAsync(() => R6aQa.CloseoutViewAsync(w.Ravi, Guid.CreateVersion7()), () => R6aQa.CloseoutViewAsync(w.Ravi, wo), "Ravi reads the Plant 1 closeout");
        await R9Calc.OkAsync(await R6aQa.CloseoutViewAsync(w.Priya, wo), "control: Priya reads the closeout");
    }

    // ============================================================================ FDA-16

    [Fact] // FDA-16-AC1 (PD23): a person holds FILL-04 with the reason "Awaiting clean-and-release" and the asset shows it; starting an order never holds an asset automatically; a Sanitation PM (type food_sanitation) saves with keep-running ticked and defaults unticked
    public async Task FDA16_AC1_GivenPersonHold_WhenRecorded_ThenReasonShownAndKeepRunningOptIn()
    {
        var w = await E.WorldAsync(fx, "r6-16a1");
        var fill = await FlaggedAsync(fx, w);
        var started = await E.OpenOrderAsync(fx, w, fill);
        Assert.Equal("in_service", await AssetStatusAsync(fx, w.Org, fill.Id));
        await R9Calc.OkAsync(await StatusRouteAsync(w.Dana, fill.Id, "out_of_service", "Awaiting clean-and-release"), "Dana holds FILL-04");
        Assert.Contains("Awaiting clean-and-release", (await R4Assets.DetailAsync(w.Dana, fill.Id)).ToJsonString(), StringComparison.Ordinal);
        _ = started;

        var plan = await JobPlanAsync(w, "Sanitation round");
        var sanitation = await fx.ListValueAsync(w.Org, "Work order type", SanitationType);
        var ticked = await PmInputAsync(fx, w, plan, [fill.Id], null, "Sanitation A", typeId: sanitation);
        ticked["keepRunningWhenOutOfService"] = true;
        var a = await ActivePmAsync(w, ticked);
        var b = await ActivePmAsync(w, await PmInputAsync(fx, w, plan, [fill.Id], null, "Sanitation B", typeId: sanitation));
        Assert.Equal("true|false", R9Calc.S(await R2Pm.PmRowAsync(fx, w.Org, a), "keep_running_when_out_of_service") + "|"
            + R9Calc.S(await R2Pm.PmRowAsync(fx, w.Org, b), "keep_running_when_out_of_service"));
    }

    [Fact] // FDA-16-AC2: FILL-04 out of service on its open order (an episode); the work order's return to service with the clean-and-release steps not passed is 409 return_confirmation_incomplete (the flag's return_confirmation_template), with them passed it returns
    public async Task FDA16_AC2_GivenEpisodeOnFlaggedAsset_WhenReturnedWithoutThenWithRelease_ThenRefusedThenReturned()
    {
        var w = await E.WorldAsync(fx, "r6-16a2");
        var fill = await FlaggedAsync(fx, w);
        var wo = await E.OpenOrderAsync(fx, w, fill);
        await R6aQa.OkOrCreatedAsync(await R6aQa.OutOfServiceAsync(w.Dana, wo, fill.Id, await fx.ListValueAsync(w.Org, "Out-of-service reason", "breakdown")), "FILL-04 out of service on the order");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, w.Org, fill.Id));

        await R9Calc.RefusedAsync(await WorkOrderReturnAsync(w.Dana, wo, fill.Id), 409, ConfirmationIncomplete, null, "return with the clean-and-release steps pending");
        Assert.Equal("out_of_service", await AssetStatusAsync(fx, w.Org, fill.Id));
        await PassReleaseAsync(w, wo);
        await R9Calc.OkAsync(await WorkOrderReturnAsync(w.Dana, wo, fill.Id), "return with the clean-and-release steps passed");
        Assert.Equal("in_service", await AssetStatusAsync(fx, w.Org, fill.Id));
    }

    [Fact] // FDA-16-AC3 (isolation with a control): Nadia and Ravi get the unknown-id 404 body on FILL-04 and on the Sanitation PM; control: Priya (Plant 1, scheduling.edit) changes the PM's keep-running option (200)
    public async Task FDA16_AC3_GivenOtherOrgAndSite_WhenReadingAssetAndPm_Then404AndControlEdits()
    {
        var w = await E.WorldAsync(fx, "r6-16a3");
        var fill = await FlaggedAsync(fx, w);
        var pm = await ActivePmAsync(w, await PmInputAsync(fx, w, await JobPlanAsync(w, "Sanitation round"), [fill.Id], null, "Sanitation C",
            typeId: await fx.ListValueAsync(w.Org, "Work order type", SanitationType)));
        var nadia = await E.BravoAsync(fx, "r6-16a3");
        await E.SameNotFoundAsync(() => nadia.Priya.GetAsync($"{AssetsApi}/{Guid.CreateVersion7()}"), () => nadia.Priya.GetAsync($"{AssetsApi}/{fill.Id}"), "Nadia reads FILL-04");
        await E.SameNotFoundAsync(() => w.Ravi.GetAsync($"{AssetsApi}/{Guid.CreateVersion7()}"), () => w.Ravi.GetAsync($"{AssetsApi}/{fill.Id}"), "Ravi reads FILL-04");
        await E.SameNotFoundAsync(() => nadia.Priya.GetAsync($"{Pm}/{Guid.CreateVersion7()}"), () => nadia.Priya.GetAsync($"{Pm}/{pm}"), "Nadia reads the PM");
        await R9Calc.OkAsync(await R2Pm.EditAsync(w.Priya, pm, i => i["keepRunningWhenOutOfService"] = true), "control: Priya ticks keep-running");
    }
}
