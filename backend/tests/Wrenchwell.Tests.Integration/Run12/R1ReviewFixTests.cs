using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Proc;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R1 review fix slice (QA, red first; head reviewed 8ef8c6b7, written against 6cc8bc98): the code-review findings of the R1 slice
/// (work\fixitems_r1.txt items 1, 2, 4, 5 and 6; item 3 is a frontend unit test next to packs.ts, items 7 and 8 are guarded by the existing
/// notice tests and the ProcedurePdf golden unit test). Synthetic data only; fixed 2027 dates on the R9Clk mutable clock (site zone
/// America/Chicago). QA contract (each lives here once; the Developer honours it or raises it):
/// RF1 (item 1, HIGH). A document carrying a document_kind_code (a procedure) is changed only through the procedure paths. On such a document the
///     generic routes POST /documents/{id}/revisions (add a revision), POST /documents/{id}/revisions/{n}/approve on a revision WITHOUT a header
///     record (the procedure approval needs the header: its certify check, its signature and its lock), PUT /documents/{id}/approval (the kind
///     sets approval_required) and POST /documents/{id}/archive (the register row's retire, POST /controlled-documents/{id}/retire, archives a
///     procedure) answer 409 with the code <c>procedure_use_procedure_routes</c> and persist nothing (no revision, no state change, no signature,
///     no audit row of the action). Unchanged: the same routes on a document without a kind; the procedure paths (POST /procedures/{id}/revisions,
///     the approve route on a revision WITH a header, POST /documents/{id}/links). Another organization's procedure id answers the unknown-id 404
///     body on every route. The links routes and the read routes are the procedure's own paths and are not refused.
/// RF2 (item 2, MEDIUM, RS roles). POST /retraining-tasks/{id}/complete and /cancel need qualifications.create AT THE TASK'S SITE: a person with
///     qualifications.create at Main Plant and only qualifications.view at Plant 1 (South) gets, for a task at Plant 1, the unknown-id 404 body
///     (the task is not visible as writable) and nothing is written (no qualification, no task state change, no audit row).
/// RF4 (item 4, MEDIUM). GET /qualifications/warnings?siteId&amp;from&amp;to applies the site-local date range before its row cap and answers the
///     rows newest first (occurred_at descending): with more than 4000 (ListMax * 4) shown rows older than the range at the site and a few in the
///     range, the in-range rows are answered, newest first.
/// RF5 (item 5, LOW). The lockout_no_procedure warning's typeName is the qualification type of the asset_flag requirement that raised it (or a fixed
///     label), never the name of an unrelated requirement's type.
/// RF6 (item 6, LOW). Completing a retraining task with trainedOn after the site-local today answers 422 <c>trained_on_future</c> and writes nothing;
///     the site-local today is accepted.
/// </summary>
public sealed class R1ReviewFixTests(TestDatabase fx)
{
    private const string UseProcedureRoutes = "procedure_use_procedure_routes";
    private const string TrainedOnFuture = "trained_on_future";
    private const string DocRevised = "document.revised";
    private const string DocArchived = "document.archived";
    private const string ApprovalSettingChanged = "assets.document.approval_setting_changed";
    private const string RegisterRetired = "assets.controlleddocument.retired";

    private static readonly DateTimeOffset Feb13 = R5.Chi(2027, 2, 13, 9);
    private static readonly DateTimeOffset Feb15 = R5.Chi(2027, 2, 15, 9);
    private static readonly DateTimeOffset Feb16 = R5.Chi(2027, 2, 16, 9);

    // ================================================================================= RF1 (item 1): generic document routes on a procedure

    private sealed record Library(Lib L, Guid Doc);

    /// <summary>LOTO-PRESS-3 created and completed by Marcus, revision 1 approved by Dana on 2027-02-15 (the procedure path); the clock then at 2027-02-16.</summary>
    private async Task<Library> ProcedureAsync(string key)
    {
        var l = await LibAsync(fx, key, Feb15);
        var (doc, _) = await ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15);
        Now = Feb16;
        return new Library(l, doc);
    }

    /// <summary>"approval_required|status|current_revision_no|revision count" of a document (database truth).</summary>
    private async Task<string> DocTruthAsync(Guid org, Guid doc)
    {
        var rows = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT d.approval_required::text, d.status, coalesce(d.current_revision_no::text, ''), (SELECT count(*) FROM app.document_revision r WHERE r.document_id = d.id)::text
            FROM app.document d WHERE d.id = @d
            """, ("d", doc)));
        Assert.True(rows.Count == 1, $"document {doc} exists");
        return rows[0];
    }

    private Task<long> RevisionsOfAsync(Guid org, Guid doc) => fx.CountAsync(org, "SELECT count(*) FROM app.document_revision WHERE document_id = @d", ("d", doc));

    private Task<long> AuditAboutDocAsync(Guid org, string action, Guid doc) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND (entity_id = @d OR new_value::text LIKE '%' || @d::text || '%')", ("a", action), ("d", doc));

    private static MultipartFormDataContent RevisionForm(int rowVersion, string text) =>
        R5Records.Form("generic-rev.pdf", "application/pdf", R5Records.Pdf(text), new Dictionary<string, string?>
        {
            ["rowVersion"] = rowVersion.ToString(CultureInfo.InvariantCulture), ["revisionNote"] = "Generic upload on a procedure (QA)",
        });

    private static Task<HttpResponseMessage> GenericRevisionAsync(ApiClient c, Guid doc, int rowVersion) =>
        c.PostAsync($"{Documents}/{doc}/revisions", RevisionForm(rowVersion, "generic revision " + Hex(6)));

    private static Task<HttpResponseMessage> ApprovalSettingAsync(ApiClient c, Guid doc, bool required, int rowVersion) =>
        c.PutAsync($"{Documents}/{doc}/approval", new { approvalRequired = required, reason = "Approval setting change (QA)", rowVersion });

    private static Task<HttpResponseMessage> ArchiveAsync(ApiClient c, Guid doc, int rowVersion) =>
        c.PostAsync($"{Documents}/{doc}/archive", new { reason = "Archived through the generic route (QA)", rowVersion });

    [Fact] // RF1 item 1: Marcus (documents.edit) adds a revision to LOTO-PRESS-3 through POST /documents/{id}/revisions: 409 procedure_use_procedure_routes; no revision, no drafted or revised audit row, the document unchanged
    public async Task RF1_GivenProcedure_WhenGenericRevisionAdded_Then409AndNothingPersisted()
    {
        var p = await ProcedureAsync("rf1-rev");
        var org = p.L.X.Org;
        var before = await DocTruthAsync(org, p.Doc);
        var drafted = await R9Calc.AuditAsync(fx, org, RevDrafted);

        var res = await GenericRevisionAsync(p.L.Marcus.Client, p.Doc, await R5.DocRowVersionAsync(fx, org, p.Doc));
        await R9Calc.RefusedAsync(res, 409, UseProcedureRoutes, null, "a generic revision on a procedure (item 1: it answered 200 and drafted a headerless revision)");

        Assert.Equal(before, await DocTruthAsync(org, p.Doc));
        Assert.Equal(1L, await RevisionsOfAsync(org, p.Doc));
        Assert.Equal(drafted, await R9Calc.AuditAsync(fx, org, RevDrafted));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, org, DocRevised, p.Doc));
    }

    [Fact] // RF1 item 1: a headerless draft revision 2 on LOTO-PRESS-3 (seeded as the generic route made it before the fix); Dana approves it through POST /documents/{id}/revisions/2/approve: 409 procedure_use_procedure_routes; revision 2 stays draft, revision 1 current, no new signature, no approved audit row
    public async Task RF1_GivenHeaderlessProcedureDraft_WhenApprovedThroughGenericRoute_Then409AndNothingPersisted()
    {
        var p = await ProcedureAsync("rf1-appr");
        var org = p.L.X.Org;
        // data setup: the headerless draft the unrefused generic route left behind (a copy of revision 1, draft, no header link, uploaded by Marcus)
        var json = await R9Calc.RowCopyAsync(fx, org, "document_revision", o =>
        {
            o["revision_no"] = 2;
            o["state"] = "draft";
            o["approved_by"] = null;
            o["approved_at"] = null;
            o["effective_date"] = null;
            o["superseded_at"] = null;
            o["retraining_waived_reason"] = null;
            o["retraining_waived_by"] = null;
            o["retraining_waived_at"] = null;
            o["minor_edit"] = false;
            o["revision_note"] = "Headerless draft (QA seed)";
            o["row_version"] = 1;
        }, "document_id = @d AND revision_no = 1", ("d", p.Doc));
        var sql = await R9Calc.InsertCopySqlAsync(fx, "document_revision");
        await fx.AsAppAsync(org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: true);
        Assert.Equal(2L, await RevisionsOfAsync(org, p.Doc)); // set-up control
        var signatures = await SignaturesOfAsync(fx, org, p.Doc);
        var approved = await R9Calc.AuditAsync(fx, org, RevApproved);

        var res = await ApproveAsync(fx, p.L.Dana.Client, p.Doc, 2);
        // Run 12 RF (disclosed amendment, r1c-3): the headerless revision answers its own code procedure_revision_no_header (was procedure_use_procedure_routes)
        await R9Calc.RefusedAsync(res, 409, "procedure_revision_no_header", null, "approval of a headerless procedure revision (item 1: it answered 200 with no header, no signature and no lock)");

        Assert.StartsWith("draft|", await RevRowAsync(fx, org, p.Doc, 2), StringComparison.Ordinal);
        Assert.StartsWith("approved|", await RevRowAsync(fx, org, p.Doc, 1), StringComparison.Ordinal);
        Assert.Equal("true|current|1|2", await DocTruthAsync(org, p.Doc));
        Assert.Equal(signatures, await SignaturesOfAsync(fx, org, p.Doc));
        Assert.Equal(approved, await R9Calc.AuditAsync(fx, org, RevApproved));
    }

    [Fact] // RF1 item 1: the administrator (documents.edit and approve) switches the approval of LOTO-PRESS-3 off through PUT /documents/{id}/approval: 409 procedure_use_procedure_routes; approval_required stays true, no approval_setting_changed row
    public async Task RF1_GivenProcedure_WhenApprovalSwitchedOffThroughGenericRoute_Then409AndNothingPersisted()
    {
        var p = await ProcedureAsync("rf1-toggle");
        var org = p.L.X.Org;
        var before = await DocTruthAsync(org, p.Doc);
        Assert.StartsWith("true|", before, StringComparison.Ordinal); // set-up control: the kind sets approval_required

        var res = await ApprovalSettingAsync(p.L.X.AdminA, p.Doc, false, await R5.DocRowVersionAsync(fx, org, p.Doc));
        await R9Calc.RefusedAsync(res, 409, UseProcedureRoutes, null, "approval switched off on a procedure (item 1: it answered 200)");

        Assert.Equal(before, await DocTruthAsync(org, p.Doc));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, org, ApprovalSettingChanged, p.Doc));
    }

    [Fact] // RF1 item 1 (other generic write route): the administrator archives LOTO-PRESS-3 through POST /documents/{id}/archive: 409 procedure_use_procedure_routes, the document stays current with no archived row; sibling: the register row's retire (the procedure's path) archives it
    public async Task RF1_GivenProcedure_WhenArchivedThroughGenericRoute_Then409AndRegisterRetireStillArchives()
    {
        var p = await ProcedureAsync("rf1-arch");
        var org = p.L.X.Org;

        var res = await ArchiveAsync(p.L.X.AdminA, p.Doc, await R5.DocRowVersionAsync(fx, org, p.Doc));
        await R9Calc.RefusedAsync(res, 409, UseProcedureRoutes, null, "a generic archive of a procedure (item 1: it answered 200)");
        Assert.Equal("true|current|1|1", await DocTruthAsync(org, p.Doc));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, org, DocArchived, p.Doc));

        // sibling (the procedure's path): the controlled register row is retired, which archives the document
        var register = await fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.controlled_document WHERE document_id = @d", ("d", p.Doc)));
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(p.L.X.AdminA, $"{ApiV1}/controlled-documents/{register}/retire", new { reason = "Press 3 removed from service (QA)" }),
            "retire the register row of LOTO-PRESS-3");
        Assert.Equal("true|archived|1|1", await DocTruthAsync(org, p.Doc));
        Assert.Equal(1L, await R9Calc.AuditAsync(fx, org, RegisterRetired, register));
    }

    [Fact] // RF1 item 1 sibling (procedure paths unchanged): a new revision through POST /procedures/{id}/revisions (201, with a header), its approval through the approve route (200, one more signature, revision 2 current) and a link through POST /documents/{id}/links (201)
    public async Task RF1_GivenProcedure_WhenProcedurePathsUsed_ThenStillWork()
    {
        var p = await ProcedureAsync("rf1-path");
        var org = p.L.X.Org;
        var (no, header) = await DraftAsync(p.L, p.Doc, "Added IP-3 air drop (QA)");
        Assert.Equal(2, no);
        Assert.NotEqual(Guid.Empty, header);
        Now = Feb16.AddHours(2);
        await R9Calc.OkAsync(await ApproveAsync(fx, p.L.Dana.Client, p.Doc, 2), "Dana approves revision 2 (with its header)");
        Assert.Equal(2L, await SignaturesOfAsync(fx, org, p.Doc));
        Assert.Equal("true|current|2|2", await DocTruthAsync(org, p.Doc));
        await R12Rec.CreatedAsync(await LinkAssetAsync(p.L.Marcus.Client, p.Doc, p.L.Press3), "link LOTO-PRESS-3 to Press 3 (the procedure's link route)");
    }

    [Fact] // RF1 item 1 sibling (a document without a kind is unchanged): on the Press 3 vendor manual the administrator switches approval on (200), adds revision 2 (200, a draft), the other administrator approves it (200), approval is switched off (200) and the document is archived (200)
    public async Task RF1_GivenPlainDocument_WhenGenericRoutesUsed_ThenAllStillWork()
    {
        var p = await ProcedureAsync("rf1-plain");
        var x = p.L.X;
        var doc = await R5.DocumentAsync(fx, x, p.L.Press3, "Press 3 vendor manual");
        Assert.Equal(string.Empty, await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<string>(c, "SELECT coalesce(document_kind_code, '') FROM app.document WHERE id = @d", ("d", doc))));

        await R9Calc.OkAsync(await ApprovalSettingAsync(x.AdminA, doc, true, await R5.DocRowVersionAsync(fx, x.Org, doc)), "approval on (plain document)");
        await R9Calc.OkAsync(await GenericRevisionAsync(x.AdminA, doc, await R5.DocRowVersionAsync(fx, x.Org, doc)), "revision 2 through the generic route (plain document)");
        Assert.Equal("draft", R9Calc.S(R5.Rev(await R5.DocAsync(x.AdminA, doc), 2), "state"));
        Now = Feb16.AddHours(1);
        await R9Calc.OkAsync(await R5.ApproveAsync(x.AdminB, doc, 2), "the other administrator approves revision 2 (plain document)");
        await R9Calc.OkAsync(await ApprovalSettingAsync(x.AdminA, doc, false, await R5.DocRowVersionAsync(fx, x.Org, doc)), "approval off (plain document)");
        await R9Calc.OkAsync(await ArchiveAsync(x.AdminA, doc, await R5.DocRowVersionAsync(fx, x.Org, doc)), "archive (plain document)");
        Assert.Equal("false|archived|2|2", await DocTruthAsync(x.Org, doc));
    }

    [Fact] // RF1 item 1 cross-org: Bravo's administrator on Alpha's LOTO-PRESS-3 gets, on every generic write route, the same 404 body as a random id; Alpha's procedure is untouched
    public async Task RF1_GivenAlphaProcedure_WhenBravoUsesGenericRoutes_ThenUnknownId404AndUntouched()
    {
        var b = await R12Pack.OrgAsync(fx, "rf1-iso-b", Feb13);
        var p = await ProcedureAsync("rf1-iso");
        var before = await DocTruthAsync(p.L.X.Org, p.Doc);
        var routes = new (string Name, Func<Guid, Task<HttpResponseMessage>> Call)[]
        {
            ("POST revisions", id => GenericRevisionAsync(b.AdminA, id, 1)),
            ("POST revisions/1/approve", id => R9Calc.OpPostAsync(b.AdminA, $"{Documents}/{id}/revisions/1/approve", ApproveBody(fx))),
            ("PUT approval", id => ApprovalSettingAsync(b.AdminA, id, false, 1)),
            ("POST archive", id => ArchiveAsync(b.AdminA, id, 1)),
        };
        foreach (var (name, call) in routes)
        {
            var unknown = await R12Rec.NotFoundAsync(await call(Guid.CreateVersion7()), $"{name} on a random id");
            Assert.Equal(unknown, await R12Rec.NotFoundAsync(await call(p.Doc), $"Bravo {name} on Alpha's procedure"));
        }

        Assert.Equal(before, await DocTruthAsync(p.L.X.Org, p.Doc));
    }

    // ================================================================================= RF2 (item 2) and RF6 (item 6): retraining task writes

    private sealed record Train(Lib L, Guid Doc, R2Pack.Person Ana, R2Pack.Person Tom, R2Pack.Person Eva, Guid Header3);

    /// <summary>As R1RetrainingTests: revisions 1 and 2 approved; Luis and Ana authorized, Tom affected on revision 2; revision 3 approved by Dana on 2027-04-12 (three open tasks); Eva holds the training verbs at Plant 1.</summary>
    private async Task<Train> TrainAsync(string key)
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
        await R9Calc.OkAsync(await ApproveAsync(fx, l.Dana.Client, doc, 3), "Dana approves revision 3");
        return new Train(l, doc, ana, tom, eva, header3);
    }

    private async Task<Guid> TaskOfAsync(Train t, Guid user) => R9Calc.Id((await TasksApiAsync(t.Eva.Client, t.Doc)).Single(x => R9Calc.G(x, "userId") == user));

    private Task<string> TaskStateAsync(Guid org, Guid task) => fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.review_task WHERE id = @t", ("t", task)));

    private Task<long> TrainingRecordsAsync(Train t, Guid user) =>
        fx.CountAsync(t.L.X.Org, "SELECT count(*) FROM app.qualification WHERE user_id = @u AND scope_ref_id = @d AND scope_revision = 3", ("u", user), ("d", t.Doc));

    private static Task<HttpResponseMessage> CancelTaskAsync(ApiClient c, Guid task, string reason = "Moved to the warehouse, no press work (QA)") =>
        R9Calc.OpPostAsync(c, $"{Retraining}/{task}/cancel", new { reason });

    /// <summary>Ray: qualifications.create (and view) at Main Plant only; qualifications.view at Plant 1 (South) through a second role assignment.</summary>
    private async Task<R2Pack.Person> RayAsync(Train t)
    {
        var x = t.L.X;
        var ray = await R4P.PersonAsync(fx, x, "Ray", [x.Main], "qualifications.view", "qualifications.create", "documents.view", "pack_records.view");
        var viewRole = await R4P.RoleAsync(x, "qualifications.view", "documents.view", "pack_records.view");
        await R9Calc.OkAsync(await x.AdminA.PostAsync($"{ApiV1}/users/{ray.Id}/role-assignments",
            new { roleId = viewRole, allSites = false, siteIds = new[] { x.South }, reason = "View training at Plant 1 (QA)" }), "Ray views at Plant 1");
        Now = Now.AddMinutes(10); // REG-R12-04: a role's permissions take effect at the instant granted; act strictly after it
        return ray;
    }

    [Fact] // RF2 item 2 (RS roles): Ray (qualifications.create at Main Plant, view only at Plant 1) completes Luis's Plant 1 task: the unknown-id 404 body; no training record, the task open, no completed row. NC: Ray lists the task (view at Plant 1)
    public async Task RF2_GivenCreateAtOtherSiteOnly_WhenTaskCompleted_ThenUnknownId404AndNothingWritten()
    {
        var t = await TrainAsync("rf2-comp");
        var ray = await RayAsync(t);
        var task = await TaskOfAsync(t, t.L.Luis.Id);
        Assert.Contains(await TasksApiAsync(ray.Client, t.Doc), x => R9Calc.Id(x) == task); // NC: visible to read (qualifications.view at Plant 1)
        Now = Apr20;

        var unknown = await R12Rec.NotFoundAsync(await CompleteTaskAsync(ray.Client, Guid.CreateVersion7(), ray.Id, "2027-04-20"), "Ray completes a random task");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await CompleteTaskAsync(ray.Client, task, ray.Id, "2027-04-20"),
            "Ray completes the Plant 1 task (item 2: it answered 200 and wrote the training record)"));

        Assert.Equal(0L, await TrainingRecordsAsync(t, t.L.Luis.Id));
        Assert.Equal("open", await TaskStateAsync(t.L.X.Org, task));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, t.L.X.Org, TaskCompleted));
    }

    [Fact] // RF2 item 2 (RS roles): Ray cancels Tom's Plant 1 task: the unknown-id 404 body; the task stays open, no cancelled row
    public async Task RF2_GivenCreateAtOtherSiteOnly_WhenTaskCancelled_ThenUnknownId404AndNothingWritten()
    {
        var t = await TrainAsync("rf2-cancel");
        var ray = await RayAsync(t);
        var task = await TaskOfAsync(t, t.Tom.Id);

        var unknown = await R12Rec.NotFoundAsync(await CancelTaskAsync(ray.Client, Guid.CreateVersion7()), "Ray cancels a random task");
        Assert.Equal(unknown, await R12Rec.NotFoundAsync(await CancelTaskAsync(ray.Client, task), "Ray cancels the Plant 1 task (item 2: it answered 200)"));

        Assert.Equal("open", await TaskStateAsync(t.L.X.Org, task));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, t.L.X.Org, TaskCancelled));
    }

    [Fact] // RF2 item 2 sibling: Eva (qualifications.create at Plant 1) completes Luis's task (200, one training record) and cancels Tom's (200, cancelled)
    public async Task RF2_GivenCreateAtTaskSite_WhenCompletedAndCancelled_ThenBothSucceed()
    {
        var t = await TrainAsync("rf2-nc");
        var luisTask = await TaskOfAsync(t, t.L.Luis.Id);
        var tomTask = await TaskOfAsync(t, t.Tom.Id);
        Now = Apr20;
        await R9Calc.OkAsync(await CompleteTaskAsync(t.Eva.Client, luisTask, t.Eva.Id, "2027-04-20"), "Eva completes Luis's task");
        await R9Calc.OkAsync(await CancelTaskAsync(t.Eva.Client, tomTask), "Eva cancels Tom's task");
        Assert.Equal(1L, await TrainingRecordsAsync(t, t.L.Luis.Id));
        Assert.Equal(("done", "cancelled"), (await TaskStateAsync(t.L.X.Org, luisTask), await TaskStateAsync(t.L.X.Org, tomTask)));
    }

    [Fact] // RF2 item 2 cross-org: Bravo's administrator completes and cancels Alpha's task: the same 404 body as a random id; the task stays open
    public async Task RF2_GivenAlphaTask_WhenBravoCompletesOrCancels_ThenUnknownId404()
    {
        var b = await R12Pack.OrgAsync(fx, "rf2-iso-b", Feb13);
        var t = await TrainAsync("rf2-iso");
        var task = await TaskOfAsync(t, t.Ana.Id);
        Now = Apr20;
        Assert.Equal(await R12Rec.NotFoundAsync(await CompleteTaskAsync(b.AdminA, Guid.CreateVersion7(), null, "2027-04-20", trainerName: "R. Morales"), "random complete"),
            await R12Rec.NotFoundAsync(await CompleteTaskAsync(b.AdminA, task, null, "2027-04-20", trainerName: "R. Morales"), "Bravo completes Alpha's task"));
        Assert.Equal(await R12Rec.NotFoundAsync(await CancelTaskAsync(b.AdminA, Guid.CreateVersion7()), "random cancel"),
            await R12Rec.NotFoundAsync(await CancelTaskAsync(b.AdminA, task), "Bravo cancels Alpha's task"));
        Assert.Equal("open", await TaskStateAsync(t.L.X.Org, task));
    }

    [Fact] // RF6 item 6: at 2027-04-20 23:30 Chicago (already 2027-04-21 in UTC) Eva completes Luis's task trained on 2027-04-21 (site-local tomorrow): 422 trained_on_future, nothing written; trained on 2027-04-20 (site-local today): 200
    public async Task RF6_GivenTrainedOnTomorrowSiteLocal_WhenCompleted_Then422ThenTodayAccepted()
    {
        var t = await TrainAsync("rf6-future");
        var task = await TaskOfAsync(t, t.L.Luis.Id);
        Now = R5.Chi(2027, 4, 20, 23, 30);

        await R9Calc.RefusedAsync(await CompleteTaskAsync(t.Eva.Client, task, t.Eva.Id, "2027-04-21"), 422, TrainedOnFuture, null,
            "a training dated site-local tomorrow (item 6: it answered 200)");
        Assert.Equal(0L, await TrainingRecordsAsync(t, t.L.Luis.Id));
        Assert.Equal("open", await TaskStateAsync(t.L.X.Org, task));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, t.L.X.Org, TaskCompleted));

        await R9Calc.OkAsync(await CompleteTaskAsync(t.Eva.Client, task, t.Eva.Id, "2027-04-20"), "a training dated site-local today");
        Assert.Equal(1L, await TrainingRecordsAsync(t, t.L.Luis.Id));
        Assert.Equal("done", await TaskStateAsync(t.L.X.Org, task));
    }

    [Fact] // RF6 item 6 boundary: a training dated far in the future (2028-01-01) is 422 trained_on_future too; cross-org: Bravo completing Alpha's task with a future date answers the unknown-id 404 body (visibility before validation)
    public async Task RF6_GivenFarFutureAndBravo_WhenCompleted_Then422And404()
    {
        var b = await R12Pack.OrgAsync(fx, "rf6-iso-b", Feb13);
        var t = await TrainAsync("rf6-far");
        var task = await TaskOfAsync(t, t.Ana.Id);
        Now = Apr20;
        await R9Calc.RefusedAsync(await CompleteTaskAsync(t.Eva.Client, task, t.Eva.Id, "2028-01-01"), 422, TrainedOnFuture, null, "a training dated 2028-01-01");
        Assert.Equal(0L, await TrainingRecordsAsync(t, t.Ana.Id));
        Assert.Equal(await R12Rec.NotFoundAsync(await CompleteTaskAsync(b.AdminA, Guid.CreateVersion7(), null, "2028-01-01", trainerName: "R. Morales"), "random"),
            await R12Rec.NotFoundAsync(await CompleteTaskAsync(b.AdminA, task, null, "2028-01-01", trainerName: "R. Morales"), "Bravo, future date"));
    }

    // ================================================================================= RF4 (item 4): the warning report applies the range before its cap

    private const int OldRows = 4001; // more than QualificationWarningReport ListMax (1000) * 4

    /// <summary>
    /// Data setup: <paramref name="n"/> identity.qualificationwarning.shown rows at <paramref name="site"/> occurred at <paramref name="at"/>, about
    /// work order <paramref name="wo"/>, appended to the organization's audit chain in one statement (seq and prev_hash follow the chain head;
    /// rows are inserted in order).
    /// </summary>
    private Task<int> ShownRowsAsync(Guid org, Guid site, Guid actor, Guid wo, DateTimeOffset at, int n) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, """
            INSERT INTO audit.audit_event (org_id, id, seq, site_id, actor_id, actor_kind, actor_name, occurred_at, action, entity_type, entity_id, new_value, request_id, source,
                                           prev_hash, row_hash)
            SELECT h.org_id, uuidv7(), h.last_seq + g, @site, @actor, 'user', 'QA seeded warning', @at, @action, 'work_order', @wo,
                   jsonb_build_object('work_order_id', @wo::text, 'user_id', @actor::text, 'document_id', NULL, 'document_ids', '[]'::jsonb,
                                      'codes', jsonb_build_array('not_authorized'), 'check_at', 'assignment', 'acknowledged', false, 'override_reason', NULL),
                   uuidv7(), 'api',
                   CASE WHEN g = 1 THEN h.last_hash ELSE sha256(convert_to(@salt || (g - 1)::text, 'UTF8')) END,
                   sha256(convert_to(@salt || g::text, 'UTF8'))
            FROM audit.audit_chain_head h CROSS JOIN generate_series(1, @n) g
            WHERE h.org_id = @o
            ORDER BY g
            """, ("o", org), ("site", site), ("actor", actor), ("at", at.ToUniversalTime()), ("action", WarningShown), ("wo", wo), ("salt", Guid.NewGuid().ToString("N")),
            ("n", n)), commit: true);

    private static string ReportPath(Guid site, string from, string to) => $"{ApiV1}/qualifications/warnings?siteId={site}&from={from}&to={to}";

    [Fact] // RF4 item 4: 4001 shown rows at Plant 1 on 2027-01-10, then rows on 2027-04-10, 2027-04-20 and 2027-04-05 (in that write order): the April report answers exactly the three April rows, newest first (04-20, 04-10, 04-05)
    public async Task RF4_GivenManyOlderRows_WhenRangeReported_ThenInRangeRowsNewestFirst()
    {
        var x = await R12Pack.OrgAsync(fx, "rf4-many", Feb13);
        var older = Guid.CreateVersion7();
        Assert.Equal(OldRows, await ShownRowsAsync(x.Org, x.South, x.AdminAId, older, R5.Chi(2027, 1, 10, 9), OldRows));
        var apr10 = Guid.CreateVersion7();
        var apr20 = Guid.CreateVersion7();
        var apr05 = Guid.CreateVersion7();
        await ShownRowsAsync(x.Org, x.South, x.AdminAId, apr10, R5.Chi(2027, 4, 10, 9), 1);
        await ShownRowsAsync(x.Org, x.South, x.AdminAId, apr20, R5.Chi(2027, 4, 20, 9), 1);
        await ShownRowsAsync(x.Org, x.South, x.AdminAId, apr05, R5.Chi(2027, 4, 5, 9), 1);

        var rows = await R9Calc.ListAsync(x.AdminA, ReportPath(x.South, "2027-04-01", "2027-04-30"));
        Assert.Equal(new[] { apr20, apr10, apr05 }, rows.Select(r => R9Calc.G(r, "workOrderId") ?? Guid.Empty).ToArray());
        Assert.DoesNotContain(rows, r => R9Calc.G(r, "workOrderId") == older);
    }

    [Fact] // RF4 item 4 sibling: two April rows at Plant 1; a June range answers an empty list (200); the April range answers both
    public async Task RF4_GivenRangeWithoutRows_WhenReported_ThenEmpty()
    {
        var x = await R12Pack.OrgAsync(fx, "rf4-empty", Feb13);
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        await ShownRowsAsync(x.Org, x.South, x.AdminAId, a, R5.Chi(2027, 4, 6, 9), 1);
        await ShownRowsAsync(x.Org, x.South, x.AdminAId, b, R5.Chi(2027, 4, 7, 9), 1);
        Assert.Empty(await R9Calc.ListAsync(x.AdminA, ReportPath(x.South, "2027-06-01", "2027-06-30")));
        Assert.Equal(new[] { a, b }.Order().ToArray(),
            (await R9Calc.ListAsync(x.AdminA, ReportPath(x.South, "2027-04-01", "2027-04-30"))).Select(r => R9Calc.G(r, "workOrderId") ?? Guid.Empty).Order().ToArray());
    }

    [Fact] // RF4 item 4 cross-org: Bravo's April row never appears in Alpha's April report; Bravo asking for Alpha's Plant 1 gets the unknown-site 404 body
    public async Task RF4_GivenBravoRows_WhenAlphaReports_ThenNeverListedAndBravo404()
    {
        var bx = await R12Pack.OrgAsync(fx, "rf4-iso-b", Feb13);
        var x = await R12Pack.OrgAsync(fx, "rf4-iso", Feb13);
        var alpha = Guid.CreateVersion7();
        var bravo = Guid.CreateVersion7();
        await ShownRowsAsync(x.Org, x.South, x.AdminAId, alpha, R5.Chi(2027, 4, 8, 9), 1);
        await ShownRowsAsync(bx.Org, bx.South, bx.AdminAId, bravo, R5.Chi(2027, 4, 8, 9), 1);

        var rows = await R9Calc.ListAsync(x.AdminA, ReportPath(x.South, "2027-04-01", "2027-04-30"));
        Assert.Contains(rows, r => R9Calc.G(r, "workOrderId") == alpha);
        Assert.DoesNotContain(rows, r => R9Calc.G(r, "workOrderId") == bravo);
        Assert.Equal(await R12Rec.NotFoundAsync(await bx.AdminA.GetAsync(ReportPath(Guid.CreateVersion7(), "2027-04-01", "2027-04-30")), "a random site"),
            await R12Rec.NotFoundAsync(await bx.AdminA.GetAsync(ReportPath(x.South, "2027-04-01", "2027-04-30")), "Bravo asks for Alpha's Plant 1"));
    }

    // ================================================================================= RF5 (item 5): the lockout_no_procedure warning's type label

    private const string UnrelatedType = "Forklift operator (QA)";

    private sealed record Flagged(R9Calc.Ctx X, R2Pack.Person Luis, R2Pack.Person Nina, Guid Wo);

    /// <summary>
    /// An organization where the unrelated qualification type "Forklift operator (QA)" exists BEFORE the energy control pack is switched on (so it
    /// is the first type the warning check reads), named by an asset_flag requirement (check_at assignment) on a flag nobody holds; Press 9 flagged
    /// lockout required with no procedure linked; WO-1099 on Press 9; Luis the technician, Nina the planner.
    /// </summary>
    private async Task<Flagged> FlaggedAsync(string key)
    {
        var x = await R12Pack.OrgAsync(fx, key, Feb13);
        var forklift = await R4P.QualTypeAsync(x.AdminA, UnrelatedType);
        await R12Rec.ShippedOnAsync(fx, x);
        var json = await R9Calc.RowCopyAsync(fx, x.Org, "qualification_requirement", o =>
        {
            o["qualification_type_id"] = forklift.ToString();
            o["subject_id"] = Guid.CreateVersion7().ToString();
        }, "subject_kind = 'asset_flag' AND retired_at IS NULL");
        var sql = await R9Calc.InsertCopySqlAsync(fx, "qualification_requirement");
        await fx.AsAppAsync(x.Org, c => Sql.ExecAsync(c, sql, ("j", json)), commit: true);
        Now = Feb15;
        var luis = await R2Pack.BaselinePersonAsync(fx, x, BaselineRoles.Technician, "Luis", x.South);
        var nina = await R2Pack.BaselinePersonAsync(fx, x, BaselineRoles.Planner, "Nina", x.South);
        var press9 = await R2Pack.AssetAsync(fx, x, x.South, "Press 9", "PR9");
        await FlagAsync(x.AdminA, press9);
        var wo = await OrderOnAsync(fx, x, press9, "WO-1099 press 9 guard");
        return new Flagged(x, luis, nina, wo);
    }

    private static JsonObject Warning(IReadOnlyList<JsonObject> warnings, Guid user, string code, string what)
    {
        var found = warnings.FirstOrDefault(w => R9Calc.G(w, "userId") == user && R9Calc.S(w, "status") == code);
        Assert.True(found is not null, $"{what}: a {code} warning for {user} expected: {string.Join(" || ", warnings.Select(w => w.ToJsonString()))}");
        return found!;
    }

    [Fact] // RF5 item 5: Nina assigns Luis to WO-1099 (Press 9 flagged, no procedure): the 409 lockout_no_procedure warning's typeName is never "Forklift operator (QA)" (the unrelated requirement's type); the assignment preview says the same. Control: the flag requirement's not_authorized warning names the shipped type
    public async Task RF5_GivenUnrelatedRequirementType_WhenLockoutNoProcedureWarned_ThenTypeLabelNotUnrelated()
    {
        var f = await FlaggedAsync("rf5-label");
        var refused = await R9Calc.RefusedAsync(await AssignAsync(f.Nina.Client, f.Wo, f.Luis.Id), 409, QualWarning, "No procedure is linked to this lockout-required asset.", "Luis on WO-1099");
        var warnings = R3bQa.Warnings(JsonNode.Parse(refused) as JsonObject);
        var shipped = TypeName();

        var lockout = Warning(warnings, f.Luis.Id, LockoutNoProcedure, "the assign 409");
        Assert.True(R9Calc.S(lockout, "typeName") != UnrelatedType,
            $"the lockout_no_procedure warning is labelled with the flag requirement's type or a fixed label, not the unrelated \"{UnrelatedType}\" (item 5): {lockout.ToJsonString()}");
        Assert.Equal(shipped, R9Calc.S(Warning(warnings, f.Luis.Id, NotAuthorized, "the assign 409"), "typeName")); // control

        var preview = await R9Calc.OkAsync(await R3bQa.CheckAsync(f.Nina.Client, f.Wo, f.Luis.Id), "Nina previews Luis");
        var previewed = Warning(R3bQa.Warnings(preview), f.Luis.Id, LockoutNoProcedure, "the assignment preview");
        Assert.Equal(R9Calc.S(lockout, "typeName"), R9Calc.S(previewed, "typeName"));
    }

    [Fact] // RF5 item 5 sibling: with no unrelated requirement (the shipped pack alone), the lockout_no_procedure warning keeps the shipped type's name or a fixed label, and the not_authorized warning names the shipped type
    public async Task RF5_GivenShippedRequirementsOnly_WhenLockoutNoProcedureWarned_ThenShippedTypeOrFixedLabel()
    {
        var x = await R12Pack.OrgAsync(fx, "rf5-nc", Feb13);
        await R12Rec.ShippedOnAsync(fx, x);
        Now = Feb15;
        var luis = await R2Pack.BaselinePersonAsync(fx, x, BaselineRoles.Technician, "Luis", x.South);
        var nina = await R2Pack.BaselinePersonAsync(fx, x, BaselineRoles.Planner, "Nina", x.South);
        var press9 = await R2Pack.AssetAsync(fx, x, x.South, "Press 9", "PR9");
        await FlagAsync(x.AdminA, press9);
        var wo = await OrderOnAsync(fx, x, press9, "WO-1099 press 9 guard");

        var refused = await R9Calc.RefusedAsync(await AssignAsync(nina.Client, wo, luis.Id), 409, QualWarning, "No procedure is linked to this lockout-required asset.", "Luis on WO-1099");
        var warnings = R3bQa.Warnings(JsonNode.Parse(refused) as JsonObject);
        Assert.False(string.IsNullOrWhiteSpace(R9Calc.S(Warning(warnings, luis.Id, LockoutNoProcedure, "the assign 409"), "typeName")));
        Assert.Equal(TypeName(), R9Calc.S(Warning(warnings, luis.Id, NotAuthorized, "the assign 409"), "typeName"));
    }

    [Fact] // RF5 item 5 cross-org: Bravo's administrator previewing an assignment on Alpha's WO-1099 gets the same 404 body as a random work order
    public async Task RF5_GivenAlphaOrder_WhenBravoPreviews_ThenUnknownId404()
    {
        var b = await R12Pack.OrgAsync(fx, "rf5-iso-b", Feb13);
        var f = await FlaggedAsync("rf5-iso");
        Assert.Equal(await R12Rec.NotFoundAsync(await R3bQa.CheckAsync(b.AdminA, Guid.CreateVersion7(), f.Luis.Id), "a random work order"),
            await R12Rec.NotFoundAsync(await R3bQa.CheckAsync(b.AdminA, f.Wo, f.Luis.Id), "Bravo previews Alpha's WO-1099"));
    }
}
