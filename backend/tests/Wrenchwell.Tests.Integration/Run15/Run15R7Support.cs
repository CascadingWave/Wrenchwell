using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run12;
using Wrenchwell.Tests.Integration.Run3;
using Wrenchwell.Tests.Integration.Run4;
using Wrenchwell.Tests.Integration.Run5;
using Wrenchwell.Tests.Integration.Run9;
using static Wrenchwell.Tests.Integration.Run9.R9Clk;
using E = Wrenchwell.Tests.Integration.Run15.R15e;
using F6 = Wrenchwell.Tests.Integration.Run15.R15f;

namespace Wrenchwell.Tests.Integration.Run15;

/// <summary>
/// Run 15 round R7 QA helpers (Pack D Food F2: FDA-31..36, 39..42; Functional Spec PackD R7; rc_R7; Addendum PD26, PD27, PD28, RC4), written red
/// first: every new route is JSON over HTTP, every new column is read through to_jsonb, every new service is found by name, so the project compiles
/// before the round exists. Synthetic data only; fixed calendar dates only (2027, the R9Clk mutable clock; calendars through the site calendar
/// routes). RC4: R7 reads the R5 and R6 names FROM THE CODE AS BUILT (Areas.Food verb reclassify, role templates food_safety and
/// food_record_reviewer, ONE file food/food.pack.json with its version read from the file, the /inventory/calibration routes, OutOfServiceSources
/// calibration with reason_key at_vendor, the return gate 409 return_requires_calibration, food_broken_part and its confirm-only offer); the record
/// types are fda_corrective_action, fda_correction, fda_record_review. QA contracts (each lives here once; the Developer honours them or raises
/// them at Gate 4):
/// G1. World: R15e.WorldAsync (Alpha at 2027-03-02 09:00 America/Chicago; Plant 1 = x.South, food pack on; Plant 2 = x.Main). Priya and Dana are
///     the two administrators (clients); people who SIGN are enrolled persons (R4P.PersonAsync, Plant 1): Lena (recorder and signer, holds
///     food.reclassify), Tom (recorder and signer, no food.reclassify), Rita (the entries' reviewer "Priya Nair": recorder and signer plus the
///     food_record_reviewer role template instantiated at Plant 1). Amara = the holder of the role NAMED food_safety (R15e.FoodSafetyAsync), the
///     audience of food_instrument_overdue_used and food_control_equipment_failure. Nadia = Bravo's administrator (R15e.BravoAsync).
/// G2. Record types (F-names): fda_corrective_action (statuses draft, open, closed, reclassified; slot 1 decision, slot 2 verification, the final
///     slot closes and seals), fda_correction (draft, open, closed, reclassified; slot 1 closes), fda_record_review (open, reviewed; slot 1 closes).
///     Created through the generic POST /pack-records {recordTypeCode, siteId, assetId, title, fields}; field values are strings (user_ref = the
///     user id text, datetime = ISO UTC). A closed regulated record answers 409 record_sealed_regulated with the addendum path in the body (the
///     text "addend" appears in the problem body). The slot-taken answer is 409 signature_already_signed (as built; the entries' slot_signed is
///     accepted too); separation is 403 signature_separation_of_duties (contains the entries' separation_of_duties).
/// G3. Draft from a source: POST /api/v1/pack-records/draft-from {sourceKind step|calibration|pack_record, sourceId, recordTypeCode,
///     clientRecordKey?} (X-Client-Operation-Id) answers 201 (a replay 200) with the record view {id, ...}; the record has
///     source_ref draft:&lt;sourceKind&gt;:&lt;sourceId&gt;:&lt;recordTypeCode&gt;, status draft, a link to the source (link_kind work_order_step,
///     calibration_record or pack_record) and audit food.action.draft_created. A source that does not offer the type 422 draft_not_offered.
///     GET /api/v1/pack-records/by-source?kind=&lt;the same sourceKind vocabulary&gt;&amp;id= answers {items:[{id, ...}]}.
/// G4. Offers on a step: the step view (GET /work-orders/{wo}/steps) carries offers [{recordTypeCode, label, draftFromUrl}] for a FAILED step whose
///     pack step item lists on_fail_record_types. R7 SHIPS at least one `check` step in a food checklist template of the food file whose
///     on_fail_record_types holds fda_corrective_action and fda_correction (found in the file, never retyped; spec 3.6 "a template author (R5, R6)
///     sets it", F1607 one file).
/// G5. Reclassify: POST /api/v1/pack-records/{id}/reclassify {toRecordType, reason, clientOperationKey} (food.reclassify at the site, person only);
///     the target has source_ref reclassify:&lt;id&gt; (read from the database, not from the answer); audit food.action.reclassified;
///     non-person refusals food.action.reclassify_refused (one row each). The service seam for the actor theory is
///     PackRecordReclassifyService.ReclassifyAsync(Guid id, {toRecordType, reason, clientOperationKey}) (QA name; any public class whose name
///     contains "Reclassify" with a ReclassifyAsync method is accepted).
/// G6. Review: the food review templates are provisioned by the switch-on; tasks are made by the event creator (ClockEventStarterJob at a fixed
///     instant); GET /reviews/tasks/{id}; the generic POST /reviews/tasks/{id}/complete on a complete_by_record template is 409
///     review_completed_by_record; POST /api/v1/food/review-tasks/{taskId}/record (X-Client-Operation-Id) answers 201 (replay 200) with the
///     fda_record_review draft {id}; the record has source_ref review_task:&lt;taskId&gt;; it is signed through the generic slot route
///     (POST /pack-records/{id}/signatures slot 1) after fields result / finding_text are set (PATCH); the signature completes the task (state
///     done, outcome "reviewed" or "finding recorded") and audits food.review.completed.
/// G7. Calibration (FDA-32): POST /api/v1/inventory/calibration/instruments/{assetId}/send-out {vendor, expectedBack?, note?} (the as-built
///     calibration route prefix /inventory/calibration, RC4, over the spec's /calibrations); the calibration body gains certificateDate and
///     certificateExpiry (yyyy-MM-dd); 422 certificate_required / certificate_dates_required / certificate_dates_invalid at approval of a vendor
///     record (provider set) at a food site.
/// G8. Scan (FDA-31): GET /scan/resolve?code=&lt;tag&gt; gains calibrationStatus (current | due_soon | overdue | never; null when not an instrument),
///     releasePending (bool; null or absent with the pack off) beside the as-built packFlags [{code, label}] (R5, FDA-05; the spec's Flags).
/// G9. Asset list filter (FDA-34): GET /assets?attr=&lt;code&gt;:&lt;value&gt;; an unknown code 422.
/// </summary>
public static class R15g
{
    public const string V1 = "/api/v1";
    public const string PackRecords = V1 + "/pack-records";
    public const string DraftFrom = PackRecords + "/draft-from";
    public const string BySource = PackRecords + "/by-source";
    public const string FoodReviewTasks = V1 + "/food/review-tasks";
    public const string ReviewTasksApi = V1 + "/reviews/tasks";
    public const string Scan = V1 + "/scan/resolve";
    public const string AssetsApi = V1 + "/assets";
    public const string Calibration = V1 + "/inventory/calibration";

    // record types (G2)
    public const string CaType = "fda_corrective_action";
    public const string CorrectionType = "fda_correction";
    public const string ReviewType = "fda_record_review";

    // content
    public const string ControlFlag = "food.supports_preventive_control";
    public const string ControlRef = "control_ref";
    public const string ControlType = "control_type";
    public const string InstrumentNotice = "food_instrument_overdue_used";
    public const string FailureNotice = "food_control_equipment_failure";
    public const string ReviewerTemplate = "food_record_reviewer";
    public const string ReviewCa = "food.review_corrective_action";
    public const string ReviewCorrection = "food.review_correction";
    public const string ReviewCalibration = "food.review_calibration";
    public const string FailureText = "A failure was recorded on equipment that supports a control. Review it against your own plan.";

    // codes
    public const string Sealed = "record_sealed_regulated";
    public const string RequiredFieldsMissing = "required_fields_missing";
    public const string DraftNotOffered = "draft_not_offered";
    public const string CompletedByRecord = "review_completed_by_record";
    public const string CertificateRequired = "certificate_required";
    public const string CertificateDatesRequired = "certificate_dates_required";
    public const string CertificateDatesInvalid = "certificate_dates_invalid";
    public const string ReturnRequiresCalibration = "return_requires_calibration";
    public const string ReclassifyNotAllowed = "reclassify_not_allowed";
    public const string Separation = "separation_of_duties";

    // events
    public const string SentOut = "inventory.calibration.sent_out";
    public const string FailureNoticed = "food.control.failure_noticed";
    public const string ReviewRecordCreated = "food.review.record_created";
    public const string ReviewCompleted = "food.review.completed";
    public const string DraftCreated = "food.action.draft_created";
    public const string DraftRefused = "food.action.draft_refused";
    public const string Reclassified = "food.action.reclassified";
    public const string ReclassifyRefused = "food.action.reclassify_refused";
    public const string InstrumentNamed = "workorders.reading.instrument_named";
    public const string RegulatedRefused = "records.regulatedaction.refused";
    public const string SignatureSigned = "records.signature.signed";
    public const string RecordClosed = "records.packrecord.closed";
    public const string AddendumAdded = "records.packaddendum.added";

    public static readonly string[] Recorder = ["pack_records.view", "pack_records.create", "pack_records.edit", "pack_records.sign", "assets.view"];

    // ------------------------------------------------------------------------------------------- people (G1)

    public sealed record People(E.W W, R2Pack.Person Lena, R2Pack.Person Tom, R2Pack.Person Rita);

    /// <summary>Lena (recorder, signer, food.reclassify), Tom (recorder, signer) and Rita (recorder, signer, food_record_reviewer at Plant 1).</summary>
    public static async Task<People> PeopleAsync(TestDatabase fx, E.W w)
    {
        // Areas.Food is not granted to the baseline roles (F1678), so an administrator cannot add food verbs to a role through the API (you add
        // only permissions you hold): Lena's own role (a distinct verb set) is widened with food.view and food.reclassify by set-up SQL first
        var lenaRole = await R3Sig.RoleAsync(w.X, [.. Recorder, "reports.view"]);
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.role_permission (org_id, id, role_id, permission_id, effective_from, granted_by, created_by, updated_by)
            SELECT @o, uuidv7(), @r, p.id, '2020-01-01T00:00:00Z', @a, @a, @a FROM platform.permission p
            WHERE p.area = 'food' AND p.action IN ('view', 'reclassify')
              AND NOT EXISTS (SELECT 1 FROM app.role_permission rp WHERE rp.role_id = @r AND rp.permission_id = p.id AND rp.effective_to IS NULL)
            """, ("o", w.Org), ("r", lenaRole), ("a", w.X.AdminAId));
        var lena = await R2Pack.PersonAsync(fx, w.X, lenaRole, "Lena", w.Plant1);
        var tom = await R4P.PersonAsync(fx, w.X, "Tom", [w.Plant1], Recorder);
        var rita = await ReviewerAsync(fx, w, "Rita");
        return new People(w, lena, tom, rita);
    }

    /// <summary>A recorder and signer who also holds the food_record_reviewer role template at Plant 1 (G1, G6).</summary>
    public static async Task<R2Pack.Person> ReviewerAsync(TestDatabase fx, E.W w, string who)
    {
        var p = await R4P.PersonAsync(fx, w.X, who, [w.Plant1], Recorder);
        // the template grants food.view, which the administrator must hold to instantiate it; Areas.Food is not on the baseline roles (F1678),
        // so the organization's Administrator role gets the food verbs by set-up SQL (spec 7's default grant; org-scoped)
        var admin = await fx.RoleIdAsync(w.Org, Wrenchwell.Modules.Tenancy.Contracts.BaselineRoles.Administrator);
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.role_permission (org_id, id, role_id, permission_id, effective_from, granted_by, created_by, updated_by)
            SELECT @o, uuidv7(), @r, p.id, '2020-01-01T00:00:00Z', @a, @a, @a FROM platform.permission p
            WHERE p.area = 'food'
              AND NOT EXISTS (SELECT 1 FROM app.role_permission rp WHERE rp.role_id = @r AND rp.permission_id = p.id AND rp.effective_to IS NULL)
            """, ("o", w.Org), ("r", admin), ("a", w.X.AdminAId));
        await R12Rec.CreatedAsync(await R12Rec.InstantiateAsync(w.Priya, E.C(w, ReviewerTemplate), p.Id, w.Plant1, "Reviews the food records of Plant 1 (QA)"),
            $"{who} holds {ReviewerTemplate} at Plant 1");
        return p;
    }

    // ------------------------------------------------------------------------------------------- time

    public static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------------------------------- records (G2)

    public static Dictionary<string, object?> CaFields(DateTimeOffset foundAt, string trigger = "calibration", string what = "Cooler probe read 1.5 C high against the reference") => new()
    {
        ["found_at"] = Iso(foundAt), ["trigger_kind"] = trigger, ["what_happened"] = what,
    };

    /// <summary>Every element of a corrective action filled (FDA-39-AC2): the decision fields name <paramref name="decider"/>.</summary>
    public static Dictionary<string, object?> CaFull(DateTimeOffset foundAt, Guid decider, string commerce = "no_affected_product") => WithLateReason(new(CaFields(foundAt))
    {
        ["steps_identify_correct"] = "Probe replaced and the cooler re-checked against the reference", ["steps_reduce_recurrence"] = "Probe added to the monthly accuracy check",
        ["evaluated_by"] = decider.ToString(), ["evaluation_conclusion"] = "Product held in the cooler stayed below the plan's limit per the backup logger",
        ["product_lot"] = "Lot 27-061, lot 27-062", ["prevented_from_commerce"] = commerce, ["decided_by"] = decider.ToString(),
    }, foundAt);

    /// <summary>The shipped Food late margin (food.late_margin_minutes default, data; FDA-46). A found time older than this needs a late reason.</summary>
    public const int ShippedLateMarginMinutes = 60;

    /// <summary>
    /// Run 15 R8 (disclosed amendment, F1707): a record whose found time is older than the 60-minute food.late_margin_minutes carries a factual
    /// late_reason; 422 occurrence_late_reason_required without one is the correct product behaviour (FDA-46). Within the margin nothing is added.
    /// </summary>
    public static Dictionary<string, object?> WithLateReason(Dictionary<string, object?> fields, DateTimeOffset foundAt)
    {
        if (Now - foundAt > TimeSpan.FromMinutes(ShippedLateMarginMinutes)) fields["late_reason"] = "Entered after the shift from the paper note";
        return fields;
    }

    public static Dictionary<string, object?> CorrectionFields(DateTimeOffset foundAt, string what = "Allergen label missing on one case of line 2") => new()
    {
        ["found_at"] = Iso(foundAt), ["what_found"] = what,
    };

    public static Dictionary<string, object?> CorrectionFull(DateTimeOffset foundAt, Guid person) => WithLateReason(new(CorrectionFields(foundAt))
    {
        ["what_done"] = "Case relabelled before it left the line", ["performed_by"] = person.ToString(), ["classed_by"] = person.ToString(),
    }, foundAt); // Run 15 R8 (disclosed amendment, F1707)

    public static Dictionary<string, object?> Body(E.W w, string type, string title, Dictionary<string, object?> fields, Guid? asset = null) =>
        R2Pack.RecordBody(E.C(w, type), w.Plant1, title, fields, asset);

    public static async Task<Guid> CreateOkAsync(ApiClient c, Dictionary<string, object?> body, string what) =>
        R9Calc.Id(await R12Rec.CreatedAsync(await R2Pack.CreateAsync(c, body), what));

    public static Task<HttpResponseMessage> PatchAsync(ApiClient c, Guid id, Dictionary<string, object?> fields, int rowVersion) => R2Pack.PatchAsync(c, id, fields, rowVersion);

    public static async Task<HttpResponseMessage> PatchFreshAsync(ApiClient c, Guid id, Dictionary<string, object?> fields) =>
        await R2Pack.PatchAsync(c, id, fields, R2Pack.RowVersion(await R2Pack.GetAsync(c, id)));

    public static async Task OpenAsync(ApiClient c, Guid id) => await R9Calc.OkAsync(await R2Pack.StatusAsync(c, id, "open"), "move to open");

    public static Task<HttpResponseMessage> SignAsync(TestDatabase fx, R2Pack.Person p, Guid id, int slot) => R3Sig.SignAsync(fx, p, id, slot);

    /// <summary>A corrective action with every element filled, opened, signed slot 1 by <paramref name="decider"/> and slot 2 by <paramref name="verifier"/>: closed and sealed.</summary>
    public static async Task<Guid> ClosedCaAsync(TestDatabase fx, E.W w, R2Pack.Person decider, R2Pack.Person verifier, string title = "CA-0011")
    {
        // Run 15 R8 (disclosed amendment, F1707): found two hours ago is past the 60-minute margin; CaFull carries the factual late_reason.
        var id = await CreateOkAsync(decider.Client, Body(w, CaType, title, CaFull(Now.AddHours(-2), decider.Id)), "create " + title);
        await OpenAsync(decider.Client, id);
        await R9Calc.OkAsync(await SignAsync(fx, decider, id, 1), "slot 1 decision");
        await R9Calc.OkAsync(await SignAsync(fx, verifier, id, 2), "slot 2 verification");
        Assert.True((await R12Rec.LockRowAsync(fx, w.Org, id)).Closed, title + " closed by the verification signature");
        return id;
    }

    public static async Task<Guid> ClosedCorrectionAsync(TestDatabase fx, E.W w, R2Pack.Person by, string title = "C-0003")
    {
        // Run 15 R8 (disclosed amendment, F1707): found two hours ago is past the 60-minute margin; CorrectionFull carries the factual late_reason.
        var id = await CreateOkAsync(by.Client, Body(w, CorrectionType, title, CorrectionFull(Now.AddHours(-2), by.Id)), "create " + title);
        await OpenAsync(by.Client, id);
        await R9Calc.OkAsync(await SignAsync(fx, by, id, 1), "correction slot 1");
        Assert.True((await R12Rec.LockRowAsync(fx, w.Org, id)).Closed, title + " closed by its signature");
        return id;
    }

    public static Task<string> StatusOfAsync(TestDatabase fx, Guid org, Guid id) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT status FROM app.pack_record WHERE id = @i", ("i", id)));

    public static Task<long> RecordsOfAsync(TestDatabase fx, E.W w, string type) =>
        fx.CountAsync(w.Org, "SELECT count(*) FROM app.pack_record r JOIN rules.record_type t ON t.id = r.record_type_id WHERE t.code = @c", ("c", E.C(w, type)));

    /// <summary>The ids of the records whose source_ref is <paramref name="sourceRef"/>.</summary>
    public static async Task<List<Guid>> BySourceRefAsync(TestDatabase fx, Guid org, string sourceRef) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, "SELECT id::text FROM app.pack_record WHERE source_ref = @s", ("s", sourceRef)))).Select(Guid.Parse)];

    public static Task<long> LinksAsync(TestDatabase fx, Guid org, Guid record, string kind, Guid? target = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.pack_record_link WHERE pack_record_id = @r AND link_kind = @k AND ended_at IS NULL AND (@t::uuid IS NULL OR to_jsonb(pack_record_link)::text ILIKE '%' || @t::text || '%')",
            ("r", record), ("k", kind), ("t", target));

    public static Task<long> AddendaAsync(TestDatabase fx, Guid org, Guid rec) => fx.CountAsync(org, "SELECT count(*) FROM app.pack_record_addendum WHERE pack_record_id = @r", ("r", rec));

    public static Task<JsonObject> RowAsync(TestDatabase fx, Guid org, Guid id) => R15.RowAsync(fx, org, "pack_record", id);

    /// <summary>A 409 sealed refusal whose body offers the addendum path (FDA-42-AC1).</summary>
    public static async Task SealedAsync(HttpResponseMessage res, string what)
    {
        var body = await R9Calc.RefusedAsync(res, 409, Sealed, null, what);
        Assert.True(body.Contains("addend", StringComparison.OrdinalIgnoreCase), $"{what}: the sealed answer offers the addendum path: {body}");
    }

    // ------------------------------------------------------------------------------------------- draft-from, by-source (G3)

    public static Dictionary<string, object?> DraftBody(string sourceKind, Guid sourceId, string type, string? key = null) => new()
    {
        ["sourceKind"] = sourceKind, ["sourceId"] = sourceId, ["recordTypeCode"] = type, ["clientRecordKey"] = key,
    };

    public static Task<HttpResponseMessage> DraftFromAsync(ApiClient c, Dictionary<string, object?> body, string? op = null) => R9Calc.OpPostAsync(c, DraftFrom, body, op);

    public static Task<HttpResponseMessage> BySourceAsync(ApiClient c, string kind, Guid id) => c.GetAsync($"{BySource}?kind={kind}&id={id}");

    public static async Task<JsonObject[]> BySourceOkAsync(ApiClient c, string kind, Guid id) =>
        R9Calc.Items((await R9Calc.OkAsync(await BySourceAsync(c, kind, id), $"by-source {kind} {id}"))["items"]);

    public static string DraftRef(string sourceKind, Guid sourceId, string type) => $"draft:{sourceKind}:{sourceId}:{type}";

    // ------------------------------------------------------------------------------------------- reclassify (G5)

    public static Task<HttpResponseMessage> ReclassifyAsync(ApiClient c, Guid id, string toType, string? reason = "Label error affected two lots, needs evaluation", string? key = null, string? op = null) =>
        R9Calc.OpPostAsync(c, $"{PackRecords}/{id}/reclassify", new Dictionary<string, object?> { ["toRecordType"] = toType, ["reason"] = reason, ["clientOperationKey"] = key ?? Guid.NewGuid().ToString() }, op);

    // ------------------------------------------------------------------------------------------- review (G6)

    /// <summary>The event creator at <paramref name="at"/> (the starter job), twice (idempotent).</summary>
    public static Task StarterTwiceAsync(Guid org, DateTimeOffset at) => StarterAsync(org, at, 2);

    /// <summary>The review tasks (id text) of a subject and template code (database truth).</summary>
    public static async Task<List<Guid>> TasksAsync(TestDatabase fx, Guid org, Guid subject, string templateCode) =>
        [.. (await fx.AsAppAsync(org, c => Sql.RowsAsync(c, """
            SELECT k.id::text FROM app.review_task k JOIN app.review_task_template t ON t.id = k.template_id WHERE k.subject_id = @s AND t.code = @c ORDER BY k.created_at
            """, ("s", subject), ("c", templateCode)))).Select(Guid.Parse)];

    public static async Task<Guid> TaskAsync(TestDatabase fx, Guid org, Guid subject, string templateCode)
    {
        var ids = await TasksAsync(fx, org, subject, templateCode);
        Assert.True(ids.Count == 1, $"one {templateCode} task on {subject}, found {ids.Count} (FDA-36, spec 4.6)");
        return ids[0];
    }

    public static Task<HttpResponseMessage> GetTaskAsync(ApiClient c, Guid task) => c.GetAsync($"{ReviewTasksApi}/{task}");

    public static Task<HttpResponseMessage> GenericCompleteAsync(ApiClient c, Guid task, string outcome = "looks fine") =>
        R9Calc.OpPostAsync(c, $"{ReviewTasksApi}/{task}/complete", new { outcome });

    public static Task<HttpResponseMessage> ReviewRecordAsync(ApiClient c, Guid task, string? op = null) => R9Calc.OpPostAsync(c, $"{FoodReviewTasks}/{task}/record", new { }, op);

    public static Task<JsonObject> TaskRowAsync(TestDatabase fx, Guid org, Guid task) => R15.RowAsync(fx, org, "review_task", task);

    // ------------------------------------------------------------------------------------------- calibration (G7)

    public static Task<HttpResponseMessage> SendOutAsync(ApiClient c, Guid asset, string vendor = "Summit Metrology", string? op = null) =>
        R9Calc.OpPostAsync(c, $"{Calibration}/instruments/{asset}/send-out", new Dictionary<string, object?> { ["vendor"] = vendor, ["expectedBack"] = "2027-03-20", ["note"] = null }, op);

    /// <summary>A file object attached to <paramref name="asset"/> (the as-built certificate fit: a file attached to the instrument; set-up data).</summary>
    public static async Task<Guid> CertificateFileAsync(TestDatabase fx, Guid org, Guid asset, Guid by)
    {
        var id = Guid.CreateVersion7();
        await fx.SuperExecWithoutTriggersAsync("""
            INSERT INTO app.file_object (org_id, id, original_name, content_type, size_bytes, sha256, storage_key, scan_status, attached_to_type, attached_to_id, created_by, updated_by)
            VALUES (@o, @i, 'summit-certificate.pdf', 'application/pdf', 10, repeat('b', 64), @o::text || '/' || @i::text || '.pdf', 'clean', 'asset', @a, @u, @u)
            """, ("o", org), ("i", id), ("a", asset), ("u", by));
        return id;
    }

    /// <summary>A vendor (provider set, no performer) pass body for <paramref name="asset"/> with the certificate fields (G7).</summary>
    public static Dictionary<string, object?> VendorBody(Guid asset, Guid ref01, Guid? file, string? certDate, string? certExpiry)
    {
        var body = F6.PassBody(asset, null, ref01);
        body["provider"] = "Summit Metrology";
        body["certificateFileId"] = file;
        body["certificateDate"] = certDate;
        body["certificateExpiry"] = certExpiry;
        return body;
    }

    // ------------------------------------------------------------------------------------------- scan, attributes (G8, G9)

    public static Task<HttpResponseMessage> ScanAsync(ApiClient c, string tag) => c.GetAsync($"{Scan}?code={Uri.EscapeDataString(tag)}");

    public static async Task<JsonObject> ScanOkAsync(ApiClient c, string tag) => await R9Calc.OkAsync(await ScanAsync(c, tag), "scan " + tag);

    public static Task<HttpResponseMessage> AttributeAsync(ApiClient c, Guid asset, string code, string? value, string editKind = "changed", string? reason = null) =>
        R2Pack.PostAttributeAsync(c, asset, code, value, "2027-03-01", editKind, reason);

    public static Task<HttpResponseMessage> ListByAttrAsync(ApiClient c, string filter) => c.GetAsync($"{AssetsApi}?attr={Uri.EscapeDataString(filter)}&pageSize=200");

    // ------------------------------------------------------------------------------------------- steps and orders

    /// <summary>A published checklist of <paramref name="steps"/> made by Priya; its id.</summary>
    public static async Task<Guid> ChecklistAsync(E.W w, string name, params Dictionary<string, object?>[] steps) =>
        (await R4aQa.PublishedAsync(w.Priya, R4aQa.Unique(name), steps)).Template;

    public static Task<HttpResponseMessage> FailAsync(ApiClient c, Guid wo, Guid step, string? op = null) =>
        R4aQa.RecordAsync(c, wo, step, "failed", note: "Seal torn at the hinge (QA)", op: op);

    /// <summary>The step view of <paramref name="step"/> on <paramref name="wo"/> (GET /work-orders/{wo}/steps, flattened).</summary>
    public static async Task<JsonObject> StepViewAsync(ApiClient c, Guid wo, Guid step)
    {
        var res = await c.GetAsync($"{V1}/work-orders/{wo}/steps");
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET steps: {(int)res.StatusCode} {text}");
        var hit = R4aQa.Flatten((JsonNode.Parse(text) as JsonObject)!).FirstOrDefault(s => WoQa.Id(s) == step);
        Assert.True(hit is not null, "the step is in the step view");
        return hit!;
    }

    public static JsonObject[] Offers(JsonObject step) => step["offers"] is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    /// <summary>G4: the shipped food checklist template and its check step carrying on_fail_record_types (code, step label).</summary>
    public static (string Template, string Step) OfferStep()
    {
        foreach (var t in E.Items(E.Root(), "checklist_templates"))
        {
            foreach (var s in F6.Steps(t))
            {
                var types = (s["on_fail_record_types"] as JsonArray)?.Select(x => (string?)x).ToList() ?? [];
                if (types.Contains(CaType) && types.Contains(CorrectionType)) return ((string)t["code"]!, (string)s["label"]!);
            }
        }

        Assert.Fail($"G4 (spec 3.6, FDA-41): a shipped food checklist step lists on_fail_record_types [{CaType}, {CorrectionType}]");
        return default;
    }

    // ------------------------------------------------------------------------------------------- audit

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid? entity = null) => R9Calc.AuditAsync(fx, org, action, entity);

    public static Task<long> AuditNamingAsync(TestDatabase fx, Guid org, string action, Guid id) => R4P.AuditNamingAsync(fx, org, action, id);

    public static Task<List<string>> AuditRowsAsync(TestDatabase fx, Guid org, string action) => E.AuditRowsAsync(fx, org, action);

    /// <summary>The actor of a non-person kind (a user id stands behind the user+import/sync replays; the system actor behind a job).</summary>
    public static Guid ActorOf(Wrenchwell.SharedKernel.ActorKind kind, Guid user) =>
        kind == Wrenchwell.SharedKernel.ActorKind.User ? user : kind == Wrenchwell.SharedKernel.ActorKind.SystemJob ? Wrenchwell.SharedKernel.SystemActor.Id : Guid.CreateVersion7();

    public static TheoryData<string> NonPersonSources()
    {
        var d = new TheoryData<string>();
        foreach (var (_, source, dbKind) in R12Rec.NonPersons()) d.Add(dbKind + "/" + source);
        return d;
    }

    public static (Wrenchwell.SharedKernel.ActorKind Kind, string Source, string DbKind) NonPerson(string key) =>
        R12Rec.NonPersons().First(n => n.DbKind + "/" + n.Source == key);
}
