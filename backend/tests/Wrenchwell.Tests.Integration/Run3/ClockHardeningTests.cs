using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using static Wrenchwell.Tests.Integration.Run3.R1bQa;
using static Wrenchwell.Tests.Integration.Run3.R7aQa;
using static Wrenchwell.Tests.Integration.Run3.WoQa;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R7a, WOM-06 hardening (F126): (a) a planner priority change recalculates a running response target from the elapsed counted time
/// (spec 6.5; bulk reprioritize is BulkTests), audited workorders.clock.retargeted; a breached clock stays breached, a stopped one is
/// history; (b) the type's approval setting changed between create and approve never leaves an order with no clock. Assumptions H7, H8
/// (R7aQa). The existing WorkOrderClockTests stay as they are (the priority-setting snapshot rule of WOM-06-AC4 is unchanged: changing a
/// priority's target in settings never alters a started clock; changing an order's priority does).
/// </summary>
public sealed class ClockHardeningTests(TestDatabase fx)
{
    private static async Task<HttpResponseMessage> SetPrioAsync(ApiClient c, Guid wo, Guid priority) =>
        await PatchAsync(c, wo, new { priorityId = priority, rowVersion = await R3bQa.RvAsync(c, wo) });

    [Fact] // F126a: Routine (2880) running, changed to Emergency (60): target 60, counted time kept, still running; retargeted audited with old and new target
    public async Task WOM06_H_A_GivenRunningClock_WhenPriorityChanged_ThenTargetRecalculatedAndAudited()
    {
        var x = await SetupAsync(fx, "r7a-clk-a");
        var wo = Id(await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioRoutine)));
        Assert.Equal(2880, (int)Clock(await ViewAsync(x.Admin, wo))["targetMinutes"]!);

        await OkAsync(await SetPrioAsync(x.Admin, wo, x.PrioEmergency), "PATCH priority");

        var v = await ViewAsync(x.Admin, wo);
        Assert.Equal("running", ClockState(v));
        Assert.Equal(60, (int)Clock(v)["targetMinutes"]!);
        Assert.InRange(Remaining(v), 55m, 60m);
        Assert.EndsWith("|60", await fx.ClockRowAsync(x.Org, wo)); // the row's parameters.target_minutes
        Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, Retargeted, wo));
        var text = await fx.ClockAuditTextAsync(x.Org, Retargeted, wo);
        Assert.Contains("2880", text, StringComparison.Ordinal);
        Assert.Contains("60", text, StringComparison.Ordinal);
        Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.started", wo)); // not restarted
    }

    [Fact] // F126a: the new target counts from the start - after the lower target is reached the clock job breaches the order once
    public async Task WOM06_H_A_GivenLoweredTarget_WhenJobRunsPastIt_ThenBreachedOnce()
    {
        var x = await SetupAsync(fx, "r7a-clk-a-job");
        var wo = Id(await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioUrgent))); // 240
        await OkAsync(await SetPrioAsync(x.Admin, wo, x.PrioEmergency), "PATCH priority"); // 60

        await RunClockJobAsync(x.Org, TimeSpan.FromMinutes(30));
        Assert.Equal(0L, await fx.ClockAuditAsync(x.Org, "workorders.clock.breached", wo));
        await RunClockJobAsync(x.Org, TimeSpan.FromMinutes(61));
        Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.breached", wo));
    }

    [Fact] // F126a "a breached clock stays breached": a later priority change leaves it breached, no retargeted event
    public async Task WOM06_H_A_GivenBreachedClock_WhenPriorityChanged_ThenStillBreached()
    {
        var x = await SetupAsync(fx, "r7a-clk-breached");
        var wo = Id(await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioEmergency)));
        await RunClockJobAsync(x.Org, TimeSpan.FromMinutes(61));
        Assert.Equal("breached", ClockState(await ViewAsync(x.Admin, wo)));

        await OkAsync(await SetPrioAsync(x.Admin, wo, x.PrioRoutine), "PATCH priority");

        Assert.Equal("breached", ClockState(await ViewAsync(x.Admin, wo)));
        Assert.Equal(0L, await fx.ClockAuditAsync(x.Org, Retargeted, wo));
    }

    [Fact] // F126a: a stopped clock (work started) keeps its target; no retargeted event
    public async Task WOM06_H_A_GivenStoppedClock_WhenPriorityChanged_ThenUnchanged()
    {
        var x = await SetupAsync(fx, "r7a-clk-stopped");
        var (wo, _) = await OrderInAsync(fx, x, "in_progress", NewWo(x, priority: x.PrioEmergency));
        Assert.Equal("stopped", ClockState(await ViewAsync(x.Admin, wo)));

        await OkAsync(await SetPrioAsync(x.Admin, wo, x.PrioRoutine), "PATCH priority");

        var v = await ViewAsync(x.Admin, wo);
        Assert.Equal("stopped", ClockState(v));
        Assert.Equal(60, (int)Clock(v)["targetMinutes"]!);
        Assert.Equal(0L, await fx.ClockAuditAsync(x.Org, Retargeted, wo));
    }

    [Fact] // F126a, QA proposal for a Gate 3 ruling: a change to a priority without a target (Low) leaves the running clock as it was
    public async Task WOM06_H_A_GivenNoTargetPriority_WhenChanged_ThenClockUnchanged()
    {
        var x = await SetupAsync(fx, "r7a-clk-low");
        var wo = Id(await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioUrgent)));
        await OkAsync(await SetPrioAsync(x.Admin, wo, x.PrioLow), "PATCH priority to Low");
        var v = await ViewAsync(x.Admin, wo);
        Assert.Equal("running", ClockState(v));
        Assert.Equal(240, (int)Clock(v)["targetMinutes"]!);
    }

    [Fact] // F126b: created while the type needed approval (no clock), the setting turned off before approve: the clock starts at approve, once
    public async Task WOM06_H_B_GivenApprovalSettingTurnedOffBeforeApprove_WhenApproved_ThenClockStarts()
    {
        var x = await SetupAsync(fx, "r7a-clk-b1");
        await SetTypeAsync(x.Admin, x.TypeCorrective, approvalRequired: true);
        var wo = Id(await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioEmergency)));
        Assert.Equal("none", ClockState(await ViewAsync(x.Admin, wo)));
        await StepAsync(x.Admin, wo, "submit");

        await SetTypeAsync(x.Admin, x.TypeCorrective, approvalRequired: false);
        var approver = await fx.WoUserAsync(x.O, BaselineRoles.Supervisor, "r7aclkb", x.O.Org.SiteId);
        var approved = await StepAsync(approver.Client, wo, "approve");

        Assert.Equal("running", ClockState(approved));
        Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.started", wo));
    }

    [Fact] // F126b reverse: started at create (no approval), the setting turned on, then submitted and approved: never a second start
    public async Task WOM06_H_B_GivenClockStartedAtCreate_WhenSettingTurnedOnAndApproved_ThenNoSecondStart()
    {
        var x = await SetupAsync(fx, "r7a-clk-b2");
        var wo = Id(await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioEmergency)));
        Assert.Equal("running", ClockState(await ViewAsync(x.Admin, wo)));

        await SetTypeAsync(x.Admin, x.TypeCorrective, approvalRequired: true);
        await StepAsync(x.Admin, wo, "submit");
        var approver = await fx.WoUserAsync(x.O, BaselineRoles.Supervisor, "r7aclkc", x.O.Org.SiteId);
        await StepAsync(approver.Client, wo, "approve");

        Assert.Equal(1L, await fx.ClockAuditAsync(x.Org, "workorders.clock.started", wo));
        Assert.Equal("running", ClockState(await ViewAsync(x.Admin, wo)));
        await SetTypeAsync(x.Admin, x.TypeCorrective, approvalRequired: false); // put the cached organization's type back
    }

    [Fact] // WOM-06-AC4 still: organization B cannot change A's order priority (404) and A's clock is untouched
    public async Task WOM06_GivenOtherOrg_WhenPriorityChanged_Then404AndClockUntouched()
    {
        var x = await SetupAsync(fx, "r7a-clk-iso");
        var b = await SetupAsync(fx, "r7a-clk-iso-b");
        var wo = Id(await CreateOkAsync(x.Admin, NewWo(x, priority: x.PrioRoutine)));
        var res = await PatchAsync(b.Admin, wo, new { priorityId = b.PrioEmergency, rowVersion = 1 });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal(2880, (int)Clock(await ViewAsync(x.Admin, wo))["targetMinutes"]!);
        Assert.Equal(0L, await fx.ClockAuditAsync(x.Org, Retargeted, wo));
    }
}
