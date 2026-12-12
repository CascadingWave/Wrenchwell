using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run4.R3Pm;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1b (QA, red first): the PM hooks of Module K: PEN-12 keep running while out of service (AC1 to AC6), PEN-11 "on next use" with a hard
/// maximum (AC1, AC3 to AC6), AM-02-AC2 (the PMS-14 amendment is true in the product) and AM-03-AC2/AC3 (a calculation event starts a PM and a
/// clock; the loop stops). These use the Run 4 PM harness (R2Pm/R3Pm: real-clock sessions, the sweep driven with a shifted clock) because the
/// PM, asset and custody set-up lives there; the dates are relative to the sweep instant and never depend on the weekday (the entry dates are
/// illustrative). The clock starter is R9Clk.StarterAsync at the real "now". Synthetic data. Red until R1b (the field, the codes, the job).
/// QA readings (stated): the PM body field is keepRunningWhenOutOfService (brief); the PM trigger for a calculation event carries params
/// {eventCode: "calculation_event", eventName: "limit_exceeded"}; a calculation run names the PM's asset as its subject (subjectKind asset).
/// PEN-11-AC2 (the hard maximum wins for an event-only PM) is REUSE and already proved by the Run 4 PMS-03 tests; not repeated.
/// </summary>
public sealed class PmHooksR9Tests(TestDatabase fx)
{
    private const string KeepRunning = "keepRunningWhenOutOfService";
    private static DateOnly T => TodayIn(R1b.Chicago);

    private async Task OutOfServiceAsync(R2Pm.Ctx c, Guid asset)
    {
        var reason = await fx.ListValueAsync(c.Org, "Out-of-service reason", "breakdown");
        await R1b.OkAsync(await c.Admin.PostAsync($"/api/v1/assets/{asset}/status",
            new { status = "out_of_service", reasonValueId = reason, rowVersion = await R4Assets.RowVersionAsync(c.Admin, asset) }), "asset out of service");
    }

    private static Dictionary<string, object?> Plain(R2Pm.Ctx c, Guid asset, string name, bool? keep = null)
    {
        var body = Body(c, asset, R2Pm.Monthly(T.AddDays(3)), lead: 14);
        body["name"] = R2Pm.Unique(name);
        if (keep is { } k) body[KeepRunning] = k;
        return body;
    }

    private static string InstanceState(JsonObject[] instances) => S(instances.Single(), "state")!;

    // ============================================================================ PEN-12

    [Fact] // PEN-12-AC1 (regression): a non-regulated PM created without the field reads false; its asset out of service suspends the instance (cause asset_out_of_service) and scheduling.pminstance.rebased is audited, as before
    public async Task PEN12_AC1_GivenDefaultPm_WhenAssetOutOfService_ThenSuspendedAsBefore()
    {
        var c = await CtxAsync(fx, "r9-pen12-ac1");
        var asset = await NewAssetAsync(c);
        var pm = await ActivateAsync(fx, c, Plain(c, asset, "Lubricate conveyor C-3"));
        Assert.Equal(false, (bool?)(await R2Pm.ViewAsync(c.Admin, R1b.Id(pm)))[KeepRunning]);
        await OutOfServiceAsync(c, asset);
        await SweepAsync(c.Org);
        Assert.Equal(PmInstanceStates.Suspended, InstanceState(await InstancesAsync(fx, c.Org, R1b.Id(pm))));
        Assert.True(await AuditAsync(fx, c.Org, SchedulingEvents.InstanceRebased, R1b.Id(pm)) >= 1, "scheduling.pminstance.rebased");
    }

    [Fact] // PEN-12-AC2 (source acceptance): on asset C-3, "Lubricate" with keep running true stays Active and generates its order; "Inspect belts" with it false is Suspended and generates nothing
    public async Task PEN12_AC2_GivenTwoPmsOnOneAsset_WhenOutOfService_ThenOnlyTheOptedInPmKeepsRunning()
    {
        var c = await CtxAsync(fx, "r9-pen12-ac2");
        var asset = await NewAssetAsync(c);
        var lube = R1b.Id(await ActivateAsync(fx, c, Plain(c, asset, "Lubricate", keep: true)));
        var belts = R1b.Id(await ActivateAsync(fx, c, Plain(c, asset, "Inspect belts", keep: false)));
        Assert.Equal(true, (bool?)(await R2Pm.ViewAsync(c.Admin, lube))[KeepRunning]);
        await OutOfServiceAsync(c, asset);
        await SweepAsync(c.Org);

        Assert.NotEqual(PmInstanceStates.Suspended, InstanceState(await InstancesAsync(fx, c.Org, lube)));
        Assert.Single(await OrdersAsync(fx, c.Org, lube));
        Assert.Equal(PmInstanceStates.Suspended, InstanceState(await InstancesAsync(fx, c.Org, belts)));
        Assert.Empty(await OrdersAsync(fx, c.Org, belts));
    }

    [Fact] // PEN-12-AC3: keep running on a regulated PM is refused 422 "Regulated PMs already keep running; this option is for non-regulated PMs", and the database CHECK refuses a direct update
    public async Task PEN12_AC3_GivenRegulatedPm_WhenKeepRunningSet_Then422AndCheckRefuses()
    {
        var c = await CtxAsync(fx, "r9-pen12-ac3");
        var asset = await NewAssetAsync(c);
        var body = Body(c, asset, R2Pm.Monthly(T.AddDays(3)), lead: 14, regulated: true);
        body[KeepRunning] = true;
        var res = await R2Pm.CreateAsync(c.Admin, body);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity, $"expected 422, got {(int)res.StatusCode}: {text}");
        Assert.Contains("Regulated PMs already keep running; this option is for non-regulated PMs", text, StringComparison.Ordinal);

        var regulated = R1b.Id(await ActivateAsync(fx, c, Body(c, asset, R2Pm.Monthly(T.AddDays(3)), lead: 14, regulated: true)));
        var ex = await fx.AsAppAsync(c.Org, conn => R9Calc.TryAsync(conn, "UPDATE app.pm_schedule SET keep_running_when_out_of_service = true, row_version = row_version + 1 WHERE id = @p" /* K569: bump row_version so the CHECK, not tg_bump_row_version, answers */, ("p", regulated)));
        Assert.True(ex?.SqlState == Npgsql.PostgresErrorCodes.CheckViolation && ex.ConstraintName == "ck_pm_schedule_keep_running", $"ck_pm_schedule_keep_running refuses: {ex?.SqlState} {ex?.ConstraintName} {ex?.MessageText}");
    }

    [Fact] // PEN-12-AC4: "Inspect belts" suspended by the asset (cause asset_out_of_service) then edited to keep running resumes re-based at the next sweep (one due instance, not one per missed interval); a manually suspended PM edited the same way stays suspended
    public async Task PEN12_AC4_GivenSuspendedInstances_WhenTurnedOn_ThenOutOfServiceResumesManualStays()
    {
        var c = await CtxAsync(fx, "r9-pen12-ac4");
        var asset = await NewAssetAsync(c);
        var belts = R1b.Id(await ActivateAsync(fx, c, Plain(c, asset, "Inspect belts")));
        var manualAsset = await NewAssetAsync(c);
        var manual = R1b.Id(await ActivateAsync(fx, c, Plain(c, manualAsset, "Manual suspend")));
        await R1b.OkAsync(await R2Pm.SuspendAsync(c.Admin, manual, "Line shut for refit"), "manual suspend");
        await OutOfServiceAsync(c, asset);
        await SweepAsync(c.Org);
        Assert.Equal(PmInstanceStates.Suspended, InstanceState(await InstancesAsync(fx, c.Org, belts)));

        await R1b.OkAsync(await R2Pm.EditAsync(c.Admin, belts, i => i[KeepRunning] = true), "turn keep running on");
        await R1b.OkAsync(await R2Pm.EditAsync(c.Admin, manual, i => i[KeepRunning] = true), "turn it on for the manual one");
        await SweepAsync(c.Org, Morning(T.AddDays(70)));

        Assert.NotEqual(PmInstanceStates.Suspended, InstanceState(await InstancesAsync(fx, c.Org, belts)));
        Assert.True((await OrdersAsync(fx, c.Org, belts)).Length <= 1, "re-based: one due order, not one per missed interval");
        Assert.Equal("suspended", S(await R2Pm.PmRowAsync(fx, c.Org, manual), "state"));
        Assert.Equal("manual", S(await R2Pm.PmRowAsync(fx, c.Org, manual), "suspend_cause"));
    }

    [Fact] // PEN-12-AC5: a user with scheduling.view only gets 403, a user of B and an out-of-site planner of A get 404, the planner of A at the PM's site succeeds (negative control)
    public async Task PEN12_AC5_GivenCallers_WhenSettingTheFlag_ThenPermissionsAndIsolation()
    {
        var c = await CtxAsync(fx, "r9-pen12-ac5");
        var pm = R1b.Id(await ActivateAsync(fx, c, Plain(c, await NewAssetAsync(c), "Lubricate")));
        var viewer = await R2Pm.UserAsync(fx, c, "AUD", "viewer");
        var outOfSite = await R2Pm.UserAsync(fx, c, "PLN", "plnsite2", c.Site2);
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "plnmain", c.Site);
        var b = await CtxAsync(fx, "r9-pen12-ac5b");

        Assert.Equal(HttpStatusCode.Forbidden, (await R2Pm.EditAsync(viewer.Client, pm, i => i[KeepRunning] = true, reader: c.Admin)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await R2Pm.EditAsync(b.Admin, pm, i => i[KeepRunning] = true, reader: c.Admin)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await R2Pm.EditAsync(outOfSite.Client, pm, i => i[KeepRunning] = true, reader: c.Admin)).StatusCode);
        Assert.Equal(false, (bool?)(await R2Pm.ViewAsync(c.Admin, pm))[KeepRunning]);
        await R1b.OkAsync(await R2Pm.EditAsync(planner.Client, pm, i => i[KeepRunning] = true, reader: c.Admin), "the planner at the site");
        Assert.Equal(true, (bool?)(await R2Pm.ViewAsync(c.Admin, pm))[KeepRunning]);
    }

    [Fact] // PEN-12-AC6: scheduling.pmschedule.edited carries keep_running_when_out_of_service false to true; with a forced audit failure the field is unchanged
    public async Task PEN12_AC6_GivenFlagSet_WhenCommitted_ThenEditedAuditOldAndNew()
    {
        var c = await CtxAsync(fx, "r9-pen12-ac6");
        var pm = R1b.Id(await ActivateAsync(fx, c, Plain(c, await NewAssetAsync(c), "Lubricate")));
        var failed = await R9Calc.WithAuditRefusedAsync(fx, c.Org, SchedulingEvents.PmEdited, () => R2Pm.EditAsync(c.Admin, pm, i => i[KeepRunning] = true));
        Assert.False(failed.IsSuccessStatusCode, $"the edit fails with its audit row: {(int)failed.StatusCode}");
        Assert.Equal(false, (bool?)(await R2Pm.ViewAsync(c.Admin, pm))[KeepRunning]);

        await R1b.OkAsync(await R2Pm.EditAsync(c.Admin, pm, i => i[KeepRunning] = true), "set the flag");
        var rows = await fx.AsAppAsync(c.Org, conn => Sql.RowsAsync(conn,
            "SELECT coalesce(old_value->>'keep_running_when_out_of_service', '') || '>' || coalesce(new_value->>'keep_running_when_out_of_service', '') FROM audit.audit_event WHERE action = @a AND entity_id = @p ORDER BY seq",
            ("a", SchedulingEvents.PmEdited), ("p", pm)));
        Assert.Contains("false>true", rows);
    }

    // ============================================================================ AM-02-AC2: the amended PMS-14 sentence is true in the product

    [Fact] // AM-02-AC2: asset C-3 out of service: the regulated PM keeps running, "Lubricate" (keep running) stays Active, "Inspect belts" is Suspended, and a deadline clock on an order of C-3 is not paused by the out-of-service change (only a person or a configured pause event pauses a clock)
    public async Task AM02_AC2_GivenRegulatedKeepRunningAndPlainPms_WhenOutOfService_ThenAmendedSentenceHolds()
    {
        var c = await CtxAsync(fx, "r9-am02-ac2");
        var asset = await NewAssetAsync(c);
        var regulated = R1b.Id(await ActivateAsync(fx, c, Body(c, asset, R2Pm.Monthly(T.AddDays(4)), lead: 14, regulated: true)));
        var lube = R1b.Id(await ActivateAsync(fx, c, Plain(c, asset, "Lubricate", keep: true)));
        var belts = R1b.Id(await ActivateAsync(fx, c, Plain(c, asset, "Inspect belts")));
        var template = R1b.Id(await R9Clk.TemplateAsync(c.Admin, R9Clk.Version(30, pauseAllowed: false), regulated: true));
        var (wo, _) = await WoQa.OrderInAsync(fx, c.X, "approved", WoQa.NewWo(c.X, assets: [asset]));
        await R1b.BackdateOrderAsync(fx, wo, 1);
        var clock = R1b.Id(await R9Clk.StartOkAsync(c.Admin, wo, template, DateTimeOffset.UtcNow.AddMinutes(-1)));

        await OutOfServiceAsync(c, asset);
        await SweepAsync(c.Org);
        await R9Clk.StarterAsync(c.Org, DateTimeOffset.UtcNow);

        Assert.NotEqual(PmInstanceStates.Suspended, InstanceState(await InstancesAsync(fx, c.Org, regulated)));
        Assert.NotEqual(PmInstanceStates.Suspended, InstanceState(await InstancesAsync(fx, c.Org, lube)));
        Assert.Equal(PmInstanceStates.Suspended, InstanceState(await InstancesAsync(fx, c.Org, belts)));
        Assert.Equal("running", S(await R1b.ClockRowAsync(fx, c.Org, clock), "deadline_status"));
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.work_order_clock_pause WHERE clock_id = @c", ("c", clock)));
    }

    // ============================================================================ PEN-11: "on next use" (asset_checked_out) with a hard maximum

    private async Task<(Guid Pm, Guid Asset)> NextUsePmAsync(R2Pm.Ctx c)
    {
        var cls = await fx.ClassAsync(c.Org, R2Pm.Unique("Forklifts"));
        await fx.MakePortableAsync(c.Org, cls);
        var asset = await R2Pm.AssetAsync(c, cls, c.X.S.Room1, R2Pm.Unique("Forklift 7"));
        var body = R2Pm.Input(c, name: R2Pm.Unique("Forklift 7 pre-use check"), targets: [R2Pm.AssetTarget(asset, c.Site)], triggers: [R4Pm.EventTrigger("asset_checked_out")]);
        R2Pm.Regulated(body, 90, "days");
        var pm = R1b.Id(await ActivateAsync(fx, c, body));
        await R4Pm.SweepAsync(c.Org); // the cursor exists before the event
        return (pm, asset);
    }

    private async Task<Guid> CheckedOutAuditAsync(Guid org) =>
        await fx.AsAppAsync(org, conn => Sql.ScalarAsync<Guid>(conn, "SELECT id FROM audit.audit_event WHERE action = 'assets.custody.checked_out' ORDER BY seq DESC LIMIT 1"));

    [Fact] // PEN-11-AC1 / AC4 / AC6: a regulated PM with an event trigger asset_checked_out: a check-out makes ONE cycle keyed e:<audit id>, due the day of use; the same row swept again (twice, concurrently) makes nothing more; scheduling.pmcycle.generated names the source event row
    public async Task PEN11_AC1_GivenNextUsePm_WhenAssetCheckedOut_ThenOneCycleDueThatDay()
    {
        var c = await CtxAsync(fx, "r9-pen11-ac1");
        var (pm, asset) = await NextUsePmAsync(c);
        await CustodyQa.CheckOutOkAsync(c.Admin, CustodyQa.CheckOut(asset));
        var auditId = await CheckedOutAuditAsync(c.Org);
        await R4Pm.SweepAsync(c.Org);

        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal("e:" + auditId, S(cycle, "cycle_key"));
        Assert.Equal("event", S(cycle, "trigger_kind"));
        Assert.Equal(R1b.Day(T), S(cycle, "due_local_date"));
        Assert.Contains(auditId.ToString(), await AuditTextAsync(fx, c.Org, SchedulingEvents.CycleGenerated, pm), StringComparison.OrdinalIgnoreCase);

        await R4Pm.SweepAsync(c.Org);
        await R4Pm.SweepConcurrentlyAsync(c.Org);
        Assert.Single(await CyclesAsync(fx, c.Org, pm));
    }

    [Fact] // PEN-11-AC3: an event trigger with code asset_borrowed is refused 422 "Choose a registered event" and nothing is stored
    public async Task PEN11_AC3_GivenUnregisteredUseEvent_WhenSaved_Then422()
    {
        var c = await CtxAsync(fx, "r9-pen11-ac3");
        var name = R2Pm.Unique("Borrowed check");
        var body = R2Pm.Input(c, name: name, targets: [R2Pm.AssetTarget(await NewAssetAsync(c), c.Site)], triggers: [R4Pm.EventTrigger("asset_borrowed")]);
        var res = await R2Pm.CreateAsync(c.Admin, body);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.UnprocessableEntity, $"expected 422, got {(int)res.StatusCode}: {text}");
        Assert.Contains("Choose a registered event", text, StringComparison.Ordinal);
        Assert.Equal(0L, await R2Pm.PmRowsByNameAsync(fx, c.Org, name));
    }

    [Fact] // PEN-11-AC5: a check-out in organization B creates nothing for A (A's own check-out creates A's cycle: negative control); a user of B gets 404 on A's PM
    public async Task PEN11_AC5_GivenCheckOutsInTwoOrganizations_WhenSwept_ThenOwnCyclesOnly()
    {
        var a = await CtxAsync(fx, "r9-pen11-ac5a");
        var b = await CtxAsync(fx, "r9-pen11-ac5b");
        var (pmA, assetA) = await NextUsePmAsync(a);
        var (pmB, assetB) = await NextUsePmAsync(b);
        await CustodyQa.CheckOutOkAsync(b.Admin, CustodyQa.CheckOut(assetB));
        await R4Pm.SweepAsync(a.Org);
        Assert.Empty(await CyclesAsync(fx, a.Org, pmA));
        await R4Pm.SweepAsync(b.Org);
        Assert.Single(await CyclesAsync(fx, b.Org, pmB));
        await CustodyQa.CheckOutOkAsync(a.Admin, CustodyQa.CheckOut(assetA));
        await R4Pm.SweepAsync(a.Org);
        Assert.Single(await CyclesAsync(fx, a.Org, pmA));
        Assert.Equal(HttpStatusCode.NotFound, (await R2Pm.GetAsync(b.Admin, pmA)).StatusCode);
    }

    // ============================================================================ AM-03-AC2 / AC3: a calculation event starts a PM and a clock

    private async Task<(Guid Pm, Guid Asset, Guid Template)> CalcConsumersAsync(R2Pm.Ctx c)
    {
        var asset = await NewAssetAsync(c);
        var trigger = new Dictionary<string, object?>
        {
            ["id"] = null, ["kind"] = "event", ["calendar"] = null, ["active"] = true,
            ["params"] = new Dictionary<string, object?> { ["eventCode"] = "calculation_event", ["eventName"] = "limit_exceeded" },
        };
        var pm = R1b.Id(await ActivateAsync(fx, c, R2Pm.Input(c, name: R2Pm.Unique("Leak check"), targets: [R2Pm.AssetTarget(asset, c.Site)], triggers: [trigger])));
        var template = R1b.Id(await R9Clk.TemplateAsync(c.Admin, R9Clk.Version(30), startEventCode: "calc.limit_exceeded"));
        var set = R9Calc.Id(await R9Calc.OkAsync(await R9Calc.DraftAsync(c.Admin, R9Calc.SetBody(R9Calc.LeakCode, R9Calc.Ratio, 1, R9Calc.LeakParams(), "2026-01-01")), "draft the leak set"));
        await R9Calc.OkAsync(await R9Calc.ApproveAsync(await R2Pm.Admin2Async(fx, c), set), "approve the leak set");
        await R4Pm.SweepAsync(c.Org);
        await R9Clk.StarterAsync(c.Org, DateTimeOffset.UtcNow);
        return (pm, asset, template);
    }

    [Fact] // AM-03-AC2: ratio_annualized "25.00" over the limit "20.00" on the PM's asset: the PM sweep generates ONE cycle keyed e:<audit id> and the starter ONE clock with source_run_id the run; both consumers again create nothing more
    public async Task AM03_AC2_GivenCalculationEvent_WhenBothConsumersRun_ThenOneCycleAndOneClock()
    {
        var c = await CtxAsync(fx, "r9-am03-ac2");
        var (pm, asset, template) = await CalcConsumersAsync(c);
        var body = R9Calc.RunBody(R9Calc.Ratio, R9Calc.LeakInputs(), DateTimeOffset.UtcNow.AddMinutes(-1), c.Site, R9Calc.LeakCode);
        body["subjectKind"] = "asset";
        body["subjectId"] = asset;
        var run = R9Calc.Id(await R9Calc.RunOkAsync(c.Admin, body, "the leak run"));
        var eventId = await R4Pm.AuditRowIdAsync(fx, c.Org, "calculations.event.emitted", run);

        await R4Pm.SweepAsync(c.Org);
        await R9Clk.StarterAsync(c.Org, DateTimeOffset.UtcNow);
        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal("e:" + eventId, S(cycle, "cycle_key"));
        Assert.Single(await R9Clk.InstancesAsync(c.Admin, $"?sourceRunId={run}"));

        await R4Pm.SweepAsync(c.Org);
        await R9Clk.StarterAsync(c.Org, DateTimeOffset.UtcNow);
        Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.work_order_clock WHERE clock_template_id = @t", ("t", template)));
    }

    [Fact] // AM-03-AC3: a calculation event of depth 4 (event_chain_max_depth 3) on the PM's asset: the PM sweep and the clock starter both refuse it, clocks.event.refused is written, no cycle and no clock
    public async Task AM03_AC3_GivenDeepCalculationEvent_WhenBothConsumersRun_ThenRefused()
    {
        var c = await CtxAsync(fx, "r9-am03-ac3");
        var (pm, asset, template) = await CalcConsumersAsync(c);
        var body = R9Calc.RunBody(R9Calc.Ratio, R9Calc.LeakInputs(added: "4.000"), DateTimeOffset.UtcNow.AddMinutes(-1), c.Site, R9Calc.LeakCode);
        var run = R9Calc.Id(await R9Calc.RunOkAsync(c.Admin, body, "a run below the limit (the root the deep event names)"));
        R9Clk.Now = DateTimeOffset.UtcNow;
        await ClockEventStarterTests.EventAsync(c.Org, R2Pm.AdminId(c), "calculations.event.emitted", "calc_run", run, new
        {
            event_name = "limit_exceeded", event_code = "calc.limit_exceeded", run_id = run, root_run_id = run, calculation = R9Calc.Ratio, version = 1,
            result = "25.00", limit = "20.00", occurred_at = DateTimeOffset.UtcNow.AddMinutes(-1), chain_depth = 4, subject_kind = "asset", subject_id = asset,
        }, c.Site);

        await R4Pm.SweepAsync(c.Org);
        await R9Clk.StarterAsync(c.Org, DateTimeOffset.UtcNow);
        Assert.Empty(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.work_order_clock WHERE clock_template_id = @t", ("t", template)));
        Assert.True(await fx.CountAsync(c.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'clocks.event.refused'") >= 1, "clocks.event.refused is written");
    }
}
