using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R3Pm;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 review fix round 1 helpers (orchestrator reviews at 8d553f6; brief dev_scratch\briefs\rf1_fixes.md). Everything is reached through
/// HTTP, SQL text or the existing job helpers so the project compiles before the fixes exist (red). Set-up only SQL is marked as such.
/// </summary>
public static class RF1
{
    public static DateOnly T => TodayIn(Chicago);

    public static string Key(string name) => "r4rf1-" + name;

    /// <summary>
    /// F5 set-up only: moves the order's creation and its recorded start(s) back by <paramref name="days"/> (superuser, triggers off) so a
    /// corrected completion instant in the past lies after the order existed and after it was first started.
    /// </summary>
    public static async Task BackdateCreatedAndStartAsync(TestDatabase fx, Guid wo, int days)
    {
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order SET created_at = created_at - make_interval(days => @d) WHERE id = @w", ("d", days), ("w", wo));
        await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.work_order_status_event SET occurred_at = occurred_at - make_interval(days => @d) WHERE work_order_id = @w AND transition = 'start'", ("d", days), ("w", wo));
    }

    /// <summary>The old_value text of every audit row of <paramref name="action"/> on the clock row.</summary>
    public static Task<string> ClockAuditOldAsync(TestDatabase fx, Guid org, string action, Guid clock) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(string_agg(coalesce(old_value::text, ''), ' | '), '') FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", action), ("e", clock)));

    public static Task<long> ClockAuditCountAsync(TestDatabase fx, Guid org, string action, Guid clock) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", action), ("e", clock));

    public static Task<string> ClockAuditTextAsync(TestDatabase fx, Guid org, string action, Guid clock) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | '), '')
            FROM audit.audit_event WHERE action = @a AND entity_id = @e
            """, ("a", action), ("e", clock)));

    public static string Iso(DateTimeOffset t) => t.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>F1 set-up: the type's verification setting through PUT /work-orders/settings/types/{id} (the rest copied from GET, as R3bQa.SetTypeAsync).</summary>
    public static async Task<JsonObject> RequireVerificationAsync(ApiClient admin, Guid valueId)
    {
        var t = (await WoQa.TypesAsync(admin)).Single(v => Guid.Parse((string)v["valueId"]!) == valueId);
        var body = new
        {
            label = (string?)t["label"], closeoutLevel = (string?)t["closeoutLevel"], verificationRequired = true, approvalRequired = (bool)t["approvalRequired"]!,
            plannedDefault = (bool)t["plannedDefault"]!, regulated = (bool)t["regulated"]!, active = (bool)t["active"]!,
            requiredQualificationTypeIds = t["requiredQualificationTypeIds"] is JsonArray a ? a.Select(n => Guid.Parse((string)n!)).ToArray() : [],
            rowVersion = (int)t["rowVersion"]!,
        };
        return await WoQa.OkAsync(await admin.PutAsync($"{WoQa.Base}/settings/types/{valueId}", body), "PUT type (verification required)");
    }
}

/// <summary>
/// Run 4 review fix round 1, Builder 1 (work order lifecycle, PM cycles, deadline clocks): F1 return, F2 decline, F3 cancel/decline close the
/// deadline clocks, F5 corrected completion bounds, F6 breach old status (+F10), F8 per-clock isolation of the deadline breach job. Red first.
/// </summary>
public sealed class ReviewFix1Tests(TestDatabase fx)
{
    private static DateOnly T => RF1.T;

    /// <summary>Activates the PM, sweeps now and returns the PM, its instance and the one generated order.</summary>
    private async Task<(Guid Pm, Guid Instance, Guid Wo)> GeneratedAsync(R2Pm.Ctx c, Dictionary<string, object?> body)
    {
        var view = await ActivateAsync(fx, c, body);
        var pm = R1b.Id(view);
        await SweepAsync(c.Org);
        var order = Assert.Single(await OrdersAsync(fx, c.Org, pm));
        return (pm, InstanceId(view), Gid(order, "id"));
    }

    private Task<JsonObject> InstanceAsync(R2Pm.Ctx c, Guid instance) => InstanceRowAsync(fx, c.Org, instance);

    private static int I(JsonObject o, string key) => (int?)o[key] ?? 0;

    /// <summary>Completes the PM order as the administrator; the order must then wait for verification (type verification required).</summary>
    private async Task CompletedAwaitingAsync(R2Pm.Ctx c, Guid wo)
    {
        await CompleteOkAsync(c.Admin, wo);
        Assert.Equal("completed", await fx.DbStatusAsync(c.Org, wo));
        var round = await R6aQa.CloseoutRowAsync(fx, c.Org, wo);
        Assert.True((string?)round["state"] == "awaiting_verification", $"pre-condition: the PM order waits for verification: {round.ToJsonString()}");
    }

    private async Task ReturnOkAsync(R2Pm.Ctx c, Guid wo)
    {
        var admin2 = await R2Pm.Admin2Async(fx, c);
        Assert.Equal("in_progress", (string?)(await WoQa.OkAsync(await R6aQa.ReturnAsync(admin2, wo, "Torque values not recorded; redo the check (synthetic)"), "return"))["status"]);
    }

    // ============================================================================ F1 closeout return of a PM order

    [Fact] // F1 (non-regulated): a completed PM order returned by the verifier: the cycle goes back to open (as a reopen), the instance progress is restored, rebased audited with cause order_returned; the re-completion completes the cycle once again and advances the instance once (no double advance)
    public async Task F1_GivenNonRegulatedCompletedPmOrder_WhenReturnedAndRecompleted_ThenCycleOpenRestoredThenAdvancedOnce()
    {
        var c = await CtxAsync(fx, RF1.Key("f1-return"));
        var due = T.AddDays(5);
        await RF1.RequireVerificationAsync(c.Admin, c.X.TypeRoutinePm);
        var asset = await R6aQa.CriticalAssetAsync(fx, c.X, "RF1 critical pump");
        var (pm, instance, wo) = await GeneratedAsync(c, Body(c, asset, R2Pm.Monthly(due), lead: 14));
        await CompletedAwaitingAsync(c, wo);
        Assert.Equal(due.AddMonths(1), D(await InstanceAsync(c, instance), "next_due_local_date"));

        await ReturnOkAsync(c, wo);

        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(PmCycleOutcomes.Open, S(cycle, "outcome"));
        Assert.Null(cycle["completed_local_date"]);
        Assert.Equal(due, D(await InstanceAsync(c, instance), "next_due_local_date"));
        var text = await AuditTextAsync(fx, c.Org, SchedulingEvents.InstanceRebased, pm);
        Assert.Contains("\"order_returned\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("order_returned_regulated_kept", text, StringComparison.Ordinal);

        await CompleteOkAsync(c.Admin, wo);

        var again = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(PmCycleOutcomes.Completed, S(again, "outcome"));
        Assert.Equal(due.AddMonths(1), D(await InstanceAsync(c, instance), "next_due_local_date"));
        Assert.Equal(2L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceCompleted, pm));
    }

    [Fact] // F1 (regulated, K47 RS): the returned regulated PM order keeps its first completion: the cycle stays completed (completion instant kept), the instance is not rolled back; rebased audited with cause order_returned_regulated_kept; the re-completion advances nothing more
    public async Task F1_GivenRegulatedCompletedPmOrder_WhenReturned_ThenCompletionStandsAndAuditNamesKeptRule()
    {
        var c = await CtxAsync(fx, RF1.Key("f1-return-reg"));
        var due = T.AddDays(5);
        await RF1.RequireVerificationAsync(c.Admin, c.X.TypeRoutinePm);
        var asset = await R6aQa.CriticalAssetAsync(fx, c.X, "RF1 critical vessel");
        var (pm, instance, wo) = await GeneratedAsync(c, Body(c, asset, R2Pm.Monthly(due), lead: 14, regulated: true));
        await CompletedAwaitingAsync(c, wo);
        var completed = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        var advanced = D(await InstanceAsync(c, instance), "next_due_local_date");

        await ReturnOkAsync(c, wo);

        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(PmCycleOutcomes.Completed, S(cycle, "outcome"));
        Assert.Equal(S(completed, "completed_at"), S(cycle, "completed_at"));
        Assert.Equal(advanced, D(await InstanceAsync(c, instance), "next_due_local_date"));
        Assert.Contains("order_returned_regulated_kept", await AuditTextAsync(fx, c.Org, SchedulingEvents.InstanceRebased, pm), StringComparison.Ordinal);

        await CompleteOkAsync(c.Admin, wo);

        Assert.Equal(S(completed, "completed_at"), S(Assert.Single(await CyclesAsync(fx, c.Org, pm)), "completed_at"));
        Assert.Equal(advanced, D(await InstanceAsync(c, instance), "next_due_local_date"));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceCompleted, pm));
    }

    // ============================================================================ F2 decline of a generated PM order

    /// <summary>The routine PM type needs approval (PUT type), so the generated order is a Draft that is submitted (Pending approval).</summary>
    private async Task<(Guid Pm, Guid Instance, Guid Wo)> PendingAsync(R2Pm.Ctx c, bool regulated, DateOnly due)
    {
        await R3bQa.SetTypeAsync(c.Admin, c.X.TypeRoutinePm, approvalRequired: true);
        var (pm, instance, wo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 14, regulated: regulated));
        if (await fx.DbStatusAsync(c.Org, wo) == "draft") await WoQa.StepAsync(c.Admin, wo, "submit");
        Assert.Equal("pending_approval", await fx.DbStatusAsync(c.Org, wo));
        return (pm, instance, wo);
    }

    private async Task DeclineOkAsync(R2Pm.Ctx c, Guid wo)
    {
        var admin2 = await R2Pm.Admin2Async(fx, c);
        var reason = await R4Assets.ListValueAsync(fx, c.Org, WoQa.ListDecline, "over_budget");
        await WoQa.OkAsync(await R3bQa.DeclineAsync(admin2, wo, reason, "Not this cycle (synthetic)"), "decline");
        Assert.Equal("declined", await fx.DbStatusAsync(c.Org, wo));
    }

    [Fact] // F2 (non-regulated): declining the generated PM order cancels its cycle with cancel_cause order_declined; the instance moves on (next due + 1 month) and counts no open order
    public async Task F2_GivenNonRegulatedPendingPmOrder_WhenDeclined_ThenCycleCancelledOrderDeclinedAndInstanceMovesOn()
    {
        var c = await CtxAsync(fx, RF1.Key("f2-decline"));
        var due = T.AddDays(5);
        var (pm, instance, wo) = await PendingAsync(c, false, due);

        await DeclineOkAsync(c, wo);

        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(PmCycleOutcomes.Cancelled, S(cycle, "outcome"));
        Assert.Equal("order_declined", S(cycle, "cancel_cause"));
        var i = await InstanceAsync(c, instance);
        Assert.Equal(due.AddMonths(1), D(i, "next_due_local_date"));
        Assert.Equal(0, I(i, "open_order_count"));
        Assert.Contains("order_declined", await AuditTextAsync(fx, c.Org, SchedulingEvents.InstanceRebased, pm), StringComparison.Ordinal);
    }

    [Fact] // F2 (regulated, CY4): declining the generated regulated PM order cancels its cycle (order_declined) but does NOT advance the instance (next due kept); no open order counted
    public async Task F2_GivenRegulatedPendingPmOrder_WhenDeclined_ThenCycleCancelledAndInstanceNotAdvanced()
    {
        var c = await CtxAsync(fx, RF1.Key("f2-decline-reg"));
        var due = T.AddDays(5);
        var (pm, instance, wo) = await PendingAsync(c, true, due);

        await DeclineOkAsync(c, wo);

        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(PmCycleOutcomes.Cancelled, S(cycle, "outcome"));
        Assert.Equal("order_declined", S(cycle, "cancel_cause"));
        var i = await InstanceAsync(c, instance);
        Assert.Equal(due, D(i, "next_due_local_date"));
        Assert.Equal(0, I(i, "open_order_count"));
        Assert.Contains(S(i, "state"), new[] { PmInstanceStates.DueSoon, PmInstanceStates.Overdue }); // no longer "generated": the declined order is not open
    }

    // ============================================================================ F3 cancel / decline close the open deadline clocks

    private static async Task<Guid> TemplateIdAsync(WoQa.Ctx x, int days, int extensions = 0, int? capDays = null) =>
        R1b.Id(await R1b.TemplateAsync(x.Admin, R1b.ClockVersion(days, extensionMaxCount: extensions, extensionCapDays: capDays, effectiveFrom: R1b.LocalToday(Chicago))));

    [Fact] // F3 (cancel): cancelling an order closes its running deadline clock in the same request (status closed, reason "order cancelled", workorders.clock.stopped on the clock); the clock job later never breaches it; the response clock still stops
    public async Task F3_GivenRunningDeadlineClock_WhenOrderCancelled_ThenClockClosedAuditedAndNeverBreached()
    {
        var x = await WoQa.SetupAsync(fx, RF1.Key("f3-cancel"));
        var tid = await TemplateIdAsync(x, 1);
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x, priority: x.PrioEmergency)));
        var clock = R1b.Id(await R1b.StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow));

        var view = await WoQa.StepAsync(x.Admin, wo, "cancel", reasonId: await R4Assets.ListValueAsync(fx, x.Org, WoQa.ListCancel, "duplicate"));

        Assert.Equal("stopped", (string?)view["clock"]?["state"]);
        var row = await R1b.ClockRowAsync(fx, x.Org, clock);
        Assert.Equal("closed", (string?)row["deadline_status"]);
        Assert.Equal("order cancelled", (string?)row["closed_reason_text"]);
        Assert.NotNull(row["stopped_at"]);
        Assert.Equal(1L, await RF1.ClockAuditCountAsync(fx, x.Org, R1b.ClockStopped, clock));
        Assert.Contains("order cancelled", await RF1.ClockAuditTextAsync(fx, x.Org, R1b.ClockStopped, clock), StringComparison.Ordinal);

        await R1bQa.RunClockJobAsync(x.Org, TimeSpan.FromDays(3));
        Assert.Equal(0L, await RF1.ClockAuditCountAsync(fx, x.Org, R1b.ClockBreached, clock));
        Assert.Equal("closed", (string?)(await R1b.ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
    }

    [Fact] // F3 (decline): declining a pending order closes its running deadline clock (reason "order declined", audited); never breached afterwards
    public async Task F3_GivenRunningDeadlineClock_WhenOrderDeclined_ThenClockClosedAuditedAndNeverBreached()
    {
        var x = await WoQa.SetupAsync(fx, RF1.Key("f3-decline"));
        await R3bQa.SetTypeAsync(x.Admin, x.TypeCorrective, approvalRequired: true);
        var tid = await TemplateIdAsync(x, 1);
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x, type: x.TypeCorrective)));
        await WoQa.StepAsync(x.Admin, wo, "submit");
        var clock = R1b.Id(await R1b.StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow));
        var admin2 = await fx.Admin2Async(x.O);

        await WoQa.OkAsync(await R3bQa.DeclineAsync(admin2, wo, await R4Assets.ListValueAsync(fx, x.Org, WoQa.ListDecline, "over_budget"), "Not this year (synthetic)"), "decline");

        Assert.Equal("declined", await fx.DbStatusAsync(x.Org, wo));
        var row = await R1b.ClockRowAsync(fx, x.Org, clock);
        Assert.Equal("closed", (string?)row["deadline_status"]);
        Assert.Equal("order declined", (string?)row["closed_reason_text"]);
        Assert.Contains("order declined", await RF1.ClockAuditTextAsync(fx, x.Org, R1b.ClockStopped, clock), StringComparison.Ordinal);

        await R1bQa.RunClockJobAsync(x.Org, TimeSpan.FromDays(3));
        Assert.Equal(0L, await RF1.ClockAuditCountAsync(fx, x.Org, R1b.ClockBreached, clock));
    }

    [Fact] // F3 ruling sibling: a deadline clock that already breached stays breached when the order is cancelled (no stop audit); the order's close path still satisfies an open clock (DC6, unchanged)
    public async Task F3_GivenBreachedDeadlineClock_WhenOrderCancelled_ThenStaysBreached()
    {
        var x = await WoQa.SetupAsync(fx, RF1.Key("f3-breached"));
        var tid = await TemplateIdAsync(x, 1);
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
        var clock = R1b.Id(await R1b.StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow));
        await R1bQa.RunClockJobAsync(x.Org, TimeSpan.FromDays(3));
        Assert.Equal("breached", (string?)(await R1b.ClockRowAsync(fx, x.Org, clock))["deadline_status"]);

        await WoQa.StepAsync(x.Admin, wo, "cancel", reasonId: await R4Assets.ListValueAsync(fx, x.Org, WoQa.ListCancel, "duplicate"));

        Assert.Equal("breached", (string?)(await R1b.ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
        Assert.Equal(0L, await RF1.ClockAuditCountAsync(fx, x.Org, R1b.ClockStopped, clock));
        Assert.Equal(1L, await RF1.ClockAuditCountAsync(fx, x.Org, R1b.ClockBreached, clock));
    }

    [Fact] // F3 sibling: a completed and closed order's open deadline clock is satisfied (unchanged DC6), not closed
    public async Task F3_GivenRunningDeadlineClock_WhenOrderCompletedAndClosed_ThenSatisfied()
    {
        var x = await WoQa.SetupAsync(fx, RF1.Key("f3-close"));
        var tid = await TemplateIdAsync(x, 30);
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", "rf1f3", x.O.Org.SiteId);
        var asset = await R6aQa.LowRiskAssetAsync(fx, x, "RF1 low-risk fan");
        var wo = await R6aQa.InProgressAsync(fx, x, tec, x.TypeRoutinePm, [asset]);
        var clock = R1b.Id(await R1b.StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow));

        await R6aQa.CompleteOkAsync(tec.Client, wo, await R6aQa.CloseoutBodyForAsync(tec.Client, wo));
        if (await fx.DbStatusAsync(x.Org, wo) != "closed") await WoQa.OkAsync(await R6aQa.CloseAsync(x.Admin, wo), "close");

        var row = await R1b.ClockRowAsync(fx, x.Org, clock);
        Assert.Equal("satisfied", (string?)row["deadline_status"]);
        Assert.Null(row["closed_reason_text"]);
    }

    // ============================================================================ F6 breach audit old status (+F10)

    [Fact] // F6: an EXTENDED clock that breaches writes the breach audit with old status "extended" (not "running")
    public async Task F6_GivenExtendedClock_WhenBreached_ThenAuditOldStatusExtended()
    {
        var x = await WoQa.SetupAsync(fx, RF1.Key("f6-extended"));
        var tid = await TemplateIdAsync(x, 1, extensions: 1, capDays: 30);
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
        var view = await R1b.StartClockOkAsync(x.Admin, wo, tid, DateTimeOffset.UtcNow);
        var clock = R1b.Id(view);
        var start = R1b.ParseDay(view["startLocalDate"]);
        await R1b.OkAsync(await R1b.ExtendAsync(x.Admin, wo, clock, start.AddDays(2), "Parts on back order (synthetic)"), "extension request");
        var ext = R1b.Id(R1b.Items(R1b.DeadlineOf(await R1b.ClocksAsync(x.Admin, wo), clock), "extensions").Single());
        await R1b.OkAsync(await R1b.DecideAsync(await fx.Admin2Async(x.O), wo, clock, ext, approve: true), "approve the extension");
        Assert.Equal("extended", (string?)(await R1b.ClockRowAsync(fx, x.Org, clock))["deadline_status"]);

        await R1bQa.RunClockJobAsync(x.Org, TimeSpan.FromDays(5));

        Assert.Equal("breached", (string?)(await R1b.ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
        var old = await RF1.ClockAuditOldAsync(fx, x.Org, R1b.ClockBreached, clock);
        Assert.Contains("\"extended\"", old, StringComparison.Ordinal);
        Assert.DoesNotContain("\"running\"", old, StringComparison.Ordinal);
    }

    [Fact] // F6 sibling: a RUNNING clock that breaches keeps old status "running"; F10: correcting the breached clock's start so its due is today or later puts it back to running (the breach audit stays)
    public async Task F6_GivenRunningClock_WhenBreachedThenCorrected_ThenOldStatusRunningAndRunningAgain()
    {
        var x = await WoQa.SetupAsync(fx, RF1.Key("f6-running"));
        var tid = await TemplateIdAsync(x, 1);
        var wo = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
        var started = DateTimeOffset.UtcNow;
        var clock = R1b.Id(await R1b.StartClockOkAsync(x.Admin, wo, tid, started));

        await R1bQa.RunClockJobAsync(x.Org, TimeSpan.FromDays(3));

        var old = await RF1.ClockAuditOldAsync(fx, x.Org, R1b.ClockBreached, clock);
        Assert.Contains("\"running\"", old, StringComparison.Ordinal);
        Assert.Equal("breached", (string?)(await R1b.ClockRowAsync(fx, x.Org, clock))["deadline_status"]);

        await R1b.OkAsync(await R1b.CorrectAsync(x.Admin, wo, clock, started.AddSeconds(1), "Start event recorded a second early (synthetic)"), "correct the start");

        Assert.Equal("running", (string?)(await R1b.ClockRowAsync(fx, x.Org, clock))["deadline_status"]);
        Assert.Equal(1L, await RF1.ClockAuditCountAsync(fx, x.Org, R1b.ClockBreached, clock));
    }

    // ============================================================================ F8 per-clock isolation of the deadline breach job

    [Fact] // F8: two due deadline clocks, one whose stored zone SiteDateMath cannot resolve (set-up only SQL): the other still breaches (audited once), the bad one stays running, the job carries on
    public async Task F8_GivenOneClockWithUnresolvableZone_WhenClockJobRuns_ThenOtherClockStillBreaches()
    {
        var x = await WoQa.SetupAsync(fx, RF1.Key("f8-isolate"));
        var tid = await TemplateIdAsync(x, 1);
        var good = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
        var bad = WoQa.Id(await WoQa.CreateOkAsync(x.Admin, WoQa.NewWo(x)));
        var goodClock = R1b.Id(await R1b.StartClockOkAsync(x.Admin, good, tid, DateTimeOffset.UtcNow));
        var badClock = R1b.Id(await R1b.StartClockOkAsync(x.Admin, bad, tid, DateTimeOffset.UtcNow));
        var zone = await G4S1.BadZoneAsync(fx);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.work_order_clock SET site_tz_id = @z WHERE id = @c", ("z", zone), ("c", badClock)); // set-up only

        await R1bQa.RunClockJobAsync(x.Org, TimeSpan.FromDays(3));

        Assert.Equal("breached", (string?)(await R1b.ClockRowAsync(fx, x.Org, goodClock))["deadline_status"]);
        Assert.Equal(1L, await RF1.ClockAuditCountAsync(fx, x.Org, R1b.ClockBreached, goodClock));
        Assert.Equal("running", (string?)(await R1b.ClockRowAsync(fx, x.Org, badClock))["deadline_status"]);
        Assert.Equal(0L, await RF1.ClockAuditCountAsync(fx, x.Org, R1b.ClockBreached, badClock));
    }

    // ============================================================================ F5 corrected completion instant bounds

    private static Dictionary<string, object?> CompletedAt(string value) =>
        R6bQa.Addendum(reason: "Completion was recorded on the wrong day (synthetic)", targetKind: "field", fieldName: R4Pm.CompletionField, newValue: value, body: null);

    /// <summary>A floating 30-day PM, its order completed (today) and closed by the second administrator.</summary>
    private async Task<(R2Pm.Ctx C, Guid Pm, Guid Instance, Guid Wo)> ClosedFloatingAsync(string key)
    {
        var c = await CtxAsync(fx, RF1.Key(key));
        var (pm, instance, wo) = await GeneratedAsync(c, Body(c, await R6aQa.LowRiskAssetAsync(fx, c.X, "RF1 low-risk fan"),
            R2Pm.Cal(30, "days", "floating", T.AddDays(5), windowMin: 25, windowMax: 35), lead: 14));
        await CompleteOkAsync(c.Admin, wo);
        if (await fx.DbStatusAsync(c.Org, wo) != "closed") await WoQa.OkAsync(await R6aQa.CloseAsync(await R2Pm.Admin2Async(fx, c), wo), "close the PM order");
        Assert.Equal("closed", await fx.DbStatusAsync(c.Org, wo));
        return (c, pm, instance, wo);
    }

    private Task<long> AddendaAsync(R2Pm.Ctx c, Guid wo) => fx.CountAsync(c.Org, "SELECT count(*) FROM app.work_order_addendum WHERE work_order_id = @w", ("w", wo));

    [Fact] // F5: a corrected completion instant without an explicit offset or Z is refused 422 on newValue; nothing recorded
    public async Task F5_GivenCompletedAtWithoutOffset_WhenAddendumFiled_Then422()
    {
        var (c, _, _, wo) = await ClosedFloatingAsync("f5-nooffset");
        await RF1.BackdateCreatedAndStartAsync(fx, wo, 10);
        var local = DateTime.UtcNow.AddDays(-2).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

        await R1b.FieldErrorAsync(await R6bQa.AddAddendumAsync(c.Admin, wo, CompletedAt(local)), "completedAt without an offset", "newValue");

        Assert.Equal(0L, await AddendaAsync(c, wo));
    }

    // review fix round 2 G1 (disclosed edit): was F5_GivenCompletedAtBeforeCreated_WhenAddendumFiled_Then422 (now - 3 days refused because it lay
    // before CreatedAt). G1 removed the CreatedAt bound: the start is moved back 10 days (created stays today, set-up only) and the same value is accepted.
    [Fact] // F5 / G1: a corrected completion instant before the order was created but after its first start is accepted (CreatedAt is no bound); one addendum recorded
    public async Task F5_GivenCompletedAtBeforeCreatedAfterFirstStart_WhenAddendumFiled_ThenAccepted()
    {
        var (c, _, _, wo) = await ClosedFloatingAsync("f5-beforecreated");
        await fx.SuperExecWithoutTriggersAsync(
            "UPDATE app.work_order_status_event SET occurred_at = occurred_at - make_interval(days => 10) WHERE work_order_id = @w AND transition = 'start'", ("w", wo)); // set-up only

        await R6bQa.AddAddendumOkAsync(c.Admin, wo, CompletedAt(RF1.Iso(DateTimeOffset.UtcNow.AddDays(-3))));

        Assert.Equal(1L, await AddendaAsync(c, wo));
    }

    [Fact] // F5: a corrected completion instant after the creation but before the first start is refused 422 on newValue; nothing recorded
    public async Task F5_GivenCompletedAtBeforeFirstStart_WhenAddendumFiled_Then422()
    {
        var (c, _, _, wo) = await ClosedFloatingAsync("f5-beforestart");
        await R1b.BackdateOrderAsync(fx, wo, 10); // created 10 days ago; the start stays today (set-up only)

        await R1b.FieldErrorAsync(await R6bQa.AddAddendumAsync(c.Admin, wo, CompletedAt(RF1.Iso(DateTimeOffset.UtcNow.AddDays(-3)))), "completedAt before the first start", "newValue");

        Assert.Equal(0L, await AddendaAsync(c, wo));
    }

    [Fact] // F5 / K50: a valid corrected instant (offset given, after creation and first start, before the close) is accepted and the PM recompute runs on it: the floating instance's next due = corrected date + 30
    public async Task F5_GivenValidCompletedAt_WhenAddendumFiled_ThenAcceptedAndNextDueFollowsCorrectedDate()
    {
        var (c, pm, instance, wo) = await ClosedFloatingAsync("f5-valid");
        await RF1.BackdateCreatedAndStartAsync(fx, wo, 10);
        var corrected = T.AddDays(-2);

        await R6bQa.AddAddendumOkAsync(c.Admin, wo, CompletedAt(At(Chicago, corrected, 10).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture)));

        Assert.Equal(corrected, D(Assert.Single(await CyclesAsync(fx, c.Org, pm)), "corrected_completed_local_date"));
        Assert.Equal(corrected.AddDays(30), D(await InstanceAsync(c, instance), "next_due_local_date"));
    }

    [Fact] // F5 sibling: another field of the same closed order (title) is still corrected by addendum exactly as before
    public async Task F5_GivenTitleAddendum_WhenFiled_ThenAcceptedUnchanged()
    {
        var (c, _, _, wo) = await ClosedFloatingAsync("f5-title");

        var view = await R6bQa.AddAddendumOkAsync(c.Admin, wo, R6bQa.Addendum(reason: "Title named the wrong fan (synthetic)", targetKind: "field", targetId: wo, fieldName: "title",
            newValue: "Monthly fan check (corrected)", body: null));

        Assert.Equal("title", (string?)view["fieldName"]);
        Assert.Equal(1L, await AddendaAsync(c, wo));
    }
}
