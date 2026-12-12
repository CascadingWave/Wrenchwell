using System.Net;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12Insp;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R3 (QA, red first): SAF-31 deviations and inadequacies (Functional Spec Safety R3 3.4, 5; Addendum S5c; F504: the deviation events
/// are the generic records.packentry.added / records.packentry.status_changed / records.packlink.added with entry_kind deviation in the
/// payload). Contract: R12InspSupport.cs I6, I7. The tile safety.open_deviations is a definition in R3 (F541); the open count is asserted on
/// the certificate and the register. Red today: no deviation routes, no lockout_inspection type.
/// </summary>
public sealed class R3DeviationTests(TestDatabase fx)
{
    private static readonly DateTimeOffset Feb10 = Chi(2027, 2, 10, 13, 30);

    /// <summary>deviations_found yes (spec 3.4 guard: with no, a deviation is refused 422 before certify).</summary>
    private static void Yes(Dictionary<string, object?> f)
    {
        f["deviations_found"] = "yes";
        f["result"] = "deviations_found";
    }

    private static async Task<Guid> RecordedAsync(World w, Guid rec, string text = "Step 6 lockout point missing from procedure", string category = "procedure_inadequacy", Guid? employee = null,
        R2Pack.Person? by = null) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await DeviationAsync((by ?? w.Bao).Client, rec, text, category, employee), "record deviation " + text));

    [Fact] // SAF-31-AC1: D1 recorded and a work-order follow-up: a corrective work order on Press 4, a work_order link role corrective, deviations_found yes, the entry and link events
    public async Task SAF31_AC1_GivenDeviation_WhenWorkOrderFollowUp_ThenCorrectiveOrderLinked()
    {
        var w = await WorldAsync(fx, "d-ac1");
        var rec = await RecordAsync(w, Feb10, Yes);
        var d1 = await RecordedAsync(w, rec);
        var fu = await R12Rec.CreatedAsync(await FollowUpAsync(w.Bao.Client, rec, d1, "work_order"), "work-order follow-up");
        var wo = R9Calc.G(fu, "workOrderId")!.Value;
        Assert.Contains($"work_order|{wo}|corrective", await LinkRowsAsync(fx, w.Org, rec));
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order_asset WHERE work_order_id = @w AND asset_id = @a", ("w", wo), ("a", w.Press4)));
        Assert.Equal("yes", R2Pack.Field(await R2Pack.GetAsync(w.Bao.Client, rec), "deviations_found"));
        Assert.Equal(1L, await AuditNamingAsync(fx, w.Org, R12Rec.EntryAdded, d1));
        Assert.True(await AuditNamingAsync(fx, w.Org, R12Rec.LinkAdded, wo) >= 1, "records.packlink.added names the corrective order");
    }

    [Fact] // SAF-31-AC2: D2 (employee knowledge, Greg) with a retraining follow-up assigned to Lena: a safety.deviation_retraining task on the record assigned to Lena, linked review_task; Lena completing it writes Greg's training record on ECP-014 revision 1
    public async Task SAF31_AC2_GivenEmployeeDeviation_WhenRetrainingFollowUp_ThenTaskAndTrainingRecord()
    {
        var w = await WorldAsync(fx, "d-ac2");
        var lena = await R4P.PersonAsync(fx, w.X, "Lena", [w.X.South], "pack_records.view", "reviews.view", "reviews.approve", "qualifications.view", "qualifications.create");
        var rec = await RecordAsync(w, Feb10, Yes);
        await R9Calc.RefusedAsync(await DeviationAsync(w.Bao.Client, rec, "Greg used step order from revision 0", "employee_knowledge_or_use", null), 422, null, null, "employee category without the employee");
        var d2 = await RecordedAsync(w, rec, "Greg used step order from revision 0", "employee_knowledge_or_use", w.Greg.Id);
        await R9Calc.RefusedAsync(await FollowUpAsync(w.Bao.Client, rec, d2, "retraining"), 422, null, null, "retraining without an assignee");
        var fu = await R12Rec.CreatedAsync(await FollowUpAsync(w.Bao.Client, rec, d2, "retraining", lena.Id), "retraining follow-up");
        var task = R9Calc.G(fu, "reviewTaskId")!.Value;
        Assert.Equal(1L, await fx.CountAsync(w.Org, """
            SELECT count(*) FROM app.review_task t JOIN app.review_task_template tt ON tt.id = t.template_id
            WHERE t.id = @t AND tt.code = @c AND t.subject_kind = 'pack_record' AND t.subject_id = @r AND t.assignee_user_id = @u
            """, ("t", task), ("c", RetrainingTemplate), ("r", rec), ("u", lena.Id)));
        Assert.Contains($"review_task|{task}|", await LinkRowsAsync(fx, w.Org, rec));
        Now = Chi(2027, 2, 20, 9);
        await R9Calc.OkAsync(await R9Calc.OpPostAsync(lena.Client, $"{ReviewTasks}/{task}/complete", new { outcome = "Retrained on revision 1 step order (QA)" }), "Lena completes");
        Assert.Equal(1L, await fx.CountAsync(w.Org, """
            SELECT count(*) FROM app.qualification q WHERE q.user_id = @u AND q.scope_kind = 'document' AND q.scope_ref_id = @d AND q.scope_revision = 1 AND q.issued_on = DATE '2027-02-20'
            """, ("u", w.Greg.Id), ("d", w.Doc)));
    }

    [Fact] // SAF-31-AC3: with D1 open the certify succeeds; the certificate states 1 open; Priti accepts D1 on 2027-03-05 after the lock (post_lock); the locked fields never changed
    public async Task SAF31_AC3_GivenOpenDeviation_WhenCertifiedThenAccepted_ThenAllowedAndFieldsUnchanged()
    {
        var w = await WorldAsync(fx, "d-ac3");
        var rec = await RecordAsync(w, Feb10, Yes);
        var d1 = await RecordedAsync(w, rec);
        await R3Sig.SignOkAsync(fx, w.Alice, rec, 1, what: "Alice acknowledges");
        Now = Chi(2027, 2, 10, 15, 42);
        await R3Sig.SignOkAsync(fx, w.Bao, rec, 2, what: "Bao certifies with D1 open");
        var fields = (await R2Pack.GetAsync(w.Bao.Client, rec))["fields"]!.ToJsonString();
        var cert = await R9Calc.OkAsync(await w.Priti.Client.GetAsync($"{RecordPath(rec)}/certificate"), "certificate");
        Assert.Equal("1", R9Calc.S(cert, "openDeviationsAtCertification"));

        Now = Chi(2027, 3, 5, 9);
        await R9Calc.OkAsync(await ResolveAsync(w.Priti.Client, rec, d1, "accepted", "Interim signage fitted, revision 2 due by 2027-04-30"), "Priti accepts D1 after the lock");
        Assert.Equal($"{d1}|accepted", (await DeviationRowsAsync(fx, w.Org, rec)).Single());
        Assert.Equal(fields, (await R2Pack.GetAsync(w.Bao.Client, rec))["fields"]!.ToJsonString());
        Assert.Equal("locked", (await R12Rec.LockRowAsync(fx, w.Org, rec)).Status);
    }

    [Fact] // SAF-31 Design guard: with deviations_found no a deviation is refused 422 before certify; deviations_found yes with no deviation entry is 422 required_fields_missing at certify
    public async Task SAF31_GivenDeviationsFoundGuard_WhenRecordingOrCertifying_Then422()
    {
        var w = await WorldAsync(fx, "d-guard");
        var no = await RecordAsync(w, Feb10);
        await R9Calc.RefusedAsync(await DeviationAsync(w.Bao.Client, no, "Step 6 lockout point missing from procedure"), 422, null, null, "a deviation while deviations_found is no");
        Assert.Empty(await DeviationRowsAsync(fx, w.Org, no));
        var yes = await RecordAsync(w, Feb10, Yes);
        await R3Sig.SignOkAsync(fx, w.Alice, yes, 1, what: "Alice acknowledges");
        await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, w.Bao, yes, 2), 422, R12Rec.RequiredMissing, null, "certify yes without a deviation entry");
    }

    [Fact] // SAF-31-AC4: accepted without approve 403 (text); closed with "ok" 422 reason_required (text); closed with a reason 200; a second resolve 409 deviation_already_resolved
    public async Task SAF31_AC4_GivenResolveNegatives_WhenResolving_ThenRefusals()
    {
        var w = await WorldAsync(fx, "d-ac4");
        var rec = await CertifiedAsync(fx, w, Feb10);
        var d1 = await RecordedAsync(w, rec);
        await R9Calc.RefusedAsync(await ResolveAsync(w.Bao.Client, rec, d1, "accepted", "Signage is enough"), 403, null, "Accepting a deviation needs the approve right.", "accept without approve");
        await R9Calc.RefusedAsync(await ResolveAsync(w.Bao.Client, rec, d1, "closed", "ok"), 422, ReasonRequired, "Give a reason of at least 3 characters.", "a 2-character reason");
        await R9Calc.OkAsync(await ResolveAsync(w.Bao.Client, rec, d1, "closed", "Procedure step 6 added in revision 2 draft"), "Bao closes D1");
        await R9Calc.RefusedAsync(await ResolveAsync(w.Priti.Client, rec, d1, "accepted", "Accept as well"), 409, AlreadyResolved, null, "resolve again");
        Assert.Equal($"{d1}|closed", (await DeviationRowsAsync(fx, w.Org, rec)).Single());
    }

    [Fact] // SAF-31-AC4 / S27: a rule recording a deviation on the regulated record is refused 403 regulated_action_person_only with one refusal row; nothing stored
    public async Task SAF31_AC4_GivenRule_WhenRecordsDeviation_ThenPersonOnly()
    {
        var w = await WorldAsync(fx, "d-rule");
        var rec = await RecordAsync(w, Feb10, Yes);
        var seq = await R12Rec.SeqAsync(fx, w.Org);
        var ex = await R12Rec.InvokeAsync(w.Org, ActorKind.Rule, Guid.CreateVersion7(), "rule", "PackRecordEntryService", "AddAsync",
            R12Rec.EntryBody("deviation", new() { ["description"] = "Rule-detected deviation", ["category"] = "other" }), [rec]);
        Assert.True(R12Rec.IsPersonOnly(ex), "rule deviation: " + R12Rec.Show(ex));
        await R12Rec.OneRefusalAsync(fx, w.Org, seq, "rule", "rule records a deviation");
        Assert.Empty(await DeviationRowsAsync(fx, w.Org, rec));
    }

    [Fact] // SAF-31-AC5: POST deviations and GET as Bravo's administrator and as an Alpha user outside Plant 1: 404 (unknown-id body), nothing stored; NC1 Bao records (201)
    public async Task SAF31_AC5_GivenOtherOrgOrSite_WhenDeviationPosted_Then404()
    {
        var w = await WorldAsync(fx, "d-ac5");
        var rec = await RecordAsync(w, Feb10, Yes);
        var bravo = await R12Pack.OrgAsync(fx, "d-ac5-bravo", Now);
        foreach (var c in new[] { bravo.AdminA, w.X.OutOfSite })
        {
            var unknown = await R12Rec.NotFoundAsync(await DeviationAsync(c, Guid.CreateVersion7(), "Probe"), "random record");
            Assert.Equal(unknown, await R12Rec.NotFoundAsync(await DeviationAsync(c, rec, "Probe"), "someone else's record"));
            Assert.Equal(await R12Rec.UnknownRecordAsync(c), await R12Rec.NotFoundAsync(await c.GetAsync(RecordPath(rec)), "GET someone else's record"));
        }

        Assert.Empty(await DeviationRowsAsync(fx, w.Org, rec));
        Assert.Equal(HttpStatusCode.Created, (await DeviationAsync(w.Bao.Client, rec, "Step 6 lockout point missing from procedure")).StatusCode);
    }

    [Fact] // SAF-31-AC6: the work-order follow-up sent twice with one operation id: one work order, one link, the replay answers the same order
    public async Task SAF31_AC6_GivenSameOperationId_WhenFollowUpTwice_ThenOneOrder()
    {
        const string op = "0192f0aa-3100-7000-8000-000000000001";
        var w = await WorldAsync(fx, "d-ac6");
        var rec = await RecordAsync(w, Feb10, Yes);
        var d1 = await RecordedAsync(w, rec);
        var a = await R12Rec.CreatedAsync(await FollowUpAsync(w.Bao.Client, rec, d1, "work_order", op: op), "first");
        var b = await R12Rec.CreatedAsync(await FollowUpAsync(w.Bao.Client, rec, d1, "work_order", op: op), "replay");
        Assert.Equal(R9Calc.G(a, "workOrderId"), R9Calc.G(b, "workOrderId"));
        Assert.Single(await LinkRowsAsync(fx, w.Org, rec), l => l.StartsWith("work_order|", StringComparison.Ordinal));
    }

    [Fact] // SAF-31-AC6: when the link event cannot be written the follow-up fails: no work order, no link
    public async Task SAF31_AC6_GivenAuditFailure_WhenFollowUp_ThenNothing()
    {
        var w = await WorldAsync(fx, "d-ac6f");
        var rec = await RecordAsync(w, Feb10, Yes);
        var d1 = await RecordedAsync(w, rec);
        var orders = await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order");
        var res = await R9Calc.WithAuditRefusedAsync(fx, w.Org, R12Rec.LinkAdded, () => FollowUpAsync(w.Bao.Client, rec, d1, "work_order"));
        Assert.False(res.IsSuccessStatusCode);
        Assert.Equal(orders, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.work_order"));
        Assert.DoesNotContain(await LinkRowsAsync(fx, w.Org, rec), l => l.StartsWith("work_order|", StringComparison.Ordinal));
    }
}
