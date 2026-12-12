using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;

namespace Wrenchwell.Tests.Integration.Run12;

/// <summary>
/// Run 12 R3 QA helpers (periodic inspection: SAF-25 to SAF-33; Functional Spec Safety R3; Addendum S5, S11 to S13, S36, S40, S41; forks
/// F501 to F505, F509, F541; B_name_reconciliation 3.11 to 3.15), written red first on the SHIPPED energy control pack switched on at Plant 1
/// (x.South) through R12Proc.LibAsync. Synthetic data only. Reuses R12Proc (procedures, approval, pins, qualifications), R12Rec (links,
/// entries, lock row, person-only seam), R3Sig (slot signing, slot assignments, pending), R2Pack (records) and R9Clk (ONE mutable clock and the
/// Worker jobs). QA seams assumed (each lives here once; the Developer honours them or raises them):
/// I1. Dates. The shipped content is in force from 2026-11-16, so the entries' 2026 dates cannot run (no pack before that day): every 2026
///     date of an entry is moved ONE YEAR later and every date derived from it with it (approval 2026-03-02 -&gt; 2027-03-02, due 2027-03-02 -&gt;
///     2028-03-02; pins 2026-02-09 / 2026-09-14 -&gt; 2027-02-09 / 2027-09-14 with the inspection 2027-02-10 -&gt; 2028-02-10). Entry dates already
///     in 2027 or later are kept (the SAF-28 to SAF-32 inspection on 2027-02-10). The S40 boundary of the entry's own dates (2027-03-31 /
///     2027-04-01 Chicago) is asserted in the unit layer (InspectionRulesTests); the integration boundary is the shifted 2028-03-31 / 2028-04-01.
/// I2. The clock (S11, F509, spec 4): the approval of a procedure revision writes assets.documentrevision.approved; the Worker job
///     ClockEventStarterJob (R9Clk.StarterAsync, the PEN-10 event creator) turns it, through the allow-list code document_revision_approved, into
///     ONE review task of template safety.proc_inspection_first whose subject (subject_kind pack_record) is a header pack record of the
///     procedure (any revision's header) and whose clock (app.work_order_clock, subject review_task) is regulated with due_local_date = the
///     approval's site-local date + 12 calendar months; records.inspectionclock.started in the same transaction. A later revision's approval
///     creates nothing. The task view is GET /reviews/tasks/{id} (dueLocalDate, late, state).
/// I3. The inspection record (spec 2, SAF-28): POST /pack-records {recordTypeCode lockout_inspection, siteId, title, fields {procedure (the
///     document id), occurred_at (ISO with offset), performed_by, method, deviations_found, result}} answers 201; at create the service stamps
///     a pack_record_link of kind document_revision to the revision in force on the inspection date and seeds the slot 1 roster
///     (record_slot_assignment) from the qualifications scoped to the procedure (role authorized; affected too when uses_tagout) in force on that
///     date. Equipment is linked by POST /pack-records/{id}/links {linkKind asset}; a target outside the caller's sites answers 404 (the
///     unknown-target body) and stores nothing.
/// I4. Slots (spec 3.2, S36, F501, F503, F505): slot 1 review (group, roster, allow_after_lock), slot 2 certify (single; excluded sets
///     procedure_user and performer; no override; the inspector qualification blocks at signing) are signed through POST
///     /pack-records/{id}/signatures (R3Sig Q2). The slot 2 signature locks the record (status locked, closed, sealed), completes the open
///     inspection task and opens the successor (renews_on_complete) due the inspection date + 12 months; records.inspection.certified and
///     records.inspectionclock.renewed in the same transaction. Separation refusals keep the Run 9 codes (signature_separation_of_duties,
///     signature_override_not_allowed; 403 as built, 409 accepted) and ADD reason_set (authorized_employee | work_order_assignee_12m |
///     lockout_applicant) to the problem body. A slot 1 acknowledgment after the lock writes a signature; an edit stays 409 record_locked.
/// I5. Eligible inspectors (SAF-27): GET /pack-records/{id}/eligible-inspectors answers {items[{userId, name}], count, excluded[{userId, name,
///     reasonSet}]}; excluded is present only for pack_records.edit holders. performed_by naming an excluded person is 409 inspector_not_eligible
///     with records.inspection.inspector_refused (own unit).
/// I6. Deviations (SAF-31, F504): POST /pack-records/{id}/deviations {description, category, employee} answers 201 the entry (entry kind
///     deviation, post_lock, status open; records.packentry.added); POST .../deviations/{entryId}/follow-up {kind work_order | retraining,
///     assigneeUserId} answers 201 {workOrderId | reviewTaskId, linkId}; POST .../deviations/{entryId}/resolve {outcome closed | accepted, reason}
///     answers 200 (records.packentry.status_changed); accepted needs pack_records.approve (403 "Accepting a deviation needs the approve right."),
///     reason 3 to 1000 (422 reason_required "Give a reason of at least 3 characters."), a second resolve 409 deviation_already_resolved.
/// I7. Certificate (SAF-32): GET /pack-records/{id}/certificate answers {recordId, procedureIdentifier, revisionNo, equipment[], inspectionDate,
///     employees[], pendingCount, performedBy, method, result, openDeviationsAtCertification, signerName, meaning, level, hash, hashAlg,
///     layoutVersion} and writes records.inspection.certificate_printed.
/// I8. RPT-16 (SAF-33): the compliance report titled "Lockout inspection certificates" (GET /reports/compliance lists it; its code is read
///     from that list) runs at GET /reports/compliance/{code}?siteId=; rows carry procedureIdentifier, status, lastInspectionDate, nextDue,
///     hardMaximumDate, inspector, openDeviations, siteId. RPT-15 (cmp_clock_breaches) rows add subjectKind and subjectLabel.
/// I9. Notices: the notification type codes are inspection_due / inspection_overdue / no_eligible_inspector, or the spec's safety.-prefixed
///     spelling (B-19 undecided): both are counted.
/// </summary>
public static class R12Insp
{
    public const string Inspection = "lockout_inspection";
    public const string Marker = "procedure_inspection_marker";
    public const string FirstTemplate = "safety.proc_inspection_first";
    public const string UseTemplate = "safety.proc_inspection_use";
    public const string RetrainingTemplate = "safety.deviation_retraining";
    public const string ClockTemplate = "safety.proc_inspection";
    public const string ReportTitle = "Lockout inspection certificates";

    // events (spec 7 after S41 / F504)
    public const string ClockStarted = "records.inspectionclock.started";
    public const string ClockUseTriggered = "records.inspectionclock.use_triggered";
    public const string ClockRenewed = "records.inspectionclock.renewed";
    public const string MarkerActivated = "records.inspectionmarker.activated";
    public const string MarkerEnded = "records.inspectionmarker.ended";
    public const string NoEligible = "records.inspection.no_eligible_inspector";
    public const string Certified = "records.inspection.certified";
    public const string CertificatePrinted = "records.inspection.certificate_printed";
    public const string Reviewed = "records.inspection.reviewed";
    public const string InspectorRefused = "records.inspection.inspector_refused";
    public const string SignatureRefused = "records.signature.refused";
    public const string PackClosed = "records.packrecord.closed";
    public const string PackCreated = "records.packrecord.created";

    // codes
    public const string SoD = "signature_separation_of_duties";
    public const string OverrideNotAllowed = "signature_override_not_allowed";
    public const string QualificationRequired = "qualification_required";
    public const string InspectorNotEligible = "inspector_not_eligible";
    public const string AlreadyResolved = "deviation_already_resolved";
    public const string ReasonRequired = "reason_required";
    public const string AuthorizedText = "You are authorized on this procedure and cannot sign this inspection.";
    public const string AssigneeText = "You used this procedure in the last 12 months and cannot sign this inspection.";
    public const string FutureText = "Date of inspection cannot be in the future.";

    public static DateTimeOffset Chi(int y, int m, int d, int h, int min = 0) => R5.Chi(y, m, d, h, min);

    // ------------------------------------------------------------------------------------------- the world

    /// <summary>
    /// The inspection organization: the R12Proc library (Marcus author, Dana approver, Luis technician) plus Bao the inspector (authorized on
    /// another procedure, ECP-099), Alice, Greg and Hana (authorized on ECP-014 revision 1), Priti the coordinator (Safety Coordinator template
    /// and pack_records.approve, reports.view, reviews.view/approve), Eli (signer without any qualification), Press 4 and Press 5 at Plant 1 and
    /// Press 9 at Main Plant. ECP-014 revision 1 is approved at <c>Approved</c> and the clock starter has run.
    /// </summary>
    public sealed record World(R12Proc.Lib L, Guid Doc, List<Guid> Headers, Guid Rev1, Guid OtherDoc, R2Pack.Person Bao, R2Pack.Person Alice, R2Pack.Person Greg,
        R2Pack.Person Hana, R2Pack.Person Priti, R2Pack.Person Eli, Guid Press4, Guid Press5, Guid Press9, DateTimeOffset Approved)
    {
        public R9Calc.Ctx X => L.X;

        public Guid Org => L.X.Org;
    }

    public static readonly string[] InspectorVerbs =
        ["pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign", "documents.view", "work_orders.view", "work_orders.execute"];

    public static readonly string[] SignerVerbs = ["pack_records.view", "pack_records.sign", "work_orders.view", "work_orders.execute"];

    public static readonly string[] CoordinatorVerbs =
    [
        "pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign", "pack_records.approve", "documents.view", "reports.view", "reviews.view",
        "reviews.approve",
    ];

    /// <summary>The default first approval: 2027-01-05 09:00 Chicago (before the entries' 2027-02-10 inspection, I1).</summary>
    public static readonly DateTimeOffset Jan5 = Chi(2027, 1, 5, 9);

    public static async Task<World> WorldAsync(TestDatabase fx, string key, DateTimeOffset? approved = null, string identifier = "ECP-014", bool authorizedRoster = true,
        bool inspectorQualified = true)
    {
        var at = approved ?? Jan5;
        var l = await R12Proc.LibAsync(fx, "i-" + key, at);
        var bao = await R4P.PersonAsync(fx, l.X, "Bao", [l.X.South], InspectorVerbs);
        var alice = await R4P.PersonAsync(fx, l.X, "Alice", [l.X.South], InspectorVerbs);
        var greg = await R4P.PersonAsync(fx, l.X, "Greg", [l.X.South], SignerVerbs);
        var hana = await R4P.PersonAsync(fx, l.X, "Hana", [l.X.South], SignerVerbs);
        var eli = await R4P.PersonAsync(fx, l.X, "Eli", [l.X.South], InspectorVerbs);
        var priti = await R4P.PersonAsync(fx, l.X, "Priti", [l.X.South], CoordinatorVerbs);
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(l.X.AdminA, "safety_coordinator", priti.Id, l.X.South, "Safety coordinator of Plant 1 (QA)"), "Priti is the Safety Coordinator");
        var press4 = await R2Pack.AssetAsync(fx, l.X, l.X.South, "Press 4", "PR4");
        var press5 = await R2Pack.AssetAsync(fx, l.X, l.X.South, "Press 5", "PR5");
        var press9 = await R2Pack.AssetAsync(fx, l.X, l.X.Main, "Press 9", "PR9");
        var (doc, headers) = await R12Proc.ApprovedAsync(fx, l, identifier, at);
        await StarterAsync(l.X.Org, Now);
        var rev1 = await R12Proc.RevisionIdAsync(fx, l.X.Org, doc, 1);
        var other = await R12Proc.CreateOkAsync(l.Marcus.Client, l.X.South, "ECP-099", "the other procedure Bao is authorized on");
        var day = R12Proc.Day(at);
        if (inspectorQualified) await R12Proc.ScopedAsync(fx, l, bao.Id, other.Doc, 1, "authorized", day);
        if (authorizedRoster)
        {
            foreach (var p in new[] { alice, greg, hana }) await R12Proc.ScopedAsync(fx, l, p.Id, doc, 1, "authorized", day);
        }

        Now = at.AddHours(1);
        return new World(l, doc, headers, rev1, other.Doc, bao, alice, greg, hana, priti, eli, press4, press5, press9, at);
    }

    /// <summary>A further approved procedure in the same organization at <paramref name="approved"/>, the starter run; (document, headers).</summary>
    public static async Task<(Guid Doc, List<Guid> Headers)> ProcedureAsync(TestDatabase fx, World w, string identifier, DateTimeOffset approved)
    {
        var made = await R12Proc.ApprovedAsync(fx, w.L, identifier, approved);
        await StarterAsync(w.Org, Now);
        return made;
    }

    // ------------------------------------------------------------------------------------------- the clock (I2)

    /// <summary>The review tasks of <paramref name="template"/> on any header of the procedure: "id|state|due_local_date|triggered_by_event|triggered_by_ref|regulated".</summary>
    public static Task<List<string>> TasksAsync(TestDatabase fx, Guid org, IEnumerable<Guid> headers, string template = FirstTemplate) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT t.id::text, t.state, coalesce(k.due_local_date::text, ''), coalesce(t.triggered_by_event, ''), coalesce(t.triggered_by_ref::text, ''), coalesce(k.regulated::text, '')
            FROM app.review_task t JOIN app.review_task_template tt ON tt.org_id = t.org_id AND tt.id = t.template_id
            LEFT JOIN app.work_order_clock k ON k.org_id = t.org_id AND k.id = t.clock_id
            WHERE tt.code = @t AND t.subject_kind = 'pack_record' AND t.subject_id = ANY(@h)
            ORDER BY t.created_at, t.id
            """, ("t", template), ("h", headers.ToArray())));

    public static async Task<string[]> OneTaskAsync(TestDatabase fx, Guid org, IEnumerable<Guid> headers, string template = FirstTemplate, string state = "open")
    {
        var rows = (await TasksAsync(fx, org, headers, template)).Where(r => r.Split('|')[1] == state).ToList();
        Assert.True(rows.Count == 1, $"exactly one {state} task of {template} on the procedure: {string.Join(" || ", rows)}");
        return rows[0].Split('|');
    }

    public static async Task<JsonObject> TaskViewAsync(ApiClient c, Guid task) => await R9Calc.OkAsync(await c.GetAsync($"{ReviewTasks}/{task}"), "GET review task");

    /// <summary>Audit rows of <paramref name="action"/> naming <paramref name="id"/> as entity or in the payload.</summary>
    public static Task<long> AuditNamingAsync(TestDatabase fx, Guid org, string action, Guid id) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND (entity_id = @e OR new_value::text LIKE '%' || @t || '%')", ("a", action), ("e", id), ("t", id.ToString()));

    public static Task<long> AuditCountAsync(TestDatabase fx, Guid org, string action) => fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a", ("a", action));

    /// <summary>I9: notifications of the type (plain or safety.-prefixed code) to the recipient.</summary>
    public static async Task<long> NoticesAsync(TestDatabase fx, Guid org, string plainType, Guid recipient) =>
        await R3Sig.NoticesAsync(fx, org, plainType, recipient) + await R3Sig.NoticesAsync(fx, org, "safety." + plainType, recipient);

    // ------------------------------------------------------------------------------------------- the inspection record (I3)

    public static string Iso(DateTimeOffset t) => t.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);

    public static Dictionary<string, object?> Fields(World w, Guid performer, DateTimeOffset occurred, Action<Dictionary<string, object?>>? change = null, Guid? doc = null)
    {
        var f = new Dictionary<string, object?>
        {
            ["procedure"] = (doc ?? w.Doc).ToString(), ["occurred_at"] = Iso(occurred), ["performed_by"] = performer.ToString(), ["method"] = "demonstration",
            ["deviations_found"] = "no", ["result"] = "satisfactory",
        };
        change?.Invoke(f);
        return f;
    }

    public static Task<HttpResponseMessage> CreateAsync(ApiClient c, World w, Dictionary<string, object?> fields, string title = "INS-0001", string? op = null, string type = Inspection) =>
        R2Pack.CreateAsync(c, R2Pack.RecordBody(type, w.X.South, title, fields), op);

    /// <summary>
    /// SAF-28-AC1: Bao opens the record at <paramref name="occurred"/> + 30 minutes (Now) with the complete fields and links Press 4 and
    /// Press 5; the record id.
    /// </summary>
    public static async Task<Guid> RecordAsync(World w, DateTimeOffset occurred, Action<Dictionary<string, object?>>? change = null, Guid? doc = null, R2Pack.Person? by = null)
    {
        Now = occurred.AddMinutes(30);
        var c = (by ?? w.Bao).Client;
        var rec = R9Calc.Id(await R12Rec.CreatedAsync(await CreateAsync(c, w, Fields(w, (by ?? w.Bao).Id, occurred, change, doc)), "open the lockout inspection"));
        await R12Rec.CreatedAsync(await R12Rec.LinkAsync(c, rec, "asset", w.Press4), "link Press 4");
        await R12Rec.CreatedAsync(await R12Rec.LinkAsync(c, rec, "asset", w.Press5), "link Press 5");
        return rec;
    }

    /// <summary>A complete record certified by Bao at <paramref name="occurred"/> + 1 hour after Alice acknowledged slot 1; the record id.</summary>
    public static async Task<Guid> CertifiedAsync(TestDatabase fx, World w, DateTimeOffset occurred, Guid? doc = null, R2Pack.Person? inspector = null)
    {
        var rec = await RecordAsync(w, occurred, doc: doc, by: inspector);
        await R3Sig.SignOkAsync(fx, w.Alice, rec, 1, what: "Alice acknowledges slot 1");
        Now = occurred.AddHours(1);
        await R3Sig.SignOkAsync(fx, inspector ?? w.Bao, rec, 2, what: "the inspector certifies slot 2");
        return rec;
    }

    public static Task<HttpResponseMessage> PatchAsync(ApiClient c, Guid rec, Dictionary<string, object?> fields, int rowVersion) => R2Pack.PatchAsync(c, rec, fields, rowVersion);

    public static async Task<HttpResponseMessage> PatchFreshAsync(ApiClient c, Guid rec, Dictionary<string, object?> fields) =>
        await R2Pack.PatchAsync(c, rec, fields, R2Pack.RowVersion(await R2Pack.GetAsync(c, rec)));

    /// <summary>The open links of the record as "kind|target|role".</summary>
    public static Task<List<string>> LinkRowsAsync(TestDatabase fx, Guid org, Guid rec) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT link_kind, target_id::text, coalesce(role, '') FROM app.pack_record_link WHERE pack_record_id = @r AND ended_at IS NULL ORDER BY created_at, id",
            ("r", rec)));

    /// <summary>The slot 1 roster of the record (active assignments) as user ids.</summary>
    public static Task<List<string>> RosterAsync(TestDatabase fx, Guid org, Guid rec) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT assigned_user_id::text FROM app.record_slot_assignment WHERE pack_record_id = @r AND slot_no = 1 AND withdrawn_at IS NULL ORDER BY assigned_user_id",
            ("r", rec)));

    /// <summary>The 404 body (traceId removed) of a GET of <paramref name="pathOf"/> a random id by <paramref name="c"/>.</summary>
    public static async Task<string> UnknownBodyAsync(ApiClient c, Func<Guid, string> pathOf) =>
        await R12Rec.NotFoundAsync(await c.GetAsync(pathOf(Guid.CreateVersion7())), "unknown id");

    public static string RecordPath(Guid id) => $"{R2Pack.PackRecords}/{id}";

    // ------------------------------------------------------------------------------------------- eligible inspectors (I5)

    public static string EligiblePath(Guid rec) => $"{R2Pack.PackRecords}/{rec}/eligible-inspectors";

    // ------------------------------------------------------------------------------------------- deviations (I6)

    public static string DeviationsPath(Guid rec) => $"{R2Pack.PackRecords}/{rec}/deviations";

    public static Task<HttpResponseMessage> DeviationAsync(ApiClient c, Guid rec, string description, string category = "procedure_inadequacy", Guid? employee = null, string? op = null) =>
        R9Calc.OpPostAsync(c, DeviationsPath(rec), new Dictionary<string, object?> { ["description"] = description, ["category"] = category, ["employee"] = employee }, op);

    public static Task<HttpResponseMessage> FollowUpAsync(ApiClient c, Guid rec, Guid entry, string kind, Guid? assignee = null, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{DeviationsPath(rec)}/{entry}/follow-up", new Dictionary<string, object?> { ["kind"] = kind, ["assigneeUserId"] = assignee }, op);

    public static Task<HttpResponseMessage> ResolveAsync(ApiClient c, Guid rec, Guid entry, string outcome, string? reason) =>
        R9Calc.OpPostAsync(c, $"{DeviationsPath(rec)}/{entry}/resolve", new Dictionary<string, object?> { ["outcome"] = outcome, ["reason"] = reason });

    /// <summary>The deviation entries of the record as "id|status".</summary>
    public static Task<List<string>> DeviationRowsAsync(TestDatabase fx, Guid org, Guid rec) =>
        fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text, status FROM app.pack_record_entry WHERE pack_record_id = @r AND entry_kind = 'deviation' ORDER BY seq", ("r", rec)));

    // ------------------------------------------------------------------------------------------- RPT-16 and RPT-15 (I8)

    public const string Compliance = R2Pack.V1 + "/reports/compliance";

    public static async Task<string> ReportCodeAsync(ApiClient c)
    {
        var list = await R9Calc.ListAsync(c, Compliance);
        var item = list.FirstOrDefault(i => R9Calc.S(i, "title") == ReportTitle);
        Assert.True(item is not null, $"\"{ReportTitle}\" is listed by GET /reports/compliance (RPT-16): {string.Join(", ", list.Select(i => R9Calc.S(i, "title")))}");
        Assert.Equal("true", R9Calc.S(item, "available"));
        return R9Calc.S(item, "code")!;
    }

    public static async Task<JsonObject[]> RowsAsync(ApiClient c, string code, Guid? site = null)
    {
        var run = await R9Calc.OkAsync(await c.GetAsync($"{Compliance}/{code}?page=1&pageSize=200" + (site is { } s ? $"&siteId={s}" : string.Empty)), $"run {code}");
        return run["rows"] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];
    }

    public static JsonObject? RowOf(JsonObject[] rows, string identifier) => rows.FirstOrDefault(r => R9Calc.S(r, "procedureIdentifier") == identifier);

    public static bool Ok(HttpResponseMessage r) => r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created;
}
