using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Hosting;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1-FIX extra items (QA, red first; orchestrator review of 6e196c9): R1X_C (review task site scope of the subject), R1X_B (a paused
/// clock is an open item of a PM retire), R1X_D (the instance pause and resume routes are not a work-order clock route), plus a regression guard
/// on the audit chain ordering the ClockEventStarter cursor relies on. Synthetic data. QA readings (stated):
/// X1. R1X_C: the refusal for a subject outside the caller's create sites is the SAME 422 body (traceId removed) as an unknown subject id, so the
///     answer is no oracle for another site's records; the refused attempt writes no task, so the one-open-task-per-subject slot of the order
///     stays free for a user of the order's site.
/// X2. R1X_B: the paused clock is paused through the real work-order pause route on the real-time host (fx.Api) of the Run 4 PM context; the
///     retire-check lists it (itemType clock) and a retire that decides only the orders is refused 409 naming the clock.
/// X3. R1X_D: a work-order clock paused or resumed through /clocks/instances/{id}/pause|resume answers 404 with the same body as an unknown
///     clock id on that route; the clock is not paused (control: the work-order route pauses it).
/// </summary>
public sealed class R1FixExtraTests(TestDatabase fx)
{
    private static string Bare(string body)
    {
        var o = JsonNode.Parse(body) as JsonObject ?? [];
        o.Remove("traceId");
        return o.ToJsonString();
    }

    // ============================================================================ R1X_C: review task subject outside the caller's site

    private static Dictionary<string, object?> TaskBody(Guid template, Guid site, Guid subject) => new()
    {
        ["templateId"] = template, ["siteId"] = site, ["subjectKind"] = "work_order", ["subjectId"] = subject, ["batchRef"] = null, ["batchItems"] = null,
    };

    [Fact] // R1X_C (RS roles/site): a user with reviews.create at Main Plant only names a South work order (siteId Main Plant): 422 with the same body as an unknown subject id; no task; a South user can then create the task for that order (the slot was not consumed); control: a Main Plant order works
    public async Task R1X_C_GivenSubjectAtOtherSite_WhenCreatingReviewTask_ThenUnknownSubjectBodyAndSlotFree()
    {
        var x = await CtxAsync(fx, "r1x-c", Utc(2027, 3, 1));
        var clockCode = Code();
        await TemplateAsync(x.AdminA, Version(3), code: clockCode);
        var reviewer = await CustodyQa.CustomRoleAsync(x.AdminA, "Order reviewer", "reviews.view", "reviews.approve");
        var tpl = R9Calc.Id(await R9Calc.OkAsync(await x.AdminA.PostAsync(ReviewTemplates, new Dictionary<string, object?>
        {
            ["code"] = Code(), ["name"] = "Order review " + Hex(4), ["assigneeRoleId"] = reviewer, ["clockTemplateCode"] = clockCode, ["subjectKinds"] = new[] { "work_order" },
            ["batchAllowed"] = false, ["signatureRequired"] = false, ["justificationMinLength"] = 10, ["createOnEventCode"] = null,
        }), "create review template"));
        var clerkRole = await CustodyQa.CustomRoleAsync(x.AdminA, "Review clerk", "reviews.view", "reviews.create");
        var mainClerk = await RoleUserAsync(fx, x, clerkRole, "mainclerk", x.Main);
        var southClerk = await RoleUserAsync(fx, x, clerkRole, "southclerk", x.South);
        var southOrder = await OrderAsync(fx, x, x.South, "South compressor inspection");
        var mainOrder = await OrderAsync(fx, x, x.Main, "Main Plant compressor inspection");

        var unknown = await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(mainClerk.Client, ReviewTasks, TaskBody(tpl, x.Main, Guid.CreateVersion7())), 422, null, null, "unknown subject");
        var other = await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(mainClerk.Client, ReviewTasks, TaskBody(tpl, x.Main, southOrder)), 422, null, null, "South order named from Main Plant");
        Assert.Equal(Bare(unknown), Bare(other));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.review_task WHERE subject_id = @s", ("s", southOrder)));

        var ok = await R9Calc.OkAsync(await R9Calc.OpPostAsync(southClerk.Client, ReviewTasks, TaskBody(tpl, x.South, southOrder)), "South clerk creates the task for the South order");
        Assert.Equal("open", (string?)ok["state"]);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.review_task WHERE subject_id = @s AND state = 'open' AND site_id = @site", ("s", southOrder), ("site", x.South)));

        await R9Calc.OkAsync(await R9Calc.OpPostAsync(mainClerk.Client, ReviewTasks, TaskBody(tpl, x.Main, mainOrder)), "control: Main Plant clerk, Main Plant order");
    }

    // ============================================================================ R1X_B: a paused clock is an open item of a PM retire

    [Fact] // R1X_B: a PM-linked order with a deadline clock paused through the work-order route: the retire-check lists the clock (itemType clock, state paused); a retire deciding only the order is refused 409 naming the clock; with a decision for the clock it retires
    public async Task R1X_B_GivenPausedClockOnPmOrder_WhenRetireCheck_ThenClockListedAndDecisionRequired()
    {
        var c = await R2Pm.SetupAsync(fx, "r1x-b-pm");
        var asset = await R2Pm.AssetAsync(c, c.X.S.PumpClass, c.X.S.Room1);
        var pm = R1b.Id(await R2Pm.ActiveAsync(c, R2Pm.Input(c, targets: [R2Pm.AssetTarget(asset, c.Site)], triggers: [R2Pm.Trigger(R2Pm.Monthly(R2Pm.Today.AddDays(5)))])));
        var wo = WoQa.Id(await WoQa.CreateOkAsync(c.Admin, WoQa.NewWo(c.X, "PM order with a paused clock", type: c.X.TypeRoutinePm, assets: [asset])));
        await R2Pm.LinkOrderAsync(fx, wo, pm);
        var template = R1b.Id(await TemplateAsync(c.Admin, Version(30, pauseAllowed: true, effectiveFrom: R2Pm.Today)));
        var clock = R1b.Id(await R1b.StartClockOkAsync(c.Admin, wo, template, DateTimeOffset.UtcNow, "event:r1x-b-" + Hex()));
        await R9Calc.OkAsync(await PauseAsync(c.Admin, wo, clock, "Appliance out for repair"), "pause through the work-order route");
        Assert.Equal("paused", (string?)R1b.DeadlineOf(await R1b.ClocksAsync(c.Admin, wo), clock)["status"]);

        var check = await R1b.OkAsync(await R2Pm.RetireCheckAsync(c.Admin, pm), "retire-check");
        var items = R1b.Items(check);
        var clockItem = items.SingleOrDefault(i => (string?)i["itemId"] == clock.ToString());
        Assert.True(clockItem is not null, "the paused clock is an open item of the retire-check: " + check.ToJsonString());
        Assert.Equal(PmRetireItemTypes.Clock, (string?)clockItem!["itemType"]);
        Assert.Equal("paused", (string?)clockItem["state"]);

        var orderType = (string)items.Single(i => (string?)i["itemId"] == wo.ToString())["itemType"]!;
        var refused = await R2Pm.RetireAsync(c.Admin, pm, decisions: [R2Pm.Decision(orderType, wo, PmRetireDecisions.Convert)]);
        var body = await refused.Content.ReadAsStringAsync();
        Assert.True(refused.StatusCode == HttpStatusCode.Conflict && body.Contains(clock.ToString(), StringComparison.OrdinalIgnoreCase), $"retire without a decision for the paused clock: {(int)refused.StatusCode} {body}");
        Assert.Equal(0L, await fx.CountAsync(c.Org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @p", ("a", SchedulingEvents.PmRetired), ("p", pm)));

        await R1b.OkAsync(await R2Pm.RetireAsync(c.Admin, pm, "Pump replaced by a sealed unit", [
            R2Pm.Decision(orderType, wo, PmRetireDecisions.Convert), R2Pm.Decision(PmRetireItemTypes.Clock, clock, PmRetireDecisions.Keep)]), "retire with every decision");
    }

    // ============================================================================ R1X_D: instance pause and resume refuse work-order clocks

    [Fact] // R1X_D: POST /clocks/instances/{clockId}/pause and /resume on a work-order clock answer 404 with the unknown-id body of that route; the clock is not paused; control: the work-order route pauses it, and the instance resume still refuses it
    public async Task R1X_D_GivenWorkOrderClock_WhenInstancePauseOrResume_Then404UnknownBody()
    {
        var x = await CtxAsync(fx, "r1x-d", Utc(2027, 3, 1, 16, 1));
        var t = R1b.Id(await TemplateAsync(x.AdminA, Version(30, pauseAllowed: true)));
        var wo = await OrderAsync(fx, x);
        var clock = R1b.Id(await StartOkAsync(x.AdminA, wo, t, Utc(2027, 3, 1, 16)));
        Now = Utc(2027, 3, 11, 16);

        var unknownPause = Bare(await R9Calc.RefusedAsync(await SubjectPauseAsync(x.AdminA, Guid.CreateVersion7(), "Appliance mothballed"), 404, null, null, "instance pause, unknown id"));
        var pause = Bare(await R9Calc.RefusedAsync(await SubjectPauseAsync(x.AdminA, clock, "Appliance mothballed"), 404, null, null, "instance pause of a work-order clock"));
        Assert.Equal(unknownPause, pause);
        Assert.Contains("urn:wrenchwell:problem:not-found", pause, StringComparison.Ordinal);
        Assert.NotEqual("paused", (string?)(await DeadlineAsync(x.AdminA, wo, clock))["status"]);
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_clock_pause WHERE clock_id = @c", ("c", clock)));

        await R9Calc.OkAsync(await PauseAsync(x.AdminA, wo, clock, "Appliance mothballed"), "control: the work-order route pauses the clock");
        Now = Utc(2027, 3, 12, 16);
        var unknownResume = Bare(await R9Calc.RefusedAsync(await SubjectPauseAsync(x.AdminA, Guid.CreateVersion7(), "Back in service", "resume"), 404, null, null, "instance resume, unknown id"));
        var resume = Bare(await R9Calc.RefusedAsync(await SubjectPauseAsync(x.AdminA, clock, "Back in service", "resume"), 404, null, null, "instance resume of a work-order clock"));
        Assert.Equal(unknownResume, resume);
        Assert.Equal("paused", (string?)(await DeadlineAsync(x.AdminA, wo, clock))["status"]);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_clock_pause WHERE clock_id = @c AND resumed_at IS NULL", ("c", clock)));
    }

    // ============================================================================ regression guard: audit chain order through commit

    private static async Task<AuditRef> WriteAuditAsync(IServiceProvider sp, Guid actor, Guid entity)
    {
        var a = sp.GetRequiredService<ActorContext>();
        a.ActorId = actor;
        a.ActorKind = ActorKind.User;
        a.ActorName = "Ada Admin";
        a.Source = "api";
        return await sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry("workorders.workorder.completed", "work_order", entity, null, new { qa = "chain order" }, null, null));
    }

    [Fact] // regression guard (green now): while one transaction that wrote an audit row is open, a second writer of the same organization waits for it (the chain head is locked through commit), so the later commit always has the higher seq and the starter cursor cannot skip a row
    public async Task R1X_Guard_GivenTwoConcurrentAuditWriters_WhenFirstHoldsItsTransaction_ThenSecondWaitsAndSeqFollowsCommitOrder()
    {
        var x = await CtxAsync(fx, "r1x-chain", Utc(2027, 4, 10));
        var uow = JobServices.GetRequiredService<IUnitOfWork>();
        var (first, second) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var wrote = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var one = Task.Run(() => uow.RunAsync(x.Org, async sp =>
        {
            var r = await WriteAuditAsync(sp, x.AdminAId, first);
            wrote.SetResult();
            await release.Task;
            return r;
        }));
        await wrote.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var two = Task.Run(() => uow.RunAsync(x.Org, sp => WriteAuditAsync(sp, x.AdminAId, second)));
        var finishedEarly = await Task.WhenAny(two, Task.Delay(TimeSpan.FromSeconds(2))) == two;
        release.SetResult();
        await Task.WhenAll(one, two).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(finishedEarly, "the second audit writer waited for the first transaction (chain head locked through commit)");
        var seq1 = await fx.CountAsync(x.Org, "SELECT max(seq) FROM audit.audit_event WHERE entity_id = @e", ("e", first));
        var seq2 = await fx.CountAsync(x.Org, "SELECT max(seq) FROM audit.audit_event WHERE entity_id = @e", ("e", second));
        Assert.True(seq1 > 0 && seq2 > seq1, $"seq follows commit order ({seq1} then {seq2})");
    }
}
