using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run12.R12R6;
using static Wrenchwell.Tests.Integration.Run12.R6Ppe;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R6 PPE helpers (QA26). Area seams (merged into R12R6Support.cs as K-PPE1..K-PPE8):
/// K-PPE1. ppe_hazard_assessment (pack safety_ppe, regulated): fields assessed_on date (required at certify), assessed_through date,
///         workplace_note text max 200, attached_document document_ref, reassess_by date (computed, read only); the workplace is siteId +
///         locationNodeId; title default "Certification of hazard assessment" (layout title_default: a create without a title gets it); one
///         required slot 1 meaning certified; locks on signing (F501: status locked, closed_at, sealed_regulated, one records.packrecord.closed).
/// K-PPE2. ppe_training (pack safety_ppe, regulated): employee user_ref (required at certify), trained_on date (required), ppe_required,
///         when_required, wear_and_care, limitations (text max 500), understanding_demonstrated bool must_be_true (required at certify),
///         trainer_note text max 300; one required slot 1 meaning recorded; locks on signing. understanding_demonstrated false at the final
///         signature answers 422 required_fields_missing naming the field (F503 read over the entry's fields_invalid; QA26 assumption 6).
/// K-PPE3. Reassessment (SAF-07a, S20): an organization rule value ppe_reassess_months in rule set "safety.ppe" (no shipped value), set through
///         POST /rules/drafts by administrator A and approved by administrator B (creator cannot approve), basis company_policy, citation
///         "customer policy". At the lock the follow-up service creates ONE review task of template ppe_reassessment (subject pack_record, the
///         record) due assessed_through (else assessed_on) + months, site-local; the task view (GET /reviews/tasks/{id}) shows "customer
///         policy"; the record field reassess_by holds the due date; one records.packfollowup.created; the warn lead (30 days) notifies on the
///         lead date through ReminderJobs (app.notification subject_record_id = the record). Unset value: no task and the record view carries
///         "No reassessment interval set (customer policy)".
/// K-PPE4. Retention status: GET /pack-records/{id}/retention (pack_records.view) answers {text, retainUntil}; for a type whose retention is
///         "none stated" text = "No period stated by the source; kept until you set one" and retainUntil null; no rules.retention_stamp row.
/// K-PPE5. Retraining trigger (SAF-62 AC3): POST /reviews/tasks gains the additive body fields templateCode (ppe_retraining), triggerCode
///         (workplace_change | ppe_type_change | inadequacy_shown, pack data) and reason (10 to 500); templateId stays accepted (the test sends
///         both). One task per call on the employee's latest recorded ppe_training record (subjectKind pack_record); the task view carries the
///         trigger code and the reason; the due clock from the template (dueLocalDate set). Completing such a task (POST .../complete) while no
///         newer ppe_training record of the employee is linked answers 409 retraining_record_required "Record the new PPE training before
///         closing this task." Replay of the same X-Client-Operation-Id answers 200 with the same task; audit reviews.task.created.
/// K-PPE6. Run 12 R6 (Developer ruling F914): a subject that is unknown, hidden or of another organization on POST /reviews/tasks keeps the
///         existing 422 answer (R1FixExtraTests contract), with the SAME body (traceId removed) for all three - no existence oracle.
/// K-PPE7. Self-view: Sam (pack_records.view at Plant 1 through a QA role) reads his own training record (200, same fields).
/// K-PPE8. Person-only (K3): PackRecordService.CreateAsync and RecordSignatureService.SignAsync refuse AI, rule and service-account actors on
///         the PPE types with exactly one records.regulatedaction.refused row and no signature.
/// </summary>
public static class R6Ppe
{
    public const string ReassessTemplate = "ppe_reassessment";
    public const string RetrainingTemplate = "ppe_retraining";
    public const string RuleSet = "safety.ppe";
    public const string RuleKey = "ppe_reassess_months";
    public const string Title = "Certification of hazard assessment";
    public const string NoInterval = "No reassessment interval set (customer policy)";
    public const string KeepText = "No period stated by the source; kept until you set one";
    public const string RetrainingRequired = "retraining_record_required";
    public const string RetrainingRequiredText = "Record the new PPE training before closing this task.";
    public const string TaskCreated = "reviews.task.created";

    /// <summary>2027-02-01 09:00 Chicago: the assessment record is created.</summary>
    public static readonly DateTimeOffset Feb1 = Chi(2027, 2, 1, 9);

    /// <summary>2027-02-01 09:20 Chicago: Dana certifies.</summary>
    public static readonly DateTimeOffset Feb1Sign = Chi(2027, 2, 1, 9, 20);

    public static readonly DateTimeOffset Mar2 = Chi(2027, 3, 2, 9);

    public static Dictionary<string, object?> AssessmentFields(string? assessedOn = "2027-01-25", string? through = "2027-01-27", Guid? doc = null)
    {
        var f = new Dictionary<string, object?>();
        if (assessedOn is not null) f["assessed_on"] = assessedOn;
        if (through is not null) f["assessed_through"] = through;
        if (doc is { } d) f["attached_document"] = d.ToString();
        return f;
    }

    public static Dictionary<string, object?> AssessmentBody(World w, Dictionary<string, object?> fields, Guid? area = null) =>
        Body(PpeAssessment, w.Plant1, Title, fields, location: area);

    public static Dictionary<string, object?> TrainingFields(Guid employee, bool understood = true) => new()
    {
        ["employee"] = employee.ToString(), ["trained_on"] = "2027-03-02", ["ppe_required"] = "Safety glasses, cut-resistant gloves",
        ["when_required"] = "Grinding and bandsaw work", ["wear_and_care"] = "Inspect lenses before each shift; wash gloves",
        ["limitations"] = "Gloves do not protect against heat", ["understanding_demonstrated"] = understood ? "true" : "false",
    };

    public static Dictionary<string, object?> TrainingBody(World w, Guid employee, bool understood = true, string title = "PPE training") =>
        Body(PpeTraining, w.Plant1, title, TrainingFields(employee, understood));

    /// <summary>The PPE assessment world: Press Hall (area at Plant 1), an asset and the worksheet document (revision 1).</summary>
    public sealed record Ppe(World W, Guid PressHall, Guid Doc);

    public static async Task<Ppe> PpeWorldAsync(TestDatabase fx, string key)
    {
        var w = await WorldAsync(fx, key);
        var hall = await fx.LocationAsync(w.Org, w.Plant1, "Press Hall");
        var asset = await R2Pack.AssetAsync(fx, w.X, w.Plant1, "Press 4", "PR4" + Hex(3).ToUpperInvariant());
        var doc = await R5.DocumentAsync(fx, w.X, asset, "PPE assessment worksheet");
        return new Ppe(w, hall, doc);
    }

    /// <summary>AC1: Dana creates the assessment on 2027-02-01 and certifies at 09:20; the record id.</summary>
    public static async Task<Guid> CertifiedAsync(TestDatabase fx, Ppe p, string? op = null)
    {
        Now = Feb1;
        var rec = await CreatedIdAsync(p.W.Dana.Client, AssessmentBody(p.W, AssessmentFields(doc: p.Doc), p.PressHall), "Dana creates the assessment", op);
        Now = Feb1Sign;
        await R3Sig.SignOkAsync(fx, p.W.Dana, rec, 1, what: "Dana certifies (slot 1)");
        return rec;
    }

    /// <summary>K-PPE3: the organization value safety.ppe / ppe_reassess_months drafted by administrator A and approved by administrator B.</summary>
    public static async Task ReassessMonthsAsync(World w, decimal months)
    {
        var draft = new
        {
            name = RuleSet, effectiveFrom = "2027-01-04", sourceCitation = "customer policy", basis = "company_policy",
            values = new[] { new { key = RuleKey, number = (decimal?)months, @bool = (bool?)null, text = (string?)null, date = (string?)null, json = (string?)null, unit = "months", citation = "customer policy" } },
        };
        var made = await R9Calc.OkAsync(await w.Alex.PostAsync($"{R12R6.V1}/rules/drafts", draft), "Alex drafts safety.ppe_reassess_months");
        await R9Calc.OkAsync(await w.X.AdminB.PostAsync($"{R12R6.V1}/rules/versions/{(string)made["id"]!}/approve", null), "administrator B approves the value");
    }

    public static Task<List<string>> TasksAsync(TestDatabase fx, Guid org, Guid rec, string template) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT t.id::text FROM app.review_task t JOIN app.review_task_template tt ON tt.org_id = t.org_id AND tt.id = t.template_id
            WHERE tt.code = @c AND t.subject_kind = 'pack_record' AND t.subject_id = @r ORDER BY t.created_at
            """, ("c", template), ("r", rec)));

    public static Task<long> TemplateTasksAsync(TestDatabase fx, Guid org, string template) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.review_task t JOIN app.review_task_template tt ON tt.org_id = t.org_id AND tt.id = t.template_id WHERE tt.code = @c", ("c", template));

    public static async Task<Guid?> TemplateIdAsync(TestDatabase fx, Guid org, string code)
    {
        var ids = await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.review_task_template WHERE code = @c", ("c", code)));
        return ids.Count == 1 ? Guid.Parse(ids[0]) : null;
    }

    public static Dictionary<string, object?> TaskBody(Guid? templateId, Guid site, Guid subject, string trigger = "ppe_type_change",
        string reason = "Face shields replaced by model FS-2 on press line") => new()
    {
        ["templateId"] = templateId, ["templateCode"] = RetrainingTemplate, ["siteId"] = site, ["subjectKind"] = "pack_record", ["subjectId"] = subject,
        ["triggerCode"] = trigger, ["reason"] = reason,
    };

    /// <summary>F914: the answer is 422; its body with the traceId removed.</summary>
    public static async Task<string> Unprocessable(HttpResponseMessage res, string what)
    {
        var body = await res.Content.ReadAsStringAsync();
        Assert.True((int)res.StatusCode == 422, $"{what}: expected 422, got {(int)res.StatusCode}: {body}");
        return System.Text.RegularExpressions.Regex.Replace(body, @"""traceId""\s*:\s*""[^""]*""", @"""traceId"":""""");
    }

    public static Task<HttpResponseMessage> PostTaskAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, R9Clk.ReviewTasks, body, op);

    public static Task<long> NoticesAboutAsync(TestDatabase fx, Guid org, Guid rec) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.notification WHERE subject_record_id = @r", ("r", rec));

    public static Task<long> StampsAsync(TestDatabase fx, Guid org, Guid rec) =>
        fx.CountAsync(org, "SELECT count(*) FROM rules.retention_stamp WHERE record_id = @r", ("r", rec));

    /// <summary>The training people: Lee (trainer: reviews view/create + Authorized Employee at Plant 1), Priti (second trainer), Sam
    /// (pack_records.view at Plant 1), Kim (employee), Dana (reviews view/create/approve, pack_records.view + Safety Coordinator at Plant 1).</summary>
    public sealed record Trn(World W, R2Pack.Person Lee, R2Pack.Person Priti, R2Pack.Person Sam, R2Pack.Person Kim, R2Pack.Person DanaRev);

    public static async Task<Trn> TrainingWorldAsync(TestDatabase fx, string key)
    {
        var w = await WorldAsync(fx, key);
        var lee = await R4P.PersonAsync(fx, w.X, "Lee", [w.Plant1], "reviews.view", "reviews.create");
        await GrantAsync(w.X, lee, AuthorizedEmployee, w.Plant1);
        var priti = await R4P.PersonAsync(fx, w.X, "Priti", [w.Plant1], "reviews.view");
        await GrantAsync(w.X, priti, AuthorizedEmployee, w.Plant1);
        var sam = await R4P.PersonAsync(fx, w.X, "Sam", [w.Plant1], "pack_records.view");
        var kim = await R2Pack.BaselinePersonAsync(fx, w.X, BaselineRoles.Technician, "Kim", w.Plant1);
        var dana = await R4P.PersonAsync(fx, w.X, "DanaR", [w.Plant1], "reviews.view", "reviews.create", "reviews.approve", "pack_records.view");
        await GrantAsync(w.X, dana, SafetyCoordinator, w.Plant1);
        return new Trn(w, lee, priti, sam, kim, dana);
    }

    /// <summary>Lee records the training of <paramref name="employee"/> on 2027-03-02 (created and signed: locked).</summary>
    public static async Task<Guid> RecordedTrainingAsync(TestDatabase fx, Trn t, R2Pack.Person employee)
    {
        Now = Mar2;
        var rec = await CreatedIdAsync(t.Lee.Client, TrainingBody(t.W, employee.Id, title: "PPE training " + employee.Name), $"Lee creates the training of {employee.Name}");
        Now = Mar2.AddMinutes(10);
        await R3Sig.SignOkAsync(fx, t.Lee, rec, 1, what: $"Lee records the training of {employee.Name}");
        return rec;
    }
}

/// <summary>
/// Run 12 R6 (QA26, red first): SAF-07 PPE hazard-assessment certification and SAF-62 PPE training record (Functional Spec Safety R6 2, 3, 5;
/// Addendum S5, S20, S22, S23, S27; forks F501, F502, F503, F537). Contract: R12R6Support.cs K1 to K7 and R6Ppe K-PPE1 to K-PPE8. Red today: no
/// safety_ppe content (record types ppe_hazard_assessment, ppe_training), no reassessment follow-up, no retraining trigger fields, no retention
/// status route.
/// </summary>
public sealed class R6PpeTests(TestDatabase fx)
{
    // ============================================================================ SAF-07

    [Fact] // SAF-07-AC1: Dana creates the assessment for Press Hall (assessed 2027-01-25..27, worksheet attached) and certifies at 09:20 CT: locked (Certified), title, site, area, dates, document, one signature by Dana (database clock), sealed_regulated; created + packsignature.signed + closed
    public async Task SAF07_AC1_GivenAssessment_WhenCertified_ThenLockedWithFieldsAndAudit()
    {
        var p = await PpeWorldAsync(fx, "07ac1");
        var rec = await CertifiedAsync(fx, p);
        var db = await R12Rec.DbNowAsync(fx);
        var row = await R12Rec.LockRowAsync(fx, p.W.Org, rec);
        Assert.True(row.Status == "locked" && row.Closed && row.Sealed, $"certified = locked, closed and sealed_regulated (F501): {row}");
        var view = await R2Pack.GetAsync(p.W.Dana.Client, rec);
        Assert.Equal(Title, R9Calc.S(view, "title"));
        Assert.Equal(p.W.Plant1.ToString(), R9Calc.S(view, "siteId"));
        Assert.Equal(p.PressHall.ToString(), R9Calc.S(view, "locationNodeId"));
        Assert.Equal("2027-01-25", R2Pack.Field(view, "assessed_on"));
        Assert.Equal("2027-01-27", R2Pack.Field(view, "assessed_through"));
        Assert.Equal(p.Doc.ToString(), R2Pack.Field(view, "attached_document"));
        var sigs = await fx.AsAppAsync(p.W.Org, c => Sql.RowsAsync(c, "SELECT signer_user_id::text, signed_at FROM app.record_signature WHERE pack_record_id = @r", ("r", rec)));
        Assert.Single(sigs);
        Assert.StartsWith(p.W.Dana.Id.ToString(), sigs[0], StringComparison.Ordinal);
        var signedAt = await fx.AsAppAsync(p.W.Org, c => Sql.ScalarAsync<DateTime>(c, "SELECT signed_at FROM app.record_signature WHERE pack_record_id = @r", ("r", rec)));
        R12Rec.IsDbClock(new DateTimeOffset(DateTime.SpecifyKind(signedAt, DateTimeKind.Utc)), db, Feb1Sign, "signed_at");
        Assert.Equal(1L, await AuditCountAsync(fx, p.W.Org, PackCreated, rec));
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, p.W.Org, SignatureSigned, rec));
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, p.W.Org, PackClosed, rec));
    }

    [Fact] // SAF-07-AC2 (F501, F503): edit of the certified record 409 record_locked; reopen 409 record_sealed_regulated; signing a draft without assessed_on 422 required_fields_missing naming it; an addendum (reason) moves assessed_through to 2027-01-28 on /effective while the stored field stays 2027-01-27
    public async Task SAF07_AC2_GivenCertified_WhenEditedReopenedOrIncompleteSigned_ThenAddendumOnly()
    {
        var p = await PpeWorldAsync(fx, "07ac2");
        var rec = await CertifiedAsync(fx, p);
        var view = await R2Pack.GetAsync(p.W.Dana.Client, rec);
        var seq = await SeqAsync(fx, p.W.Org);
        await R9Calc.RefusedAsync(await R2Pack.PatchAsync(p.W.Dana.Client, rec, new() { ["assessed_through"] = "2027-01-28" }, R2Pack.RowVersion(view)), 409, RecordLocked, R12Rec.RecordLockedText,
            "edit of the certified record");
        // Run 12 R6 (QA set-up fix, B28): the reopen is sent by administrator A: POST /pack-records/{id}/reopen needs pack_records.administer
        // (pinned by Run9RoundR2Tests), which Dana's Safety Coordinator template does not grant, so her call stops at the route (403) before the
        // seal is decided; the assertion (409 record_sealed_regulated) is unchanged
        await R9Calc.RefusedAsync(await R2Pack.ReopenAsync(p.W.Alex, rec), 409, SealedRegulated, null, "reopen of the certified record");
        Assert.DoesNotContain(await AuditSinceAsync(fx, p.W.Org, seq), r => r.StartsWith("records.packrecord.updated", StringComparison.Ordinal));

        var draft = await CreatedIdAsync(p.W.Dana.Client, AssessmentBody(p.W, AssessmentFields(assessedOn: null), p.PressHall), "a draft without assessed_on");
        Now = Feb1Sign.AddMinutes(5);
        var body = await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, p.W.Dana, draft, 1), 422, RequiredMissing, null, "certify without assessed_on");
        Assert.Contains("assessed_on", body, StringComparison.Ordinal);
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, p.W.Org, draft));

        await R9Calc.OkAsync(await R2Pack.AddendumAsync(p.W.Dana.Client, rec, "assessed_through", "2027-01-28", "Assessment end date corrected"), "the addendum");
        Assert.Equal("2027-01-28", R2Pack.Field(await R2Pack.EffectiveAsync(p.W.Dana.Client, rec), "assessed_through"));
        Assert.Equal("2027-01-27", R2Pack.Field(await R2Pack.GetAsync(p.W.Dana.Client, rec), "assessed_through"));
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, p.W.Org, AddendumAdded, rec));
    }

    [Fact] // SAF-07-AC3: with ppe_reassess_months 12 (customer policy) the certification creates ONE reassessment task due 2028-01-27 labelled customer policy, reassess_by 2028-01-27, the 30-day reminder on 2027-12-28 (not 12-27), one records.packfollowup.created; no shipped number; organization Charlie without the value: no task and the "not set" text
    public async Task SAF07_AC3_GivenReassessValue_WhenCertified_ThenCustomerPolicyTask()
    {
        var p = await PpeWorldAsync(fx, "07ac3");
        await ReassessMonthsAsync(p.W, 12);
        var rec = await CertifiedAsync(fx, p);
        var tasks = await TasksAsync(fx, p.W.Org, rec, ReassessTemplate);
        Assert.True(tasks.Count == 1, $"one reassessment task on the record, found {tasks.Count}");
        // Run 12 R6 (QA set-up fix, B28): the task is read by administrator A: GET /reviews/tasks/{id} needs reviews.view, which neither Dana's
        // Technician baseline nor the Safety Coordinator template grants (widening the shipped template is a roles ruling, not this round's);
        // the assertions on the task view are unchanged
        var task = await R9Calc.OkAsync(await p.W.Alex.GetAsync($"{R9Clk.ReviewTasks}/{tasks[0]}"), "GET the reassessment task");
        Assert.Equal("2028-01-27", R9Calc.S(task, "dueLocalDate"));
        Assert.Contains("customer policy", task.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("2028-01-27", R2Pack.Field(await R2Pack.GetAsync(p.W.Dana.Client, rec), "reassess_by"));
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, p.W.Org, FollowUpCreated, rec));

        await JobAsync("ReminderJobs", p.W.Org, Chi(2027, 12, 27, 12));
        Assert.Equal(0L, await NoticesAboutAsync(fx, p.W.Org, rec));
        await JobAsync("ReminderJobs", p.W.Org, Chi(2027, 12, 28, 12));
        Assert.True(await NoticesAboutAsync(fx, p.W.Org, rec) >= 1, "the 30-day lead reminder goes out on 2027-12-28 (site local)");

        foreach (var set in Shipped("ruleSets"))
        foreach (var v in set.TryGetProperty("values", out var vals) ? vals.EnumerateArray() : Enumerable.Empty<JsonElement>())
        {
            if (v.TryGetProperty("key", out var k) && (k.GetString() ?? string.Empty).Contains(RuleKey, StringComparison.Ordinal))
                Assert.True(!v.TryGetProperty("value", out var val) || val.ValueKind == JsonValueKind.Null, "no reassessment number is shipped (customer policy)");
        }

        var charlie = await PpeWorldAsync(fx, "07ac3c");
        var rec2 = await CertifiedAsync(fx, charlie);
        Assert.Empty(await TasksAsync(fx, charlie.W.Org, rec2, ReassessTemplate));
        Assert.Contains(NoInterval, (await R2Pack.GetAsync(charlie.W.Dana.Client, rec2)).ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // SAF-07-AC4 (K4): Bravo's administrator (no safety_ppe) and the Alpha administrator outside Plant 1 get the unknown-id 404 on GET and the unknown-type 404 on create, see no row; NC1 Dana reads (200), NC2 Dana creates (201)
    public async Task SAF07_AC4_GivenCertified_WhenBravoOrOutOfSite_Then404AndNc()
    {
        var p = await PpeWorldAsync(fx, "07ac4");
        var rec = await CertifiedAsync(fx, p);
        var bravo = await BravoAsync(fx, "07ac4");
        var before = await RecordsOfTypeAsync(fx, p.W.Org, PpeAssessment);
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (p.W.X.OutOfSite, "out of site") })
        {
            await SameAsUnknownAsync(c, await GetAsync(c, rec), $"{who} reads the assessment");
            var unknownCreate = await R2Pack.UnknownTypeCreateBodyAsync(c, p.W.Plant1);
            Assert.Equal(unknownCreate, await R12Rec.NotFoundAsync(await CreateAsync(c, AssessmentBody(p.W, AssessmentFields(), p.PressHall)), $"{who} creates an assessment"));
            var list = await BodyAsync(await c.GetAsync($"{PackRecords}?type={PpeAssessment}"));
            Assert.DoesNotContain(rec.ToString(), list, StringComparison.Ordinal);
        }

        Assert.Equal(before, await RecordsOfTypeAsync(fx, p.W.Org, PpeAssessment));
        await R9Calc.OkAsync(await GetAsync(p.W.Dana.Client, rec), "NC1: Dana reads the record");
        Assert.Equal(201, (int)(await CreateAsync(p.W.Dana.Client, AssessmentBody(p.W, AssessmentFields(), p.PressHall))).StatusCode);
    }

    [Fact] // SAF-07-AC5 (K5): the create sent twice with 0192f0aa-7007-...-007 -> one record, one records.packrecord.created, 201 then 200 same id; with the audit refused no pack_record
    public async Task SAF07_AC5_GivenReplayAndAuditFailure_WhenCreated_ThenOneRecordOrNone()
    {
        var p = await PpeWorldAsync(fx, "07ac5");
        Now = Feb1;
        var failed = await R9Calc.WithAuditRefusedAsync(fx, p.W.Org, PackCreated, () => CreateAsync(p.W.Dana.Client, AssessmentBody(p.W, AssessmentFields(), p.PressHall)));
        Assert.False(failed.IsSuccessStatusCode, "the create fails with its audit row");
        Assert.Equal(0L, await RecordsOfTypeAsync(fx, p.W.Org, PpeAssessment));

        const string op = "0192f0aa-7007-7000-8000-000000000007";
        var first = await CreateAsync(p.W.Dana.Client, AssessmentBody(p.W, AssessmentFields(), p.PressHall), op);
        var again = await CreateAsync(p.W.Dana.Client, AssessmentBody(p.W, AssessmentFields(), p.PressHall), op);
        Assert.Equal(201, (int)first.StatusCode);
        Assert.Equal(200, (int)again.StatusCode);
        var id = R9Calc.Id(await R9Calc.OkAsync(first, "first"));
        Assert.Equal(id, R9Calc.Id(await R9Calc.OkAsync(again, "replay")));
        Assert.Equal(1L, await RecordsOfTypeAsync(fx, p.W.Org, PpeAssessment));
        Assert.Equal(1L, await AuditCountAsync(fx, p.W.Org, PackCreated, id));
    }

    [Theory] // SAF-07-AC6 (F502, K3): an AI, a rule and a service account signing a draft (and creating one) -> 403 regulated_action_person_only, exactly one records.regulatedaction.refused with the actor kind, no signature; the certified record (no period set) reads "No period stated by the source; kept until you set one" and has no retain_until stamp
    [InlineData(ActorKind.Ai, "ai", "ai")]
    [InlineData(ActorKind.Rule, "rule", "rule")]
    [InlineData(ActorKind.ServiceAccount, "api", "service_account")]
    public async Task SAF07_AC6_GivenNonPerson_WhenSignsOrCreates_ThenPersonOnlyAndKeptByDefault(ActorKind kind, string source, string dbKind)
    {
        var p = await PpeWorldAsync(fx, "07ac6" + source);
        var rec = await CertifiedAsync(fx, p);
        var draft = await CreatedIdAsync(p.W.Dana.Client, AssessmentBody(p.W, AssessmentFields(), p.PressHall), "a draft to sign");

        var seq = await SeqAsync(fx, p.W.Org);
        var sign = await R12Rec.InvokeAsync(p.W.Org, kind, p.W.Dana.Id, source, "RecordSignatureService", "SignAsync", new { slotNo = 1, recordVersion = 1, password = fx.Password }, [draft]);
        Assert.True(R12Rec.IsPersonOnly(sign), $"{source} signs: {R12Rec.Show(sign)}");
        await R12Rec.OneRefusalAsync(fx, p.W.Org, seq, dbKind, source + " signs the assessment");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, p.W.Org, draft));

        seq = await SeqAsync(fx, p.W.Org);
        var create = await R12Rec.InvokeAsync(p.W.Org, kind, p.W.Dana.Id, source, "PackRecordService", "CreateAsync", AssessmentBody(p.W, AssessmentFields(), p.PressHall));
        Assert.True(R12Rec.IsPersonOnly(create), $"{source} creates: {R12Rec.Show(create)}");
        await R12Rec.OneRefusalAsync(fx, p.W.Org, seq, dbKind, source + " creates an assessment");

        var retention = await R9Calc.OkAsync(await p.W.Dana.Client.GetAsync($"{PackRecords}/{rec}/retention"), "the retention status");
        Assert.Equal(KeepText, R9Calc.S(retention, "text"));
        Assert.Null(R9Calc.S(retention, "retainUntil"));
        Assert.Equal(0L, await StampsAsync(fx, p.W.Org, rec));
    }

    [Fact] // SAF-07 replay/concurrency of the certifying signature (A1): two signatures of slot 1 in the same second -> one signature, one records.packsignature.signed, one records.packrecord.closed; the other 409
    public async Task SAF07_GivenTwoCertifications_WhenSameSecond_ThenOneSignature()
    {
        var p = await PpeWorldAsync(fx, "07race");
        Now = Feb1;
        var rec = await CreatedIdAsync(p.W.Dana.Client, AssessmentBody(p.W, AssessmentFields(), p.PressHall), "the assessment");
        var coord = await PersonAsync(fx, p.W, "Cora", BaselineRoles.Technician, SafetyCoordinator, p.W.Plant1);
        Now = Feb1Sign;
        var both = await Task.WhenAll(R3Sig.SignAsync(fx, p.W.Dana, rec, 1), R3Sig.SignAsync(fx, coord, rec, 1));
        Assert.Equal(1, both.Count(r => r.IsSuccessStatusCode));
        Assert.Equal(409, (int)both.Single(r => !r.IsSuccessStatusCode).StatusCode);
        Assert.Equal(1L, await R3Sig.SigCountAsync(fx, p.W.Org, rec));
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, p.W.Org, SignatureSigned, rec));
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, p.W.Org, PackClosed, rec));
    }

    // ============================================================================ SAF-62

    [Fact] // SAF-62-AC1: Lee records Sam's training (2027-03-02, all fields, understanding true) and signs slot 1: locked (Recorded), Sam and Lee shown, created + signed + closed; Sam reads his own record with the same fields
    public async Task SAF62_AC1_GivenTraining_WhenRecorded_ThenLockedAndSamReadsIt()
    {
        var t = await TrainingWorldAsync(fx, "62ac1");
        var rec = await RecordedTrainingAsync(fx, t, t.Sam);
        var row = await R12Rec.LockRowAsync(fx, t.W.Org, rec);
        Assert.True(row.Status == "locked" && row.Closed && row.Sealed, $"recorded = locked (F501): {row}");
        var lee = await R2Pack.GetAsync(t.Lee.Client, rec);
        Assert.Equal(t.Sam.Id.ToString(), R2Pack.Field(lee, "employee"));
        Assert.Contains(t.Lee.Id.ToString(), (await fx.AsAppAsync(t.W.Org, c => Sql.RowsAsync(c, "SELECT signer_user_id::text FROM app.record_signature WHERE pack_record_id = @r", ("r", rec)))));
        Assert.Equal(1L, await AuditCountAsync(fx, t.W.Org, PackCreated, rec));
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, t.W.Org, SignatureSigned, rec));
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, t.W.Org, PackClosed, rec));

        var sam = await R9Calc.OkAsync(await GetAsync(t.Sam.Client, rec), "Sam opens his own training record");
        foreach (var f in TrainingFields(t.Sam.Id).Keys) Assert.Equal(R2Pack.Field(lee, f), R2Pack.Field(sam, f));
    }

    [Fact] // SAF-62-AC2 (F503, F501): understanding_demonstrated false -> 422 required_fields_missing naming it, no signature, stays draft; after recording a PATCH 409 record_locked; an addendum with a reason is accepted
    public async Task SAF62_AC2_GivenUnderstandingFalse_WhenSigned_Then422AndLaterAddendumOnly()
    {
        var t = await TrainingWorldAsync(fx, "62ac2");
        Now = Mar2;
        var draft = await CreatedIdAsync(t.Lee.Client, TrainingBody(t.W, t.Sam.Id, understood: false), "draft without understanding");
        Now = Mar2.AddMinutes(10);
        var body = await R9Calc.RefusedAsync(await R3Sig.SignAsync(fx, t.Lee, draft, 1), 422, RequiredMissing, null, "record without demonstrated understanding");
        Assert.Contains("understanding_demonstrated", body, StringComparison.Ordinal);
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, t.W.Org, draft));
        Assert.Equal("draft", (await R12Rec.LockRowAsync(fx, t.W.Org, draft)).Status);

        var rec = await RecordedTrainingAsync(fx, t, t.Kim);
        var view = await R2Pack.GetAsync(t.Lee.Client, rec);
        await R9Calc.RefusedAsync(await R2Pack.PatchAsync(t.Lee.Client, rec, new() { ["limitations"] = "Changed" }, R2Pack.RowVersion(view)), 409, RecordLocked, null, "edit after recording");
        await R9Calc.OkAsync(await R2Pack.AddendumAsync(t.Lee.Client, rec, "trainer_note", "Second session held on 2027-03-03", "Trainer note added after the session"), "the addendum");
        Assert.Equal(1L, await R3Sig.AuditAboutAsync(fx, t.W.Org, AddendumAdded, rec));
    }

    [Fact] // SAF-62-AC3 (K-PPE5): no task without a person's trigger; on 2027-04-12 Dana records ppe_type_change (reason) for Sam and Kim -> two ppe_retraining tasks, each on the employee's latest recorded training, open, labelled, due from the template; closing Sam's without a new training record 409 retraining_record_required
    public async Task SAF62_AC3_GivenTrigger_WhenRecorded_ThenTwoRetrainingTasks()
    {
        var t = await TrainingWorldAsync(fx, "62ac3");
        var sam = await RecordedTrainingAsync(fx, t, t.Sam);
        var kim = await RecordedTrainingAsync(fx, t, t.Kim);
        Assert.Equal(0L, await TemplateTasksAsync(fx, t.W.Org, RetrainingTemplate));

        Now = Chi(2027, 4, 12, 10);
        var tpl = await TemplateIdAsync(fx, t.W.Org, RetrainingTemplate);
        foreach (var rec in new[] { sam, kim })
            await R12Rec.CreatedAsync(await PostTaskAsync(t.DanaRev.Client, TaskBody(tpl, t.W.Plant1, rec)), "Dana records the ppe_type_change trigger");
        foreach (var rec in new[] { sam, kim })
        {
            var ids = await TasksAsync(fx, t.W.Org, rec, RetrainingTemplate);
            Assert.True(ids.Count == 1, $"one retraining task on {rec}, found {ids.Count}");
            var view = await R9Calc.OkAsync(await t.DanaRev.Client.GetAsync($"{R9Clk.ReviewTasks}/{ids[0]}"), "the task");
            var json = view.ToJsonString();
            Assert.Contains("ppe_type_change", json, StringComparison.Ordinal);
            Assert.Contains("Face shields replaced by model FS-2 on press line", json, StringComparison.Ordinal);
            Assert.Equal("open", R9Calc.S(view, "state"));
            Assert.NotNull(R9Calc.S(view, "dueLocalDate"));
        }

        var samTask = Guid.Parse((await TasksAsync(fx, t.W.Org, sam, RetrainingTemplate))[0]);
        await R9Calc.RefusedAsync(await R9Calc.OpPostAsync(t.DanaRev.Client, $"{R9Clk.ReviewTasks}/{samTask}/complete", new { outcome = "Retrained" }), 409, RetrainingRequired, RetrainingRequiredText,
            "close without a new training record");
        Assert.Equal(2L, await TemplateTasksAsync(fx, t.W.Org, RetrainingTemplate));
    }

    [Fact] // SAF-62-AC4 (K4, K-PPE6): Bravo's administrator and the Alpha administrator outside Plant 1: GET the training record and POST /reviews/tasks naming it -> the record 404 with the unknown body, the task the same 422 as a random subject (F914), no task; NC1 Lee reads (200), NC2 Lee creates a task for it (201)
    public async Task SAF62_AC4_GivenTraining_WhenBravoOrOutOfSite_Then404AndNc()
    {
        var t = await TrainingWorldAsync(fx, "62ac4");
        var rec = await RecordedTrainingAsync(fx, t, t.Sam);
        var bravo = await BravoAsync(fx, "62ac4");
        var tpl = await TemplateIdAsync(fx, t.W.Org, RetrainingTemplate);
        foreach (var (c, who) in new[] { (bravo.AdminA, "Bravo"), (t.W.X.OutOfSite, "out of site") })
        {
            await SameAsUnknownAsync(c, await GetAsync(c, rec), $"{who} reads the training");
            // Run 12 R6 (Developer ruling F914): an unknown subject keeps the existing 422 (R1FixExtraTests contract); another organization's or a hidden subject answers the SAME 422 body (no oracle)
            var unknown = await Unprocessable(await PostTaskAsync(c, TaskBody(tpl, t.W.Plant1, Guid.CreateVersion7())), $"{who}: a task on a random subject");
            Assert.Equal(unknown, await Unprocessable(await PostTaskAsync(c, TaskBody(tpl, t.W.Plant1, rec)), $"{who}: a task on Sam's training"));
        }

        Assert.Equal(0L, await TemplateTasksAsync(fx, t.W.Org, RetrainingTemplate));
        await R9Calc.OkAsync(await GetAsync(t.Lee.Client, rec), "NC1: Lee reads the record");
        Assert.Equal(201, (int)(await PostTaskAsync(t.Lee.Client, TaskBody(tpl, t.W.Plant1, rec))).StatusCode);
    }

    [Fact] // SAF-62-AC5 (K5): the task create sent twice with 0192f0aa-7062-...-062 -> one task and one reviews.task.created, the replay the same task (200); with the audit refused no task
    public async Task SAF62_AC5_GivenReplayAndAuditFailure_WhenTaskCreated_ThenOneOrNone()
    {
        var t = await TrainingWorldAsync(fx, "62ac5");
        var rec = await RecordedTrainingAsync(fx, t, t.Sam);
        Now = Chi(2027, 4, 12, 10);
        var tpl = await TemplateIdAsync(fx, t.W.Org, RetrainingTemplate);
        var failed = await R9Calc.WithAuditRefusedAsync(fx, t.W.Org, TaskCreated, () => PostTaskAsync(t.DanaRev.Client, TaskBody(tpl, t.W.Plant1, rec)));
        Assert.False(failed.IsSuccessStatusCode, "the task create fails with its audit row");
        Assert.Equal(0L, await TemplateTasksAsync(fx, t.W.Org, RetrainingTemplate));

        const string op = "0192f0aa-7062-7000-8000-000000000062";
        var first = await PostTaskAsync(t.DanaRev.Client, TaskBody(tpl, t.W.Plant1, rec), op);
        var again = await PostTaskAsync(t.DanaRev.Client, TaskBody(tpl, t.W.Plant1, rec), op);
        Assert.Equal(201, (int)first.StatusCode);
        Assert.Equal(200, (int)again.StatusCode);
        var id = R9Calc.Id(await R9Calc.OkAsync(first, "first"));
        Assert.Equal(id, R9Calc.Id(await R9Calc.OkAsync(again, "replay")));
        Assert.Equal(1L, await TemplateTasksAsync(fx, t.W.Org, RetrainingTemplate));
        Assert.Equal(1L, await AuditCountAsync(fx, t.W.Org, TaskCreated, id));
    }

    [Fact] // SAF-62-AC6 (A1): a draft training at row_version 3 saved by Lee and Priti in the same second with version 3 -> one 200, the other 409 with the current version; row_version 4 and exactly one records.packrecord.updated for the race (three in all)
    public async Task SAF62_AC6_GivenOpenTrainingAtV3_WhenTwoSave_ThenOneWins()
    {
        var t = await TrainingWorldAsync(fx, "62ac6");
        Now = Mar2;
        var rec = await CreatedIdAsync(t.Lee.Client, TrainingBody(t.W, t.Sam.Id, understood: false), "draft training");
        for (var i = 1; i <= 2; i++)
        {
            var v = R2Pack.RowVersion(await R2Pack.GetAsync(t.Lee.Client, rec));
            await R9Calc.OkAsync(await R2Pack.PatchAsync(t.Lee.Client, rec, new() { ["trainer_note"] = $"Draft note {i}" }, v), $"edit {i}");
        }

        Assert.Equal(3, R2Pack.RowVersion(await R2Pack.GetAsync(t.Lee.Client, rec)));
        var both = await Task.WhenAll(
            R2Pack.PatchAsync(t.Lee.Client, rec, new() { ["limitations"] = "Gloves do not protect against heat or cuts from saws" }, 3),
            R2Pack.PatchAsync(t.Priti.Client, rec, new() { ["wear_and_care"] = "Replace gloves weekly" }, 3));
        Assert.Equal(1, both.Count(r => r.StatusCode == HttpStatusCode.OK));
        var loser = await BodyAsync(both.Single(r => r.StatusCode != HttpStatusCode.OK));
        Assert.Equal(HttpStatusCode.Conflict, both.Single(r => r.StatusCode != HttpStatusCode.OK).StatusCode);
        Assert.Contains("4", loser, StringComparison.Ordinal);
        Assert.Equal(4, R2Pack.RowVersion(await R2Pack.GetAsync(t.Lee.Client, rec)));
        Assert.Equal(3L, await AuditCountAsync(fx, t.W.Org, PackUpdated, rec));
    }

    [Theory] // SAF-62 person-only (K3, F502): an AI and a rule creating or signing a training record -> 403 regulated_action_person_only, one refusal row each, no row or signature
    [InlineData(ActorKind.Ai, "ai", "ai")]
    [InlineData(ActorKind.Rule, "rule", "rule")]
    public async Task SAF62_GivenNonPerson_WhenCreatesOrSigns_ThenPersonOnly(ActorKind kind, string source, string dbKind)
    {
        var t = await TrainingWorldAsync(fx, "62po" + source);
        Now = Mar2;
        var draft = await CreatedIdAsync(t.Lee.Client, TrainingBody(t.W, t.Sam.Id), "a draft training");
        var seq = await SeqAsync(fx, t.W.Org);
        var create = await R12Rec.InvokeAsync(t.W.Org, kind, t.Lee.Id, source, "PackRecordService", "CreateAsync", TrainingBody(t.W, t.Kim.Id));
        Assert.True(R12Rec.IsPersonOnly(create), $"{source} creates: {R12Rec.Show(create)}");
        await R12Rec.OneRefusalAsync(fx, t.W.Org, seq, dbKind, source + " creates a training record");
        Assert.Equal(1L, await RecordsOfTypeAsync(fx, t.W.Org, PpeTraining));

        seq = await SeqAsync(fx, t.W.Org);
        var sign = await R12Rec.InvokeAsync(t.W.Org, kind, t.Lee.Id, source, "RecordSignatureService", "SignAsync", new { slotNo = 1, recordVersion = 1, password = fx.Password }, [draft]);
        Assert.True(R12Rec.IsPersonOnly(sign), $"{source} signs: {R12Rec.Show(sign)}");
        await R12Rec.OneRefusalAsync(fx, t.W.Org, seq, dbKind, source + " signs a training record");
        Assert.Equal(0L, await R3Sig.SigCountAsync(fx, t.W.Org, draft));
    }
}
