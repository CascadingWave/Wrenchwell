using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Lock;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 review fix cluster L item 5 (QA29, red first; head 0f57d467): work\fixitems_r5b.txt item 5 (LOW residual). ReviewTaskService.ViewsAsync
/// reads the title of a pack_record subject (recordLabel, R5b O-1) for every task the caller may see in the queue; the queue filter only drops
/// hidden TYPES, so a queue reader who cannot view the record at its site still reads the record's title. QA contract (each lives here once; the
/// Developer honours it or raises it):
/// L5a. (red) Aud (reviews.view + audit.view at Plant 1 - a whole-site queue reader - and no pack_records.view; set-up premise: GET of the
///      lockout record is not 200) reads GET /reviews/tasks?state=open and GET /reviews/tasks/{id}: the removal review task, when listed or
///      answered, carries recordLabel null and the record's title appears nowhere in either body. (Whether the task itself stays listed is
///      the Developer's choice and not asserted.)
/// L5b. (guard, sibling) Avi (the same verbs plus pack_records.view, work_orders.view, documents.view at Plant 1; reads the record) gets
///      recordLabel = the record's title on both reads.
/// L5c. (guard, cross-org) Bravo's administrator: the task is not on the queue and its detail is the unknown-id 404; the title never appears.
/// Synthetic data only; R12Lock world with the removal-by-other exception (Plant 1 = x.South), fixed instants (Mar8).
/// </summary>
public sealed class RFL5RecordLabelVisibilityTests(TestDatabase fx)
{
    private sealed record Job(W W, Guid Rec, Guid Task, string Title);

    private async Task<Job> JobAsync(string key)
    {
        var w = await WorldAsync(fx, key, exceptionDefined: true);
        var wo = await PinnedOrderAsync(fx, w);
        Now = Mar8(7, 10);
        var rec = await OpenAsync(w.Ana.Client, wo);
        Now = Mar8(7, 12);
        var l118 = await AppliedAsync(w.Ana.Client, rec, "L-118");
        Now = Mar8(16, 40);
        await R9Calc.OkAsync(await RemoveByOtherAsync(w.Dev.Client, rec, l118, FactsBody(Mar8(16, 20))), "Dev removes L-118 by another person");
        var task = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<Guid>(c, """
            SELECT t.id FROM app.review_task t JOIN app.review_task_template tt ON tt.org_id = t.org_id AND tt.id = t.template_id
            WHERE tt.code = @c AND t.subject_kind = 'pack_record' AND t.subject_id = @r
            """, ("c", RemovedByOtherReview), ("r", rec)));
        var title = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c, "SELECT title FROM app.pack_record WHERE id = @r", ("r", rec)));
        Assert.StartsWith("Lockout record ", title, StringComparison.Ordinal); // set-up truth
        return new Job(w, rec, task, title);
    }

    private static string Queue => $"{R12Lock.V1}/reviews/tasks?state=open";

    private static string TaskPath(Guid t) => $"{R12Lock.V1}/reviews/tasks/{t}";

    // ================================================================================= L5a (red)

    [Fact] // L5a (red): Aud (whole-site queue reader at Plant 1, no pack_records.view) - the task carries no recordLabel and the title is in neither body (today the title is the label)
    public async Task L5_GivenQueueReaderWithoutRecordView_WhenReadingTask_ThenNoTitle()
    {
        var j = await JobAsync("rfl5a");
        var aud = await R4P.PersonAsync(fx, j.W.X, "Aud", [j.W.Site], "reviews.view", "audit.view");
        Assert.NotEqual(HttpStatusCode.OK, (await GetAsync(aud.Client, j.Rec)).StatusCode); // set-up premise: Aud cannot read the record

        var queue = await aud.Client.GetAsync(Queue);
        var queueText = await BodyAsync(queue);
        Assert.True(queue.StatusCode == HttpStatusCode.OK, $"Aud's queue: {(int)queue.StatusCode} {queueText}");
        var row = R9Calc.Items(System.Text.Json.Nodes.JsonNode.Parse(queueText)).SingleOrDefault(i => R9Calc.Id(i) == j.Task);
        if (row is not null) Assert.Null(R9Calc.S(row, "recordLabel"));
        Assert.DoesNotContain(j.Title, queueText, StringComparison.Ordinal);

        var detail = await aud.Client.GetAsync(TaskPath(j.Task));
        var detailText = await BodyAsync(detail);
        Assert.DoesNotContain(j.Title, detailText, StringComparison.Ordinal);
    }

    // ================================================================================= L5b sibling (guard)

    [Fact] // L5b (guard): Avi (the same queue verbs plus the record's view at Plant 1) reads recordLabel = the title on the queue and the detail
    public async Task L5_Sibling_GivenQueueReaderWithRecordView_WhenReadingTask_ThenTitleIsLabel()
    {
        var j = await JobAsync("rfl5s");
        var avi = await R4P.PersonAsync(fx, j.W.X, "Avi", [j.W.Site], "reviews.view", "audit.view", "pack_records.view", "work_orders.view", "documents.view");
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(avi.Client, j.Rec)).StatusCode); // set-up premise: Avi reads the record
        var row = R9Calc.Items(await R9Calc.OkAsync(await avi.Client.GetAsync(Queue), "Avi's queue")).SingleOrDefault(i => R9Calc.Id(i) == j.Task);
        Assert.True(row is not null, "the removal review task is on Avi's queue");
        Assert.Equal(j.Title, R9Calc.S(row, "recordLabel"));
        Assert.Equal(j.Title, R9Calc.S(await R9Calc.OkAsync(await avi.Client.GetAsync(TaskPath(j.Task)), "Avi reads the task"), "recordLabel"));
    }

    // ================================================================================= L5c cross-org (guard)

    [Fact] // L5c (guard, cross-org): Bravo's administrator - not on the queue, the detail the unknown-id 404, no title
    public async Task L5_CrossOrg_GivenBravoAdministrator_WhenReadingQueue_ThenNoTaskAndNoTitle()
    {
        var j = await JobAsync("rfl5x");
        var bravo = await BravoAsync(fx, "rfl5x");
        var queue = await BodyAsync(await bravo.AdminA.GetAsync(Queue));
        Assert.DoesNotContain(j.Task.ToString(), queue, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(j.Title, queue, StringComparison.Ordinal);
        var unknown = await NotFoundAsync(await bravo.AdminA.GetAsync(TaskPath(Guid.CreateVersion7())), "Bravo: unknown task");
        Assert.Equal(unknown, await NotFoundAsync(await bravo.AdminA.GetAsync(TaskPath(j.Task)), "Bravo: Alpha's task"));
    }
}
