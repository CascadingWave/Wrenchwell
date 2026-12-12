using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run2;
using Wrenchwell.Tests.Integration.Run4;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run9;

/// <summary>
/// Run 9 R1b (QA, red first): review tasks with a due clock, PEN-10 (AC1 to AC8), new area reviews (view, create, approve, administer; grants
/// Administrator all, Supervisor view create approve, Auditor view, Technician none). Routes (brief + K509): POST|GET /reviews/templates,
/// POST /reviews/templates/{id}/retire, POST|GET /reviews/tasks, GET /reviews/tasks/{id}, POST /reviews/tasks/{id}/claim|complete|cancel|extensions.
/// Mutable-clock host (R9Clk K1) with the entry's 2027 dates. Synthetic data.
/// QA readings (stated):
/// V1. Template body {code, name, assigneeRoleId, clockTemplateCode, subjectKinds[], batchAllowed, signatureRequired, justificationMinLength,
///     createOnEventCode}; task body {templateId, siteId, subjectKind, subjectId, batchRef, batchItems[]}; complete {outcome}; cancel {reason};
///     extension {newDueLocalDate, reason} answers the extension (id, status); it is decided by another person with reviews.administer through
///     POST /reviews/tasks/{id}/extensions/{extId}/decide {approve, reason} (the clock extension shape).
/// V2. The task view carries id, state, late (bool), clockId, dueLocalDate, subjectKind, subjectId, batchRef, batchItems, claimedBy, outcome.
/// V3. "Holders of the role are notified" = an app.notification row for the reviewer whose subject_record_id is the task.
/// V4. The record "batch-2027-0042" of AC1 is a location at South (a subject kind the clock subject list already has); the reviewer role is a
///     custom role "Quality reviewer" holding reviews.view and reviews.approve.
/// </summary>
public sealed class ReviewTaskTests(TestDatabase fx)
{
    private const string Invalid = "rvw_invalid_transition";

    private sealed record Q(R9Calc.Ctx X, Guid Role, (Guid Id, ApiClient Client) Reviewer, (Guid Id, ApiClient Client) Supervisor, Guid Template, string ClockCode, Guid Subject);

    private static async Task<Q> QueueAsync(TestDatabase fx, string key, DateTimeOffset at, bool batchAllowed = false, string? createOnEvent = null, string[]? kinds = null)
    {
        var x = await CtxAsync(fx, key, at);
        var role = await CustodyQa.CustomRoleAsync(x.AdminA, "Quality reviewer", "reviews.view", "reviews.approve");
        var reviewer = await RoleUserAsync(fx, x, role, "reviewer", x.South);
        var supervisor = await UserAsync(fx, x, BaselineRoles.Supervisor, "super", x.South);
        var clockCode = Code();
        await TemplateAsync(x.AdminA, Version(3, extensionMaxCount: 3, extensionCapDays: 2), code: clockCode);
        var tpl = await R9Calc.OkAsync(await x.AdminA.PostAsync(ReviewTemplates, TemplateBody(clockCode, role, batchAllowed, createOnEvent, kinds)), "create review template");
        var subject = await fx.LocationAsync(x.Org, x.South, "Batch record bay " + Hex(4));
        return new Q(x, role, reviewer, supervisor, R9Calc.Id(tpl), clockCode, subject);
    }

    private static Dictionary<string, object?> TemplateBody(string clockCode, Guid role, bool batchAllowed = false, string? createOnEvent = null, string[]? kinds = null, bool signature = false) => new()
    {
        ["code"] = Code(), ["name"] = "Batch review " + Hex(4), ["assigneeRoleId"] = role, ["clockTemplateCode"] = clockCode, ["subjectKinds"] = kinds ?? ["location"],
        ["batchAllowed"] = batchAllowed, ["signatureRequired"] = signature, ["justificationMinLength"] = 10, ["createOnEventCode"] = createOnEvent,
    };

    private static Dictionary<string, object?> TaskBody(Q q, Guid? subject = null, string? batchRef = null, string[]? items = null) => new()
    {
        ["templateId"] = q.Template, ["siteId"] = q.X.South, ["subjectKind"] = "location", ["subjectId"] = subject, ["batchRef"] = batchRef, ["batchItems"] = items,
    };

    private static async Task<JsonObject> CreateTaskAsync(ApiClient c, Q q, Guid? subject = null) =>
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(c, ReviewTasks, TaskBody(q, subject ?? q.Subject)), "create review task");

    private static Task<HttpResponseMessage> CompleteAsync(ApiClient c, Guid task, string outcome = "accepted") =>
        R9Calc.OpPostAsync(c, $"{ReviewTasks}/{task}/complete", new { outcome });

    private static Task<HttpResponseMessage> CancelAsync(ApiClient c, Guid task, string? reason) =>
        R9Calc.OpPostAsync(c, $"{ReviewTasks}/{task}/cancel", new Dictionary<string, object?> { ["reason"] = reason });

    private static Task<HttpResponseMessage> ExtendAsync(ApiClient c, Guid task, DateOnly to, string? reason) =>
        R9Calc.OpPostAsync(c, $"{ReviewTasks}/{task}/extensions", new Dictionary<string, object?> { ["newDueLocalDate"] = Day(to), ["reason"] = reason });

    private static Task<HttpResponseMessage> DecideAsync(ApiClient c, Guid task, Guid ext, bool approve = true) =>
        R9Calc.OpPostAsync(c, $"{ReviewTasks}/{task}/extensions/{ext}/decide", new Dictionary<string, object?> { ["approve"] = approve, ["reason"] = "Lab confirmed the delay" });

    private static Task<JsonObject[]> ListAsync(ApiClient c, string state) => R9Calc.ListAsync(c, $"{ReviewTasks}?state={state}");

    // ============================================================================ AC1: a task per record with a due clock

    [Fact] // PEN-10-AC1 (source acceptance): a supervisor creates a task for the record on 2027-03-01: open in the role queue with a 3-day clock due 2027-03-04 (subject kind review_task), reviews.task.created audited, the role holder at the site notified
    public async Task PEN10_AC1_GivenReviewTemplate_WhenSupervisorCreatesTask_ThenOpenWithClockAndNotified()
    {
        var q = await QueueAsync(fx, "rv-ac1", Utc(2027, 3, 1));
        var task = await CreateTaskAsync(q.Supervisor.Client, q);
        var id = R9Calc.Id(task);
        Assert.Equal(ReviewTaskStates.Open, R9Calc.S(task, "state"));
        var clockId = R9Calc.G(task, "clockId")!.Value;
        var clock = await InstanceAsync(q.X.AdminA, clockId);
        Assert.Equal(ClockSubjectKinds.ReviewTask, R9Calc.S(clock, "subjectKind"));
        Assert.Equal(id, R9Calc.G(clock, "subjectId"));
        Assert.Equal(D(2027, 3, 4), LocalDate(clock["dueLocalDate"]));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, q.X.Org, ReviewEvents.TaskCreated, id));
        Assert.Contains(await ListAsync(q.Reviewer.Client, "open"), t => R9Calc.G(t, "id") == id);
        Assert.True(await fx.CountAsync(q.X.Org, "SELECT count(*) FROM app.notification WHERE recipient_user_id = @u AND subject_record_id = @t", ("u", q.Reviewer.Id), ("t", id)) >= 1,
            "the role holder at the site is notified");
    }

    [Fact] // PEN-10 Deferred: a template with signature_required true is refused at save 422 "Signed review tasks need the record signature service" until R2
    public async Task PEN10_GivenSignatureRequiredTemplate_WhenSaved_Then422UntilR2()
    {
        var q = await QueueAsync(fx, "rv-sig", Utc(2027, 3, 1));
        await R9Calc.RefusedAsync(await q.X.AdminA.PostAsync(ReviewTemplates, TemplateBody(q.ClockCode, q.Role, signature: true)), 422, null,
            "Signed review tasks need the record signature service", "signature_required template");
    }

    [Fact] // PEN-10 Design (grants): Technician has no reviews permission (403), an Auditor reads the list (200) and sees the task, the Supervisor creates
    public async Task PEN10_GivenBaselineRoles_WhenUsingReviews_ThenGrantsAsDesigned()
    {
        var q = await QueueAsync(fx, "rv-grants", Utc(2027, 3, 1));
        var id = R9Calc.Id(await CreateTaskAsync(q.Supervisor.Client, q));
        Assert.Equal(HttpStatusCode.Forbidden, (await q.X.SouthTech.GetAsync(ReviewTasks)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await R9Calc.OpPostAsync(q.X.SouthTech, ReviewTasks, TaskBody(q, q.Subject))).StatusCode);
        var (_, auditor) = await UserAsync(fx, q.X, BaselineRoles.Auditor, "aud");
        Assert.Contains(await ListAsync(auditor, "open"), t => R9Calc.G(t, "id") == id);
        Assert.Equal(HttpStatusCode.Forbidden, (await CancelAsync(auditor, id, "Auditor cannot cancel")).StatusCode);
    }

    // ============================================================================ AC2: open, late, done

    [Fact] // PEN-10-AC2: A (due 03-04, open), B (due 02-25, open), C (done 02-20): on 2027-03-02 open lists A and B, late lists B only, done lists C
    public async Task PEN10_AC2_GivenOpenLateAndDoneTasks_WhenListed_ThenTabsFilterByState()
    {
        var q = await QueueAsync(fx, "rv-ac2", Utc(2027, 2, 17));
        var c = R9Calc.Id(await CreateTaskAsync(q.Supervisor.Client, q, await fx.LocationAsync(q.X.Org, q.X.South, "Record C " + Hex(4))));
        Now = Utc(2027, 2, 20);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(q.Reviewer.Client, $"{ReviewTasks}/{c}/claim", new { }), "claim C");
        await R9Calc.OkAsync(await CompleteAsync(q.Reviewer.Client, c), "complete C");
        Now = Utc(2027, 2, 22);
        var b = R9Calc.Id(await CreateTaskAsync(q.Supervisor.Client, q, await fx.LocationAsync(q.X.Org, q.X.South, "Record B " + Hex(4))));
        Now = Utc(2027, 3, 1);
        var a = R9Calc.Id(await CreateTaskAsync(q.Supervisor.Client, q, await fx.LocationAsync(q.X.Org, q.X.South, "Record A " + Hex(4))));
        Now = Utc(2027, 3, 2);

        var open = (await ListAsync(q.Reviewer.Client, "open")).Select(t => R9Calc.G(t, "id")).ToHashSet();
        var late = (await ListAsync(q.Reviewer.Client, "late")).Select(t => R9Calc.G(t, "id")).ToHashSet();
        var done = (await ListAsync(q.Reviewer.Client, "done")).Select(t => R9Calc.G(t, "id")).ToHashSet();
        Assert.Equal(new HashSet<Guid?> { a, b }, open);
        Assert.Equal(new HashSet<Guid?> { b }, late);
        Assert.Equal(new HashSet<Guid?> { c }, done);
        Assert.Equal(true, (bool?)(await ListAsync(q.Reviewer.Client, "late")).Single()["late"]);
    }

    [Fact] // PEN-10-AC2 negative path: an unknown state filter is refused 422 (never treated as "all")
    public async Task PEN10_AC2_GivenUnknownState_WhenListed_Then422()
    {
        var q = await QueueAsync(fx, "rv-ac2n", Utc(2027, 3, 1));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await q.Reviewer.Client.GetAsync($"{ReviewTasks}?state=everything")).StatusCode);
    }

    // ============================================================================ AC3: extension

    [Fact] // PEN-10-AC3: extension cap 2 days: no reason 422 "A reason is required"; "Awaiting lab result" to 2027-03-06 accepted when another administrator approves; 2027-03-09 refused 422 "The new due date is more than 2 days past the original"; self-approval 403
    public async Task PEN10_AC3_GivenTaskWithTwoDayCap_WhenExtended_ThenReasonCapAndAnotherPerson()
    {
        var q = await QueueAsync(fx, "rv-ac3", Utc(2027, 3, 1));
        var task = R9Calc.Id(await CreateTaskAsync(q.Supervisor.Client, q));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(q.Reviewer.Client, $"{ReviewTasks}/{task}/claim", new { }), "claim");
        Now = Utc(2027, 3, 2);

        await R9Calc.RefusedAsync(await ExtendAsync(q.Reviewer.Client, task, D(2027, 3, 6), null), 422, null, "A reason is required", "no reason");
        var ext = R9Calc.Id(await R9Calc.OkAsync(await ExtendAsync(q.Reviewer.Client, task, D(2027, 3, 6), "Awaiting lab result"), "request to 03-06"));
        await R9Calc.OkAsync(await DecideAsync(q.X.AdminB, task, ext), "another administrator approves");
        var clockId = R9Calc.G(await R9Calc.OkAsync(await q.X.AdminA.GetAsync($"{ReviewTasks}/{task}"), "GET task"), "clockId")!.Value;
        Assert.Equal(D(2027, 3, 6), LocalDate((await InstanceAsync(q.X.AdminA, clockId))["dueLocalDate"]));

        await R9Calc.RefusedAsync(await ExtendAsync(q.Reviewer.Client, task, D(2027, 3, 9), "Lab result delayed again"), 422, null, "The new due date is more than 2 days past the original", "past the cap");

        var own = R9Calc.Id(await R9Calc.OkAsync(await ExtendAsync(q.X.AdminA, task, D(2027, 3, 5), "Administrator asks for one more day"), "admin requests"));
        await R9Calc.RefusedAsync(await DecideAsync(q.X.AdminA, task, own), 403, null, null, "self-approval");
        Assert.Equal(D(2027, 3, 6), LocalDate((await InstanceAsync(q.X.AdminA, clockId))["dueLocalDate"]));
    }

    // ============================================================================ AC4: per record or per batch

    [Fact] // PEN-10-AC4: with batch_allowed a task with batch_ref "lot-77" and 12 items is stored with 12 items and one clock; both a record id and a batch_ref is refused 422 "Give a record or a batch, not both"
    public async Task PEN10_AC4_GivenBatchTemplate_WhenBatchOrBoth_ThenStoredOrRefused()
    {
        var q = await QueueAsync(fx, "rv-ac4", Utc(2027, 3, 1), batchAllowed: true);
        var items = Enumerable.Range(1, 12).Select(i => $"rec-{i:00}").ToArray();
        var task = await R9Calc.OkAsync(await R9Calc.OpPostAsync(q.Supervisor.Client, ReviewTasks, TaskBody(q, null, "lot-77", items)), "batch task");
        Assert.Equal("lot-77", R9Calc.S(task, "batchRef"));
        Assert.Equal(12, task["batchItems"]!.AsArray().Count);
        Assert.Equal(1L, await fx.CountAsync(q.X.Org, "SELECT count(*) FROM app.work_order_clock WHERE subject_kind = 'review_task' AND subject_id = @t", ("t", R9Calc.Id(task))));

        var before = await fx.CountAsync(q.X.Org, "SELECT count(*) FROM app.review_task");
        await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(q.Supervisor.Client, ReviewTasks, TaskBody(q, q.Subject, "lot-78", items)), 422, null, "Give a record or a batch, not both", "both");
        Assert.Equal(before, await fx.CountAsync(q.X.Org, "SELECT count(*) FROM app.review_task"));
    }

    [Fact] // PEN-10-AC4 negative path: a batch on a template without batch_allowed, and neither record nor batch, are refused 422
    public async Task PEN10_AC4_GivenNoBatchTemplate_WhenBatchOrNeither_Then422()
    {
        var q = await QueueAsync(fx, "rv-ac4n", Utc(2027, 3, 1));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await R9Calc.OpPostAsync(q.Supervisor.Client, ReviewTasks, TaskBody(q, null, "lot-77", ["rec-01"]))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await R9Calc.OpPostAsync(q.Supervisor.Client, ReviewTasks, TaskBody(q))).StatusCode);
    }

    // ============================================================================ AC5: event-created tasks are idempotent

    [Fact] // PEN-10-AC5: create_on_event_code work_order_completed and WO-5 completed: two Worker instances on the same event make exactly one open task for WO-5 and one reviews.task.created
    public async Task PEN10_AC5_GivenEventTemplate_WhenTwoWorkersProcessEvent_ThenOneTask()
    {
        var q = await QueueAsync(fx, "rv-ac5", Utc(2027, 3, 1, 15), createOnEvent: "work_order_completed", kinds: ["work_order"]);
        var wo = await OrderAsync(fx, q.X);
        await StarterAsync(q.X.Org, Utc(2027, 3, 1, 15, 30));
        Now = Utc(2027, 3, 1, 16, 5);
        await ClockEventStarterTests.EventAsync(q.X.Org, q.X.AdminAId, "workorders.workorder.completed", "work_order", wo, new { occurred_at = Utc(2027, 3, 1, 16) }, q.X.South);
        await StarterAsync(q.X.Org, Utc(2027, 3, 1, 16, 10), times: 2);
        await ResetCursorAsync(fx, q.X.Org);
        await StarterAsync(q.X.Org, Utc(2027, 3, 1, 16, 20));

        var tasks = await fx.AsAppAsync(q.X.Org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.review_task WHERE subject_kind = 'work_order' AND subject_id = @w AND state = 'open'", ("w", wo)));
        var task = Guid.Parse(Assert.Single(tasks));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, q.X.Org, ReviewEvents.TaskCreated, task));
    }

    // ============================================================================ AC6: tenant, site and role isolation

    [Fact] // PEN-10-AC6: B's administrator, an A user holding the role only at North (Main Plant) and an A supervisor at South without the role get 404 and no list row; the South reviewer sees and claims it (negative control)
    public async Task PEN10_AC6_GivenStrangersAndNonHolders_WhenOpeningTask_Then404AndReviewerClaims()
    {
        var q = await QueueAsync(fx, "rv-ac6a", Utc(2027, 3, 1));
        var task = R9Calc.Id(await CreateTaskAsync(q.X.AdminA, q));
        var b = await CtxAsync(fx, "rv-ac6b", Utc(2027, 3, 1));
        var north = await RoleUserAsync(fx, q.X, q.Role, "northrev", q.X.Main);
        var unknownBody = await Run5.Inv.NotFoundBodyAsync(await q.X.AdminA.GetAsync($"{ReviewTasks}/{Guid.CreateVersion7()}"), "unknown task");
        Assert.Contains("urn:wrenchwell:problem:not-found", unknownBody, StringComparison.Ordinal);

        foreach (var (who, c) in new[] { ("org B admin", b.AdminA), ("role at North only", north.Client), ("South supervisor without the role", q.Supervisor.Client) })
        {
            var unknown = await Run5.Inv.NotFoundBodyAsync(await c.GetAsync($"{ReviewTasks}/{Guid.CreateVersion7()}"), $"{who}: unknown id");
            Assert.Equal(unknown, await Run5.Inv.NotFoundBodyAsync(await c.GetAsync($"{ReviewTasks}/{task}"), $"{who}: the task"));
            Assert.DoesNotContain(await ListAsync(c, "open"), t => R9Calc.G(t, "id") == task);
            Assert.True((await R9Calc.OpPostAsync(c, $"{ReviewTasks}/{task}/claim", new { })).StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden, $"{who}: claim refused");
        }

        await R9Calc.OkAsync(await R9Calc.OpPostAsync(q.Reviewer.Client, $"{ReviewTasks}/{task}/claim", new { }), "the South reviewer claims");
        Assert.Equal(q.Reviewer.Id, R9Calc.G(await R9Calc.OkAsync(await q.Reviewer.Client.GetAsync($"{ReviewTasks}/{task}"), "reviewer reads"), "claimedBy"));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, q.X.Org, ReviewEvents.TaskClaimed, task));
    }

    // ============================================================================ AC7: audit in the same transaction

    [Fact] // PEN-10-AC7: completing writes reviews.task.completed with the outcome and satisfies the clock in the same transaction; with a forced audit failure the task stays open and the clock running
    public async Task PEN10_AC7_GivenComplete_WhenAuditFails_ThenTaskStaysOpen()
    {
        var q = await QueueAsync(fx, "rv-ac7", Utc(2027, 3, 1));
        var created = await CreateTaskAsync(q.Supervisor.Client, q);
        var task = R9Calc.Id(created);
        var clock = R9Calc.G(created, "clockId")!.Value;
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(q.Reviewer.Client, $"{ReviewTasks}/{task}/claim", new { }), "claim");

        var res = await R9Calc.WithAuditRefusedAsync(fx, q.X.Org, ReviewEvents.TaskCompleted, () => CompleteAsync(q.Reviewer.Client, task));
        Assert.False(res.IsSuccessStatusCode, $"the completion fails with its audit row: {(int)res.StatusCode}");
        Assert.Equal(["open"], await fx.AsAppAsync(q.X.Org, c => Sql.RowsAsync(c, "SELECT state FROM app.review_task WHERE id = @t", ("t", task))));
        Assert.Equal("running", (string?)(await ClockRowAsync(fx, q.X.Org, clock))["deadline_status"]);

        await R9Calc.OkAsync(await CompleteAsync(q.Reviewer.Client, task, "accepted"), "complete");
        Assert.Contains("accepted", await fx.AsAppAsync(q.X.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(string_agg(new_value::text, ' '), '') FROM audit.audit_event WHERE action = @a AND entity_id = @t", ("a", ReviewEvents.TaskCompleted), ("t", task))), StringComparison.Ordinal);
        Assert.Equal("satisfied", (string?)(await ClockRowAsync(fx, q.X.Org, clock))["deadline_status"]);
        Assert.Equal([q.Reviewer.Id.ToString()], await fx.AsAppAsync(q.X.Org, c => Sql.RowsAsync(c, "SELECT completed_by::text FROM app.review_task WHERE id = @t", ("t", task))));
    }

    // ============================================================================ AC8: cancel

    [Fact] // PEN-10-AC8: cancel without a reason 422 "A reason is required"; with a reason it succeeds, closes the clock and audits reviews.task.cancelled; cancelling a done task is refused 409 rvw_invalid_transition
    public async Task PEN10_AC8_GivenOpenAndDoneTasks_WhenCancelled_ThenReasonNeededAndDoneRefused()
    {
        var q = await QueueAsync(fx, "rv-ac8", Utc(2027, 3, 1));
        var open = await CreateTaskAsync(q.Supervisor.Client, q);
        var openId = R9Calc.Id(open);
        var done = R9Calc.Id(await CreateTaskAsync(q.Supervisor.Client, q, await fx.LocationAsync(q.X.Org, q.X.South, "Record D " + Hex(4))));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(q.Reviewer.Client, $"{ReviewTasks}/{done}/claim", new { }), "claim");
        await R9Calc.OkAsync(await CompleteAsync(q.Reviewer.Client, done), "complete");

        await R9Calc.RefusedAsync(await CancelAsync(q.X.AdminA, openId, null), 422, null, "A reason is required", "no reason");
        await R9Calc.OkAsync(await CancelAsync(q.X.AdminA, openId, "Batch withdrawn by the customer"), "cancel with a reason");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, q.X.Org, ReviewEvents.TaskCancelled, openId));
        Assert.Equal("closed", (string?)(await ClockRowAsync(fx, q.X.Org, R9Calc.G(open, "clockId")!.Value))["deadline_status"]);
        await R9Calc.RefusedAsync(await CancelAsync(q.X.AdminA, done, "Too late to cancel this one"), 409, Invalid, null, "cancel a done task");
        Assert.Equal(HttpStatusCode.Forbidden, (await CancelAsync(q.Supervisor.Client, done, "Supervisor cannot cancel")).StatusCode); // reviews.administer only
    }

    [Fact] // K509: retiring a review template audits reviews.template.retired; a retired template creates no task (422)
    public async Task PEN10_GivenRetiredTemplate_WhenTaskCreated_Then422()
    {
        var q = await QueueAsync(fx, "rv-retire", Utc(2027, 3, 1));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(q.X.AdminA, $"{ReviewTemplates}/{q.Template}/retire", new { reason = "Replaced by the 2027 procedure" }), "retire");
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, q.X.Org, ReviewEvents.TemplateRetired, q.Template));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await R9Calc.OpPostAsync(q.Supervisor.Client, ReviewTasks, TaskBody(q, q.Subject))).StatusCode);
    }
}
