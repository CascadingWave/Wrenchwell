using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run4.R1b;
using static Wrenchwell.Tests.Integration.Run4.R2Pm;

namespace Wrenchwell.Tests.Integration.Run4;

/// <summary>
/// Run 4 R2, PM suspend, resume and retire (PMS-14 AC1, AC3 at the instance level, AC4, AC5, AC7; spec 6.1 PM7-PM9, 6.2 IN7/IN9, 7.6; forks K32-K34).
/// Routes: POST /scheduling/pm/{id}/suspend and /resume (scheduling.suspend), GET /{id}/retire-check and POST /{id}/retire (scheduling.administer).
/// Orders linked to a PM are made the way the R3 generator will link them: an ordinary order through the API, then pm_schedule_id set by
/// superuser SQL with triggers off (R2Pm.LinkOrderAsync, A4); a deadline clock is started on one of them through the R1b clock route.
/// R3-deferred: no orders generate during suspension (AC1), the gap recorded on pm_cycle and "no three overdue orders" as orders (AC3), the
/// pm.suspended / pm.retired domain events to the parts adapter (not observable in R2), asset-driven suspension (AC2) and zone transfer (AC6).
/// Red until the round exists.
/// </summary>
public sealed class PmLifecycleTests(TestDatabase fx)
{
    private const string Key = "r4pm-life";
    private const string KeyB = "r4pm-orgb";

    private Task<Ctx> CtxAsync() => SetupAsync(fx, Key);

    private async Task<ApiClient> OrgBAsync() => (await SetupAsync(fx, KeyB)).Admin;

    /// <summary>An Active non-regulated PM on its own asset in Room 1; returns the PM id and the asset.</summary>
    private static async Task<(Guid Pm, Guid Asset)> ActiveOnOwnAssetAsync(Ctx c, Dictionary<string, object?>? calendar = null)
    {
        var asset = await AssetAsync(c, c.X.S.PumpClass, c.X.S.Room1);
        var view = await ActiveAsync(c, Input(c, targets: [AssetTarget(asset, c.Site)], triggers: [Trigger(calendar ?? Monthly(Today.AddDays(5)))]));
        return (Id(view), asset);
    }

    /// <summary>An ordinary draft order on the asset, linked to the PM by set-up SQL (A4).</summary>
    private async Task<Guid> LinkedOrderAsync(Ctx c, Guid pm, Guid asset, string title)
    {
        var wo = WoQa.Id(await WoQa.CreateOkAsync(c.Admin, WoQa.NewWo(c.X, title, type: c.X.TypeRoutinePm, assets: [asset])));
        await LinkOrderAsync(fx, wo, pm);
        return wo;
    }

    // ============================================================================ PMS-14 AC1 suspend

    [Fact] // PMS-14-AC1: a Supervisor (scheduling.suspend at the PM's site) suspends with a reason and an end date: Suspended, cause manual, reason and until stored, instances suspended, suspended audited once with the reason by that actor
    public async Task PMS14_AC1_GivenActiveNonRegulated_WhenSupervisorSuspendsWithReason_ThenSuspendedAndAudited()
    {
        var c = await CtxAsync();
        var sup = await UserAsync(fx, c, "SUP", "lifesup", c.Site);
        var (id, _) = await ActiveOnOwnAssetAsync(c);
        var until = Today.AddDays(30);
        const string reason = "Production line shut for refit (synthetic)";

        var view = await R1b.OkAsync(await SuspendAsync(sup.Client, id, reason, until), "suspend");

        Assert.Equal(PmStates.Suspended, (string?)view["state"]);
        Assert.Equal(PmSuspendCauses.Manual, (string?)view["suspendCause"]);
        Assert.Equal(reason, (string?)view["suspendReasonText"]);
        Assert.Equal(until, ParseDay(view["suspendUntil"]));
        Assert.All(Instances(view), i => Assert.Equal(PmInstanceStates.Suspended, (string?)i["state"]));
        Assert.Contains("resume", Allowed(view));
        Assert.Equal(1L, await AuditByAsync(fx, c.Org, SchedulingEvents.PmSuspended, id, sup.Id));
        Assert.Contains(reason, await AuditTextAsync(fx, c.Org, SchedulingEvents.PmSuspended, id), StringComparison.Ordinal);
        // R3 TODO (PMS-14-AC1): no order generates during the suspension; the domain event pm.suspended reaches the no-op parts adapter.
    }

    [Theory] // PM7: the reason is required (missing or whitespace -> 422 reason); the PM stays Active, no audit
    [InlineData(null)]
    [InlineData("   ")]
    public async Task PMS14_AC1_GivenNoReason_WhenSuspended_Then422Reason(string? reason)
    {
        var c = await CtxAsync();
        var (id, _) = await ActiveOnOwnAssetAsync(c);

        await FieldErrorAsync(await SuspendAsync(c.Admin, id, reason), "suspend without reason", "reason");

        Assert.Equal(PmStates.Active, (string?)(await ViewAsync(c.Admin, id))["state"]);
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmSuspended, id));
    }

    // ============================================================================ PMS-14 AC3 resume re-base (instance level)

    [Fact] // PMS-14-AC3 / PM8 / IN7: a fixed monthly PM whose instance sat suspended over its due dates resumes with next due = the next anchor on or after the resume date (site zone), no pile of overdue cycles (no pm_cycle row), resumed and rebased audited
    public async Task PMS14_AC3_GivenSuspendedOverDueDates_WhenResumed_ThenNextAnchorOnOrAfterTodayAndNoCycles()
    {
        var c = await CtxAsync();
        var sup = await UserAsync(fx, c, "SUP", "lifesup3", c.Site);
        var anchor = Today.AddDays(-100);
        var (id, asset) = await ActiveOnOwnAssetAsync(c, Monthly(anchor));
        await R1b.OkAsync(await SuspendAsync(c.Admin, id), "suspend");
        await BackdateInstancesAsync(fx, id, Today.AddDays(-70)); // three months "passed" while suspended (set-up)

        var view = await R1b.OkAsync(await ResumeAsync(sup.Client, id), "resume");

        Assert.Equal(PmStates.Active, (string?)view["state"]);
        var inst = InstanceOf(view, asset);
        Assert.NotEqual(PmInstanceStates.Suspended, (string?)inst["state"]);
        var next = DayOf(inst["nextDueLocalDate"])!.Value;
        Assert.True(next >= Today, $"next due {next} is on or after the resume date {Today}");
        Assert.Equal(NextMonthly(anchor, Today), next);
        Assert.Equal(next, DayOf(inst["effectiveDueLocalDate"]));
        Assert.Equal(Chicago, (string?)inst["siteTzId"]);
        Assert.Equal(0L, await CycleRowsAsync(fx, c.Org, id));
        Assert.Equal(1L, await AuditByAsync(fx, c.Org, SchedulingEvents.PmResumed, id, sup.Id));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.InstanceRebased, id));
        // R3 TODO (PMS-14-AC3): the suspension gap is recorded on pm_cycle as suspended_excluded, never as overdue orders.
    }

    [Fact] // PM8 permission: a Planner (no scheduling.suspend) resuming gets 403; the PM stays Suspended
    public async Task PMS14_AC3_GivenPlanner_WhenResuming_Then403()
    {
        var c = await CtxAsync();
        var planner = await UserAsync(fx, c, "PLN", "lifepln3", c.Site);
        var (id, _) = await ActiveOnOwnAssetAsync(c);
        await R1b.OkAsync(await SuspendAsync(c.Admin, id), "suspend");

        await ForbiddenAsync(await ResumeAsync(planner.Client, id, reader: c.Admin), "planner resumes");

        Assert.Equal(PmStates.Suspended, (string?)(await ViewAsync(c.Admin, id))["state"]);
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmResumed, id));
    }

    // ============================================================================ PMS-14 AC4 retire with decisions

    [Fact] // PMS-14-AC4: retire-check lists the two open linked orders and the open deadline clock (not a cancelled order); retire without decisions -> 409 naming each item; with one missing -> 409 naming it; with cancel/convert/keep -> Retired, decisions in the retired audit, the cancelled order cancelled, instances retired
    public async Task PMS14_AC4_GivenOpenOrdersAndClock_WhenRetired_ThenDecisionPerItemRequiredAndRecorded()
    {
        var c = await CtxAsync();
        var (id, asset) = await ActiveOnOwnAssetAsync(c);
        var wo1 = await LinkedOrderAsync(c, id, asset, "PM order one");
        var wo2 = await LinkedOrderAsync(c, id, asset, "PM order two");
        var (done, _) = await WoQa.OrderInAsync(fx, c.X, "cancelled", WoQa.NewWo(c.X, "PM order cancelled", type: c.X.TypeRoutinePm, assets: [asset]));
        await LinkOrderAsync(fx, done, id);
        var template = Id(await TemplateAsync(c.Admin, ClockVersion(30, effectiveFrom: LocalToday(Chicago))));
        var clock = Id(await StartClockOkAsync(c.Admin, wo1, template, DateTimeOffset.UtcNow, "event:leak-repair-qa"));

        var check = await R1b.OkAsync(await RetireCheckAsync(c.Admin, id), "retire-check");
        var items = Items(check);
        Assert.False((bool)check["needsApprovedProposal"]!);
        Assert.Equal(new[] { wo1, wo2, clock }.Select(g => g.ToString()).Order().ToArray(), items.Select(i => (string)i["itemId"]!).Order().ToArray());
        Assert.All(items, i => Assert.False(string.IsNullOrWhiteSpace((string?)i["label"])));
        string TypeOf(Guid item) => (string)items.Single(i => (string?)i["itemId"] == item.ToString())["itemType"]!;

        var none = await CodeAsync(await RetireAsync(c.Admin, id), HttpStatusCode.Conflict, SchedulingCodes.DecisionsRequired, "retire without decisions");
        foreach (var item in new[] { wo1, wo2, clock }) Assert.Contains(item.ToString(), none.ToJsonString(), StringComparison.OrdinalIgnoreCase);

        var partial = await CodeAsync(await RetireAsync(c.Admin, id, decisions: [Decision(TypeOf(wo1), wo1, PmRetireDecisions.Cancel), Decision(TypeOf(wo2), wo2, PmRetireDecisions.Convert)]),
            HttpStatusCode.Conflict, SchedulingCodes.DecisionsRequired, "retire with the clock undecided");
        Assert.Contains(clock.ToString(), partial.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(PmStates.Active, (string?)(await ViewAsync(c.Admin, id))["state"]);
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmRetired, id));

        var view = await R1b.OkAsync(await RetireAsync(c.Admin, id, "Pump replaced by a sealed unit", [
            Decision(TypeOf(wo1), wo1, PmRetireDecisions.Cancel), Decision(TypeOf(wo2), wo2, PmRetireDecisions.Convert), Decision(TypeOf(clock), clock, PmRetireDecisions.Keep)]), "retire");

        Assert.Equal(PmStates.Retired, (string?)view["state"]);
        Assert.All(Instances(view), i => Assert.Equal(PmInstanceStates.Retired, (string?)i["state"]));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.PmRetired, id));
        var text = await AuditTextAsync(fx, c.Org, SchedulingEvents.PmRetired, id);
        foreach (var word in new[] { PmRetireDecisions.Cancel, PmRetireDecisions.Convert, PmRetireDecisions.Keep, wo1.ToString(), clock.ToString() })
            Assert.Contains(word, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("cancelled", await fx.DbStatusAsync(c.Org, wo1));
        Assert.NotEqual("cancelled", await fx.DbStatusAsync(c.Org, wo2));
    }

    [Fact] // PM9: retire needs a reason (422 reason, still Active); a decision for an item that is not in the retire-check is refused (422 or 409), nothing retired
    public async Task PMS14_AC4_GivenNoReasonOrForeignDecision_WhenRetired_ThenRefused()
    {
        var c = await CtxAsync();
        var (id, _) = await ActiveOnOwnAssetAsync(c);

        await FieldErrorAsync(await RetireAsync(c.Admin, id, "   "), "retire without reason", "reason");
        var foreign = await RetireAsync(c.Admin, id, decisions: [Decision("work_order", R3.NewId(), PmRetireDecisions.Cancel)]);
        Assert.True(foreign.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict or HttpStatusCode.NotFound,
            $"decision for a foreign item: {(int)foreign.StatusCode} {await foreign.Content.ReadAsStringAsync()}");

        Assert.Equal(PmStates.Active, (string?)(await ViewAsync(c.Admin, id))["state"]);
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmRetired, id));
    }

    [Fact] // PM9 / 9 (K5 Q1 scheduling.administer = Administrator only): a Supervisor gets 403 on retire-check and retire, a user of organization B gets 404; still Active
    public async Task PMS14_AC4_GivenSupervisorOrOrgB_WhenRetireCheckOrRetire_Then403Or404()
    {
        var c = await CtxAsync();
        var sup = await UserAsync(fx, c, "SUP", "lifesup4", c.Site);
        var (id, _) = await ActiveOnOwnAssetAsync(c);
        var orgB = await OrgBAsync();

        await ForbiddenAsync(await RetireCheckAsync(sup.Client, id), "supervisor retire-check");
        await ForbiddenAsync(await RetireAsync(sup.Client, id, reader: c.Admin), "supervisor retire");
        await NotFoundAsync(await RetireCheckAsync(orgB, id), "org B retire-check");
        await NotFoundAsync(await RetireAsync(orgB, id, reader: c.Admin), "org B retire");

        Assert.Equal(PmStates.Active, (string?)(await ViewAsync(c.Admin, id))["state"]);
    }

    // ============================================================================ PMS-14 AC5 regulated retire

    [Fact] // PMS-14-AC5 (fork K33): retiring an Active regulated PM is 409 pm_proposal_required (needsApprovedProposal true) and it stays Active; a retire proposal (same definition, reason "Retire: ...") approved by a different person then lets the Administrator retire it
    public async Task PMS14_AC5_GivenActiveRegulated_WhenRetired_ThenNeedsApprovedRetireProposalByAnotherPerson()
    {
        var c = await CtxAsync();
        var view = await ActiveRegulatedAsync(fx, c);
        var id = Id(view);
        var approver = await Admin2Async(fx, c);

        Assert.True((bool)(await R1b.OkAsync(await RetireCheckAsync(c.Admin, id), "retire-check"))["needsApprovedProposal"]!);
        await CodeAsync(await RetireAsync(c.Admin, id), HttpStatusCode.Conflict, SchedulingCodes.ProposalRequired, "retire without approved proposal");
        Assert.Equal(PmStates.Active, (string?)(await ViewAsync(c.Admin, id))["state"]);

        var proposal = Id(await ProposeOkAsync(c.Admin, id, _ => { }, "Retire: hoist removed from service (synthetic)"));
        await CodeAsync(await RetireAsync(c.Admin, id), HttpStatusCode.Conflict, SchedulingCodes.ProposalRequired, "retire while the proposal is open");
        Assert.Equal(PmStates.Active, (string?)(await ViewAsync(c.Admin, id))["state"]); // keeps generating until approved
        await CodeAsync(await DecideAsync(c.Admin, proposal, true), HttpStatusCode.Forbidden, SchedulingCodes.SeparationOfDuties, "proposer approves own retire");

        await R1b.OkAsync(await DecideAsync(approver, proposal, true), "another person approves the retire");
        var retired = await R1b.OkAsync(await RetireAsync(c.Admin, id, "Hoist removed from service"), "retire after approval");

        Assert.Equal(PmStates.Retired, (string?)retired["state"]);
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.PmVersionProposed, id));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.PmVersionApproved, id));
        Assert.Equal(1L, await AuditAsync(fx, c.Org, SchedulingEvents.PmRetired, id));
    }

    [Fact] // PMS-14-AC5 control: a REJECTED retire proposal does not unlock the retire (still 409 pm_proposal_required)
    public async Task PMS14_AC5_GivenRejectedRetireProposal_WhenRetired_ThenStill409()
    {
        var c = await CtxAsync();
        var id = Id(await ActiveRegulatedAsync(fx, c));
        var proposal = Id(await ProposeOkAsync(c.Admin, id, _ => { }, "Retire: duplicate of another PM (synthetic)"));
        await R1b.OkAsync(await DecideAsync(await Admin2Async(fx, c), proposal, false, "Not a duplicate"), "reject the retire");

        await CodeAsync(await RetireAsync(c.Admin, id), HttpStatusCode.Conflict, SchedulingCodes.ProposalRequired, "retire after a rejected proposal");

        Assert.Equal(PmStates.Active, (string?)(await ViewAsync(c.Admin, id))["state"]);
    }

    // ============================================================================ PMS-14 AC7 permission and isolation

    [Fact] // PMS-14-AC7: a Planner without scheduling.suspend gets 403 (the view's allowed transitions omit suspend for them), a user at another site and a user of organization B get 404; the state does not change
    public async Task PMS14_AC7_GivenPlannerOtherSiteAndOrgB_WhenSuspending_Then403Or404AndUnchanged()
    {
        var c = await CtxAsync();
        var planner = await UserAsync(fx, c, "PLN", "lifepln7", c.Site);
        var supB = await UserAsync(fx, c, "SUP", "lifesupb", c.Site2);
        var (id, _) = await ActiveOnOwnAssetAsync(c);

        var plannerView = await ViewAsync(planner.Client, id);
        Assert.DoesNotContain("suspend", Allowed(plannerView));
        await ForbiddenAsync(await SuspendAsync(planner.Client, id), "planner suspends");
        await NotFoundAsync(await SuspendAsync(supB.Client, id, reader: c.Admin), "other-site supervisor suspends");
        await NotFoundAsync(await SuspendAsync(await OrgBAsync(), id, reader: c.Admin), "org B suspends");

        Assert.Equal(PmStates.Active, (string?)(await ViewAsync(c.Admin, id))["state"]);
        Assert.Equal(0L, await AuditAsync(fx, c.Org, SchedulingEvents.PmSuspended, id));
        Assert.Contains("suspend", Allowed(await ViewAsync(c.Admin, id))); // control: the administrator may
    }
}
