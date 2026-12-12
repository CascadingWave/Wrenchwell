using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R3Pm;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R3, completion and what follows it: PMS-12 AC1-AC5 (next due by mode, regulated early completion, skip and its two-person regulated
/// path, idempotent completion, cancel of a regulated order), PMS-11 AC1/AC4/AC5 (site-local lateness, KPI definition versions, isolation),
/// PMS-16 AC1-AC3/AC5 (finding at completion), PLN-14 AC1/AC2/AC4/AC5 (cycle facts), PMS-08 AC1/AC2/AC4/AC5 (nested PMs). Functional Spec PM
/// v1 6.2 IN5/IN6, 6.3, 7.4, 7.5, 7.9, 7.13, 5.4; Addendum D11, D19; forks K35, K36. Assumptions G1-G6 in R3Support; also:
/// H1. Next due after completion is read from pm_instance.next_due_local_date; a completion recorded on the cycle sets outcome completed and
///     completed_local_date (site zone).
/// H2. The KPI definition version is snapshotted on the cycle when its result is captured (completion); new versions are created with
///     POST kpi-definitions after a cycle of the old version is complete, and the second PM is created after the save.
/// H3. A regulated skip request answers 200 with skip_state requested and leaves the cycle open; a second request answers 409 pm_skip_pending;
///     a decision by the requester answers 403 pm_separation_of_duties.
/// Not built here (stated): PMS-12 AC6 corrected completion by addendum (AddendumInput has no completion-date correction field: R3 TODO, to the
/// Developer); the parts-release event of a skip (no IPmPartsEvents contract yet); PMS-08 AC3 skipped task group (no task-group skip route);
/// PLN-14 AC4 imported historic PM order (PM import is PMS-18, later round); PMS-16 AC4 safety steps (frontend closeout, R3b).
/// Red until the round exists.
/// </summary>
public sealed class PmCompletionTests(TestDatabase fx)
{
    private static DateOnly T => TodayIn(Chicago);

    /// <summary>Activates the PM, sweeps now and returns the PM, its instance and the one generated order.</summary>
    private async Task<(Guid Pm, Guid Instance, Guid Wo)> GeneratedAsync(R2Pm.Ctx c, Dictionary<string, object?> body, DateOnly? backdateTo = null)
    {
        var view = await ActivateAsync(fx, c, body);
        var pm = R1b.Id(view);
        if (backdateTo is { } d) await BackdateAsync(fx, pm, d, d.AddDays(-40));
        await SweepAsync(c.Org);
        var order = Assert.Single(await OrdersAsync(fx, c.Org, pm));
        return (pm, InstanceId(view), Gid(order, "id"));
    }

    private Task<JsonObject> InstanceAsync(R2Pm.Ctx c, Guid instance) => InstanceRowAsync(fx, c.Org, instance);

    private static JsonObject FactOf(JsonObject[] facts, Guid wo) => facts.Single(f => (string?)f["workOrderId"] == wo.ToString());

    // ============================================================================ PMS-12 AC1-AC3 next due by mode

    [Fact] // PMS-12-AC1 / IN5 / CY2: fixed monthly due in 10 days completed today (early): cycle completed on today's local date, on time; next due = the next anchor after the previous due (+1 month); last completion today; pminstance.completed audited once naming the order
    public async Task PMS12_AC1_GivenFixedMonthly_WhenCompletedEarly_ThenNextDueStaysOnTheAnchor()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-early");
        var due = T.AddDays(10);
        var (pm, instance, wo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 14));

        await CompleteOkAsync(c.Admin, wo);

        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(PmCycleOutcomes.Completed, S(cycle, "outcome"));
        Assert.Equal(T, D(cycle, "completed_local_date"));
        var i = await InstanceAsync(c, instance);
        Assert.Equal(due.AddMonths(1), D(i, "next_due_local_date"));
        Assert.Equal(T, D(i, "last_completion_local_date"));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceCompleted, pm));
        Assert.Contains(wo.ToString(), await AuditTextAsync(fx, c.Org, SchedulingEvents.InstanceCompleted, pm), StringComparison.OrdinalIgnoreCase);
        var fact = FactOf(await FactsOkAsync(c.Admin, pm), wo);
        Assert.True((bool)fact["onTime"]!);
    }

    [Fact] // PMS-12-AC1 / D11: fixed monthly due 5 days ago (worker caught up) completed today: counted late (onTime false, lateDays > 0 past the 3-day non-regulated grace); next due stays the anchor + 1 month (late completion does not move it)
    public async Task PMS12_AC1_GivenFixedMonthly_WhenCompletedLate_ThenCountedLateAndAnchorKept()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-late");
        var due = T.AddDays(-5);
        var (pm, instance, wo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 14), backdateTo: due);

        await CompleteOkAsync(c.Admin, wo);

        Assert.Equal(due.AddMonths(1), D(await InstanceAsync(c, instance), "next_due_local_date"));
        var fact = FactOf(await FactsOkAsync(c.Admin, pm), wo);
        Assert.False((bool)fact["onTime"]!);
        Assert.True((int?)fact["lateDays"] > 0, $"late days recorded: {fact.ToJsonString()}");
        Assert.Equal(3, (int?)fact["graceDaysApplied"]);
    }

    [Fact] // PMS-12-AC2: floating 30 days (window 25-35) completed today: next due = today + 30 (from the actual completion); the recomputation is audited with the before and after dates
    public async Task PMS12_AC2_GivenFloating_WhenCompleted_ThenNextDueFromCompletionAndAudited()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-floating");
        var first = T.AddDays(5);
        var (pm, instance, wo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Cal(30, "days", "floating", first, windowMin: 25, windowMax: 35), lead: 14));

        await CompleteOkAsync(c.Admin, wo);

        Assert.Equal(T.AddDays(30), D(await InstanceAsync(c, instance), "next_due_local_date"));
        var text = await AuditTextAsync(fx, c.Org, SchedulingEvents.InstanceCompleted, pm);
        Assert.Contains(R1b.Day(T.AddDays(30)), text, StringComparison.Ordinal);
        Assert.Contains(R1b.Day(first), text, StringComparison.Ordinal);
    }

    [Fact] // PMS-12-AC3 / D11 (RS): a regulated yearly PM (hard max 13 months) completed 10 days early with the default from_previous_due: next due = previous due + 1 year; the latest allowed date never moves past previous due + 13 months
    public async Task PMS12_AC3_GivenRegulatedYearly_WhenCompletedEarly_ThenNextFromPreviousDueAndHardMaxNotExtended()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-regearly");
        var due = T.AddDays(10);
        var (_, instance, wo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Cal(1, "years", "fixed", due), lead: 14, regulated: true, maxValue: 13));

        await CompleteOkAsync(c.Admin, wo);

        var i = await InstanceAsync(c, instance);
        Assert.Equal(due.AddYears(1), D(i, "next_due_local_date"));
        var max = D(i, "hard_max_due_local_date");
        Assert.True(max <= due.AddMonths(13), $"latest allowed {max} not after previous due + 13 months {due.AddMonths(13)}");
        Assert.True(D(i, "effective_due_local_date") <= max);
    }

    // ============================================================================ PMS-12 AC4, AC5 skip

    [Fact] // PMS-12-AC4 / IN6: view-only user 403; Planner with an empty or blank reason 422 on reason, nothing changes; with a reason: cycle skipped (reason kept), order cancelled with a skip reason, pminstance.skipped once, next due advanced, and the skipped key is never regenerated
    public async Task PMS12_AC4_GivenNonRegulated_WhenSkipped_ThenPermissionThenReasonThenAppliedAndKeyKept()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-skip");
        var due = T.AddDays(5);
        var (pm, instance, wo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 14));
        var viewer = await R2Pm.UserAsync(fx, c, "AUD", "skipaud", c.Site);
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "skippln", c.Site);

        await R2Pm.ForbiddenAsync(await SkipAsync(viewer.Client, instance, "No production this month"), "view-only skip");
        await R1b.FieldErrorAsync(await SkipAsync(planner.Client, instance, null), "skip without reason", "reason");
        await R1b.FieldErrorAsync(await SkipAsync(planner.Client, instance, "   "), "skip with a blank reason", "reason");
        Assert.Equal(PmCycleOutcomes.Open, S(Assert.Single(await CyclesAsync(fx, c.Org, pm)), "outcome"));
        Assert.NotEqual("cancelled", await fx.DbStatusAsync(c.Org, wo));

        await R1b.OkAsync(await SkipAsync(planner.Client, instance, "Line idle for the whole month (synthetic)"), "skip");

        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(PmCycleOutcomes.Skipped, S(cycle, "outcome"));
        Assert.Equal("Line idle for the whole month (synthetic)", S(cycle, "skip_reason"));
        Assert.Equal("cancelled", await fx.DbStatusAsync(c.Org, wo));
        var cancelReason = await fx.AsAppAsync(c.Org, conn => Sql.ScalarAsync<string?>(conn, """
            SELECT string_agg(coalesce(e.reason_text, '') || ' ' || coalesce(v.code, '') || ' ' || coalesce(v.label, ''), ' | ')
            FROM app.work_order_status_event e LEFT JOIN app.config_list_value v ON v.org_id = e.org_id AND v.id = e.reason_id
            WHERE e.work_order_id = @w AND e.to_status = 'cancelled'
            """, ("w", wo)));
        Assert.Contains("skip", cancelReason ?? string.Empty, StringComparison.OrdinalIgnoreCase); // "PM skipped" as text or as the reason value
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceSkipped, pm));
        Assert.Equal(due.AddMonths(1), D(await InstanceAsync(c, instance), "next_due_local_date"));

        await SweepAsync(c.Org);

        Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Single(await OrdersAsync(fx, c.Org, pm));
    }

    [Fact] // PMS-12-AC5 / K36: regulated skip: a Planner (edit only) 403; a Supervisor's request records skip_state requested and leaves the cycle open; a second request 409 pm_skip_pending; the requester deciding 403 pm_separation_of_duties; another Supervisor approves: skipped, order cancelled; audited twice (G4-A3: the request, then the applied skip)
    public async Task PMS12_AC5_GivenRegulatedSkip_WhenRequestedThenApprovedByAnother_ThenAppliedOnlyAfterSecondPerson()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-regskip");
        var (pm, instance, wo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(5)), lead: 14, regulated: true));
        var planner = await R2Pm.UserAsync(fx, c, "PLN", "regskippln", c.Site);
        var sup1 = await R2Pm.UserAsync(fx, c, "SUP", "regskipsup1", c.Site);
        var sup2 = await R2Pm.UserAsync(fx, c, "SUP", "regskipsup2", c.Site);
        const string reason = "Asset under authority-approved overhaul (synthetic)";

        await R2Pm.ForbiddenAsync(await SkipAsync(planner.Client, instance, reason), "planner skips a regulated cycle");
        await R1b.OkAsync(await SkipAsync(sup1.Client, instance, reason), "regulated skip request");

        var requested = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal("requested", S(requested, "skip_state"));
        Assert.Equal(PmCycleOutcomes.Open, S(requested, "outcome"));
        Assert.Equal(sup1.Id.ToString(), S(requested, "skip_requested_by"));
        Assert.NotEqual("cancelled", await fx.DbStatusAsync(c.Org, wo));
        await R1b.CodeAsync(await SkipAsync(sup1.Client, instance, reason), HttpStatusCode.Conflict, SchedulingCodes.SkipPending, "second skip request");
        await R1b.CodeAsync(await DecideSkipAsync(sup1.Client, instance, true), HttpStatusCode.Forbidden, SchedulingCodes.SeparationOfDuties, "requester decides");
        await R2Pm.ForbiddenAsync(await DecideSkipAsync(planner.Client, instance, true), "planner decides (no scheduling.approve)");
        Assert.Equal(1L, await AuditAsync(fx, c.Org, "scheduling.pminstance.skip_requested", pm)); // CO-R7-16 CR-3 (disclosed edit; was InstanceSkipped, G4-A3): the request itself is audited under its own name
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceSkipped, pm)); // CO-R7-16 CR-3: nothing applied yet, so no skipped row

        await R1b.OkAsync(await DecideSkipAsync(sup2.Client, instance, true), "second supervisor approves");

        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(PmCycleOutcomes.Skipped, S(cycle, "outcome"));
        Assert.Equal("approved", S(cycle, "skip_state"));
        Assert.Equal(sup2.Id.ToString(), S(cycle, "skip_decided_by"));
        Assert.Equal("cancelled", await fx.DbStatusAsync(c.Org, wo));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceSkipped, pm)); // CO-R7-16 CR-3 (disclosed edit; was 2L, G4-A3): only the applied skip keeps the skipped name
        Assert.Equal(1L, await AuditAsync(fx, c.Org, "scheduling.pminstance.skip_requested", pm)); // CO-R7-16 CR-3: the request row under its own name
    }

    [Fact] // PMS-12-AC5 / K36 (sibling path): a regulated skip request rejected by another Supervisor keeps the cycle open and the order live; the request and the rejection are audited (G4-A3, skip_state requested and rejected); nothing is applied
    public async Task PMS12_AC5_GivenRegulatedSkipRequest_WhenRejected_ThenCycleStaysOpen()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-regskip-reject");
        var (pm, instance, wo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(5)), lead: 14, regulated: true));
        var sup1 = await R2Pm.UserAsync(fx, c, "SUP", "rejsup1", c.Site);
        var sup2 = await R2Pm.UserAsync(fx, c, "SUP", "rejsup2", c.Site);
        await R1b.OkAsync(await SkipAsync(sup1.Client, instance, "Requested by the line manager (synthetic)"), "regulated skip request");

        await R1b.OkAsync(await DecideSkipAsync(sup2.Client, instance, false, "The authority interval applies (synthetic)"), "reject");

        var cycle = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        Assert.Equal(PmCycleOutcomes.Open, S(cycle, "outcome"));
        Assert.Equal("rejected", S(cycle, "skip_state"));
        Assert.NotEqual("cancelled", await fx.DbStatusAsync(c.Org, wo));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceSkipped, pm)); // CO-R7-16 CR-3 (disclosed edit; was 2L skipped, G4-A3): request and rejection have their own names
        Assert.Equal(1L, await AuditAsync(fx, c.Org, "scheduling.pminstance.skip_requested", pm));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, "scheduling.pminstance.skip_rejected", pm));
    }

    [Fact] // PMS-12-AC5 / IN5 "idempotent per work order id": the completion is replayed twice to the listeners after the real one: the instance advanced exactly once (one pminstance.completed, the same next due, cycle counter unchanged)
    public async Task PMS12_AC5_GivenCompletedOrder_WhenCompletionReplayedTwice_ThenInstanceAdvancesOnce()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-idem");
        var due = T.AddDays(10);
        var (pm, instance, wo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 14));
        await CompleteOkAsync(c.Admin, wo);
        var before = await InstanceAsync(c, instance);

        await ReplayCompletionAsync(fx, c.Org, wo, DateTimeOffset.UtcNow);
        await ReplayCompletionAsync(fx, c.Org, wo, DateTimeOffset.UtcNow);

        var after = await InstanceAsync(c, instance);
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceCompleted, pm));
        Assert.Equal(due.AddMonths(1), D(after, "next_due_local_date"));
        Assert.Equal((int)before["cycle_counter"]!, (int)after["cycle_counter"]!);
        Assert.Equal(S(before, "last_completion_at"), S(after, "last_completion_at"));
    }

    [Fact] // CY4 / E19 / PLN-14-AC4: a planner cancels the order of an overdue regulated cycle: the cycle is cancelled (listed in the facts with outcome cancelled), the instance stays Overdue and is NOT advanced, and the key is not regenerated by the next sweep
    public async Task PMS12_CY4_GivenOverdueRegulatedOrder_WhenCancelled_ThenInstanceStaysOverdueAndNoRegeneration()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-cancel");
        var due = T.AddDays(-3);
        var (pm, instance, wo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 14, regulated: true), backdateTo: due);
        var reason = await fx.ListValueAsync(c.Org, WoQa.ListCancel, "duplicate");

        await WoQa.StepAsync(c.Admin, wo, "cancel", reasonId: reason);
        await SweepAsync(c.Org);

        Assert.Equal(PmCycleOutcomes.Cancelled, S(Assert.Single(await CyclesAsync(fx, c.Org, pm)), "outcome"));
        var i = await InstanceAsync(c, instance);
        Assert.Equal(PmInstanceStates.Overdue, S(i, "state"));
        Assert.Equal(due, D(i, "next_due_local_date"));
        Assert.Single(await OrdersAsync(fx, c.Org, pm));
        var cancelled = await FactsOkAsync(c.Admin, pm, outcome: PmCycleOutcomes.Cancelled);
        Assert.Equal(wo.ToString(), (string?)Assert.Single(cancelled)["workOrderId"]);
    }

    // ============================================================================ PMS-11 AC1, PLN-14 AC1 site-local lateness

    [Fact] // PMS-11-AC1 / D11: an Auckland site, due D; completed at 00:30 local on D+1 (still D in UTC): the regulated cycle (grace 0) is late by one day, the non-regulated one (grace 3) is on time; both store completed local date D+1
    public async Task PMS11_AC1_GivenAucklandCompletionJustAfterMidnight_WhenCaptured_ThenSiteLocalDateDecidesLateness()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-auckland");
        await R1b.SetSiteZoneSqlAsync(fx, c.Site, Auckland);
        var due = TodayIn(Auckland).AddDays(-2);
        var at = At(Auckland, due.AddDays(1), 0, 30);
        Assert.Equal(due, DateOnly.FromDateTime(at.UtcDateTime)); // premise: UTC still says the due date
        var (reg, _, regWo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 14, regulated: true), backdateTo: due);
        var (plain, _, plainWo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 14), backdateTo: due);
        await ReadyAsync(c.Admin, regWo);
        await ReadyAsync(c.Admin, plainWo);

        await ReplayCompletionAsync(fx, c.Org, regWo, at);
        await ReplayCompletionAsync(fx, c.Org, plainWo, at);

        var regFact = FactOf(await FactsOkAsync(c.Admin, reg), regWo);
        Assert.Equal(due.AddDays(1), R1b.ParseDay(regFact["completedLocalDate"]));
        Assert.False((bool)regFact["onTime"]!);
        Assert.Equal(1, (int?)regFact["lateDays"]);
        Assert.Equal(0, (int?)regFact["graceDaysApplied"]);
        Assert.Equal(Auckland, (string?)regFact["siteTzId"]);
        var plainFact = FactOf(await FactsOkAsync(c.Admin, plain), plainWo);
        Assert.Equal(due.AddDays(1), R1b.ParseDay(plainFact["completedLocalDate"]));
        Assert.True((bool)plainFact["onTime"]!);
        Assert.Equal(3, (int?)plainFact["graceDaysApplied"]);
    }

    [Fact] // PLN-14-AC1 / D19: Chicago, due yesterday, completed at 23:50 local yesterday (UTC already today): the fact stores completed local date = the due date, the UTC instant, on time, the site zone, a KPI definition version, planned true, break-in false
    public async Task PLN14_AC1_GivenChicagoCompletionAt2350_WhenCaptured_ThenLocalDateOnTimeAndInstantKept()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-pln14");
        var due = T.AddDays(-1);
        var at = At(Chicago, due, 23, 50);
        Assert.Equal(due.AddDays(1), DateOnly.FromDateTime(at.UtcDateTime)); // premise: UTC is the next day
        var (pm, _, wo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 14), backdateTo: due);
        await ReadyAsync(c.Admin, wo);

        await ReplayCompletionAsync(fx, c.Org, wo, at);

        var fact = FactOf(await FactsOkAsync(c.Admin, pm), wo);
        Assert.Equal(PmCycleOutcomes.Completed, (string?)fact["outcome"]);
        Assert.Equal(due, R1b.ParseDay(fact["completedLocalDate"]));
        Assert.Equal(due, R1b.ParseDay(fact["dueLocalDate"]));
        Assert.True((bool)fact["onTime"]!);
        Assert.Equal(Chicago, (string?)fact["siteTzId"]);
        Assert.True((int?)fact["kpiDefinitionVersion"] >= 1);
        Assert.True((bool)fact["plannedFlag"]!);
        Assert.False((bool)fact["breakInFlag"]!);
        var row = Assert.Single(await CyclesAsync(fx, c.Org, pm));
        var stored = DateTimeOffset.Parse((string)row["completed_at"]!, CultureInfo.InvariantCulture);
        Assert.True((stored - at).Duration() < TimeSpan.FromSeconds(1), $"completed_at {stored:O} is the event instant {at:O}");
    }

    // ============================================================================ PMS-11 AC4, PLN-14 AC2 KPI definition versions

    [Fact] // PMS-11-AC4 / PLN-14-AC2: version 1 (grace 0 regulated) captures a 2-day-late regulated completion as late; a Supervisor and an Auditor cannot save (403); an administrator saves version 2 (grace 2) as a NEW version; the old row keeps version 1 and stays late; a capture under version 2 is on time and names version 2
    public async Task PMS11_AC4_GivenVersionedKpiDefinition_WhenVersion2Saved_ThenOldSnapshotKeptAndNewUsesVersion2()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-kpi");
        var sup = await R2Pm.UserAsync(fx, c, "SUP", "kpisup", c.Site);
        var aud = await R2Pm.UserAsync(fx, c, "AUD", "kpiaud", c.Site);
        var v1 = R1b.Items(await R1b.OkAsync(await KpiDefinitionsAsync(c.Admin), "GET KPI definitions"));
        var first = v1.Single(v => (int)v["version"]! == 1);
        Assert.Equal(0, (int)first["graceDaysRegulated"]!);
        Assert.False(string.IsNullOrWhiteSpace((string?)first["formulaText"]));

        var at = DateTimeOffset.UtcNow.AddMinutes(-1);
        var completedLocal = SiteDateMath.ToSiteLocalDate(at, Chicago);
        var due = completedLocal.AddDays(-2);
        var (x, _, xWo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 14, regulated: true), backdateTo: due);
        await ReadyAsync(c.Admin, xWo);
        await ReplayCompletionAsync(fx, c.Org, xWo, at);
        var oldFact = FactOf(await FactsOkAsync(c.Admin, x), xWo);
        Assert.Equal(1, (int?)oldFact["kpiDefinitionVersion"]);
        Assert.False((bool)oldFact["onTime"]!);

        await R2Pm.ForbiddenAsync(await SaveKpiAsync(sup.Client, KpiBody(2, 3, T)), "supervisor saves a KPI version");
        await R2Pm.ForbiddenAsync(await SaveKpiAsync(aud.Client, KpiBody(2, 3, T)), "auditor saves a KPI version");
        await R1b.FieldErrorAsync(await SaveKpiAsync(c.Admin, KpiBody(-1, 3, T)), "negative grace", "graceDaysRegulated");
        var saved = await OkOrCreatedAsync(await SaveKpiAsync(c.Admin, KpiBody(2, 3, T)), "save KPI version 2");
        Assert.Equal(2, (int)saved["version"]!);
        var versions = R1b.Items(await R1b.OkAsync(await KpiDefinitionsAsync(c.Admin), "GET KPI definitions"));
        Assert.Equal(0, (int)versions.Single(v => (int)v["version"]! == 1)["graceDaysRegulated"]!); // never edited
        Assert.Equal(2, (int)versions.Single(v => (int)v["version"]! == 2)["graceDaysRegulated"]!);

        var (y, _, yWo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(due), lead: 14, regulated: true), backdateTo: due);
        await ReadyAsync(c.Admin, yWo);
        await ReplayCompletionAsync(fx, c.Org, yWo, at);

        var kept = FactOf(await FactsOkAsync(c.Admin, x), xWo);
        Assert.Equal(1, (int?)kept["kpiDefinitionVersion"]);
        Assert.False((bool)kept["onTime"]!);
        var newFact = FactOf(await FactsOkAsync(c.Admin, y), yWo);
        Assert.Equal(2, (int?)newFact["kpiDefinitionVersion"]);
        Assert.True((bool)newFact["onTime"]!);
    }

    // ============================================================================ PLN-14 AC5 / PMS-11 AC5 read scope

    [Fact] // PLN-14-AC5 / PMS-11-AC5: a Site-A-only user reads only Site A facts (a Site B PM's facts come back empty or 404); another organization never sees organization A's rows
    public async Task PLN14_AC5_GivenTwoSitesAndOtherOrg_WhenFactsRead_ThenScopedToSiteAndOrg()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-facts-scope");
        var (siteA, _, _) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(5)), lead: 14));
        var (siteB, _, _) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c, c.X.S.Site2Room), R2Pm.Monthly(T.AddDays(6)), lead: 14, site: c.Site2));
        var siteAUser = await R2Pm.UserAsync(fx, c, "AUD", "factsaud", c.Site);
        var orgB = (await CtxAsync(fx, "r4r3-cmp-facts-scope-b")).Admin;

        var all = await FactsOkAsync(siteAUser.Client);
        Assert.Contains(all, f => (string?)f["pmScheduleId"] == siteA.ToString());
        Assert.DoesNotContain(all, f => (string?)f["pmScheduleId"] == siteB.ToString());
        Assert.All(all, f => Assert.Equal(c.Site.ToString(), (string?)f["siteId"]));
        await EmptyOrNotFoundAsync(await FactsAsync(siteAUser.Client, siteB), "Site B facts for a Site A user");
        await EmptyOrNotFoundAsync(await FactsAsync(orgB, siteA), "organization A facts for organization B");
        Assert.DoesNotContain(await FactsOkAsync(orgB), f => (string?)f["pmScheduleId"] == siteA.ToString());
    }

    private static async Task EmptyOrNotFoundAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        if (res.StatusCode == HttpStatusCode.NotFound) return;
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: expected 404 or 200 empty, got {(int)res.StatusCode}: {text}");
        Assert.Empty(R1b.Items(JsonNode.Parse(text)));
    }

    // ============================================================================ PMS-16 finding at completion

    [Fact] // PMS-16-AC1 / 7.9: closing a PM order without a finding answers 422 pm_finding_required and the order stays In progress; an unknown value is refused; an ordinary (non-PM) order still completes without one (control)
    public async Task PMS16_AC1_GivenPmOrder_WhenCompletedWithoutFinding_Then422AndStillInProgress()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-finding-req");
        var (_, _, wo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(5)), lead: 14));
        await ReadyAsync(c.Admin, wo);

        await R1b.CodeAsync(await R6aQa.CompleteAsync(c.Admin, wo, await PmCloseoutAsync(c.Admin, wo, finding: null)), HttpStatusCode.UnprocessableEntity,
            SchedulingCodes.FindingRequired, "PM completion without a finding");
        var bad = await R6aQa.CompleteAsync(c.Admin, wo, await PmCloseoutAsync(c.Admin, wo, finding: "maybe"));
        Assert.True(bad.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest, $"unknown finding refused, got {(int)bad.StatusCode}");

        Assert.Equal("in_progress", await fx.DbStatusAsync(c.Org, wo));
        var (ordinary, _) = await WoQa.OrderInAsync(fx, c.X, "completed"); // control: no PM link, no finding needed
        Assert.Equal("completed", await fx.DbStatusAsync(c.Org, ordinary));
    }

    [Fact] // PMS-16-AC2 / AC5: "nothing" is stored as the explicit value nothing (never null); "minor" with a note stores level and note and creates no follow-up order
    public async Task PMS16_AC2_GivenNothingAndMinor_WhenCompleted_ThenExplicitLevelsAndNoFollowUp()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-finding-levels");
        var (nothingPm, _, nothingWo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(5)), lead: 14));
        var (minorPm, _, minorWo) = await GeneratedAsync(c, Body(c, await NewAssetAsync(c), R2Pm.Monthly(T.AddDays(6)), lead: 14));
        const string note = "Belt shows light glazing; recheck next visit";

        await CompleteOkAsync(c.Admin, nothingWo, PmFindings.Nothing);
        await CompleteOkAsync(c.Admin, minorWo, PmFindings.Minor, note);

        Assert.Equal(PmFindings.Nothing, S(Assert.Single(await CyclesAsync(fx, c.Org, nothingPm)), "finding_level"));
        var minor = Assert.Single(await CyclesAsync(fx, c.Org, minorPm));
        Assert.Equal(PmFindings.Minor, S(minor, "finding_level"));
        Assert.Equal(note, S(minor, "finding_note"));
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.work_order WHERE parent_work_order_id = @w", ("w", minorWo)));
        Assert.Equal(PmFindings.Minor, (string?)FactOf(await FactsOkAsync(c.Admin, minorPm), minorWo)["findingLevel"]);
    }

    [Fact] // PMS-16-AC3: "major" creates exactly ONE corrective follow-up (source follow_up, parent = the PM order, the PM's asset copied) through the creation routine; the same closeout replayed after a network retry (same operation id) creates no second one
    public async Task PMS16_AC3_GivenMajorFinding_WhenSavedAndRetried_ThenExactlyOneLinkedFollowUp()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-finding-major");
        var asset = await NewAssetAsync(c);
        var (pm, _, wo) = await GeneratedAsync(c, Body(c, asset, R2Pm.Monthly(T.AddDays(5)), lead: 14));
        await ReadyAsync(c.Admin, wo);
        var body = await PmCloseoutAsync(c.Admin, wo, PmFindings.Major, "Bearing housing cracked");
        var op = R6aQa.Op();

        await R6aQa.OkOrCreatedAsync(await R6aQa.CompleteAsync(c.Admin, wo, body, op), "complete with major");
        await R6aQa.OkOrCreatedAsync(await R6aQa.CompleteAsync(c.Admin, wo, body, op), "complete with major, retried");

        Assert.Equal(PmFindings.Major, S(Assert.Single(await CyclesAsync(fx, c.Org, pm)), "finding_level"));
        Assert.Equal(1L, await fx.CountAsync(c.Org, "SELECT count(*) FROM app.work_order WHERE parent_work_order_id = @w", ("w", wo)));
        Assert.Equal(1L, await fx.CountAsync(c.Org, """
            SELECT count(*) FROM app.work_order w JOIN app.work_order_asset a ON a.work_order_id = w.id
            WHERE w.parent_work_order_id = @w AND w.source = 'follow_up' AND a.asset_id = @a
            """, ("w", wo), ("a", asset)));
    }

    // ============================================================================ PMS-08 nested PMs

    [Fact] // PMS-08-AC1/AC2 / D9: a quarterly child nested under a monthly parent on the same asset, both due the same day: ONE order holding both task groups; the child's cycle is consolidated into the parent's (pmcycle.consolidated); on completion each schedule advances by its own rule (+1 and +3 months)
    public async Task PMS08_AC1_GivenNestedChildSameAssetSameDay_WhenGeneratedAndCompleted_ThenOneOrderBothGroupsEachAdvances()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-nested");
        var asset = await NewAssetAsync(c);
        var due = T.AddDays(5);
        var childPlan = await JobPlanAsync(c, "Quarterly lubrication");
        var parentView = await ActivateAsync(fx, c, Body(c, asset, R2Pm.Monthly(due), lead: 14));
        var childView = await ActivateAsync(fx, c, Body(c, asset, R2Pm.Cal(3, "months", "fixed", due), lead: 14, jobPlan: childPlan));
        var (parent, child) = (R1b.Id(parentView), R1b.Id(childView));
        await NestAsync(fx, child, parent);

        await SweepAsync(c.Org);

        var order = Assert.Single(await OrdersOnAssetAsync(fx, c.Org, asset));
        var wo = Gid(order, "id");
        Assert.Equal(parent, Gid(order, "pm_schedule_id"));
        Assert.Equal(2L, await StepsFromTemplateAsync(fx, c.Org, wo, c.JobPlan));
        Assert.Equal(2L, await StepsFromTemplateAsync(fx, c.Org, wo, childPlan));
        var parentCycle = Assert.Single(await CyclesAsync(fx, c.Org, parent));
        var childCycle = Assert.Single(await CyclesAsync(fx, c.Org, child));
        Assert.Equal(PmCycleOutcomes.Consolidated, S(childCycle, "outcome"));
        Assert.Equal(S(parentCycle, "id"), S(childCycle, "consolidated_into_cycle_id"));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.CycleConsolidated, child));

        await CompleteOkAsync(c.Admin, wo);

        Assert.Equal(due.AddMonths(1), D(await InstanceAsync(c, InstanceId(parentView)), "next_due_local_date"));
        Assert.Equal(due.AddMonths(3), D(await InstanceAsync(c, InstanceId(childView)), "next_due_local_date"));
    }

    [Fact] // PMS-08-AC4/AC5 / D9: a REGULATED child nested under the parent (if the floor accepts the link) keeps its own order, record and hard maximum; a child on ANOTHER asset gets its own order; nothing is consolidated
    public async Task PMS08_AC4_GivenRegulatedOrOtherAssetChild_WhenGenerated_ThenEachKeepsItsOwnOrder()
    {
        var c = await CtxAsync(fx, "r4r3-cmp-nested-neg");
        var asset = await NewAssetAsync(c);
        var other = await NewAssetAsync(c);
        var due = T.AddDays(5);
        var parent = R1b.Id(await ActivateAsync(fx, c, Body(c, asset, R2Pm.Monthly(due), lead: 14)));
        var regulated = R1b.Id(await ActivateAsync(fx, c, Body(c, asset, R2Pm.Monthly(due), lead: 14, regulated: true)));
        var elsewhere = R1b.Id(await ActivateAsync(fx, c, Body(c, other, R2Pm.Monthly(due), lead: 14)));
        try
        {
            await NestAsync(fx, regulated, parent);
        }
        catch (Npgsql.PostgresException)
        {
            // the floor refuses nesting a regulated PM: also a correct outcome; the generation below must still keep it separate
        }

        await NestAsync(fx, elsewhere, parent);

        await SweepAsync(c.Org);

        Assert.Single(await OrdersAsync(fx, c.Org, parent));
        Assert.Single(await OrdersAsync(fx, c.Org, regulated));
        Assert.Single(await OrdersAsync(fx, c.Org, elsewhere));
        Assert.Equal(PmCycleOutcomes.Open, S(Assert.Single(await CyclesAsync(fx, c.Org, regulated)), "outcome"));
        Assert.Equal(PmCycleOutcomes.Open, S(Assert.Single(await CyclesAsync(fx, c.Org, elsewhere)), "outcome"));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.CycleConsolidated, regulated));
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.CycleConsolidated, elsewhere));
    }
}
