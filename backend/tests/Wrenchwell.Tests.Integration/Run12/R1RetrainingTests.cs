using System.Net;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Proc;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1d, retraining triggers (SAF-21; Addendum S9; F511, F520), red first, on the SHIPPED energy control pack. The approval of a revision
/// creates, in its own transaction, one open retraining task per person holding a qualification scoped to the procedure (authorized or affected,
/// any revision), due on the approval date plus the kind's retraining.due_days (pack data); a waiver with a written reason by a documents.approve
/// holder creates none; other triggers are entered by a pack_records.create holder; completing a task writes the training record (the scoped
/// qualification) and clears the retraining flag; a task is cancelled with a reason. Contract: R12ProcSupport.cs P3, P6. Fixed dates: revision 3
/// approved 2027-04-12 (due 2027-05-12).
/// </summary>
public sealed class R1RetrainingTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Feb15 = R5.Chi(2027, 2, 15, 9);

    private sealed record Train(Lib L, Guid Doc, R2Pack.Person Ana, R2Pack.Person Tom, R2Pack.Person Eva, Guid Header3);

    /// <summary>Revisions 1 and 2 approved; Luis and Ana authorized, Tom affected (scoped to revision 2); revision 3 drafted 2027-04-10; Eva holds the training verbs.</summary>
    private async Task<Train> SetupAsync(string key)
    {
        var l = await LibAsync(fx, key, Feb15);
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15, Mar1);
        var ana = await R2Pack.BaselinePersonAsync(fx, l.X, BaselineRoles.Technician, "Ana", l.X.South);
        var tom = await R2Pack.BaselinePersonAsync(fx, l.X, BaselineRoles.Technician, "Tom", l.X.South);
        var eva = await R4P.PersonAsync(fx, l.X, "Eva", [l.X.South], "qualifications.view", "qualifications.create", "pack_records.view", "pack_records.create", "documents.view");
        await ScopedAsync(fx, l, l.Luis.Id, doc, 2, "authorized");
        await ScopedAsync(fx, l, ana.Id, doc, 2, "authorized");
        await ScopedAsync(fx, l, tom.Id, doc, 2, "affected");
        Now = Apr10;
        var (_, header3) = await DraftAsync(l, doc, "Added IP-3 air drop");
        Now = Apr12;
        return new Train(l, doc, ana, tom, eva, header3);
    }

    private Task<long> RetrainingFlagsAsync(Train t, int revision) =>
        fx.CountAsync(t.L.X.Org, "SELECT count(*) FROM app.qualification WHERE scope_kind = 'document' AND scope_ref_id = @d AND retraining_for_revision = @n", ("d", t.Doc), ("n", revision));

    // ============================================================================ AC1

    [Fact] // SAF-21-AC1 (source acceptance) / S9: Dana approves revision 3 on 2027-04-12 with no waiver: three open tasks (Luis, Ana, Tom) due 2027-05-12, three identity.retrainingtask.created, each qualification flagged retraining_for_revision 3
    public async Task SAF21_AC1_GivenThreeScopedHolders_WhenApproved_ThenThreeTasksDueAndFlagged()
    {
        var t = await SetupAsync("p21-ac1");
        await R9Calc.OkAsync(await ApproveAsync(fx, t.L.Dana.Client, t.Doc, 3), "Dana approves revision 3");
        Assert.Equal(3L, await TasksAsync(fx, t.L.X.Org, t.Header3));
        Assert.Equal(new[] { t.L.Luis.Id, t.Ana.Id, t.Tom.Id }.Select(g => g.ToString()).Order(StringComparer.Ordinal), await TaskUsersAsync(fx, t.L.X.Org, t.Header3));
        Assert.Equal(3L, await R9Calc.AuditAsync(fx, t.L.X.Org, TaskCreated));
        var api = await TasksApiAsync(t.Eva.Client, t.Doc);
        Assert.Equal(3, api.Count(x => (int?)x["revisionNo"] == 3));
        Assert.All(api, x => Assert.Equal("2027-05-12", R9Calc.S(x, "dueOn")));
        Assert.Equal(3L, await RetrainingFlagsAsync(t, 3));
    }

    // ============================================================================ AC2

    [Fact] // SAF-21-AC2 / S9: Dana approves with noRetraining "Typo fix in IP-2 location only": no task; the revision stores the reason and Dana; one assets.documentrevision.retraining_waived naming Dana
    public async Task SAF21_AC2_GivenWaiver_WhenApproved_ThenNoTasksAndWaiverRecorded()
    {
        var t = await SetupAsync("p21-ac2");
        await R9Calc.OkAsync(await ApproveAsync(fx, t.L.Dana.Client, t.Doc, 3, waiver: "Typo fix in IP-2 location only"), "approve with the waiver");
        Assert.Equal(0L, await TasksAsync(fx, t.L.X.Org, t.Header3));
        Assert.EndsWith("|Typo fix in IP-2 location only|" + t.L.Dana.Id, await RevRowAsync(fx, t.L.X.Org, t.Doc, 3), StringComparison.Ordinal);
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, t.L.X.Org, RetrainingWaived));
        Assert.Contains(t.L.Dana.Id.ToString(), await R4P.AuditTextAsync(fx, t.L.X.Org, RetrainingWaived), StringComparison.Ordinal);
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, t.L.X.Org, TaskCreated));
    }

    [Fact] // SAF-21-AC2 (negative): Luis (no documents.approve) approving with a waiver is 403; Dana's waiver of 4 characters ("Typo") is 422 retraining_reason_required; the revision stays draft and nothing is waived
    public async Task SAF21_AC2_GivenNoApproveRightOrShortReason_WhenWaived_Then403Or422()
    {
        var t = await SetupAsync("p21-ac2n");
        Assert.Equal(HttpStatusCode.Forbidden, (await ApproveAsync(fx, t.L.Luis.Client, t.Doc, 3, waiver: "Typo fix in IP-2 location only")).StatusCode);
        await R9Calc.RefusedAsync(await ApproveAsync(fx, t.L.Dana.Client, t.Doc, 3, waiver: "Typo"), 422, WaiverReasonRequired, null, "a 4-character waiver reason");
        Assert.StartsWith("draft|", await RevRowAsync(fx, t.L.X.Org, t.Doc, 3), StringComparison.Ordinal);
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, t.L.X.Org, RetrainingWaived));
    }

    // ============================================================================ AC3

    [Fact] // SAF-21-AC3: Eva (pack_records.create) posts tasks for Luis and Ana on 2027-05-02, trigger hazard_change, reason "New guard bypass hazard on press 3": two open tasks with the trigger and the reason, two identity.retrainingtask.created; a user without pack_records.create is 403; a 9-character reason is 422
    public async Task SAF21_AC3_GivenHazardChange_WhenManualTasks_ThenTwoTasksAnd403()
    {
        var t = await SetupAsync("p21-ac3");
        await R9Calc.OkAsync(await ApproveAsync(fx, t.L.Dana.Client, t.Doc, 3, waiver: "Typo fix in IP-2 location only"), "revision 3 (waived)");
        Now = May2;
        await R12Rec.CreatedAsync(await ManualTasksAsync(t.Eva.Client, t.Doc, [t.L.Luis.Id, t.Ana.Id], "hazard_change", "New guard bypass hazard on press 3"), "manual tasks");
        var api = await TasksApiAsync(t.Eva.Client, t.Doc);
        Assert.Equal(2, api.Count(x => R9Calc.S(x, "triggerKind") == "hazard_change" && R9Calc.S(x, "reason") == "New guard bypass hazard on press 3" && R9Calc.S(x, "state") == "open"));
        Assert.Equal(2L, await R9Calc.AuditAsync(fx, t.L.X.Org, TaskCreated));
        Assert.Equal(HttpStatusCode.Forbidden, (await ManualTasksAsync(t.L.Luis.Client, t.Doc, [t.Tom.Id], "hazard_change", "New guard bypass hazard on press 3")).StatusCode);
        await R9Calc.RefusedAsync(await ManualTasksAsync(t.Eva.Client, t.Doc, [t.Tom.Id], "hazard_change", "Too short"), 422, null, null, "a 9-character reason");
        await R9Calc.RefusedAsync(await ManualTasksAsync(t.Eva.Client, t.Doc, [t.Tom.Id], "weather", "New guard bypass hazard on press 3"), 422, null, null, "an unknown trigger");
        Assert.Equal(2L, await R9Calc.AuditAsync(fx, t.L.X.Org, TaskCreated));
    }

    // ============================================================================ AC4

    [Fact] // SAF-21-AC4: Eva completes Luis's task on 2027-04-20 (trained on 2027-04-20): a qualification scoped to the document, revision 3, authorized, trainer Eva, issued 2027-04-20; Luis's flag cleared; the task done; completing Ana's task for revision 2 is 422 training_revision_mismatch
    public async Task SAF21_AC4_GivenOpenTask_WhenCompleted_ThenTrainingRecordAndMismatchRefused()
    {
        var t = await SetupAsync("p21-ac4");
        await R9Calc.OkAsync(await ApproveAsync(fx, t.L.Dana.Client, t.Doc, 3), "revision 3");
        var tasks = await TasksApiAsync(t.Eva.Client, t.Doc);
        var luisTask = R9Calc.Id(tasks.Single(x => R9Calc.G(x, "userId") == t.L.Luis.Id));
        var anaTask = R9Calc.Id(tasks.Single(x => R9Calc.G(x, "userId") == t.Ana.Id));
        Now = Apr20;
        await R9Calc.RefusedAsync(await CompleteTaskAsync(t.Eva.Client, anaTask, t.Eva.Id, "2027-04-20", revision: 2), 422, TrainingMismatch, null, "Ana's task completed for revision 2");
        await R9Calc.OkAsync(await CompleteTaskAsync(t.Eva.Client, luisTask, t.Eva.Id, "2027-04-20"), "Eva completes Luis's task");

        var q = await fx.AsAppAsync(t.L.X.Org, c => Sql.RowsAsync(c, """
            SELECT scope_kind || '|' || scope_revision || '|' || role_code || '|' || coalesce(assessor_user_id::text, '') || '|' || issued_on::text
            FROM app.qualification WHERE user_id = @u AND scope_ref_id = @d AND scope_revision = 3
            """, ("u", t.L.Luis.Id), ("d", t.Doc)));
        Assert.Equal([$"document|3|authorized|{t.Eva.Id}|2027-04-20"], q);
        Assert.Equal(0L, await fx.CountAsync(t.L.X.Org, "SELECT count(*) FROM app.qualification WHERE user_id = @u AND scope_ref_id = @d AND retraining_for_revision IS NOT NULL",
            ("u", t.L.Luis.Id), ("d", t.Doc)));
        Assert.Equal("done", await fx.AsAppAsync(t.L.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.review_task WHERE id = @t", ("t", luisTask))));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, t.L.X.Org, TaskCompleted));
        Assert.Equal("open", await fx.AsAppAsync(t.L.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.review_task WHERE id = @t", ("t", anaTask))));
    }

    [Fact] // SAF-21 (cancel, spec 3.5): Eva cancels Tom's task with a reason (cancelled, identity.retrainingtask.cancelled); a blank reason is 422; a second cancel is 409
    public async Task SAF21_GivenOpenTask_WhenCancelled_ThenCancelledAndRefusals()
    {
        var t = await SetupAsync("p21-cancel");
        await R9Calc.OkAsync(await ApproveAsync(fx, t.L.Dana.Client, t.Doc, 3), "revision 3");
        var tomTask = R9Calc.Id((await TasksApiAsync(t.Eva.Client, t.Doc)).Single(x => R9Calc.G(x, "userId") == t.Tom.Id));
        await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(t.Eva.Client, $"{Retraining}/{tomTask}/cancel", new { reason = "  " }), 422, null, null, "a blank reason");
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(t.Eva.Client, $"{Retraining}/{tomTask}/cancel", new { reason = "Tom moved to the warehouse, no press work" }), "cancel");
        Assert.Equal("cancelled", await fx.AsAppAsync(t.L.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.review_task WHERE id = @t", ("t", tomTask))));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, t.L.X.Org, TaskCancelled));
        Assert.Equal(HttpStatusCode.Conflict, (await R9Calc.OpPostAsync(t.Eva.Client, $"{Retraining}/{tomTask}/cancel", new { reason = "Cancelled twice by mistake" })).StatusCode);
    }

    // ============================================================================ AC5

    [Fact] // SAF-21-AC5 / A10: Bravo's administrator lists no Alpha task and completing Alpha's task id answers the unknown-id 404 body; NC1 Eva lists three; NC2 Eva completes one (200)
    public async Task SAF21_AC5_GivenAlphaTasks_WhenBravoListsAndCompletes_ThenNothingAnd404AndNc()
    {
        var b = await R12Pack.OrgAsync(fx, "rd-p21-ac5-b", Apr12);
        var t = await SetupAsync("p21-ac5");
        await R9Calc.OkAsync(await ApproveAsync(fx, t.L.Dana.Client, t.Doc, 3), "revision 3");
        var tasks = await TasksApiAsync(t.Eva.Client, t.Doc);
        Assert.Equal(3, tasks.Length); // NC1
        Assert.Empty(await R9Calc.ListAsync(b.AdminA, Retraining));
        Assert.Equal(await R12Rec.NotFoundAsync(await CompleteTaskAsync(b.AdminA, Guid.CreateVersion7(), null, "2027-04-20", trainerName: "R. Morales"), "complete a random task"),
            await R12Rec.NotFoundAsync(await CompleteTaskAsync(b.AdminA, R9Calc.Id(tasks[0]), null, "2027-04-20", trainerName: "R. Morales"), "Bravo completes Alpha's task"));
        Now = Apr20;
        await R9Calc.OkAsync(await CompleteTaskAsync(t.Eva.Client, R9Calc.Id(tasks[0]), t.Eva.Id, "2027-04-20"), "NC2: Eva completes one");
    }

    // ============================================================================ AC6

    [Fact] // SAF-21-AC6 / A9: with identity.retrainingtask.created refused at the database the approval fails: revision 3 stays draft and no task exists
    public async Task SAF21_AC6_GivenTaskAuditFails_WhenApproved_ThenNoStateChangeNoTasks()
    {
        var t = await SetupAsync("p21-ac6f");
        var res = await R9Calc.WithAuditRefusedAsync(fx, t.L.X.Org, TaskCreated, () => ApproveAsync(fx, t.L.Dana.Client, t.Doc, 3));
        Assert.False(res.IsSuccessStatusCode, $"approval with the task audit refused: {(int)res.StatusCode}");
        Assert.StartsWith("draft|", await RevRowAsync(fx, t.L.X.Org, t.Doc, 3), StringComparison.Ordinal);
        Assert.Equal(0L, await TasksAsync(fx, t.L.X.Org, t.Header3));
        Assert.Equal(0L, await RetrainingFlagsAsync(t, 3));
    }

    [Fact] // SAF-21-AC6 / A1: the same approval repeated with one operation id answers the first result and creates no second set of tasks
    public async Task SAF21_AC6_GivenSameOperationId_WhenApprovedTwice_ThenOneTaskSet()
    {
        var t = await SetupAsync("p21-ac6r");
        var op = Guid.CreateVersion7().ToString();
        await R9Calc.OkAsync(await ApproveAsync(fx, t.L.Dana.Client, t.Doc, 3, op: op), "approve");
        var again = await ApproveAsync(fx, t.L.Dana.Client, t.Doc, 3, op: op);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(3L, await TasksAsync(fx, t.L.X.Org, t.Header3));
        Assert.Equal(3L, await R9Calc.AuditAsync(fx, t.L.X.Org, TaskCreated));
        Assert.Equal(3L, await R9Calc.AuditAsync(fx, t.L.X.Org, RevSigned)); // revisions 1, 2 and 3: one signature each, none for the replay
        Assert.Equal(3L, await SignaturesOfAsync(fx, t.L.X.Org, t.Doc));
    }
}
