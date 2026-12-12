using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Rec;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 Gate 4 Compliance/Security fix loop (QA30 writer D, red first; head 3b26a0b9): gate4\cse_report.md CSE-33 "training records" and
/// "document links", under the Developer ruling F1064 (every permit write and PPE training record write runs the person-only guard). QA contract:
/// T33a. (red) An API key (service account, scopes qualifications.view and qualifications.create) completing an open procedure retraining task
///       (POST /retraining-tasks/{id}/complete, ProcedureRetrainingService.CompleteAsync, ProcedureTraining.cs:105-140) is refused 403
///       regulated_action_person_only with exactly one records.regulatedaction.refused row (actor_kind service_account); no training record
///       (scoped qualification) is written and the task stays open (today 200 and the qualification is written).
/// T33b. (red, sibling: the other non-person sources) the same completion driven as the committing user with source import_batch, and as a
///       rule, is refused regulated_action_person_only with one refusal row each; nothing written.
/// T33c. (guard) Eva (a person, qualifications.create) completes the task: 200, the training record written, no refusal row.
/// T33x. (guard, cross-org) Bravo's administrator completing Alpha's task gets the unknown-id 404 body; the task stays open.
///       The PPE training record (pack record type ppe_training) is already person-only (PackRecordService.CreateAsync gate, :107) and pinned
///       by R6PpeTests K-PPE8 - not reproduced, no new test (assumption A5).
/// L33a. (red, assumption A4: document links of a REGULATED-kind document follow the F522 document guard, Documents.cs:568) an API key with
///       documents.view and documents.edit adding a link of the procedure LOTO-PRESS-3 to Press 5 (POST /documents/{id}/links) is refused 403
///       regulated_action_person_only with one refusal row; no link row (today 201).
/// L33b. (red, sibling: the end path) the same key ending the procedure's existing link (POST /documents/{id}/links/{linkId}/end) is refused the
///       same way; the link stays open (today 200).
/// L33c. (guard) the same key linking a plain manual (no regulated kind) is not refused by the guard (SAF23_AC3 pattern).
/// L33x. (guard, cross-org) Bravo's administrator linking Alpha's procedure gets the unknown-document 404 body; no link row.
/// Synthetic data; fixed instants (R12Proc Feb15/Mar1/Apr10/Apr12/Apr20) through R9Clk.Now.
/// </summary>
public sealed class CSETrainingPersonOnlyTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Feb15 = R5.Chi(2027, 2, 15, 9);

    private async Task<HttpClient> KeyClientAsync(R9Calc.Ctx x, params string[] scopes)
    {
        var account = await R6.ServiceAccountAsync(x.AdminA, x.AdminAId, "QA30 gateway " + Hex(4), scopes);
        var key = (string)(await R6.KeyAsync(x.AdminA, account, DateOnly.FromDateTime(Now.UtcDateTime).AddDays(30), scopes))["key"]!;
        var http = Host(fx).CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Add("X-Api-Key", key);
        return http;
    }

    private static async Task<HttpResponseMessage> KeyPostAsync(HttpClient http, string path, object body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        req.Headers.Add(R9Calc.OpHeader, Guid.NewGuid().ToString());
        return await http.SendAsync(req);
    }

    // ================================================================================= training records (T33)

    private sealed record Train(R12Proc.Lib L, Guid Doc, R2Pack.Person Eva, Guid Task);

    /// <summary>LOTO-PRESS-3 revisions 1 (Feb15) and 2 (Mar1) approved; Luis authorized on revision 2; revision 3 drafted Apr10, approved by Dana Apr12: Luis's open task; the clock at Apr20.</summary>
    private async Task<Train> TrainAsync(string key)
    {
        var l = await R12Proc.LibAsync(fx, key, Feb15);
        var (doc, _) = await R12Proc.ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15, R12Proc.Mar1);
        var eva = await R4P.PersonAsync(fx, l.X, "Eva", [l.X.South], "qualifications.view", "qualifications.create", "pack_records.view", "pack_records.create", "documents.view");
        await R12Proc.ScopedAsync(fx, l, l.Luis.Id, doc, 2, "authorized");
        Now = R12Proc.Apr10;
        await R12Proc.DraftAsync(l, doc, "Added IP-3 air drop (QA30)");
        Now = R12Proc.Apr12;
        await R9Calc.OkAsync(await R12Proc.ApproveAsync(fx, l.Dana.Client, doc, 3), "Dana approves revision 3");
        var task = R9Calc.Id((await R12Proc.TasksApiAsync(eva.Client, doc)).Single(t => R9Calc.G(t, "userId") == l.Luis.Id));
        Now = R12Proc.Apr20;
        return new Train(l, doc, eva, task);
    }

    private static Dictionary<string, object?> CompleteBody(Guid? trainer = null) => new()
    {
        ["trainerUserId"] = trainer, ["trainerName"] = trainer is null ? "Integration trainer (QA30)" : null, ["trainedOn"] = "2027-04-20", ["revisionNo"] = null,
    };

    private Task<long> TrainingRecordsAsync(Train t) =>
        fx.CountAsync(t.L.X.Org, "SELECT count(*) FROM app.qualification WHERE user_id = @u AND scope_kind = 'document' AND scope_ref_id = @d AND scope_revision = 3",
            ("u", t.L.Luis.Id), ("d", t.Doc));

    private Task<string> TaskStateAsync(Train t) =>
        fx.AsAppAsync(t.L.X.Org, c => Sql.ScalarAsync<string>(c, "SELECT state FROM app.review_task WHERE id = @t", ("t", t.Task)));

    private async Task NothingWrittenAsync(Train t, string what)
    {
        Assert.True(await TrainingRecordsAsync(t) == 0, $"{what}: no training record on revision 3");
        Assert.Equal("open", await TaskStateAsync(t));
    }

    [Fact] // T33a (red, F1064): an API key with qualifications.create completing Luis's retraining task -> 403 regulated_action_person_only, one refusal row; no training record, the task open (today 200)
    public async Task CSE33_GivenServiceAccountKey_WhenCompletingRetrainingTask_Then403PersonOnly()
    {
        var t = await TrainAsync("c33t");
        using var http = await KeyClientAsync(t.L.X, "qualifications.view", "qualifications.create");
        var seq = await SeqAsync(fx, t.L.X.Org);
        await R9Calc.RefusedAsync(await KeyPostAsync(http, $"{R12Proc.Retraining}/{t.Task}/complete", CompleteBody()), 403, PersonOnly, PersonOnlyText, "T33a: the key completes the task");
        await OneRefusalAsync(fx, t.L.X.Org, seq, "service_account", "T33a: the key completes the task");
        await NothingWrittenAsync(t, "T33a");
    }

    [Fact] // T33b (red, sibling sources): the completion as Eva with source import_batch, and as a rule, is refused regulated_action_person_only with one refusal row each; nothing written (today written)
    public async Task CSE33_GivenImportOrRule_WhenCompletingRetrainingTask_ThenPersonOnly()
    {
        var t = await TrainAsync("c33i");
        foreach (var (kind, actor, source, db) in new[] { (ActorKind.User, t.Eva.Id, "import_batch", "user"), (ActorKind.Rule, Guid.CreateVersion7(), "rule", "rule") })
        {
            var seq = await SeqAsync(fx, t.L.X.Org);
            var ex = await InvokeAsync(t.L.X.Org, kind, actor, source, "ProcedureRetrainingService", "CompleteAsync", CompleteBody(), [t.Task]);
            Assert.True(IsPersonOnly(ex), $"T33b {kind}/{source}: " + Show(ex));
            await OneRefusalAsync(fx, t.L.X.Org, seq, db, $"T33b {kind}/{source} completes the task");
            await NothingWrittenAsync(t, $"T33b {kind}/{source}");
        }
    }

    [Fact] // T33c (guard): Eva (a person) completes the task: 200, the training record written, the task done, no refusal row
    public async Task CSE33_GivenPerson_WhenCompletingRetrainingTask_ThenRecordedNoRefusal()
    {
        var t = await TrainAsync("c33c");
        await R9Calc.OkAsync(await R12Proc.CompleteTaskAsync(t.Eva.Client, t.Task, t.Eva.Id, "2027-04-20"), "T33c: Eva completes Luis's task");
        Assert.Equal(1L, await TrainingRecordsAsync(t));
        Assert.Equal("done", await TaskStateAsync(t));
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, t.L.X.Org, RegulatedRefused));
    }

    [Fact] // T33x (guard, cross-org): Bravo's administrator completing Alpha's task gets the unknown-id 404 body; the task stays open, no training record
    public async Task CSE33_CrossOrg_GivenBravo_WhenCompletingAlphaTask_Then404()
    {
        var t = await TrainAsync("c33tx");
        var bravo = await R12Pack.OrgAsync(fx, "c33tx-bravo", Now);
        var unknown = await NotFoundAsync(await R12Proc.CompleteTaskAsync(bravo.AdminA, Guid.CreateVersion7(), null, "2027-04-20", trainerName: "Bravo trainer"), "Bravo completes a random task");
        Assert.Equal(unknown, await NotFoundAsync(await R12Proc.CompleteTaskAsync(bravo.AdminA, t.Task, null, "2027-04-20", trainerName: "Bravo trainer"), "Bravo completes Alpha's task"));
        await NothingWrittenAsync(t, "T33x");
    }

    // ================================================================================= document links (L33)

    private sealed record Links(R12Proc.Lib L, Guid Doc, Guid Press5, Guid Manual);

    /// <summary>LOTO-PRESS-3 (kind energy_control_procedure, approved Feb15), linked by Marcus to Press 3; Press 5 at South; a plain manual on Press 3.</summary>
    private async Task<Links> LinksAsync(string key)
    {
        var l = await R12Proc.LibAsync(fx, key, Feb15);
        var (doc, _) = await R12Proc.ApprovedAsync(fx, l, "LOTO-PRESS-3", Feb15);
        await R12Rec.CreatedAsync(await R12Proc.LinkAssetAsync(l.Marcus.Client, doc, l.Press3), "Marcus links LOTO-PRESS-3 to Press 3");
        var press5 = await R2Pack.AssetAsync(fx, l.X, l.X.South, "Press 5", "PR5");
        var manual = await R5.DocumentAsync(fx, l.X, l.Press3, "Press 3 operator manual");
        Now = Feb15.AddDays(1);
        return new Links(l, doc, press5, manual);
    }

    private static object LinkBody(Guid target) => new Dictionary<string, object?>
    {
        ["targetKind"] = "asset", ["targetId"] = target, ["linkType"] = "specific", ["locationText"] = "Press room, bay 5",
    };

    private Task<List<string>> LinkRowsAsync(Guid org, Guid doc) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT target_id::text || '|' || (ended_at IS NULL)::text FROM app.document_link WHERE document_id = @d ORDER BY created_at, id", ("d", doc)));

    [Fact] // L33a (red, assumption A4): an API key (documents.edit) linking the procedure to Press 5 -> 403 regulated_action_person_only, one refusal row; no link row (today 201)
    public async Task CSE33_GivenServiceAccountKey_WhenLinkingRegulatedDocument_Then403PersonOnly()
    {
        var d = await LinksAsync("c33l");
        using var http = await KeyClientAsync(d.L.X, "documents.view", "documents.edit");
        var before = await LinkRowsAsync(d.L.X.Org, d.Doc);
        var seq = await SeqAsync(fx, d.L.X.Org);
        await R9Calc.RefusedAsync(await KeyPostAsync(http, $"{R12Proc.Documents}/{d.Doc}/links", LinkBody(d.Press5)), 403, PersonOnly, PersonOnlyText, "L33a: the key links the procedure");
        await OneRefusalAsync(fx, d.L.X.Org, seq, "service_account", "L33a: the key links the procedure");
        Assert.Equal(before, await LinkRowsAsync(d.L.X.Org, d.Doc));
    }

    [Fact] // L33b (red, sibling: the end path): the same key ending the procedure's Press 3 link -> 403 regulated_action_person_only, one refusal row; the link stays open (today 200)
    public async Task CSE33_GivenServiceAccountKey_WhenEndingRegulatedDocumentLink_Then403PersonOnly()
    {
        var d = await LinksAsync("c33e");
        using var http = await KeyClientAsync(d.L.X, "documents.view", "documents.edit");
        var link = await fx.AsAppAsync(d.L.X.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.document_link WHERE document_id = @d AND target_id = @a", ("d", d.Doc), ("a", d.L.Press3)));
        var seq = await SeqAsync(fx, d.L.X.Org);
        await R9Calc.RefusedAsync(await KeyPostAsync(http, $"{R12Proc.Documents}/{d.Doc}/links/{link}/end", new { }), 403, PersonOnly, PersonOnlyText, "L33b: the key ends the link");
        await OneRefusalAsync(fx, d.L.X.Org, seq, "service_account", "L33b: the key ends the link");
        Assert.Equal([$"{d.L.Press3}|true"], await LinkRowsAsync(d.L.X.Org, d.Doc));
    }

    [Fact] // L33c (guard): the same key linking the plain manual (no regulated kind) to Press 5 is not refused by the person-only guard
    public async Task CSE33_GivenServiceAccountKey_WhenLinkingPlainDocument_ThenNotPersonOnly()
    {
        var d = await LinksAsync("c33m");
        // an asset-owned manual is read through its asset (qa30_D_i1: 404 without assets.view), so this key also reads assets
        using var http = await KeyClientAsync(d.L.X, "documents.view", "documents.edit", "assets.view");
        var res = await KeyPostAsync(http, $"{R12Proc.Documents}/{d.Manual}/links", LinkBody(d.Press5));
        var body = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain(PersonOnly, body, StringComparison.Ordinal);
        Assert.True(res.IsSuccessStatusCode, $"L33c: a plain document keeps today's behaviour: {(int)res.StatusCode} {body}");
        Assert.Equal(0L, await R9Calc.AuditAsync(fx, d.L.X.Org, RegulatedRefused));
    }

    [Fact] // L33x (guard, cross-org): Bravo's administrator linking Alpha's procedure gets the unknown-document 404 body; no link row
    public async Task CSE33_CrossOrg_GivenBravo_WhenLinkingAlphaProcedure_Then404()
    {
        var d = await LinksAsync("c33lx");
        var bravo = await R12Pack.OrgAsync(fx, "c33lx-bravo", Now);
        var before = await LinkRowsAsync(d.L.X.Org, d.Doc);
        var unknown = await NotFoundAsync(await R9Calc.OpPostAsync(bravo.AdminA, $"{R12Proc.Documents}/{Guid.CreateVersion7()}/links", LinkBody(d.Press5)), "Bravo links a random document");
        Assert.Equal(unknown, await NotFoundAsync(await R9Calc.OpPostAsync(bravo.AdminA, $"{R12Proc.Documents}/{d.Doc}/links", LinkBody(d.Press5)), "Bravo links Alpha's procedure"));
        Assert.Equal(before, await LinkRowsAsync(d.L.X.Org, d.Doc));
    }
}
